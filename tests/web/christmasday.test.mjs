// Christmas Day: when it is on, what the report says, and the string of lights. The code is read from the dashboard (js/themes.js) and the
// Christmas theme (themes/christmas/theme.js) and run; the rest is read as text.
// Run from the repo root:
//
//   node --test tests/web/*.test.mjs
import { test } from "node:test";
import assert from "node:assert/strict";
import { readFileSync } from "node:fs";
import vm from "node:vm";

const core = readFileSync("BAMF/wwwroot/js/themes.js", "utf8");
const theme = readFileSync("themes/christmas/theme.js", "utf8");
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

// ---- when it is the day ----
function dayMode({ local = {}, session = {} } = {}) {
  const ctx = vm.createContext({
    localStorage: { getItem: k => local[k] ?? null, setItem: (k, v) => { local[k] = v; }, removeItem: k => { delete local[k]; } },
    sessionStorage: { getItem: k => session[k] ?? null },
  });
  vm.runInContext(`${line(core, "const XMAS =")}\n${line(core, "const xmasGet =")}\n${line(core, "const xmasPreviewOn =")}\n${take(core, "function christmasDayMode")}`, ctx);
  return d => vm.runInContext("christmasDayMode", ctx)(d);
}
const on = (y, m, d, h = 12) => new Date(y, m, d, h);

test("it is the day on December 25th and no other day", () => {
  const mode = dayMode();
  assert.equal(mode(on(2026, 11, 25, 0)), "day");
  assert.equal(mode(on(2026, 11, 25, 23)), "day");
  assert.equal(mode(on(2027, 11, 25)), "day");           // every year
  assert.equal(mode(on(2026, 11, 24, 23)), false);
  assert.equal(mode(on(2026, 11, 26, 0)), false);
  assert.equal(mode(on(2026, 10, 25)), false);            // November 25th
  assert.equal(mode(on(2026, 0, 1)), false);
});

test("a browser can switch it off, and a preview shows it on any day, even when it is switched off", () => {
  assert.equal(dayMode({ local: { "bamf-xmas-day": "off" } })(on(2026, 11, 25)), false);
  assert.equal(dayMode({ session: { "bamf-xmas-preview": "1" } })(on(2026, 6, 4)), "preview");
  assert.equal(dayMode({ local: { "bamf-xmas-day": "off" }, session: { "bamf-xmas-preview": "1" } })(on(2026, 6, 4)), "preview");
});

// ---- what the report says and the lights ----
const tctx = vm.createContext({ BULB_COLORS: ["#ff2e2e", "#ffae1a", "#2fd65a", "#2f8bff", "#e04cff"] });
vm.runInContext([take(theme, "const sameDay ="), take(theme, "function xdTally"), line(theme, "const ipNumber ="), take(theme, "function xdLightString")].join(";\n"), tctx);
const plain = x => JSON.parse(JSON.stringify(x));   // values made inside the sandbox compare by shape, not by identity
const tally = (h, now) => vm.runInContext("xdTally", tctx)(h, now);
const string = (h, w) => plain(vm.runInContext("xdLightString", tctx)(h, w));
const noon = new Date(2026, 11, 25, 12);
const dev = (o = {}) => ({ id: 1, ip: "192.168.30.5", subnet: "192.168.30.0/24", known: true, online: true, firstSeen: "2026-01-01T10:00:00", ...o });

test("nice is known, naughty is not, and ignored, forgotten and remote devices are on neither list", () => {
  const t = tally([dev({ id: 1 }), dev({ id: 2, online: false }), dev({ id: 3, known: false }), dev({ id: 4, known: false, ignored: true }),
    dev({ id: 5, forgotten: true }), dev({ id: 6, remote: true })], noon);
  assert.equal(t.nice.length, 2);
  assert.equal(t.niceOnline, 1);
  assert.deepEqual(plain(t.naughty.map(h => h.id)), [3]);
  assert.equal(t.total, 4);               // the lights still count the ignored one; not the forgotten or the remote
  assert.equal(t.online, 3);
});

