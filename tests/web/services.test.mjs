// Which devices the Network services card says offer which service. The card's own code is read from the
// dashboard (js/services.js) and run with the page state it reads made settable. Run from the repo root:
//
//   node --test tests/web/*.test.mjs
import { test } from "node:test";
import assert from "node:assert/strict";
import { readFileSync } from "node:fs";
import vm from "node:vm";

function card(hosts, inNetwork = () => true, extra = {}) {
  const esc = x => String(x ?? "").replace(/[&<>"']/g, c => ({ "&": "&amp;", "<": "&lt;", ">": "&gt;", '"': "&quot;", "'": "&#39;" }[c]));
  const fmtDur = ms => { const h = ms / 36e5; return h < 1 ? "<1 min" : h < 24 ? Math.round(h) + " h" : Math.round(h / 24) + " d"; };
  const ctx = vm.createContext({ String, Map, Set, esc, fmtAgo: () => "3 min ago", fmtDur, fetch: async () => ({ ok: false }), URL, Date, Number, ...extra });
  ctx.hosts = hosts; ctx.inNetwork = inNetwork;
  vm.runInContext(readFileSync("BAMF/wwwroot/js/services.js", "utf8") + "\nglobalThis.page = { servicesOnDevices, PORT_SERVICES, MDNS_SERVICES, connectionsHtml, externalIpHtml, ipHistoryHtml, ipHistPanelHtml, toggleIpHist, loadIpHist, set conns(c) { connectionsCache = c; }, set hist(v) { ipHist = v; }, get hist() { return ipHist; } };", ctx);
  vm.runInContext("renderServices = () => {}", ctx);      // the card's own redraw needs the page; the state it keeps is what is looked at
  return ctx.page;
}
const host = (id, more = {}) => ({ id, ip: `10.0.0.${id}`, online: true, openPorts: [], mdnsServices: "", ...more });
// Made here, so they compare as plain arrays.
const summary = list => Array.from(list, s => [s.label, [...s.hosts.keys()].sort((a, b) => a - b)]);

test("open ports and mDNS services are named, and a service is listed once with every device that offers it", () => {
  const page = card([
    host(1, { openPorts: [80, 22] }), host(2, { openPorts: [8080, 443] }),
    host(3, { mdnsServices: "_airplay._tcp,_googlecast._tcp" }), host(4, { mdnsServices: "_airplay._tcp", openPorts: [22] }),
  ]);
  const got = Object.fromEntries(summary(page.servicesOnDevices()));
  assert.deepEqual(got["Web page (HTTP)"], [1, 2]);        // 80 and 8080 are both a web page
  assert.deepEqual(got["Web page (HTTPS)"], [2]);
  assert.deepEqual(got["SSH"], [1, 4]);
  assert.deepEqual(got["AirPlay"], [3, 4]);
  assert.deepEqual(got["Google Cast"], [3]);
});

test("one device offering a service by port and by mDNS is counted once", () => {
  const page = card([host(1, { openPorts: [631], mdnsServices: "_ipp._tcp,_printer._tcp" })]);
  const [printing] = page.servicesOnDevices();
  assert.equal(printing.label, "Printing (IPP)");
  assert.equal(printing.hosts.size, 1);
  assert.deepEqual([...printing.how].sort(), ["mDNS", "open port"]);
});

test("ports and mDNS types it has no name for are left out", () => {
  const page = card([host(1, { openPorts: [12345, 9999], mdnsServices: "_device-info._tcp,_unknown._udp" })]);
  assert.deepEqual(summary(page.servicesOnDevices()), []);
});

test("devices that are ignored, forgotten, on another site or off the chosen network aren't listed", () => {
  const page = card([
    host(1, { openPorts: [22] }), host(2, { openPorts: [22], ignored: true }), host(3, { openPorts: [22], forgotten: true }),
    host(4, { openPorts: [22], remote: "Cabin" }), host(5, { openPorts: [22] }),
  ], h => h.id !== 5);
  assert.deepEqual(summary(page.servicesOnDevices()), [["SSH", [1]]]);
});

test("the services with the most devices come first, then by name", () => {
  const page = card([
    host(1, { openPorts: [22, 445] }), host(2, { openPorts: [22, 445] }), host(3, { openPorts: [22] }), host(4, { openPorts: [21] }),
  ]);
  assert.deepEqual(Array.from(page.servicesOnDevices(), s => s.label), ["SSH", "File sharing (SMB)", "FTP"]);
});

test("every name in the card's tables reads as a name, and each port is one the port scan checks", () => {
  const page = card([]);
  for (const label of [...Object.values(page.PORT_SERVICES), ...Object.values(page.MDNS_SERVICES)]) assert.ok(label.length > 1 && !label.includes("_"), `"${label}" should read as a name, not a service type`);
  const scanned = [80, 443, 22, 21, 23, 445, 139, 3389, 5900, 8080, 8443, 53, 548, 631, 9100, 32400, 1883, 5000,
    554, 7000, 8009, 1400, 8123, 1880, 8096, 8200, 2049, 3306, 5432, 6379, 27017, 8883, 1194, 8291];   // PortChecker's common set
  for (const p of Object.keys(page.PORT_SERVICES)) assert.ok(scanned.includes(Number(p)), `port ${p} isn't one the scan checks`);
});

const conn = (id, group, name, state, detail = "", section = "system", at = null) => ({ id, group, name, state, detail, section, at });

test("connections show what's on, in the order of their groups, with how long ago and a link to its settings", () => {
  const page = card([]);
  page.conns = { items: [
    conn("backup", "Sends to", "Nightly backup", "ok", "nightly-1.db (1 MB)", "system", "2026-10-01T03:00:00Z"),
    conn("router", "Reads from", "UniFi controller at 10.0.0.1", "error", "It refused the password", "network"),
  ] };
  const html = page.connectionsHtml();
  assert.ok(html.indexOf("Reads from") < html.indexOf("Sends to"));
  assert.match(html, /href="#settings\/network"[^>]*>UniFi controller at 10.0.0.1/);
  assert.match(html, /It refused the password/);
  assert.match(html, /3 min ago/);
  assert.match(html, /wan-dot down/);          // an error shows red
  assert.match(html, /wan-dot up/);            // working shows green
});

test("what isn't set up is one quiet line, not a row each, with a link to where to set it up", () => {
  const page = card([]);
  page.conns = { items: [conn("mqtt", "Sends to", "MQTT (Home Assistant)", "off", "Publishes sensors.", "system"), conn("webhook", "Sends to", "Alert webhook (Discord, Slack, ntfy and others)", "off", "", "alerts")] };
  const html = page.connectionsHtml();
  assert.match(html, /Not set up:/);
  assert.match(html, /href="#settings\/system"[^>]*>MQTT</);                  // the bracketed part of the name is dropped
  assert.match(html, /href="#settings\/alerts"[^>]*>Alert webhook</);
  assert.doesNotMatch(html, /svc-conn/);
});

test("nothing is drawn before the connections have arrived", () => {
  assert.equal(card([]).connectionsHtml(), "");
});

test("a name or detail with markup in it can't inject any", () => {
  const page = card([]);
  page.conns = { items: [conn("x", "Reads from", "<img src=x onerror=alert(1)>", "ok", "<script>no</script>")] };
  const html = page.connectionsHtml();
  assert.doesNotMatch(html, /<img|<script/);
});

test("with no address known, the card offers to look it up and says where else it's learned", () => {
  const html = card([]).externalIpHtml(null);
  assert.match(html, /id="svcLookup"[^>]*>Look it up</);
  assert.match(html, /Not known yet/);
  assert.doesNotMatch(html, /svcCopy/);
});

test("with one known, it shows the address, where it was learned and how long it has been that, with Copy and Check now", () => {
  const html = card([]).externalIpHtml({ ip: "203.0.113.9", source: "speedtest", at: "x", since: "y", previous: null, changedAt: null });
  assert.match(html, /203\.0\.113\.9/);
  assert.match(html, /from the speed test, 3 min ago/);
  assert.match(html, /The same address since 3 min ago/);
  assert.match(html, /id="svcCopy"/);
  assert.match(html, /id="svcLookup"[^>]*>Check now</);
});

test("each way of learning the address has its own words, and a change names the old one", () => {
  const page = card([]);
  const said = source => page.externalIpHtml({ ip: "198.51.100.2", source, at: "x", since: "y", previous: null, changedAt: null });
  assert.match(said("greynoise"), /from the GreyNoise check/);
  assert.match(said("lookup"), /from a lookup/);
  const changed = page.externalIpHtml({ ip: "198.51.100.2", source: "lookup", at: "x", since: "y", previous: "203.0.113.9", changedAt: "z" });
  assert.match(changed, /Changed 3 min ago; it was 203\.0\.113\.9/);
});


// ---- every address this network has had ----

const histData = (over = {}) => ({
  trackedSince: "2026-03-01T10:00:00Z", now: "2026-12-27T10:00:00Z", changes: { d30: 1, d90: 2, d180: 3, d365: 4 }, ...over,
  rows: over.rows ?? [
    { ip: "203.0.113.9", firstSeen: "2026-12-01T10:00:00Z", lastSeen: "2026-12-27T09:00:00Z", observedHours: 623, inUseHours: 624, current: true },
    { ip: "198.51.100.<b>7</b>", firstSeen: "2026-03-01T10:00:00Z", lastSeen: "2026-11-30T10:00:00Z", observedHours: 6000, inUseHours: 6048, current: false },
  ],
});

test("the address on the card is a button that opens the history, and says what pressing it does", () => {
  const page = card([]);
  const x = { ip: "203.0.113.9", source: "speedtest", at: "x", since: "y", previous: null, changedAt: null };
  const closed = page.externalIpHtml(x);
  assert.match(closed, /<button type="button" class="svc-ip svc-ip-btn mono" id="svcIp" aria-expanded="false" title="Show every address this network has had">203\.0\.113\.9<\/button>/);
  assert.doesNotMatch(closed, /svcIpHist/);
  page.hist = { state: "ok", data: histData() };
  const open = page.externalIpHtml(x);
  assert.match(open, /id="svcIp" aria-expanded="true" title="Hide every address/);
  assert.match(open, /id="svcIpHist"/);
});

test("the history shows each address with first and last seen and BOTH durations, the current one marked, and the counts for 30, 90, 180 and 365 days", () => {
  const html = card([]).ipHistoryHtml(histData());
  assert.match(html, /<b>1<\/b> change in 30 days/);
  assert.match(html, /<b>2<\/b> changes in 90 days/);
  assert.match(html, /<b>3<\/b> changes in 180 days/);
  assert.match(html, /<b>4<\/b> changes in 365 days/);
  assert.match(html, /<span class="iph-cur">current<\/span>/);
  assert.equal((html.match(/class="iph-row"/g) || []).length, 2);
  assert.match(html, /Observed for 26 d<\/b> · <b>in use for 26 d so far<\/b>/, "the current one says so far");
  assert.match(html, /Observed for 250 d<\/b> · <b>in use for 252 d<\/b>/);
  assert.match(html, /First seen [^<]+ · last seen [^<]+/);
  assert.match(html, /<a class="blk-csv" href="\/api\/externalip\/history\/export" download/);
  assert.match(html, /BAMF has recorded this since [^<]+; changes before then can't be counted\./);
  assert.match(html, /role="region" aria-label="Every public address, newest first"/);
  assert.doesNotMatch(html, /<b>7<\/b>/, "an address is text, never markup");
  assert.match(html, /&lt;b&gt;7&lt;\/b&gt;/);
});

test("with nothing recorded the history says so, and a single change is not plural", () => {
  const page = card([]);
  assert.match(page.ipHistoryHtml(histData({ rows: [] })), /No address has been recorded yet/);
  assert.match(page.ipHistoryHtml(histData({ changes: { d30: 0, d90: 0, d180: 0, d365: 0 } })), /<b>0<\/b> changes in 30 days/);
});

test("pressing the address loads the history under it, shows loading and failure, and a second press closes it", async () => {
  const asked = [];
  const page = card([], () => true, { fetch: url => { asked.push(url); return Promise.resolve({ ok: true, json: async () => histData() }); } });
  page.toggleIpHist();
  assert.equal(page.hist.state, "loading");
  assert.match(page.ipHistPanelHtml(), /Loading the history/);
  await new Promise(r => setTimeout(r, 0));
  assert.deepEqual(asked, ["/api/externalip/history"]);
  assert.equal(page.hist.state, "ok");
  assert.match(page.ipHistPanelHtml(), /203\.0\.113\.9/);
  page.toggleIpHist();
  assert.equal(page.hist, null);
  assert.equal(page.ipHistPanelHtml(), "");

  const bad = card([], () => true, { fetch: () => Promise.reject(new Error("offline")) });
  bad.toggleIpHist();
  await new Promise(r => setTimeout(r, 0));
  assert.match(bad.ipHistPanelHtml(), /role="alert">Couldn't load the history: BAMF didn't answer\. <button[^>]*id="svcIpHistRetry"/);
});

test("a device chip with a very long name shortens instead of widening the page, and its tooltip has the whole name", () => {
  // Names like "amzn.dmgr:B9218205B42D4529C8AB6D86C0505EC3:xnVDMM+4u1:863999" have no spaces to wrap at, and made the Activity page scroll sideways on a phone.
  const css = readFileSync("BAMF/wwwroot/css/dashboard.css", "utf8");
  const rule = css.match(/\.svc-chip \{([^}]*)\}/)[1];
  for (const want of ["max-width: 100%", "overflow: hidden", "text-overflow: ellipsis", "white-space: nowrap"]) assert.ok(rule.includes(want), `.svc-chip needs ${want}`);
  const js = readFileSync("BAMF/wwwroot/js/services.js", "utf8");
  assert.ok(js.includes('title="${esc(dispName(h) + " \u00b7 " + h.ip)}"'), "the chip's tooltip is its name, then its address");
});
