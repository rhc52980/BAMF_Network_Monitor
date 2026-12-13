// Device details: what search matches, the one-line summary on a row, and the warranty wording. The code is read from the dashboard
// (js/details.js and the search in js/devices.js) and run.
// Run from the repo root:
//
//   node --test tests/web/*.test.mjs
import { test } from "node:test";
import assert from "node:assert/strict";
import { readFileSync } from "node:fs";
import vm from "node:vm";

const details = readFileSync("BAMF/wwwroot/js/details.js", "utf8");
const devices = readFileSync("BAMF/wwwroot/js/devices.js", "utf8");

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

const ctx = vm.createContext({ Date, isNaN, Math, RegExp });
vm.runInContext(`
  const DETAIL_ADDRESS = { static: "Static address", reserved: "Reserved address", dynamic: "Dynamic address" };
  let networkLabels = {};
  function rangeFields() { return []; }
  ${take(details, "function detailsFields(")}
  ${take(details, "function detailsSummary(")}
  ${take(details, "function warrantyNote(")}
  ${take(devices, "function matchesQuery(")}`, ctx);

const dev = (details, extra = {}) => ({ customName: "Core switch", hostname: "sw1", ip: "192.168.10.2", mac: "AA:BB:CC:00:00:01", vendor: "Ubiquiti", tags: [], details, ...extra });
const full = {
  make: "Ubiquiti", model: "USW Pro 24", serial: "SN-77Q-1234", firmware: "7.1.2", purchased: "2025-03-01", boughtFrom: "Amazon", warranty: "2028-03-01",
  watts: 38.5, address: "reserved", custom: [{ label: "Asset tag", value: "NET-007" }, { label: "Rack slot", value: "U12" }],
};

test("a device with no details gives search nothing extra", () => {
  assert.deepEqual([...ctx.detailsFields(dev(null))], []);
  assert.equal(ctx.matchesQuery(dev(null), "ubiquiti"), true);        // its vendor still matches
  assert.equal(ctx.matchesQuery(dev(null), "usw pro"), false);
});

test("search finds a device by what was recorded for it", () => {
  const h = dev(full);
  for (const q of ["usw pro", "sn-77q", "7.1.2", "amazon", "2028-03", "net-007", "rack slot", "u12", "reserved address", "38.5 w"])
    assert.equal(ctx.matchesQuery(h, q), true, q);
  assert.equal(ctx.matchesQuery(h, "nowhere-else"), false);
  assert.equal(ctx.matchesQuery(h, "asset tag"), true);               // your own row's label matches too
});

test("a wildcard search reaches the details too", () => {
  assert.equal(ctx.matchesQuery(dev(full), "SN-77Q-*"), true);
  assert.equal(ctx.matchesQuery(dev(full), "NET-00?"), true);
});

test("the row's summary names what is known and leaves out what is not", () => {
  assert.equal(ctx.detailsSummary(dev(full)), "Ubiquiti USW Pro 24 · S/N SN-77Q-1234 · firmware 7.1.2 · warranty to 2028-03-01 · 38.5 W · Reserved address");
  assert.equal(ctx.detailsSummary(dev({ model: "Pi 4", custom: [] })), "Pi 4");
  assert.equal(ctx.detailsSummary(dev(null)), "");
  assert.equal(ctx.detailsSummary(dev({ watts: 0, custom: [] })), "0 W");     // zero watts is a figure
});

test("the warranty wording counts the whole of the last day", () => {
  const at = new Date("2026-12-05T12:00:00").getTime();
  assert.equal(ctx.warrantyNote("2026-12-05", at), "Ends today");
  assert.equal(ctx.warrantyNote("2026-12-06", at), "Ends tomorrow");
  assert.equal(ctx.warrantyNote("2026-12-25", at), "Ends in 20 days");
  assert.equal(ctx.warrantyNote("2027-12-05", at), "Ends in about 12 months");
  assert.equal(ctx.warrantyNote("2026-12-04", at), "Ended yesterday");
  assert.equal(ctx.warrantyNote("2026-11-05", at), "Ended 30 days ago");
  assert.equal(ctx.warrantyNote("", at), "");
  assert.equal(ctx.warrantyNote("12/05/2026", at), "");
});
