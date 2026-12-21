// The shipped networks list is empty, and the OpenWrt installer still knows a fresh install: it looks at the list to decide whether the
// router's own networks may be written in. The pattern is cut out of the real script and run with grep on sample files.
// Run from the repo root:
//
//   node --test tests/web/*.test.mjs
import { test } from "node:test";
import assert from "node:assert/strict";
import { readFileSync, writeFileSync, mkdtempSync, rmSync } from "node:fs";
import { spawnSync } from "node:child_process";
import { tmpdir } from "node:os";
import { join } from "node:path";

const installer = readFileSync("BAMF/openwrt/install.sh", "utf8");
const settings = readFileSync("BAMF/appsettings.json", "utf8");
const readme = readFileSync("BAMF/README.md", "utf8");
const hasBash = spawnSync("bash", ["-c", "true"]).status === 0;

const freshLine = installer.split("\n").find(l => l.includes("grep -q -E") && l.includes("Subnets"));
const pattern = () => { const m = freshLine.match(/grep -q -E '([^']+)'/); assert.ok(m, "no pattern in: " + freshLine); return m[1]; };

function isFresh(subnetsLine) {
  const dir = mkdtempSync(join(tmpdir(), "bamf-fresh-"));
  try {
    writeFileSync(join(dir, "appsettings.json"), `{\n  "Bamf": {\n    ${subnetsLine}\n  }\n}\n`);
    return spawnSync("grep", ["-q", "-E", pattern(), join(dir, "appsettings.json")]).status === 0;
  } finally { rmSync(dir, { recursive: true, force: true }); }
}

test("the shipped list is empty, says what empty means, and shows no example network outside a comment", () => {
  assert.match(settings, /"Subnets": \[\],/);
  const code = settings.split("\n").filter(l => !l.trim().startsWith("//")).join("\n");
  assert.doesNotMatch(code, /192\.168\.[12]\.0\/24/);
  const prose = settings.replace(/\r?\n\s*\/\/\s*/g, " ");                                    // the comment wraps over several lines
  assert.match(prose, /scans every private network this machine has an address on/);
  assert.match(prose, /A public address is never scanned unless you list it here/);
});

test("the README says an empty list scans every private network and never a public one", () => {
  assert.match(readme, /Empty \(as shipped since 2\.75\) = auto-detect: every private network/);
  assert.match(readme, /A public network is never scanned unless you list it/);
});

for (const [name, line, fresh] of [
  ["the new empty list", '"Subnets": [],', true],
  ["an empty list with spaces", '"Subnets": [ ],', true],
  ["the old shipped list", '"Subnets": [ "192.168.1.0/24", "192.168.2.0/24" ],', true],
  ["a list the user edited", '"Subnets": [ "10.0.5.0/24" ],', false],
  ["a one-network list", '"Subnets": [ "192.168.1.0/24" ],', false],
]) {
  test(`the OpenWrt installer ${fresh ? "treats" : "does not treat"} ${name} as a fresh install`, { skip: !hasBash && "no bash here" }, () => {
    assert.equal(isFresh(line), fresh);
  });
}

test("the installer still writes the router's networks into the list by replacing whatever is between the brackets", () => {
  assert.match(installer, /sed -i "s\|\\"Subnets\\": \*\\\[\[\^\]\]\*\\\]\|\\"Subnets\\": \[ \$LIST \]\|"/);
});
