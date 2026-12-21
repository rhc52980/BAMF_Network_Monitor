// The copies of the database an update makes: only the newest five are kept, the nightly backups beside them are left alone, and the three update
// scripts agree. The shell lines are cut out of the real scripts and run in a scratch folder when bash is there; the PowerShell one is read as text.
// Run from the repo root:
//
//   node --test tests/web/*.test.mjs
import { test } from "node:test";
import assert from "node:assert/strict";
import { readFileSync, mkdtempSync, writeFileSync, utimesSync, readdirSync, rmSync } from "node:fs";
import { spawnSync } from "node:child_process";
import { tmpdir } from "node:os";
import { join } from "node:path";

const linux = readFileSync("BAMF/linux/install.sh", "utf8");
const openwrt = readFileSync("BAMF/openwrt/install.sh", "utf8");
const windows = readFileSync("BAMF/windows/update.ps1", "utf8");
const readme = readFileSync("BAMF/README.md", "utf8");
const hasBash = spawnSync("bash", ["-c", "true"]).status === 0;

// From the "KEEP_COPIES=5" line to the line that prunes, as the script has them.
function pruneLines(src) {
  const lines = src.split("\n");
  const a = lines.findIndex(l => l.includes("KEEP_COPIES=5"));
  assert.notEqual(a, -1, "no KEEP_COPIES=5");
  const b = lines.findIndex((l, i) => i > a && l.includes("backups") && l.includes("tail -n +$((KEEP_COPIES + 1))"));
  assert.notEqual(b, -1, "no prune line after it");
  return lines.slice(a, b + 1).join("\n");
}

function run(src) {
  const dir = mkdtempSync(join(tmpdir(), "bamf-copies-"));
  try {
    const bak = join(dir, "backups");
    spawnSync("mkdir", ["-p", bak]);
    const t0 = Date.UTC(2026, 11, 1) / 1000;
    for (let i = 1; i <= 9; i++) {                                   // nine update copies, the number rising with the date
      const f = join(bak, `bamf-202612${String(i).padStart(2, "0")}-120000.db`);
      writeFileSync(f, "x"); utimesSync(f, t0 + i * 86400, t0 + i * 86400);
    }
    for (const n of ["nightly-20261201.db", "nightly-20261201.appsettings.json", "notes.txt"]) writeFileSync(join(bak, n), "keep me");
    const r = spawnSync("bash", ["-c", `APP_DIR="${dir.replace(/\\/g, "/")}"\n${pruneLines(src)}`], { encoding: "utf8" });
    assert.equal(r.status, 0, r.stderr);
    return readdirSync(bak).sort();
  } finally { rmSync(dir, { recursive: true, force: true }); }
}

for (const [name, src] of [["linux/install.sh", linux], ["openwrt/install.sh", openwrt]]) {
  test(`${name} keeps the newest five update copies and leaves nightly backups and other files alone`, { skip: !hasBash && "no bash here" }, () => {
    const left = run(src);
    assert.deepEqual(left.filter(f => f.startsWith("bamf-")), ["bamf-20261205-120000.db", "bamf-20261206-120000.db", "bamf-20261207-120000.db", "bamf-20261208-120000.db", "bamf-20261209-120000.db"]);
    assert.deepEqual(left.filter(f => !f.startsWith("bamf-")), ["nightly-20261201.appsettings.json", "nightly-20261201.db", "notes.txt"]);
  });
}

test("the Windows update script keeps five, from a named number, and only touches bamf-*.db", () => {
  assert.match(windows, /\$keepCopies = 5/);
  assert.match(windows, /Get-ChildItem \$bakDir -Filter "bamf-\*\.db" \| Sort-Object LastWriteTime -Descending \|\s+Select-Object -Skip \$keepCopies \| Remove-Item -Force/);
  assert.doesNotMatch(windows, /Skip 30/);
});

test("no script still keeps thirty, and the README says five, and that nightly backups keep their own", () => {
  assert.doesNotMatch(linux + openwrt + windows, /tail -n \+31|Skip 30|last 30 kept/);
  assert.doesNotMatch(readme, /last 30 kept/);
  assert.match(readme, /snapshotted to `backups\/` first \(the last 5 of those are kept; the nightly backups keep their own, 7 by default\)/);
  assert.match(readme, /first update with this rule removes the older copies/);
});

test("the 2.72.0 note in What's new says what was measured on the Pi, not a forty-fold cut", () => {
  const notes = JSON.parse(readFileSync("BAMF/wwwroot/whats-new.json", "utf8")).versions.find(v => v.version === "2.72.0").items.join(" ");
  assert.doesNotMatch(notes, /40 times/);
  assert.match(notes, /from about 2 GB a day to about 0\.8 GB/);
  assert.match(notes, /Measured on a Raspberry Pi 3 before and after the update\./);
});
