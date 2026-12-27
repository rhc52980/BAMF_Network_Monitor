// The DNS filter reader's page: the Activity card (totals, each device, the names blocked most) and the settings boxes, which change with the
// filter chosen: NextDNS has a profile ID and a key where the others have an address. The real code from js/activity.js and js/settings.js,
// run on stand-in elements.
// Run from the repo root:
//
//   node --test tests/web/*.test.mjs
import { test } from "node:test";
import assert from "node:assert/strict";
import { readFileSync } from "node:fs";
import vm from "node:vm";

const activity = readFileSync("BAMF/wwwroot/js/activity.js", "utf8");
const settings = readFileSync("BAMF/wwwroot/js/settings.js", "utf8");
const html = readFileSync("BAMF/wwwroot/index.html", "utf8");
const esc = s => String(s).replace(/[&<>"']/g, c => ({ "&": "&amp;", "<": "&lt;", ">": "&gt;", '"': "&quot;", "'": "&#39;" }[c]));

const cardCode = activity.slice(activity.indexOf("function renderDnsFilterCard"), activity.indexOf("// ---- Devices that skip your DNS"));
const formCode = settings.slice(settings.indexOf("function dnsFilterName"), settings.indexOf("async function postDnsFilter"));

function page(d, kind, extra = {}) {
  const els = new Proxy({}, { get(t, id) { return t[id] ??= { id, value: "", hidden: false, textContent: "", innerHTML: "", placeholder: "", attrs: {}, title: "", checked: false,
    setAttribute(k, v) { this.attrs[k] = String(v); }, querySelectorAll: () => [] }; } });
  const ctx = vm.createContext({ $: id => els[id], esc, fmtAgo: () => "just now", setToggleState() {}, jumpToHost() {}, document: { activeElement: null }, dnsFilterCache: d, URLSearchParams, ...extra });
  vm.runInContext(cardCode + formCode, ctx);
  if (kind) els.setDnsFilterKind.value = kind;
  return { els, ctx };
}

const nextdns = {
  enabled: true, configured: true, provider: "nextdns", url: "", profile: "c2ke6y", user: "", hasSecret: true, insecure: false,
  last: { at: "2026-12-22T10:00:00Z", provider: "nextdns", total: 2125, blocked: 246, percent: 11.6, error: null,
    clients: [{ ip: "192.168.2.40", name: "living-room-tv", hostId: 7, queries: 900, blocked: 2 }, { ip: "", name: "Kitchen tablet", hostId: null, queries: 614, blocked: 1 }],
    domains: [{ domain: "ads.example.com", reason: "Denylist", count: 2 }, { domain: "odd.example.org", reason: "", count: 1 }] },
};

const draw = (p, code) => vm.runInContext(code, p.ctx);

test("the card says NextDNS, shows each device, leaves out an address a device never had, and lists the names blocked most", () => {
  const p = page(nextdns);
  draw(p, "renderDnsFilterCard()");
  assert.equal(p.els.dnsFilterCard.hidden, false);
  assert.match(p.els.dnsFilterSub.textContent, /^NextDNS: 2,125 lookups in the last day, 246 blocked \(11\.6%\)/);
  const body = p.els.dnsFilterBody.innerHTML;
  assert.match(body, /living-room-tv<small> 192\.168\.2\.40<\/small>/);
  assert.match(body, /Kitchen tablet<\/span>/);                       // no address: no empty <small>
  assert.doesNotMatch(body, /Kitchen tablet<small>/);
  assert.match(body, /Blocked most \(of the newest 1,000 blocked lookups\):/);   // the names come from a sample, and say so
  assert.doesNotMatch(body, /newest 1,000 blocked lookups, so on a busy day/);   // the device counts are exact, so no note
  assert.match(body, /ads\.example\.com<small> Denylist<\/small><\/span><span>2 blocked/);
  assert.match(body, /odd\.example\.org<\/span><span>1 blocked/);    // no reason given, none shown
});

test("a filter that gave no blocked names has no 'Blocked most' list, and an older saved read still draws", () => {
  const old = structuredClone(nextdns); old.provider = "pihole"; old.last.provider = "pihole"; delete old.last.domains;
  const p = page(old);
  draw(p, "renderDnsFilterCard()");
  assert.match(p.els.dnsFilterSub.textContent, /^Pi-hole:/);
  assert.doesNotMatch(p.els.dnsFilterBody.innerHTML, /Blocked most/);
});

test("a card whose per-device blocks were counted from a sample says they add up to less than the total", () => {
  const sampled = structuredClone(nextdns); sampled.last.approximate = true;
  const p = page(sampled);
  draw(p, "renderDnsFilterCard()");
  assert.match(p.els.dnsFilterBody.innerHTML, /Each device's blocked count is from the newest 1,000 blocked lookups, so on a busy day they add up to less than the 246 blocked in all\./);
  // Pi-hole's names are its own exact totals, so there is no sample note on that list.
  const pihole = structuredClone(sampled); pihole.provider = "pihole";
  const q = page(pihole);
  draw(q, "renderDnsFilterCard()");
  assert.match(q.els.dnsFilterBody.innerHTML, /Blocked most:/);
});

test("the card is hidden when the reader is off, and says it is waiting before the first read", () => {
  const off = page({ ...nextdns, enabled: false });
  draw(off, "renderDnsFilterCard()");
  assert.equal(off.els.dnsFilterCard.hidden, true);
  const first = page({ ...nextdns, last: null });
  draw(first, "renderDnsFilterCard()");
  assert.equal(first.els.dnsFilterSub.textContent, "Waiting for the first read from NextDNS.");
});

test("choosing NextDNS swaps the address for a profile ID, hides the self-signed switch and the user name, and asks for an API key", () => {
  const p = page(nextdns, "nextdns");
  draw(p, "renderDnsFilterFields(dnsFilterCache)");
  assert.equal(p.els.setDnsFilterUrl.hidden, true);
  assert.equal(p.els.setDnsFilterProfile.hidden, false);
  assert.equal(p.els.setDnsFilterUser.hidden, true);
  assert.equal(p.els.setDnsFilterInsecureBox.hidden, true);
  assert.equal(p.els.setDnsFilterSecret.placeholder, "saved (type to replace)");
  assert.equal(p.els.setDnsFilterSecret.attrs["aria-label"], "NextDNS API key");

  const fresh = page({ ...nextdns, hasSecret: false }, "nextdns");
  draw(fresh, "renderDnsFilterFields(dnsFilterCache)");
  assert.equal(fresh.els.setDnsFilterSecret.placeholder, "API key");
});

test("choosing Pi-hole or AdGuard Home brings the address back, and a saved NextDNS key is not claimed for them", () => {
  for (const kind of ["pihole", "adguard"]) {
    const p = page(nextdns, kind);
    draw(p, "renderDnsFilterFields(dnsFilterCache)");
    assert.equal(p.els.setDnsFilterUrl.hidden, false);
    assert.equal(p.els.setDnsFilterProfile.hidden, true);
    assert.equal(p.els.setDnsFilterInsecureBox.hidden, false);
    assert.equal(p.els.setDnsFilterUser.hidden, kind !== "adguard");
    assert.equal(p.els.setDnsFilterSecret.placeholder, "password");      // the saved key belongs to NextDNS
  }
});

test("the settings status names the profile for NextDNS and the address for the others", () => {
  const p = page(nextdns, "nextdns");
  draw(p, "renderDnsFilter()");
  assert.match(p.els.setDnsFilterStatus.textContent, /^On\. NextDNS profile c2ke6y: 2,125 lookups/);
  const none = page({ ...nextdns, configured: false, enabled: false, last: null, profile: "" }, "nextdns");
  draw(none, "renderDnsFilter()");
  assert.equal(none.els.setDnsFilterStatus.textContent, "Off. No profile ID saved.");
  assert.equal(none.els.setDnsFilterRun.hidden, true);
});

test("the settings page offers NextDNS, with a profile ID box and a note that its key is not read-only", () => {
  assert.match(html, /<option value="nextdns">NextDNS<\/option>/);
  assert.match(html, /id="setDnsFilterProfile"[^>]*aria-label="NextDNS profile ID"/);
  assert.match(html, /not read-only/);
});

// ---- the router's own DNS log: the devices behind a router that forwards every lookup to NextDNS ----

const behindRouter = {
  ...nextdns,
  clientLog: { on: true, path: "/dns-log/current/dns.log", gateway: "firewalla", error: null, lines: 13399 },
  last: { ...nextdns.last, clients: [
    { ip: "", name: "firewalla", hostId: null, queries: 9000, blocked: 5, mac: "", viaLog: false },
    { ip: "", name: "android", hostId: null, queries: 3000, blocked: 3, mac: "", viaLog: false },
    { ip: "192.168.2.50", name: "kitchen-tablet", hostId: 7, queries: 0, blocked: 3, mac: "AA:00:00:00:00:01", viaLog: true },
    { ip: "192.168.2.51", name: "AA:00:00:00:00:02", hostId: null, queries: 0, blocked: 1, mac: "AA:00:00:00:00:02", viaLog: true },
  ], log: { gateway: "firewalla", attributed: 4, several: 1, notFound: 2, before: 3, capped: false, since: "2026-12-23T08:00:00Z", error: null } },
};

test("the devices behind the router are listed apart from the ones NextDNS names, with what they were blocked, and the rest is accounted for", () => {
  const p = page(behindRouter);
  draw(p, "renderDnsFilterCard()");
  const body = p.els.dnsFilterBody.innerHTML;
  const main = body.slice(0, body.indexOf("Behind firewalla"));
  assert.match(main, /firewalla<\/span>/);
  assert.match(main, /android<\/span>/);
  assert.doesNotMatch(main, /kitchen-tablet/, "a device from the log is not mixed in with the ones NextDNS names");
  assert.match(body, /Behind firewalla, by your router's DNS log \(4 of 10 blocked lookups matched to the device that asked\):/);
  assert.match(body, /data-host="7"[^>]*><span>kitchen-tablet<small> AA:00:00:00:00:01<\/small><\/span><button [^>]*data-mac="AA:00:00:00:00:01" data-ip="192\.168\.2\.50" aria-expanded="false"[^>]*>3 blocked/);
  assert.match(body, /<span>AA:00:00:00:00:02<small> 192\.168\.2\.51<\/small><\/span><button [^>]*>1 blocked/);    // a device BAMF has not met is its MAC, with its address beside it, not its MAC twice
  assert.match(body, /The rest stay with firewalla: 1 was asked for by more than one device at that moment, so which one is not known; 2 aren't in the log; 3 are older than the log, which begins just now\./);
  const one = structuredClone(behindRouter); Object.assign(one.last.log, { several: 2, notFound: 1, before: 1 });
  const q = page(one);
  draw(q, "renderDnsFilterCard()");
  assert.match(q.els.dnsFilterBody.innerHTML, /2 were asked for .*; 1 isn't in the log; 1 is older than the log/);     // one and many read right
  assert.doesNotMatch(body, /at most|up to 10,000/);
  assert.doesNotMatch(body, /<span>0 lookups/, "a device from the log has no lookup count to show");
});

test("the parts that are empty are left out of the note, and a day with more blocks than BAMF reads says so", () => {
  const clean = structuredClone(behindRouter); Object.assign(clean.last.log, { several: 0, notFound: 0, before: 0, since: null });
  const p = page(clean);
  draw(p, "renderDnsFilterCard()");
  assert.doesNotMatch(p.els.dnsFilterBody.innerHTML, /The rest stay with/);
  const big = structuredClone(behindRouter); big.last.log.capped = true;
  const q = page(big);
  draw(q, "renderDnsFilterCard()");
  assert.match(q.els.dnsFilterBody.innerHTML, /\(4 of 10\+ blocked lookups/);
  assert.match(q.els.dnsFilterBody.innerHTML, /BAMF reads up to 10,000 of a day's blocked lookups, and there were more: the extra stay with firewalla\./);
});

test("when the router's log can't be used the card says why and is otherwise exactly as it was", () => {
  const bad = structuredClone(behindRouter);
  bad.last.clients = bad.last.clients.filter(c => !c.viaLog);
  bad.last.log = { gateway: "firewalla", attributed: 0, several: 0, notFound: 0, before: 0, capped: false, since: null, error: "There is no file at /dns-log/current/dns.log. In Docker, check the mount." };
  const p = page(bad);
  draw(p, "renderDnsFilterCard()");
  const body = p.els.dnsFilterBody.innerHTML;
  assert.match(body, /The router's DNS log couldn't be used: There is no file at \/dns-log\/current\/dns\.log/);
  assert.doesNotMatch(body, /Behind firewalla/);
  assert.match(body, /firewalla<\/span><span>9,000 lookups/);
  assert.match(body, /Blocked most/);
});

test("with the log off the card has no section for it, and nothing a device or the router is called can add markup", () => {
  const p = page(nextdns);
  draw(p, "renderDnsFilterCard()");
  assert.doesNotMatch(p.els.dnsFilterBody.innerHTML, /Behind|DNS log/);

  const evil = structuredClone(behindRouter);
  evil.last.clients[2].name = "<img src=x onerror=alert(1)>";
  evil.last.clients[2].mac = '"><script>';
  evil.last.log.gateway = "<b>gw</b>";
  const q = page(evil);
  draw(q, "renderDnsFilterCard()");
  assert.doesNotMatch(q.els.dnsFilterBody.innerHTML, /<img|<script|<b>gw/);
  assert.match(q.els.dnsFilterBody.innerHTML, /&lt;img src=x/);
});

test("the router's log settings are only offered with NextDNS, and say what is saved, what is being read and what is wrong", () => {
  const pihole = page({ ...behindRouter, provider: "pihole" });
  draw(pihole, "renderDnsFilter()");
  assert.equal(pihole.els.setClientLogRow.hidden, true);
  assert.equal(pihole.els.setClientLogFieldsRow.hidden, true);

  const on = page(behindRouter);
  draw(on, "renderDnsFilter()");
  assert.equal(on.els.setClientLogRow.hidden, false);
  assert.equal(on.els.setClientLogFieldsRow.hidden, false);
  assert.match(on.els.setClientLogStatus.textContent, /^On\. 4 of the last day's blocked lookups matched to the device that asked; 13,399 lookups read from the log\.$/);
  assert.equal(on.els.setClientLogPath.value, "/dns-log/current/dns.log");
  assert.equal(on.els.setClientLogGateway.value, "firewalla");
  assert.equal(on.els.setClientLogGatewayList.innerHTML, '<option value="firewalla"></option><option value="android"></option>');   // the router is picked from NextDNS's own list, not from the log's devices

  const off = page({ ...behindRouter, clientLog: { on: false, path: "/dns-log/current/dns.log", gateway: "", error: null, lines: 0 } });
  draw(off, "renderDnsFilter()");
  assert.equal(off.els.setClientLogStatus.textContent, "Off. Saved: /dns-log/current/dns.log.");
  const none = page({ ...behindRouter, clientLog: { on: false, path: "", gateway: "", error: null, lines: 0 } });
  draw(none, "renderDnsFilter()");
  assert.equal(none.els.setClientLogStatus.textContent, "Off. No log file saved.");

  const broken = structuredClone(behindRouter); broken.last.log = { gateway: "firewalla", attributed: 0, several: 0, notFound: 0, before: 0, capped: false, since: null, error: "BAMF isn't allowed to read /dns-log/current/dns.log." };
  const b = page(broken);
  draw(b, "renderDnsFilter()");
  assert.equal(b.els.setClientLogStatus.textContent, "On, but it can't be used: BAMF isn't allowed to read /dns-log/current/dns.log.");
  const older = page({ ...behindRouter, last: { ...behindRouter.last, log: undefined } });     // a read saved by an older version has no log part
  draw(older, "renderDnsFilter()");
  assert.equal(older.els.setClientLogStatus.textContent, "On, not read yet.");
});

test("a box someone is typing in is not overwritten when the page redraws, and a device name from NextDNS that could add markup is escaped in the list", () => {
  const p = page(behindRouter);
  p.ctx.document = { activeElement: p.els.setClientLogPath };
  p.els.setClientLogPath.value = "/typed/half";
  draw(p, "renderDnsFilter()");
  assert.equal(p.els.setClientLogPath.value, "/typed/half");
  const evil = structuredClone(behindRouter); evil.last.clients[1].name = '"><b>';
  const q = page(evil);
  draw(q, "renderDnsFilter()");
  assert.doesNotMatch(q.els.setClientLogGatewayList.innerHTML, /<b>/);
});

test("the settings page has the router's log rows, hidden until NextDNS is chosen, with names for the boxes and the switch", () => {
  assert.match(html, /<label class="set-row" id="setClientLogRow" hidden>/);
  assert.match(html, /<label class="set-row set-stack" id="setClientLogFieldsRow" hidden>/);
  assert.match(html, /id="setClientLog" aria-label="Name the devices behind your router from its DNS log" aria-pressed="false"/);
  assert.match(html, /id="setClientLogPath"[^>]*aria-label="Path of the router's DNS log file"/);
  assert.match(html, /id="setClientLogGateway"[^>]*list="setClientLogGatewayList"[^>]*aria-label="Which NextDNS device is your router"/);
  assert.match(html, /Off by default\. When your router/);
  assert.match(html, /-v \/bspool\/manager:\/dns-log:ro/);                                // the one thing a Docker user has to do
  assert.match(html, /<code>\/log\/blog\/current<\/code> is a link to that folder/);        // a Firewalla's link leads outside a mount, so the folder it leads to is mounted
  assert.match(html, /id="setClientLogArchive"[^>]*aria-label="Folder of the router's older log files \(optional\)"/);
  assert.match(html, /-v \/log\/blog:\/dns-archive:ro/);
  const css = readFileSync("BAMF/wwwroot/css/dashboard.css", "utf8");
  assert.match(css, /\.set-row\[hidden\] \{ display: none; \}/);                          // a hidden row really goes: .set-row sets its own display
});

test("switching the log on without a path saved is refused with a plain message before anything is sent", () => {
  const handler = settings.slice(settings.indexOf('$("setClientLog").onclick'), settings.indexOf('$("setClientLogSave").onclick'));
  assert.match(handler, /if \(next && !cl\.path\) \{ toast\("Save the path of the router's DNS log first"\); return; \}/);
  assert.ok(handler.indexOf("toast(") < handler.indexOf("postDnsFilter("));
  assert.match(handler, /\{ clientLogOn: next \}/);
});

// ---- the router's older log files ----

test("with a folder of older log files saved the settings say how many were read, or why they can't be, and the folder box is filled in", () => {
  const withFolder = { ...behindRouter, clientLog: { ...behindRouter.clientLog, archive: "/dns-archive", archiveError: null, archiveFiles: 480 } };
  const a = page(withFolder);
  draw(a, "renderDnsFilter()");
  assert.match(a.els.setClientLogStatus.textContent, /13,399 lookups read from the log\. Older files: 480 read\.$/);
  assert.equal(a.els.setClientLogArchive.value, "/dns-archive");

  const broken = { ...behindRouter, clientLog: { ...behindRouter.clientLog, archive: "/dns-archive", archiveError: "There is no folder at /dns-archive. In Docker, check that the folder is mounted into BAMF's container, and that the path is the one inside it.", archiveFiles: 0 } };
  const b = page(broken);
  draw(b, "renderDnsFilter()");
  assert.match(b.els.setClientLogStatus.textContent, /Older files: There is no folder at \/dns-archive\./);

  const none = page(behindRouter);                                              // no folder saved: nothing about it, and the box is empty
  draw(none, "renderDnsFilter()");
  assert.doesNotMatch(none.els.setClientLogStatus.textContent, /Older files/);
  assert.equal(none.els.setClientLogArchive.value, "");

  const typing = page(withFolder);                                              // a box someone is typing in is left alone
  typing.ctx.document = { activeElement: typing.els.setClientLogArchive };
  typing.els.setClientLogArchive.value = "/typed/half";
  draw(typing, "renderDnsFilter()");
  assert.equal(typing.els.setClientLogArchive.value, "/typed/half");
});

test("the card says when the router replaced its log and there is no folder of older files, or when that folder can't be read, and is quiet otherwise", () => {
  const gap = structuredClone(behindRouter); gap.last.log.gaps = true;
  const g = page(gap);
  draw(g, "renderDnsFilterCard()");
  assert.match(g.els.dnsFilterBody.innerHTML, /Your router starts a new log file every few minutes, so what was asked in between may be missing\. Give BAMF the folder where it keeps the older files, in Settings, to fill that in\./);

  const bad = structuredClone(behindRouter); bad.last.log.archiveError = "BAMF isn't allowed to read /dns-archive.";
  const b = page(bad);
  draw(b, "renderDnsFilterCard()");
  assert.match(b.els.dnsFilterBody.innerHTML, /The folder of older log files couldn't be read: BAMF isn&#39;t allowed to read \/dns-archive\./);
  assert.doesNotMatch(b.els.dnsFilterBody.innerHTML, /starts a new log file every few minutes/, "one note, the more useful one");

  const quiet = page(behindRouter);
  draw(quiet, "renderDnsFilterCard()");
  assert.doesNotMatch(quiet.els.dnsFilterBody.innerHTML, /older (log )?files/);
});

test("saving sends the folder of older files with the path and the router's name, and an empty box forgets it", () => {
  const handler = settings.slice(settings.indexOf('$("setClientLogSave").onclick'), settings.indexOf('$("setDnsFilterSave").onclick'));
  assert.match(handler, /clientLogArchive: \$\("setClientLogArchive"\)\.value\.trim\(\)/);
});

// ---- a device's blocked lookups, one by one ----

const blocks = (over = {}) => ({
  on: true, asOf: "2026-12-23T10:00:00Z", blocked: 2, ...over,
  events: over.events ?? [
    { at: "2026-12-23T09:58:05Z", domain: "telemetry.example.com", type: "A", reason: "Steven Black's List", more: 2 },
    { at: "2026-12-23T09:40:00Z", domain: "<img src=x onerror=alert(1)>.example.com", type: "AAAA", reason: "", more: 0 },
  ],
});

test("a device's blocked lookups are listed with when, the name, its type and what blocked it, and nothing a lookup says is run", () => {
  const p = page(behindRouter);
  const html = draw(p, `dnsBlocksListHtml(${JSON.stringify(blocks())})`);
  assert.match(html, /telemetry\.example\.com/);
  assert.match(html, /<span class="blk-type">AAAA<\/span>/);
  assert.match(html, /Steven Black&#39;s List <small>\+2 more<\/small>/);
  assert.match(html, /<small>no reason given<\/small>/);
  assert.match(html, /Only lookups that exactly one device asked for are listed\./);
  assert.doesNotMatch(html, /<img/, "a name in a lookup is text, never markup");
  assert.match(html, /&lt;img src=x/);
  assert.doesNotMatch(html, /The newest/, "the whole of it is shown, so it says nothing about a cut");
  assert.match(html, /role="region" aria-label="Blocked lookups, newest first" tabindex="0"|tabindex="0" role="region" aria-label="Blocked lookups, newest first"/);
});

test("a list cut at the newest lookups says how many there are, and an empty or switched-off one says why", () => {
  const p = page(behindRouter);
  assert.match(draw(p, `dnsBlocksListHtml(${JSON.stringify(blocks({ blocked: 1200 }))})`), /The newest 2 of 1,200 blocked lookups, 2 distinct domains\. /);
  assert.match(draw(p, `dnsBlocksListHtml(${JSON.stringify(blocks({ events: [], blocked: 0 }))})`), /Nothing to list yet\./);
  assert.match(draw(p, `dnsBlocksListHtml(${JSON.stringify(blocks({ on: false, events: [] }))})`), /router's DNS log is off/);
});

test("the blocked count opens the list under its row, shows loading, and a second press closes it", async () => {
  const asked = [];
  const p = page(behindRouter, undefined, { fetch: url => { asked.push(url); return Promise.resolve({ ok: true, json: async () => blocks() }); } });
  draw(p, "renderDnsFilterCard()");
  draw(p, `toggleDnsBlocks("AA:00:00:00:00:01", "192.168.2.50")`);
  assert.match(p.els.dnsFilterBody.innerHTML, /Loading what kitchen-tablet had blocked/);
  assert.match(p.els.dnsFilterBody.innerHTML, /aria-expanded="true"/);
  await new Promise(r => setTimeout(r, 0));
  const body = p.els.dnsFilterBody.innerHTML;
  assert.deepEqual(asked, ["/api/dns-filter/blocks?mac=AA%3A00%3A00%3A00%3A00%3A01&ip=192.168.2.50"]);
  assert.match(body, /telemetry\.example\.com/);
  assert.ok(body.indexOf("kitchen-tablet") < body.indexOf("telemetry.example.com") && body.indexOf("telemetry.example.com") < body.indexOf("AA:00:00:00:00:02"), "the list sits under its own device's row");
  draw(p, `toggleDnsBlocks("AA:00:00:00:00:01", "192.168.2.50")`);
  assert.doesNotMatch(p.els.dnsFilterBody.innerHTML, /telemetry\.example\.com/);
  assert.match(p.els.dnsFilterBody.innerHTML, /aria-expanded="false"/);
});

test("when the list can't be loaded the card says so and offers another try", async () => {
  const p = page(behindRouter, undefined, { fetch: () => Promise.reject(new Error("offline")) });
  draw(p, "renderDnsFilterCard()");
  draw(p, `toggleDnsBlocks("AA:00:00:00:00:02", "192.168.2.51")`);
  await new Promise(r => setTimeout(r, 0));
  assert.match(p.els.dnsFilterBody.innerHTML, /role="alert">Couldn't load that: BAMF didn't answer\. <button[^>]*data-blocks-retry[^>]*data-mac="AA:00:00:00:00:02"/);
});

test("a device's History has the section only when the log is on and it has had blocks", () => {
  const p = page(behindRouter);
  assert.equal(draw(p, "dnsBlocksHistoryHtml(null)"), "");
  assert.equal(draw(p, `dnsBlocksHistoryHtml(${JSON.stringify(blocks({ on: false, events: [] }))})`), "");
  assert.equal(draw(p, `dnsBlocksHistoryHtml(${JSON.stringify(blocks({ events: [], blocked: 0 }))})`), "");
  const html = draw(p, `dnsBlocksHistoryHtml(${JSON.stringify(blocks())})`);
  assert.match(html, /Blocked by your DNS filter<span class="pz-note">2 in the last day<\/span>/);
  assert.match(html, /telemetry\.example\.com/);
});

test("the History and the card both ask for the list with the device's MAC and address, and only when the router's log is on", () => {
  const dialogs = readFileSync("BAMF/wwwroot/js/dialogs.js", "utf8");
  assert.match(dialogs, /dnsFilterCache\.clientLog && dnsFilterCache\.clientLog\.on[\s\S]*?dnsBlocksUrl\(host\.mac, host\.ip\)/);
  const devices = readFileSync("BAMF/wwwroot/js/devices.js", "utf8");
  assert.match(devices, /dnsBlocksHistoryHtml\(dnsBlocksCache\[h\.id\], h\.mac, h\.ip\)/);
});


// ---- by domain, sorting, counts and the CSV ----

// A device that asked for a few names, some in two query types, one spelled in capitals and one with a dot on the end.
const chatty = () => blocks({ blocked: 7, events: [
  { at: "2026-12-23T09:50:00Z", domain: "tracker.example.com", type: "A", reason: "Steven Black", more: 0 },
  { at: "2026-12-23T09:50:00Z", domain: "tracker.example.com", type: "AAAA", reason: "Steven Black", more: 0 },
  { at: "2026-12-23T09:30:00Z", domain: "Tracker.Example.com.", type: "A", reason: "Denylist", more: 1 },
  { at: "2026-12-23T09:10:00Z", domain: "tracker.example.com", type: "AAAA", reason: "Steven Black", more: 0 },
  { at: "2026-12-23T09:55:00Z", domain: "alpha.example.org", type: "A", reason: "", more: 0 },
  { at: "2026-12-23T08:00:00Z", domain: "zulu.example.net", type: "HTTPS", reason: "Denylist", more: 0 },
  { at: "2026-12-23T07:00:00Z", domain: "zulu.example.net", type: "HTTPS", reason: "Denylist", more: 0 },
] });
const storage = (init = {}) => { const m = new Map(Object.entries(init)); return { getItem: k => m.has(k) ? m.get(k) : null, setItem: (k, v) => m.set(k, String(v)), m }; };
const withView = (view, sort, extra = {}) => page(behindRouter, undefined, { localStorage: storage({ ...(view ? { "bamf-dns-blocks-view": view } : {}), ...(sort ? { "bamf-dns-blocks-sort": sort } : {}) }), CSS: { escape: s => s }, ...extra });

test("lookups are grouped by name: A and AAAA, capitals and a trailing dot are one name, with counts, types, reasons and first and last seen", () => {
  const p = withView("domain");
  const g = JSON.parse(draw(p, `JSON.stringify(groupBlockedByDomain(${JSON.stringify(chatty().events)}, "count").map(g => ({ d: g.domain, n: g.count, first: g.first, last: g.last, types: [...g.types], reasons: [...g.reasons] })))`));
  assert.equal(g.length, 3);
  assert.deepEqual(g[0], { d: "tracker.example.com", n: 4, first: "2026-12-23T09:10:00Z", last: "2026-12-23T09:50:00Z", types: [["A", 2], ["AAAA", 2]], reasons: ["Steven Black", "Denylist"] });
  assert.equal(g[1].d, "zulu.example.net");                                   // 2 lookups beat 1
  assert.equal(g[2].n, 1);
});

test("groups sort by lookups, by name, or by the most recent, and a tie is broken the same way every time", () => {
  const p = withView("domain");
  const order = sort => JSON.parse(draw(p, `JSON.stringify(groupBlockedByDomain(${JSON.stringify(chatty().events)}, ${JSON.stringify(sort)}).map(g => g.domain))`));
  assert.deepEqual(order("count"), ["tracker.example.com", "zulu.example.net", "alpha.example.org"]);
  assert.deepEqual(order("name"), ["alpha.example.org", "tracker.example.com", "zulu.example.net"]);
  assert.deepEqual(order("recent"), ["alpha.example.org", "tracker.example.com", "zulu.example.net"]);
  assert.deepEqual(order("nonsense"), order("count"), "a sort it doesn't know is the default");
});

test("the list is chronological until By domain is chosen, and the choice and the sort are kept by the browser", () => {
  const chrono = withView(null);
  const html = draw(chrono, `dnsBlocksListHtml(${JSON.stringify(chatty())}, "AA:00:00:00:00:01", "192.168.2.50")`);
  assert.match(html, /data-blk-view="time" data-key="blk-view-time" aria-pressed="true"/);
  assert.match(html, /data-blk-view="domain" data-key="blk-view-domain" aria-pressed="false"/);
  assert.doesNotMatch(html, /data-blk-sort/, "no sort box until the groups are showing");
  assert.equal((html.match(/class="blk-row"/g) || []).length, 7);
  assert.match(html, /aria-label="Blocked lookups, newest first"/);

  const grouped = withView("domain", "name");
  const g = draw(grouped, `dnsBlocksListHtml(${JSON.stringify(chatty())}, "AA:00:00:00:00:01", "192.168.2.50")`);
  assert.match(g, /data-blk-view="domain" data-key="blk-view-domain" aria-pressed="true"/);
  assert.match(g, /<option value="name" selected>Name A\u2013Z<\/option>/);
  assert.match(g, /<option value="count">Most lookups<\/option>/);
  assert.equal((g.match(/class="blk-grp"/g) || []).length, 3);
  assert.equal((g.match(/class="blk-row"/g) || []).length, 0, "the individual lookups are folded away");
  assert.match(g, /aria-label="Blocked lookups by domain"/);
  assert.ok(g.indexOf("alpha.example.org") < g.indexOf("tracker.example.com") && g.indexOf("tracker.example.com") < g.indexOf("zulu.example.net"));
  assert.match(g, /<span class="blk-n">4 lookups<\/span>/);
  assert.match(g, /<span class="blk-n">1 lookup<\/span>/);
  assert.match(g, /<span>A \u00d72, AAAA \u00d72<\/span>/, "both types are named with how many of each");
  assert.match(g, /<span>HTTPS<\/span>/, "one type is not given a count");
  assert.match(g, /Steven Black, Denylist/);
  assert.match(g, /<small>no reason given<\/small>/);
  assert.match(g, /first [^<]+, last [^<]+/);
});

test("a name's own lookups open under it, the way they were asked, and close again", () => {
  const p = withView("domain");
  const list = () => draw(p, `dnsBlocksListHtml(${JSON.stringify(chatty())}, "AA:00:00:00:00:01", "192.168.2.50")`);
  assert.match(list(), /data-blk-dom="AA:00:00:00:00:01\|zulu\.example\.net" data-key="[^"]*" aria-expanded="false"/);
  draw(p, `dnsBlocksDomOpen["AA:00:00:00:00:01|zulu.example.net"] = true`);
  const open = list();
  assert.match(open, /data-blk-dom="AA:00:00:00:00:01\|zulu\.example\.net" data-key="[^"]*" aria-expanded="true"/);
  assert.equal((open.match(/class="blk-row"/g) || []).length, 2, "just that name's two lookups");
  assert.match(open, /class="blk-sub"/);
  // Another device's list with the same name stays closed: they are told apart by device.
  assert.match(draw(p, `dnsBlocksListHtml(${JSON.stringify(chatty())}, "AA:00:00:00:00:02", "192.168.2.51")`), /data-blk-dom="AA:00:00:00:00:02\|zulu\.example\.net" data-key="[^"]*" aria-expanded="false"/);
});

test("the header counts the lookups and the distinct names, and says when it is only the newest of more", () => {
  const p = withView(null);
  assert.match(draw(p, `dnsBlocksListHtml(${JSON.stringify(chatty())}, "m", "")`), /7 blocked lookups, 3 distinct domains\. /);
  assert.match(draw(p, `dnsBlocksListHtml(${JSON.stringify({ ...chatty(), blocked: 186 })}, "m", "")`), /The newest 7 of 186 blocked lookups, 3 distinct domains\./);
  const same = blocks({ blocked: 4, events: [1, 2, 3, 4].map(i => ({ at: `2026-12-23T09:0${i}:00Z`, domain: "log.samsunghrm.com", type: i % 2 ? "A" : "AAAA", reason: "x", more: 0 })) });
  assert.match(draw(p, `dnsBlocksListHtml(${JSON.stringify(same)}, "m", "")`), /4 blocked lookups, 1 distinct domain\. /);
});

test("each list has a CSV link for its own device, and the card has one for every device", () => {
  const p = withView(null);
  const html = draw(p, `dnsBlocksListHtml(${JSON.stringify(chatty())}, "AA:00:00:00:00:01", "192.168.2.50")`);
  assert.match(html, /<a class="blk-csv" href="\/api\/dns-filter\/blocks\/export\?mac=AA%3A00%3A00%3A00%3A00%3A01&amp;ip=192\.168\.2\.50" download/);
  assert.doesNotMatch(draw(p, `dnsBlocksListHtml(${JSON.stringify(chatty())})`), /blk-csv/, "no device to name, no link");
  draw(p, "renderDnsFilterCard()");
  assert.match(p.els.dnsFilterBody.innerHTML, /<a class="blk-csv" href="\/api\/dns-filter\/blocks\/export" download[^>]*>Download all devices as CSV<\/a>/);
  const history = draw(p, `dnsBlocksHistoryHtml(${JSON.stringify(chatty())}, "AA:00:00:00:00:01", "192.168.2.50")`);
  assert.match(history, /blk-csv/);
});

test("a device's row shows how many names its blocked lookups are, with a plus when only the newest are held", () => {
  const withDomains = (a, b) => ({ ...behindRouter, last: { ...behindRouter.last, clients: behindRouter.last.clients.map(c => c.mac === "AA:00:00:00:00:01" ? { ...c, ...a } : c.mac === "AA:00:00:00:00:02" ? { ...c, ...b } : c) } });
  const p = page(withDomains({ domains: 12, domainsPartial: true }, { domains: 1, domainsPartial: false }));
  draw(p, "renderDnsFilterCard()");
  const body = p.els.dnsFilterBody.innerHTML;
  assert.match(body, /3 blocked<span class="blk-doms"> \u00b7 12\+ domains<\/span>/);
  assert.match(body, /1 blocked<span class="blk-doms"> \u00b7 1 domain<\/span>/);
  const none = page(behindRouter);
  draw(none, "renderDnsFilterCard()");
  assert.doesNotMatch(none.els.dnsFilterBody.innerHTML, /blk-doms/, "an older answer without the count shows none");
});

test("the buttons above the list switch the view, sort, and open a name, keep the choice, and do not open the device behind them", () => {
  const store = storage();
  let drawn = 0;
  const p = withView(null, null, { localStorage: store });
  p.ctx.__drawn = () => drawn++;
  draw(p, "renderDnsFilterCard = () => __drawn()");       // what is redrawn is the card's own business; here it is only counted
  const press = (type, dataset, value) => { let stopped = false; p.ctx.__ev = { type, target: { closest: () => ({ dataset, value }) }, stopPropagation() { stopped = true; } }; draw(p, "dnsBlocksControl(__ev)"); return stopped; };
  assert.equal(press("click", { blkView: "domain" }), true, "stopped, so the row behind it doesn't open the device");
  assert.equal(store.m.get("bamf-dns-blocks-view"), "domain");
  assert.equal(drawn, 1);
  assert.equal(press("change", { blkSort: "" }, "recent"), true);
  assert.equal(store.m.get("bamf-dns-blocks-sort"), "recent");
  assert.equal(press("click", { blkDom: "AA|x.example.com" }), true);
  assert.equal(draw(p, `dnsBlocksDomOpen["AA|x.example.com"]`), true);
  press("click", { blkDom: "AA|x.example.com" });
  assert.equal(draw(p, `dnsBlocksDomOpen["AA|x.example.com"]`), undefined, "a second press closes it");
  assert.equal(draw(p, "dnsBlocksView()"), "domain");
  assert.equal(draw(p, "dnsBlocksSort()"), "recent");
  const bad = withView("sideways", "weirdest");
  assert.equal(draw(bad, "dnsBlocksView()"), "time");
  assert.equal(draw(bad, "dnsBlocksSort()"), "count");
  // Nothing of ours under the pointer: leave the click alone.
  p.ctx.__ev = { type: "click", target: { closest: () => null }, stopPropagation() { throw new Error("not ours"); } };
  draw(p, "dnsBlocksControl(__ev)");
});

test("by-domain names are text, never markup", () => {
  const p = withView("domain");
  const evil = blocks({ events: [{ at: "2026-12-23T09:58:05Z", domain: "<img src=x onerror=alert(1)>.example.com", type: "A", reason: "<b>x</b>", more: 0 }] });
  const html = draw(p, `dnsBlocksListHtml(${JSON.stringify(evil)}, "m", "")`);
  assert.doesNotMatch(html, /<img|<b>x/);
  assert.match(html, /&lt;img src=x/);
});


// ---- the router's own blocked lookups: what no device could be given ----

const leftOver = (over = {}) => ({
  on: true, asOf: "2026-12-23T10:00:00Z", held: 3, totals: { several: 1, notFound: 1, before: 1 }, ...over,
  events: over.events ?? [
    { at: "2026-12-23T09:58:05Z", domain: "both.example.com", type: "A", reason: "Steven Black's List", more: 2, why: "several",
      candidates: [{ mac: "AA:00:00:00:00:01", ip: "192.168.2.50", name: "kitchen-tablet" }, { mac: "AA:00:00:00:00:02", ip: "192.168.2.51", name: "" }] },
    { at: "2026-12-23T09:40:00Z", domain: "ghost.example.com", type: "AAAA", reason: "", more: 0, why: "notfound", candidates: [] },
    { at: "2026-12-23T09:00:00Z", domain: "<img src=x onerror=alert(1)>.example.com", type: "A", reason: "Denylist", more: 0, why: "before", candidates: [] },
  ],
});

test("the router's blocked count opens the lookups no device could be given, and only the router's row has one, and only when there are some", () => {
  const p = page(behindRouter);
  draw(p, "renderDnsFilterCard()");
  const body = p.els.dnsFilterBody.innerHTML;
  assert.match(body, /<button type="button" class="blk-btn" data-unattr data-key="unattr-open" aria-expanded="false"[^>]*>5 blocked<i/);
  assert.equal((body.match(/data-unattr /g) || []).length, 1, "the other row, android, is not the router");
  assert.match(body, /android<\/span><span>3,000 lookups \u00b7 3 blocked/);
  // Nothing left over, or the log off: the count is just a count, as it was.
  const none = page({ ...behindRouter, last: { ...behindRouter.last, log: { ...behindRouter.last.log, several: 0, notFound: 0, before: 0 } } });
  draw(none, "renderDnsFilterCard()");
  assert.doesNotMatch(none.els.dnsFilterBody.innerHTML, /data-unattr/);
  const off = page({ ...behindRouter, clientLog: { ...behindRouter.clientLog, on: false } });
  draw(off, "renderDnsFilterCard()");
  assert.doesNotMatch(off.els.dnsFilterBody.innerHTML, /data-unattr/);
});

test("the list says why each was left, who could have asked, and what the newest few hundred of the total are, with a CSV link", () => {
  const p = page(behindRouter);
  const html = draw(p, `dnsUnattrListHtml(${JSON.stringify(leftOver())})`);
  assert.match(html, /3 blocked lookups the router's log couldn't give to one device\. They stay with the router\./);
  assert.match(html, /<span class="blk-whybadge">Several devices asked<\/span>/);
  assert.match(html, /<span class="blk-whybadge">Not in the router&#39;s log<\/span>/);
  assert.match(html, /<span class="blk-whybadge">Older than the log<\/span>/);
  assert.match(html, /Could have been: kitchen-tablet <small>\(AA:00:00:00:00:01 \u00b7 192\.168\.2\.50\)<\/small>, AA:00:00:00:00:02 \u00b7 192\.168\.2\.51/, "a device BAMF has no name for is shown by its MAC address and address");
  assert.equal((html.match(/Could have been/g) || []).length, 1, "only the several-devices lookup has candidates");
  assert.match(html, /Steven Black&#39;s List <small>\+2 more<\/small>/);
  assert.match(html, /<a class="blk-csv" href="\/api\/dns-filter\/blocks\/unattributed\/export" download/);
  assert.doesNotMatch(html, /<img/, "a name in a lookup is text, never markup");
  assert.match(html, /aria-label="Blocked lookups not given to a device, newest first"/);
  assert.match(draw(p, `dnsUnattrListHtml(${JSON.stringify(leftOver({ held: 3, totals: { several: 400, notFound: 100, before: 100 } }))})`), /The newest 3 of 600 blocked lookups/);
  assert.match(draw(p, `dnsUnattrListHtml(${JSON.stringify(leftOver({ events: [], held: 0 }))})`), /Nothing to list yet\./);
  assert.match(draw(p, `dnsUnattrListHtml(${JSON.stringify(leftOver({ on: false, events: [] }))})`), /router's DNS log is off/);
});

test("the filter tabs count each reason, show one at a time with what it means, and a reason with none has no tab", () => {
  const p = page(behindRouter);
  draw(p, `dnsUnattrFilter = "all"`);
  const all = draw(p, `dnsUnattrListHtml(${JSON.stringify(leftOver())})`);
  assert.match(all, /data-unattr-filter="all" data-key="unattr-filter-all" aria-pressed="true">All <span class="blk-n">3<\/span>/);
  assert.match(all, /data-unattr-filter="notfound"[^>]*aria-pressed="false">Not in log <span class="blk-n">1<\/span>/);
  assert.doesNotMatch(all, /blk-expl/, "no explanation while everything is shown");
  draw(p, `dnsUnattrFilter = "notfound"`);
  const one = draw(p, `dnsUnattrListHtml(${JSON.stringify(leftOver())})`);
  assert.equal((one.match(/class="blk-row"/g) || []).length, 1);
  assert.match(one, /ghost\.example\.com/);
  assert.doesNotMatch(one, /both\.example\.com/);
  assert.match(one, /It may have come from the router itself/, "says what it could be");
  const few = draw(p, `dnsUnattrListHtml(${JSON.stringify(leftOver({ events: leftOver().events.slice(0, 1) }))})`);
  assert.doesNotMatch(few, /data-unattr-filter="before"/);
  assert.equal((few.match(/class="blk-row"/g) || []).length, 1, "a filter whose reason is no longer there shows everything");
  draw(p, `dnsUnattrFilter = "all"`);
});

test("pressing the router's count loads the list under its row, shows loading and failure, and a second press closes it; a tab press filters", async () => {
  const asked = [];
  const p = page(behindRouter, undefined, { fetch: url => { asked.push(url); return Promise.resolve({ ok: true, json: async () => leftOver() }); } });
  draw(p, "renderDnsFilterCard()");
  draw(p, "toggleDnsUnattr()");
  assert.match(p.els.dnsFilterBody.innerHTML, /Loading what firewalla had blocked that no device could be given/);
  assert.match(p.els.dnsFilterBody.innerHTML, /aria-expanded="true"/);
  await new Promise(r => setTimeout(r, 0));
  const body = p.els.dnsFilterBody.innerHTML;
  assert.deepEqual(asked, ["/api/dns-filter/blocks/unattributed"]);
  assert.ok(body.indexOf("firewalla") < body.indexOf("both.example.com") && body.indexOf("both.example.com") < body.indexOf("android"), "the list sits under the router's row");
  // A tab press, through the same handler the by-domain buttons use.
  const press = dataset => { let stopped = false; p.ctx.__ev = { type: "click", target: { closest: () => ({ dataset }) }, stopPropagation() { stopped = true; } }; draw(p, "dnsBlocksControl(__ev)"); return stopped; };
  assert.equal(press({ unattrFilter: "before" }), true, "stopped, so the row behind it isn't opened");
  assert.equal(draw(p, "dnsUnattrFilter"), "before");
  assert.match(p.els.dnsFilterBody.innerHTML, /Asked before the first line of the log/);
  draw(p, `dnsUnattrFilter = "all"`);
  draw(p, "toggleDnsUnattr()");
  assert.doesNotMatch(p.els.dnsFilterBody.innerHTML, /both\.example\.com/);

  const bad = page(behindRouter, undefined, { fetch: () => Promise.reject(new Error("offline")) });
  draw(bad, "renderDnsFilterCard()");
  draw(bad, "toggleDnsUnattr()");
  await new Promise(r => setTimeout(r, 0));
  assert.match(bad.els.dnsFilterBody.innerHTML, /role="alert">Couldn't load that: BAMF didn't answer\. <button[^>]*data-unattr-retry/);
});
