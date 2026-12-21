// A device's day-by-day traffic to the watched countries, drawn in its History panel after the firewall's bandwidth chart: a bar a day sized by
// what it sent, a dashed outline for a day nobody was reading, and the countries with their totals. The code is read from the dashboard
// (js/devices.js, js/dialogs.js, js/core.js) and run against stand-ins.
// Run from the repo root:
//
//   node --test tests/web/*.test.mjs
import { test } from "node:test";
import assert from "node:assert/strict";
import { readFileSync } from "node:fs";
import vm from "node:vm";

const devices = readFileSync("BAMF/wwwroot/js/devices.js", "utf8");
const dialogs = readFileSync("BAMF/wwwroot/js/dialogs.js", "utf8");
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
function build(d) {
  const ctx = vm.createContext({ esc });
  vm.runInContext(fmtBytesLine + ";\n" + take(devices, "function buildCountryDays(") + ";globalThis.f = buildCountryDays;", ctx);
  return ctx.f(d);
}

const day = (i, read = true, by = []) => ({ day: `2026-12-${String(i).padStart(2, "0")}`, read, up: by.reduce((a, b) => a + b.up, 0), down: by.reduce((a, b) => a + b.down, 0), by });
const cty = (region, country, up, down = 0) => ({ region, country, up, down });
const data = (series, countries, extra = {}) => ({ enabled: true, days: series.length, daysRead: series.filter(s => s.read).length,
  up: series.reduce((a, s) => a + s.up, 0), down: series.reduce((a, s) => a + s.down, 0), countries, series, ...extra });

test("the history is fetched when a device's panel opens, kept per device, and drawn after the firewall's own days", () => {
  assert.match(dialogs, /fwCountryDaysCache\[host\.id\] = await \(await fetch\(`\/api\/hosts\/\$\{host\.id\}\/countries\?days=30`\)\)\.json\(\)/);
  assert.match(core, /let fwCountryDaysCache = \{\};/);
  assert.match(devices, /inner \+= buildCountryDays\(fwCountryDaysCache\[h\.id\]\);/);
  assert.ok(devices.indexOf("buildFirewallDays(fwDaysCache[h.id])") < devices.indexOf("buildCountryDays(fwCountryDaysCache[h.id])"));
});

test("nothing is drawn while watching is off, never fetched, failed, left out, or the device never sent anything there", () => {
  assert.equal(build(null), "");
  assert.equal(build(undefined), "");
  assert.equal(build({ enabled: false, days: 30, daysRead: 0, up: 0, down: 0, countries: [], series: [] }), "");
  assert.equal(build({ enabled: true, days: 30, daysRead: 0, up: 0, down: 0, countries: [], series: [] }), "");   // left out
  assert.equal(build(data([day(18), day(19)], [])), "");                                                          // read, but never talked to one
  assert.equal(build(data([day(18, false), day(19, false)], [cty("CN", "China (CN)", 5)])), "");                  // nothing read
});

test("each day is a bar sized by what was sent, and says what went where", () => {
  const out = build(data([day(17, true, [{ region: "CN", up: 4_000_000, down: 10 }, { region: "RU", up: 1_000_000, down: 20 }]), day(18, true, [{ region: "CN", up: 2_000_000, down: 0 }]), day(19, true)],
    [cty("CN", "China (CN)", 6_000_000, 10), cty("RU", "Russia (RU)", 1_000_000, 20)]));
  const bars = [...out.matchAll(/<i style="height:(\d+)%" title="([^"]+)"/g)];
  assert.equal(bars.length, 3);
  assert.equal(bars[0][1], "100");
  assert.equal(bars[1][1], "40");
  assert.equal(bars[2][1], "3");                                              // a quiet day is a sliver, still there
  assert.match(bars[0][2], /(Dec 17|17 Dec): CN 4\.0 MB sent, 10 B received; RU 1\.0 MB sent, 20 B received$/);
  assert.match(bars[2][2], /nothing to a watched country$/);
  assert.match(out, /To watched countries, last 3 days: <b>7\.0 MB<\/b> sent, <b>30 B<\/b> received/);
});

test("the countries are listed with what went to each, the one that got most first", () => {
  const out = build(data([day(19, true, [{ region: "CN", up: 5_000_000, down: 0 }])], [cty("CN", "China (CN)", 5_000_000), cty("RU", "Russia (RU)", 1_000)]));
  assert.match(out, /China \(CN\): <b>5\.0 MB<\/b> sent \u00b7 Russia \(RU\): <b>1\.0 kB<\/b> sent/);
});

test("a day nobody read is a dashed gap that says so, and the line says how many days were read", () => {
  const out = build(data([day(17, true, [{ region: "CN", up: 1000, down: 0 }]), day(18, false), day(19, true, [{ region: "CN", up: 500, down: 0 }])], [cty("CN", "China (CN)", 1500)], { days: 30 }));
  assert.match(out, /<i class="gap" title="[^"]*(Dec 18|18 Dec): not read"><\/i>/);
  assert.match(out, /\(2 of the last 30 days read; the dashed ones weren't\)/);
  assert.equal([...out.matchAll(/<i style=/g)].length, 2);
});

test("the chart has a text equivalent and names the busiest day by what it sent", () => {
  const out = build(data([day(17, true, [{ region: "CN", up: 1000, down: 9_000_000 }]), day(18, true, [{ region: "CN", up: 9000, down: 0 }])], [cty("CN", "China (CN)", 10_000)]));
  assert.match(out, /role="img" aria-label="Bytes sent to watched countries per day, last 2 days\. Busiest: [^"]*(Dec 18|18 Dec)[^"]*, 9\.0 kB\."/);
  assert.match(out, /<span>Busiest [^<]*(Dec 18|18 Dec)[^<]*: 9\.0 kB sent<\/span><span>today<\/span>/);
});

test("a country's name is escaped, so it can't put markup on the page", () => {
  const out = build(data([day(19, true, [{ region: "CN", up: 10, down: 0 }])], [cty("CN", "<img src=x onerror=alert(1)>", 10)]));
  assert.doesNotMatch(out, /<img/);
});
