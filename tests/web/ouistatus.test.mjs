// Settings → System → Vendor names: what the status line says in each state, and that the row and its button are there. The code is
// read from the dashboard (index.html and js/settings.js) and run.
// Run from the repo root:
//
//   node --test tests/web/*.test.mjs
import { test } from "node:test";
import assert from "node:assert/strict";
import { readFileSync } from "node:fs";
import vm from "node:vm";

const html = readFileSync("BAMF/wwwroot/index.html", "utf8");
const js = readFileSync("BAMF/wwwroot/js/settings.js", "utf8");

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

const ctx = vm.createContext({ fmtAgo: iso => "2 days ago" });
vm.runInContext(take(js, "function ouiLine(") + ";globalThis.ouiLine = ouiLine;", ctx);
const line = o => ctx.ouiLine(o);
const base = { source: "registry", entries: 40751, updatedAt: "2026-12-17T10:00:00Z", lastAttempt: "2026-12-17T10:00:00Z", lastError: null, busy: false, auto: true };

test("a fetched registry says how many vendors and how old", () => {
  assert.equal(line(base), "40,751 vendors, fetched 2 days ago.");
});

test("before the full list arrives it says so, and what BAMF is doing about it", () => {
  assert.match(line({ ...base, source: "built-in", entries: 57, updatedAt: null }), /^Only the short built-in list of 57 vendors so far\. BAMF is fetching the full list in the background and tries again if that fails\.$/);
  assert.match(line({ ...base, source: "built-in", entries: 57, updatedAt: null, auto: false }), /Automatic download is off: press Refresh now/);
});

test("a failure is shown with its reason, with or without a list in hand", () => {
  const failed = { ...base, source: "built-in", entries: 57, updatedAt: null, lastError: "Connection reset by peer" };
  assert.match(line(failed), /The last try 2 days ago failed: Connection reset by peer$/);
  assert.match(line({ ...base, lastError: "Connection reset by peer" }), /^40,751 vendors, fetched 2 days ago\. The last try 2 days ago failed: Connection reset by peer$/);
});

test("while it downloads it says so, and nothing is shown before the first answer", () => {
  assert.match(line({ ...base, busy: true }), /^Downloading/);
  assert.equal(line(null), "");
});

test("the row is in the System card, its button names what it does, and it is loaded with the other settings", () => {
  const system = html.slice(html.indexOf('<section class="set-sec" data-sec="system"'), html.indexOf('id="heartbeatCard"'));
  assert.match(system, /Vendor names/);
  assert.match(system, /id="setOuiRefresh">Refresh now</);
  assert.match(system, /id="setOuiStatus"/);
  assert.match(system, /AutoDownloadOui/);
  assert.match(js, /loadFirewalls\(\);\s+loadOui\(\);/);
});
