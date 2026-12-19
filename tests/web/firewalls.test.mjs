// The Firewalls card in Settings → Your network: its markup lines up with its script, and what it says for each state. The code is
// read from the dashboard (index.html and js/settings.js) and run against stand-in page elements.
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

const card = html.slice(html.indexOf('id="firewallsCard"'), html.indexOf('id="checksCard"'));
const ids = id => card.includes(`id="${id}"`);

test("every element the script reaches for is in the card", () => {
  const used = [...new Set([...js.matchAll(/\$\("(fw[A-Za-z]*)"\)/g)].map(m => m[1]))];
  assert.ok(used.length >= 12, "the card's script looks short");
  for (const id of used) assert.ok(ids(id), `$("${id}") has no element in the Firewalls card`);
  assert.ok(ids("firewallsCard"));
});

test("the card sits in Your network, after Network gear, and loads with the other settings", () => {
  const network = html.indexOf('<section class="set-sec" data-sec="network"');
  const gear = html.indexOf('id="gearCard"');
  const fw = html.indexOf('id="firewallsCard"');
  const appearance = html.indexOf('<section class="set-sec" data-sec="appearance"');
  assert.ok(network < gear && gear < fw && fw < appearance);
  assert.match(js, /loadGear\(\);\s+loadFirewalls\(\);/);
});

test("the token box is a password box that is never filled in, and the controls have labels", () => {
  assert.match(card, /id="fwToken" type="password"[^>]*autocomplete="new-password"/);
  assert.doesNotMatch(card, /id="fwToken"[^>]*value=/);
  for (const id of ["fwUrl", "fwToken", "fwMinutes", "fwKind", "fwOn"]) assert.match(card, new RegExp(`id="${id}"[^>]*aria-label="[^"]+"`), `${id} has no label`);
  assert.match(card, /Remove Firewalla/);                      // a button that names what it removes
  assert.match(card, /Read Only/);                             // and the card says which token to make
});

// ---- what the card shows

function run(state) {
  const els = new Proxy({}, { get(t, id) { return t[id] ??= { id, hidden: false, textContent: "", value: "", innerHTML: "", placeholder: "", title: "" }; } });
  const ctx = vm.createContext({
    $: id => els[id], document: { activeElement: null }, esc: s => String(s),
    setToggleState: (el, on) => { el.on = on; }, fmtAgo: () => "just now",
    fwAdding: null, fwCache: state,
  });
  vm.runInContext(take(js, "function renderFirewalls(") + ";globalThis.renderFirewalls = renderFirewalls;", ctx);
  vm.runInContext(`var $c = (typeof $ !== "undefined");`, ctx);
  return { els, render: () => ctx.renderFirewalls(), ctx };
}

const base = { available: [{ id: "firewalla", name: "Firewalla" }], devicesOn: true, alertsOn: true, intervals: [1, 5, 15] };
const source = (extra = {}) => ({ id: "firewalla", name: "Firewalla", configured: true, on: true, url: "https://mydomain.firewalla.net", hasToken: true, minutes: 5, state: "ok", detail: "3 online devices", at: "2026-12-19T12:00:00Z",
  alarms: false, alarmState: "off", alarmDetail: "", alarmAt: null, ...extra });

test("with nothing added it says so and offers to add one", () => {
  const { els, render } = run({ ...base, sources: [source({ configured: false, on: false, url: "", hasToken: false, state: "off", detail: "" })] });
  render();
  assert.equal(els.fwEmpty.hidden, false);
  assert.equal(els.fwAddRow.hidden, false);
  assert.equal(els.fwBox.hidden, true);
  assert.match(els.fwKind.innerHTML, /Firewalla/);
});

test("once added the box shows, the add row goes and a saved token is not shown", () => {
  const { els, render } = run({ ...base, sources: [source({ on: false, state: "off", detail: "" })] });
  render();
  assert.equal(els.fwBox.hidden, false);
  assert.equal(els.fwAddRow.hidden, true);
  assert.equal(els.fwEmpty.hidden, true);
  assert.equal(els.fwUrl.value, "https://mydomain.firewalla.net");
  assert.equal(els.fwToken.value, "");
  assert.match(els.fwToken.placeholder, /saved/);
  assert.equal(els.fwOn.on, false);
  assert.equal(els.fwStatus.textContent, "Off.");
  assert.match(els.fwMinutes.innerHTML, /<option value="5" selected>/);
});

test("on, it says what it read; on with the other switch off, what to do; and an error is called one", () => {
  let r = run({ ...base, sources: [source()] }); r.render();
  assert.match(r.els.fwStatus.textContent, /^On\. 3 online devices/);
  r = run({ ...base, devicesOn: false, sources: [source({ state: "waiting", detail: "" })] }); r.render();
  assert.match(r.els.fwStatus.textContent, /switch on Devices on other networks/);
  r = run({ ...base, sources: [source({ state: "error", detail: "Firewalla refused that token. Make a Read Only token under MSP Settings, MSP API, and paste it here again." })] }); r.render();
  assert.match(r.els.fwStatus.textContent, /^Problem: Firewalla refused that token/);
});

test("with no address or token saved, the switch says why it can't go on", () => {
  const { els, render } = run({ ...base, sources: [source({ on: false, url: "", hasToken: false, state: "off", detail: "" })] });
  render();
  assert.match(els.fwOn.title, /address and the token/);
  assert.match(els.fwToken.placeholder, /Read Only/);
});

test("the alarms switch says what it needs and what it read", () => {
  let r = run({ ...base, sources: [source()] }); r.render();
  assert.equal(r.els.fwAlarms.on, false);
  assert.equal(r.els.fwAlarmStatus.textContent, "Off.");
  r = run({ ...base, sources: [source({ alarms: true, on: false, state: "off", detail: "" })] }); r.render();
  assert.match(r.els.fwAlarmStatus.textContent, /switch Firewalla on/);
  r = run({ ...base, alertsOn: false, sources: [source({ alarms: true, alarmState: "waiting", alarmDetail: "Waiting for Gateway events, Threats to be switched on." })] }); r.render();
  assert.match(r.els.fwAlarmStatus.textContent, /switch on Gateway events and tick Threats/);
  r = run({ ...base, sources: [source({ alarms: true, alarmState: "ok", alarmDetail: "2 alarms in the last day", alarmAt: "2026-12-19T12:00:00Z" })] }); r.render();
  assert.equal(r.els.fwAlarms.on, true);
  assert.match(r.els.fwAlarmStatus.textContent, /^On\. 2 alarms in the last day/);
  r = run({ ...base, sources: [source({ alarms: true, alarmState: "error", alarmDetail: "Firewalla refused that token." })] }); r.render();
  assert.match(r.els.fwAlarmStatus.textContent, /^Problem: Firewalla refused that token/);
});

test("the alarms row says which alarms are left out and that old ones are not alerts", () => {
  assert.match(card, /id="fwAlarms"[^>]*aria-label="[^"]+"/);
  assert.match(card, /history, not alerts/);
  assert.match(card, /<em>Threats<\/em>/);
});
