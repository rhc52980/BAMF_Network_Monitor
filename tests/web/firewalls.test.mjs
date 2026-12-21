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
  const used = [...new Set([...js.matchAll(/\$\("((?:fw|opn|pf)[A-Za-z]*)"\)/g)].map(m => m[1]))];
  assert.ok(used.length >= 33, "the card's script looks short");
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
  const els = new Proxy({}, { get(t, id) { return t[id] ??= { id, hidden: false, textContent: "", value: "", innerHTML: "", placeholder: "", title: "", querySelectorAll: () => [] }; } });
  const ctx = vm.createContext({
    $: id => els[id], document: { activeElement: null }, esc: s => String(s),
    setToggleState: (el, on) => { el.on = on; }, fmtAgo: () => "just now", dispName: h => h.name, hosts: [],
    fwAdding: null, fwCache: state,
  });
  vm.runInContext([take(js, "function renderFirewalls("), take(js, "function renderFirewalla("), take(js, "function renderOpnsense("), take(js, "function renderPfsense("), take(js, "function fwReadLine("), take(js, "function fwCtyLabel("), take(js, "function fwLimitSplit("), ["const fwLimitBytes", "const fwLimitText"].map(start => js.split("\n").find(l => l.startsWith(start)).trim()).join("\n"), take(js, "function renderFwCountryLimits("), "function renderFwCtyPicker() {}", take(js, "function renderFwCountries("),
    "globalThis.renderFirewalls = renderFirewalls;"].join(";\n"), ctx);
  vm.runInContext(`var $c = (typeof $ !== "undefined");`, ctx);
  return { els, render: () => ctx.renderFirewalls(), ctx };
}

const base = { available: [{ id: "firewalla", name: "Firewalla" }], devicesOn: true, alertsOn: true, intervals: [1, 5, 15] };
const source = (extra = {}) => ({ id: "firewalla", name: "Firewalla", configured: true, on: true, url: "https://mydomain.firewalla.net", hasToken: true, minutes: 5, state: "ok", detail: "3 online devices", at: "2026-12-19T12:00:00Z",
  alarms: false, alarmState: "off", alarmDetail: "", alarmAt: null, names: false, nameState: "off", nameDetail: "", nameAt: null, totals: false, totalState: "off", totalDetail: "", totalAt: null, ...extra });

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

// ---- OPNsense

const opn = (extra = {}) => ({ id: "opnsense", name: "OPNsense", configured: true, on: true, fromRouterImport: false, url: "https://192.168.1.1", hasKey: true, hasSecret: true, verify: false,
  state: "ok", detail: "42 ARP entries", at: "2026-12-19T12:00:00Z", ...extra });
const both = [{ id: "firewalla", name: "Firewalla" }, { id: "opnsense", name: "OPNsense" }];

test("both kinds are offered, and one that is added goes from the list", () => {
  let r = run({ ...base, available: both, sources: [source({ configured: false, on: false, url: "", hasToken: false, state: "off", detail: "" }), opn({ configured: false, on: false, url: "", hasKey: false, hasSecret: false, state: "off", detail: "" })] });
  r.render();
  assert.equal(r.els.fwAddRow.hidden, false);
  assert.match(r.els.fwKind.innerHTML, /value="firewalla"/);
  assert.match(r.els.fwKind.innerHTML, /value="opnsense"/);
  assert.equal(r.els.fwEmpty.hidden, false);
  assert.equal(r.els.opnBox.hidden, true);
  r = run({ ...base, available: both, sources: [source(), opn()] }); r.render();
  assert.equal(r.els.fwAddRow.hidden, true);
  assert.equal(r.els.fwBox.hidden, false);
  assert.equal(r.els.opnBox.hidden, false);
  r = run({ ...base, available: both, sources: [source({ configured: false, on: false, url: "", hasToken: false }), opn()] }); r.render();
  assert.equal(r.els.fwBox.hidden, true);
  assert.equal(r.els.opnBox.hidden, false);
  assert.doesNotMatch(r.els.fwKind.innerHTML, /value="opnsense"/);
  assert.match(r.els.fwKind.innerHTML, /value="firewalla"/);
});

