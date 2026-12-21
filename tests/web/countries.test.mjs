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
// The one-line limit helpers in settings.js (take() reads braces, and these are arrow functions).
const limitHelpers = ["const fwLimitBytes", "const fwLimitText"].map(start => settings.split("\n").find(l => l.startsWith(start)).trim()).join("\n");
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
  for (const id of ["fwCountries", "fwCtyAdd", "fwCtyFirst", "fwCtyDevice", "fwCtyTag"]) assert.match(html, new RegExp(`id="${id}"[^>]*aria-label="[^"]+"`), `${id} has no label`);
  assert.doesNotMatch(html, /id="fwCtyList"|id="fwCtySave"/);          // the code box and its Save button are gone: adding and removing save at once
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
    // A drawn block keeps its own focusable buttons, and the page's blocks are the ones the card last drew, as in a real page.
    document: { createElement: () => ({ style: {}, dataset: {}, className: "", innerHTML: "", _f: {}, querySelector(sel) { return this._f[sel] ??= { sel, focused: false, focus() { this.focused = true; } }; } }),
      querySelectorAll: () => els.fwCountriesBody.children.filter(e => e.className === "fwt-dest") } });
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
  const pickerState = settings.split("\n").filter(l => l.startsWith("let fwCtyChoices") || l.startsWith("const FW_CTY_MOST")).map(l => l.trim()).join("\n");
  vm.runInContext([pickerState, take(settings, "function fwReadLine("), take(settings, "function fwCtyLabel("), take(settings, "function fwLimitSplit("), limitHelpers, take(settings, "function fwCtyChipsHtml("), take(settings, "function renderFwCtyPicker("), take(settings, "function renderFwCountryLimits("), take(settings, "function renderFwCountries("), "globalThis.go = renderFwCountries;"].join(";\n"), ctx);
  ctx.go({ alertsOn: true }, src);
  return els;
}
const src = (extra = {}) => ({ on: true, countries: true, countryList: ["CN", "RU"], countryFirst: false, countryExcludedDevices: [], countryExcludedTags: [], tags: ["kids", "iot"],
  countryState: "ok", countryDetail: "2 devices talked to CN, RU today", countryAt: "2026-12-19T12:00:00Z", countriesLastRead: new Date().toISOString(), countryEvery: 900, ...extra });

test("while watching is off, everything under the switch is disabled and says why", () => {
  const e = rows(src({ countries: false }));
  assert.equal(e.fwCountryStatus.textContent, "Off.");
  for (const id of ["fwCtyAdd", "fwCtyFirst", "fwCtyDevice", "fwCtyTag", "fwCtyDevAdd", "fwCtyTagAdd"]) {
    assert.equal(e[id].disabled, true, id);
    assert.equal(e[id].title, "Switch on Watch countries first", id);
  }
});

