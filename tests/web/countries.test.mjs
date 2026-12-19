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
  const card = take(activity, "function renderFwCountriesCard(") + take(activity, "async function loadFwCountries(");
  for (const id of new Set([...card.matchAll(/\$\("(fwCountries[A-Za-z]*)"\)/g)].map(m => m[1]))) assert.ok(html.includes(`id="${id}"`), `$("${id}") has no element`);
  const set = take(settings, "function renderFwCountries(") + settings.slice(settings.indexOf('$("fwCountries").onclick'), settings.indexOf('$("fwTest").onclick'));
  const used = new Set([...set.matchAll(/\$\("(fw(?:Countr|Cty)[A-Za-z]*)"\)/g)].map(m => m[1]));
  assert.ok(used.size >= 12, "the settings code looks short");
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

function card(d) {
  const els = new Proxy({}, { get(t, id) {
    return t[id] ??= id === "fwCountriesBody"
      ? { id, children: [], _html: "", get innerHTML() { return this._html; }, set innerHTML(v) { this._html = v; this.children = []; }, appendChild(r) { this.children.push(r); } }
      : { id, hidden: false, textContent: "", querySelectorAll: () => id === "fwCountriesRange" ? ranges : [] };
  } });
  const ranges = [1, 7, 30].map(n => ({ dataset: { days: String(n) }, pressed: null, setAttribute(k, v) { this.pressed = v; } }));
  const ctx = vm.createContext({ $: id => els[id], esc, fmtAgo: () => "2 minutes ago", jumpToHost: () => {}, fwCountriesCache: d,
    document: { createElement: () => ({ style: {}, className: "", innerHTML: "" }) } });
  vm.runInContext(fmtBytesLine + ";\n" + take(activity, "function renderFwCountriesCard(") + ";globalThis.go = renderFwCountriesCard;", ctx);
  ctx.go();
  return { els, ranges };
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
  vm.runInContext([take(settings, "function fwReadLine("), take(settings, "function fwCtyLabel("), take(settings, "function renderFwCountries("), "globalThis.go = renderFwCountries;"].join(";\n"), ctx);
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