test("OPNsense shows its state and never a saved key or secret", () => {
  let r = run({ ...base, available: both, sources: [opn({ on: false, state: "off", detail: "" })] }); r.render();
  assert.equal(r.els.opnStatus.textContent, "Off.");
  assert.equal(r.els.opnUrl.value, "https://192.168.1.1");
  assert.equal(r.els.opnKey.value, "");
  assert.equal(r.els.opnSecret.value, "");
  assert.match(r.els.opnKey.placeholder, /saved/);
  assert.match(r.els.opnSecret.placeholder, /saved/);
  r = run({ ...base, available: both, sources: [opn()] }); r.render();
  assert.match(r.els.opnStatus.textContent, /^On\. 42 ARP entries/);
  r = run({ ...base, available: both, sources: [opn({ state: "error", detail: "OPNsense refused the API key for its ARP table." })] }); r.render();
  assert.match(r.els.opnStatus.textContent, /^Problem: OPNsense refused the API key/);
  r = run({ ...base, available: both, sources: [opn({ on: true, state: "waiting", detail: "Waiting for Devices on other networks or Gateway events to be switched on.", at: null })] }); r.render();
  assert.match(r.els.opnStatus.textContent, /Waiting for Devices on other networks or Gateway events/);
  r = run({ ...base, available: both, sources: [opn({ on: false, hasKey: false, hasSecret: false })] }); r.render();
  assert.match(r.els.opnOn.title, /API key and the secret/);
  assert.match(r.els.opnKey.placeholder, /API key/);
});

test("a login that comes from Router import is said so, and there is nothing here to remove", () => {
  const r = run({ ...base, available: both, sources: [opn({ fromRouterImport: true })] }); r.render();
  assert.equal(r.els.opnNote.hidden, false);
  assert.match(r.els.opnNote.textContent, /Router import \(https:\/\/192\.168\.1\.1\)/);
  assert.equal(r.els.opnRemove.hidden, true);
  const own = run({ ...base, available: both, sources: [opn()] }); own.render();
  assert.equal(own.els.opnNote.hidden, true);
  assert.equal(own.els.opnRemove.hidden, false);
});

test("the OPNsense row is honest about what it reads and keeps its secret out of sight", () => {
  const box = html.slice(html.indexOf('id="opnBox"'), html.indexOf('id="checksCard"'));
  assert.match(box, /id="opnKey" type="password"[^>]*autocomplete="new-password"/);
  assert.match(box, /id="opnSecret" type="password"[^>]*autocomplete="new-password"/);
  assert.doesNotMatch(box, /id="op(nKey|nSecret)"[^>]*value=/);
  for (const id of ["opnUrl", "opnKey", "opnSecret", "opnOn"]) assert.match(box, new RegExp(`id="${id}"[^>]*aria-label="[^"]+"`), `${id} has no label`);
  assert.match(box, /Remove OPNsense/);
  assert.match(box, /never shown again/);
  assert.match(box, /Router import/);                 // names still come from there
});

// ---- Firewalla's device names

test("the names switch says what it needs and what it read, and needs nothing about other networks", () => {
  let r = run({ ...base, devicesOn: false, sources: [source()] }); r.render();
  assert.equal(r.els.fwNames.on, false);
  assert.equal(r.els.fwNameStatus.textContent, "Off.");
  r = run({ ...base, devicesOn: false, sources: [source({ names: true, nameState: "ok", nameDetail: "31 device names", nameAt: "2026-12-19T12:00:00Z" })] }); r.render();
  assert.equal(r.els.fwNames.on, true);
  assert.match(r.els.fwNameStatus.textContent, /^On\. 31 device names/);            // Devices on other networks being off doesn't hold it up
  r = run({ ...base, sources: [source({ names: true, on: false, state: "off", detail: "" })] }); r.render();
  assert.match(r.els.fwNameStatus.textContent, /switch Firewalla on/);
  r = run({ ...base, sources: [source({ names: true, nameState: "error", nameDetail: "Firewalla refused that token." })] }); r.render();
  assert.match(r.els.fwNameStatus.textContent, /^Problem: Firewalla refused that token/);
});

