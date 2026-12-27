const POLL_MS = 10000;

let hosts = [];
let filter = "all";       // status filter within Devices view
let guessFilter = null;   // device-type chip, e.g. "Apple device"; null = every type
let tagFilter = null;     // a tag chip; null = every device
let latencyProbe = true;
let trafficStatus = {};     // { enabled, available, running, interfaces, error, since, frames }
let trafficCache = null;    // the last /api/traffic answer, for the Activity cards
// With the view-only password, the server refuses any change with a 403 and
// an X-BAMF-ViewOnly header. Say so once per refusal, whichever control it was.
{
  const plainFetch = window.fetch.bind(window);
  // And a sign-in that has run out (or a password changed elsewhere) sends
  // the page to sign in again, and back here after.
  let signingIn = false;
  window.fetch = async (...args) => {
    const r = await plainFetch(...args);
    if (r.status === 403 && r.headers.get("X-BAMF-ViewOnly")) {
      try { toast("View only: this password can look at everything but not change anything"); } catch { }
    }
    if (r.status === 401 && r.headers.get("X-BAMF-SignIn") && !signingIn) {
      signingIn = true;
      const here = location.pathname + location.search + location.hash;
      location.href = "/signin" + (here === "/" ? "" : "?next=" + encodeURIComponent(here));
    }
    return r;
  };
}
let alertsCache = null;     // the last /api/alerts answer
let securityCache = null;   // the last /api/security answer: certificates, UPnP, gateway MACs
const presenceCache = {};   // device id -> its week of hours, for the History panel
let arpWatch = true, certWatch = true, ipv6Watch = true, raWatch = true, takeoverAlert = true, dnsBypassWatch = true, dnsBypassAlert = false, sameHints = true, offHoursAlert = true, netNamesAlerts = false;
let fwTotalsDays = 1;     // how far back the Firewalla card on Activity looks: 1, 7 or 30 days (kept per browser)
let fwCountriesDays = 1;     // how far back the countries card looks: 1, 7 or 30 days (kept per browser)
let fwCountriesCache = null;   // traffic to the watched countries, for its card on Activity
let fwAlarmsDays = 1;          // how far back the alarms card looks: 1, 7 or 30 days (kept per browser)
let fwAlarmsCache = null;      // the alarms BAMF kept, for its card on Activity
let fwAlarmsState = "";        // "loading" while it asks, "failed" when the last ask did not get through
let fwTotalsCache = null;   // Firewalla's 24-hour totals per device, for its card on Activity
let dnsBlocksCache = {};     // hostId -> what its DNS filter blocked for it, from the router's log (see dnsBlocksHistoryHtml), or null
let dnsFilterCache = null;   // the Pi-hole or AdGuard Home reader, for its card on Activity and its rows in Settings
let addressWatch = false, addressWatchMinutes = 15, signInAlert = false;   // alert on a changed public address, on a sign-in from a new address
let networkScore = true, allQuiet = false, allQuietHour = 8;   // the network score, and the daily all-quiet note
let dnsWatch = false, wanQualityAlert = true, latencyAlert = true, latencyAlertMs = 250;   // the DNS watch, internet quality alerts, a slow watched device
let flowWatch = true, spikeAlert = true, firstWeekReport = true;   // where devices talk and scans, bandwidth spikes, a new device's first week
let greynoiseCache = null;  // the last /api/greynoise answer: { enabled, result }
let role = "open";          // "admin", "viewer" (the view-only password) or "open" (no password set)
let rulesData = null;       // { rules, quiet, portWatch } from /api/settings
let remoteStatus = [];      // other BAMF servers: [{ name, url, ok, error, hosts, ... }]
// Decimal, the way a router, Firewalla and a speed test count: 1 kB is 1000 bytes, 1 MB is 1000 kB.
const fmtBytes = n => n == null ? "—" : n < 1000 ? n + " B" : n < 1e6 ? (n / 1e3).toFixed(n < 1e4 ? 1 : 0) + " kB" : n < 1e9 ? (n / 1e6).toFixed(1) + " MB" : (n / 1e9).toFixed(2) + " GB";
const fmtRate = n => n == null ? "—" : n < 1000 ? Math.round(n) + " B/s" : n < 1e6 ? (n / 1e3).toFixed(n < 1e4 ? 1 : 0) + " kB/s" : (n / 1e6).toFixed(1) + " MB/s";
let newDays = 7;          // the New tab: devices first seen this recently (Settings → Your network)
// New means not dealt with yet: first seen lately, and not marked known.
const isNew = h => !h.known && h.firstSeen && (Date.now() - new Date(h.firstSeen).getTime()) < newDays * 864e5;
const hasTag = (h, t) => (h.tags || []).some(x => x.toLowerCase() === t.toLowerCase());
const tagOk = h => tagFilter === null || hasTag(h, tagFilter);
let view = "devices";     // devices | home | activity | forgotten
let query = "";
let network = "all";      // selected network, or "all"
let subnets = [];         // networks reported by the scanner
let scanModes = {};       // subnet -> 'active ARP' | 'ping sweep'
let subnetIntervals = {};  // subnet -> effective interval in seconds
let subnetNextDue = {};    // subnet -> ISO time the scanner will next run it (paused: absent)
let networkPlaces = {};    // subnet -> { selfIp, selfMac, gateway }: what the map knows for certain
let declaredGws = [];      // [{ subnet, hostId, ip }]: gateways the user declared, one per network
let mapPositions = {};     // topology Map: subnet -> node key -> [x, y] the user dragged to
let typeIcons = {};        // guessed type -> icon the user chose for all of them: { "Linux": "server" }
let networkLabels = {};    // names the user gave their networks: { "192.168.30.0/24": "IoT" }
// A network as it is shown: the name you gave it, then its range; the range alone when it has no name. Devices stay filed by range.
function netName(net) { const l = networkLabels[net]; return l ? l + " \u00b7 " + net : net; }
let switches = [];         // the switch layout the user recorded: [{ id, name, ports, subnet, hostId, uplink, uplinkSwitch, uplinkPort }]
let activeArp = { enabled: false, npcapAvailable: false };
let autoIgnoreRandom = false;
// Hide devices not seen for this many days from the Devices list (0 = off). A view setting for this browser only: the devices stay in
// every count, on the Map and in the alerts. showUnseen lets them through for now, from the chip beside the tabs.
let hideUnseenDays = 0, showUnseen = false;
try { hideUnseenDays = Math.max(0, Math.round(Number(localStorage.getItem("bamf-hide-unseen")) || 0)); } catch {}
// Holiday Spirit, from the server. Remembered in this browser too, so the
// holiday theme is up from the first paint rather than after the first poll.
let holidaySpirit = false;
try { holidaySpirit = localStorage.getItem("bamf-holiday-spirit") === "1"; } catch {}
// Night mode: between two clock times every dashboard wears the night theme.
// Cached here so the first paint is right before the first poll answers.
let nightMode = { enabled: false, from: "21:00", to: "06:00", theme: "nightstreet" };
try { const n = JSON.parse(localStorage.getItem("bamf-night") || "null"); if (n && typeof n === "object") nightMode = { ...nightMode, ...n }; } catch {}
let webhookConfigured = false;
let alertsConfigured = false;   // any destination, the main webhook or another, takes any alerts
let restartAlertEnabled = true;  // BAMF says so when it starts again after stopping unexpectedly
let pauseEnabled = true;       // the Pause alerts control is offered
let rangesEnabled = false; // devices say which address range they are in, and a network has a bar of its ranges
let deviceDetailsEnabled = false; // devices have an HW specs button (make, model, serial, dates, rows of your own)
let alertsPausedUntil = null;  // when a pause on every alert ends, or null
let traceAnywhereEnabled = false;  // the Tools tab takes an address that was typed (off by default)
let networkToolsEnabled = true;  // the Tools tab, and its entries in a device's menu
let alertsNudgeOff = false;     // "Don't remind me" on the alerts-off banner
let webhookMasked = null;   // masked form only; the server never sends the full URL
let webhookHasToken = false; // whether an access token is saved; the token itself is never sent
let webhookFormat = "auto"; // auto | ntfy | gotify | json
let repoUrl = "";           // project page, for the feedback link
let updateInfo = null;      // { enabled, available, latest, url } from /api/hosts
let appVersion = "";
let buildDate = "";        // UTC build stamp, shown in the header and feedback report
let loadedOnce = false;
let sortKey = null;       // null = server order (network, then IP)
let sortDir = 1;
let scanInterval = 60;
let lastScan = null;
let knownMacs = null; // for client-side "new host" toast
let expandedId = null;       // host whose history is open
let eventsCache = {};        // hostId -> events array
let ipsCache = {};           // hostId -> [{ip, from, to}] oldest first
let latencyCache = {};       // hostId -> [{at, ms}] oldest first, last 24 h
let portsCache = {};         // hostId -> [{port, service, firstSeen, lastSeen, open}]
let timelineCache = {};      // hostId -> [{at, kind, text}] newest first
let weekCache = {};          // hostId -> [{hour, rx, tx}] over 7 days
let fwDaysCache = {};        // hostId -> the firewall's day-by-day figures for it ({enabled, days, daysRead, down, up, series}), or null
let fwCountryDaysCache = {}; // hostId -> its day-by-day traffic to the watched countries ({enabled, days, daysRead, up, down, countries, series}), or null
let feedCache = [];          // network-wide activity feed

