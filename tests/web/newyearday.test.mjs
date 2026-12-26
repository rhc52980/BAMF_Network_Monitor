// New Year's Day: when it is on, the year on the sign, where the digits of the year go, and how the dashboard and the theme are wired.
// The code is read from the dashboard (js/themes.js) and the New Year theme (themes/newyear/theme.js) and run; the rest is read as text.
// Run from the repo root:
//
//   node --test tests/web/*.test.mjs
import { test } from "node:test";
import assert from "node:assert/strict";
import { readFileSync } from "node:fs";
import vm from "node:vm";

const core = readFileSync("BAMF/wwwroot/js/themes.js", "utf8");
const theme = readFileSync("themes/newyear/theme.js", "utf8");
const css = readFileSync("themes/newyear/theme.css", "utf8");
const html = readFileSync("BAMF/wwwroot/index.html", "utf8");

function take(src, start) {
  const i = src.indexOf(start);
  assert.notEqual(i, -1, `no "${start}"`);
  let depth = 0;
  for (let j = src.indexOf("{", i); j < src.length; j++) {
    if (src[j] === "{") depth++;
    else if (src[j] === "}" && --depth === 0) return src.slice(i, j + 1);
  }
  throw new Error(`"${start}" never closes`);
}
const line = (src, start) => { const i = src.indexOf(start); assert.notEqual(i, -1, start); return src.slice(i, src.indexOf("\n", i)); };
const plain = x => JSON.parse(JSON.stringify(x));   // values made inside the sandbox compare by shape, not by identity

// ---- when it is the day, and which year ----
function dash({ local = {}, session = {} } = {}) {
  const ctx = vm.createContext({
    localStorage: { getItem: k => local[k] ?? null },
    sessionStorage: { getItem: k => session[k] ?? null },
  });
  vm.runInContext([
    line(core, "const XMAS ="), line(core, "const xmasGet ="), line(core, "const NYD ="), line(core, "const nydPreviewOn ="),
    take(core, "function newYearDayMode"), line(core, "const newYearYear ="),
  ].join("\n"), ctx);
  return { mode: d => vm.runInContext("newYearDayMode", ctx)(d), year: d => vm.runInContext("newYearYear", ctx)(d) };
}
const on = (y, m, d, h = 12) => new Date(y, m, d, h);

test("it is the day on January 1st and no other day", () => {
  const { mode } = dash();
  assert.equal(mode(on(2027, 0, 1, 0)), "day");
  assert.equal(mode(on(2027, 0, 1, 23)), "day");
  assert.equal(mode(on(2028, 0, 1)), "day");            // every year
  assert.equal(mode(on(2026, 11, 31, 23)), false);       // until midnight
  assert.equal(mode(on(2027, 0, 2, 0)), false);          // and not a minute past it
  assert.equal(mode(on(2026, 11, 25)), false);
  assert.equal(mode(on(2027, 5, 1)), false);             // June 1st
});

test("a browser can switch it off, and a preview shows it on any day, even when it is switched off", () => {
  assert.equal(dash({ local: { "bamf-nyd-off": "off" } }).mode(on(2027, 0, 1)), false);
  assert.equal(dash({ session: { "bamf-nyd-preview": "1" } }).mode(on(2026, 6, 4)), "preview");
  assert.equal(dash({ local: { "bamf-nyd-off": "off" }, session: { "bamf-nyd-preview": "1" } }).mode(on(2026, 6, 4)), "preview");
});

test("it has its own switch, so Christmas Day's does not touch it", () => {
  assert.equal(dash({ local: { "bamf-xmas-day": "off" } }).mode(on(2027, 0, 1)), "day");
  assert.equal(dash({ session: { "bamf-xmas-preview": "1" } }).mode(on(2027, 0, 1)), "day");
});

test("the year on the sign is the one that begins on January 1st; a preview shows the next one to come", () => {
  const { year } = dash();
  assert.equal(year(on(2027, 0, 1, 0)), 2027);
  assert.equal(year(on(2028, 0, 1, 12)), 2028);
  assert.equal(year(on(2026, 11, 31, 23)), 2027);       // the night before
  assert.equal(year(on(2026, 11, 28)), 2027);           // previewed in the holiday season
  assert.equal(year(on(2027, 5, 1)), 2028);
});

// ---- where the digits go ----
const tctx = vm.createContext({});
vm.runInContext([take(theme, "const NY_DIGITS ="), take(theme, "function nyLayout")].join(";\n"), tctx);
const layout = (year, w, h) => plain(vm.runInContext("nyLayout", tctx)(year, w, h));
const digits = plain(vm.runInContext("NY_DIGITS", tctx));

test("every digit is five columns by seven rows", () => {
  for (let d = 0; d <= 9; d++) {
    assert.equal(digits[d].length, 7, `digit ${d}`);
    for (const row of digits[d]) assert.match(row, /^[01]{5}$/, `digit ${d}`);
    assert.ok(digits[d].join("").includes("1"));
  }
});

test("the four digits of the year sit side by side, in order, centred on the screen, and the dots are on the grid", () => {
  const L = layout(2027, 1280, 800);
  assert.equal(L.digits.length, 4);
  const lit = d => digits[d].join("").split("1").length - 1;
  assert.deepEqual(L.digits.map(d => d.dots.length), [2, 0, 2, 7].map(lit));
  const xs = L.digits.map(d => d.cx);
  assert.deepEqual([...xs].sort((a, b) => a - b), xs);
  assert.ok(Math.abs((xs[0] + xs[3]) / 2 - 640) < 1, "centred");
  for (const d of L.digits) for (const p of d.dots) assert.ok(Math.abs(p.x - d.cx) <= 2.5 * L.s && p.y > L.cy - 3.6 * L.s && p.y < L.cy + 3.6 * L.s);
});

