// The macOS installer (BAMF/macos/install.sh): plain POSIX shell, shipped in the osx-arm64 download. What can be checked anywhere is checked
// here: it parses, uses nothing newer than the shell macOS ships, has Unix line endings, answers --help, turns bad input and the wrong Mac
// away before it changes anything, and the release workflow builds the Mac download and puts the installer in it and nowhere else.
// The refusals are run for real with stand-ins for uname, id and sysctl, so they work on any machine and never touch it. Installing as a
// root launchd job is not something a test can do; that was tried by hand on a Mac mini (Apple Silicon, macOS 27).
// Run from the repo root:
//
//   node --test tests/web/*.test.mjs
import { test } from "node:test";
import assert from "node:assert/strict";
import { readFileSync, mkdtempSync, writeFileSync, rmSync } from "node:fs";
import { spawnSync } from "node:child_process";
import { tmpdir } from "node:os";
import { join } from "node:path";

const path = "BAMF/macos/install.sh";
const script = readFileSync(path, "utf8");
const workflow = readFileSync(".github/workflows/release.yml", "utf8").replace(/\r\n/g, "\n");
const readme = readFileSync("BAMF/README.md", "utf8");

const hasSh = spawnSync("sh", ["-c", "exit 0"]).status === 0;
const skip = !hasSh && "no sh on this machine";
const at = re => script.search(re);

// A Mac as far as the installer can tell, whatever this machine is: the answers it asks uname, id and sysctl for.
function runAs({ arm64 = "1", args = [] }) {
  const dir = mkdtempSync(join(tmpdir(), "bamf-mac-"));
  const stub = (name, body) => writeFileSync(join(dir, name), `#!/bin/sh\n${body}\n`, { mode: 0o755 });
  stub("uname", 'echo Darwin');
  stub("id", 'echo 0');
  stub("sysctl", `echo ${arm64}`);
  try {
    const sep = process.platform === "win32" ? ";" : ":";
    return spawnSync("sh", [path, ...args], { encoding: "utf8", env: { ...process.env, PATH: `${dir}${sep}${process.env.PATH}` } });
  } finally { rmSync(dir, { recursive: true, force: true }); }
}

test("it is a plain /bin/sh script with Unix line endings", () => {
  assert.ok(script.startsWith("#!/bin/sh\n"));
  assert.ok(!script.includes("\r"), "a carriage return would stop the shell reading it");
});

