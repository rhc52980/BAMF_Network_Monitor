// Networks BAMF lists devices on but doesn't scan: which ones are offered a name in Settings. The code is read from the dashboard
// (js/settings.js) and run.
// Run from the repo root:
//
//   node --test tests/web/*.test.mjs
import { test } from "node:test";
import assert from "node:assert/strict";
import { readFileSync } from "node:fs";
import vm from "node:vm";

const src = readFileSync("BAMF/wwwroot/js/settings.js", "utf8");
const i = src.indexOf("function unscannedNetworks(");
assert.notEqual(i, -1, "no unscannedNetworks in the dashboard's scripts");
let depth = 0, end = -1;
for (let j = src.indexOf("{", i); j < src.length; j++) {
  if (src[j] === "{") depth++;
  else if (src[j] === "}" && --depth === 0) { end = j + 1; break; }
}
const ctx = vm.createContext({ Set });
vm.runInContext(src.slice(i, end), ctx);
const list = (...a) => [...ctx.unscannedNetworks(...a)];

test("a network read from the gateway but not scanned is offered", () => {
  assert.deepEqual(list(["192.168.10.0/24"], ["192.168.20.0/24", "192.168.10.0/24"], []), ["192.168.20.0/24"]);
});

test("so is one devices were seen on, but not one being scanned", () => {
  const hosts = [{ subnet: "192.168.10.5/24".replace(".5", ".0") }, { subnet: "192.168.30.0/24" }, { subnet: "192.168.30.0/24" }];
  assert.deepEqual(list(["192.168.10.0/24"], [], hosts), ["192.168.30.0/24"]);
});

test("a forgotten device, another BAMF's network and a device with no network add nothing", () => {
  const hosts = [{ subnet: "192.168.40.0/24", forgotten: true }, { subnet: "Cabin · 10.0.0.0/24", remote: "Cabin" }, { subnet: "" }, {}];
  assert.deepEqual(list([], [], hosts), []);
});

test("each is listed once, in order", () => {
  assert.deepEqual(list([], ["192.168.30.0/24", "192.168.20.0/24"], [{ subnet: "192.168.30.0/24" }]), ["192.168.20.0/24", "192.168.30.0/24"]);
});
