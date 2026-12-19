// An Activity alert that was about one device: it has a Show device button, an alert about nobody in particular doesn't, and pressing it
// opens that device. The code is read from the dashboard (js/activity.js) and run.
// Run from the repo root:
//
//   node --test tests/web/*.test.mjs
import { test } from "node:test";
import assert from "node:assert/strict";
import { readFileSync } from "node:fs";
import vm from "node:vm";

const act = readFileSync("BAMF/wwwroot/js/activity.js", "utf8");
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

function render(alerts, role = "admin") {
  const els = new Proxy({}, { get(t, id) { return t[id] ??= { id, hidden: false, innerHTML: "", textContent: "" }; } });
  const ctx = vm.createContext({ $: id => els[id], alertsCache: alerts, role, escCache: null, fmtAgo: () => "1 min ago", newNote: () => "", isNewOnActivity: () => false });
  vm.runInContext([take(core, "function esc("), take(act, "function renderAlertsCard("), "globalThis.go = renderAlertsCard;"].join(";\n"), ctx);
  ctx.go();
  return els.alertsBody.innerHTML;
}

const alert = (extra = {}) => ({ at: "2026-12-19T12:00:00Z", kind: "security", title: "Firewalla raised an alarm: Open port", detail: "Port 3389 opened. Device: Lounge TV (192.168.1.11).", key: "k1", hostId: 0, ...extra });

test("an alert about one device has a Show device button for it, and one about nobody has none", () => {
  const html = render([alert({ hostId: 7 }), alert({ title: "A rule fired", key: "k2" })]);
  assert.equal((html.match(/data-host="7"/g) || []).length, 1);
  assert.equal((html.match(/Show device/g) || []).length, 1);
  assert.match(html, /<button type="button" class="toggle ack-btn" data-host="7"[^>]*>Show device<\/button>/);
});

test("the button is there for a viewer too, since opening a device changes nothing, and a name in an alert can't become markup", () => {
  assert.match(render([alert({ hostId: 9 })], "viewer"), /data-host="9"/);
  const html = render([alert({ hostId: 3, detail: "<img src=x onerror=alert(1)>" })]);
  assert.doesNotMatch(html, /<img/);
  assert.match(html, /&lt;img/);
});

test("pressing it opens the device, and the acknowledge button still does what it did", () => {
  const handler = act.slice(act.indexOf('$("alertsBody").addEventListener("click"'), act.indexOf('$("alertsAckAll").onclick'));
  assert.match(handler, /closest\("\[data-ack\]"\)[\s\S]*ackAlerts\(\{ key: b\.dataset\.ack \}\)/);
  assert.match(handler, /closest\("\[data-host\]"\)[\s\S]*jumpToHost\(Number\(d\.dataset\.host\)\)/);
  // The handler, run: a click on a Show device button asks for that device; one on Acknowledge asks to acknowledge.
  let opened = null, acked = null;
  let listener;
  const body = { addEventListener: (_, f) => { listener = f; } };
  const ctx = vm.createContext({ $: id => (id === "alertsBody" ? body : { }), jumpToHost: n => { opened = n; }, ackAlerts: o => { acked = o; } });
  vm.runInContext(handler.replace(/\$\("alertsAckAll"\)[\s\S]*$/, ""), ctx);
  const target = attr => ({ closest: sel => (sel === `[data-${attr.name}]` ? { dataset: { [attr.name]: attr.value } } : null) });
  listener({ target: target({ name: "host", value: "12" }) });
  assert.equal(opened, 12);
  listener({ target: target({ name: "ack", value: "k1" }) });
  assert.deepEqual(JSON.parse(JSON.stringify(acked)), { key: "k1" });
});
