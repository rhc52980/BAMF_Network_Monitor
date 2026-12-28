// ---- Network services ----
// What BAMF has seen providing a service to the network, gathered from what it already knows: the public
// address (learned by the speed test and the GreyNoise check), each network's gateway, the DHCP and DNS
// servers the traffic monitor has heard, a router that answers UPnP, and which devices have a service
// open (ports found by a scan) or announce one (mDNS). Nothing here asks the network anything.
const PORT_SERVICES = {
  80: "Web page (HTTP)", 8080: "Web page (HTTP)", 443: "Web page (HTTPS)", 8443: "Web page (HTTPS)", 5000: "Web page (HTTP)",
  22: "SSH", 21: "FTP", 23: "Telnet", 445: "File sharing (SMB)", 139: "File sharing (SMB)", 548: "File sharing (AFP)",
  3389: "Remote Desktop", 5900: "VNC", 53: "DNS", 631: "Printing (IPP)", 9100: "Printing (raw)", 32400: "Plex", 1883: "MQTT",
  554: "Camera stream (RTSP)", 7000: "AirPlay", 8009: "Google Cast", 1400: "Sonos", 8123: "Home Assistant", 1880: "Node-RED",
  8096: "Jellyfin", 8200: "Media server (DLNA)", 2049: "File sharing (NFS)", 3306: "MySQL", 5432: "PostgreSQL", 6379: "Redis",
  27017: "MongoDB", 8883: "MQTT (TLS)", 1194: "OpenVPN", 8291: "Winbox (MikroTik)",
};
const MDNS_SERVICES = {
  "_airplay._tcp": "AirPlay", "_raop._tcp": "AirPlay audio", "_googlecast._tcp": "Google Cast", "_spotify-connect._tcp": "Spotify Connect",
  "_sonos._tcp": "Sonos", "_amzn-wplay._tcp": "Fire TV", "_androidtvremote2._tcp": "Android TV remote", "_hap._tcp": "HomeKit",
  "_matter._tcp": "Matter", "_matterc._udp": "Matter", "_hue._tcp": "Philips Hue", "_homeassistant._tcp": "Home Assistant",
  "_esphomelib._tcp": "ESPHome", "_octoprint._tcp": "OctoPrint", "_ipp._tcp": "Printing (IPP)", "_ipps._tcp": "Printing (IPP)",
  "_printer._tcp": "Printing (LPD)", "_pdl-datastream._tcp": "Printing (raw)", "_scanner._tcp": "Scanning", "_uscan._tcp": "Scanning",
  "_smb._tcp": "File sharing (SMB)", "_afpovertcp._tcp": "File sharing (AFP)", "_nfs._tcp": "File sharing (NFS)", "_adisk._tcp": "Time Machine",
  "_ssh._tcp": "SSH", "_sftp-ssh._tcp": "SSH", "_http._tcp": "Web page (HTTP)", "_https._tcp": "Web page (HTTPS)", "_mqtt._tcp": "MQTT",
  "_daap._tcp": "iTunes sharing", "_plexmediasvr._tcp": "Plex", "_home-assistant._tcp": "Home Assistant", "_homekit._tcp": "HomeKit",
  "_hap._udp": "HomeKit", "_airport._tcp": "AirPort", "_mediaremotetv._tcp": "Apple TV remote", "_appletv-v2._tcp": "Apple TV remote",
  "_dacp._tcp": "iTunes remote", "_rfb._tcp": "Screen sharing (VNC)", "_telnet._tcp": "Telnet", "_ftp._tcp": "FTP", "_webdav._tcp": "WebDAV",
  "_roku-rcp._tcp": "Roku", "_wled._tcp": "WLED", "_arduino._tcp": "Arduino updates", "_prometheus-http._tcp": "Prometheus",
  "_ipp-tls._tcp": "Printing (IPP)", "_nvstream_dbd._tcp": "Game streaming", "_steam-streaming._tcp": "Game streaming",
  "_ewelink._tcp": "eWeLink", "_shelly._tcp": "Shelly", "_lutron._tcp": "Lutron", "_apple-mobdev2._tcp": "Apple sync",
  "_sleep-proxy._udp": "Sleep proxy", "_psia._tcp": "Camera (PSIA)", "_axis-video._tcp": "Camera (Axis)", "_rtsp._tcp": "Camera stream (RTSP)",
};
const SERVICES_SHOWN = 12;
let servicesAll = false;

