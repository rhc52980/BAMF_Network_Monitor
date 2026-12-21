// CHANGELOG.md is generated from the dashboard's What's new notes (.github/scripts/changelog.mjs). These tests fail when the file has not been
// regenerated after a note was added or changed, which is what keeps it up to date at each release, and check the generator and the release step.
// Run from the repo root:
//
//   node --test tests/web/*.test.mjs
import { test } from "node:test";
import assert from "node:assert/strict";
import { readFileSync } from "node:fs";
import { spawnSync } from "node:child_process";
import { renderChangelog, renderEntry } from "../../.github/scripts/changelog.mjs";

const data = JSON.parse(readFileSync("BAMF/wwwroot/whats-new.json", "utf8"));
const file = readFileSync("CHANGELOG.md", "utf8").replace(/\r\n/g, "\n");
const workflow = readFileSync(".github/workflows/release.yml", "utf8");
const readme = readFileSync("README.md", "utf8");
const script = ".github/scripts/changelog.mjs";
const run = (...args) => spawnSync(process.execPath, [script, ...args], { encoding: "utf8" });

test("CHANGELOG.md is exactly what the script makes from the What's new notes (run: node .github/scripts/changelog.mjs)", () => {
  assert.equal(file, renderChangelog(data));
  const r = run("--check");
  assert.equal(r.status, 0, r.stderr);
});

test("every version in What's new has a section, newest first, in the same order, with its date and a link to its release", () => {
  const headings = [...file.matchAll(/^## \[([^\]]+)\]\((https:[^)]+)\) - (\d{4}-\d{2}-\d{2})$/gm)];
  assert.deepEqual(headings.map(h => h[1]), data.versions.map(v => v.version));
  assert.deepEqual(headings.map(h => h[3]), data.versions.map(v => v.date));
  for (const h of headings) assert.equal(h[2], `https://github.com/rhc52980/BAMF_Network_Monitor/releases/tag/v${h[1]}`);
  assert.equal(headings[0][1], data.versions[0].version);
});

test("every note is in the file once, as a bullet, and the count adds up", () => {
  const bullets = file.split("\n").filter(l => l.startsWith("- "));
  assert.equal(bullets.length, data.versions.reduce((n, v) => n + v.items.length, 0));
  for (const v of data.versions) assert.equal(v.items.length > 0, true, `${v.version} has no notes`);
});

test("each version links to a comparison with the one before it, and the oldest has none", () => {
  const compares = [...file.matchAll(/\[Compare with ([^\]]+)\]\(([^)]+)\)/g)];
  assert.equal(compares.length, data.versions.length - 1);
  data.versions.slice(0, -1).forEach((v, i) => {
    const older = data.versions[i + 1].version;
    assert.ok(file.includes(`[Compare with ${older}](https://github.com/rhc52980/BAMF_Network_Monitor/compare/v${older}...v${v.version})`), v.version);
  });
});

test("a note is one plain line: whitespace collapsed and no HTML tag can open, whatever the text", () => {
  const out = renderEntry({ version: "9.9.9", date: "2026-01-01", items: ["two\n lines   here", "a <script>alert(1)</script> and <1% too"] });
  assert.equal(out, "- two lines here\n- a &lt;script>alert(1)&lt;/script> and &lt;1% too\n");
  assert.doesNotMatch(out, /<script|<\/script/);
  assert.equal(renderEntry({ version: "9.9.9", items: ["x"] }, { version: "9.9.8" }).endsWith("[Compare with 9.9.8](https://github.com/rhc52980/BAMF_Network_Monitor/compare/v9.9.8...v9.9.9)\n"), true);
});

test("the file is out of date when a note changes, which is what --check catches", () => {
  const changed = structuredClone(data);
  changed.versions[0].items[0] += " (edited)";
  assert.notEqual(renderChangelog(changed), file);
  const more = structuredClone(data);
  more.versions.unshift({ version: "99.0.0", date: "2099-01-01", items: ["new"] });
  assert.notEqual(renderChangelog(more), file);
});

test("--entry prints one version's notes for its release page, and a version with none exits 2 with nothing printed", () => {
  const known = run("--entry", data.versions[1].version);
  assert.equal(known.status, 0, known.stderr);
  assert.equal(known.stdout, renderEntry(data.versions[1], data.versions[2]));
  assert.ok(known.stdout.startsWith("- "));
  const none = run("--entry", "0.0.0");
  assert.equal(none.status, 2);
  assert.equal(none.stdout, "");
  assert.match(none.stderr, /No notes for 0\.0\.0/);
  assert.equal(run("--bogus").status, 64);
});

test("the release workflow uses those notes for the release page and falls back to GitHub's list when a version has none", () => {
  assert.match(workflow, /node \.github\/scripts\/changelog\.mjs --entry "\$\{\{ steps\.ver\.outputs\.version \}\}" > "\$RUNNER_TEMP\/notes\.md"/);
  assert.match(workflow, /--notes-file "\$RUNNER_TEMP\/notes\.md"/);
  assert.match(workflow, /else\s+gh release create "\$TAG" --title "BAMF \$\{\{ steps\.ver\.outputs\.version \}\}" --generate-notes/);
  assert.doesNotMatch(workflow, /git commit|git push origin (main|HEAD)/, "main is protected: the workflow must not commit to it");
});

test("the README points to the changelog", () => {
  assert.match(readme, /\[CHANGELOG\.md\]\(CHANGELOG\.md\)/);
});
