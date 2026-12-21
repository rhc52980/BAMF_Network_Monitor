// The source installer (BAMF/linux/install.sh) on small machines. Found on a 1 GB Debian 13 virtual machine, all three while installing the
// way the README says:
//   1. it ran out of "space" with the disk nearly empty: the .NET installer unpacks the SDK into a temporary folder, and on current Debian
//      /tmp is in memory with half the RAM (480 MB on 1 GB);
//   2. a first attempt that stopped half way left an empty `dotnet` file and a folder the .NET installer takes for a finished install, so
//      the next run skipped the download, "ran" an empty file, built nothing and printed no error;
//   3. a good install exited with status 1, because the clean-up ended on a test that found nothing to clean.
// The installer itself needs root, a package manager and the internet, so what is checked here is what can be: how it is written, and
// the clean-up function run for real. The three were fixed and tried on that virtual machine, from scratch and from the broken state.
// Run from the repo root:
//
//   node --test tests/web/*.test.mjs
import { test } from "node:test";
import assert from "node:assert/strict";
import { readFileSync } from "node:fs";
import { spawnSync } from "node:child_process";

const script = readFileSync("BAMF/linux/install.sh", "utf8");
const hasBash = spawnSync("bash", ["-c", "exit 0"]).status === 0;
const at = re => script.search(re);

test("it parses, and has Unix line endings", { skip: !hasBash && "no bash on this machine" }, () => {
  assert.ok(!script.includes("\r"));
  assert.equal(spawnSync("bash", ["-n", "BAMF/linux/install.sh"], { encoding: "utf8" }).status, 0);
});

test("temporary files go on the disk, set before anything is unpacked or downloaded", () => {
  const set = at(/export TMPDIR="\$WORK_TMP"/);
  assert.notEqual(set, -1);
  assert.match(script, /WORK_TMP="\$\(mktemp -d \/var\/tmp\/bamf-install\.XXXXXX\)"/);
  assert.ok(set < at(/bash "\$WORK_TMP\/dotnet-install\.sh"/), "before the .NET installer runs");
  assert.ok(set < at(/^resolve_source "/m), "before resolve_source is called, which unpacks a zip into a temporary folder");
  assert.ok(!/-o \/tmp\/dotnet-install\.sh|bash \/tmp\/dotnet-install\.sh/.test(script), "the .NET installer script isn't kept in /tmp");
});

test("a half-done SDK is cleared before the .NET installer runs, and the result is checked", () => {
  const clear = at(/rm -rf "\$DOTNET_DIR"\/sdk\/10\./);
  assert.notEqual(clear, -1);
  assert.match(script, /host\/fxr\/10\./);
  assert.match(script, /\[ -s "\$DOTNET_DIR\/dotnet" \] \|\| rm -f "\$DOTNET_DIR\/dotnet"/);          // an empty file is not a program
  assert.ok(clear < at(/bash "\$WORK_TMP\/dotnet-install\.sh"/));
  assert.match(script, /sdk10_ok \|\| \{[^}]*didn't install properly/);                              // and it says so if it still isn't there
});

test("the download is tried again, and a build that makes nothing is an error", () => {
  assert.match(script, /curl -fsSL --retry 4 --retry-delay 3 --retry-all-errors https:\/\/dot\.net\/v1\/dotnet-install\.sh/);
  assert.match(script, /dotnet publish[^\n]*\n\[ -x "\$APP_DIR\/BAMF" \] \|\| \{[^}]*exit 1/);
});

test("the clean-up ends well even with nothing to clean, so a good install exits 0", { skip: !hasBash && "no bash on this machine" }, () => {
  const fn = script.match(/^cleanup\(\) \{[\s\S]*?^\}/m);
  assert.ok(fn, "no cleanup() found");
  assert.ok(!/\[ -n "\$TMP_SRC" \] && rm/.test(fn[0]), "the old form, which ended on a failed test");
  const run = (tmpSrc, work) => spawnSync("bash", ["-c", `set -euo pipefail; TMP_SRC="${tmpSrc}"; WORK_TMP="${work}"; ${fn[0]}; trap cleanup EXIT; echo ran`], { encoding: "utf8" });
  const nothing = run("", "");
  assert.equal(nothing.status, 0, nothing.stderr);                                                   // the case that used to exit 1
  assert.equal(nothing.stdout.trim(), "ran");
  const dir = spawnSync("bash", ["-c", "d=$(mktemp -d); echo $d"], { encoding: "utf8" }).stdout.trim();
  const real = run("", dir);
  assert.equal(real.status, 0, real.stderr);
  assert.equal(spawnSync("bash", ["-c", `[ -e "${dir}" ] && echo there || echo gone`], { encoding: "utf8" }).stdout.trim(), "gone");   // and it removes its own folder
});
