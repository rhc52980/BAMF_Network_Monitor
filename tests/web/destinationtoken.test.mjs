// The access token box on the main webhook and on each extra destination in Settings. The code is read from the dashboard
// (index.html, js/settings.js, js/core.js) and run against stand-in page elements.
// Run from the repo root:
//
//   node --test tests/web/*.test.mjs
import { test } from "node:test";
import assert from "node:assert/strict";
import { readFileSync } from "node:fs";
import vm from "node:vm";

const html = readFileSync("BAMF/wwwroot/index.html", "utf8");
const settings = readFileSync("BAMF/wwwroot/js/settings.js", "utf8");
const core = readFileSync("BAMF/wwwroot/js/core.js", "utf8");

function take(src, start) {
  const i = src.indexOf(start);
  assert.notEqual(i, -1, `no "${start}" in the dashboard's scripts`);
  let depth = 0;
  for (let j = src.indexOf("{", i); j < src.length; j++) {
    if (src[j] === "{") depth++;
    else if (src[j] === "}" && --depth === 0) return src.slice(i, j + 1);
  }
  throw new Error(`"${start}" never closes`);
}

// ---- the markup lines up with the scripts

test("every token element the scripts reach for is on the page, as a labelled password box that browsers won't fill in", () => {
  const code = settings + core;
  for (const id of new Set([...code.matchAll(/\$\("((?:notify|dest)Token[A-Za-z]*)"\)/g)].map(m => m[1]))) assert.ok(html.includes(`id="${id}"`), `$("${id}") has no element`);
  for (const id of ["notifyToken", "destToken"]) {
    assert.match(html, new RegExp(`<label class="modal-row">Access token \\(optional\\)\\s*<input id="${id}"[^>]*type="password"[^>]*autocomplete="new-password"`), `${id} isn't a labelled password box`);
  }
  for (const id of ["notifyTokenClear", "destTokenClear"]) assert.match(html, new RegExp(`<button type="button" class="toggle" id="${id}" hidden>Remove token</button>`));
});

test("the help says what the token does, where it goes, and that Discord, Slack and Telegram don't need one", () => {
  const help = html.slice(html.indexOf('id="notifyTokenState"'), html.indexOf('id="notifyCurrent"'));
  assert.match(help, /Authorization: Bearer/);
  assert.match(help, /ntfy and Gotify/);
  assert.match(help, /Discord, Slack and Telegram/);
});

test("the email form takes the token box away, since mail has its own login", () => {
  assert.match(take(settings, "function syncDestFormat("), /\$\("destTokenRow"\)\.hidden = email/);
  assert.match(html, /<div id="destTokenRow">/);
});

// ---- what the line under the box says

test("the line says whether a token is saved, and that it will go when removing was chosen", () => {
  const ctx = {};
  vm.runInNewContext(take(settings, "function tokenStateText(") + "; this.f = tokenStateText;", ctx);
  assert.equal(ctx.f(false, false), "No token saved.");
  assert.equal(ctx.f(true, false), "A token is saved. Leave the box empty to keep it.");
  assert.equal(ctx.f(true, true), "The saved token will be removed when you save.");
  assert.equal(ctx.f(false, true), "The saved token will be removed when you save.");
});

// ---- what is sent

test("a destination's save sends the typed token and the remove choice; the others in the list send neither, so they keep theirs", () => {
  const entry = take(settings, '$("destSave").onclick');
  assert.match(entry, /token: \$\("destToken"\)\.value\.trim\(\), clearToken: destClearToken/);
  const keep = settings.split("\n").find(l => l.startsWith("const destEntry"));
  assert.ok(keep && !/token/i.test(keep), "destEntry must not carry a token, or saving another destination would wipe it");
});

test("opening a destination clears the box and the remove choice, and shows the remove button only when one is saved", () => {
  const open = take(settings, "function openDestForm(");
  assert.match(open, /destClearToken = false/);
  assert.match(open, /\$\("destToken"\)\.value = ""/);
  assert.match(open, /\$\("destTokenClear"\)\.hidden = !\(d && d\.hasToken\)/);
});

test("choosing Remove token empties the box, says so, and hides the button until the form is saved", () => {
  const els = { destToken: { value: "typed" }, destTokenText: { textContent: "" }, destTokenClear: { hidden: false } };
  const ctx = { destClearToken: false, tokenStateText: (h, r) => (r ? "removing" : "kept") };
  ctx.$ = id => els[id];
  const src = settings.slice(settings.indexOf('$("destTokenClear").onclick'));
  const handler = src.slice(src.indexOf("=>") + 2, src.indexOf("};") + 1);
  vm.runInNewContext(`this.run = ()=>${handler}`, ctx);
  els.destTokenClear.onclick = null;
  ctx.run();
  assert.equal(ctx.destClearToken, true);
  assert.equal(els.destToken.value, "");
  assert.equal(els.destTokenText.textContent, "removing");
  assert.equal(els.destTokenClear.hidden, true);
});

test("the main Save can add a token to a saved webhook without its address, but still needs one when there is no webhook", () => {
  const save = take(settings, '$("notifySave").onclick');
  assert.match(save, /if \(!url && !\(token && webhookConfigured\)\)/);
  assert.match(save, /Paste a webhook URL first/);
  assert.match(save, /saveWebhookToken\(\{ token \}\)/);
  assert.match(save, /\$\("notifyToken"\)\.value = ""/);       // the token is not left sitting in the box
});

test("the dashboard remembers only whether a token is saved, never a token", () => {
  assert.match(core, /let webhookHasToken = false;/);
  assert.match(core, /webhookHasToken = !!data\.webhookHasToken;/);
  assert.doesNotMatch(core + settings, /webhookToken\b/);
});
