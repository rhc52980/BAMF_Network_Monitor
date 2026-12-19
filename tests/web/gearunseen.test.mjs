// The list of devices a gateway lists that BAMF has no record of, under Devices on other networks: what it says for each state.
// The code is read from the dashboard (index.html and js/settings.js) and run against stand-in page elements.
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

function render(unseen, on = true) {
  const el = { innerHTML: "" };
  const ctx = vm.createContext({ $: () => el, esc: s => String(s).replace(/[&<>"']/g, c => ({ "&": "&amp;", "<": "&lt;", ">": "&gt;", '"': "&quot;", "'": "&#39;" }[c])) });
  vm.runInContext(take(js, "function renderGearUnseen(") + ";globalThis.f = renderGearUnseen;", ctx);
  ctx.f(unseen, on);
  return el.innerHTML;
}

const row = (extra = {}) => ({ mac: "AA:BB:CC:00:00:02", ip: "10.77.0.5", name: "Lab sensor", vendor: "Acme", network: "10.77.0.0/24", scanned: false, ...extra });

test("the list has an element in Devices on other networks, and the script is wired to it", () => {
  assert.match(html, /id="gearUnseen"/);
  assert.match(js, /renderGearUnseen\(v\.unseen, f\.vlans\)/);
});

test("it says nothing while Devices on other networks is off, and says why when the gateway has listed nothing yet", () => {
  assert.equal(render({ total: 0, listed: 0, shown: 0, devices: [] }, false), "");
  assert.match(render({ total: 0, listed: 0, shown: 0, devices: [] }), /hasn't listed any devices yet/);
});

test("when the gateway lists only devices BAMF has, it says so", () => {
  assert.match(render({ total: 0, listed: 12, shown: 0, devices: [] }), /Every device the gateway lists is one BAMF has\./);
});

test("each device is a row with its address, its name and where it is, in words", () => {
  const out = render({ total: 2, listed: 9, shown: 2, devices: [row(), row({ ip: "192.168.30.88", name: "", vendor: "", mac: "AA:BB:CC:00:00:09", network: "192.168.30.0/24", scanned: true })] });
  assert.match(out, /Listed by the gateway, not in BAMF \(2\)/);
  assert.match(out, /10\.77\.0\.5<\/span><span>Lab sensor/);
  assert.match(out, /10\.77\.0\.0\/24 · on a network BAMF doesn't scan or read/);
  assert.match(out, /AA:BB:CC:00:00:09/);                                   // no name and no vendor: the MAC says which
  assert.match(out, /192\.168\.30\.0\/24 · BAMF scans this network and hasn't found it/);
});

test("a long list says how many are left out, and what comes from the gateway is escaped", () => {
  const out = render({ total: 73, listed: 90, shown: 50, devices: [row({ name: '<img src=x onerror=alert(1)>' })] });
  assert.match(out, /and 23 more\./);
  assert.doesNotMatch(out, /<img/);
  assert.match(out, /&lt;img/);
});