test("the year fits a phone, a laptop and a wall display, and never starts under the header", () => {
  for (const [w, h] of [[375, 812], [768, 1024], [1280, 800], [1920, 1080], [3840, 2160]]) {
    const L = layout(2027, w, h);
    const xs = L.digits.flatMap(d => d.dots.map(p => p.x)), ys = L.digits.flatMap(d => d.dots.map(p => p.y));
    assert.ok(Math.min(...xs) >= 0 && Math.max(...xs) <= w, `${w}: across`);
    assert.ok(Math.min(...ys) >= 80, `${w}: below the header`);
    assert.ok(Math.max(...ys) <= h, `${w}: on screen`);
    assert.ok(L.s >= 8 && L.s <= 28, `${w}: dot size`);
  }
});

test("any year works, not just this one", () => {
  assert.equal(layout(2099, 1280, 800).digits.length, 4);
  assert.equal(layout(3000, 1280, 800).digits.length, 4);
});

// ---- wiring ----
test("the sign and the digits take the year from the dashboard, never a number written into the theme", () => {
  assert.doesNotMatch(theme, /202\d/);
  assert.match(theme, /api\.newYearYear \? api\.newYearYear\(\) : new Date\(\)\.getFullYear\(\)/);
});

test("the theme only does any of it when the dashboard says it is the day, so an older dashboard leaves the theme as it was", () => {
  assert.match(theme, /const day = \(api && api\.newYearDay && api\.newYearDay\(\)\) \|\| false;/);
  assert.match(theme, /if \(day\) \{\s*const special = nyDaySpecial\(/);
  assert.match(theme, /BAMF\.registerTheme\("newyear", ctx => buildNewYear\(ctx\.root, ctx\.switched, ctx\)\);/);
});

test("the day starting or ending while the page is open rebuilds the theme", () => {
  assert.match(theme, /!!\(api && api\.newYearDay && api\.newYearDay\(\)\) !== !!day[^\n]*festive\("newyear"\)/);
});

test("the volley and digits play once a day, never under reduced motion or in a background tab, and the sign takes over when they end", () => {
  const special = take(theme, "function nyDaySpecial");
  assert.match(special, /const fresh = api\.keep\("ny-reveal"\) !== dayKey;/);
  assert.match(special, /api\.keep\("ny-reveal", dayKey\)/);
  assert.match(special, /if \(!calm && !document\.hidden\) \{ nyFinale\(api\.root, year, \(\) => showBanner\(true\)\); return \{ update \}; \}/);
  // closing the sign is remembered for the day
  assert.match(special, /api\.keep\("ny-banner", dayKey\)/);
  assert.match(special, /if \(api\.keep\("ny-banner"\) !== dayKey\) showBanner\(fresh\);/);
  const fin = take(theme, "function nyFinale");
  assert.match(fin, /if \(natural && onDone\) onDone\(\);/);
  assert.match(fin, /festiveStops\.push\(\(\) => finish\(false\)\);/);       // a rebuild stops it without a second sign
  assert.match(fin, /document\.addEventListener\("visibilitychange", vis\)/);
});

test("the dashboard hands the theme the day and the year, and Settings has the switch, the status and the preview", () => {
  assert.match(core, /newYearDay: \(\) => newYearDayMode\(\), newYearYear: \(\) => newYearYear\(\)/);
  for (const id of ["setNyDay", "setNyStatus", "nydPreview"]) assert.match(html, new RegExp(`id="${id}"`));
  assert.match(html, /id="setNyDay" aria-pressed="true"/);               // on by default, like Christmas Day
});

test("a reload carries on a preview, choosing another theme ends it, and one preview ends the other", () => {
  assert.match(core, /else if \(nydPreviewOn\(\) && themeThere\("newyear"\)\) applyTheme\("newyear", \{ holiday: true \}\);/);
  assert.match(core, /if \(id !== "newyear" && nydPreviewOn\(\)\)/);
  assert.match(core, /if \(nydPreviewOn\(\)\) \{ try \{ sessionStorage\.removeItem\(NYD\.preview\)/);        // starting Christmas's
  assert.match(core, /One preview at a time\.\s*if \(xmasPreviewOn\(\)\)/);                                  // starting this one
});

test("switching it back on brings back a sign that was closed, and a preview starts fresh", () => {
  const sw = core.slice(core.indexOf('$("setNyDay").onclick'), core.indexOf('$("nydPreview").onclick'));
  assert.match(sw, /xmasSet\(XMAS\.keep \+ "ny-banner", null\)/);
  const pv = core.slice(core.indexOf('$("nydPreview").onclick'));
  assert.match(pv.slice(0, 1400), /xmasSet\(XMAS\.keep \+ "ny-reveal", null\);\s*xmasSet\(XMAS\.keep \+ "ny-banner", null\);/);
});

test("the sign can be closed from the keyboard, is named, and holds still under reduced motion", () => {
  const special = take(theme, "function nyDaySpecial");
  assert.match(special, /<button type="button" class="ny-x" aria-label="Close the New Year banner">/);
  assert.match(special, /setAttribute\("aria-label", `Happy New Year \$\{year\}`\)/);
  assert.match(css, /\.ny-x:focus-visible/);
  assert.match(css, /@media \(prefers-reduced-motion: reduce\) \{[^}]*\.ny-banner-page \*/);
  // the drop-in only for those who have not asked for calm
  assert.match(special, /"ny-banner-page" \+ \(enter && !calm \? " ny-enter" : ""\)/);
});
