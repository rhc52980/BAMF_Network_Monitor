// Firewall events (syslog) on the dashboard: the script's elements are all in the page, it is loaded after the watchlists' (it borrows two helpers) and called from
// Settings, and what the card says about the listener, a missing sender and the counts is right. Read from the dashboard's own files (js/syslog.js, index.html).
// Run from the repo root:
//
//   node --test tests/web/*.test.mjs
import { test } from "node:test";
import assert from "node:assert/strict";
import { readFileSync } from "node:fs";
import vm from "node:vm";

const js = readFileSync("BAMF/wwwroot/js/syslog.js", "utf8");
const html = readFileSync("BAMF/wwwroot/index.html", "utf8");
const css = readFileSync("BAMF/wwwroot/css/dashboard.css", "utf8");

function take(start) {
  const i = js.indexOf(start);
  assert.notEqual(i, -1, `no "${start}" in js/syslog.js`);
  let depth = 0;
  for (let j = js.indexOf("{", i); j < js.length; j++) {
    if (js[j] === "{") depth++;
    else if (js[j] === "}" && --depth === 0) return js.slice(i, j + 1);
  }
  throw new Error(`"${start}" never closes`);
}

// The two helpers it borrows from watchlists.js, as plain as they are there.
const ctx = vm.createContext({ wlWhen: iso => "at " + iso, wlCount: (n, one, many) => `${n} ${n === 1 ? one : many}` });
vm.runInContext(`let slFormError = "";\n${take("function slStatusText")}\n${take("function slProblem")}\n${take("function slStatsText")}`, ctx);
const call = (fn, ...a) => vm.runInContext(fn, ctx)(...a);
const state = (o = {}) => ({ enabled: true, listening: true, error: null, port: 5514, since: "2026-12-30T12:00:00Z", allow: ["192.168.1.1"],
  stats: { received: 0, refused: 0, lastRefused: null, rateLimited: 0, notUnderstood: 0, passed: 0, blocks: 0, noDevice: 0, overflow: 0 }, ...o });

test("every element the script looks for is in the page exactly once", () => {
  const ids = new Set([...js.matchAll(/\$\("([A-Za-z0-9]+)"\)/g)].map(m => m[1]));
  assert.ok(ids.size >= 10);
  for (const id of ids) assert.equal([...html.matchAll(new RegExp(`id="${id}"`, "g"))].length, 1, `#${id} should be in index.html exactly once`);
});

test("the script is loaded after the watchlists' and the Settings page loads it", () => {
  assert.ok(html.indexOf('src="js/syslog.js"') > html.indexOf('src="js/watchlists.js"'));
  assert.match(readFileSync("BAMF/wwwroot/js/settings.js", "utf8"), /loadSyslog\(\);/);
});

test("the card says it is off by default, that only blocks are kept, and that BAMF listens only while it is on", () => {
  assert.match(html, /Off by default/);
  assert.match(html, /<strong>blocked<\/strong>/);
  assert.match(html, /keeps no log lines/);
  assert.match(html, /listens only while this is on/);
  assert.match(html, /Only the addresses you list can send/);
});

test("the status line says whether it is off, could not start, is waiting for a sender, or is listening", () => {
  assert.equal(call("slStatusText", state({ enabled: false, listening: false })), "Off.");
  assert.match(call("slStatusText", state({ error: "Port 5514 is already in use." , listening: false })), /couldn't start listening/);
  assert.match(call("slStatusText", state({ listening: false })), /Starting/);
  assert.match(call("slStatusText", state({ allow: [] })), /no sender is listed, so every line is refused/);
  assert.equal(call("slStatusText", state()), "Listening on UDP port 5514, since at 2026-12-30T12:00:00Z.");
});

test("the warning gives the listener's own reason, asks for a sender, and names an address that is refused", () => {
  assert.equal(call("slProblem", state()), "");
  assert.equal(call("slProblem", state({ enabled: false, listening: false, error: "ignored while off" })), "");
  assert.equal(call("slProblem", state({ error: "Port 5514 is already in use by something else on this computer. Choose another port.", listening: false })),
    "Port 5514 is already in use by something else on this computer. Choose another port.");
  assert.match(call("slProblem", state({ allow: [] })), /Add the address your firewall sends from/);
  const refused = state({ stats: { ...state().stats, refused: 4, received: 0, lastRefused: "192.168.1.99" } });
  assert.match(call("slProblem", refused), /not from a listed sender: the last line came from 192\.168\.1\.99/);
  const mixed = state({ stats: { ...state().stats, refused: 4, received: 10, lastRefused: "192.168.1.99" } });
  assert.equal(call("slProblem", mixed), "");                              // it is receiving from the firewall too: no need to nag
  vm.runInContext('slFormError = "Choose a port between 1 and 65535."', ctx);
  assert.equal(call("slProblem", state()), "Choose a port between 1 and 65535.");
  vm.runInContext('slFormError = ""', ctx);
});

test("the counts say what was kept and what was not, in words, and show nothing while it is off", () => {
  assert.equal(call("slStatsText", state({ enabled: false, listening: false })), "");
  assert.equal(call("slStatsText", state()), "0 lines received · 0 blocks kept.");
  const s = state({ stats: { received: 1200, refused: 3, lastRefused: null, rateLimited: 2, notUnderstood: 40, passed: 1100, blocks: 1, noDevice: 7, overflow: 5 } });
  const text = call("slStatsText", s);
  assert.match(text, /1200 lines received/);
  assert.match(text, /1 block kept/);
  assert.match(text, /1100 allowed packets skipped/);
  assert.match(text, /40 not understood/);
  assert.match(text, /7 from addresses that aren't one of your devices/);
  assert.match(text, /3 refused/);
  assert.match(text, /2 dropped \(too many a second\)/);
  assert.match(text, /5 dropped \(too many different blocks at once\)/);
});

test("the empty states say what goes there and how to fill it", () => {
  assert.match(js, /Nothing blocked yet\. Each time your firewall blocks one of your devices/);
  assert.match(js, /Switch this on and point your firewall's remote logging here/);
  assert.match(js, /None yet\./);
});

test("the card wraps on a phone: the controls can wrap and the textarea can shrink", () => {
  assert.match(css, /#syslogSetCard \.set-field \{ flex-wrap: wrap; \}/);
  assert.match(css, /#syslogSetCard \.tl-in \{[^}]*min-width: 0/);
  assert.match(css, /\.sl-raw \{[^}]*overflow-wrap: anywhere/);
});

test("the switch, the alert switch and the save button are buttons with names, and the number has a label", () => {
  assert.match(html, /id="setSyslog" aria-label="Listen for firewall events"/);
  assert.match(html, /id="setSyslogAlert" aria-label="Alert when a device is blocked"/);
  assert.match(html, /id="syslogPort" type="number"[^>]*aria-label="UDP port to listen on"/);
  assert.match(html, /id="syslogAllow"[^>]*aria-label="Addresses allowed to send"/);
});
