// Address ranges: the pieces of a network's bar, what a search matches on a device's range, the chip on its row and the words for a range.
// The code is read from the dashboard (js/ranges.js) and run.
// Run from the repo root:
//
//   node --test tests/web/*.test.mjs
import { test } from "node:test";
import assert from "node:assert/strict";
import { readFileSync } from "node:fs";
import vm from "node:vm";

const src = readFileSync("BAMF/wwwroot/js/ranges.js", "utf8");

function take(start) {
  const i = src.indexOf(start);
  assert.notEqual(i, -1, `no "${start}" in js/ranges.js`);
  let depth = 0;
  for (let j = src.indexOf("{", i); j < src.length; j++) {
    if (src[j] === "{") depth++;
    else if (src[j] === "}" && --depth === 0) return src.slice(i, j + 1);
  }
  throw new Error(`"${start}" never closes`);
}

const ctx = vm.createContext({ Math });
vm.runInContext(`
  const esc = s => String(s).replace(/&/g, "&amp;").replace(/</g, "&lt;").replace(/"/g, "&quot;");
  ${src.slice(src.indexOf("const RANGE_KIND"), src.indexOf("\n", src.indexOf("const RANGE_KIND")))}
  ${take("function rangeFields(")}
  const rangeIp = ${src.slice(src.indexOf("const rangeIp = ") + 16, src.indexOf("\n", src.indexOf("const rangeIp = ")))}
  ${take("function rangeChipHtml(")}
  ${take("function rangeSegments(")}
  ${take("function rangeSummary(")}`, ctx);

const r = (kind, name, from, to, extra = {}) => ({ kind, name, from, to, start: "x", end: "y", size: to - from + 1, used: 0, percent: 0, ...extra });
const base = 3232235776;           // 192.168.1.0

test("a device's range is what a search can match: its name and its kind", () => {
  assert.deepEqual([...ctx.rangeFields({ range: { name: "Servers", kind: "static" } })], ["Servers", "Static hosts"]);
  assert.deepEqual([...ctx.rangeFields({ range: null })], []);
  assert.deepEqual([...ctx.rangeFields({})], []);
});

test("the bar is the ranges in order with the gaps between them filled in", () => {
  const bar = { from: base, to: base + 255 };
  const segs = ctx.rangeSegments(bar, [r("static", "Servers", base + 201, base + 240), r("infrastructure", "Gear", base + 1, base + 9), r("dhcp", "Pool", base + 10, base + 200)]);
  assert.deepEqual([...segs].map(s => s.gap ? "gap" : s.r.name), ["gap", "Gear", "Pool", "Servers", "gap"]);
  assert.equal(segs[0].to - segs[0].from + 1, 1);                         // .0, before the first range
  assert.ok(Math.abs([...segs].reduce((a, s) => a + s.pct, 0) - 100) < 1e-9);
  assert.ok(Math.abs(segs[2].pct - 100 * 191 / 256) < 1e-9);
});

test("a range outside the bar is left out and one that runs over it is cut to it", () => {
  const bar = { from: base + 100, to: base + 199 };
  const segs = ctx.rangeSegments(bar, [r("custom", "Before", base + 1, base + 50), r("static", "Over", base + 150, base + 400)]);
  assert.deepEqual([...segs].map(s => s.gap ? "gap" : s.r.name), ["gap", "Over"]);
  assert.equal(segs[1].to, base + 199);
});

test("a network with no ranges is one gap", () => {
  const segs = ctx.rangeSegments({ from: base, to: base + 255 }, []);
  assert.equal(segs.length, 1);
  assert.equal(segs[0].gap, true);
  assert.equal(segs[0].pct, 100);
});

test("the chip names the range, in its kind's colour, and is safe to print", () => {
  assert.equal(ctx.rangeChipHtml({ range: null }), "");
  const html = ctx.rangeChipHtml({ range: { id: "a", name: 'Lab "<b>"', kind: "static", start: "192.168.1.201", end: "192.168.1.240" } });
  assert.ok(html.includes("kind-static"));
  assert.ok(!html.includes("<b>"));
  assert.ok(html.includes("data-range"));
});

test("a range says what it is, how full it is, and its next free address", () => {
  const text = ctx.rangeSummary({ name: "Servers", kind: "static", start: "192.168.1.201", end: "192.168.1.240", used: 12, size: 40, percent: 30, nextFree: "192.168.1.203" });
  assert.equal(text, "Servers · Static hosts · 192.168.1.201 to 192.168.1.240 · 12 of 40 in use (30%) · next free 192.168.1.203");
  assert.ok(!ctx.rangeSummary({ name: "Pool", kind: "dhcp", start: "a", end: "b", used: 1, size: 5, percent: 20, nextFree: null }).includes("next free"));
  assert.ok(ctx.rangeSummary({ name: "Odd", kind: "custom", start: "a", end: "b", used: 0, size: 0, percent: 0 }).includes("no usable addresses"));
});
