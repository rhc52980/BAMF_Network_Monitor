// Light theme: the text on the pale chips and badges must stay readable (4.5:1, WCAG AA). The colours are read from the dashboard's
// stylesheet (css/dashboard.css), so a new value that falls short fails here.
// Run from the repo root:
//
//   node --test tests/web/*.test.mjs
import { test } from "node:test";
import assert from "node:assert/strict";
import { readFileSync } from "node:fs";

const css = readFileSync("BAMF/wwwroot/css/dashboard.css", "utf8");

const lightBlock = css.match(/\[data-theme="light"\]\s*\{([^}]*)\}/)[1];
const hex = s => [1, 3, 5].map(i => parseInt(s.slice(i, i + 2), 16));
const lum = c => c.map(v => { v /= 255; return v <= 0.03928 ? v / 12.92 : ((v + 0.055) / 1.055) ** 2.4; }).reduce((a, v, i) => a + v * [0.2126, 0.7152, 0.0722][i], 0);
const ratio = (a, b) => { const x = lum(a), y = lum(b); return (Math.max(x, y) + 0.05) / (Math.min(x, y) + 0.05); };
const over = (fg, a, bg) => fg.map((v, i) => Math.round(v * a + bg[i] * (1 - a)));
const varOf = name => { const m = lightBlock.match(new RegExp(`--${name}:\\s*([^;]+);`)); assert.ok(m, `no --${name} in the light theme`); return m[1].trim(); };

// The page, a white row and a striped row: the three backgrounds a chip can sit on.
const grounds = { page: hex("#eef1f5"), white: hex("#ffffff"), striped: hex("#e6eaf0") };

test("the known and unknown badges read at 4.5:1 on every row colour", () => {
  for (const [name, ink, tint, a] of [["known", varOf("ok-ink"), [63, 219, 127], 0.1], ["unknown", varOf("warn-ink"), [255, 180, 84], 0.12]])
    for (const [g, bg] of Object.entries(grounds))
      assert.ok(ratio(hex(ink), over(tint, a, bg)) >= 4.5, `${name} badge on the ${g} row`);
});

test("each address-range chip reads at 4.5:1 on every row colour", () => {
  const bright = { infrastructure: [79, 163, 255], dhcp: [63, 219, 127], static: [255, 180, 84], unreserved: [150, 160, 170], custom: [200, 130, 255] };
  for (const [kind, rk] of Object.entries(bright)) {
    const ink = varOf(`rk-ink-${kind}`).split(",").map(Number);
    assert.equal(ink.length, 3, kind);
    for (const [g, bg] of Object.entries(grounds)) assert.ok(ratio(ink, over(rk, 0.12, bg)) >= 4.5, `${kind} chip on the ${g} row`);
  }
});

test("the chips and badges use those colours, and other themes keep theirs", () => {
  assert.match(css, /\.badge\.known \{ color: var\(--ok-ink, var\(--led-on\)\)/);
  assert.match(css, /\.badge\.unknown \{ color: var\(--warn-ink, var\(--led-warn\)\)/);
  assert.match(css, /color: rgb\(var\(--rkt, var\(--rk\)\)\)/);
  // Only the light theme defines the inks, so every other theme falls back to the colour it always had.
  assert.equal([...css.matchAll(/--ok-ink:/g)].length, 1);
});

test("the dim grey, the blue, the red and the green and amber inks read at 4.5:1 as text on every row colour", () => {
  for (const name of ["text-dim", "focus", "danger", "ok-ink", "warn-ink"])
    for (const [g, bg] of Object.entries(grounds)) assert.ok(ratio(hex(varOf(name)), bg) >= 4.5, `--${name} on the ${g} row`);
});

test("text in the status colours uses the inks, so the lights can keep the bright ones", () => {
  // `color:` only: borders, backgrounds and fills still use --led-on and --led-warn.
  assert.doesNotMatch(css, /(?<![-\w])color:\s*var\(--led-on\)/, "green text must go through --ok-ink");
  assert.doesNotMatch(css, /(?<![-\w])color:\s*var\(--led-warn\)/, "amber text must go through --warn-ink");
  assert.match(css, /--led-on:\s*#1ba85a/, "the light theme's green light keeps its colour");
  // The two small grey tags lose their 85% opacity on the light page, which would cost them the contrast.
  assert.match(css, /\[data-theme="light"\] \.os-guess, \[data-theme="light"\] \.nettab \.noif-tag \{ opacity: 1; \}/);
});