test("new gadgets are the devices first seen today, by the browser's date", () => {
  const t = tally([dev({ id: 1, firstSeen: "2026-12-25T00:00:30" }), dev({ id: 2, firstSeen: new Date(2026, 11, 25, 23, 59).toISOString() }),
    dev({ id: 3, firstSeen: "2026-12-24T23:59:00" }), dev({ id: 4, firstSeen: null })], noon);
  assert.deepEqual(plain(t.gadgets.map(h => h.id)), [1, 2]);
});

test("a stocking per network, the biggest first, and no network is not an error", () => {
  const t = tally([dev({ id: 1, subnet: "10.0.0.0/24" }), dev({ id: 2, subnet: "192.168.30.0/24" }), dev({ id: 3, subnet: "192.168.30.0/24", online: false }), dev({ id: 4, subnet: undefined })], noon);
  assert.deepEqual(plain(t.networks.map(n => [n.net, n.total, n.online])), [["192.168.30.0/24", 2, 1], ["", 1, 1], ["10.0.0.0/24", 1, 1]]);
  const none = tally([], noon);
  assert.equal(none.total, 0); assert.deepEqual(plain(none.networks), []); assert.deepEqual(plain(none.gadgets), []);
});

test("the string has a bulb per device: lit online, dark offline, a red flasher for one nobody has marked known", () => {
  const s = string([dev({ id: 1 }), dev({ id: 2, online: false }), dev({ id: 3, known: false }), dev({ id: 4, known: false, ignored: true })], 400);
  assert.deepEqual(s.states, ["on", "off", "warn", "on"]);
  assert.equal(s.lit, 3);
  assert.equal((s.svg.match(/class="xd /g) || []).length, 4);
  assert.match(s.svg, /class="xd warn"[^>]*--c:#ff2e2e/);
});

test("the string is in network and address order, and stops at 240 bulbs", () => {
  const s = string([dev({ id: 1, ip: "192.168.30.10" }), dev({ id: 2, ip: "192.168.30.9", online: false })], 300);
  assert.deepEqual(s.states, ["off", "on"]);   // .9 comes before .10, not after it as text
  const many = Array.from({ length: 400 }, (_, i) => dev({ id: i, ip: "10.0.0." + (i % 250) }));
  assert.equal(string(many, 1000).bulbCount, 240);
});

test("with no devices, or no room, the string is empty", () => {
  assert.equal(string([], 400).svg, "");
  assert.equal(string([dev()], 20).svg, "");
});

// ---- wiring ----
test("the theme only does any of it when the dashboard says it is the day, so an older dashboard leaves the theme as it was", () => {
  assert.match(theme, /const day = \(ctx && ctx\.christmasDay && ctx\.christmasDay\(\)\) \|\| false;/);
  assert.match(theme, /if \(day\) \{\s*const special = christmasDaySpecial\(/);
  assert.match(theme, /day \? true : Math\.random\(\) < \.5/);        // the sleigh: always a present on the day, half the time otherwise
  assert.match(theme, /day \? rnd\(25000, 45000\) : rnd\(100000, 160000\)/);
});

test("the dashboard hands the theme the day, the bells and a small memory, and Settings has the three controls", () => {
  assert.match(core, /christmasDay: \(\) => christmasDayMode\(\)/);
  assert.match(core, /xmasBells: \(\) => xmasGet\(XMAS\.bells\) === "on"/);
  for (const id of ["setXmasDay", "setXmasBells", "xmasPreview", "setXmasStatus"]) assert.match(html, new RegExp(`id="${id}"`));
  // the bells are off until asked for
  assert.match(html, /id="setXmasBells" aria-pressed="false"/);
});

test("a reload carries on a preview and choosing another theme ends it", () => {
  assert.match(core, /if \(xmasPreviewOn\(\) && themeThere\("christmas"\)\) applyTheme\("christmas", \{ holiday: true \}\);/);
  assert.match(core, /if \(id !== "christmas" && xmasPreviewOn\(\)\)/);
});

// ---- the banner, the ornaments and the snow ----
const bctx = vm.createContext({});
vm.runInContext(theme.slice(theme.indexOf("const XD_LIGHTS"), theme.indexOf("// The greeting, the North Pole report")), bctx);
const banner = narrow => vm.runInContext("xdBannerSvg", bctx)(narrow);

test("the banner is one line of lit letters on a wide screen and two on a narrow one, in both a dark core and five colours of bulbs", () => {
  const wide = banner(false), narrow = banner(true);
  assert.match(wide, /viewBox="0 0 1600 230"/);
  assert.equal((wide.match(/class="xd-lit-core"/g) || []).length, 1);
  assert.equal((wide.match(/class="xd-lit"/g) || []).length, 5);
  assert.match(wide, />Merry Christmas<\/text>/);
  assert.match(narrow, /viewBox="0 0 800 300"/);
  assert.equal((narrow.match(/class="xd-lit-core"/g) || []).length, 2);
  assert.equal((narrow.match(/class="xd-lit"/g) || []).length, 10);
  assert.match(narrow, />Merry<\/text>/);
  assert.match(narrow, />Christmas<\/text>/);
  assert.doesNotMatch(wide, /xd-word/);                       // the letters are not plain text any more
});

test("the banner has lights draped across the top, baubles hanging from them and a wreath at each end", () => {
  for (const narrow of [false, true]) {
    const svg = banner(narrow);
    assert.ok((svg.match(/class="xd-wb"/g) || []).length >= 28, "draped lights");
    assert.equal((svg.match(/class="xd-o"/g) || []).length, narrow ? 10 : 20, "hanging baubles");
    assert.match(svg, /url\(#xdO0\)/);                        // baubles use the shared gradients, which the dashboard defines once
    assert.equal((svg.match(/fill="#c8102e"/g) || []).length, 2, "two bows");
  }
});

test("a bauble on a string stays short over the words so it never covers a letter", () => {
  const svg = banner(false);
  const lens = [...svg.matchAll(/<g class="xd-o" style="transform-origin:([\d.]+)px ([\d.]+)px[^"]*"><line x1="[\d.]+" y1="[\d.]+" x2="[\d.]+" y2="([\d.]+)"/g)]
    .map(m => ({ x: Number(m[1]), len: Number(m[3]) - Number(m[2]) }));
  assert.equal(lens.length, 20);
  for (const { x, len } of lens) if (x > 240 && x < 1360) assert.ok(len <= 8, `bauble at ${x} hangs ${len}`);
  assert.ok(lens.some(l => l.x < 240 && l.len > 20), "and long where there is room");
});

test("on Christmas Day some of the page's own bulbs become baubles, and the shared gradients are put in", () => {
  assert.match(theme, /if \(xmasOrnaments && n % 4 === 2\) return `<g class="xo">\$\{xdBauble\(x, y - 1, 7, n\)\}<\/g>`;/);
  assert.match(theme, /xmasOrnaments = !!day;\s*if \(day\) root\.insertAdjacentHTML\("beforeend", xdBaubleDefs\(\)\);/);
  assert.match(theme, /let xmasOrnaments = false;/);                // off by default, so any other day is untouched
});

test("the snow on Christmas Day is far heavier: more flakes, faster, bigger, a harder wind, more in front of the page, and a deeper drift", () => {
  assert.match(theme, /Math\.min\(heavy \? 700 : 170, Math\.max\(50, W \* H \/ 9000\) \* \(heavy \? 4\.5 : 1\)\)/);   // about 2.6 times as many, up to 700
  assert.match(theme, /v: \(14 \+ z \* 46\) \* \(heavy \? 1\.7 : 1\)/);
  assert.match(theme, /\* \(heavy \? 2\.2 : 1\);/);
  assert.match(theme, /i < \(day \? 130 : 26\)/);                 // the flakes in front of the page: five times as many
  assert.match(theme, /let depth = day \? \.6 : \.2;/);
  assert.match(theme, /day \? 6000 : 18000/);
});

test("the banner stays up all day, in the page under the header, until it is closed, and the report card brings it back", () => {
  assert.match(theme, /header\.insertAdjacentElement\("afterend", banner\)/);          // in the page, so it pushes the page down and covers nothing
  assert.doesNotMatch(theme, /setTimeout\(close, 12000\)/);                             // no timer takes it down
  assert.doesNotMatch(theme, /xd-reveal/);
  assert.match(theme, /banner\.querySelector\("\.xd-x"\)\.onclick = \(\) => \{ banner\.remove\(\); ctx\.keep\("banner", dayKey\); update\(\); \};/);   // closing is remembered for the day
  assert.match(theme, /if \(ctx\.keep\("banner"\) !== dayKey\) \{ showBanner\(fresh\); update\(\); \}/);          // a reload the same day shows it again, unless it was closed
  assert.match(theme, /ctx\.keep\("banner", null\);\s*if \(!calm\) snowCanvas\._burstUntil/);                        // a new day clears yesterday's close
  assert.match(theme, /data-banner>Show the Christmas banner<\/button>/);
  assert.match(theme, /bannerOn\(\) \? banner\.getBoundingClientRect\(\)\.bottom/);   // the report card sits below it
  assert.match(theme, /window\.addEventListener\("scroll", place/);
});

test("the banner's lights hold still with reduced motion, now that it is outside the festive layer", () => {
  const css = readFileSync("themes/christmas/theme.css", "utf8");
  assert.match(css, /prefers-reduced-motion: reduce\) \{ \.xd-banner-page, \.xd-banner-page \* \{ animation: none !important; \} \}/);
  assert.match(css, /\.xd-banner-page \{ position: relative;/);
});

// ---- the naughty list stays until it is closed ----
// The scroll is built from the real functions in the theme and a small stand-in for the page's elements.

function fakeDom() {
  const el = tag => ({
    tag, className: "", textContent: "", style: {}, dataset: {}, children: [], attrs: {}, listeners: {}, isConnected: false, parent: null,
    setAttribute(k, v) { this.attrs[k] = v; },
    addEventListener(type, fn) { (this.listeners[type] ??= []).push(fn); },
    appendChild(c) { c.parent = this; c.isConnected = this.isConnected || this.isRoot === true; this.children.push(c); this.reveal(c); return c; },
    reveal(c) { c.isConnected = this.isConnected; for (const k of c.children) this.reveal.call(c, k); },
    remove() { this.isConnected = false; for (const k of this.children) k.isConnected = false; if (this.parent) this.parent.children = this.parent.children.filter(x => x !== this); },
  });
  const document = { createElement: el };
  const root = el("div"); root.isRoot = true; root.isConnected = true;
  const ctx = vm.createContext({ document });
  vm.runInContext(`${line(theme, "const NAUGHTY_MOST =")}\nlet naughtyScroll = null;\n${take(theme, "function naughtyListShow")}\n${take(theme, "function naughtyListCross")}\nthis.show = naughtyListShow; this.cross = naughtyListCross;`, ctx);
  const lists = () => root.children.filter(c => c.className === "xm-list");
  const names = () => lists().flatMap(l => l.children.find(c => c.tag === "div" && c.className === "").children.map(c => c.textContent));
  return { root, ctx, lists, names };
}

test("the scroll unrolls once, has a labelled close button, and nothing takes it down by itself", () => {
  const d = fakeDom();
  d.ctx.show(d.root, 80, 5, "Garage cam");
  const [list] = d.lists();
  assert.equal(d.lists().length, 1);
  assert.equal(list.style.top, "80px");
  assert.equal(list.attrs.role, "group");
  assert.equal(list.attrs["aria-label"], "The naughty list");
  const x = list.children.find(c => c.tag === "button");
  assert.equal(x.type, "button");
  assert.equal(x.attrs["aria-label"], "Close the naughty list");
  assert.deepEqual(d.names(), ["\u2717 Garage cam"]);
  assert.equal(list.isConnected, true);
  assert.doesNotMatch(theme, /setTimeout\(\(\) => list\.remove\(\)/);             // the five-second timer is gone
  assert.doesNotMatch(take(theme, "festiveHooks.intruder ="), /list\.remove|xm-list/);
});

test("pressing the cross closes it, and so does Escape on the scroll but not another key", () => {
  const d = fakeDom();
  d.ctx.show(d.root, 80, 5, "Garage cam");
  const [list] = d.lists();
  list.listeners.keydown.forEach(f => f({ key: "Enter" }));
  assert.equal(d.lists().length, 1);
  list.listeners.keydown.forEach(f => f({ key: "Escape" }));
  assert.equal(d.lists().length, 0);
  d.ctx.show(d.root, 80, 6, "Printer");
  assert.equal(d.lists().length, 1);                                                    // the next intruder opens a fresh one
  d.lists()[0].children.find(c => c.tag === "button").onclick();
  assert.equal(d.lists().length, 0);
  d.ctx.cross(6);                                                                       // crossing off with nothing open is harmless
});

test("a device that turns up while it is open goes on the same scroll, and the same one again is not listed twice", () => {
  const d = fakeDom();
  d.ctx.show(d.root, 80, 5, "Garage cam");
  d.ctx.show(d.root, 80, 7, "Printer");
  d.ctx.show(d.root, 80, 5, "Garage cam (renamed)");
  assert.equal(d.lists().length, 1);
  assert.deepEqual(d.names(), ["\u2717 Garage cam (renamed)", "\u2717 Printer"]);
});

test("only the newest six names show, the oldest making way", () => {
  const d = fakeDom();
  for (let i = 1; i <= 8; i++) d.ctx.show(d.root, 80, i, `Device ${i}`);
  assert.deepEqual(d.names(), [3, 4, 5, 6, 7, 8].map(i => `\u2717 Device ${i}`));
});

test("a device marked known is crossed off, and a name is text, never markup", () => {
  const d = fakeDom();
  d.ctx.show(d.root, 80, 5, "<img src=x onerror=alert(1)>");
  d.ctx.show(d.root, 80, 6, "Printer");
  d.ctx.cross(5);
  d.ctx.cross(5);                                                                       // twice is the same
  assert.deepEqual(d.names(), ["\u2713 <img src=x onerror=alert(1)>", "\u2717 Printer"]);
  const names = d.lists()[0].children.find(c => c.tag === "div" && c.className === "");
  assert.deepEqual(names.children.map(c => c.className), ["ok", ""]);
  d.ctx.show(d.root, 80, 5, "Garage cam");                                             // back on the list if it turns up again
  assert.equal(names.children[0].className, "");
});

test("the hook adds to the scroll, a cleared device is crossed off before anything else, and the styles let it be pressed and stay", () => {
  const hook = take(theme, "festiveHooks.intruder =");
  assert.match(hook, /naughtyListShow\(root, \(document\.querySelector\("header"\)\?\.getBoundingClientRect\(\)\.bottom \|\| 60\) \+ 16, h\.id \?\? nameOrIp\(h\), nameOrIp\(h\)\)/);
  assert.match(take(theme, "function syncIntruders"), /for \(const h of cleared\) \{\s*naughtyListCross\(h\.id\);/);
  const css = readFileSync("themes/christmas/theme.css", "utf8");
  const rule = css.match(/\.xm-list \{[^}]*\}/)[0];
  assert.match(rule, /pointer-events: auto/);                                          // its layer lets clicks through
  assert.match(rule, /animation: xm-unroll \.9s ease-out forwards/);
  assert.doesNotMatch(css.match(/@keyframes xm-unroll \{.*\}/)[0], /opacity: 0; \} \}$/);   // it no longer fades away at the end
  assert.match(css.match(/@keyframes xm-unroll \{.*\}/)[0], /100% \{ transform: translateX\(-50%\) scaleY\(1\); opacity: 1; \}/);
  assert.match(css, /\.xm-list-x \{[^}]*width: 40px; height: 40px;/);                   // a target big enough to hit
  assert.match(css, /\.xm-list-x:focus-visible \{ outline:/);
  assert.match(css, /\.xm-list span\.ok \{[^}]*line-through/);
});
