// BAMF counts sizes in thousands (1 kB is 1000 bytes), the way a router, a Firewalla and a speed test do. Before 2.65.0 it counted in 1,024s
// and wrote kB all the same, so a figure ran 2 to 5% above the firewall's (a tester noticed: Firewalla 3.27 KB, BAMF 3.2 kB for 3,268 bytes
// counted the other way). The dashboard's two formatters are run for real, and the source is searched so a 1,024-based size can't come back.
// Run from the repo root:
//
//   node --test tests/web/*.test.mjs
import { test } from "node:test";
import assert from "node:assert/strict";
import { readFileSync, readdirSync } from "node:fs";
import vm from "node:vm";

const core = readFileSync("BAMF/wwwroot/js/core.js", "utf8");
const line = start => core.split("\n").find(l => l.startsWith(start)).replace(/\r$/, "");
const ctx = vm.createContext({});
vm.runInContext(`${line("const fmtBytes")};\n${line("const fmtRate")};\nglobalThis.b = fmtBytes; globalThis.r = fmtRate;`, ctx);

test("a size is written in thousands", () => {
  const cases = [[null, "—"], [0, "0 B"], [999, "999 B"], [1000, "1.0 kB"], [1500, "1.5 kB"], [3268, "3.3 kB"], [10000, "10 kB"], [999_999, "1000 kB"],
    [1_000_000, "1.0 MB"], [5_200_000, "5.2 MB"], [150_000_000, "150.0 MB"], [1_000_000_000, "1.00 GB"], [2_500_000_000, "2.50 GB"]];
  for (const [n, text] of cases) assert.equal(ctx.b(n), text, String(n));
});

test("a rate is written in thousands too", () => {
  for (const [n, text] of [[null, "—"], [999, "999 B/s"], [1000, "1.0 kB/s"], [1500, "1.5 kB/s"], [12_000, "12 kB/s"], [2_500_000, "2.5 MB/s"]])
    assert.equal(ctx.r(n), text, String(n));
});

test("no size in the dashboard or the server is worked out in 1,024s", () => {
  const files = [];
  const walk = d => { for (const e of readdirSync(d, { withFileTypes: true })) { const p = `${d}/${e.name}`; if (e.isDirectory()) { if (!/^(bin|obj|themes|theme-library|fonts)$/.test(e.name)) walk(p); } else files.push(p); } };
  walk("BAMF/wwwroot/js"); walk("BAMF/Services"); walk("BAMF/Api");
  const bad = [];
  for (const f of files.filter(f => /\.(js|cs)$/.test(f))) {
    readFileSync(f, "utf8").split("\n").forEach((l, i) => {
      if (/^\s*(\/\/|\*|\/\*)/.test(l)) return;                                   // comments may say how it used to be
      if (/MaxRequestBodySize|MaxZip|MaxUnpacked|const int max\b/.test(l)) return;   // caps on what may be uploaded, not figures BAMF shows
      // Byte maths in 1024s. Upload caps (12 MB image, 10 MB theme, 25 MB unpacked) and counts such as 1,024 neighbours are not figures BAMF shows.
      if (/\/ ?1048576|\/ ?1073741824|\/ ?1024(\.0)?\b|1L << (20|30)|\(1L << (20|30)\)|<< ?30/.test(l)) bad.push(`${f}:${i + 1}: ${l.trim().slice(0, 90)}`);
    });
  }
  assert.deepEqual(bad, [], "a size worked out in 1,024s:\n" + bad.join("\n"));
});

test("the documentation says how sizes are counted", () => {
  const readme = readFileSync("BAMF/README.md", "utf8");
  assert.match(readme, /Sizes are counted in thousands/);
  assert.match(readme, /100,000,000 bytes/);
});
