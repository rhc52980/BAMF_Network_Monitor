// Two scripts that aren't the dashboard but are easy to break without anyone noticing until a release or a Raspberry Pi install: the Linux
// installer must build for the machine it runs on, and the release workflow must try an upload again when GitHub times out. They are read
// as text and checked for the lines that matter, in the order that matters.
// Run from the repo root:
//
//   node --test tests/web/*.test.mjs
import { test } from "node:test";
import assert from "node:assert/strict";
import { readFileSync } from "node:fs";

const install = readFileSync("BAMF/linux/install.sh", "utf8").replace(/\r\n/g, "\n");
const release = readFileSync(".github/workflows/release.yml", "utf8").replace(/\r\n/g, "\n");

test("the installer builds for the machine's own architecture and not always for x64", () => {
  assert.match(install, /x86_64\|amd64\)\s+echo "linux-x64"/);
  assert.match(install, /aarch64\|arm64\)\s+echo "linux-arm64"/);
  assert.match(install, /dotnet publish -c Release -r "\$RID" /);
  assert.doesNotMatch(install, /-r linux-x64/);                       // the line that gave a Raspberry Pi a program that wouldn't start
});

test("a machine it can't build for is refused before anything is stopped, downloaded or changed", () => {
  const check = install.indexOf('RID="$(rid_for "$(uname -m)")"');
  assert.ok(check > 0, "no architecture check");
  for (const later of ["resolve_source \"${1:-}\"", "apt-get update", "dotnet-install.sh", "systemctl stop bamf", "cp \"$APP_DIR/bamf.db\""])
    assert.ok(install.indexOf(later, check) > check, `"${later}" comes before the architecture check`);
  assert.match(install, /can't build for\.["']? >&2\s+echo "A 32-bit Raspberry Pi OS/);
  assert.match(install, /exit 1\n\}/);
  assert.match(install, /getconf LONG_BIT[^\n]*!= "64"/);                  // a 64-bit kernel with a 32-bit system on it is refused too
});

test("the upload of each download is tried again, waits longer each time, and says when it gave up", () => {
  const step = release.slice(release.indexOf("- name: Attach to the release"));
  assert.match(step, /for attempt in 1 2 3 4; do/);
  assert.match(step, /gh release upload "\$TAG" "\$ASSET" --clobber/);        // --clobber replaces a half-sent file
  assert.match(step, /sleep \$\(\(attempt \* 20\)\)/);
  assert.match(step, /::error::Couldn't attach/);
  assert.match(step, /exit 1/);
  assert.match(step, /if: startsWith\(github\.ref, 'refs\/tags\/v'\)/);       // still only on a tag
});

test("the release is still made once and the image still built, untouched by that change", () => {
  assert.match(release, /name: Create the release/);
  assert.match(release, /platforms: linux\/amd64,linux\/arm64/);
});
