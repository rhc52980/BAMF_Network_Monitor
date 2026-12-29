// Destination watchlists on the dashboard: the script's elements are all in the page, it is loaded and called, the warning it shows is right,
// and the card keeps its small-screen rules. Read from the dashboard's own files (js/watchlists.js, index.html, css/dashboard.css).
// Run from the repo root:
//
//   node --test tests/web/*.test.mjs
import { test } from "node:test";
import assert from "node:assert/strict";
import { readFileSync } from "node:fs";
import vm from "node:vm";

const js = readFileSync("BAMF/wwwroot/js/watchlists.js", "utf8");
const html = readFileSync("BAMF/wwwroot/index.html", "utf8");
const css = readFileSync("BAMF/wwwroot/css/dashboard.css", "utf8");

function take(start) {
  const i = js.indexOf(start);
  assert.notEqual(i, -1, `no "${start}" in js/watchlists.js`);
  let depth = 0;
  for (let j = js.indexOf("{", i); j < js.length; j++) {
    if (js[j] === "{") depth++;
    else if (js[j] === "}" && --depth === 0) return js.slice(i, j + 1);
  }
  throw new Error(`"${start}" never closes`);
}

test("every element the script looks for is in the page, and nothing in the page is named twice", () => {
  const ids = new Set([...js.matchAll(/\$\("([A-Za-z0-9]+)"\)/g)].map(m => m[1]));
  assert.ok(ids.size > 20);
  for (const id of ids) assert.equal([...html.matchAll(new RegExp(`id="${id}"`, "g"))].length, 1, `#${id} should be in index.html exactly once`);
});

test("the script is loaded after the service watch's, and the card and the switch load it", () => {
  assert.ok(html.indexOf('src="js/watchlists.js"') > html.indexOf('src="js/servicewatch.js"'));
  assert.match(readFileSync("BAMF/wwwroot/js/devices.js", "utf8"), /loadWatchlists\(\);/);
  assert.match(readFileSync("BAMF/wwwroot/js/settings.js", "utf8"), /loadWatchlists\(\);/);
});

test("a name is never read as a connection: the page says a catch is a lookup", () => {
  assert.match(js, /A catch is a lookup: the device asked for the name, not that it connected/);
  assert.match(html, /A match is a lookup, not a connection/);
  assert.match(html, /aren't supported yet/);
});

test("the warning says what to do when the log isn't set, and passes on what BAMF found when it can't be read", () => {
  const ctx = vm.createContext({});
  vm.runInContext(take("function wlLogProblem"), ctx);
  const f = d => vm.runInContext("wlLogProblem", ctx)(d);
  const on = (log, lists = [{ on: true }], enabled = true) => ({ enabled, lists, log });
  assert.equal(f(on({ set: true, error: null }, [{ on: true }], false)), "");                    // off: nothing to warn about
  assert.equal(f(on({ set: false }, [{ on: false }])), "");                                     // every list off: nothing is being read
  assert.equal(f(on({ set: true, error: null })), "");
  assert.match(f(on({ set: false })), /doesn't know where your router's DNS log is.*Settings → Scanning/);
  assert.equal(f(on({ set: true, error: "There is no file at /dns-log/dns.log." })), "There is no file at /dns-log/dns.log.");
});

test("counts read as a person would say them", () => {
  const ctx = vm.createContext({});
  vm.runInContext(`${take("function wlCount")}\n${take("function wlHours")}`, ctx);
  assert.equal(vm.runInContext("wlCount(1, 'list', 'lists')", ctx), "1 list");
  assert.equal(vm.runInContext("wlCount(3, 'list', 'lists')", ctx), "3 lists");
  assert.equal(vm.runInContext("wlHours(1)", ctx), "hour");
  assert.equal(vm.runInContext("wlHours(24)", ctx), "hours");
});

test("the card wraps long names and never widens the page, and the form fields have names", () => {
  assert.match(css, /\.wl-row \.svw-name \{[^}]*white-space: normal; overflow-wrap: anywhere/);
  assert.match(css, /\.wl-hit \{[^}]*flex-direction: column/);
  assert.match(css, /\.wl-devs \{[^}]*max-height: 200px; overflow: auto/);
  for (const id of ["wlName", "wlSomeFilter", "wlExceptFilter", "wlCooldown"]) assert.match(html, new RegExp(`id="${id}"[^>]*aria-label="`), id);
  assert.match(html, /<textarea[^>]*id="wlPatterns"[^>]*aria-describedby="wlPatHelp"/);
});

test("the delete button names the list it deletes, and so does the question", () => {
  assert.match(js, /aria-label="Delete \$\{esc\(l\.name\)\}"/);
  assert.match(js, /confirm\(`Delete the list "\$\{l\.name\}"\? Its history goes too\.`\)/);
});
