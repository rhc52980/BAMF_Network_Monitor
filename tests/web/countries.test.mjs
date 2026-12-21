// Watching countries: the card on Activity and the rows in the Firewalls card. The code is read from the dashboard (index.html,
// js/activity.js, js/settings.js, js/core.js) and run against stand-in page elements.
// Run from the repo root:
//
//   node --test tests/web/*.test.mjs
import { test } from "node:test";
import assert from "node:assert/strict";
import { readFileSync } from "node:fs";
import vm from "node:vm";

const html = readFileSync("BAMF/wwwroot/index.html", "utf8");
const activity = readFileSync("BAMF/wwwroot/js/activity.js", "utf8");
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

const fmtBytesLine = core.split("\n").find(l => l.startsWith("const fmtBytes"));
const esc = s => String(s).replace(/[&<>"']/g, c => ({ "&": "&amp;", "<": "&lt;", ">": "&gt;", '"': "&quot;", "'": "&#39;" }[c]));

// ---- the markup lines up with the scripts

test("every element the countries code reaches for is on the page", () => {
  const card = take(activity, "function renderFwCountriesCard(") + take(activity, "function fwCountriesExportLink(") + take(activity, "async function loadFwCountries(");
  for (const id of new Set([...card.matchAll(/\$\("(fwCountries[A-Za-z]*)"\)/g)].map(m => m[1]))) assert.ok(html.includes(`id="${id}"`), `$("${id}") has no element`);
  const set = take(settings, "function renderFwCountries(") + take(settings, "function renderFwCountryLimits(") + settings.slice(settings.indexOf('$("fwCountries").onclick'), settings.indexOf('$("fwTest").onclick'));
  const used = new Set([...set.matchAll(/\$\("(fw(?:Countr|Cty)[A-Za-z]*)"\)/g)].map(m => m[1]));
  assert.ok(used.size >= 20, "the settings code looks short");
  for (const id of used) assert.ok(html.includes(`id="${id}"`), `$("${id}") has no element`);
});

test("the card on Activity sits with the other Firewalla card, starts hidden, and loads with Activity", () => {
  assert.match(html, /id="fwCountriesCard" hidden>/);
  assert.ok(html.indexOf('id="fwTotalsCard"') < html.indexOf('id="fwCountriesCard"') && html.indexOf('id="fwCountriesCard"') < html.indexOf('id="alertsCard"'));
  assert.match(readFileSync("BAMF/wwwroot/js/devices.js", "utf8"), /loadFwCountries\(\);/);
  assert.match(settings, /loadFwCountries\(\);/);                      // saving a setting redraws the card
  assert.match(html, /id="fwCountriesRange" role="group" aria-label="How far back"/);
});

test("every control has a visible label or an accessible name", () => {
  for (const id of ["fwCountries", "fwCtyList", "fwCtyFirst", "fwCtyDevice", "fwCtyTag"]) assert.match(html, new RegExp(`id="${id}"[^>]*aria-label="[^"]+"`), `${id} has no label`);
  assert.match(html, /id="fwCtySave">Save countries</);                 // buttons say what they do
  assert.match(html, /id="fwCtyDevAdd">Leave out device</);
});

// ---- the card on Activity

const destCode = activity.slice(activity.indexOf("// ---- where it went"), activity.indexOf("// The download is a row"));

function card(d, fetchStub = async () => { throw new Error("no fetch expected"); }) {
  // Every pretend fetch is remembered, so a test can wait for them to finish instead of guessing how long that takes.
  const pending = [];
  const tracked = (...a) => { let p; try { p = Promise.resolve(fetchStub(...a)); } catch (e) { p = Promise.reject(e); } pending.push(p.catch(() => {})); return p; };
  const els = new Proxy({}, { get(t, id) {
    return t[id] ??= id === "fwCountriesBody"
      ? { id, children: [], _html: "", get innerHTML() { return this._html; }, set innerHTML(v) { this._html = v; this.children = []; }, appendChild(r) { this.children.push(r); } }
      : { id, hidden: false, textContent: "", querySelectorAll: () => id === "fwCountriesRange" ? ranges : [] };
  } });
  const ranges = [1, 7, 30].map(n => ({ dataset: { days: String(n) }, pressed: null, setAttribute(k, v) { this.pressed = v; } }));
  const ctx = vm.createContext({ $: id => els[id], esc, fmtAgo: () => "2 minutes ago", jumpToHost: () => {}, fwCountriesCache: d, fetch: tracked, Date,
    document: { createElement: () => ({ style: {}, className: "", innerHTML: "" }) } });
  vm.runInContext(fmtBytesLine + ";\n" + destCode + ";\n" + take(activity, "function renderFwCountriesCard(") + ";\n" + take(activity, "function fwCountriesExportLink(") + ";globalThis.go = renderFwCountriesCard;", ctx);
  ctx.go();
  // Done when every fetch has answered and what followed it (reading the answer, drawing the card) has run.
  const done = async () => { for (let i = 0; i < 5; i++) { await Promise.all(pending); await new Promise(r => setImmediate(r)); } };
  return { els, ranges, ctx, done };
}
const row = (extra = {}) => ({ mac: "AA:BB:CC:00:00:01", hostId: 7, name: "Lounge TV", ip: "192.168.30.11", region: "CN", country: "China (CN)", down: 1_000, up: 4_200_000, ...extra });
const data = (extra = {}) => ({ enabled: true, days: 1, regions: ["CN", "RU"], at: "2026-12-19T12:00:00Z", daysKept: 1, count: 1, down: 1_000, up: 4_200_000, rows: [row()], ...extra });

test("the card is hidden while watching is off or there is nothing to watch", () => {
  assert.equal(card(null).els.fwCountriesCard.hidden, true);
  assert.equal(card(data({ enabled: false })).els.fwCountriesCard.hidden, true);
  assert.equal(card(data()).els.fwCountriesCard.hidden, false);
});

test("before the first read it says it is waiting, and a read with nothing says so plainly", () => {
  const w = card(data({ at: null, rows: [], count: 0 }));
  assert.equal(w.els.fwCountriesSub.textContent, "Waiting for the first read from Firewalla.");
  assert.equal(w.els.fwCountriesBody.children.length, 0);
  const e = card(data({ rows: [], count: 0, up: 0, down: 0 }));
  assert.match(e.els.fwCountriesSub.textContent, /No device has talked to CN, RU today\. Read 2 minutes ago\./);
});

test("each device and country is a row that names both, says sent first, and opens the device", () => {
  const c = card(data({ rows: [row(), row({ mac: "AA:BB:CC:00:00:02", hostId: 0, name: "Laptop", region: "RU", country: "Russia (RU)", up: 10, down: 20 })], count: 2 }));
  const [a, b] = c.els.fwCountriesBody.children;
  assert.match(a.innerHTML, /Lounge TV <span class="tag-chip" title="China \(CN\)">CN<\/span>/);
  assert.match(a.innerHTML, /\u2191 4\.\d MB \u2193 /);                       // sent, then received
  assert.match(a.innerHTML, /width:100%/);
  assert.equal(a.title, "Show this device");
  assert.equal(b.title, undefined);                                          // a device BAMF has no record of can't be opened
  assert.match(c.els.fwCountriesTitle.textContent, /Countries, today \(CN, RU\)/);
});

test("a name is escaped, so a device can't put markup on the page", () => {
  const c = card(data({ rows: [row({ name: '<img src=x onerror=alert(1)>' })] }));
  assert.doesNotMatch(c.els.fwCountriesBody.children[0].innerHTML, /<img/);
});

test("a longer span says how many days it really has, and the chosen span is the pressed one", () => {
  const c = card(data({ days: 7, daysKept: 3 }));
  assert.match(c.els.fwCountriesSub.textContent, /in the 3 days kept so far/);
  assert.match(c.els.fwCountriesNote.textContent, /Only 3 of the last 7 days have been kept/);
  assert.deepEqual(c.ranges.map(r => r.pressed), ["false", "true", "false"]);
  const full = card(data({ days: 7, daysKept: 7 }));
  assert.match(full.els.fwCountriesSub.textContent, /in the last 7 days/);
  assert.doesNotMatch(full.els.fwCountriesNote.textContent, /Only/);
});

test("a long list says how many it left out", () => {
  const c = card(data({ count: 40, rows: Array.from({ length: 25 }, () => row()) }));
  assert.match(c.els.fwCountriesNote.textContent, /The busiest 25 of 40\./);
});

// ---- the rows in the Firewalls card

function rows(src, hosts = []) {
  const els = new Proxy({}, { get(t, id) { return t[id] ??= { id, hidden: false, textContent: "", value: "", innerHTML: "", disabled: false, title: "", querySelectorAll: () => [] }; } });
  const ctx = vm.createContext({ $: id => els[id], document: { activeElement: null }, esc, setToggleState: (el, on) => { el.on = on; }, fmtAgo: () => "just now",
    dispName: h => h.name, hosts });
  vm.runInContext([take(settings, "function fwReadLine("), take(settings, "function fwCtyLabel("), take(settings, "function renderFwCountryLimits("), take(settings, "function renderFwCountries("), "globalThis.go = renderFwCountries;"].join(";\n"), ctx);
  ctx.go({ alertsOn: true }, src);
  return els;
}
const src = (extra = {}) => ({ on: true, countries: true, countryList: ["CN", "RU"], countryFirst: false, countryExcludedDevices: [], countryExcludedTags: [], tags: ["kids", "iot"],
  countryState: "ok", countryDetail: "2 devices talked to CN, RU today", countryAt: "2026-12-19T12:00:00Z", countriesLastRead: new Date().toISOString(), countryEvery: 900, ...extra });

test("while watching is off, everything under the switch is disabled and says why", () => {
  const e = rows(src({ countries: false }));
  assert.equal(e.fwCountryStatus.textContent, "Off.");
  for (const id of ["fwCtyList", "fwCtySave", "fwCtyFirst", "fwCtyDevice", "fwCtyTag", "fwCtyDevAdd", "fwCtyTagAdd"]) {
    assert.equal(e[id].disabled, true, id);
    assert.equal(e[id].title, "Switch on Watch countries first", id);
  }
});

test("switched on it shows the list, how it is doing and when it last read", () => {
  const e = rows(src());
  assert.equal(e.fwCtyList.value, "CN, RU");
  assert.match(e.fwCountryStatus.textContent, /^On\. 2 devices talked to CN, RU today/);
  assert.match(e.fwCountryRead.textContent, /Last read from Firewalla: just now, about every 15 minutes\./);
  assert.equal(e.fwCtySave.disabled, false);
});

test("it waits, and says for what, when Firewalla is off or the list is empty, and a problem is called one", () => {
  assert.match(rows(src({ on: false })).fwCountryStatus.textContent, /waiting: switch Firewalla on above/);
  const empty = rows(src({ countryList: [], countryDetail: "" }));
  assert.match(empty.fwCountryStatus.textContent, /waiting: add a country below/);
  assert.equal(empty.fwCountryRead.textContent, "");
  assert.match(rows(src({ countryState: "error", countryDetail: "Firewalla refused that token." })).fwCountryStatus.textContent, /^Problem: Firewalla refused/);
});

test("the first-contact alert has its own state", () => {
  assert.equal(rows(src()).fwCtyFirstStatus.textContent, "Off.");
  assert.equal(rows(src({ countryFirst: true })).fwCtyFirstStatus.textContent, "On.");
  assert.match(rows(src({ countryFirst: true, countryList: [] })).fwCtyFirstStatus.textContent, /waiting: add a country/);
});

test("devices and tags left out are chips that take them back, and aren't offered again", () => {
  const hosts = [{ mac: "aa:bb:cc:00:00:01", name: "Lounge TV", ip: "192.168.30.11" }, { mac: "AA:BB:CC:00:00:02", name: "Laptop", ip: "192.168.30.12" }];
  const e = rows(src({ countryExcludedDevices: [{ mac: "AA:BB:CC:00:00:01", name: "Lounge TV" }], countryExcludedTags: ["iot"] }), hosts);
  assert.match(e.fwCtyLeft.innerHTML, /data-mac="AA:BB:CC:00:00:01"[^>]*aria-label="Count Lounge TV again">Lounge TV \u00d7/);
  assert.match(e.fwCtyLeft.innerHTML, /data-tag="iot"[^>]*>tag: iot \u00d7/);
  assert.doesNotMatch(e.fwCtyDevice.innerHTML, /AA:BB:CC:00:00:01/);
  assert.match(e.fwCtyDevice.innerHTML, /AA:BB:CC:00:00:02">Laptop \u00b7 192\.168\.30\.12/);
  assert.doesNotMatch(e.fwCtyTag.innerHTML, /iot/);
  assert.match(e.fwCtyTag.innerHTML, /value="kids"/);
});

test("with nothing left out it says every device counts, and an empty picker is disabled and says why", () => {
  const e = rows(src({ tags: [] }), []);
  assert.match(e.fwCtyLeft.innerHTML, /Nothing is left out: every device counts\./);
  assert.match(e.fwCtyDevice.innerHTML, /No more devices/);
  assert.match(e.fwCtyTag.innerHTML, /No tags yet/);
  assert.equal(e.fwCtyDevAdd.disabled, true);
  assert.equal(e.fwCtyTagAdd.disabled, true);
});

test("saving sends the list as codes, Enter saves, and each switch posts its own setting", () => {
  assert.match(settings, /countryList: \$\("fwCtyList"\)\.value\.split\(\/\[\\s,;\]\+\/\)\.filter\(Boolean\)/);
  assert.match(settings, /\$\("fwCtyList"\)\.onkeydown = e => \{ if \(e\.key === "Enter"\)/);
  assert.match(settings, /\{ id: "firewalla", countries: on \}/);
  assert.match(settings, /\{ id: "firewalla", countryFirst: on \}/);
  assert.match(settings, /excludeMacs: \[\.\.\./);
  assert.match(settings, /excludeTags: \[\.\.\./);
});

// ---- the two upload alerts

test("the upload controls have a label or an accessible name, and the buttons say what they do", () => {
  for (const id of ["fwCtyLimit", "fwCtyUsual", "fwCtyLimitMb", "fwCtyRuleDevice", "fwCtyRuleTag", "fwCtyRuleMb", "fwCtyRuleCountry", "fwCtyRuleCountryMb"]) assert.match(html, new RegExp(`id="${id}"[^>]*aria-label="[^"]+"`), `${id} has no label`);
  assert.match(html, /<label for="fwCtyLimitMb">All devices<\/label>/);
  assert.match(html, /id="fwCtyLimitSave">Save limit</);
  assert.match(html, /id="fwCtyRuleDevAdd">Limit device</);
  assert.match(html, /id="fwCtyRuleTagAdd">Limit tag</);
  assert.match(html, /id="fwCtyRuleCountryAdd">Limit country</);
  assert.match(html, /id="fwCtyLimitMb" type="number" min="1" max="100000"/);
});

test("while watching is off the upload controls are disabled and say why", () => {
  const e = rows(src({ countries: false, countryLimit: true }));
  for (const id of ["fwCtyLimit", "fwCtyUsual", "fwCtyLimitMb", "fwCtyLimitSave", "fwCtyRuleDevice", "fwCtyRuleTag", "fwCtyRuleMb", "fwCtyRuleTagAdd", "fwCtyRuleCountry", "fwCtyRuleCountryMb", "fwCtyRuleCountryAdd"]) {
    assert.equal(e[id].disabled, true, id);
    assert.equal(e[id].title, "Switch on Watch countries first", id);
  }
  assert.match(e.fwCtyLimitStatus.textContent, /^On, but waiting: switch on Watch countries above\./);
});

test("each upload alert says whether it is off, waiting or on, and the limit it is on at", () => {
  const off = rows(src());
  assert.equal(off.fwCtyLimitStatus.textContent, "Off.");
  assert.equal(off.fwCtyUsualStatus.textContent, "Off.");
  assert.equal(off.fwCtyLimitMb.value, 100);                                    // the default shows even before anything is saved
  assert.equal(rows(src({ countryLimit: true, countryLimitMb: 250 })).fwCtyLimitStatus.textContent, "On. 250 MB a day.");
  assert.equal(rows(src({ countryLimit: true, countryLimitMb: 100, countryLimits: [{ kind: "tag", key: "iot", name: "iot", mb: 5 }] })).fwCtyLimitStatus.textContent, "On. 100 MB a day, with 1 other limit.");
  assert.match(rows(src({ countryLimit: true, countryLimits: [{ kind: "tag", key: "a", name: "a", mb: 5 }, { kind: "tag", key: "b", name: "b", mb: 5 }] })).fwCtyLimitStatus.textContent, /with 2 other limits\./);
  assert.match(rows(src({ countryLimit: true, countryList: [] })).fwCtyLimitStatus.textContent, /waiting: add a country above/);
});

test("the usual-traffic alert says how far its first week has got, and is quiet about it once done", () => {
  assert.equal(rows(src({ countryUsual: true, countryTrackedDays: 3, countryUsualQuietDays: 7 })).fwCtyUsualStatus.textContent, "On. Learning what is usual: 3 of 7 days so far, so no alerts yet.");
  assert.equal(rows(src({ countryUsual: true, countryTrackedDays: 9, countryUsualQuietDays: 7 })).fwCtyUsualStatus.textContent, "On.");
  assert.equal(rows(src({ countryUsual: true })).fwCtyUsualStatus.textContent, "On. Learning what is usual: 0 of 7 days so far, so no alerts yet.");
});

test("limits are chips that take them away, and a device or tag with one isn't offered again", () => {
  const hosts = [{ mac: "aa:bb:cc:00:00:01", name: "Lounge TV", ip: "192.168.30.11" }, { mac: "AA:BB:CC:00:00:02", name: "Laptop", ip: "192.168.30.12" }];
  const e = rows(src({ countryLimit: true, countryLimits: [{ kind: "device", key: "AA:BB:CC:00:00:01", name: "Lounge TV", mb: 3 }, { kind: "tag", key: "iot", name: "iot", mb: 8 }] }), hosts);
  assert.match(e.fwCtyRules.innerHTML, /data-kind="device" data-key="AA:BB:CC:00:00:01"[^>]*aria-label="Remove the 3 MB limit for Lounge TV">Lounge TV \u00b7 3 MB \u00d7/);
  assert.match(e.fwCtyRules.innerHTML, /data-kind="tag" data-key="iot"[^>]*aria-label="Remove the 8 MB limit for tag iot">tag: iot \u00b7 8 MB \u00d7/);
  assert.doesNotMatch(e.fwCtyRuleDevice.innerHTML, /AA:BB:CC:00:00:01/);
  assert.match(e.fwCtyRuleDevice.innerHTML, /AA:BB:CC:00:00:02">Laptop/);
  assert.doesNotMatch(e.fwCtyRuleTag.innerHTML, /value="iot"/);
  assert.match(e.fwCtyRuleTag.innerHTML, /value="kids"/);
});

test("a limit for a country is a chip with the country's name, and a country with one isn't offered again", () => {
  const e = rows(src({ countryLimit: true, countryLimits: [{ kind: "country", key: "CN", name: "China (CN)", mb: 20 }] }));
  assert.match(e.fwCtyRules.innerHTML, /data-kind="country" data-key="CN"[^>]*aria-label="Remove the 20 MB limit for China \(CN\)">China \(CN\) \u00b7 20 MB \u00d7/);
  assert.doesNotMatch(e.fwCtyRuleCountry.innerHTML, /value="CN"/);
  assert.match(e.fwCtyRuleCountry.innerHTML, /value="RU"/);
  const all = rows(src({ countryLimits: [{ kind: "country", key: "CN", name: "China (CN)", mb: 20 }, { kind: "country", key: "RU", name: "Russia (RU)", mb: 5 }] }));
  assert.match(all.fwCtyRuleCountry.innerHTML, /No more countries/);
  assert.equal(all.fwCtyRuleCountryAdd.disabled, true);
  assert.match(rows(src({ countryList: [] })).fwCtyRuleCountry.innerHTML, /No countries yet/);
});

test("a name in a limit chip is escaped, and with no limits it says every device has the one above", () => {
  const e = rows(src({ countryLimits: [{ kind: "device", key: "AA:BB:CC:00:00:01", name: "<img src=x onerror=alert(1)>", mb: 3 }] }));
  assert.doesNotMatch(e.fwCtyRules.innerHTML, /<img/);
  assert.match(rows(src({ tags: [] })).fwCtyRules.innerHTML, /No lower limits: every device has the one above\./);
  const none = rows(src({ tags: [] }), []);
  assert.equal(none.fwCtyRuleDevAdd.disabled, true);
  assert.equal(none.fwCtyRuleTagAdd.disabled, true);
  assert.match(none.fwCtyRuleTag.innerHTML, /No tags yet/);
});

test("the limit box is not overwritten while you type in it", () => {
  const els = new Proxy({}, { get(t, id) { return t[id] ??= { id, hidden: false, textContent: "", value: "", innerHTML: "", disabled: false, title: "", querySelectorAll: () => [] }; } });
  const ctx = vm.createContext({ $: id => els[id], document: { activeElement: els.fwCtyLimitMb }, esc, setToggleState() {}, dispName: h => h.name, hosts: [] });
  vm.runInContext(take(settings, "function fwCtyLabel(") + ";" + take(settings, "function renderFwCountryLimits(") + ";globalThis.go = renderFwCountryLimits;", ctx);
  els.fwCtyLimitMb.value = "12";
  ctx.go(src({ countryLimitMb: 100 }), true, ["CN"], "");
  assert.equal(els.fwCtyLimitMb.value, "12");
});

test("each upload control posts its own setting, and a limit that isn't a whole number of megabytes is refused before it is sent", () => {
  assert.match(settings, /\{ id: "firewalla", countryLimit: on \}/);
  assert.match(settings, /\{ id: "firewalla", countryUsual: on \}/);
  assert.match(settings, /\{ id: "firewalla", countryLimitMb: mb \}/);
  assert.match(settings, /countryLimits: \[\.\.\.rules, \{ kind, key, mb \}\]/);
  assert.match(settings, /fwCtyRuleAdd\("country", \$\("fwCtyRuleCountry"\)\.value, "fwCtyRuleCountryMb"\)/);
  assert.match(settings, /\$\("fwCtyLimitMb"\)\.onkeydown = e => \{ if \(e\.key === "Enter"\)/);
  const check = take(settings, "const fwCtyMb = (id) =>");
  const ctx = vm.createContext({ toast: m => { ctx.said = m; }, $: id => ({ value: ctx.typed, focus() {} }) });
  vm.runInContext(check + ";globalThis.mb = fwCtyMb;", ctx);
  for (const [typed, want] of [["25", 25], [" 7 ", 7], ["100000", 100000], ["", null], ["0", null], ["100001", null], ["2.5", null], ["abc", null], ["-3", null]]) {
    ctx.typed = typed; ctx.said = "";
    assert.equal(ctx.mb("x"), want, JSON.stringify(typed));
    if (want === null) assert.match(ctx.said, /whole number of megabytes, from 1 to 100,000/);
  }
});

// ---- the CSV download

test("the download link is on the card, hidden until there is something in it, and says what it downloads", () => {
  assert.match(html, /<a class="toggle" href="\/api\/firewalls\/countries\/export\?days=1" id="fwCountriesExport" download hidden>Download today as CSV<\/a>/);
  assert.ok(html.indexOf('id="fwCountriesNote"') < html.indexOf('id="fwCountriesExport"') && html.indexOf('id="fwCountriesExport"') < html.indexOf('id="alertsCard"'));
});

test("the link follows the range the buttons are on, and is offered only when the range has rows", () => {
  const today = card(data()).els.fwCountriesExport;
  assert.equal(today.hidden, false);
  assert.equal(today.href, "/api/firewalls/countries/export?days=1");
  assert.equal(today.textContent, "Download today as CSV");
  const week = card(data({ days: 7, daysKept: 7 })).els.fwCountriesExport;
  assert.equal(week.href, "/api/firewalls/countries/export?days=7");
  assert.equal(week.textContent, "Download the last 7 days as CSV");
  assert.equal(card(data({ days: 30 })).els.fwCountriesExport.href, "/api/firewalls/countries/export?days=30");
  assert.equal(card(data({ rows: [], count: 0, up: 0, down: 0 })).els.fwCountriesExport.hidden, true);   // nothing to download, nothing offered
  assert.equal(card(data({ at: null, rows: [], count: 0 })).els.fwCountriesExport.hidden, true);          // still waiting for the first read
});

// ---- where did it go

const dest = (extra = {}) => ({ mac: "AA:BB:CC:00:00:01", region: "CN", country: "China (CN)", days: 1, from: "2026-12-19", scanned: 40, matched: 40, truncated: false, up: 9_155, down: 1_105, connections: 11, blocked: 4, count: 2,
  rows: [{ host: "cdn.example.cn", ip: "8.149.241.96", port: 443, protocol: "tcp", up: 9_000, down: 1_000, connections: 2, blocked: 0 }, { host: "ntp.example.cn", ip: "203.107.6.88", port: 123, protocol: "udp", up: 155, down: 105, connections: 9, blocked: 4 }], ...extra });
const answer = (body, ok = true) => async () => ({ ok, json: async () => body });
const click = (el, act = "toggle") => el.onclick({ target: { closest: () => ({ dataset: { act } }) } });
const settle = () => new Promise(r => setImmediate(r));
const destBlock = (c, i = 0) => c.els.fwCountriesBody.children.filter(e => e.className === "fwt-dest")[i];

test("each row has a button under it that says what it does, names the device and country, and starts closed", () => {
  const c = card(data({ rows: [row(), row({ mac: "AA:BB:CC:00:00:02", name: "Laptop", region: "RU", country: "Russia (RU)" })], count: 2 }));
  const blocks = c.els.fwCountriesBody.children.filter(e => e.className === "fwt-dest");
  assert.equal(blocks.length, 2);
  assert.match(blocks[0].innerHTML, /<button type="button" class="toggle" data-act="toggle" aria-expanded="false" aria-label="Show where Lounge TV's traffic to China \(CN\) went">Where did it go\?<\/button>$/);
  assert.match(blocks[1].innerHTML, /aria-label="Show where Laptop's traffic to Russia \(RU\) went"/);
  assert.doesNotMatch(blocks[0].innerHTML, /fwt-dest-body/);
  const order = c.els.fwCountriesBody.children.map(e => e.className);
  assert.deepEqual(order, ["talker fwt", "fwt-dest", "talker fwt", "fwt-dest"]);       // each button sits right under its own row
});

test("pressing it asks for that device, country and span, shows it is asking, and then lists the places", async () => {
  let asked = "";
  const c = card(data(), async u => { asked = u; await settle(); return { ok: true, json: async () => dest() }; });
  click(destBlock(c));
  assert.equal(asked, "/api/firewalls/countries/destinations?mac=AA%3ABB%3ACC%3A00%3A00%3A01&region=CN&days=1");
  assert.match(destBlock(c).innerHTML, /disabled>Asking Firewalla\u2026<\/button><div class="fwt-dest-body" aria-live="polite"><div class="watch-note">Asking Firewalla\u2026<\/div>/);
  await c.done();
  const out = destBlock(c).innerHTML;
  assert.match(out, /aria-expanded="true"[^>]*>Hide<\/button>/);
  assert.match(out, /Today: 11 connections to 2 places, 9\.2 kB sent, 1\.1 kB received\. <b>4 blocked<\/b>, 7 allowed\./);
  assert.match(out, /<span class="nm" title="cdn\.example\.cn">cdn\.example\.cn<small>8\.149\.241\.96 \u00b7 :443 TCP<\/small><\/span>/);
  assert.match(out, /\u2191 9\.0 kB \u2193 1\.0 kB/);
  assert.match(out, /<span class="dest-blocked">4 of 9 blocked<\/span>/);              // the flag says it in words
  assert.equal([...out.matchAll(/dest-blocked/g)].length, 1);                          // a place nothing was blocked at has none
});

test("a card showing a longer range asks for yesterday and today and says so", async () => {
  let asked = "";
  const c = card(data({ days: 7, daysKept: 7 }), async u => { asked = u; return { ok: true, json: async () => dest({ days: 2 }) }; });
  click(destBlock(c));
  assert.match(asked, /&days=2$/);
  await c.done();
  assert.match(destBlock(c).innerHTML, /Yesterday and today: 11 connections/);
});

test("pressing Hide closes it, and opening it again within five minutes doesn't ask again", async () => {
  let n = 0;
  const c = card(data(), async () => { n++; return { ok: true, json: async () => dest() }; });
  click(destBlock(c)); await c.done();
  assert.equal(n, 1);
  click(destBlock(c));                                                                // Hide
  assert.doesNotMatch(destBlock(c).innerHTML, /fwt-dest-body/);
  assert.match(destBlock(c).innerHTML, /Where did it go\?/);
  click(destBlock(c));
  assert.equal(n, 1);                                                                 // still held
  assert.match(destBlock(c).innerHTML, /Today: 11 connections/);
});

test("nothing blocked says so, a stopped read says it only has the newest, and a long list says how many it left out", async () => {
  const c = card(data(), answer(dest({ blocked: 0, truncated: true, scanned: 3000, count: 60, rows: dest().rows.map(r => ({ ...r, blocked: 0 })) })));
  click(destBlock(c)); await c.done();
  const out = destBlock(c).innerHTML;
  assert.match(out, /None blocked\./);
  assert.match(out, /Only the newest 3,000 flows were read; older ones aren't here\./);
  assert.match(out, /The busiest 2 of 60 places\./);
  assert.doesNotMatch(out, /dest-blocked/);
});

test("when nothing was found it says why, and when Firewalla ignored the filter it says that", async () => {
  const none = card(data(), answer(dest({ matched: 0, scanned: 0, rows: [], count: 0, up: 0, down: 0, connections: 0, blocked: 0 })));
  click(destBlock(none)); await none.done();
  assert.match(destBlock(none).innerHTML, /Firewalla has no flows from Lounge TV to China \(CN\) today\. It may keep less history than that\./);
  const odd = card(data(), answer(dest({ matched: 0, scanned: 500, rows: [], count: 0 })));
  click(destBlock(odd)); await odd.done();
  assert.match(destBlock(odd).innerHTML, /Firewalla sent 500 flows, but none were Lounge TV's to China \(CN\), so it may not filter flows this way\. Tell the developer\./);
});

test("a failure is said in plain words with a way to try again, and trying again asks again", async () => {
  let n = 0;
  const c = card(data(), async () => { n++; return n === 1 ? { ok: false, json: async () => ({ error: "Firewalla refused that token." }) } : { ok: true, json: async () => dest() }; });
  click(destBlock(c)); await c.done();
  assert.match(destBlock(c).innerHTML, /Firewalla refused that token\. <button type="button" class="toggle" data-act="retry">Try again<\/button>/);
  click(destBlock(c), "retry"); await c.done();
  assert.equal(n, 2);
  assert.match(destBlock(c).innerHTML, /Today: 11 connections/);
  const gone = card(data(), async () => { throw new Error("offline"); });
  click(destBlock(gone)); await gone.done();
  assert.match(destBlock(gone).innerHTML, /Couldn&#39;t reach BAMF\. Check that it is running and try again\./);
});

test("a place's name is escaped, an address-only place shows the address, and the card redrawing keeps what is open", async () => {
  const c = card(data(), answer(dest({ rows: [{ host: "<img src=x onerror=alert(1)>", ip: "1.1.1.1", port: 80, protocol: "tcp", up: 1, down: 1, connections: 1, blocked: 0 }, { host: "", ip: "198.51.100.7", port: 22, protocol: "tcp", up: 1, down: 1, connections: 1, blocked: 1 }], count: 2 })));
  click(destBlock(c)); await c.done();
  const out = destBlock(c).innerHTML;
  assert.doesNotMatch(out, /<img/);
  assert.match(out, /<span class="nm" title="198\.51\.100\.7">198\.51\.100\.7<small>:22 TCP<\/small><\/span>/);
  assert.match(out, /<span class="dest-blocked">all blocked<\/span>/);
  c.ctx.go();                                                                         // the card is redrawn, as it is whenever it reloads
  assert.match(destBlock(c).innerHTML, /fwt-dest-body/);
});

test("the styles for the list exist, and the flag isn't colour alone", () => {
  const css = readFileSync("BAMF/wwwroot/css/dashboard.css", "utf8");
  for (const sel of [".fwt-dest {", ".fwt-dest-body {", ".dest-row {", ".dest-row .nm {", ".dest-blocked {"]) assert.ok(css.includes(sel), sel);
});