test("it uses nothing that only newer shells have, because macOS's /bin/sh is old", () => {
  const code = script.split("\n").filter(l => !l.trim().startsWith("#")).join("\n");
  for (const [what, re] of [["[[ ]] tests", /(^|[\s;&|(])\[\[\s/m], ["local", /^\s*local\s/m], ["arrays", /\w=\(/], ["source", /^\s*source\s/m], ["function keyword", /^\s*function\s/m],
    ["process substitution", /<\(/], ["pipefail", /pipefail/], ["$'..'", /\$'/], ["${var//}", /\$\{\w+\/\//], ["GNU cp -a", /\bcp -a\b/], ["GNU sed -i without a suffix", /\bsed -i\b/],
    ["readlink -f", /readlink -f/], ["xargs -r", /xargs -r/]])
    assert.ok(!re.test(code), `not on macOS: ${what}`);
});

test("it parses", { skip }, () => {
  const r = spawnSync("sh", ["-n", path], { encoding: "utf8" });
  assert.equal(r.status, 0, r.stderr);
});

test("--help lists the options and exits quietly", { skip }, () => {
  const r = spawnSync("sh", [path, "--help"], { encoding: "utf8" });
  assert.equal(r.status, 0);
  for (const opt of ["--dir", "--keep-awake", "--no-keep-awake", "--no-start", "--uninstall", "--purge"]) assert.ok(r.stdout.includes(opt), opt);
  assert.ok(!r.stdout.includes("set -eu"), "help should stop at the usage text");
});

test("it turns away an option it doesn't know and a --dir with nothing after it, before doing anything", { skip }, () => {
  const a = spawnSync("sh", [path, "--bogus"], { encoding: "utf8" });
  assert.equal(a.status, 1);
  assert.match(a.stderr, /I don't know '--bogus'/);
  const b = spawnSync("sh", [path, "--dir"], { encoding: "utf8" });
  assert.equal(b.status, 1);
  assert.match(b.stderr, /--dir needs a folder/);
});

test("anywhere but a Mac, or without sudo, it stops with a plain reason", { skip }, () => {
  const r = spawnSync("sh", [path], { encoding: "utf8" });
  assert.equal(r.status, 1);
  assert.match(r.stderr, /This installer is for macOS|Run this with sudo/);
});

test("a folder that isn't a place for BAMF, or that the launchd file can't hold, is refused", { skip }, () => {
  for (const [dir, why] of [["/usr/local", /isn't a place to put BAMF/], ["/System", /isn't a place to put BAMF/], ["/usr/local/", /isn't a place to put BAMF/],
    ["relative/bamf", /full path starting with \//], ["/Users/Shared/my bamf", /character BAMF's launchd file can't hold/], ["/Users/Shared/a&b", /character BAMF's launchd file can't hold/]]) {
    const r = runAs({ args: ["--dir", dir] });
    assert.equal(r.status, 1, `${dir}: ${r.stdout}${r.stderr}`);
    assert.match(r.stderr, why, dir);
  }
});

test("an Intel Mac is refused before anything is stopped, copied or signed", { skip }, () => {
  const r = runAs({ arm64: "0", args: ["--dir", "/usr/local/bamf"] });
  assert.equal(r.status, 1);
  assert.match(r.stderr, /Apple Silicon Macs \(M1 and newer\)/);
  const check = at(/hw\.optional\.arm64/);
  assert.notEqual(check, -1);
  for (const later of ['say "Stopping the running BAMF"', 'cp "$APP_DIR/bamf.db"', "codesign -s -", "chown -R", 'cat > "$PLIST"', "launchctl bootstrap"])
    assert.ok(script.indexOf(later, check) > check, `"${later}" comes before the Apple Silicon check`);
});

test("a download without the program in it is refused with a plain reason", { skip }, () => {
  const r = runAs({ args: ["--dir", "/usr/local/bamf"] });
  assert.equal(r.status, 1);
  assert.match(r.stderr, /The BAMF program isn't next to this script/);
});

test("it signs the program, and checks the signature, before it starts it", () => {
  const sign = at(/codesign -s - --force/);
  assert.notEqual(sign, -1);
  assert.ok(at(/codesign --verify/) > sign);
  assert.ok(at(/launchctl bootstrap system "\$PLIST"/) > at(/codesign --verify/));
  assert.ok(sign > at(/xattr -dr com\.apple\.quarantine/), "the download's quarantine mark comes off first");
  assert.match(script, /codesign -s - --force "\$f" >\/dev\/null 2>&1 \|\| die/);   // a signing failure stops the install
});

test("the program is owned by root and nobody else can write to it", () => {
  assert.match(script, /chown -R root:wheel "\$APP_DIR"\nchmod -R go-w "\$APP_DIR"/);
  assert.match(script, /chown root:wheel "\$PLIST"\nchmod 644 "\$PLIST"/);
});

test("the launchd job runs as a system daemon, starts at boot, and comes back if it stops", () => {
  const plist = script.slice(at(/cat > "\$PLIST" <<EOF/), at(/^<\/plist>/m));
  assert.match(script, /PLIST="\/Library\/LaunchDaemons\/\$LABEL\.plist"/);   // a LaunchDaemon, not a per-user LaunchAgent
  for (const bit of ["<key>RunAtLoad</key><true/>", "<key>KeepAlive</key><true/>", "<key>WorkingDirectory</key>", "<key>StandardOutPath</key>"])
    assert.ok(plist.includes(bit), bit);
  assert.ok(!plist.includes("<key>UserName</key>"), "it must run as root, or macOS hides the network from it");
  assert.match(script, /plutil -lint "\$PLIST"/);                              // a broken file is caught before it is loaded
});

test("keeping the Mac awake is off unless asked for, and an update leaves it as it was", () => {
  assert.match(script, /^KEEP_AWAKE=""/m);
  assert.match(script, /--keep-awake\)\s+KEEP_AWAKE=1/);
  assert.match(script, /--no-keep-awake\) KEEP_AWAKE=0/);
  assert.ok(script.includes(`grep -q '/usr/bin/caffeinate' "$PLIST"; then KEEP_AWAKE=1; else KEEP_AWAKE=0; fi`), "no flag: keep what the install had, else off");
  const withIt = script.indexOf('ARGS="<string>/usr/bin/caffeinate</string>');
  const without = script.indexOf('ARGS="<string>$APP_DIR/BAMF</string>"');
  assert.ok(withIt > 0 && without > withIt, "both forms are written, caffeinate only in the first");
  assert.ok(script.slice(script.lastIndexOf("if [", withIt), withIt).includes('"$KEEP_AWAKE" -eq 1'));
});

test("the database, backups, themes and settings are never replaced, and the database is copied first", () => {
  assert.match(script, /bamf\.db\*\|backups\|themes\|oui\.csv\|appsettings\.json\) continue/);
  const copy = at(/cp "\$APP_DIR\/bamf\.db" "\$B"/);
  assert.notEqual(copy, -1);
  assert.ok(copy < at(/rm -rf "\$\{APP_DIR:\?\}\/\$name"/), "the copy of the database comes before anything is replaced");
  const guard = at(/\[ -x "\$APP_DIR\/BAMF" \] \|\| die "\$APP_DIR has no BAMF program in it, so I won't delete it/);
  assert.ok(guard > -1 && guard < at(/rm -rf "\$APP_DIR"/), "--purge deletes only a folder that holds BAMF");
});

test("an install it finds is the one it updates, and the old process has gone before files are replaced", () => {
  assert.match(script, /<key>WorkingDirectory<\\\/key>/);
  const stop = at(/say "Stopping the running BAMF"/);
  assert.ok(stop > -1 && stop < at(/rm -rf "\$\{APP_DIR:\?\}\/\$name"/));
  assert.match(script, /while launchctl print "system\/\$LABEL"[^\n]*\[ "\$i" -lt 30 \]/);
});

test("it waits for the dashboard to answer and says when it doesn't", () => {
  assert.match(script, /curl -fs --max-time 2 -o \/dev\/null "http:\/\/127\.0\.0\.1:\$PORT\/health"/);
  assert.match(script, /BAMF was installed but is not answering on port/);
  assert.match(script, /macOS gave BAMF an empty neighbour table/);   // the same words BAMF writes to the log when macOS hides the network
});

test("the release builds the Mac download and puts the installer in it, and only there", () => {
  assert.match(workflow, /- rid: osx-arm64\n\s+archive: tar\.gz/);
  const stage = workflow.slice(workflow.indexOf("- name: Stage the package"), workflow.indexOf("- name: Archive"));
  const mac = stage.slice(stage.indexOf("osx-*)"), stage.indexOf("*)\n              cp BAMF/windows"));
  assert.ok(mac.includes('cp BAMF/macos/install.sh "stage/$NAME/install.sh"'));
  assert.ok(mac.includes('chmod +x "stage/$NAME/BAMF" "stage/$NAME/install.sh"'));
  assert.equal(stage.split("macos/install.sh").length - 1, 1, "no other download gets it");
});

test("the release checks that the Mac program is for Apple Silicon", () => {
  const step = workflow.slice(workflow.indexOf("- name: Check the Mac binary matches the platform"), workflow.indexOf("- name: Stage the package"));
  assert.match(step, /if: startsWith\(matrix\.rid, 'osx-'\)/);
  assert.match(step, /file -b out\/BAMF/);
  assert.match(step, /Mach-O\.\*arm64/);
  assert.match(step, /libe_sqlite3\.dylib/);
});

test("the README tells how to install on a Mac, and the options it names are the installer's", () => {
  assert.ok(readme.includes("### Install on macOS"));
  const section = readme.slice(readme.indexOf("### Install on macOS"));
  for (const opt of ["--keep-awake", "--no-keep-awake", "--uninstall", "--purge", "--dir"]) assert.ok(section.includes(opt), opt);
  assert.ok(section.includes("osx-arm64"));
  assert.ok(section.includes("Local Network"));
});