// BAMF's own connections: what it reads from, sends to and calls out to, and whether each is working.
let connectionsCache = null;
function loadConnections() {
  return fetch("/api/connections").then(r => r.ok ? r.json() : null).then(c => { if (c) connectionsCache = c; return c; }).catch(() => null);
}
const svcBlock = (title, inner) => `<div class="svc-block"><div class="svc-h">${esc(title)}</div>${inner}</div>`;
const CONN_GROUPS = ["Reads from", "Sends to", "Calls out to the internet"];
const CONN_STATE_WORDS = { ok: "Working", warn: "Needs a look", error: "Not working", waiting: "On, nothing yet", off: "Off" };
function connectionsHtml() {
  const items = (connectionsCache && connectionsCache.items) || [];
  if (!items.length) return "";
  const link = (it, text) => `<a href="#settings/${esc(it.section)}" class="svc-link">${esc(text)}</a>`;
  const out = [`<div class="svc-part"><h4>BAMF's own connections</h4><div class="sub">What BAMF reads from, sends to and calls out to, and whether each is working.</div>`];
  for (const g of CONN_GROUPS) {
    const mine = items.filter(i => i.group === g), on = mine.filter(i => i.state !== "off"), off = mine.filter(i => i.state === "off");
    if (!mine.length) continue;
    const rows = on.map(i => `<div class="svc-conn"><span class="wan-dot ${i.state === "ok" ? "up" : i.state === "error" ? "down" : i.state === "warn" ? "slow" : ""}" title="${esc(CONN_STATE_WORDS[i.state] || i.state)}"></span>` +
      `<span class="svc-cn"><b>${link(i, i.name)}</b><span class="svc-cd">${esc(i.detail)}</span></span>` +
      `<span class="svc-ca">${i.at ? esc(fmtAgo(i.at)) : ""}</span></div>`).join("");
    const notSet = off.length ? `<div class="watch-note" style="margin-top:4px">Not set up: ${off.map(i => `<a href="#settings/${esc(i.section)}" class="svc-link" title="${esc(i.detail)}">${esc(i.name.replace(/ \(.*$/, ""))}</a>`).join(" · ")}</div>` : "";
    out.push(svcBlock(g, rows + notSet));
  }
  out.push("</div>");
  return out.join("");
}

// Who offers each service: label -> { how: Set of "open port"/"mDNS", hosts: Map(id -> host) }.
function servicesOnDevices() {
  const out = new Map();
  const add = (label, h, how) => {
    if (!out.has(label)) out.set(label, { label, hosts: new Map(), how: new Set() });
    const e = out.get(label); e.hosts.set(h.id, h); e.how.add(how);
  };
  for (const h of hosts) {
    if (h.remote || h.ignored || h.forgotten || !inNetwork(h)) continue;
    for (const p of h.openPorts || []) if (PORT_SERVICES[p]) add(PORT_SERVICES[p], h, "open port");
    for (const s of String(h.mdnsServices || "").split(",")) if (MDNS_SERVICES[s.trim().toLowerCase()]) add(MDNS_SERVICES[s.trim().toLowerCase()], h, "mDNS");
  }
  return [...out.values()].sort((a, b) => b.hosts.size - a.hosts.size || a.label.localeCompare(b.label));
}

// ---- every address this network has had ----
// The address on the card opens the history BAMF keeps: each address, when it was first and last seen, how long it was observed and how long it stood
// until the next one, and how often it changed lately. Kept for good, by the server; this only shows it.
let ipHist = null;     // null while closed, else { state: "loading" | "error" | "ok", data }
const IP_HIST_URL = "/api/externalip/history", IP_HIST_EXPORT_URL = "/api/externalip/history/export";

function ipHistoryHtml(d) {
  if (!d.rows.length) return `<div class="watch-note">No address has been recorded yet. Press Look it up.</div>`;
  const when = iso => new Date(iso).toLocaleString([], { year: "numeric", month: "short", day: "numeric", hour: "numeric", minute: "2-digit" });
  const dur = h => fmtDur(h * 36e5);
  const c = d.changes || {};
  const counts = [[c.d30, "30 days"], [c.d90, "90 days"], [c.d180, "180 days"], [c.d365, "365 days"]]
    .map(([n, label]) => `<span class="iph-count"><b>${Number(n || 0).toLocaleString()}</b> ${Number(n) === 1 ? "change" : "changes"} in ${label}</span>`).join("");
  const since = d.trackedSince ? `BAMF has recorded this since ${esc(when(d.trackedSince))}; changes before then can't be counted.` : "";
  const rows = d.rows.map(r => `<div class="iph-row"><span class="iph-ip mono">${esc(r.ip)}</span>${r.current ? `<span class="iph-cur">current</span>` : ""}` +
    `<span class="iph-line">First seen ${esc(when(r.firstSeen))} · last seen ${esc(when(r.lastSeen))}</span>` +
    `<span class="iph-line"><b>Observed for ${esc(dur(r.observedHours))}</b> · <b>in use for ${esc(dur(r.inUseHours))}${r.current ? " so far" : ""}</b></span></div>`).join("");
  return `<div class="iph-counts" role="group" aria-label="How often the address changed">${counts}</div>` +
    `<div class="svc-row" style="margin:4px 0"><a class="blk-csv" href="${IP_HIST_EXPORT_URL}" download title="Every address, for a spreadsheet">Download CSV</a></div>` +
    `<div class="iph-scroll" tabindex="0" role="region" aria-label="Every public address, newest first">${rows}</div>` +
    `<div class="watch-note">Observed is from the first time BAMF saw the address to the last. In use is until the next address was seen, so it can be longer: it counts the time between looks. ${since}</div>`;
}

function ipHistPanelHtml() {
  if (!ipHist) return "";
  const inner = ipHist.state === "loading" ? `<div class="watch-note" role="status">Loading the history…</div>`
    : ipHist.state === "error" ? `<div class="watch-note" role="alert">Couldn't load the history: BAMF didn't answer. <button type="button" class="toggle" id="svcIpHistRetry">Try again</button></div>`
    : ipHistoryHtml(ipHist.data);
  return `<div class="iph-panel" id="svcIpHist">${inner}</div>`;
}

// The card is drawn again each time, so the address button gets the keyboard back if it had it.
const ipButton = () => typeof document !== "undefined" && document.getElementById ? document.getElementById("svcIp") : null;
const ipButtonHasFocus = () => typeof document !== "undefined" && !!document.activeElement && document.activeElement.id === "svcIp";
function redrawServices(keepFocus) { renderServices(); const b = keepFocus ? ipButton() : null; if (b && b.focus) b.focus(); }

async function loadIpHist(quiet) {
  const keep = ipButtonHasFocus();
  if (!quiet) { ipHist = { state: "loading" }; redrawServices(keep); }
  try {
    const r = await fetch(IP_HIST_URL);
    if (!r.ok) throw new Error(String(r.status));
    if (ipHist) ipHist = { state: "ok", data: await r.json() };
  } catch { if (ipHist && !quiet) ipHist = { state: "error" }; }
  redrawServices(keep);
}

function toggleIpHist() {
  if (ipHist) { const keep = ipButtonHasFocus(); ipHist = null; redrawServices(keep); } else loadIpHist(false);
}

// The public address: what BAMF last learned, where from and how long it has been that, with a button to
// ask again now. Learned from the speed test, the daily GreyNoise check, or this button.
const IP_SOURCES = { speedtest: "the speed test", greynoise: "the GreyNoise check", lookup: "a lookup", watch: "the address watch" };
function externalIpHtml(x) {
  const ask = label => `<button type="button" class="toggle" id="svcLookup" title="Asks Cloudflare which address this network appears from: one request for a file of no bytes">${label}</button>`;
  if (!x) return `<div class="svc-row">${ask("Look it up")}</div><div class="watch-note" style="margin-top:4px">Not known yet. BAMF learns it from the speed test (Settings → Internet), the daily GreyNoise check (Settings → Security) or the button above, which asks Cloudflare once.</div>`;
  return `<div class="svc-row"><button type="button" class="svc-ip svc-ip-btn mono" id="svcIp" aria-expanded="${!!ipHist}" title="${ipHist ? "Hide" : "Show"} every address this network has had">${esc(x.ip)}</button><button type="button" class="toggle" id="svcCopy" title="Copy this address">Copy</button>${ask("Check now")}` +
    `<span class="meta">from ${esc(IP_SOURCES[x.source] || x.source)}, ${esc(fmtAgo(x.at))}</span></div>` +
    `<div class="watch-note" style="margin-top:2px">${x.previous
      ? `Changed ${esc(fmtAgo(x.changedAt))}; it was ${esc(x.previous)}.`
      : `The same address since ${esc(fmtAgo(x.since))}, as far as BAMF has seen.`}</div>` + ipHistPanelHtml();
}

// The DHCP check: what BAMF's own DISCOVER got back on each network. Read with the Network services card, set in Settings → Scanning.
let dhcpProbeCache = null;
async function loadDhcpProbe() {
  bindDhcpProbe();
  try {
    const r = await fetch("/api/dhcp-probe");
    if (!r.ok) return;
    dhcpProbeCache = await r.json();
    renderDhcpProbeSetting();
    if (typeof renderServices === "function" && view === "activity") renderServices();
  } catch { /* keep the last */ }
}
function renderDhcpProbeSetting() {
  const d = dhcpProbeCache, sel = $("setDhcpProbe");
  if (!d || !sel) return;
  sel.value = !d.enabled ? "off" : ["6", "12", "24", "168"].includes(String(d.hours)) ? String(d.hours) : "24";
  $("dhcpClientMac").textContent = d.clientMac || "";
  const gw = $("setDhcpGateway");
  if (gw) { setToggleState(gw, d.alertOnGateway !== false); gw.title = d.alertOnGateway !== false ? "BAMF alerts when an offer names a different gateway - click to stop" : "Click to be told when an offer names a different gateway"; }
  const quiet = $("setDhcpSilent");
  if (quiet) { setToggleState(quiet, d.alertOnSilence !== false); quiet.title = d.alertOnSilence !== false ? "BAMF alerts when DHCP goes quiet - click to stop" : "Click to be told when a network's DHCP goes quiet"; }
  const l = d.last;
  const servers = l ? new Set((l.networks || []).flatMap(n => (n.offers || []).map(o => o.server))).size : 0;
  $("dhcpProbeStatus").textContent = !d.enabled ? "Off."
    : !l ? "On, and not asked yet."
    : l.error ? `Last asked ${fmtAgo(l.at)}: ${l.error}`
    : `Last asked ${fmtAgo(l.at)}: ${servers} server${servers === 1 ? "" : "s"} answered on ${(l.networks || []).filter(n => !n.error || n.offers.length).length} network${(l.networks || []).length === 1 ? "" : "s"}.`;
}
let dhcpProbeBound = false;
function bindDhcpProbe() {
  const sel = document.getElementById("setDhcpProbe"), run = document.getElementById("setDhcpProbeRun"), quiet = document.getElementById("setDhcpSilent");
  if (dhcpProbeBound || !sel || !run) return;
  dhcpProbeBound = true;
  const gwBtn = document.getElementById("setDhcpGateway");
  if (gwBtn) gwBtn.onclick = async () => {
    const next = !(dhcpProbeCache && dhcpProbeCache.alertOnGateway !== false);
    try {
      const r = await fetch("/api/settings/dhcp-probe", { method: "POST", headers: { "Content-Type": "application/json" }, body: JSON.stringify({ alertOnGateway: next }) });
      if (!r.ok) throw new Error();
      dhcpProbeCache = await r.json(); renderDhcpProbeSetting();
      toast(next ? "BAMF will alert when an offer names a different gateway" : "BAMF won't alert on a different gateway");
    } catch { toast("Couldn't save that"); }
  };
  if (quiet) quiet.onclick = async () => {
    const next = !(dhcpProbeCache && dhcpProbeCache.alertOnSilence !== false);
    try {
      const r = await fetch("/api/settings/dhcp-probe", { method: "POST", headers: { "Content-Type": "application/json" }, body: JSON.stringify({ alertOnSilence: next }) });
      if (!r.ok) throw new Error();
      dhcpProbeCache = await r.json(); renderDhcpProbeSetting();
      toast(next ? "BAMF will alert when DHCP goes quiet" : "BAMF won't alert when DHCP goes quiet");
    } catch { toast("Couldn't save that"); }
  };
  sel.onchange = async () => {
    const v = sel.value;
    const body = v === "off" ? { enabled: false } : { enabled: true, hours: Number(v) };
    try {
      const r = await fetch("/api/settings/dhcp-probe", { method: "POST", headers: { "Content-Type": "application/json" }, body: JSON.stringify(body) });
      if (!r.ok) throw new Error();
      dhcpProbeCache = await r.json(); renderDhcpProbeSetting();
      toast(v === "off" ? "BAMF won't ask for DHCP offers" : "BAMF will ask for DHCP offers " + sel.options[sel.selectedIndex].text.toLowerCase());
    } catch { toast("Couldn't save that"); }
  };
  run.onclick = async () => {
    run.disabled = true; run.textContent = "Asking\u2026";
    try {
      const r = await fetch("/api/dhcp-probe/run", { method: "POST" });
      const d = await r.json().catch(() => ({}));
      if (!r.ok) { toast(d.error || "Couldn't ask"); }
      else { dhcpProbeCache = d; renderDhcpProbeSetting(); if (view === "activity") renderServices(); toast("Asked: see the DHCP block in Network services"); }
    } catch { toast("Couldn't reach BAMF"); }
    run.disabled = false; run.textContent = "Ask now";
  };
}

// One offer, as a line: what it would lease, and what it tells a client to use.
function dhcpOfferLine(o) {
  const bits = [];
  if (o.gateways && o.gateways.length) bits.push("gateway " + o.gateways.join(", "));
  if (o.dns && o.dns.length) bits.push("DNS " + o.dns.join(", "));
  if (o.domain) bits.push("domain " + o.domain);
  if (o.mask) bits.push("mask " + o.mask);
  if (o.leaseSeconds != null) bits.push("lease " + (o.leaseSeconds >= 86400 ? Math.round(o.leaseSeconds / 86400) + " d" : o.leaseSeconds >= 3600 ? Math.round(o.leaseSeconds / 3600) + " h" : Math.round(o.leaseSeconds / 60) + " min"));
  return bits.join(" · ");
}

function renderServices() {
  const body = $("servicesBody");
  if (!body) return;
  const t = trafficCache || {}, st = t.status || {}, sec = securityCache || {}, wan = wanCache || {};
  const block = svcBlock;
  const note = text => `<div class="watch-note" style="margin-top:0">${text}</div>`;
  const trust = (kind, ip, trusted) => `<button type="button" class="toggle" data-kind="${kind}" data-ip="${esc(ip)}" data-trusted="${trusted ? 0 : 1}" title="${trusted ? "Forget this server, so it alerts if seen again" : "Trust this server, so it never alerts"}">${trusted ? "Forget" : "Trust"}</button>`;
  const html = [];

  // The public address.
  const x = wan.externalIp;
  html.push(block("Internet address", externalIpHtml(x)));

  // Each network's gateway.
  const places = Object.entries(networkPlaces || {}).filter(([cidr]) => network === "all" || network === cidr).sort((a, b) => a[0].localeCompare(b[0], undefined, { numeric: true }));
  const gws = places.filter(([, p]) => p && p.gateway).map(([cidr, p]) => {
    const h = hosts.find(y => y.ip === p.gateway && !y.forgotten && !y.remote);
    const ms = h && h.online && h.latencyMs != null ? ` · answers in ${h.latencyMs} ms` : h && !h.online ? " · not answering" : "";
    return `<div class="svc-row"><span class="mono">${esc(p.gateway)}</span><span class="meta">${esc(h ? dispName(h) + " · " : "")}${esc(cidr)}${esc(ms)}</span></div>`;
  });
  // What the DHCP offers say the gateway is, where it adds to or differs from the route.
  const probe = dhcpProbeCache && dhcpProbeCache.last;
  const probeNets = probe ? (probe.networks || []).filter(n => network === "all" || network === n.subnet) : [];
  const viaDhcp = [];
  for (const n of probeNets) {
    const known = (networkPlaces[n.subnet] || {}).gateway;
    for (const o of n.offers || []) for (const g of o.gateways || []) {
      if (g === known || viaDhcp.some(v => v.g === g && v.subnet === n.subnet)) continue;
      viaDhcp.push({ g, subnet: n.subnet, server: o.server, differs: !!known });
    }
  }
  for (const v of viaDhcp) {
    const h = hosts.find(y => y.ip === v.g && !y.forgotten && !y.remote);
    gws.push(`<div class="svc-row"><span class="mono">${esc(v.g)}</span><span class="meta">${esc(h ? dispName(h) + " · " : "")}${esc(v.subnet)} · ${v.differs ? "DHCP from " + esc(v.server) + " says this, not the route's gateway" : "from the DHCP offer of " + esc(v.server)}</span></div>`);
  }
  html.push(block("Gateway", gws.join("") || note("No gateway known.")));

  // DHCP and DNS, from the traffic monitor.
  const watching = st.available && st.enabled && st.running;
  const why = !st.available ? "The traffic monitor needs the Npcap driver, which isn't installed."
    : !st.enabled ? "Off. Turn on the traffic monitor in Settings → Scanning and BAMF will hear who hands out addresses and answers DNS."
    : !st.running ? "The traffic monitor isn't running" + (st.error ? ": " + st.error : ".") : "";
  const offersBy = new Map();
  for (const n of probe ? probe.networks || [] : []) for (const o of n.offers || []) { if (!offersBy.has(o.server)) offersBy.set(o.server, []); offersBy.get(o.server).push({ ...o, subnet: n.subnet }); }
  const dhcpRows = (t.dhcp || []).map(d => {
    const offs = offersBy.get(d.ip) || [];
    const detail = offs.map(o => `<div class="watch-note" style="margin:2px 0 0 0">${esc(o.subnet)}: would offer ${esc(o.offered)}${dhcpOfferLine(o) ? " · " + esc(dhcpOfferLine(o)) : ""}</div>`).join("");
    // A trusted server not heard since the list was last saved: kept, so it doesn't vanish from the card, but there is nothing to say about it yet.
    if (!d.lastSeen) return `<div class="svc-row"><span class="mono">${esc(d.ip)}</span><span class="meta">${esc(d.name && d.name !== d.mac ? d.name + " · " : "")}trusted · not heard yet</span>${trust("dhcp", d.ip, d.trusted)}</div>${detail}`;
    return `<div class="svc-row"><span class="mono">${esc(d.ip)}</span><span class="meta">${esc(d.name && d.name !== d.mac ? d.name + " · " : "")}${esc(d.mac || "address not learned")} · ${d.offers} offer${d.offers === 1 ? "" : "s"} · last ${esc(fmtAgo(d.lastSeen))}${offs.length ? " · answered BAMF's own check" : ""}</span>${trust("dhcp", d.ip, d.trusted)}</div>${detail}`;
  });
  const probeNote = !dhcpProbeCache ? "" : !dhcpProbeCache.enabled ? note("BAMF's own DHCP check is off. Settings → Scanning switches it on.")
    : !probe ? note("BAMF's own DHCP check hasn't run yet.")
    : probe.error ? note(`BAMF's own DHCP check, ${esc(fmtAgo(probe.at))}: ${esc(probe.error)}`)
    : note(`BAMF asked on ${probe.networks.length} network${probe.networks.length === 1 ? "" : "s"} ${esc(fmtAgo(probe.at))}` +
        probeNets.filter(n => !(n.offers || []).length).map(n => `; nothing answered on ${esc(n.subnet)}${n.error ? " (" + esc(n.error) + ")" : ""}`).join("") +
        ` <button type="button" class="toggle" id="dhcpAskNow" style="margin-left:6px">Ask again</button>`);
  html.push(block("DHCP", (dhcpRows.join("") || note(watching ? "No DHCP offer heard yet. One turns up the next time a device asks for an address." : probe && !probe.error ? "" : why)) + probeNote));
  const raRows = (t.ra || []).map(r =>
    `<div class="svc-row"><span class="mono">${esc(r.mac)}</span><span class="meta">${esc(r.name && r.name !== r.mac ? r.name + " · " : "")}${esc(r.ip)} · ${r.adverts} advert${r.adverts === 1 ? "" : "s"} · last ${esc(fmtAgo(r.lastSeen))}</span>${trust("ra", r.mac, r.trusted)}</div>`);
  const dnsSeen = new Set((t.dns || []).map(d => d.ip));
  const handed = [];
  for (const n of probeNets) for (const o of n.offers || []) for (const ip of o.dns || []) if (!handed.some(h => h.ip === ip && h.subnet === n.subnet)) handed.push({ ip, subnet: n.subnet, server: o.server });
  const handedRows = handed.map(h => {
    const dev = hosts.find(y => y.ip === h.ip && !y.forgotten && !y.remote);
    return `<div class="svc-row"><span class="mono">${esc(h.ip)}</span><span class="meta">${esc(dev ? dispName(dev) + " · " : "")}${esc(h.subnet)} · handed out by DHCP (${esc(h.server)})${dnsSeen.has(h.ip) ? "" : " · not heard answering yet"}</span></div>`;
  });
  html.push(block("DNS", ((t.dns || []).map(d => `<div class="svc-row"><span class="mono">${esc(d.ip)}</span><span class="meta">${esc(d.name ? d.name + " · " : "")}${d.clients} device${d.clients === 1 ? "" : "s"} · ${Number(d.queries).toLocaleString()} queries · last ${esc(fmtAgo(d.lastSeen))}</span>${trust("dns", d.ip, d.trusted)}</div>`).join("")
    + handedRows.filter((_, i) => !dnsSeen.has(handed[i].ip)).join(""))
    || note(watching ? "No DNS query heard yet." : why)));

  // IPv6 routers, from the router advertisements the traffic monitor has heard.
  html.push(block("IPv6 routers", raRows.join("") || note(watching ? "No IPv6 router has announced itself yet. Routers do it every few minutes." : why)));

  // UPnP, from the last health check.
  const up = sec.upnp;
  html.push(block("UPnP", up && (up.devices || []).length
    ? up.devices.map(u => { const h = hosts.find(y => y.id === u.hostId); return `<div class="svc-row"><span class="mono">${esc(u.ip)}</span><span class="meta">${esc(h ? dispName(h) + " · " : "")}${esc(u.server || "answers UPnP")} · any device can open ports through it</span></div>`; }).join("")
    : up ? note(`No router answered a UPnP search (${esc(fmtAgo(up.checkedAt))}).`)
    : note("Not checked yet. Scan → Health check asks your router.")));

  // mDNS, from the names and services devices announce.
  const mdns = hosts.filter(h => !h.remote && !h.ignored && !h.forgotten && inNetwork(h) && (h.mdnsName || h.mdnsServices));
  html.push(block("mDNS (Bonjour)", mdns.length
    ? note(`${mdns.length} device${mdns.length === 1 ? "" : "s"} announce${mdns.length === 1 ? "s" : ""} a name or services this way. BAMF listens, and uses what it hears to name and recognise them.`)
    : note("Nothing heard yet. It's on under Settings → Scanning; devices announce themselves every so often.")));

  // What the devices offer.
  const svc = servicesOnDevices(), shown = servicesAll ? svc : svc.slice(0, SERVICES_SHOWN);
  html.push(block("On your devices", svc.length
    ? shown.map(s => {
        const list = [...s.hosts.values()].sort((a, b) => dispName(a).localeCompare(dispName(b)));
        const chips = list.slice(0, 6).map(h => `<button type="button" class="svc-chip${h.online ? "" : " off"}" data-id="${h.id}" title="${esc(dispName(h) + " · " + h.ip)}">${esc(dispName(h))}</button>`).join("");
        return `<div class="svc-row top"><span class="svc-name">${esc(s.label)}</span><span class="svc-count" title="${esc([...s.how].join(" and "))}">${list.length}</span><span class="svc-chips">${chips}${list.length > 6 ? `<span class="meta">+${list.length - 6} more</span>` : ""}</span></div>`;
      }).join("") + (svc.length > SERVICES_SHOWN ? `<button type="button" class="toggle" id="svcMore" style="margin-top:6px">${servicesAll ? "Show fewer" : `Show all ${svc.length}`}</button>` : "")
    : note("None seen. Ports found open by a scan, and services devices announce over mDNS, are listed here. Scan → Health check scans the common ports of every device that's online.")));

  html.push(connectionsHtml());
  $("servicesSub").textContent = network === "all" ? "What BAMF has seen providing a service on your networks." : `What BAMF has seen providing a service on ${network}.`;
  body.innerHTML = html.join("");

  body.querySelectorAll("button[data-kind]").forEach(b => b.onclick = async () => {
    await fetch("/api/traffic/trust", { method: "POST", headers: { "Content-Type": "application/json" },
      body: JSON.stringify({ kind: b.dataset.kind, ip: b.dataset.ip, trusted: b.dataset.trusted === "1" }) });
    toast(b.dataset.trusted === "1" ? `${esc(b.dataset.ip)} is trusted: it won't alert` : `${esc(b.dataset.ip)} forgotten: it alerts if seen again`);
    try { trafficCache = await loadTraffic(); } catch { }
    renderTrafficCards();
  });
  body.querySelectorAll(".svc-chip").forEach(b => b.onclick = () => jumpToHost(Number(b.dataset.id)));
  const more = $("svcMore"); if (more) more.onclick = () => { servicesAll = !servicesAll; renderServices(); };
  const askNow = $("dhcpAskNow");
  if (askNow) askNow.onclick = async () => {
    askNow.disabled = true; askNow.textContent = "Asking\u2026";
    try {
      const r = await fetch("/api/dhcp-probe/run", { method: "POST" });
      const d = await r.json().catch(() => ({}));
      if (r.ok) { dhcpProbeCache = d; renderDhcpProbeSetting(); renderServices(); } else { toast(d.error || "Couldn't ask"); askNow.disabled = false; askNow.textContent = "Ask again"; }
    } catch { toast("Couldn't reach BAMF"); askNow.disabled = false; askNow.textContent = "Ask again"; }
  };
  const look = $("svcLookup");
  if (look) look.onclick = async () => {
    look.disabled = true; look.textContent = "Looking…";
    try {
      const r = await fetch("/api/externalip/lookup", { method: "POST" });
      const d = await r.json().catch(() => ({}));
      if (!r.ok) toast(esc(d.error || "Couldn't look it up."));
      else {
        if (wanCache) wanCache.externalIp = d.externalIp; else await loadWan(true);
        toast(d.changed ? `Your address changed: it's now ${esc(d.externalIp.ip)}` : `Your address is ${esc(d.externalIp.ip)}`);
        if (ipHist) loadIpHist(true);       // an open history shows what it just learned
      }
    } catch { toast("Couldn't reach BAMF."); }
    renderServices();
  };
  const ipBtn = $("svcIp"); if (ipBtn) ipBtn.onclick = toggleIpHist;
  const ipRetry = $("svcIpHistRetry"); if (ipRetry) ipRetry.onclick = () => loadIpHist(false);
  const copy = $("svcCopy");
  if (copy) copy.onclick = async () => {
    try { await navigator.clipboard.writeText(x.ip); toast("Copied " + esc(x.ip)); } catch { toast("Couldn't copy: select the address and copy it"); }
  };
}