test("switched on it shows the list, how it is doing and when it last read", () => {
  const e = rows(src());
  assert.match(e.fwCtyChips.innerHTML, /data-code="CN"[^>]*>CN \u00d7<\/button>.*data-code="RU"[^>]*>RU \u00d7<\/button>/);   // no names to hand in this fixture: the codes show
  assert.match(e.fwCountryStatus.textContent, /^On\. 2 devices talked to CN, RU today/);
  assert.match(e.fwCountryRead.textContent, /Last read from Firewalla: just now, about every 15 minutes\./);
  assert.equal(e.fwCtyAdd.disabled, false);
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

test("the list is saved as codes by the picker, and each switch posts its own setting", () => {
  assert.match(settings, /\{ id: "firewalla", countryList: fwCtyWanted\.slice\(\) \}/);
  assert.match(settings, /\{ id: "firewalla", countries: on \}/);
  assert.match(settings, /\{ id: "firewalla", countryFirst: on \}/);
  assert.match(settings, /excludeMacs: \[\.\.\./);
  assert.match(settings, /excludeTags: \[\.\.\./);
});

// ---- the two upload alerts

test("the upload controls have a label or an accessible name, and the buttons say what they do", () => {
  for (const id of ["fwCtyLimit", "fwCtyUsual", "fwCtyLimitAmount", "fwCtyLimitUnit", "fwCtyRuleDevice", "fwCtyRuleTag", "fwCtyRuleAmount", "fwCtyRuleUnit", "fwCtyRuleCountry", "fwCtyRuleCountryAmount", "fwCtyRuleCountryUnit"]) assert.match(html, new RegExp(`id="${id}"[^>]*aria-label="[^"]+"`), `${id} has no label`);
  assert.match(html, /<label for="fwCtyLimitAmount">All devices<\/label>/);
  assert.match(html, /id="fwCtyLimitSave">Save limit</);
  assert.match(html, /id="fwCtyRuleDevAdd">Limit device</);
  assert.match(html, /id="fwCtyRuleTagAdd">Limit tag</);
  assert.match(html, /id="fwCtyRuleCountryAdd">Limit country</);
  assert.match(html, /id="fwCtyLimitAmount" type="number" min="1" step="1"/);
});

test("each limit has a unit box with kB, MB and GB, MB first chosen", () => {
  for (const id of ["fwCtyLimitUnit", "fwCtyRuleUnit", "fwCtyRuleCountryUnit"]) {
    const m = html.match(new RegExp(`<select[^>]*id="${id}"[^>]*>(.*?)</select>`));
    assert.ok(m, id);
    assert.deepEqual([...m[1].matchAll(/<option value="([^"]+)"( selected)?>/g)].map(o => [o[1], !!o[2]]), [["kB", false], ["MB", true], ["GB", false]], id);
  }
});

test("while watching is off the upload controls are disabled and say why", () => {
  const e = rows(src({ countries: false, countryLimit: true }));
  for (const id of ["fwCtyLimit", "fwCtyUsual", "fwCtyTotal", "fwCtyTotalAmount", "fwCtyTotalUnit", "fwCtyTotalSave", "fwCtyLimitAmount", "fwCtyLimitUnit", "fwCtyLimitSave", "fwCtyRuleDevice", "fwCtyRuleTag", "fwCtyRuleAmount", "fwCtyRuleUnit", "fwCtyRuleTagAdd", "fwCtyRuleCountry", "fwCtyRuleCountryAmount", "fwCtyRuleCountryUnit", "fwCtyRuleCountryAdd"]) {
    assert.equal(e[id].disabled, true, id);
    assert.equal(e[id].title, "Switch on Watch countries first", id);
  }
  assert.match(e.fwCtyLimitStatus.textContent, /^On, but waiting: switch on Watch countries above\./);
});

test("each upload alert says whether it is off, waiting or on, and the limit it is on at", () => {
  const off = rows(src());
  assert.equal(off.fwCtyLimitStatus.textContent, "Off.");
  assert.equal(off.fwCtyUsualStatus.textContent, "Off.");
  assert.deepEqual([off.fwCtyLimitAmount.value, off.fwCtyLimitUnit.value], [100, "MB"]);      // the default shows even before anything is saved
  assert.equal(rows(src({ countryLimit: true, countryLimitBytes: 250e6 })).fwCtyLimitStatus.textContent, "On. 250 MB a day.");
  assert.equal(rows(src({ countryLimit: true, countryLimitBytes: 100e6, countryLimits: [{ kind: "tag", key: "iot", name: "iot", bytes: 5e6 }] })).fwCtyLimitStatus.textContent, "On. 100 MB a day, with 1 other limit.");
  assert.match(rows(src({ countryLimit: true, countryLimits: [{ kind: "tag", key: "a", name: "a", bytes: 5e6 }, { kind: "tag", key: "b", name: "b", bytes: 5e6 }] })).fwCtyLimitStatus.textContent, /with 2 other limits\./);
  assert.match(rows(src({ countryLimit: true, countryList: [] })).fwCtyLimitStatus.textContent, /waiting: add a country above/);
});

test("a limit is shown in the largest unit that makes it a whole number", () => {
  for (const [bytes, want] of [[100e6, [100, "MB"]], [500e3, [500, "kB"]], [2e9, [2, "GB"]], [1e9, [1, "GB"]], [1500e3, [1500, "kB"]], [1e3, [1, "kB"]], [100e9, [100, "GB"]], [1_234_567, [1235, "kB"]]]) {
    const e = rows(src({ countryLimit: true, countryLimitBytes: bytes }));
    assert.deepEqual([e.fwCtyLimitAmount.value, e.fwCtyLimitUnit.value], want, String(bytes));
  }
  assert.equal(rows(src({ countryLimit: true, countryLimitBytes: 500e3 })).fwCtyLimitStatus.textContent, "On. 500 kB a day.");
  assert.equal(rows(src({ countryLimit: true, countryLimitBytes: 2e9 })).fwCtyLimitStatus.textContent, "On. 2 GB a day.");
});

test("the usual-traffic alert says how far its first week has got, and is quiet about it once done", () => {
  assert.equal(rows(src({ countryUsual: true, countryTrackedDays: 3, countryUsualQuietDays: 7 })).fwCtyUsualStatus.textContent, "On. Learning what is usual: 3 of 7 days so far, so no alerts yet.");
  assert.equal(rows(src({ countryUsual: true, countryTrackedDays: 9, countryUsualQuietDays: 7 })).fwCtyUsualStatus.textContent, "On.");
  assert.equal(rows(src({ countryUsual: true })).fwCtyUsualStatus.textContent, "On. Learning what is usual: 0 of 7 days so far, so no alerts yet.");
});

test("each limit is a name button that changes it and a cross button that takes it away, both named for what they do", () => {
  const hosts = [{ mac: "aa:bb:cc:00:00:01", name: "Lounge TV", ip: "192.168.30.11" }, { mac: "AA:BB:CC:00:00:02", name: "Laptop", ip: "192.168.30.12" }];
  const e = rows(src({ countryLimit: true, countryLimits: [{ kind: "device", key: "AA:BB:CC:00:00:01", name: "Lounge TV", bytes: 3e6 }, { kind: "tag", key: "iot", name: "iot", bytes: 8e3 }] }), hosts);
  assert.match(e.fwCtyRules.innerHTML, /data-act="edit" data-kind="device" data-key="AA:BB:CC:00:00:01"[^>]*aria-label="Change the 3 MB limit for Lounge TV">Lounge TV \u00b7 3 MB</);
  assert.match(e.fwCtyRules.innerHTML, /data-act="remove" data-kind="device" data-key="AA:BB:CC:00:00:01"[^>]*aria-label="Remove the 3 MB limit for Lounge TV">\u00d7</);
  assert.match(e.fwCtyRules.innerHTML, /data-act="edit" data-kind="tag" data-key="iot"[^>]*aria-label="Change the 8 kB limit for tag iot">tag: iot \u00b7 8 kB</);
  assert.match(e.fwCtyRules.innerHTML, /data-act="remove" data-kind="tag" data-key="iot"[^>]*aria-label="Remove the 8 kB limit for tag iot">\u00d7</);
});

test("a device, tag or country that has a limit stays in its list, marked with the limit, so it can be changed", () => {
  const hosts = [{ mac: "aa:bb:cc:00:00:01", name: "Lounge TV", ip: "192.168.30.11" }, { mac: "AA:BB:CC:00:00:02", name: "Laptop", ip: "192.168.30.12" }];
  const e = rows(src({ countryLimit: true, countryLimits: [{ kind: "device", key: "AA:BB:CC:00:00:01", name: "Lounge TV", bytes: 3e6 }, { kind: "tag", key: "iot", name: "iot", bytes: 8e3 }, { kind: "country", key: "CN", name: "China (CN)", bytes: 20e6 }],
    countryLabels: { CN: "China (CN)", RU: "Russia (RU)" } }), hosts);
  assert.match(e.fwCtyRuleDevice.innerHTML, /value="AA:BB:CC:00:00:01">[^<]*Lounge TV[^<]* \u00b7 limit 3 MB</);
  assert.match(e.fwCtyRuleDevice.innerHTML, /value="AA:BB:CC:00:00:02">Laptop/);
  assert.doesNotMatch(e.fwCtyRuleDevice.innerHTML, /AA:BB:CC:00:00:02">[^<]*limit/);                 // no limit, no mark
  assert.match(e.fwCtyRuleTag.innerHTML, /value="iot">iot \u00b7 limit 8 kB</);
  assert.match(e.fwCtyRuleTag.innerHTML, /value="kids">kids</);
  assert.match(e.fwCtyRuleCountry.innerHTML, /value="CN">China \(CN\) \u00b7 limit 20 MB</);
  assert.match(e.fwCtyRuleCountry.innerHTML, /value="RU">Russia \(RU\)</);
  assert.equal(e.fwCtyRuleCountryAdd.disabled, false);
});

test("a country in the limit list is named, and a code with no name is shown as it is", () => {
  const e = rows(src({ countryLimit: true, countryList: ["CN", "ZZ"], countryLabels: { CN: "China (CN)", ZZ: "ZZ" } }));
  assert.match(e.fwCtyRuleCountry.innerHTML, /value="CN">China \(CN\)</);
  assert.match(e.fwCtyRuleCountry.innerHTML, /value="ZZ">ZZ</);
  assert.match(rows(src({ countryList: [] })).fwCtyRuleCountry.innerHTML, /No countries yet/);
  assert.equal(rows(src({ countryList: [] })).fwCtyRuleCountryAdd.disabled, true);
});

test("a limit for a country is a chip with the country's name", () => {
  const e = rows(src({ countryLimit: true, countryLimits: [{ kind: "country", key: "CN", name: "China (CN)", bytes: 20e6 }] }));
  assert.match(e.fwCtyRules.innerHTML, /data-act="edit" data-kind="country" data-key="CN"[^>]*aria-label="Change the 20 MB limit for China \(CN\)">China \(CN\) \u00b7 20 MB</);
  assert.match(e.fwCtyRules.innerHTML, /data-act="remove" data-kind="country" data-key="CN"[^>]*aria-label="Remove the 20 MB limit for China \(CN\)">\u00d7</);
});

test("a name in a limit chip is escaped, and with no limits it says every device has the one above", () => {
  const e = rows(src({ countryLimits: [{ kind: "device", key: "AA:BB:CC:00:00:01", name: "<img src=x onerror=alert(1)>", bytes: 3e6 }] }));
  assert.doesNotMatch(e.fwCtyRules.innerHTML, /<img/);
  assert.match(rows(src({ tags: [] })).fwCtyRules.innerHTML, /No other limits: every device has the one above\./);
  const none = rows(src({ tags: [] }), []);
  assert.equal(none.fwCtyRuleDevAdd.disabled, true);
  assert.equal(none.fwCtyRuleTagAdd.disabled, true);
  assert.match(none.fwCtyRuleTag.innerHTML, /No tags yet/);
  assert.match(none.fwCtyRuleDevice.innerHTML, /No devices yet/);
});

test("the limit boxes are not overwritten while you type in them", () => {
  const els = new Proxy({}, { get(t, id) { return t[id] ??= { id, hidden: false, textContent: "", value: "", innerHTML: "", disabled: false, title: "", querySelectorAll: () => [] }; } });
  const ctx = vm.createContext({ $: id => els[id], document: { activeElement: els.fwCtyLimitAmount }, esc, setToggleState() {}, dispName: h => h.name, hosts: [] });
  vm.runInContext(take(settings, "function fwCtyLabel(") + ";" + take(settings, "function fwLimitSplit(") + ";" + limitHelpers + ";" + take(settings, "function renderFwCountryLimits(") + ";globalThis.go = renderFwCountryLimits;", ctx);
  els.fwCtyLimitAmount.value = "12"; els.fwCtyLimitUnit.value = "kB";
  ctx.go(src({ countryLimitBytes: 100e6 }), true, ["CN"], "");
  assert.deepEqual([els.fwCtyLimitAmount.value, els.fwCtyLimitUnit.value], ["12", "kB"]);
  ctx.document.activeElement = els.fwCtyLimitUnit;                                   // choosing a unit counts as typing too
  ctx.go(src({ countryLimitBytes: 100e6 }), true, ["CN"], "");
  assert.deepEqual([els.fwCtyLimitAmount.value, els.fwCtyLimitUnit.value], ["12", "kB"]);
});

test("a device you are choosing for a limit stays chosen when the page redraws", () => {
  const els = new Proxy({}, { get(t, id) { return t[id] ??= { id, hidden: false, textContent: "", value: "", innerHTML: "", disabled: false, title: "", querySelectorAll: () => [], options: [] }; } });
  const ctx = vm.createContext({ $: id => els[id], document: { activeElement: null }, esc, setToggleState() {}, dispName: h => h.name, hosts: [{ mac: "AA:BB:CC:00:00:01", name: "Lounge TV" }, { mac: "AA:BB:CC:00:00:02", name: "Laptop" }] });
  vm.runInContext(take(settings, "function fwCtyLabel(") + ";" + take(settings, "function fwLimitSplit(") + ";" + limitHelpers + ";" + take(settings, "function renderFwCountryLimits(") + ";globalThis.go = renderFwCountryLimits;", ctx);
  els.fwCtyRuleDevice.value = "AA:BB:CC:00:00:02";
  // a real select reports its options; the stand-in does the same once its html is set
  Object.defineProperty(els.fwCtyRuleDevice, "innerHTML", { get() { return this._h || ""; }, set(h) { this._h = h; this.options = [...h.matchAll(/value="([^"]*)"/g)].map(m => ({ value: m[1] })); } });
  ctx.go(src({ countryLimit: true }), true, ["CN"], "");
  assert.equal(els.fwCtyRuleDevice.value, "AA:BB:CC:00:00:02");
});

test("pressing a limit's name puts it in the boxes above to change", () => {
  const els = new Proxy({}, { get(t, id) { return t[id] ??= { id, value: "", focus() { this.focused = true; } }; } });
  const said = [];
  const ctx = vm.createContext({ $: id => els[id], toast: m => said.push(m) });
  vm.runInContext(take(settings, "function fwLimitSplit(") + ";" + take(settings, "function fwCtyLoadRule(") + ";globalThis.load = fwCtyLoadRule;", ctx);
  ctx.load({ kind: "country", key: "CN", name: "China (CN)", bytes: 20e6 });
  assert.deepEqual([els.fwCtyRuleCountry.value, els.fwCtyRuleCountryAmount.value, els.fwCtyRuleCountryUnit.value, els.fwCtyRuleCountryAmount.focused], ["CN", 20, "MB", true]);
  assert.match(said.at(-1), /Change the limit for China \(CN\), then press Limit country/);
  ctx.load({ kind: "tag", key: "iot", name: "iot", bytes: 8e3 });
  assert.deepEqual([els.fwCtyRuleTag.value, els.fwCtyRuleAmount.value, els.fwCtyRuleUnit.value], ["iot", 8, "kB"]);
  ctx.load({ kind: "device", key: "AA:BB:CC:00:00:01", name: "Lounge TV", bytes: 2e9 });
  assert.deepEqual([els.fwCtyRuleDevice.value, els.fwCtyRuleAmount.value, els.fwCtyRuleUnit.value], ["AA:BB:CC:00:00:01", 2, "GB"]);
  assert.match(said.at(-1), /press Limit device/);
});

test("each upload control posts its own setting in bytes, and a limit outside 1 kB to 100 GB or not whole is refused before it is sent", () => {
  assert.match(settings, /\{ id: "firewalla", countryLimit: on \}/);
  assert.match(settings, /\{ id: "firewalla", countryUsual: on \}/);
  assert.match(settings, /\{ id: "firewalla", countryLimitBytes: bytes \}/);
  assert.match(settings, /countryLimits: \[\.\.\.rules, \{ kind, key, bytes \}\]/);
  assert.match(settings, /\.filter\(r => !\(r\.kind === kind && r\.key\.toLowerCase\(\) === key\.toLowerCase\(\)\)\)/);   // setting a limit again replaces the old one, it doesn't pile up
  assert.match(settings, /fwCtyRuleAdd\("country", \$\("fwCtyRuleCountry"\)\.value, "fwCtyRuleCountryAmount", "fwCtyRuleCountryUnit"\)/);
  assert.match(settings, /\$\("fwCtyLimitAmount"\)\.onkeydown = e => \{ if \(e\.key === "Enter"\)/);
  assert.doesNotMatch(settings, /countryLimitMb|\bmb: r\.mb/);                      // nothing still sends the old whole-megabyte shape
  const boxes = {};
  const ctx = vm.createContext({ toast: m => { ctx.said = m; }, $: id => (boxes[id] ??= { value: "", focus() {} }), fwCtySource: () => ({}) });
  vm.runInContext(limitHelpers + ";" + take(settings, "function fwCtyBytes(") + ";globalThis.bytes = fwCtyBytes;", ctx);
  for (const [typed, unit, want] of [["25", "MB", 25e6], [" 7 ", "kB", 7e3], ["100", "GB", 100e9], ["1", "kB", 1e3], ["999", "kB", 999e3], ["1000", "kB", 1e6],
    ["101", "GB", null], ["100001", "MB", null], ["", "MB", null], ["0", "kB", null], ["2.5", "MB", null], ["abc", "MB", null], ["-3", "MB", null]]) {
    boxes.a = { value: typed, focus() {} }; boxes.u = { value: unit, focus() {} }; ctx.said = "";
    assert.equal(ctx.bytes("a", "u"), want, JSON.stringify([typed, unit]));
    if (want === null) assert.match(ctx.said, /whole number and choose kB, MB or GB: a limit is from 1 kB to 100 GB/);
  }
});

test("the rules list sends the edit and remove presses to the right action", () => {
  assert.match(settings, /if \(b\.dataset\.act === "edit"\) \{ if \(rule\) fwCtyLoadRule\(rule\); return; \}/);
  assert.match(settings, /all\.filter\(r => r !== rule\)\.map\(r => \(\{ kind: r\.kind, key: r\.key, bytes: r\.bytes \}\)\)/);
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
const click = (el, act = "toggle", view = "") => el.onclick({ target: { closest: () => ({ dataset: { act, view } }) } });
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

test("a card showing 7 or 30 days asks for that many and says so, and asks again for the other when the range is changed", async () => {
  const asked = [];
  const c = card(data({ days: 7, daysKept: 7 }), async u => { asked.push(u); return { ok: true, json: async () => dest({ days: 7 }) }; });
  click(destBlock(c));
  assert.match(asked[0], /&days=7$/);
  await c.done();
  assert.match(destBlock(c).innerHTML, /The last 7 days: 11 connections/);
  const month = card(data({ days: 30, daysKept: 30 }), async u => { asked.push(u); return { ok: true, json: async () => dest({ days: 30 }) }; });
  click(destBlock(month));
  assert.match(asked[1], /&days=30$/);
  await month.done();
  assert.match(destBlock(month).innerHTML, /The last 30 days: 11 connections/);
});

test("yesterday and today still reads as that, for an answer from a server that gives it", async () => {
  const c = card(data(), answer(dest({ days: 2 })));
  click(destBlock(c)); await c.done();
  assert.match(destBlock(c).innerHTML, /Yesterday and today: 11 connections/);
});

test("a longer range says it can take a few seconds while it waits; today doesn't", async () => {
  const month = card(data({ days: 30, daysKept: 30 }), () => new Promise(() => {}));
  click(destBlock(month));
  assert.match(destBlock(month).innerHTML, /Asking Firewalla\u2026 A longer range can take a few seconds\./);
  const today = card(data(), () => new Promise(() => {}));
  click(destBlock(today));
  assert.doesNotMatch(destBlock(today).innerHTML, /longer range/);
});

test("a read that was cut off says how far back it got and how much of the period it covers", async () => {
  const oldest = "2026-12-19T14:03:00Z";
  const back = new Date(oldest).toLocaleString(undefined, { day: "numeric", month: "short", hour: "numeric", minute: "2-digit" });
  const c = card(data({ days: 7, daysKept: 7 }), answer(dest({ days: 7, truncated: true, scanned: 3000, oldest, up: 412_000_000, periodUp: 1_200_000_000 })));
  click(destBlock(c)); await c.done();
  const out = destBlock(c).innerHTML;
  assert.ok(out.includes(`Only the newest 3,000 flows were read, back to ${back}; older ones aren't here.`), out);
  assert.match(out, / They cover 412\.0 MB of the 1\.20 GB sent in the last 7 days\./);
});

test("the coverage is left out when BAMF's own totals are missing or smaller than what was read, since a share over 100% would mislead", async () => {
  for (const periodUp of [0, 1_000]) {
    const c = card(data({ days: 7, daysKept: 7 }), answer(dest({ days: 7, truncated: true, scanned: 3000, oldest: "2026-12-19T14:03:00Z", up: 412_000_000, periodUp })));
    click(destBlock(c)); await c.done();
    assert.doesNotMatch(destBlock(c).innerHTML, /They cover/);
    assert.match(destBlock(c).innerHTML, /Only the newest 3,000 flows were read, back to /);
  }
  const none = card(data({ days: 7, daysKept: 7 }), answer(dest({ days: 7, truncated: true, scanned: 3000 })));   // no time on any flow
  click(destBlock(none)); await none.done();
  assert.match(destBlock(none).innerHTML, /Only the newest 3,000 flows were read; older ones aren't here\./);
});

test("a read that wasn't cut off says where Firewalla's flows start only when that is a day or more after the span began, and only for 7 and 30 days", async () => {
  const start = new Date("2026-12-14T10:00:00Z").toLocaleDateString(undefined, { day: "numeric", month: "short" });
  const late = card(data({ days: 30, daysKept: 30 }), answer(dest({ days: 30, from: "2026-11-21", oldest: "2026-12-14T10:00:00Z" })));
  click(destBlock(late)); await late.done();
  assert.ok(destBlock(late).innerHTML.includes(`Firewalla's flows here start on ${start}.`), destBlock(late).innerHTML);
  const near = card(data({ days: 30, daysKept: 30 }), answer(dest({ days: 30, from: "2026-11-21", oldest: "2026-11-21T08:00:00Z" })));
  click(destBlock(near)); await near.done();
  assert.doesNotMatch(destBlock(near).innerHTML, /flows here start/);
  const today = card(data(), answer(dest({ days: 1, from: "2026-12-19", oldest: "2026-12-19T10:00:00Z" })));
  click(destBlock(today)); await today.done();
  assert.doesNotMatch(destBlock(today).innerHTML, /flows here start/);
});

test("an empty answer for a longer range says so in the same words", async () => {
  const c = card(data({ days: 7, daysKept: 7 }), answer(dest({ days: 7, matched: 0, scanned: 0, rows: [], count: 0, up: 0, down: 0, connections: 0, blocked: 0 })));
  click(destBlock(c)); await c.done();
  assert.match(destBlock(c).innerHTML, /Firewalla has no flows from Lounge TV to China \(CN\) in the last 7 days\. It may keep less history than that\./);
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

// ---- the Places | Ports switch, and the downloads

const portsFixture = (extra = {}) => dest({
  portCount: 3,
  ports: [
    { protocol: "tcp", port: 443, name: "HTTPS", connections: 2, blocked: 0, up: 9000, down: 1000, connectionShare: 0.1818, byteShare: 0.9 },
    { protocol: "udp", port: 123, name: "NTP", connections: 9, blocked: 4, up: 155, down: 105, connectionShare: 0.8182, byteShare: 0.0234 },
    { protocol: "udp", port: 8123, name: "", connections: 1, blocked: 0, up: 5, down: 5, connectionShare: 0.004, byteShare: 0 },
  ],
  portsOther: null, ...extra });

test("the switch is there once the server sends ports, starts on Places, and is left out for a server that doesn't", async () => {
  const c = card(data(), answer(portsFixture()));
  click(destBlock(c)); await c.done();
  const out = destBlock(c).innerHTML;
  assert.match(out, /<div class="dest-switch" role="group" aria-label="Show this traffic by">/);
  assert.match(out, /data-view="places" aria-pressed="true">Places<\/button>/);
  assert.match(out, /data-view="ports" aria-pressed="false">Ports<\/button>/);
  assert.match(out, /<span class="nm" title="cdn\.example\.cn">/);                 // the places are what shows first
  const old = card(data(), answer(dest()));
  click(destBlock(old)); await old.done();
  assert.doesNotMatch(destBlock(old).innerHTML, /dest-switch/);
});

test("pressing Ports lists each port with its name and both shares, without asking Firewalla again, and puts the keyboard back on the button", async () => {
  let n = 0;
  const c = card(data(), async () => { n++; return { ok: true, json: async () => portsFixture() }; });
  click(destBlock(c)); await c.done();
  click(destBlock(c), "view", "ports");
  assert.equal(n, 1);
  const out = destBlock(c).innerHTML;
  assert.match(out, /data-view="places" aria-pressed="false">Places/);
  assert.match(out, /data-view="ports" aria-pressed="true">Ports/);
  assert.match(out, /Shares are of the connections, and of the bytes sent and received\./);
  assert.match(out, /<div class="dest-head" aria-hidden="true"><span>Port<\/span><span>connections \u00b7 traffic<\/span><\/div>/);
  assert.match(out, /<span class="nm" title="TCP 443">TCP 443<small>HTTPS \u00b7 2 connections \u00b7 10 kB<\/small><\/span><span class="amt" title="18% of the connections, 90% of the traffic">18% \u00b7 90%<\/span>/);
  assert.match(out, /<span class="nm" title="UDP 123">UDP 123<small>NTP \u00b7 9 connections \u00b7 260 B<\/small><\/span><span class="amt"[^>]*>82% \u00b7 2%<\/span><span class="dest-blocked">4 of 9 blocked<\/span>/);
  assert.doesNotMatch(out, /cdn\.example\.cn/);                                     // the places are gone while the ports show
  assert.equal(destBlock(c).querySelector('[data-view="ports"]').focused, true);
  click(destBlock(c), "view", "places");                                                // and back
  assert.match(destBlock(c).innerHTML, /<span class="nm" title="cdn\.example\.cn">/);
  assert.equal(destBlock(c).querySelector('[data-view="places"]').focused, true);
  assert.equal(n, 1);
});

test("a share that is there but tiny reads <1%, none reads 0%, and a port with no name shows just its number", async () => {
  const c = card(data(), answer(portsFixture()));
  click(destBlock(c)); await c.done();
  click(destBlock(c), "view", "ports");
  const out = destBlock(c).innerHTML;
  assert.match(out, /<span class="nm" title="UDP 8123">UDP 8123<small>1 connection \u00b7 10 B<\/small><\/span><span class="amt"[^>]*>&lt;1% \u00b7 0%<\/span>/);
});

test("the ports past the first few fold into one row, and a flow with no port is called that", async () => {
  const c = card(data(), answer(portsFixture({
    ports: [{ protocol: "icmp", port: 0, name: "", connections: 3, blocked: 0, up: 0, down: 0, connectionShare: 0.3, byteShare: 0 }],
    portsOther: { ports: 7, connections: 7, blocked: 2, up: 100, down: 50, connectionShare: 0.7, byteShare: 1 } })));
  click(destBlock(c)); await c.done();
  click(destBlock(c), "view", "ports");
  const out = destBlock(c).innerHTML;
  assert.match(out, /<span class="nm" title="ICMP">ICMP<small>3 connections \u00b7 0 B<\/small>/);
  assert.match(out, /<span class="nm" title="7 other ports">7 other ports<small>7 connections \u00b7 150 B<\/small><\/span><span class="amt"[^>]*>70% \u00b7 100%<\/span><span class="dest-blocked">2 of 7 blocked<\/span>/);
});

test("the download is for what is showing, for the span the card is on, and says when the read was cut off", async () => {
  const c = card(data({ days: 30, daysKept: 30 }), answer(portsFixture({ days: 30 })));
  click(destBlock(c)); await c.done();
  assert.match(destBlock(c).innerHTML, /<a class="toggle" href="\/api\/firewalls\/countries\/destinations\/export\?mac=AA%3ABB%3ACC%3A00%3A00%3A01&region=CN&days=30&view=places" download>Download the places as CSV<\/a>/);
  click(destBlock(c), "view", "ports");
  assert.match(destBlock(c).innerHTML, /&days=30&view=ports" download>Download the ports as CSV<\/a>/);
  const cut = card(data(), answer(portsFixture({ truncated: true, scanned: 3000 })));
  click(destBlock(cut)); await cut.done();
  assert.match(destBlock(cut).innerHTML, />Download the places as CSV \(newest 3,000 flows\)<\/a>/);
});

test("the styles for the switch, the header and the download are there", () => {
  const css = readFileSync("BAMF/wwwroot/css/dashboard.css", "utf8");
  for (const sel of [".dest-switch {", ".dest-switch .toggle[aria-pressed=\"true\"] {", ".dest-head {", ".dest-download {"]) assert.ok(css.includes(sel), sel);
});

// ---- the total for all devices

test("the total has its own switch, status line, amount box with a unit, and save button, off by default and labelled", () => {
  assert.match(html, /<span class="set-label">Alert on a large total/);
  assert.match(html, /id="fwCtyTotal" aria-label="Alert when all devices together send a watched country more than the total" aria-pressed="false"/);
  assert.match(html, /<span class="set-hint" id="fwCtyTotalStatus"><\/span>/);
  assert.match(html, /Off by default\./);
  assert.match(html, /<label for="fwCtyTotalAmount">Per country<\/label>/);
  assert.match(html, /id="fwCtyTotalAmount" type="number" min="1" step="1"/);
  assert.match(html, /id="fwCtyTotalSave">Save total</);
  const m = html.match(/<select[^>]*id="fwCtyTotalUnit"[^>]*>(.*?)<\/select>/);
  assert.deepEqual([...m[1].matchAll(/<option value="([^"]+)"( selected)?>/g)].map(o => [o[1], !!o[2]]), [["kB", false], ["MB", false], ["GB", true]]);   // GB, since the total is a gigabyte unless changed
  for (const id of new Set([...settings.matchAll(/\$\("(fwCtyTotal[A-Za-z]*)"\)/g)].map(x => x[1]))) assert.ok(html.includes(`id="${id}"`), `$("${id}") has no element`);
});

test("the total says whether it is off, waiting or on, and the amount it is on at", () => {
  assert.equal(rows(src()).fwCtyTotalStatus.textContent, "Off.");
  assert.match(rows(src({ countries: false, countryTotal: true })).fwCtyTotalStatus.textContent, /^On, but waiting: switch on Watch countries above\./);
  assert.match(rows(src({ countryTotal: true, countryList: [] })).fwCtyTotalStatus.textContent, /waiting: add a country above/);
  assert.equal(rows(src({ countryTotal: true, countryTotalBytes: 1e9 })).fwCtyTotalStatus.textContent, "On. 1 GB a day to each country.");
  assert.equal(rows(src({ countryTotal: true, countryTotalBytes: 250e6 })).fwCtyTotalStatus.textContent, "On. 250 MB a day to each country.");
  assert.equal(rows(src({ countryTotal: true, countryTotalBytes: 1e12 })).fwCtyTotalStatus.textContent, "On. 1000 GB a day to each country.");
  assert.equal(rows(src({ countryTotal: true })).fwCtyTotalStatus.textContent, "On. 1 GB a day to each country.");     // nothing saved yet: the default
  const e = rows(src({ countries: false, countryTotal: true }));
  assert.deepEqual([e.fwCtyTotalAmount.value, e.fwCtyTotalUnit.value], [1, "GB"]);
});

test("the total's boxes show what is saved unless you are typing in them", () => {
  const els = new Proxy({}, { get(t, id) { return t[id] ??= { id, hidden: false, textContent: "", value: "", innerHTML: "", disabled: false, title: "", querySelectorAll: () => [] }; } });
  const ctx = vm.createContext({ $: id => els[id], document: { activeElement: els.fwCtyTotalAmount }, esc, setToggleState() {}, dispName: h => h.name, hosts: [] });
  vm.runInContext(take(settings, "function fwCtyLabel(") + ";" + take(settings, "function fwLimitSplit(") + ";" + limitHelpers + ";" + take(settings, "function renderFwCountryLimits(") + ";globalThis.go = renderFwCountryLimits;", ctx);
  els.fwCtyTotalAmount.value = "7"; els.fwCtyTotalUnit.value = "MB";
  ctx.go(src({ countryTotalBytes: 5e9 }), true, ["CN"], "");
  assert.deepEqual([els.fwCtyTotalAmount.value, els.fwCtyTotalUnit.value], ["7", "MB"]);
  ctx.document.activeElement = null;
  ctx.go(src({ countryTotalBytes: 5e9 }), true, ["CN"], "");
  assert.deepEqual([els.fwCtyTotalAmount.value, els.fwCtyTotalUnit.value], [5, "GB"]);
});

test("the total's switch and amount post their own fields, and an amount outside 1 kB to 1000 GB or not whole is refused with its own words", () => {
  assert.match(settings, /\{ id: "firewalla", countryTotal: on \}/);
  assert.match(settings, /\{ id: "firewalla", countryTotalBytes: bytes \}/);
  assert.match(settings, /\$\("fwCtyTotalAmount"\)\.onkeydown = e => \{ if \(e\.key === "Enter"\)/);
  const boxes = {};
  const ctx = vm.createContext({ toast: m => { ctx.said = m; }, $: id => (boxes[id] ??= { value: "", focus() {} }), fwCtySource: () => ({}) });
  vm.runInContext(limitHelpers + ";" + take(settings, "function fwCtyBytes(") + ";globalThis.bytes = fwCtyBytes;", ctx);
  for (const [typed, unit, want] of [["1", "GB", 1e9], ["500", "MB", 500e6], ["1000", "GB", 1e12], ["1", "kB", 1e3], ["1001", "GB", null], ["1000001", "MB", null], ["", "GB", null], ["0", "GB", null], ["2.5", "GB", null], ["abc", "GB", null]]) {
    boxes.a = { value: typed, focus() {} }; boxes.u = { value: unit, focus() {} }; ctx.said = "";
    assert.equal(ctx.bytes("a", "u", true), want, JSON.stringify([typed, unit]));
    if (want === null) assert.match(ctx.said, /whole number and choose kB, MB or GB: a total is from 1 kB to 1000 GB/);
  }
  boxes.a = { value: "150", focus() {} }; boxes.u = { value: "GB", focus() {} };                           // 150 GB is fine for a total, too much for a limit
  assert.equal(ctx.bytes("a", "u", true), 150e9);
  assert.equal(ctx.bytes("a", "u"), null);
  assert.match(ctx.said, /a limit is from 1 kB to 100 GB/);
});
