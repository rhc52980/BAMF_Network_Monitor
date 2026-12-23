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

function page(d, kind) {
  const els = new Proxy({}, { get(t, id) { return t[id] ??= { id, value: "", hidden: false, textContent: "", innerHTML: "", placeholder: "", attrs: {}, title: "", checked: false,
    setAttribute(k, v) { this.attrs[k] = String(v); }, querySelectorAll: () => [] }; } });
  const ctx = vm.createContext({ $: id => els[id], esc, fmtAgo: () => "just now", setToggleState() {}, jumpToHost() {}, document: { activeElement: null }, dnsFilterCache: d });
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
