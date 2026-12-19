// A device's day-by-day figures from the firewall, drawn in its History panel: one bar a day, and a dashed outline (not a bar) for a day
// nobody was reading. The code is read from the dashboard (js/devices.js, js/dialogs.js and js/core.js) and run against stand-ins.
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
const css = readFileSync("BAMF/wwwroot/css/dashboard.css", "utf8");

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
  vm.runInContext(fmtBytesLine + ";\n" + take(devices, "function buildFirewallDays(") + ";globalThis.f = buildFirewallDays;", ctx);
  return ctx.f(d);
}

const day = (i, read = true, down = 0, up = 0) => ({ day: `2026-12-${String(i).padStart(2, "0")}`, read, down, up });
const data = (series, extra = {}) => ({ enabled: true, days: series.length, daysRead: series.filter(s => s.read).length, down: series.reduce((a, s) => a + s.down, 0), up: series.reduce((a, s) => a + s.up, 0), series, ...extra });

test("the history is fetched when a device's panel opens, kept per device, and drawn after the week's traffic", () => {
  assert.match(dialogs, /fwDaysCache\[host\.id\] = await \(await fetch\(`\/api\/hosts\/\$\{host\.id\}\/bandwidth\?days=14`\)\)\.json\(\)/);
  assert.match(core, /let fwDaysCache = \{\};/);
  assert.match(devices, /inner \+= buildFirewallDays\(fwDaysCache\[h\.id\]\);/);
  assert.ok(devices.indexOf("Traffic this week") < devices.indexOf("buildFirewallDays(fwDaysCache"));
});

test("nothing is drawn while the history is off, never fetched, failed, or has no day read", () => {
  assert.equal(build(null), "");
  assert.equal(build(undefined), "");
  assert.equal(build({ enabled: false, days: 14, daysRead: 0, down: 0, up: 0, series: [] }), "");
  assert.equal(build(data([day(18, false), day(19, false)])), "");
});

test("each day is a bar sized against the busiest, and says its figures", () => {
  const out = build(data([day(17, true, 3_000_000_000, 0), day(18, true, 1_500_000_000, 0), day(19, true, 0, 0)]));
  assert.match(out, /From the firewall, last 3 days: <b>4\.19 GB<\/b> down, <b>0 B<\/b> up/);
  const bars = [...out.matchAll(/<i style="height:(\d+)%" title="([^"]+)"/g)];
  assert.equal(bars.length, 3);
  assert.equal(bars[0][1], "100");
  assert.equal(bars[1][1], "50");
  assert.equal(bars[2][1], "3");                                              // a quiet day is a sliver, still there
  assert.match(bars[0][2], /(Dec 17|17 Dec)/);
  assert.match(bars[0][2], /2\.79 GB down, 0 B up$/);
});

test("a day nobody read is a dashed gap that says so, and the line says how many days were read", () => {
  const out = build(data([day(17, true, 1000, 100), day(18, false), day(19, true, 500, 50)], { days: 14 }));
  assert.match(out, /<i class="gap" title="[^"]*(Dec 18|18 Dec): not read"><\/i>/);
  assert.match(out, /\(2 of the last 14 days read; the dashed ones weren't\)/);
  assert.equal([...out.matchAll(/<i style=/g)].length, 2);
});

test("the chart has a text equivalent and names the busiest day", () => {
  const out = build(data([day(17, true, 1000, 100), day(18, true, 9000, 1000)]));
  assert.match(out, /role="img" aria-label="Bytes per day from the firewall, last 2 days\. Busiest: [^"]*(Dec 18|18 Dec)[^"]*, 9\.8 kB\."/);
  assert.match(out, /<span>Busiest [^<]*(Dec 18|18 Dec)[^<]*: 9\.8 kB<\/span><span>today<\/span>/);
});

test("the chart's styles exist, with a dashed gap that isn't colour alone", () => {
  assert.match(css, /\.traf-days \{/);
  assert.match(css, /\.traf-days i\.gap \{[^}]*border: 1px dashed/);
});
