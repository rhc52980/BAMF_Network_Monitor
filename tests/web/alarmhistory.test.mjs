// The two switches for Firewalla's alarms (quiet repeats, history) in Settings, and the Firewalla alarms card on Activity. The code is read
// from the dashboard (index.html, js/settings.js, js/activity.js) and run against stand-in page elements.
// Run from the repo root:
//
//   node --test tests/web/*.test.mjs
import { test } from "node:test";
import assert from "node:assert/strict";
import { readFileSync } from "node:fs";
import vm from "node:vm";

const html = readFileSync("BAMF/wwwroot/index.html", "utf8");
const settings = readFileSync("BAMF/wwwroot/js/settings.js", "utf8");
const activity = readFileSync("BAMF/wwwroot/js/activity.js", "utf8");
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
const esc = s => String(s).replace(/[&<>"']/g, c => ({ "&": "&amp;", "<": "&lt;", ">": "&gt;", '"': "&quot;", "'": "&#39;" }[c]));

// ---- the markup lines up with the scripts

test("every element the alarm code reaches for is on the page, and each switch has a name and says what it does", () => {
  const code = take(activity, "async function loadFwAlarms(") + take(activity, "function renderFwAlarmsCard(") + settings.slice(settings.indexOf('$("fwAlarmQuiet").onclick'), settings.indexOf('$("fwCountries").onclick'));
  for (const id of new Set([...code.matchAll(/\$\("(fwAlarm[A-Za-z]*)"\)/g)].map(m => m[1]))) assert.ok(html.includes(`id="${id}"`), `$("${id}") has no element`);
  for (const id of ["fwAlarmQuiet", "fwAlarmHistory"]) assert.match(html, new RegExp(`id="${id}"[^>]*aria-label="[^"]+"[^>]*aria-pressed="false"`), `${id} has no name`);
  assert.match(html, /<span class="set-label">Quiet repeated alarms/);
  assert.match(html, /<span class="set-label">Alarm history/);
  assert.match(html, /Off by default/);
});

test("the card sits with the other Firewalla cards, starts hidden, and loads with Activity and after a setting is saved", () => {
  assert.match(html, /id="fwAlarmsCard" hidden>/);
  assert.ok(html.indexOf('id="fwCountriesCard"') < html.indexOf('id="fwAlarmsCard"') && html.indexOf('id="fwAlarmsCard"') < html.indexOf('id="alertsCard"'));
  assert.match(readFileSync("BAMF/wwwroot/js/devices.js", "utf8"), /loadFwAlarms\(\);/);
  assert.match(settings, /loadFwAlarms\(\);/);
  assert.match(html, /id="fwAlarmsRange" role="group" aria-label="How far back"/);
  assert.match(core, /let fwAlarmsCache = null;/);
});

// ---- the two switches

function run(src) {
  const els = new Proxy({}, { get(t, id) { return t[id] ??= { id, hidden: false, textContent: "", value: "", innerHTML: "", placeholder: "", title: "", querySelectorAll: () => [] }; } });
  const ctx = vm.createContext({ $: id => els[id], document: { activeElement: null }, esc, setToggleState: (el, on) => { el.on = on; }, fmtAgo: () => "just now", dispName: h => h.name, hosts: [], fwAdding: null,
    fwCache: { available: [{ id: "firewalla", name: "Firewalla" }], devicesOn: true, alertsOn: true, intervals: [5], sources: [src] } });
  vm.runInContext([take(settings, "function renderFirewalls("), take(settings, "function renderFirewalla("), take(settings, "function renderOpnsense("), take(settings, "function renderPfsense("), take(settings, "function fwReadLine("),
    take(settings, "function fwCtyLabel("), take(settings, "function fwLimitSplit("), ["const fwLimitBytes", "const fwLimitText"].map(s => settings.split("\n").find(l => l.startsWith(s)).trim()).join("\n"),
    take(settings, "function renderFwCountryLimits("), "function renderFwCtyPicker() {}", take(settings, "function renderFwCountries("), "globalThis.go = renderFirewalls;"].join(";\n"), ctx);
  ctx.go();
  return els;
}
const source = (extra = {}) => ({ id: "firewalla", name: "Firewalla", configured: true, on: true, url: "https://x.firewalla.net", hasToken: true, minutes: 5, state: "ok", detail: "", at: null,
  alarms: true, alarmState: "ok", alarmDetail: "", alarmAt: null, alarmHistoryDays: 30, alarmHistoryCount: 0, alarmQuiet: false, alarmHistory: false, ...extra });

test("both switches start off, and say so", () => {
  const e = run(source());
  assert.deepEqual([e.fwAlarmQuiet.on, e.fwAlarmHistory.on], [false, false]);
  assert.deepEqual([e.fwAlarmQuietStatus.textContent, e.fwAlarmHistoryStatus.textContent], ["Off.", "Off."]);
});

test("on, each says what it is doing, and what it is waiting for when Security alarms or Firewalla is off", () => {
  let e = run(source({ alarmQuiet: true, alarmHistory: true }));
  assert.equal(e.fwAlarmQuiet.on, true);
  assert.match(e.fwAlarmQuietStatus.textContent, /^On\. Repeats of an alarm already told today are held back and counted/);
  assert.match(e.fwAlarmHistoryStatus.textContent, /^On\. Nothing kept yet/);
  e = run(source({ alarmHistory: true, alarmHistoryCount: 1 }));
  assert.equal(e.fwAlarmHistoryStatus.textContent, "On. 1 alarm kept so far, for 30 days.");
  e = run(source({ alarmHistory: true, alarmHistoryCount: 42 }));
  assert.equal(e.fwAlarmHistoryStatus.textContent, "On. 42 alarms kept so far, for 30 days.");
  e = run(source({ alarms: false, alarmQuiet: true, alarmHistory: true }));
  assert.match(e.fwAlarmQuietStatus.textContent, /waiting: switch on Security alarms above/);
  assert.match(e.fwAlarmHistoryStatus.textContent, /waiting: switch on Security alarms above/);
  e = run(source({ on: false, alarmQuiet: true, alarmHistory: true, state: "off" }));
  assert.match(e.fwAlarmQuietStatus.textContent, /waiting: switch Firewalla on above/);
});

test("each switch posts its own setting, and switching the history off says what goes", () => {
  assert.match(settings, /\{ id: "firewalla", alarmQuiet: on \}/);
  assert.match(settings, /\{ id: "firewalla", alarmHistory: on \}/);
  assert.match(settings, /Alarm history switched off, and what it kept is gone/);
});

// ---- the card on Activity

const stamp = "2026-12-21T09:30:00.0000000Z";
function card(d, state = "") {
  const els = new Proxy({}, { get(t, id) {
    return t[id] ??= id === "fwAlarmsBody"
      ? { id, children: [], _html: "", get innerHTML() { return this._html; }, set innerHTML(v) { this._html = v; this.children = []; }, appendChild(r) { this.children.push(r); } }
      : { id, hidden: false, textContent: "", href: "", querySelectorAll: () => id === "fwAlarmsRange" ? ranges : [] };
  } });
  const ranges = [1, 7, 30].map(n => ({ dataset: { days: String(n) }, pressed: null, setAttribute(k, v) { this.pressed = v; } }));
  const ctx = vm.createContext({ $: id => els[id], esc, fwAlarmsCache: d, fwAlarmsState: state, Date,
    FW_ALARM_BADGE: undefined, document: { createElement: () => ({ style: {}, className: "", innerHTML: "", title: "" }) } });
  vm.runInContext(activity.slice(activity.indexOf("const FW_ALARM_BADGE"), activity.indexOf("function fwAlarmDaysSaved")) + ";\n" + take(activity, "function renderFwAlarmsCard(") + ";globalThis.go = renderFwAlarmsCard;", ctx);
  ctx.go();
  return { els, ranges, ctx };
}
const alarm = (extra = {}) => ({ at: stamp, title: "Security activity", mac: "AA:BB:CC:00:00:01", who: "Lounge TV (192.168.30.11)", remote: "bad.example.com", region: "US", regionName: "United States (US)", message: "Suspicious activity.", status: "told", ...extra });
const feed = (extra = {}) => ({ days: 1, keptDays: 30, total: 1, shown: 1, quiet: false, rows: [alarm()], ...extra });

test("with no data the card stays hidden: the history is off", () => {
  assert.equal(card(null).els.fwAlarmsCard.hidden, true);
});

test("a row shows the alarm, who it was about, where it was going, when, and whether it was told", () => {
  const { els } = card(feed());
  assert.equal(els.fwAlarmsCard.hidden, false);
  const html1 = els.fwAlarmsBody.children[0].innerHTML;
  assert.match(html1, /Security activity <span class="tag-chip" title="[^"]+">Told<\/span>/);
  assert.match(html1, /Lounge TV \(192\.168\.30\.11\) \u00b7 to bad\.example\.com \(United States \(US\)\)/);
  assert.equal(els.fwAlarmsBody.children[0].title, "Suspicious activity.");
  assert.equal(els.fwAlarmsSub.textContent, "1 alarm today.");
  assert.equal(els.fwAlarmsTitle.textContent, "Firewalla alarms, today");
});

test("a held repeat and an earlier alarm say so in words, not in colour", () => {
  const { els } = card(feed({ total: 3, shown: 3, quiet: true, rows: [alarm({ status: "held" }), alarm({ status: "earlier", who: "", mac: "", remote: "", region: "" }), alarm()] }));
  assert.match(els.fwAlarmsBody.children[0].innerHTML, />Held back<\/span>/);
  assert.match(els.fwAlarmsBody.children[0].innerHTML, /title="A repeat of an alarm already told today/);
  assert.match(els.fwAlarmsBody.children[1].innerHTML, />Earlier<\/span>/);
  assert.match(els.fwAlarmsBody.children[1].innerHTML, /Device not looked up/);
  assert.doesNotMatch(els.fwAlarmsBody.children[1].innerHTML, / \u00b7 to /);
  assert.equal(els.fwAlarmsSub.textContent, "3 alarms today, 1 held back as repeats.");
});

test("a longer range is in the title, the buttons show which is on, and the download follows it", () => {
  const { els, ranges } = card(feed({ days: 7, total: 2, shown: 2, rows: [alarm(), alarm()] }));
  assert.equal(els.fwAlarmsTitle.textContent, "Firewalla alarms, last 7 days");
  assert.deepEqual(ranges.map(r => r.pressed), ["false", "true", "false"]);
  assert.equal(els.fwAlarmsExport.href, "/api/firewalls/alarms/export?days=7");
  assert.equal(els.fwAlarmsExport.textContent, "Download the last 7 days as CSV");
  assert.equal(els.fwAlarmsExport.hidden, false);
});

test("nothing kept says so and what it needs, and offers no download", () => {
  const { els } = card(feed({ total: 0, shown: 0, rows: [] }));
  assert.match(els.fwAlarmsSub.textContent, /^No alarms today\. Alarms appear here as BAMF reads them from Firewalla/);
  assert.equal(els.fwAlarmsExport.hidden, true);
  assert.equal(els.fwAlarmsBody.children.length, 0);
});

test("a long list says how many it left out, and a failed refresh says the card may be out of date", () => {
  assert.match(card(feed({ total: 1500, shown: 1000 })).els.fwAlarmsNote.textContent, /^The newest 1000 of 1500\. /);
  assert.match(card(feed(), "failed").els.fwAlarmsNote.textContent, /Couldn't reach BAMF just now, so this may be out of date\./);
  assert.equal(card(feed(), "loading").els.fwAlarmsSub.textContent, "Loading\u2026");
});

test("a name from Firewalla is escaped", () => {
  const { els } = card(feed({ rows: [alarm({ who: "<img src=x onerror=alert(1)>", remote: "<script>x</script>" })] }));
  assert.doesNotMatch(els.fwAlarmsBody.children[0].innerHTML, /<img|<script/);
});

test("a refused or failed ask is told apart: 409 hides the card, a failure keeps what it had", async () => {
  const run1 = async (answer) => {
    const ctx = vm.createContext({ fwAlarmsCache: feed(), fwAlarmsState: "", fwAlarmsDays: 1, fetch: async () => answer, renderFwAlarmsCard() {} });
    vm.runInContext(take(activity, "async function loadFwAlarms(") + ";globalThis.go = loadFwAlarms;", ctx);
    await ctx.go();
    return ctx;
  };
  let c = await run1({ ok: false, status: 409, json: async () => ({}) });
  assert.equal(c.fwAlarmsCache, null);
  c = await run1({ ok: false, status: 500, json: async () => ({}) });
  assert.ok(c.fwAlarmsCache);
  assert.equal(c.fwAlarmsState, "failed");
  c = await run1({ ok: true, status: 200, json: async () => feed({ total: 9 }) });
  assert.deepEqual([c.fwAlarmsCache.total, c.fwAlarmsState], [9, ""]);
});
