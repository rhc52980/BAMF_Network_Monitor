// A device with several network cards combined into it: search finds it by any card's MAC, the "+N" beside its MAC says how many cards
// there are, and the list it opens names the MAC of every address, the main card's too. The code is read from the dashboard
// (js/devices.js) and run.
// Run from the repo root:
//
//   node --test tests/web/*.test.mjs
import { test } from "node:test";
import assert from "node:assert/strict";
import { readFileSync } from "node:fs";
import vm from "node:vm";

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

const ctx = vm.createContext({ Date });
vm.runInContext(`
  const esc = s => String(s).replace(/&/g, "&amp;").replace(/</g, "&lt;").replace(/"/g, "&quot;");
  let networkLabels = {}, declaredGws = [];
  const netName = n => n, fmtAgo = () => "1 min ago";
  const PROXY_ARP_HINT = 6;
  function detailsFields() { return []; }
  function rangeFields() { return []; }
  function curAddrs(h) { return h.addresses && h.addresses.length ? h.addresses.filter(a => a.current !== false) : [{ ip: h.ip, subnet: h.subnet, current: true }]; }
  ${take(devices, "function macsOf(")}
  ${take(devices, "function cardRows(")}
  ${take(devices, "function addrMenuHtml(")}
  ${take(devices, "function macChipHtml(")}
  ${take(devices, "function matchesQuery(")}`, ctx);

const MAIN = "AA:BB:CC:00:00:01", CARD = "AA:BB:CC:00:00:02";
const one = { id: 1, customName: "Desk", ip: "192.168.10.5", mac: MAIN, subnet: "192.168.10.0/24", tags: [] };
const two = {
  ...one, interfaces: [{ id: 2, mac: CARD }], macs: [MAIN, CARD],
  addresses: [{ ip: "192.168.10.5", subnet: "192.168.10.0/24" }, { ip: "192.168.30.5", subnet: "192.168.30.0/24", mac: CARD, cardId: 2 }],
};

test("a device with one card has no chip beside its MAC", () => {
  assert.equal(ctx.macChipHtml(one), "");
});

test("a combined device says how many other cards it has, and names them all", () => {
  const html = ctx.macChipHtml(two);
  assert.ok(html.includes("+1"));
  assert.ok(html.includes(MAIN) && html.includes(CARD));
  assert.ok(html.includes('data-kind="mac"'));
});

test("the list names the MAC of every address, the main card's too", () => {
  const html = ctx.addrMenuHtml(two);
  assert.ok(html.includes(MAIN), "the main card's MAC");
  assert.ok(html.includes(CARD), "the other card's MAC");
  assert.ok(html.includes("192.168.30.5") && html.includes("192.168.10.5"));
});

test("a device that was never combined names no MAC in its address list", () => {
  const html = ctx.addrMenuHtml({ ...one, addresses: [{ ip: "192.168.10.5", subnet: "192.168.10.0/24" }, { ip: "192.168.10.6", subnet: "192.168.10.0/24" }] });
  assert.ok(!html.includes(MAIN));
});

test("search finds a combined device by any of its cards' MACs", () => {
  assert.equal(ctx.matchesQuery(two, "cc:00:00:02"), true);
  assert.equal(ctx.matchesQuery(two, "cc:00:00:01"), true);
  assert.equal(ctx.matchesQuery(two, "AA:BB:CC:00:00:*"), true);
  assert.equal(ctx.matchesQuery(one, "cc:00:00:02"), false);
});

test("a card that isn't answering now is still named, at the address it last had", () => {
  const stale = {
    ...two,
    addresses: [{ ip: "192.168.10.5", subnet: "192.168.10.0/24", current: true, lastSeen: "2026-12-16T10:00:00Z" },
      { ip: "192.168.30.4", subnet: "192.168.30.0/24", mac: CARD, cardId: 2, current: false, lastSeen: "2026-12-10T10:00:00Z" },
      { ip: "192.168.30.5", subnet: "192.168.30.0/24", mac: CARD, cardId: 2, current: false, lastSeen: "2026-12-12T10:00:00Z" }],
  };
  const html = ctx.addrMenuHtml(stale);
  assert.ok(html.includes(CARD) && html.includes("192.168.30.5"));
  assert.ok(!html.includes("192.168.30.4"), "only its latest address");
  assert.ok(html.includes("Answers on 2 addresses"));
});
