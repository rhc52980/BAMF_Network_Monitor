// The country picker in Settings -> Firewalls: chips for the countries watched and a search box that adds one. The search and the states are the
// real code from js/settings.js, run on the country names from the server's own list and a stand-in for the page's elements.
// Run from the repo root:
//
//   node --test tests/web/*.test.mjs
import { test } from "node:test";
import assert from "node:assert/strict";
import { readFileSync } from "node:fs";
import vm from "node:vm";

const settings = readFileSync("BAMF/wwwroot/js/settings.js", "utf8");
const html = readFileSync("BAMF/wwwroot/index.html", "utf8");
const css = readFileSync("BAMF/wwwroot/css/dashboard.css", "utf8");
const names = readFileSync("BAMF/Services/CountryNames.cs", "utf8");
const esc = s => String(s).replace(/[&<>"']/g, c => ({ "&": "&amp;", "<": "&lt;", ">": "&gt;", '"': "&quot;", "'": "&#39;" }[c]));
const settle = () => new Promise(r => setImmediate(r));

// All of the server's countries, as the page would be given them by /api/countries.
const CHOICES = [...names.matchAll(/\["([A-Z]{2})"\] = "([^"]+)"/g)].map(m => ({ code: m[1], name: m[2] })).sort((a, b) => a.name.localeCompare(b.name));
const copy = () => CHOICES.map(c => ({ ...c }));

const pickerCode = settings.slice(settings.indexOf("let fwCtyChoices"), settings.indexOf("// Watching countries: the switch"));

// ---- a stand-in for the page, with the picker's own code running in it

function page({ watched = [], labels = {}, choices = copy(), countries = true, loadFails = false, saves = "ok" } = {}) {
  const server = { countries, countryList: [...watched], countryLabels: { ...labels } };
  const posts = [], toasts = [], calls = { fetch: 0 };
  const make = id => {
    const e = { id, value: "", hidden: false, disabled: false, title: "", textContent: "", attrs: {}, dataset: {}, _cache: {}, _html: "",
      setAttribute(k, v) { this.attrs[k] = String(v); }, getAttribute(k) { return this.attrs[k] ?? null; }, querySelectorAll: () => [],
      querySelector(sel) { return this._cache[sel] ??= { sel, attrs: {}, setAttribute(k, v) { this.attrs[k] = String(v); }, scrollIntoView() {} }; } };
    Object.defineProperty(e, "innerHTML", { get() { return this._html; }, set(v) { this._html = v; this._cache = {}; } });
    return e;
  };
  const els = new Proxy({}, { get(t, id) { return t[id] ??= make(id); } });
  const ctx = vm.createContext({
    $: id => els[id], esc, toast: m => toasts.push(m), fwCtySource: () => server,
    fetch: async () => { calls.fetch++; if (loadFails) throw new Error("offline"); return { ok: true, json: async () => choices }; },
    postFirewalls: async (path, body, busy, ok) => {
      posts.push(JSON.parse(JSON.stringify(body)));                          // a copy made here, not the page's own object
      await settle();
      if (saves === "fail") { toasts.push("Couldn't do that"); return null; }
      server.countryList = [...body.countryList];
      for (const c of body.countryList) server.countryLabels[c] ??= c;
      if (ok) toasts.push(ok);
      return {};
    },
  });
  vm.runInContext(pickerCode, ctx);
  const key = (k, extra = {}) => { const e = { key: k, stopped: false, prevented: false, preventDefault() { this.prevented = true; }, stopPropagation() { this.stopped = true; }, ...extra }; els.fwCtyAdd.onkeydown(e); return e; };
  const type = async text => { els.fwCtyAdd.value = text; await els.fwCtyAdd.oninput(); };
  const draw = () => vm.runInContext("renderFwCtyPicker(fwCtySource(), !!fwCtySource().countries, fwCtySource().countryList)", ctx);
  draw();
  const run = code => vm.runInContext(code, ctx);
  return { els, ctx, server, posts, toasts, calls, key, type, draw, run };
}
const shown = p => [...p.els.fwCtyOptions.innerHTML.matchAll(/<li[^>]*><span>([^<]*)<\/span>/g)].map(m => m[1]);

// ---- the search

const match = (q, taken = [], most) => vm.runInNewContext(`${pickerCode.split("\n").filter(l => !l.trim().startsWith("$(")).slice(0).join("\n")}`.replace(/\$\([\s\S]*$/, ""), {}) && null;
function fn() {
  const ctx = vm.createContext({});
  const start = settings.indexOf("const FW_CTY_MOST");
  const end = settings.indexOf("function fwCtyChipsHtml(");
  vm.runInContext(settings.slice(start, end).replace(/^let .*$/m, ""), ctx);
  vm.runInContext("this.m = fwCtyMatch; this.row = fwCtyCodeRow; this.opts = fwCtyOptions; this.fold = fwFold;", ctx);
  return ctx;
}
const F = fn();
const names1 = (q, taken = [], most) => Array.from(F.m(q, copy(), taken, most)).map(c => c.name);

test("a code that is exactly what was typed comes first, then names that start with it", () => {
  assert.equal(names1("de")[0], "Germany");
  assert.equal(names1("DE")[0], "Germany");
  assert.equal(names1("cn")[0], "China");
  assert.deepEqual(names1("ger").slice(0, 1), ["Germany"]);
  assert.equal(names1("united")[0], "United Arab Emirates");
  assert.deepEqual(names1("united").slice(0, 3), ["United Arab Emirates", "United Kingdom", "United States"]);
});

test("it finds a country by a word inside its name, or by part of one, once three letters are typed", () => {
  assert.ok(names1("kingdom").includes("United Kingdom"));
  assert.ok(names1("congo").includes("DR Congo") && names1("congo").includes("Republic of the Congo"));
  assert.ok(names1("zerland").includes("Switzerland"));                      // inside the name, not at the start of a word
  assert.ok(!names1("la").includes("Switzerland"), "two letters are a code and a name's start, not 'anywhere in it'");
});

test("accents, capitals, punctuation and extra spaces make no difference", () => {
  assert.equal(names1("cote")[0], "Côte d'Ivoire");
  assert.equal(names1("COTE D'IVOIRE")[0], "Côte d'Ivoire");
  assert.equal(names1("  cote   d ivoire ")[0], "Côte d'Ivoire");
  assert.equal(names1("aland")[0], "Åland Islands");
  assert.equal(names1("curacao")[0], "Curaçao");
  assert.equal(names1("saint barthelemy")[0], "Saint Barthélemy");
});

test("the names people use for the same country find it: UK, USA, England, Turkiye, Ivory Coast", () => {
  assert.equal(names1("uk")[0], "United Kingdom");
  assert.equal(names1("britain")[0], "United Kingdom");
  assert.equal(names1("england")[0], "United Kingdom");
  assert.ok(names1("brit").slice(0, 3).includes("United Kingdom"));                // after the British Indian Ocean Territory, which starts with it
  assert.equal(names1("usa")[0], "United States");
  assert.equal(names1("america")[0], "United States");
  assert.equal(names1("turkiye")[0], "Turkey");
  assert.equal(names1("ivory coast")[0], "Côte d'Ivoire");
  assert.equal(names1("holland")[0], "Netherlands");
  assert.equal(names1("czech republic")[0], "Czechia");
  assert.equal(names1("burma")[0], "Myanmar");
});

test("countries already watched are not offered, nothing typed finds nothing, and no more than eight come back", () => {
  assert.ok(!names1("ger", ["DE"]).includes("Germany"));
  assert.ok(!names1("de", ["de"]).includes("Germany"));                          // whatever the case
  assert.deepEqual(names1(""), []);
  assert.deepEqual(names1("   "), []);
  assert.deepEqual(names1("!!!"), []);
  assert.deepEqual(names1("qqqq"), []);
  assert.equal(names1("a").length, 8);
  assert.equal(names1("a", [], 3).length, 3);
  assert.deepEqual(Array.from(F.m("de", [], [], 8)), []);                        // no list yet: nothing, not an error
  assert.deepEqual(Array.from(F.m("de", null, null)), []);
});

test("every one of the 250 countries can be found by its own name and by its own code", () => {
  assert.equal(CHOICES.length, 250);
  for (const c of CHOICES) {
    const byName = F.m(c.name, copy(), []).map(x => x.code);
    assert.ok(byName.includes(c.code), `${c.name} is not found by its name`);
    assert.equal(F.m(c.code, copy(), [])[0].code, c.code, `${c.code} is not first for its code`);
  }
});

test("two letters that are not in the list can still be used as a code, but not an alias, a code in the list or one already watched", () => {
  assert.equal(F.row("zz", copy(), []), "ZZ");
  assert.equal(F.row(" xa ", copy(), []), "XA");
  assert.equal(F.row("uk", copy(), []), null);                                   // the United Kingdom is found by name; the server wants GB
  assert.equal(F.row("de", copy(), []), null);                                   // it is in the list
  assert.equal(F.row("zz", copy(), ["ZZ"]), null);
  assert.equal(F.row("z", copy(), []), null);
  assert.equal(F.row("zzz", copy(), []), null);
  assert.equal(F.row("z1", copy(), []), null);
  assert.deepEqual(Array.from(F.opts("zz", copy(), [])).map(o => [o.code, o.text, !!o.raw]), [["ZZ", "Use the code ZZ", true]]);
  assert.equal(F.opts("de", copy(), [])[0].text, "Germany");
});

// ---- the chips and the states

test("each watched country is a chip with its name and a cross, labelled for a screen reader, and nothing in a name can add markup", () => {
  const p = page({ watched: ["CN", "RU"], labels: { CN: "China (CN)", RU: "Russia (RU)" } });
  assert.match(p.els.fwCtyChips.innerHTML, /<button type="button" class="chip-btn" data-code="CN" title="Stop watching China \(CN\)" aria-label="Stop watching China \(CN\)">China \(CN\) \u00d7<\/button>/);
  assert.match(p.els.fwCtyChips.innerHTML, /data-code="RU"/);
  const evil = page({ watched: ["XX"], labels: { XX: "<img src=x onerror=alert(1)> (XX)" } });
  assert.doesNotMatch(evil.els.fwCtyChips.innerHTML, /<img/);
  assert.match(evil.els.fwCtyChips.innerHTML, /&lt;img/);
});

test("an empty list says what goes there and how to add one", () => {
  const p = page({ watched: [] });
  assert.match(p.els.fwCtyChips.innerHTML, /No countries yet\. Search below to add one\./);
  assert.equal(p.els.fwCtyAdd.disabled, false);
});

test("while watching is off the box is disabled and says why, and at ten countries it is disabled and says that ten is the most", () => {
  const off = page({ watched: ["CN"], countries: false });
  assert.equal(off.els.fwCtyAdd.disabled, true);
  assert.equal(off.els.fwCtyAdd.title, "Switch on Watch countries first");
  const ten = ["CN", "RU", "DE", "FR", "GB", "US", "BR", "IN", "JP", "AU"];
  const full = page({ watched: ten });
  assert.equal(full.els.fwCtyAdd.disabled, true);
  assert.equal(full.els.fwCtyAdd.title, "10 is the most");
  assert.equal(full.els.fwCtyAddNote.textContent, "10 is the most: remove one to add another.");
  assert.equal(page({ watched: ten.slice(0, 9) }).els.fwCtyAdd.disabled, false);
});

// ---- using it

test("typing shows the matches best first, with the first one chosen, and the list is a labelled listbox the box points at", async () => {
  const p = page({ watched: ["CN"] });
  await p.type("ger");
  assert.deepEqual(shown(p)[0], "Germany");
  assert.equal(p.els.fwCtyOptions.hidden, false);
  assert.equal(p.els.fwCtyAdd.attrs["aria-expanded"], "true");
  assert.equal(p.els.fwCtyAdd.attrs["aria-activedescendant"], "fwCtyOpt0");
  assert.match(p.els.fwCtyOptions.innerHTML, /<li role="option" id="fwCtyOpt0" data-i="0" aria-selected="true"><span>Germany<\/span><span class="code">DE<\/span><\/li>/);
  assert.match(p.els.fwCtyOptions.innerHTML, /id="fwCtyOpt1"[^>]*aria-selected="false"/);
});

test("the list of countries is asked for once, however much is typed", async () => {
  const p = page();
  await p.type("g"); await p.type("ge"); await p.type("ger");
  p.els.fwCtyAdd.onfocus();
  assert.equal(p.calls.fetch, 1);
});

test("the arrow keys move through the matches and wrap round, Enter adds the chosen one and saves at once", async () => {
  const p = page({ watched: ["CN"], labels: { CN: "China (CN)" } });
  await p.type("united");
  const down = p.key("ArrowDown");
  assert.equal(down.prevented, true);
  assert.equal(p.run("fwCtyActive"), 1);
  assert.equal(p.els.fwCtyAdd.attrs["aria-activedescendant"], "fwCtyOpt1");
  assert.equal(p.els.fwCtyOptions._cache["#fwCtyOpt1"].attrs["aria-selected"], "true");
  assert.equal(p.els.fwCtyOptions._cache["#fwCtyOpt0"].attrs["aria-selected"], "false");
  p.key("ArrowUp"); p.key("ArrowUp");
  assert.equal(p.run("fwCtyActive"), p.run("fwCtyShown.length") - 1);          // up from the first goes to the last
  p.key("ArrowDown");
  assert.equal(p.run("fwCtyActive"), 0);
  p.key("ArrowDown");                                                           // United Kingdom
  const enter = p.key("Enter");
  assert.equal(enter.prevented, true);
  await settle(); await settle();
  assert.deepEqual(p.posts, [{ id: "firewalla", countryList: ["CN", "GB"] }]);
  assert.ok(p.toasts.includes("United Kingdom added"), p.toasts.join("|"));
  assert.equal(p.els.fwCtyAdd.value, "");
  assert.equal(p.els.fwCtyOptions.hidden, true);
  assert.equal(p.els.fwCtyAdd.attrs["aria-expanded"], "false");
  assert.deepEqual(p.server.countryList, ["CN", "GB"]);
});

test("the chips show a country the moment it is added, before the save has answered", async () => {
  const p = page({ watched: ["CN"], labels: { CN: "China (CN)" } });
  await p.type("germany");
  p.key("Enter");
  assert.match(p.els.fwCtyChips.innerHTML, /data-code="DE"[^>]*>Germany \(DE\) \u00d7/);      // named from the list, not yet from the server
  await settle(); await settle();
});

test("pressing an option adds it, without taking the focus off the box", async () => {
  const p = page();
  await p.type("france");
  let prevented = false;
  p.els.fwCtyOptions.onmousedown({ preventDefault() { prevented = true; }, target: { closest: () => ({ dataset: { i: "0" } }) } });
  assert.equal(prevented, true);
  await settle(); await settle();
  assert.deepEqual(p.posts, [{ id: "firewalla", countryList: ["FR"] }]);
});

test("Escape closes the list and goes no further, so it doesn't also close what the page is showing; with it closed it does nothing", async () => {
  const p = page();
  await p.type("ger");
  const esc1 = p.key("Escape");
  assert.equal(esc1.stopped, true);
  assert.equal(p.els.fwCtyOptions.hidden, true);
  const esc2 = p.key("Escape");
  assert.equal(esc2.stopped, false);
  p.key("ArrowDown");                                                           // the arrow brings it back
  assert.equal(p.els.fwCtyOptions.hidden, false);
  p.key("Tab");
  assert.equal(p.els.fwCtyOptions.hidden, true);
});

test("nothing matching says so, and Enter then adds nothing", async () => {
  const p = page();
  await p.type("qqqq");
  assert.equal(p.els.fwCtyOptions.hidden, true);
  assert.equal(p.els.fwCtyAddNote.textContent, 'No country matches "qqqq".');
  p.key("Enter");
  await settle();
  assert.deepEqual(p.posts, []);
});

test("a country already watched is not offered again", async () => {
  const p = page({ watched: ["DE"] });
  await p.type("germany");
  assert.equal(p.els.fwCtyOptions.hidden, true);
});

test("pressing a chip's cross takes the country off the list and saves at once, with its name in what it says", async () => {
  const p = page({ watched: ["CN", "RU"], labels: { CN: "China (CN)", RU: "Russia (RU)" } });
  p.els.fwCtyChips.onclick({ target: { closest: () => ({ disabled: false, dataset: { code: "CN" }, getAttribute: () => "Stop watching China (CN)" }) } });
  assert.doesNotMatch(p.els.fwCtyChips.innerHTML, /data-code="CN"/);            // gone from the chips at once
  await settle(); await settle();
  assert.deepEqual(p.posts, [{ id: "firewalla", countryList: ["RU"] }]);
  assert.ok(p.toasts.includes("China (CN) is no longer watched"), p.toasts.join("|"));
});

test("the last country can be taken off, leaving an empty list that says what to do", async () => {
  const p = page({ watched: ["CN"], labels: { CN: "China (CN)" } });
  p.els.fwCtyChips.onclick({ target: { closest: () => ({ disabled: false, dataset: { code: "CN" }, getAttribute: () => "Stop watching China (CN)" }) } });
  await settle(); await settle();
  assert.deepEqual(p.posts, [{ id: "firewalla", countryList: [] }]);
  assert.match(p.els.fwCtyChips.innerHTML, /No countries yet/);
});

test("two quick changes are saved one after the other, and the second carries the first", async () => {
  const p = page({ watched: ["CN"], labels: { CN: "China (CN)" } });
  await p.type("germany"); p.key("Enter");
  await p.type("france"); p.key("Enter");                                       // before the first save has answered
  assert.match(p.els.fwCtyChips.innerHTML, /data-code="DE"[\s\S]*data-code="FR"/);
  for (let i = 0; i < 6; i++) await settle();
  assert.deepEqual(p.posts.map(b => b.countryList), [["CN", "DE"], ["CN", "DE", "FR"]].slice(p.posts.length === 1 ? 1 : 0));
  assert.deepEqual(p.server.countryList, ["CN", "DE", "FR"]);
  assert.ok(p.posts.at(-1).countryList.includes("DE") && p.posts.at(-1).countryList.includes("FR"));
});

test("a save that fails puts the chips back as the server has them", async () => {
  const p = page({ watched: ["CN"], labels: { CN: "China (CN)" }, saves: "fail" });
  await p.type("germany"); p.key("Enter");
  assert.match(p.els.fwCtyChips.innerHTML, /data-code="DE"/);                   // optimistic
  for (let i = 0; i < 6; i++) await settle();
  assert.doesNotMatch(p.els.fwCtyChips.innerHTML, /data-code="DE"/);
  assert.match(p.els.fwCtyChips.innerHTML, /data-code="CN"/);
  assert.ok(p.toasts.includes("Couldn't do that"));
});

test("with ten already watched an eleventh is refused in plain words", async () => {
  const ten = ["CN", "RU", "DE", "FR", "GB", "US", "BR", "IN", "JP"];
  const p = page({ watched: ten });
  await p.type("australia"); p.key("Enter");                                    // the ninth +1 = ten: allowed
  for (let i = 0; i < 6; i++) await settle();
  assert.equal(p.server.countryList.length, 10);
  assert.equal(p.els.fwCtyAdd.disabled, true);
  p.run("fwCtyShown = [{ code: 'IT', text: 'Italy' }]; fwCtyPick(0)");          // a late press that gets round the disabled box
  assert.ok(p.toasts.includes("Watch at most 10 countries."));
  assert.equal(p.posts.length, 1);
});

test("if the list of countries can't be loaded the box still takes a two-letter code, and says so", async () => {
  const p = page({ loadFails: true });
  await p.type("de");
  assert.match(p.els.fwCtyAddNote.textContent, /The country list didn't load, so type a two-letter code, like DE, and press Enter\./);
  assert.deepEqual(shown(p), ["Use the code DE"]);
  p.key("Enter");
  for (let i = 0; i < 6; i++) await settle();
  assert.deepEqual(p.posts, [{ id: "firewalla", countryList: ["DE"] }]);
  assert.ok(p.toasts.includes("DE added"));
});

// ---- the markup and the styles

test("the box is a labelled combobox that controls a labelled listbox, with the chips announced, and the old code box is gone", () => {
  assert.match(html, /<input class="modal-input" id="fwCtyAdd" role="combobox" aria-expanded="false" aria-controls="fwCtyOptions" aria-autocomplete="list" aria-label="Add a country to watch: type its name or code"/);
  assert.match(html, /<ul class="fw-options" id="fwCtyOptions" role="listbox" aria-label="Matching countries" hidden><\/ul>/);
  assert.match(html, /<span class="tag-pick" id="fwCtyChips" aria-live="polite"><\/span>/);
  assert.match(html, /<span class="set-hint" id="fwCtyAddNote" aria-live="polite"><\/span>/);
  assert.match(html, /placeholder="Search countries, like Germany or DE"/);
  assert.doesNotMatch(html, /id="fwCtyList"|id="fwCtySave"|Two-letter codes, separated by commas/);
  assert.doesNotMatch(settings, /\$\("fwCtyList"\)|\$\("fwCtySave"\)/);
  for (const id of new Set([...settings.matchAll(/\$\("(fwCty(?:Add|Options|Chips|AddNote))"\)/g)].map(m => m[1]))) assert.ok(html.includes(`id="${id}"`), `${id} has no element`);
});

test("the options are big enough to press, the active one is marked by more than colour, and the list sits over what is below it", () => {
  const options = css.match(/\.fw-options \{[^}]*\}/)[0];
  assert.match(options, /position: absolute/);
  assert.match(options, /z-index: 30/);
  assert.match(options, /max-height: 320px/);
  assert.match(css, /\.fw-options li \{[^}]*min-height: 44px/);
  assert.match(css, /\.fw-options li\[aria-selected="true"\] \{[^}]*box-shadow: inset 2px 0 0 var\(--focus\)/);
  assert.match(css, /\.fw-combo \{ position: relative; width: 100%; max-width: 420px; \}/);          // wide enough to read its own hint
});
