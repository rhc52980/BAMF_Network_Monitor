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

test("a name is never read as a connection: the page says a lookup is not a connection", () => {
  assert.match(js, /A lookup means the device asked for the name, not that it connected/);
  assert.match(html, /A lookup is not a connection/);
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

test("a missing ssl.log is only a problem for a list that wants connections", () => {
  const ctx = vm.createContext({});
  vm.runInContext(take("function wlLogProblem"), ctx);
  const f = d => vm.runInContext("wlLogProblem", ctx)(d);
  const log = { set: true, error: null, connectionsError: "There is no ssl.log beside the DNS log." };
  assert.equal(f({ enabled: true, lists: [{ on: true, alert: "lookups" }], log }), "");
  assert.equal(f({ enabled: true, lists: [{ on: false, alert: "both" }], log }), "");
  assert.match(f({ enabled: true, lists: [{ on: true, alert: "both" }], log }), /no ssl\.log beside/);
  assert.match(f({ enabled: true, lists: [{ on: true, alert: "connections" }], log: { ...log, error: "No dns.log." } }), /No dns\.log\. There is no ssl\.log/);
});

test("each row of the history says in words what it was, and says why there was no alert", () => {
  const ctx = vm.createContext({ esc: s => String(s) });
  vm.runInContext(`${take("const wlKindText")}\n${take("function wlHitWhat")}\n${take("function wlHitNote")}`, ctx);
  const what = k => vm.runInContext("wlHitWhat", ctx)({ kind: k, device: "Garage", domain: "x.example.com" });
  assert.match(what("lookup"), /Garage<\/b> looked up/);
  assert.match(what("connected"), /Garage<\/b> connected to/);
  assert.match(what("incomplete"), /started a connection to .*didn't complete/);
  assert.match(what("sinkholed"), /answered 0\.0\.0\.0/);
  assert.match(what(undefined), /looked up/);                      // a row from before connections existed
  const note = (k, alerted) => vm.runInContext("wlHitNote", ctx)({ kind: k, alerted });
  assert.equal(note("connected", true), "");
  assert.match(note("connected", false), /snoozed/);
  assert.match(note("sinkholed", false), /history only/);
  assert.match(note("incomplete", false), /history only/);
  assert.deepEqual(Object.keys(vm.runInContext("wlKindText", ctx)), ["lookup", "connected", "incomplete", "sinkholed"]);
});

test("the editor offers lookups, connections or both, with a label and help, and saves the choice", () => {
  assert.match(html, /<select[^>]*id="wlAlert"[^>]*aria-describedby="wlAlertHelp"/);
  for (const v of ["lookups", "connections", "both"]) assert.match(html, new RegExp(`<option value="${v}"`));
  assert.match(html, /<label>Tell me about\s*<select/);
  assert.match(js, /alert: \$\("wlAlert"\)\.value/);
  assert.match(js, /\$\("wlAlert"\)\.value = l \? l\.alert \|\| "lookups" : "lookups"/);          // a list from before connections existed opens as lookups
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

test("each log's newest entry is shown with its age, and one quiet for over an hour is marked", () => {
  const ctx = vm.createContext({ fmtAgo: iso => "ago:" + iso.slice(11, 16), Date });
  vm.runInContext(`${take("function wlLogTimes").replace(/^/, "const wlQuietAfter = 3600 * 1000;\n")}`, ctx);
  const now = Date.parse("2026-12-30T12:00:00Z");
  const f = d => JSON.parse(JSON.stringify(vm.runInContext("wlLogTimes", ctx)(d, now)));
  const log = { set: true, error: null, connectionsError: null, newestDns: "2026-12-30T11:58:00Z", newestSsl: "2026-12-30T10:00:00Z" };
  const on = (alert, l = log, enabled = true, listOn = true) => ({ enabled, lists: [{ on: listOn, alert }], log: l });
  assert.deepEqual(f(on("both")), [{ text: "DNS log ago:11:58", quiet: false }, { text: "SSL log ago:10:00", quiet: true }]);
  assert.deepEqual(f(on("connections")).length, 2);
  assert.deepEqual(f(on("lookups")), [{ text: "DNS log ago:11:58", quiet: false }]);            // no list wants connections
  assert.deepEqual(f(on("both", log, false)), []);                                              // switched off
  assert.deepEqual(f(on("both", log, true, false)), []);                                        // every list off
  assert.deepEqual(f(on("both", { ...log, set: false })), []);
  assert.deepEqual(f(on("both", { ...log, error: "No dns.log." })).map(p => p.text), ["SSL log ago:10:00"]);   // the warning says it
  assert.deepEqual(f(on("both", { ...log, connectionsError: "No ssl.log." })).map(p => p.text), ["DNS log ago:11:58"]);
  assert.deepEqual(f(on("lookups", { ...log, newestDns: null })), [{ text: "DNS log: no entry read yet", quiet: false }]);
});

test("the history offers the CSV only when there is something in it, and a quiet log is said in words", () => {
  assert.match(html, /<div class="wl-export" id="wlExport" hidden><a class="blk-csv" href="\/api\/watchlists\/hits\.csv" download/);
  assert.match(js, /\$\("wlExport"\)\.hidden = !hits\.length/);
  assert.match(js, /nothing new for over an hour: check the router is still logging/);
  assert.match(css, /\.wl-times\[hidden\], \.wl-export\[hidden\] \{ display: none; \}/);
  assert.match(css, /pointer: coarse\) \{ \.wl-export \.blk-csv \{ min-height: 44px; \} \}/);
});

test("a connection's row says where it went, and leaves out what the log didn't say", () => {
  const ctx = vm.createContext({});
  vm.runInContext(take("function wlHitTo"), ctx);
  const to = h => vm.runInContext("wlHitTo", ctx)(h);
  assert.equal(to({ destIp: "203.0.113.11", destPort: 443, tls: "TLS 1.3" }), "To 203.0.113.11 · port 443 · TLS 1.3");
  assert.equal(to({ destIp: "2001:db8::11", destPort: 8443, tls: "" }), "To 2001:db8::11 · port 8443");
  assert.equal(to({ destIp: "", destPort: null, tls: "TLS 1.2" }), "TLS 1.2");
  assert.equal(to({ destIp: "", destPort: null, tls: "" }), "");                                  // a lookup, or a catch from before
  assert.equal(to({}), "");
  assert.match(js, /\(to \? `<span class="wl-to">\$\{esc\(to\)\}<\/span>` : ""\)/);             // escaped, and no empty line
  assert.match(css, /\.wl-what, \.wl-list, \.wl-to \{ overflow-wrap: anywhere; \}/);                // a long IPv6 address wraps on a phone
});