test("the names row says they never replace a name and where they can be copied", () => {
  assert.match(card, /id="fwNames"[^>]*aria-label="[^"]+"/);
  assert.match(card, /never in place of either/);
  assert.match(card, /doesn't need <em>Devices on other networks<\/em>/);
  assert.match(card, /Use as names for unnamed devices/);
});

test("the router names card says a Firewalla can supply names, and what it says when only Firewalla has", () => {
  const routerCard = html.slice(html.indexOf('id="routerCard"'), html.indexOf('id="routerApply"'));
  assert.match(routerCard, /A Firewalla added under Firewalls can/);
  const ctx = vm.createContext({ $: id => (els[id] ??= { textContent: "", disabled: false }), hosts: [{ routerName: "TV" }, { routerName: "Echo" }, {}], fmtAgo: () => "ago" });
  const els = {};
  vm.runInContext(take(js, "function renderRouterImport("), ctx);
  ctx.renderRouterImport({ enabled: false });
  assert.match(els.routerStatus.textContent, /^2 devices have a name from Firewalla or an earlier import\. Router import isn't set up/);
  assert.equal(els.routerApply.disabled, false);
  ctx.hosts.splice(0, 2);
  ctx.renderRouterImport({ enabled: false });
  assert.match(els.routerStatus.textContent, /^Router import isn't set up/);
});

// ---- Firewalla's bandwidth totals

test("the totals switch says what it read, and needs nothing about other networks", () => {
  let r = run({ ...base, devicesOn: false, sources: [source()] }); r.render();
  assert.equal(r.els.fwTotals.on, false);
  assert.equal(r.els.fwTotalStatus.textContent, "Off.");
  r = run({ ...base, devicesOn: false, sources: [source({ totals: true, totalState: "ok", totalDetail: "31 devices moved data in the last 24 hours", totalAt: "2026-12-19T12:00:00Z" })] }); r.render();
  assert.equal(r.els.fwTotals.on, true);
  assert.match(r.els.fwTotalStatus.textContent, /^On\. 31 devices moved data in the last 24 hours/);
  r = run({ ...base, sources: [source({ totals: true, on: false, state: "off", detail: "" })] }); r.render();
  assert.match(r.els.fwTotalStatus.textContent, /switch Firewalla on/);
  r = run({ ...base, sources: [source({ totals: true, totalState: "error", totalDetail: "Firewalla refused that token." })] }); r.render();
  assert.match(r.els.fwTotalStatus.textContent, /^Problem: Firewalla refused that token/);
});

test("the totals row says it is a day's total, kept apart from Top talkers, and where it shows", () => {
  assert.match(card, /id="fwTotals"[^>]*aria-label="[^"]+"/);
  assert.match(card, /rolling day's total, not a live rate/);
  assert.match(card, /doesn't need <em>Devices on other networks<\/em>/);
  assert.match(html, /id="fwTotalsCard" hidden/);
  assert.match(html, /<span id="fwTotalsTitle">Bandwidth, last 24 hours<\/span>/);
  assert.match(readFileSync("BAMF/wwwroot/js/devices.js", "utf8"), /loadFwTotals\(\);/);
});

function activity(cache) {
  const els = new Proxy({}, { get(t, id) { return t[id] ??= { id, hidden: false, textContent: "", innerHTML: "", children: [], style: {}, appendChild(c) { this.children.push(c); },
    buttons: ["1", "7", "30"].map(n => ({ dataset: { days: n }, pressed: null, setAttribute(k, v) { if (k === "aria-pressed") this.pressed = v; } })), querySelectorAll() { return this.buttons; } }; } });
  const act = readFileSync("BAMF/wwwroot/js/activity.js", "utf8");
  const core = readFileSync("BAMF/wwwroot/js/core.js", "utf8");
  const ctx = vm.createContext({ $: id => els[id], fwTotalsCache: cache, fmtAgo: () => "1 min ago", jumpToHost: () => {}, Math,
    document: { createElement: () => ({ className: "", innerHTML: "", style: {}, set onclick(f) { this._click = f; } }) } });
  vm.runInContext([take(core, "function esc("), "const fmtBytes = " + core.match(/const fmtBytes = ([^\n]+)/)[1], take(act, "function fwSpanText("), take(act, "function renderFwTotalsCard("), "globalThis.render = renderFwTotalsCard;"].join(";\n"), ctx);
  return { els, render: () => ctx.render() };
}
const day = (extra = {}) => ({ enabled: true, history: false, days: 1, daysRecorded: 0, since: null, at: "2026-12-19T12:00:00Z", count: 30, down: 5_000_000_000, up: 1_000_000_000,
  devices: [{ mac: "AA:BB:CC:00:00:01", hostId: 7, name: "Living room TV", ip: "192.168.1.11", down: 3_000_000_000, up: 200_000_000 },
            { mac: "AA:BB:CC:00:00:02", hostId: 0, name: "<b>Laptop</b>", ip: "", down: 500_000_000, up: 900_000_000 }], ...extra });

test("the Activity card is not there when totals are off and says it is waiting before the first read", () => {
  let a = activity({ enabled: false }); a.render();
  assert.equal(a.els.fwTotalsCard.hidden, true);
  a = activity(null); a.render();
  assert.equal(a.els.fwTotalsCard.hidden, true);
  a = activity({ enabled: true, history: false, days: 1, at: null, count: 0, down: 0, up: 0, devices: [] }); a.render();
  assert.equal(a.els.fwTotalsCard.hidden, false);
  assert.match(a.els.fwTotalsSub.textContent, /Waiting for the first read from Firewalla/);
});

test("the Activity card lists the busiest first, scaled to the busiest, says what the figures are, and keeps a name from becoming markup", () => {
  const a = activity(day()); a.render();
  assert.equal(a.els.fwTotalsCard.hidden, false);
  assert.match(a.els.fwTotalsSub.textContent, /^30 devices moved data in the last 24 hours: 5.00 GB down, 1.00 GB up, as Firewalla counted it\. Read 1 min ago\./);
  const rows = a.els.fwTotalsBody.children;
  assert.equal(rows.length, 2);
  assert.match(rows[0].innerHTML, /Living room TV/);
  assert.match(rows[0].innerHTML, /width:100%/);                                         // the busiest fills the bar
  assert.match(rows[1].innerHTML, /width:44%/);                                          // 1.4 GB against 3.2 GB
  assert.match(rows[0].innerHTML, /\u2193 3.00 GB \u2191 200.0 MB/);
  assert.doesNotMatch(rows[1].innerHTML, /<b>Laptop/);                                    // escaped
  assert.match(rows[1].innerHTML, /&lt;b&gt;Laptop/);
  assert.match(a.els.fwTotalsNote.textContent, /busiest 2 of 30/);
  assert.match(a.els.fwTotalsNote.textContent, /Down is what the device received/);
});

test("the day chips only show while a history is kept, say which range is on, and the title follows it", () => {
  let a = activity(day()); a.render();
  assert.equal(a.els.fwTotalsRange.hidden, true);                                          // no history: the card is as it was
  assert.equal(a.els.fwTotalsTitle.textContent, "Bandwidth, last 24 hours");
  a = activity(day({ history: true, days: 7, daysRecorded: 7, since: "2026-12-13" })); a.render();
  assert.equal(a.els.fwTotalsRange.hidden, false);
  assert.deepEqual(a.els.fwTotalsRange.buttons.map(b => b.pressed), ["false", "true", "false"]);
  assert.equal(a.els.fwTotalsTitle.textContent, "Bandwidth, last 7 days");
  assert.match(a.els.fwTotalsSub.textContent, /^30 devices moved data in the last 7 days: /);
  assert.doesNotMatch(a.els.fwTotalsNote.textContent, /Only \d+ of/);                      // a full span has nothing to apologise for
});

test("a span that isn't full yet says how many days it has, and a day nobody read is a gap, not zero", () => {
  let a = activity(day({ history: true, days: 30, daysRecorded: 1, since: "2026-12-19" })); a.render();
  assert.match(a.els.fwTotalsSub.textContent, /moved data in the 1 day kept so far: /);
  assert.match(a.els.fwTotalsNote.textContent, /Only 1 of the last 30 days have a reading, the first from 2026-12-19; a day BAMF wasn't reading isn't counted\./);
  a = activity(day({ history: true, days: 7, daysRecorded: 3, since: "2026-12-17" })); a.render();
  assert.match(a.els.fwTotalsSub.textContent, /the 3 days kept so far/);
});

test("before the first day is kept the card says so and doesn't show an empty list", () => {
  const a = activity(day({ history: true, days: 7, daysRecorded: 0, count: 0, down: 0, up: 0, devices: [] })); a.render();
  assert.equal(a.els.fwTotalsCard.hidden, false);
  assert.match(a.els.fwTotalsSub.textContent, /The history starts with the next reading\. Come back in a few days\./);
  assert.equal(a.els.fwTotalsBody.children.length, 0);
  assert.doesNotMatch(a.els.fwTotalsBody.innerHTML, /counted no traffic/);
});

test("the history row is a switch with a name, says it only counts days it was reading, and what the switch does", () => {
  assert.match(card, /id="fwTotalsHistory"[^>]*aria-label="[^"]+"/);
  assert.match(card, /a day BAMF wasn't reading stays a gap and is never filled in with zero/);
  assert.match(card, /Needs Bandwidth totals/);
  const act = readFileSync("BAMF/wwwroot/js/activity.js", "utf8");
  assert.match(act, /localStorage\.setItem\(FW_DAYS_KEY/);                                // the chosen span is remembered
  assert.match(act, /\/api\/firewalls\/totals\?days=/);
  for (const n of ["1", "7", "30"]) assert.match(html, new RegExp(`data-days="${n}" aria-pressed=`));
  assert.match(html, /id="fwTotalsRange" role="group" aria-label="[^"]+"/);
});

test("the history switch says how many days it has kept, and what it is waiting for", () => {
  let r = run({ ...base, sources: [source({ totals: true })] }); r.render();
  assert.equal(r.els.fwTotalsHistory.on, false);
  assert.equal(r.els.fwTotalsHistoryStatus.textContent, "Off.");
  r = run({ ...base, sources: [source({ totals: true, totalsHistory: true, totalsHistoryDays: 3 })] }); r.render();
  assert.equal(r.els.fwTotalsHistory.on, true);
  assert.equal(r.els.fwTotalsHistoryStatus.textContent, "On. 3 days kept so far.");
  r = run({ ...base, sources: [source({ totals: true, totalsHistory: true, totalsHistoryDays: 1 })] }); r.render();
  assert.equal(r.els.fwTotalsHistoryStatus.textContent, "On. 1 day kept so far.");
  r = run({ ...base, sources: [source({ totals: true, totalsHistory: true, totalsHistoryDays: 0 })] }); r.render();
  assert.match(r.els.fwTotalsHistoryStatus.textContent, /^On\. Nothing kept yet/);
  r = run({ ...base, sources: [source({ totals: false, totalsHistory: true })] }); r.render();
  assert.match(r.els.fwTotalsHistoryStatus.textContent, /switch on Bandwidth totals/);
  assert.match(r.els.fwTotalsHistory.title, /Bandwidth totals first/);
});

// ---- pfSense

const pf = (extra = {}) => ({ id: "pfsense", name: "pfSense", configured: true, on: true, fromRouterImport: false, url: "https://192.168.1.1", hasKey: true, verify: false,
  state: "ok", detail: "42 online devices", at: "2026-12-19T12:00:00Z", ...extra });
const three = [{ id: "firewalla", name: "Firewalla" }, { id: "opnsense", name: "OPNsense" }, { id: "pfsense", name: "pfSense" }];

test("pfSense is offered with the others, shows once added, and leaves the list", () => {
  let r = run({ ...base, available: three, sources: [pf({ configured: false, on: false, url: "", hasKey: false, state: "off", detail: "" })] }); r.render();
  assert.match(r.els.fwKind.innerHTML, /value="pfsense"/);
  assert.equal(r.els.pfBox.hidden, true);
  assert.equal(r.els.fwEmpty.hidden, false);
  r = run({ ...base, available: three, sources: [pf()] }); r.render();
  assert.equal(r.els.pfBox.hidden, false);
  assert.equal(r.els.fwEmpty.hidden, true);
  assert.doesNotMatch(r.els.fwKind.innerHTML, /value="pfsense"/);
  assert.match(r.els.fwKind.innerHTML, /value="firewalla"/);
});

test("pfSense shows its state, waits on the other-networks switch, and never a saved key", () => {
  let r = run({ ...base, available: three, sources: [pf({ on: false, state: "off", detail: "" })] }); r.render();
  assert.equal(r.els.pfStatus.textContent, "Off.");
  assert.equal(r.els.pfUrl.value, "https://192.168.1.1");
  assert.equal(r.els.pfKey.value, "");
  assert.match(r.els.pfKey.placeholder, /saved/);
  r = run({ ...base, available: three, sources: [pf()] }); r.render();
  assert.match(r.els.pfStatus.textContent, /^On\. 42 online devices/);
  r = run({ ...base, devicesOn: false, available: three, sources: [pf({ state: "waiting", detail: "", at: null })] }); r.render();
  assert.match(r.els.pfStatus.textContent, /switch on Devices on other networks/);
  r = run({ ...base, available: three, sources: [pf({ state: "error", detail: "pfSense refused that API key." })] }); r.render();
  assert.match(r.els.pfStatus.textContent, /^Problem: pfSense refused that API key/);
  r = run({ ...base, available: three, sources: [pf({ on: false, hasKey: false })] }); r.render();
  assert.match(r.els.pfOn.title, /address and the API key/);
  assert.match(r.els.pfKey.placeholder, /API key/);
});

test("a pfSense login that comes from Router import is said so, and there is nothing here to remove", () => {
  const r = run({ ...base, available: three, sources: [pf({ fromRouterImport: true })] }); r.render();
  assert.equal(r.els.pfNote.hidden, false);
  assert.match(r.els.pfNote.textContent, /Router import \(https:\/\/192\.168\.1\.1\)/);
  assert.equal(r.els.pfRemove.hidden, true);
  const own = run({ ...base, available: three, sources: [pf()] }); own.render();
  assert.equal(own.els.pfNote.hidden, true);
  assert.equal(own.els.pfRemove.hidden, false);
});

test("the pfSense row says it needs the community package, what the key may do, and why a wrong key is waited out", () => {
  const box = html.slice(html.indexOf('id="pfBox"'), html.indexOf('id="checksCard"'));
  assert.match(box, /id="pfKey" type="password"[^>]*autocomplete="new-password"/);
  assert.doesNotMatch(box, /id="pfKey"[^>]*value=/);
  for (const id of ["pfUrl", "pfKey", "pfOn"]) assert.match(box, new RegExp(`id="${id}"[^>]*aria-label="[^"]+"`), `${id} has no label`);
  assert.match(box, /pfSense REST API package<\/strong>, a community add-on/);
  assert.match(box, /privileges of the user who makes it/);
  assert.match(box, /waits 15 minutes/);
  assert.match(box, /Remove pfSense/);
  assert.match(box, /never shown again/);
  assert.match(html, /a pfSense firewall or a Firewalla \(the last three are added under/);        // and the other-networks hint says so
});

// ---- when it was last really read

const ago = sec => new Date(Date.now() - sec * 1000).toISOString();

test("each firewall says when it was last read, in words, and says so when it never has been", () => {
  let r = run({ ...base, sources: [source({ lastRead: ago(120), alarmsLastRead: null, every: 300 })] }); r.render();
  assert.equal(r.els.fwRead.textContent, "Last read from Firewalla: just now, about every 5 minutes.");
  r = run({ ...base, sources: [source({ lastRead: null, every: 300 })] }); r.render();
  assert.equal(r.els.fwRead.textContent, "Not read from Firewalla yet.");
  r = run({ ...base, sources: [source({ lastRead: ago(30), every: 60 })] }); r.render();
  assert.match(r.els.fwRead.textContent, /about every minute\.$/);
});

test("a read that is long overdue is called a problem and points at the status line, not a fine one", () => {
  let r = run({ ...base, sources: [source({ lastRead: ago(3 * 3600), every: 300 })] }); r.render();
  assert.match(r.els.fwRead.textContent, /^Last good read from Firewalla: just now\. It should be about every 5 minutes, so something is wrong: see the status above\./);
  // A 15-minute Firewalla is not overdue after 20 minutes; a one-minute source is after ten.
  r = run({ ...base, sources: [source({ lastRead: ago(20 * 60), every: 900 })] }); r.render();
  assert.match(r.els.fwRead.textContent, /^Last read from/);
  r = run({ ...base, sources: [source({ lastRead: ago(11 * 60), every: 60 })] }); r.render();
  assert.match(r.els.fwRead.textContent, /^Last good read from/);
});

test("alarms get their own read time when they are on, and the line is empty while the firewall is off or waiting", () => {
  let r = run({ ...base, sources: [source({ lastRead: ago(10), alarms: true, alarmsLastRead: ago(10), every: 300 })] }); r.render();
  assert.match(r.els.fwRead.textContent, /Alarms last read just now\.$/);
  r = run({ ...base, sources: [source({ on: false, state: "off", detail: "", lastRead: ago(10), every: 300 })] }); r.render();
  assert.equal(r.els.fwRead.textContent, "");
  r = run({ ...base, devicesOn: false, sources: [source({ state: "waiting", detail: "", lastRead: null, every: 300 })] }); r.render();
  assert.equal(r.els.fwRead.textContent, "");
});

test("OPNsense and pfSense have the same line, under their own names", () => {
  const opn = { id: "opnsense", name: "OPNsense", configured: true, on: true, url: "https://192.168.1.1", hasKey: true, hasSecret: true, verify: false, state: "ok", detail: "2 gateways", at: "2026-12-19T12:00:00Z", lastRead: ago(30), every: 60 };
  const pf = { id: "pfsense", name: "pfSense", configured: true, on: true, url: "https://192.168.1.2", hasKey: true, verify: false, state: "ok", detail: "5 devices", at: "2026-12-19T12:00:00Z", lastRead: null, every: 60 };
  const r = run({ ...base, sources: [source({ on: false, state: "off", detail: "" }), opn, pf] }); r.render();
  assert.match(r.els.opnRead.textContent, /^Last read from OPNsense: /);
  assert.equal(r.els.pfRead.textContent, "Not read from pfSense yet.");
});
