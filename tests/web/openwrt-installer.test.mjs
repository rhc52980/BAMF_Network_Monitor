// The OpenWrt installer (BAMF/openwrt/install.sh): plain POSIX shell for BusyBox, shipped in the musl download. What can be checked
// anywhere is checked here: it parses, uses nothing only bash has, has Unix line endings, answers --help and turns bad input away, and
// the release workflow puts it in the musl package and not in the others. Installing on a router is not something a test can do; that
// was tried by hand on OpenWrt 25.12 (fresh install, update, uninstall, purge, in place, and the refusals).
// Run from the repo root:
//
//   node --test tests/web/*.test.mjs
import { test } from "node:test";
import assert from "node:assert/strict";
import { readFileSync } from "node:fs";
import { spawnSync } from "node:child_process";

const path = "BAMF/openwrt/install.sh";
const script = readFileSync(path, "utf8");
const workflow = readFileSync(".github/workflows/release.yml", "utf8");
const readme = readFileSync("BAMF/README.md", "utf8");

const hasSh = spawnSync("sh", ["-c", "exit 0"]).status === 0;
const sh = (...args) => spawnSync("sh", [path, ...args], { encoding: "utf8" });

test("it is a plain /bin/sh script with Unix line endings", () => {
  assert.ok(script.startsWith("#!/bin/sh\n"));
  assert.ok(!script.includes("\r"), "a carriage return would stop BusyBox reading it");
});

test("it uses nothing that only bash has, because OpenWrt has BusyBox ash", () => {
  const code = script.split("\n").filter(l => !l.trim().startsWith("#")).join("\n");
  for (const [what, re] of [["[[ ]] tests", /(^|[\s;&|(])\[\[\s/m], ["local", /^\s*local\s/m], ["arrays", /\w=\(/], ["source", /^\s*source\s/m], ["function keyword", /^\s*function\s/m],
    ["process substitution", /<\(/], ["pipefail", /pipefail/], ["$'..'", /\$'/], ["${var//}", /\$\{\w+\/\//]])
    assert.ok(!re.test(code), `bash-only: ${what}`);
});

test("it parses", { skip: !hasSh && "no sh on this machine" }, () => {
  const r = spawnSync("sh", ["-n", path], { encoding: "utf8" });
  assert.equal(r.status, 0, r.stderr);
});

test("--help lists the options and exits quietly", { skip: !hasSh && "no sh on this machine" }, () => {
  const r = sh("--help");
  assert.equal(r.status, 0);
  for (const opt of ["--dir", "--no-start", "--uninstall", "--purge"]) assert.ok(r.stdout.includes(opt), opt);
  assert.ok(!r.stdout.includes("set -eu"), "help should stop at the usage text");
});

test("it turns away an option it doesn't know and a --dir with nothing after it, before doing anything", { skip: !hasSh && "no sh on this machine" }, () => {
  const a = sh("--bogus");
  assert.equal(a.status, 1);
  assert.match(a.stderr, /I don't know '--bogus'/);
  const b = sh("--dir");
  assert.equal(b.status, 1);
  assert.match(b.stderr, /--dir needs a folder/);
});

test("anywhere but a root shell on OpenWrt it stops with a plain reason", { skip: !hasSh && "no sh on this machine" }, () => {
  const r = sh();
  assert.equal(r.status, 1);
  assert.match(r.stderr, /Run this as root|This installer is for OpenWrt/);
});

test("the packages it installs are the ones the documentation names", () => {
  const pkgs = script.match(/^PKGS="([^"]+)"/m)[1].split(" ");
  assert.deepEqual(pkgs, ["libstdcpp6", "libopenssl3", "libpcap1", "ca-bundle"]);
  assert.ok(readme.includes("`libstdcpp6 libopenssl3 libpcap1\nca-bundle`") || readme.includes("`libstdcpp6 libopenssl3 libpcap1\r\nca-bundle`") || readme.includes("libstdcpp6 libopenssl3 libpcap1"));
});

test("the release puts the installer in the musl package, and only there", () => {
  const stage = workflow.slice(workflow.indexOf("- name: Stage the package"), workflow.indexOf("- name: Archive"));
  const musl = stage.slice(stage.indexOf("linux-musl-*)"), stage.indexOf("linux-*)"));
  assert.ok(musl.includes('cp BAMF/openwrt/install.sh "stage/$NAME/install.sh"'));
  assert.ok(musl.includes('chmod +x "stage/$NAME/BAMF" "stage/$NAME/install.sh"'));
  assert.ok(!stage.slice(stage.indexOf("linux-*)")).includes("openwrt/install.sh"), "the other downloads don't get it");
});