function fmtExact(iso) {
  if (!iso) return "";
  return new Date(iso).toLocaleString([], {
    month: "short", day: "numeric", hour: "2-digit", minute: "2-digit"
  });
}

function fmtDur(ms) {
  const m = Math.round(ms / 60000);
  if (m < 1) return "<1 min";
  if (m < 60) return m + " min";
  const h = Math.floor(m / 60);
  if (h < 24) return h + " h " + (m % 60) + " min";
  return Math.floor(h / 24) + " d " + (h % 24) + " h";
}

const $ = id => document.getElementById(id);

function fmtAgo(iso) {
  if (!iso) return "—";
  const s = Math.max(0, (Date.now() - new Date(iso)) / 1000);
  if (s < 90) return "just now";
  if (s < 3600) return Math.round(s / 60) + " min ago";
  if (s < 86400) return Math.round(s / 3600) + " h ago";
  return Math.round(s / 86400) + " d ago";
}

function esc(s) {
  return String(s).replace(/[&<>"']/g, c =>
    ({ "&": "&amp;", "<": "&lt;", ">": "&gt;", '"': "&quot;", "'": "&#39;" }[c]));
}

// What to tell a person when a request fails: what happened and what to do next. The browser's own wording ("Failed to fetch") and the
// status code ("HTTP 500") say neither, so those are replaced. Text the server wrote itself (its `error` field) is already plain and
// is passed through as it is.
function plainStatus(code) {
  code = Number(code);
  if (code === 401 || code === 403) return "BAMF didn't allow that with this login. Sign in with one that can make changes, then try again.";
  if (code === 404) return "BAMF couldn't find that. It may have been removed. Reload the page and try again.";
  if (code === 429) return "That was too many requests at once. Wait a moment and try again.";
  if (code >= 500) return "BAMF ran into a problem on the server. Try again, and if it keeps happening, check BAMF's log.";
  if (code >= 400) return "BAMF couldn't accept that. Check what you entered and try again.";
  return "Something went wrong. Try again.";
}
function plainError(e) {
  if (e) console.error("request failed:", e);
  const raw = String((e && e.message) || "").trim();
  const name = (e && e.name) || "";
  const http = raw.match(/^HTTP (\d{3})$/);
  let text;
  if (name === "AbortError" || name === "TimeoutError") text = "BAMF took too long to answer. Try again in a moment.";
  else if (name === "TypeError" && /failed to fetch|networkerror|load failed|network request failed/i.test(raw))
    text = "BAMF can't be reached. Check that it's running and that you're on the network, then try again.";
  else if (name === "SyntaxError" && /json/i.test(raw)) text = "BAMF sent back something this page couldn't read. Reload the page and try again.";
  else if (http) text = plainStatus(http[1]);
  else text = raw || "Something went wrong. Try again.";
  return /[.!?]$/.test(text) ? text : text + ".";
}

function toast(msg) {
  const t = $("toast");
  t.innerHTML = msg;
  t.classList.add("show");
  setTimeout(() => t.classList.remove("show"), 8000);
}

async function refresh() {
  // Don't redraw while a rename is in progress: the input lives in a row that
  // render() rebuilds, so a redraw mid-word would throw away what was typed.
  // Notes no longer need this - they are edited in a dialog outside the table.
  if (document.querySelector(".name-input")) return;
  try {
    const data = await loadHosts();
    $("connDot").classList.remove("err");

    scanInterval = data.scanIntervalSeconds || 60;
    if (lastScan && data.lastScan && data.lastScan !== lastScan) { festiveHooks.scanDone?.(); watchtower?.event("scan"); }
    lastScan = data.lastScan;
    subnets = data.subnets || [];
    scanModes = data.scanModes || {};
    subnetIntervals = data.subnetIntervalSeconds || {};
    subnetNextDue = data.subnetNextDue || {};
    networkPlaces = data.networkPlaces || {};
    declaredGws = data.gateways || [];
    switches = data.switches || [];
    mapPositions = data.mapPositions || {};
    typeIcons = data.typeIcons || {};
    networkLabels = data.networkLabels || {};
    syncBlink(data.blink, data.serverTime);
    activeArp = data.activeArp || activeArp;
    autoIgnoreRandom = !!data.autoIgnoreRandom;
    if (typeof data.latencyProbe === "boolean") latencyProbe = data.latencyProbe;
    trafficStatus = data.traffic || {};
    document.body.classList.toggle("has-traffic", !!trafficStatus.running);
    if (typeof data.holidaySpirit === "boolean" && data.holidaySpirit !== holidaySpirit) {
      holidaySpirit = data.holidaySpirit;
      try { localStorage.setItem("bamf-holiday-spirit", holidaySpirit ? "1" : "0"); } catch {}
    }
    if (data.night && typeof data.night === "object") {
      nightMode = { ...nightMode, ...data.night };
      try { localStorage.setItem("bamf-night", JSON.stringify(nightMode)); } catch {}
    }
    updateInfo = data.update || null;
    appVersion = data.version || appVersion;
    if (data.role && data.role !== role) {
      role = data.role;
      document.body.classList.toggle("viewer", role === "viewer");
      $("viewOnly").hidden = role !== "viewer";
    }
    buildDate = data.buildDate || buildDate;
    webhookConfigured = !!data.webhookConfigured;
    alertsConfigured = data.alertsConfigured ?? webhookConfigured;
    alertsNudgeOff = !!data.alertsNudgeOff;
    networkToolsEnabled = data.networkToolsEnabled !== false;
    traceAnywhereEnabled = !!data.traceAnywhereEnabled;
    { const tb = $("traceAnywhereEnabled"); if (tb) tb.checked = traceAnywhereEnabled; }
    { const nb = $("networkToolsEnabled"); if (nb) nb.checked = networkToolsEnabled; }
    bulkEnabled = data.bulkEnabled !== false;
    pauseEnabled = data.pauseEnabled !== false;
    deviceDetailsEnabled = !!data.deviceDetailsEnabled;
    if (rangesEnabled !== !!data.rangesEnabled) { rangesEnabled = !!data.rangesEnabled; rangesData = null; }
    renderDeviceDetailsSetting();
    restartAlertEnabled = data.restartAlertEnabled !== false;
    { const rb = $("restartAlertEnabled"); if (rb) rb.checked = restartAlertEnabled; }
    alertsPausedUntil = data.alertsPausedUntil || null;
    if (data.newDays) newDays = data.newDays;
    renderAlertsOff();
    renderPause();
    loadUnseen();
    webhookMasked = data.webhookMasked || null;
    webhookHasToken = !!data.webhookHasToken;
    webhookFormat = data.webhookFormat || "auto";
    repoUrl = data.repoUrl || repoUrl;
    $("notifyTest").style.display = webhookConfigured ? "" : "none";
    renderArpToggle();
    renderRandToggle();
    renderLatencyToggle();
    renderTrafficToggle();
    renderHolidayToggle();
    applyHolidaySpirit();
    applyNightMode();
    renderUpdateToggle();
    $("subnetLabel").textContent = subnets.length === 1
      ? subnets[0]
      : subnets.length + " networks";
    if (data.version) {
      const el = $("version");
      el.textContent = "v" + data.version + (data.buildDate ? " · " + data.buildDate.slice(0, 10) : "");
      el.title = "BAMF " + data.version + (data.buildDate ? " — built " + data.buildDate + " UTC" : "") + ". Click for what's new.";
      checkNews();
    }
    $("feedbackLink").href = feedbackHref();

    const raw = data.hosts || [];

    // toast on newly-appearing unknown hosts (after first load)
    const arrivals = [];
    if (knownMacs) {
      for (const h of raw) {
        if (!knownMacs.has(h.mac) && !h.known && !h.ignored && !h.forgotten) {
          toast(`New host on <span class="mono">${esc(netName(h.subnet))}</span>: <span class="mono">${esc(h.mac)}</span> at <span class="mono">${esc(h.ip)}</span>`);
          arrivals.push(h);
          festiveHooks.newDevice?.(h);
          if (saverStyle.startsWith("watch")) { watchAlert(h); watchtower?.redraw(); }
        }
      }
    }
    knownMacs = new Set(raw.map(h => h.mac));
    const incoming = foldInterfaces(raw);
    // Other sites' devices ride along, read-only, under networks named after the site.
    for (const rh of (data.remotes || [])) { rh.remote = rh.remote || "remote"; rh.tags = rh.tags || []; rh.addresses = rh.addresses || []; incoming.push(rh); }
    remoteStatus = data.remoteStatus || [];

    // For the Matrix glitch: devices that just went offline or moved address.
    const before = new Map(hosts.map(h => [h.id, h]));
    glitchIds = loadedOnce ? incoming.filter(h => { const b = before.get(h.id); return b && ((b.online && !h.online) || b.ip !== h.ip); }).map(h => h.id) : [];
    const watching = h => !h.ignored && !h.forgotten;
    wentOffIds = loadedOnce ? incoming.filter(h => { const b = before.get(h.id); return b && watching(h) && b.online && !h.online; }).map(h => h.id) : [];
    const cameBack = loadedOnce ? incoming.filter(h => { const b = before.get(h.id); return b && !b.online && h.online; }).map(h => h.id) : [];
    if (wentOffIds.length || cameBack.length) { festiveHooks.netChange?.(wentOffIds, cameBack); watchtower?.event("change", { off: wentOffIds, back: cameBack }); }
    hosts = incoming;
    loadedOnce = true;
    // To a theme with an intruder scene, each of them is an intruder.
    for (const a of arrivals) { try { festiveHooks.intruder?.(hosts.find(x => x.id === a.id) || a); } catch (e) { console.error("theme intruder failed", e); } }
    try { feedCache = await loadFeed(); } catch { /* keep old feed */ }
    render();
    renderSwitchList();
    renderTypeIconList();
  } catch (e) {
    $("connDot").classList.add("err");
    console.error("refresh failed", e);
  }
}

// Countdown to the next scan. The scanner reports when each network is next
// due, so this is its schedule, not a guess from the default interval - which
// went wrong the moment networks had intervals of their own. The header shows
// the selected network if one is, otherwise whichever is soonest, and names
// it when there's more than one to choose from. Each network tab and the
// Settings table carry their own figure from the same source.
function secondsUntil(iso) {
  return Math.max(0, Math.round((new Date(iso) - Date.now()) / 1000));
}
function dueText(iso, fmt) {
  const s = secondsUntil(iso);
  if (fmt === "in") return s === 0 ? "scanning now" : "next in " + s + "s";
  return s === 0 ? "now" : "~" + s + "s";
}
setInterval(() => {
  // A network with no local interface is re-checked on its interval in case
  // one appears, but that isn't a scan worth counting down to.
  const nets = Object.keys(subnetNextDue).filter(n => scanModes[n] !== "skipped");
  if (!nets.length && Object.keys(subnetNextDue).length) {
    $("nextScan").textContent = "nothing to scan";
    $("nextScan").title = "Every configured network is paused or has no interface on this machine";
    $("scanFill").style.width = "0%";
    return;
  }
  if (!nets.length) {
    // Older backend, or nothing scheduled yet: the old estimate.
    if (!lastScan) return;
    const elapsed = (Date.now() - new Date(lastScan)) / 1000;
    const left = Math.max(0, Math.round(scanInterval - (elapsed % scanInterval)));
    $("nextScan").textContent = "next scan ~" + left + "s";
    $("scanFill").style.width = (100 * (1 - left / scanInterval)) + "%";
    return;
  }
  let pick = (network !== "all" && subnetNextDue[network]) ? network : null;
  if (!pick) pick = nets.reduce((a, b) => new Date(subnetNextDue[a]) <= new Date(subnetNextDue[b]) ? a : b);
  const left = secondsUntil(subnetNextDue[pick]);
  const interval = subnetIntervals[pick] || scanInterval;
  const who = nets.length > 1 ? " · " + pick : "";
  $("nextScan").textContent = (left === 0 ? "scanning now" : "next scan ~" + left + "s") + who;
  $("nextScan").title = nets.length > 1
    ? nets.map(n => n + ": " + secondsUntil(subnetNextDue[n]) + "s").join("\n")
    : "Next scan";
  $("scanFill").style.width = (100 * (1 - Math.min(left, interval) / interval)) + "%";
  document.querySelectorAll("[data-due-net]").forEach(el => {
    const due = subnetNextDue[el.dataset.dueNet];
    el.textContent = due ? dueText(due, el.dataset.dueFmt) : "";
  });
}, 1000);

// Shared by the three instant-apply toggles in Settings: pill colour, the
// word beside it, and the state for screen readers.
function setToggleState(t, on) {
  t.classList.toggle("on", on);
  t.setAttribute("aria-pressed", on ? "true" : "false");
  const w = t.querySelector(".tstate");
  if (w) w.textContent = on ? "On" : "Off";
}
