// Small controls keep their look but get a clickable area of at least 32px (44px on a phone), and the form controls that had no name
// have one. Read from the dashboard's own files (css/dashboard.css, index.html, js/settings.js).
// Run from the repo root:
//
//   node --test tests/web/*.test.mjs
import { test } from "node:test";
import assert from "node:assert/strict";
import { readFileSync } from "node:fs";

const css = readFileSync("BAMF/wwwroot/css/dashboard.css", "utf8");
const html = readFileSync("BAMF/wwwroot/index.html", "utf8");
const settings = readFileSync("BAMF/wwwroot/js/settings.js", "utf8");

// The rules outside any media query, and the ones inside the phone query that also holds the finger-sized card actions.
const phone = css.slice(css.indexOf("Finger-sized clickable areas"));
const phoneEnd = phone.indexOf("\n  }\n");
const phoneCss = phone.slice(0, phoneEnd);

test("the status light and the fold arrow grow their clickable area, not their look", () => {
  assert.match(css, /\.port::before \{ content: ""; position: absolute; inset: -6px; \}/);       // 22px + 12px, less the 2px border, is 32px
  assert.match(css, /\.act-fold::after \{ content: ""; position: absolute; inset: -8px; \}/);     // 16px + 16px = 32px
  assert.match(css, /\.port \{\s*width: 22px; height: 22px;/);                                    // the light itself is unchanged
  assert.match(css, /\.act-fold \{ width: 16px; height: 16px;/);
});

test("buttons, the watch star and the filter chips are at least 32px high", () => {
  for (const sel of [/\.toggle \{[^}]*min-height: 32px/, /\.watch-star \{[^}]*min-height: 32px/, /\.chip-btn \{[^}]*min-height: 32px/])
    assert.match(css, sel);
});

test("on a phone every one of them reaches 44px without moving anything", () => {
  assert.doesNotMatch(phoneCss, /\.port::before/);                                                // the lights stay at 32px: 100+ of them in a strip
  assert.match(css, /\.portstrip \{\s*display: flex; flex-wrap: wrap; gap: 10px;/);             // 22px + 10px = 32px apart, so no two areas overlap
  assert.match(phoneCss, /\.act-fold::after \{ inset: -14px; \}/);                                // 16px + 28px = 44px
  for (const c of [".toggle", ".more-btn", ".dp-open", ".chip-btn", ".watch-star"]) assert.ok(phoneCss.includes(`${c}::after`), c);
  assert.match(phoneCss, /inset: -7px -2px/);                                                     // 30px + 14px = 44px
});

test("on any touch screen, wider than a phone too, a chip reaches 44px without changing its look", () => {
  const coarse = css.slice(css.indexOf("@media (pointer: coarse)"));
  const block = coarse.slice(0, coarse.search(/\r?\n  \}\r?\n/));
  assert.match(block, /\.chip-btn \{ position: relative; \}/);
  assert.match(block, /\.chip-btn::after \{ content: ""; position: absolute; inset: -7px -2px; \}/);   // 32px + 14px = 46px
  assert.doesNotMatch(block, /\.toggle|\.more-btn|\.watch-star|\.port/);                               // only chips; the rest are the phone rule's
});

test("the latency box, the mDNS switch and each network's interval box have a name", () => {
  assert.match(html, /id="setLatencyAlertMs" aria-label="Slow answer limit, in milliseconds"/);
  assert.match(html, /id="setMdns" aria-label="Listen for mDNS announcements"/);
  assert.match(settings, /input\.setAttribute\("aria-label", `Scan interval in seconds for \$\{net\}`\)/);
});
