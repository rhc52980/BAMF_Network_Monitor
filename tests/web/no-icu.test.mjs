// BAMF runs without the ICU language library, so a minimal Debian (a Raspberry Pi OS Lite, a small container), Alpine and OpenWrt can start
// it. The project says so once, for every build, and the source installer says it for the .NET SDK, which needs ICU too. Found on a bare
// Debian 13: the released download stopped with "Couldn't find a valid ICU package installed on the system".
// Run from the repo root:
//
//   node --test tests/web/*.test.mjs
import { test } from "node:test";
import assert from "node:assert/strict";
import { readFileSync } from "node:fs";

const csproj = readFileSync("BAMF/BAMF.csproj", "utf8");
const installer = readFileSync("BAMF/linux/install.sh", "utf8");
const workflow = readFileSync(".github/workflows/release.yml", "utf8");

test("the project turns invariant globalization on, so every build and download runs without ICU", () => {
  assert.match(csproj, /<InvariantGlobalization>true<\/InvariantGlobalization>/);
});

test("the source installer sets it before it first runs the .NET SDK", () => {
  const set = installer.indexOf("export DOTNET_SYSTEM_GLOBALIZATION_INVARIANT=1");
  assert.notEqual(set, -1, "install.sh doesn't set DOTNET_SYSTEM_GLOBALIZATION_INVARIANT");
  const firstUse = installer.search(/"\$DOTNET_DIR\/dotnet" --list-sdks|^dotnet publish/m);
  assert.ok(firstUse > set, "it must be set before the SDK is used");
});

test("the release workflow has one way of saying it, not a per-platform flag", () => {
  assert.ok(!workflow.includes("InvariantGlobalization"), "the project says it; the matrix shouldn't repeat it for one platform");
  assert.ok(!workflow.includes("matrix.extra"));
});
