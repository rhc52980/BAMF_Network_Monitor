function renderArpToggle() {
  const t = $("setArp");
  setToggleState(t, activeArp.enabled);
  t.classList.toggle("nodriver", activeArp.enabled && !activeArp.npcapAvailable);
  const lbl = $("arpToggleLbl");
  if (lbl) lbl.textContent = activeArp.npcapAvailable
    ? (activeArp.enabled ? "Driver found — sending raw ARP." : "Driver found.")
    : (activeArp.enabled ? "Driver not installed — running the ping sweep instead." : "");
  t.title = !activeArp.npcapAvailable
    ? (activeArp.enabled
        ? "Active ARP is on, but the Npcap driver isn't installed - running ping sweep. Install it from npcap.com."
        : "Turn on active ARP scanning (needs the Npcap driver from npcap.com)")
    : (activeArp.enabled
        ? "Active ARP scanning is on - click to switch to ping sweep"
        : "Click to turn on active ARP scanning");
}

// ---- The New tab's length ----
$("setNewDaysSave").onclick = async () => {
  const days = Math.round(Number($("setNewDays").value));
  try {
    const r = await fetch("/api/settings/newdays", { method: "POST", headers: { "Content-Type": "application/json" }, body: JSON.stringify({ days }) });
    const d = await r.json().catch(() => ({}));
    if (!r.ok) { toast(d.error || "Couldn't save that"); return; }
    newDays = d.days;
    render();
    toast(`A device counts as new for ${d.days} day${d.days === 1 ? "" : "s"}, or until it's marked known`);
  } catch (e) { console.error(e); toast("Couldn't save that - see the server log"); }
};

function renderUpdateToggle() {
  const t = $("setUpd");
  const on = !!(updateInfo && updateInfo.enabled);
  setToggleState(t, on);
  t.title = on
    ? "Checking GitHub once a day for a newer release - click to stop"
    : "Off. Click to check GitHub once a day for a newer release (read-only; nothing is downloaded)";

  // Hide the badge when checking is off, even if a previous check found one —
  // otherwise turning the feature off leaves its result on screen.
  const badge = $("updateBadge");
  if (on && updateInfo && updateInfo.available && updateInfo.latest) {
    badge.hidden = false;
    badge.textContent = "update " + updateInfo.latest;
    badge.href = updateInfo.url || "#";
    badge.title = `BAMF ${updateInfo.latest} is available (you're on ${appVersion || "?"}) - opens the release page`;
  } else {
    badge.hidden = true;
  }

  // The Settings row gets the words; the header badge stays for the one case
  // worth interrupting for, a release that is actually newer.
  const status = $("setUpdStatus");
  if (status) {
    if (!on) status.textContent = "Off.";
    else if (updateInfo && updateInfo.available && updateInfo.latest)
      status.textContent = `${updateInfo.latest} is available — you're on ${appVersion || "?"}.`;
    else if (updateInfo && updateInfo.checkedUtc)
      status.textContent = `You're on the latest release (checked ${fmtAgo(updateInfo.checkedUtc)}).`;
    else status.textContent = "On — the first check runs shortly.";
  }
}

$("setUpd").onclick = async () => {
  const next = !(updateInfo && updateInfo.enabled);
  try {
    const r = await fetch("/api/settings/update-check", {
      method: "POST",
      headers: { "Content-Type": "application/json" },
      body: JSON.stringify({ enabled: next }),
    });
    const d = await r.json();
    updateInfo = { ...(updateInfo || {}), enabled: next, available: d.available, latest: d.latest, url: d.url };
    renderUpdateToggle();
    toast(!next
      ? "Update checks off"
      : d.available
        ? `Update available: <span class="mono">${esc(d.latest)}</span>`
        : "Update checks on — you're on the latest release");
  } catch (e) { console.error(e); }
};

function renderTrafficToggle() {
  const t = $("setTraffic");
  if (!t) return;
  const st = trafficStatus || {};
  setToggleState(t, !!st.enabled);
  $("setTrafficStatus").textContent = !st.available ? "The Npcap driver isn't installed, so this does nothing."
    : !st.enabled ? "Off."
    : st.running ? `Watching ${(st.interfaces || []).join(", ")} since ${fmtAgo(st.since).replace(" ago", "")} ago.`
    : st.error ? "Not running: " + st.error : "Starting with the next scan.";
  t.title = st.enabled ? "The traffic monitor is on - click to turn it off" : "Click to watch bytes per device and DHCP/DNS servers";
}
$("setTraffic").onclick = async () => {
  const next = !(trafficStatus && trafficStatus.enabled);
  try {
    const r = await fetch("/api/settings/traffic-monitor", {
      method: "POST", headers: { "Content-Type": "application/json" }, body: JSON.stringify({ enabled: next }),
    });
    if (!r.ok) throw new Error("HTTP " + r.status);
    trafficStatus = { ...trafficStatus, enabled: next };
    renderTrafficToggle();
    toast(next ? "Traffic monitor on: it starts with the next scan" : "Traffic monitor off: it stops with the next scan");
  } catch (e) { console.error(e); toast("Couldn't save that - see the server log"); }
};

// Names from the router: its status, Import now, and copying the names over.
async function loadRouterImport() {
  try { renderRouterImport(await (await fetch("/api/router-import")).json()); } catch { }
}
function renderRouterImport(st) {
  const named = hosts.filter(h => h.routerName).length;
  $("routerStatus").textContent = !st.enabled
    ? (named ? `${named} device${named === 1 ? " has" : "s have"} a name from Firewalla or an earlier import. ` : "") + "Router import isn't set up: add Bamf:RouterImport to appsettings.json; the README has an example for each router."
    : `${st.kind} at ${st.host}` + (st.lastRun ? ` · last read ${fmtAgo(st.lastRun)}` : " · not read yet")
      + (st.error ? ` · failed: ${st.error}` : st.lastRun ? ` · ${st.count} named device${st.count === 1 ? "" : "s"}, ${named} of them seen by BAMF` : "");
  $("routerRun").disabled = !st.enabled;
  $("routerApply").disabled = !named;
}
$("routerRun").onclick = async () => {
  const b = $("routerRun"); b.disabled = true; b.textContent = "Reading…";
  try {
    const r = await fetch("/api/router-import/run", { method: "POST" });
    const st = await r.json();
    await refresh();
    renderRouterImport(st);
    toast(r.ok ? `Read ${st.count} name${st.count === 1 ? "" : "s"} from the router` : "The router didn't answer: " + (st.error || r.status));
  } catch (e) { toast("Couldn't reach BAMF"); }
  finally { b.textContent = "Import now"; }
};
$("routerApply").onclick = async () => {
  try {
    const r = await fetch("/api/router-import/apply", { method: "POST", headers: { "Content-Type": "application/json" }, body: JSON.stringify({ overwrite: false }) });
    const d = await r.json();
    await refresh();
    toast(d.named ? `Named ${d.named} device${d.named === 1 ? "" : "s"} from the router` : "Every device the router names already has a name");
  } catch { toast("Couldn't save the names"); }
};

function renderGreyNoiseToggle() {
  const t = $("setGreyNoise");
  if (!t) return;
  const on = !!(greynoiseCache && greynoiseCache.enabled);
  setToggleState(t, on);
  t.title = on ? "BAMF checks your public address with GreyNoise daily - click to stop" : "Click to have BAMF check your public address with GreyNoise daily";
  $("setGreyNoiseStatus").textContent = on ? greyNoiseLine().text : "";
}
$("setGreyNoise").onclick = async () => {
  const next = !(greynoiseCache && greynoiseCache.enabled);
  const t = $("setGreyNoise");
  if (next) $("setGreyNoiseStatus").textContent = "Checking…";
  try {
    const r = await fetch("/api/settings/greynoise", { method: "POST", headers: { "Content-Type": "application/json" }, body: JSON.stringify({ enabled: next }) });
    if (!r.ok) throw new Error("HTTP " + r.status);
    greynoiseCache = await r.json();
    renderGreyNoiseToggle();
    renderHygiene();
    toast(!next ? "The GreyNoise check is off: BAMF won't contact GreyNoise or ipify"
      : greynoiseCache.result && greynoiseCache.result.noise ? "GreyNoise has seen your address scanning the internet: see the hygiene card"
      : greynoiseCache.result && greynoiseCache.result.error ? "GreyNoise check on, but this one failed: " + greynoiseCache.result.error
      : "GreyNoise check on: your address hasn't been seen scanning");
  } catch (e) { console.error(e); toast("Couldn't save that - see the server log"); renderGreyNoiseToggle(); }
};
function renderArpWatchToggle() {
  const t = $("setArpWatch");
  if (!t) return;
  setToggleState(t, arpWatch);
  t.title = arpWatch ? "The ARP watch is on - click to stop it" : "Click to watch for IP conflicts and a changed gateway";
}
function renderIpv6WatchToggle() {
  const t = $("setIpv6Watch");
  if (!t) return;
  setToggleState(t, ipv6Watch);
  t.title = ipv6Watch ? "IPv6 addresses are watched - click to stop" : "Click to watch devices' IPv6 addresses";
}
function renderRaWatchToggle() {
  const t = $("setRaWatch");
  if (!t) return;
  setToggleState(t, raWatch);
  t.title = raWatch ? "A new IPv6 router alerts - click to stop" : "Click to be told when a new device announces itself as an IPv6 router";
}
function renderBypassToggles() {
  for (const [id, on, yes, no] of [
    ["setDnsBypassWatch", dnsBypassWatch, "Devices that skip your DNS are listed on Activity - click to stop", "Click to list the devices that ask a DNS server other than your network's"],
    ["setDnsBypassAlert", dnsBypassAlert, "A device that skips your DNS alerts, once - click to stop", "Click to be told, once per device, when it starts asking a DNS server other than your network's"],
    ["setSameHints", sameHints, "Records that look like one phone are offered as one - click to stop", "Click to have records that look like one phone offered as one device"],
    ["setNetNamesAlerts", netNamesAlerts, "Alerts name a network as you named it - click to stop", "Click to have alerts name a network as you named it, with its range"],
  ]) { const t = $(id); if (t) { setToggleState(t, on); t.title = on ? yes : no; } }
}
function renderOffHoursToggle() {
  const t = $("setOffHours");
  if (!t) return;
  setToggleState(t, offHoursAlert);
  t.title = offHoursAlert ? "A device on in its off hours alerts - click to stop" : "Click to be told when a device is on in the hours it should be off";
}
function renderTakeoverToggle() {
  const t = $("setTakeoverAlert");
  if (!t) return;
  setToggleState(t, takeoverAlert);
  t.title = takeoverAlert ? "A device taking over another's address alerts - click to stop" : "Click to be told when a device takes over another's address";
}
function renderCertWatchToggle() {
  const t = $("setCertWatch");
  if (!t) return;
  setToggleState(t, certWatch);
  t.title = certWatch ? "Certificates are checked every morning - click to stop" : "Click to check HTTPS certificates every morning";
}
function renderFlowToggles() {
  for (const [id, on, yes, no] of [
    ["setFlowWatch", flowWatch, "Where devices talk is watched, and scans are noticed - click to stop", "Click to watch where devices talk and notice scans"],
    ["setSpikeAlert", spikeAlert, "A device that moves far more than usual in a day is reported - click to stop", "Click to be told when a device moves far more than usual"],
    ["setFirstWeek", firstWeekReport, "Each new device gets a first-week report - click to stop", "Click to get a report on each new device after its first week"],
  ]) { const t = $(id); if (t) { setToggleState(t, on); t.title = on ? yes : no; } }
}
for (const [id, url, get, set, on, off] of [
  ["setArpWatch", "/api/settings/arp-watch", () => arpWatch, v => { arpWatch = v; renderArpWatchToggle(); },
    "The ARP watch is on", "The ARP watch is off"],
  ["setCertWatch", "/api/settings/cert-watch", () => certWatch, v => { certWatch = v; renderCertWatchToggle(); },
    "Certificates will be checked every morning at 4:30", "The certificate watch is off"],
  ["setIpv6Watch", "/api/settings/ipv6-watch", () => ipv6Watch, v => { ipv6Watch = v; renderIpv6WatchToggle(); },
    "IPv6 addresses will be watched", "The IPv6 watch is off"],
  ["setTakeoverAlert", "/api/settings/takeover-alert", () => takeoverAlert, v => { takeoverAlert = v; renderTakeoverToggle(); },
    "A device taking over another's address will alert", "The address takeover alert is off"],
  ["setRaWatch", "/api/settings/ra-watch", () => raWatch, v => { raWatch = v; renderRaWatchToggle(); },
    "A new IPv6 router will alert", "The router advertisement watch is off"],
  ["setOffHours", "/api/settings/off-hours-alert", () => offHoursAlert, v => { offHoursAlert = v; renderOffHoursToggle(); },
    "A device found on in its off hours will alert", "The off-hours alert is off"],
  ["setDnsBypassWatch", "/api/settings/dns-bypass-watch", () => dnsBypassWatch, v => { dnsBypassWatch = v; renderBypassToggles(); if (typeof renderBypass === "function") renderBypass(); },
    "Devices that skip your DNS will be listed on Activity", "The list of devices that skip your DNS is off"],
  ["setDnsBypassAlert", "/api/settings/dns-bypass-alert", () => dnsBypassAlert, v => { dnsBypassAlert = v; renderBypassToggles(); },
    "A device that skips your DNS will alert, once", "The alert for a device that skips your DNS is off"],
  ["setNetNamesAlerts", "/api/settings/network-names-in-alerts", () => netNamesAlerts, v => { netNamesAlerts = v; renderBypassToggles(); },
    "Alerts will name a network as you named it", "Alerts show a network's range alone"],
  ["setSameHints", "/api/settings/same-device-hints", () => sameHints, v => { sameHints = v; renderBypassToggles(); if (typeof loadSameDevice === "function") loadSameDevice(true); },
    "Records that look like one phone will be offered as one device", "Same-phone suggestions are off"],
  ["setFlowWatch", "/api/settings/flow-watch", () => flowWatch, v => { flowWatch = v; renderFlowToggles(); if (typeof loadFlows === "function") loadFlows(); },
    "Where devices talk is watched, and scans are noticed", "Where devices talk, and scans, are no longer watched"],
  ["setSpikeAlert", "/api/settings/spike-alert", () => spikeAlert, v => { spikeAlert = v; renderFlowToggles(); },
    "A device that moves far more than usual in a day will be reported", "The bandwidth spike alert is off"],
  ["setFirstWeek", "/api/settings/first-week-report", () => firstWeekReport, v => { firstWeekReport = v; renderFlowToggles(); },
    "Each new device will get a first-week report", "The first-week report is off"],
]) {
  $(id).onclick = async () => {
    const next = !get();
    try {
      const r = await fetch(url, { method: "POST", headers: { "Content-Type": "application/json" }, body: JSON.stringify({ enabled: next }) });
      if (!r.ok) throw new Error("HTTP " + r.status);
      set(next);
      toast(next ? on : off);
    } catch (e) { console.error(e); toast("Couldn't save that - see the server log"); }
  };
}
function renderLatencyToggle() {
  const t = $("setLatency");
  if (!t) return;
  setToggleState(t, latencyProbe);
  t.title = latencyProbe ? "Latency is measured after each scan - click to stop" : "Click to measure latency after each scan";
}
$("setLatency").onclick = async () => {
  const next = !latencyProbe;
  try {
    const r = await fetch("/api/settings/latency-probe", {
      method: "POST", headers: { "Content-Type": "application/json" }, body: JSON.stringify({ enabled: next }),
    });
    if (!r.ok) throw new Error("HTTP " + r.status);
    latencyProbe = next;
    renderLatencyToggle();
    toast(next ? "Latency will be measured after each scan" : "Latency measuring is off; the column keeps its last readings");
  } catch (e) { console.error(e); toast("Couldn't save that - see the server log"); }
};

// A watched device slow to answer: the switch and the ms it has to reach.
const ADDRESS_WATCH_CHOICES = [[15, "15 minutes"], [30, "30 minutes"], [60, "1 hour"], [360, "6 hours"], [720, "12 hours"], [1440, "24 hours"]];
function renderAddressWatch() {
  const t = $("setAddressWatch");
  if (!t) return;
  const every = $("setAddressWatchEvery");
  if (every) {
    if (!every.options.length) for (const [m, label] of ADDRESS_WATCH_CHOICES) { const o = document.createElement("option"); o.value = m; o.textContent = label; every.appendChild(o); }
    every.value = String(addressWatchMinutes);
  }
  setToggleState(t, addressWatch);
  t.title = addressWatch ? "A changed public address is reported - click to stop" : "Click to be told when your public IP address changes";
  const x = wanCache && wanCache.externalIp;
  $("setAddressWatchStatus").textContent = !addressWatch ? "Off." : x ? `Now ${x.ip}${x.previous ? `; changed ${fmtAgo(x.changedAt)}, from ${x.previous}` : `, the same since ${fmtAgo(x.since)}`}.` : "On; the address isn't known yet.";
}
// How often it asks: saved as soon as it is chosen, used within a minute. The Check now button on the Network services card is always there.
$("setAddressWatchEvery").onchange = async () => {
  const minutes = Number($("setAddressWatchEvery").value);
  try {
    const r = await fetch("/api/settings/address-watch", { method: "POST", headers: { "Content-Type": "application/json" }, body: JSON.stringify({ minutes }) });
    if (!r.ok) throw new Error("HTTP " + r.status);
    const d = await r.json();
    addressWatchMinutes = d.minutes;
    renderAddressWatch();
    const label = (ADDRESS_WATCH_CHOICES.find(c => c[0] === addressWatchMinutes) || [0, addressWatchMinutes + " minutes"])[1];
    toast(addressWatch ? `The address watch will ask every ${label}` : `Saved: every ${label}, once the watch is on`);
  } catch (e) { console.error(e); toast("Couldn't save that - see the server log"); renderAddressWatch(); }
};
$("setAddressWatch").onclick = async () => {
  const next = !addressWatch;
  $("setAddressWatchStatus").textContent = next ? "Checking\u2026" : "";
  try {
    const r = await fetch("/api/settings/address-watch", { method: "POST", headers: { "Content-Type": "application/json" }, body: JSON.stringify({ enabled: next }) });
    if (!r.ok) throw new Error("HTTP " + r.status);
    const d = await r.json();
    addressWatch = d.enabled;
    if (typeof d.minutes === "number") addressWatchMinutes = d.minutes;
    if (wanCache && d.externalIp) wanCache.externalIp = d.externalIp;
    renderAddressWatch();
    toast(addressWatch ? (d.error ? "The address watch is on, but the first look failed: " + d.error : "The address watch is on") : "The address watch is off");
  } catch (e) { console.error(e); toast("Couldn't save that - see the server log"); renderAddressWatch(); }
};
function renderSignInAlert() {
  const t = $("setSignInAlert");
  if (!t) return;
  setToggleState(t, signInAlert);
  t.title = signInAlert ? "A sign-in from a new address is reported - click to stop" : "Click to be told when BAMF is signed into from an address that never has";
}
$("setSignInAlert").onclick = async () => {
  const next = !signInAlert;
  try {
    const r = await fetch("/api/settings/sign-in-alert", { method: "POST", headers: { "Content-Type": "application/json" }, body: JSON.stringify({ enabled: next }) });
    if (!r.ok) throw new Error("HTTP " + r.status);
    signInAlert = (await r.json()).enabled;
    renderSignInAlert();
    toast(signInAlert ? "A sign-in from a new address will be reported" : "The new sign-in alert is off");
  } catch (e) { console.error(e); toast("Couldn't save that - see the server log"); renderSignInAlert(); }
};
function renderLatencyAlert() {
  const t = $("setLatencyAlert");
  if (!t) return;
  setToggleState(t, latencyAlert);
  t.title = latencyAlert ? "Watched devices slow to answer are reported - click to stop" : "Click to be told when a watched device is slow to answer";
  if (document.activeElement !== $("setLatencyAlertMs")) $("setLatencyAlertMs").value = latencyAlertMs;
  $("setLatencyAlertStatus").textContent = !latencyAlert ? "" : !latencyProbe ? "Latency measuring is off, so nothing is measured to alert on."
    : `Slow at ${latencyAlertMs} ms or more for five pings running.`;
}
async function saveLatencyAlert(body) {
  try {
    const r = await fetch("/api/settings/latency-alert", { method: "POST", headers: { "Content-Type": "application/json" }, body: JSON.stringify(body) });
    const d = await r.json().catch(() => ({}));
    if (!r.ok) { toast(d.error || "Couldn't save that"); renderLatencyAlert(); return false; }
    latencyAlert = d.enabled; latencyAlertMs = d.ms;
    renderLatencyAlert();
    return true;
  } catch (e) { console.error(e); toast("Couldn't save that - see the server log"); renderLatencyAlert(); return false; }
}
$("setLatencyAlert").onclick = async () => { if (await saveLatencyAlert({ enabled: !latencyAlert })) toast(latencyAlert ? "Watched devices slow to answer will be reported" : "The slow-device alert is off"); };
$("setLatencyAlertSave").onclick = async () => {
  const ms = Math.round(Number($("setLatencyAlertMs").value));
  if (await saveLatencyAlert({ ms })) toast(`A watched device is slow at ${latencyAlertMs} ms or more`);
};

// The DNS watch: the switch, and what it last found.
function renderDnsWatch() {
  const t = $("setDnsWatch");
  if (!t) return;
  setToggleState(t, dnsWatch);
  t.title = dnsWatch ? "The DNS watch is on - click to stop" : "Click to check this network's DNS once an hour";
  $("setDnsWatchStatus").textContent = dnsWatchLine().text;
}
function dnsWatchLine() {
  const r = securityCache && securityCache.dns;
  if (!dnsWatch) return { text: "Off.", bad: false };
  if (!r) return { text: "On, not checked yet.", bad: false };
  const when = fmtAgo(r.checkedAt);
  if (r.error && !r.server) return { text: `${r.error} Checked ${when}.`, bad: false };
  const bits = [];
  if (r.wrongAnswers && r.wrongAnswers.length) bits.push(`${r.server} answers wrongly for ${r.wrongAnswers.map(w => w.name).join(", ")}`);
  if (r.inventsAnswers) bits.push(`${r.server} makes up answers for names that don't exist`);
  if (r.newServers && r.newServers.length) bits.push(`new DNS server${r.newServers.length === 1 ? "" : "s"}: ${r.newServers.join(", ")}`);
  if (r.error) bits.push(r.error);
  return bits.length ? { text: `Checked ${when}: ${bits.join("; ")}.`, bad: true }
    : { text: `Checked ${when}: ${r.server} answers honestly for ${Object.keys((securityCache && securityCache.dnsCanaries) || {}).length || 3} names with fixed addresses and says "no such name" when it should.${(r.servers || []).length > 1 ? ` Servers: ${r.servers.join(", ")}.` : ""}`, bad: false };
}
$("setDnsWatch").onclick = async () => {
  const next = !dnsWatch;
  $("setDnsWatchStatus").textContent = next ? "Checking…" : "";
  try {
    const r = await fetch("/api/settings/dns-watch", { method: "POST", headers: { "Content-Type": "application/json" }, body: JSON.stringify({ enabled: next }) });
    if (!r.ok) throw new Error("HTTP " + r.status);
    const d = await r.json();
    dnsWatch = d.enabled;
    if (securityCache) securityCache.dns = d.result;
    else securityCache = { dns: d.result };
    renderDnsWatch();
    if (typeof renderHygiene === "function") renderHygiene();
    toast(next ? (dnsWatchLine().bad ? "DNS watch on: something to look at, see below" : "DNS watch on: your DNS checks out") : "The DNS watch is off");
  } catch (e) { console.error(e); toast("Couldn't save that - see the server log"); renderDnsWatch(); }
};

function renderRandToggle() {
  const t = $("setRand");
  setToggleState(t, autoIgnoreRandom);
  t.title = autoIgnoreRandom
    ? "New devices with randomized MACs are auto-filed under Ignored - click to disable"
    : "Click to auto-ignore new devices with randomized MACs (phone privacy addresses)";
}

$("wallOpen").onclick = () => {
  window.open("/wall" + (network !== "all" ? "?net=" + encodeURIComponent(network) : ""), "_blank", "noopener");
};

$("setRand").onclick = async () => {
  const next = !autoIgnoreRandom;
  try {
    await fetch("/api/settings/auto-ignore-random", {
      method: "POST",
      headers: { "Content-Type": "application/json" },
      body: JSON.stringify({ enabled: next }),
    });
    autoIgnoreRandom = next;
    renderRandToggle();
    toast(next
      ? "Auto-ignoring randomized MACs - applies to new devices from next scan"
      : "Randomized MACs will alert like any other new device");
  } catch (e) { console.error(e); }
};

$("setArp").onclick = async () => {
  const next = !activeArp.enabled;
  try {
    await fetch("/api/settings/active-arp", {
      method: "POST",
      headers: { "Content-Type": "application/json" },
      body: JSON.stringify({ enabled: next }),
    });
    activeArp.enabled = next;
    renderArpToggle();
    toast(next
      ? "Active ARP scanning on - takes effect next scan"
      : "Switched to ping sweep - takes effect next scan");
  } catch (e) { console.error(e); }
};

// ---- What's new ----
// The notes ship with BAMF, in whats-new.json, so they're there on a network
// that never reaches the internet. Each browser remembers the last version it
// was shown; when BAMF comes up newer, a strip under the header says so, and
// its button lists what changed in the versions in between. A browser that has
// never opened BAMF before starts at the current version with nothing to show.
// The version chip in the header opens the list any time.
let newsList = null, newsSince = null, newsChecked = false;
const verParts = v => String(v).split(/[^0-9.]/)[0].split(".").map(n => parseInt(n, 10) || 0);
function verCmp(a, b) {
  const x = verParts(a), y = verParts(b);
  for (let i = 0; i < Math.max(x.length, y.length); i++) { const d = (x[i] || 0) - (y[i] || 0); if (d) return d; }
  return 0;
}
function loadNews() {
  if (newsList) return Promise.resolve(newsList);
  return fetch("/whats-new.json", { cache: "no-cache" }).then(r => r.ok ? r.json() : null)
    .then(d => (newsList = (d && d.versions || []).slice().sort((a, b) => verCmp(b.version, a.version))))
    .catch(() => []);
}
function seenVersion() { try { return localStorage.getItem("bamf-seen-version"); } catch { return null; } }
function markSeen() { try { localStorage.setItem("bamf-seen-version", verParts(appVersion).join(".")); } catch {} }
async function checkNews() {
  if (newsChecked || !appVersion) return;
  newsChecked = true;
  const seen = seenVersion();
  if (!seen) { markSeen(); return; }
  if (verCmp(appVersion, seen) <= 0) return;
  const since = (await loadNews()).filter(v => verCmp(v.version, seen) > 0 && verCmp(v.version, appVersion) <= 0);
  if (!since.length) { markSeen(); return; }
  newsSince = seen;
  $("newsVer").textContent = verParts(appVersion).join(".");
  $("newsLead").textContent = since[0].items[0] || "";
  $("newsBar").hidden = false;
}
async function openNews() {
  const all = await loadNews();
  // From the strip: every version since the one this browser last saw. From
  // the chip: the last few, whatever has been seen.
  const list = newsSince ? all.filter(v => verCmp(v.version, newsSince) > 0 && verCmp(v.version, appVersion) <= 0)
    : all.filter(v => verCmp(v.version, appVersion) <= 0).slice(0, 5);
  const when = d => { const t = new Date(d + "T12:00:00"); return isNaN(t) ? "" : t.toLocaleDateString([], { month: "short", day: "numeric", year: "numeric" }); };
  $("newsBody").innerHTML = list.length
    ? list.map(v => `<div class="news-ver">${esc(v.version)}<span>${esc(when(v.date))}</span></div>` +
        `<ul class="news-list">${(v.items || []).map(i => `<li>${esc(i)}</li>`).join("")}</ul>`).join("")
    : `<p class="modal-help">No notes for this version.</p>`;
  $("newsAll").href = (repoUrl || "https://github.com/rhc52980/BAMF_Network_Monitor") + "/releases";
  $("newsModal").hidden = false;
}
function closeNews() {
  $("newsModal").hidden = true;
  if (newsSince) { newsSince = null; markSeen(); $("newsBar").hidden = true; }
}
$("newsOpen").onclick = openNews;
$("newsDismiss").onclick = () => { newsSince = null; markSeen(); $("newsBar").hidden = true; };
$("newsClose").onclick = closeNews;
$("newsModal").onclick = e => { if (e.target.id === "newsModal") closeNews(); };
$("version").onclick = openNews;
$("version").onkeydown = e => { if (e.key === "Enter" || e.key === " ") { e.preventDefault(); openNews(); } };
$("freeModal").onclick = e => { if (e.target.id === "freeModal") $("freeModal").hidden = true; };
$("scanCancel").onclick = () => { $("scanModal").hidden = true; };
$("scanModal").onclick = e => { if (e.target.id === "scanModal") $("scanModal").hidden = true; };
$("scanPortsMode").onchange = e => {
  $("scanCustomRow").style.display = e.target.value === "custom" ? "" : "none";
};
$("scanTarget").onchange = e => {
  const isIp = e.target.value === "ip";
  $("scanIpRow").style.display = isIp ? "" : "none";
  if (isIp) $("scanIp").focus();
};
$("scanIp").onkeydown = e => { if (e.key === "Enter") { e.preventDefault(); $("scanGo").click(); } };
$("scanGo").onclick = async () => {
  const target = $("scanTarget").value;
  const mode = $("scanPortsMode").value;
  const custom = $("scanCustom").value.trim();
  if (mode === "custom" && !custom) { $("scanResult").innerHTML = '<span class="scan-progress">Enter a port list first.</span>'; return; }

  const params = new URLSearchParams();
  if (mode === "custom") params.set("ports", custom);
  const portLabel = mode === "custom" ? ("ports " + custom) : "common";

  // Single arbitrary IP, or a wildcard pattern expanded across your networks.
  if (target === "ip") {
    const ip = $("scanIp").value.trim();
    if (!ip) { $("scanResult").innerHTML = '<span class="scan-progress">Enter an IP address or pattern first.</span>'; return; }
    const isPattern = /[*?]/.test(ip);
    params.set("ip", ip);
    $("scanModal").hidden = true;
    const el = addScanEntry(isPattern ? "Pattern scan" : "IP scan", ip, portLabel);
    try {
      const r = await fetch(`/api/portscan/${isPattern ? "pattern" : "ip"}?` + params.toString());
      const data = await r.json();
      el.classList.remove("busy");
      if (!r.ok) {
        el.querySelector(".scan-entry-body").innerHTML = `<span class="none">${esc(data.error || "Scan failed.")}</span>`;
        return;
      }
      if (isPattern) {
        renderMultiHostScan(el, data);
      } else {
        if (data.name) el.querySelector(".nm").textContent = data.name;
        el.querySelector(".scan-entry-body").innerHTML = portChips(data.ip, data.ports);
      }
    } catch (e) {
      el.classList.remove("busy");
      el.querySelector(".scan-entry-body").innerHTML = '<span class="none">Scan failed — see server logs.</span>';
    }
    return;
  }

  let scope = "all online hosts";
  if (target.startsWith("net:")) { params.set("subnet", target.slice(4)); scope = target.slice(4); }

  // close the dialog, open the results panel, show a busy header entry
  $("scanModal").hidden = true;
  const el = addScanEntry("Network scan", scope, portLabel);

  try {
    const r = await fetch("/api/portscan?" + params.toString());
    const data = await r.json();
    el.classList.remove("busy");
    el.querySelector(".nm").textContent = "Network scan";
    renderMultiHostScan(el, data);
  } catch (e) {
    el.classList.remove("busy");
    el.querySelector(".scan-entry-body").innerHTML = '<span class="none">Scan failed — see server logs.</span>';
  }
};

// Notifications live in the Settings tab with the rest of the settings. This
// fills the card from what the last /api/hosts poll reported; the URL field is
// left empty on purpose, since the server only ever hands back a masked form.
function fillNotify() {
  // Settings carries the webhook's details too. Opening Settings straight after
  // the page loads used to beat the device list to them, and the card said no
  // webhook was saved when one was.
  const se = settingsData && settingsData.editable;
  if (se && se.webhookConfigured !== undefined) {
    webhookConfigured = !!se.webhookConfigured;
    webhookMasked = se.webhookMasked || null;
    webhookHasToken = !!se.webhookHasToken;
    webhookFormat = se.webhookFormat || webhookFormat;
  }
  $("notifyFormat").value = webhookFormat;
  $("notifyCurrent").textContent = webhookMasked
    ? "Currently saved: " + webhookMasked
    : "No webhook saved — alerts are off.";
  $("notifyClear").style.display = webhookConfigured ? "" : "none";
  $("notifyTokenText").textContent = tokenStateText(webhookHasToken, false);
  $("notifyTokenClear").hidden = !webhookHasToken;
  renderDestinations();
}
// The page keeps two copies of what the server says (the poll and the settings answer); a change has to reach both, or the line goes back to what it was.
function setWebhookHasToken(has) {
  webhookHasToken = has;
  if (settingsData && settingsData.editable) settingsData.editable.webhookHasToken = has;
  $("notifyTokenText").textContent = tokenStateText(has, false);
  $("notifyTokenClear").hidden = !has;
}
// What the line under an access token box says.
function tokenStateText(hasToken, removing) {
  if (removing) return "The saved token will be removed when you save.";
  return hasToken ? "A token is saved. Leave the box empty to keep it." : "No token saved.";
}

// ---- Where alerts go ----
// The main webhook takes every kind of alert unless some are unticked; more
// destinations each take the kinds ticked on them. URLs come back masked, so
// editing a saved one leaves its URL box empty, and empty keeps it.
const ALERT_KINDS = [
  ["devices", "New devices", "A device BAMF hasn't seen before"],
  ["status", "Offline and back", "Watched devices going offline and coming back, watched services failing and answering again, alert rules, and a snooze ending"],
  ["unusual", "Unusual activity", "A device off far longer than usual, on at an hour it never is, or much slower than usual"],
  ["security", "Security", "ARP spoofing and IP conflicts, new DHCP or DNS servers, newly open ports, certificates, GreyNoise, and watchlist catches"],
  ["internet", "Internet", "The internet watch: down, back, slow and back to normal"],
  ["reports", "Reports", "The scheduled report"],
];
const kindLabel = k => (ALERT_KINDS.find(d => d[0] === k) || [k, k])[1];
function kindBoxes(box, selected, onChange) {
  box.innerHTML = "";
  for (const [k, label, hint] of ALERT_KINDS) {
    const l = document.createElement("label");
    l.title = hint;
    l.innerHTML = `<input type="checkbox" value="${k}"${selected.includes(k) ? " checked" : ""}> <span></span>`;
    l.querySelector("span").textContent = label;
    if (onChange) l.querySelector("input").onchange = onChange;
    box.appendChild(l);
  }
}
const checkedKinds = box => [...box.querySelectorAll("input:checked")].map(i => i.value);
let destEditing = null;   // the destination being edited, or {} for a new one
// Which devices a destination is for, as typed: tags separated by commas.
const splitTags = v => v.split(/[,;]+/).map(t => t.trim()).filter(Boolean);
const destEntry = x => ({ id: x.id, name: x.name, format: x.format, kinds: x.kinds, tags: x.tags || [], notTags: x.notTags || [] });
const routeText = d => [(d.tags || []).length ? "only devices tagged " + d.tags.join(", ") : "", (d.notTags || []).length ? "not devices tagged " + d.notTags.join(", ") : ""].filter(Boolean).join("; ");
function destData() { return (settingsData && settingsData.editable && settingsData.editable.destinations) || []; }
function renderDestinations() {
  const e = settingsData && settingsData.editable;
  if (!e) return;
  // The main webhook's kinds, once there is one.
  $("mainKindsRow").hidden = !webhookConfigured;
  kindBoxes($("mainKinds"), e.webhookKinds || ALERT_KINDS.map(k => k[0]), async () => {
    const kinds = checkedKinds($("mainKinds"));
    try {
      const r = await fetch("/api/settings/webhookkinds", { method: "POST", headers: { "Content-Type": "application/json" }, body: JSON.stringify({ kinds }) });
      const d = await r.json();
      e.webhookKinds = d.kinds;
      toast(d.kinds.length ? "The main webhook gets: " + d.kinds.map(kindLabel).join(", ") : "The main webhook gets nothing now");
    } catch { toast("Couldn't save that - see the server log"); }
  });
  $("mainRouteRow").hidden = !webhookConfigured;
  if (document.activeElement !== $("mainTags")) $("mainTags").value = (e.webhookTags || []).join(", ");
  if (document.activeElement !== $("mainNotTags")) $("mainNotTags").value = (e.webhookNotTags || []).join(", ");
  const list = $("destList");
  list.innerHTML = "";
  for (const d of destData()) {
    const row = document.createElement("div");
    row.className = "dest-row";
    row.innerHTML = `<div class="what"><b></b><small></small></div>
      <button class="toggle" data-a="test">Test</button><button class="toggle" data-a="edit">Edit</button><button class="toggle del" data-a="del">Remove</button>`;
    row.querySelector("b").textContent = d.name;
    const sm = row.querySelector("small");
    sm.textContent = `${d.masked || ""} · ${d.format === "auto" ? "auto" : d.format}${d.hasToken ? " · token saved" : ""} · `;
    const k = document.createElement("span");
    if (d.kinds.length) k.textContent = d.kinds.map(kindLabel).join(", ");
    else { k.textContent = "gets nothing: tick something under Edit"; k.className = "none"; }
    sm.appendChild(k);
    const route = routeText(d);
    if (route) { const rt = document.createElement("span"); rt.textContent = " · " + route; sm.appendChild(rt); }
    row.querySelector('[data-a="test"]').onclick = () => testDestination(d.id, d.name);
    row.querySelector('[data-a="edit"]').onclick = () => openDestForm(d);
    row.querySelector('[data-a="del"]').onclick = async () => {
      if (!confirm(`Stop sending alerts to ${d.name}?`)) return;
      await saveDestinations(destData().filter(x => x.id !== d.id).map(x => (destEntry(x))));
      toast(`${esc(d.name)} removed`);
    };
    list.appendChild(row);
  }
  if (!destData().length) list.innerHTML = `<div class="modal-note">None yet: everything goes to the webhook above.</div>`;
}
function openDestForm(d) {
  destEditing = d || {};
  $("destName").value = d ? d.name : "";
  $("destUrl").value = "";
  $("destUrl").placeholder = d ? `Saved: ${d.masked || "(saved)"} - leave empty to keep it` : "https://ntfy.sh/topic, a Discord or Slack webhook URL, or https://api.telegram.org/bot<token>/sendMessage?chat_id=<id>";
  $("destFormat").value = d ? d.format : "auto";
  destClearToken = false;
  $("destToken").value = "";
  $("destTokenText").textContent = tokenStateText(!!(d && d.hasToken), false);
  $("destTokenClear").hidden = !(d && d.hasToken);
  for (const id of ["destSmtpHost", "destSmtpUser", "destSmtpPass", "destMailFrom", "destMailTo"]) $(id).value = "";
  $("destSmtpHost").placeholder = d && d.format === "email" ? `Saved: ${d.masked || "(saved)"} - leave every box empty to keep it` : "smtp.example.com";
  $("destSmtpPort").value = "587"; $("destSmtpTls").value = "1";
  syncDestFormat();
  kindBoxes($("destKinds"), d ? d.kinds : ALERT_KINDS.map(k => k[0]));
  $("destTags").value = d && d.tags ? d.tags.join(", ") : "";
  $("destNotTags").value = d && d.notTags ? d.notTags.join(", ") : "";
  $("destForm").hidden = false;
  $("destAdd").hidden = true;
  $("destResult").innerHTML = "";
  $("destName").focus();
}
// The email form takes the place of the URL box when the format is Email.
function syncDestFormat() {
  const email = $("destFormat").value === "email";
  $("destUrlRow").style.display = email ? "none" : "";   // a .modal-row is a flex row, which would ignore [hidden]
  $("destEmail").hidden = !email;
  $("destTokenRow").hidden = email;   // mail has its own login
}
let destClearToken = false;
$("destTokenClear").onclick = () => {
  destClearToken = true;
  $("destToken").value = "";
  $("destTokenText").textContent = tokenStateText(true, true);
  $("destTokenClear").hidden = true;
};
$("destFormat").onchange = syncDestFormat;
// An email destination is stored as one smtp:// URL built from the form's boxes; empty boxes while editing keep what's saved.
function emailDestUrl() {
  const host = $("destSmtpHost").value.trim();
  const to = $("destMailTo").value.split(/[,; ]+/).map(x => x.trim()).filter(Boolean);
  if (!host && !to.length) return { url: "" };
  if (!host || !to.length) return { error: "Give the mail server and at least one address to send to." };
  const port = Math.round(Number($("destSmtpPort").value)) || 587;
  const user = $("destSmtpUser").value.trim(), pass = $("destSmtpPass").value, from = $("destMailFrom").value.trim();
  const info = user ? encodeURIComponent(user) + (pass ? ":" + encodeURIComponent(pass) : "") + "@" : "";
  return { url: `smtp://${info}${host}:${port}/?to=${encodeURIComponent(to.join(","))}${from ? "&from=" + encodeURIComponent(from) : ""}&tls=${$("destSmtpTls").value}` };
}
function closeDestForm() { destEditing = null; $("destForm").hidden = true; $("destAdd").hidden = false; }
async function saveDestinations(list) {
  const r = await fetch("/api/settings/destinations", { method: "POST", headers: { "Content-Type": "application/json" }, body: JSON.stringify({ destinations: list }) });
  const d = await r.json().catch(() => ({}));
  if (!r.ok) throw new Error(d.error || "HTTP " + r.status);
  settingsData.editable.destinations = d.destinations;
  renderDestinations();
  refresh();   // the alerts-off banner may change
  return d.destinations;
}
// A line under the list, the way the webhook above reports: plain, or amber for trouble.
const destSay = (text, bad) => { $("destResult").innerHTML = `<span class="${bad ? "none" : "scan-progress"}">${esc(text)}</span>`; };
async function testDestination(id, name) {
  destSay(`Sending a test to ${name}…`);
  try {
    const r = await fetch(`/api/destinations/${encodeURIComponent(id)}/test`, { method: "POST" });
    const d = await r.json();
    destSay(d.ok ? `Test sent to ${name}. Check it arrived.` : `${name}: ${d.error || "the test didn't go through."}`, !d.ok);
  } catch { destSay("Couldn't reach BAMF.", true); }
}
$("destAdd").onclick = () => openDestForm(null);
$("destCancel").onclick = closeDestForm;
$("destSave").onclick = async () => {
  const d = destEditing || {};
  const entry = { id: d.id || "", name: $("destName").value.trim(), url: $("destUrl").value.trim(), format: $("destFormat").value, kinds: checkedKinds($("destKinds")), tags: splitTags($("destTags").value), notTags: splitTags($("destNotTags").value), token: $("destToken").value.trim(), clearToken: destClearToken };
  if (entry.format === "email") {
    const m = emailDestUrl();
    if (m.error) { destSay(m.error, true); return; }
    entry.url = m.url;
    if (!d.id && !entry.url) { destSay("Give the mail server and at least one address to send to.", true); return; }
  }
  else if (!d.id && !entry.url) { destSay("Paste the URL alerts should go to.", true); return; }
  const before = new Set(destData().map(x => x.id));
  const others = destData().filter(x => x.id !== d.id).map(x => (destEntry(x)));
  const list = d.id ? destData().map(x => x.id === d.id ? entry : destEntry(x)) : [...others, entry];
  try {
    const saved = await saveDestinations(list);
    closeDestForm();
    const mine = d.id ? saved.find(x => x.id === d.id) : saved.find(x => !before.has(x.id));
    if (mine) await testDestination(mine.id, mine.name);
    if (mine && mine.hasToken && /^http:\/\//i.test(mine.masked || "")) $("destResult").insertAdjacentHTML("beforeend", '<div class="none">Note: this is an http:// address, so the access token travels unencrypted.</div>');
  } catch (e) { destSay(plainError(e), true); }
};
// ---- Alert rules, quiet hours, port watch ----
function ruleTargets() {
  const out = [["any", "any device"], ["watched", "watched devices"]];
  for (const t of allTags()) out.push(["tag:" + t, "devices tagged " + t]);
  for (const h of hosts.filter(x => !x.forgotten && !x.ignored).sort((a, b) => nameOrIp(a).localeCompare(nameOrIp(b)))) out.push(["host:" + h.id, nameOrIp(h)]);
  return out;
}
function fillRules() {
  const d = rulesData;
  if (!d) return;
  const list = $("ruleList");
  list.innerHTML = "";
  if (!d.rules.length) list.innerHTML = `<div class="modal-note">No rules yet. Watched devices already alert the moment they drop or return; rules add patience, groups and hours.</div>`;
  for (const r of d.rules) {
    const row = document.createElement("div");
    row.className = "rule-row" + (r.enabled ? "" : " off");
    row.innerHTML = `<button type="button" class="arp-toggle" aria-pressed="${r.enabled}" title="${r.enabled ? "On - click to pause" : "Paused - click to turn on"}"><span class="pill"></span><span class="tstate"></span></button>` +
      `<span class="txt">${esc(r.text)}${r.name ? `<small>${esc(r.name)}</small>` : ""}</span><button type="button" class="toggle" title="Delete this rule">Delete</button>`;
    const tog = row.querySelector(".arp-toggle"); setToggleState(tog, r.enabled);
    tog.onclick = () => saveRules(d.rules.map(x => x.id === r.id ? { ...x, enabled: !x.enabled } : x));
    row.querySelector(".toggle").onclick = () => saveRules(d.rules.filter(x => x.id !== r.id));
    list.appendChild(row);
  }
  const sel = $("ruleTarget");
  const want = sel.value;
  sel.innerHTML = ruleTargets().map(([v, t]) => `<option value="${esc(v)}">${esc(t)}</option>`).join("");
  if ([...sel.options].some(o => o.value === want)) sel.value = want;
  syncRuleForm();
  $("quietFrom").value = d.quiet.from || ""; $("quietTo").value = d.quiet.to || "";
  $("quietDigest").checked = !!d.quiet.digest;
  $("quietStatus").textContent = !d.quiet.from ? "No quiet hours: alerts go out as they happen."
    : `Quiet from ${d.quiet.from} to ${d.quiet.to}${d.quiet.now ? " · quiet now" : ""}${d.quiet.held ? ` · ${d.quiet.held} alert${d.quiet.held === 1 ? "" : "s"} held` : ""}.`;
  const pw = $("setPortWatch");
  setToggleState(pw, !!d.portWatch);
  pw.title = d.portWatch ? "Ports are scanned daily - click to stop" : "Click to scan every known device's ports daily";
}
function syncRuleForm() {
  const k = $("ruleKind").value;
  $("ruleMinutes").hidden = k !== "offline"; $("ruleMinLbl").hidden = k !== "offline";
  $("ruleFrom").hidden = k !== "hours" && k !== "wake"; $("ruleAnd").hidden = k !== "hours"; $("ruleTo").hidden = k !== "hours";
  $("ruleDays").hidden = k !== "wake";
  // Waking "any device" makes no sense; the other targets stay.
  const any = [...$("ruleTarget").options].find(o => o.value === "any");
  if (any) { any.disabled = k === "wake"; if (k === "wake" && $("ruleTarget").value === "any") $("ruleTarget").value = [...$("ruleTarget").options].find(o => !o.disabled)?.value || "any"; }
  if (k === "wake" && $("ruleFrom").value === "22:00") $("ruleFrom").value = "07:00";
}
$("ruleKind").onchange = syncRuleForm;
async function saveRules(rules) {
  try {
    const r = await fetch("/api/settings/rules", { method: "POST", headers: { "Content-Type": "application/json" }, body: JSON.stringify(rules) });
    const d = await r.json();
    if (!r.ok) { showErr("rulesErr", d.error || "Couldn't save."); return; }
    showErr("rulesErr", "");
    rulesData = d; fillRules();
  } catch { showErr("rulesErr", "Couldn't reach BAMF."); }
}
$("ruleAdd").onclick = () => {
  const kind = $("ruleKind").value;
  const rule = { id: "", name: $("ruleName").value.trim(), kind, target: $("ruleTarget").value,
    minutes: Number($("ruleMinutes").value) || 15, from: $("ruleFrom").value, to: kind === "wake" ? $("ruleDays").value : $("ruleTo").value, enabled: true };
  saveRules([...(rulesData ? rulesData.rules : []), rule]).then(() => { $("ruleName").value = ""; toast("Rule added"); });
};
async function saveQuiet(from, to) {
  try {
    const r = await fetch("/api/settings/quiet", { method: "POST", headers: { "Content-Type": "application/json" },
      body: JSON.stringify({ from, to, digest: $("quietDigest").checked }) });
    const d = await r.json();
    if (!r.ok) { showErr("rulesErr", d.error || "Couldn't save."); return; }
    showErr("rulesErr", "");
    rulesData = d; fillRules();
    toast(from ? `Quiet hours ${from}–${to}` : "Quiet hours cleared");
  } catch { showErr("rulesErr", "Couldn't reach BAMF."); }
}
$("quietSave").onclick = () => saveQuiet($("quietFrom").value, $("quietTo").value);
$("quietClear").onclick = () => saveQuiet("", "");
$("setPortWatch").onclick = async () => {
  const next = !(rulesData && rulesData.portWatch);
  try {
    await fetch("/api/settings/port-watch", { method: "POST", headers: { "Content-Type": "application/json" }, body: JSON.stringify({ enabled: next }) });
    if (rulesData) rulesData.portWatch = next;
    fillRules();
    toast(next ? "Ports will be scanned daily at 4 am" : "Daily port scan off");
  } catch { toast("Couldn't save that"); }
};

// ---- Scheduled report ----
function fillReport(r) {
  const hourSel = $("reportHour");
  if (!hourSel.options.length) for (let h = 0; h < 24; h++) { const o = document.createElement("option"); o.value = h; o.textContent = `${String(h).padStart(2, "0")}:00`; hourSel.appendChild(o); }
  $("reportSchedule").value = r.schedule || "off";
  $("reportHour").value = String(r.hour ?? 8);
  $("reportDay").value = String(r.day ?? 1);
  $("reportTz").textContent = r.timeZone ? `(${r.timeZone}, the server's clock)` : "";
  syncReportRow();
  $("reportStatus").textContent = (r.schedule || "off") === "off" ? "Off."
    : `Next: ${r.next ? new Date(r.next).toLocaleString([], { weekday: "short", hour: "2-digit", minute: "2-digit", month: "short", day: "numeric" }) : "—"}` +
      (r.lastSent ? ` · last sent ${fmtAgo(r.lastSent)}` : " · never sent yet") +
      (webhookConfigured ? "" : " · no webhook saved, so nothing will go out");
}
// The daily all-quiet note and the network score, under the scheduled report.
function fillAllQuiet(q) {
  const sel = $("allQuietHour");
  if (!sel.options.length) for (let h = 0; h < 24; h++) { const o = document.createElement("option"); o.value = h; o.textContent = `${String(h).padStart(2, "0")}:00`; sel.appendChild(o); }
  if (q) { allQuiet = !!q.enabled; allQuietHour = q.hour ?? 8; }
  setToggleState($("setAllQuiet"), allQuiet);
  $("setAllQuiet").title = allQuiet ? "A note goes out every day - click to stop" : "Click to get one note a day";
  sel.value = String(allQuietHour);
  $("allQuietStatus").textContent = !allQuiet ? "Off."
    : `Every day at ${String(allQuietHour).padStart(2, "0")}:00` + (q && q.next ? ` · next ${new Date(q.next).toLocaleString([], { weekday: "short", hour: "2-digit", minute: "2-digit" })}` : "")
      + (q && q.lastSent ? ` · last sent ${fmtAgo(q.lastSent)}` : " · never sent yet") + (webhookConfigured ? "" : " · no webhook saved, so nothing will go out");
}
async function saveAllQuiet(body) {
  try {
    const r = await fetch("/api/settings/all-quiet", { method: "POST", headers: { "Content-Type": "application/json" }, body: JSON.stringify(body) });
    const d = await r.json().catch(() => ({}));
    if (!r.ok) { toast(d.error || "Couldn't save that"); fillAllQuiet(null); return false; }
    fillAllQuiet(d);
    return true;
  } catch (e) { console.error(e); toast("Couldn't save that - see the server log"); fillAllQuiet(null); return false; }
}
$("setAllQuiet").onclick = async () => { if (await saveAllQuiet({ enabled: !allQuiet })) toast(allQuiet ? `A note will go out every day at ${String(allQuietHour).padStart(2, "0")}:00` : "The daily note is off"); };
$("allQuietHour").onchange = async () => { if (await saveAllQuiet({ hour: Number($("allQuietHour").value) })) toast(`The daily note goes at ${String(allQuietHour).padStart(2, "0")}:00`); };
$("allQuietPreview").onclick = async () => {
  const out = $("allQuietResult");
  out.innerHTML = `<span class="scan-progress">Composing…</span>`;
  try {
    const d = await (await fetch("/api/all-quiet/preview")).json();
    out.innerHTML = `<div class="report-preview"><b>${esc(d.title)}</b>\n${esc(d.text)}</div>`;
  } catch { out.innerHTML = `<span class="none">Couldn't reach BAMF.</span>`; }
};
$("allQuietSend").onclick = async () => {
  const out = $("allQuietResult");
  out.innerHTML = `<span class="scan-progress">Sending…</span>`;
  try {
    const r = await fetch("/api/all-quiet/send", { method: "POST" });
    const d = await r.json().catch(() => ({}));
    if (!r.ok) { out.innerHTML = `<span class="none">${esc(d.error || "It didn't go.")}</span>`; return; }
    fillAllQuiet(d);
    out.innerHTML = `<span class="ok">Sent.</span>`;
  } catch { out.innerHTML = `<span class="none">Couldn't reach BAMF.</span>`; }
};
function renderScoreToggle() {
  const t = $("setScore");
  if (!t) return;
  setToggleState(t, networkScore);
  t.title = networkScore ? "The network is scored - click to stop" : "Click to score the network";
}
$("setScore").onclick = async () => {
  const next = !networkScore;
  try {
    const r = await fetch("/api/settings/score", { method: "POST", headers: { "Content-Type": "application/json" }, body: JSON.stringify({ enabled: next }) });
    if (!r.ok) throw new Error("HTTP " + r.status);
    networkScore = (await r.json()).enabled;
    renderScoreToggle();
    if (typeof loadScore === "function") loadScore();
    toast(networkScore ? "The network is scored; see Activity" : "The network score is off");
  } catch (e) { console.error(e); toast("Couldn't save that - see the server log"); }
};
function syncReportRow() {
  const sch = $("reportSchedule").value;
  $("reportDayWrap").style.display = sch === "weekly" ? "" : "none";
  $("reportMonthWrap").style.display = sch === "monthly" ? "" : "none";
  $("reportHour").parentElement.style.display = sch === "off" ? "none" : "";
}
$("reportSchedule").onchange = syncReportRow;
$("reportSave").onclick = async () => {
  const out = $("reportResult");
  try {
    const r = await fetch("/api/settings/report", { method: "POST", headers: { "Content-Type": "application/json" },
      body: JSON.stringify({ schedule: $("reportSchedule").value, hour: Number($("reportHour").value), day: Number($("reportDay").value) }) });
    const d = await r.json();
    if (!r.ok) { out.innerHTML = `<span class="none">${esc(d.error || "Couldn't save.")}</span>`; return; }
    fillReport(d);
    out.innerHTML = "";
    toast(d.schedule === "off" ? "Scheduled report off" : `Report ${d.schedule}, at ${String(d.hour).padStart(2, "0")}:00`);
  } catch { out.innerHTML = `<span class="none">Couldn't reach BAMF.</span>`; }
};
$("reportPreview").onclick = async () => {
  const out = $("reportResult");
  out.innerHTML = `<span class="scan-progress">Composing…</span>`;
  try {
    const d = await (await fetch("/api/reports/preview")).json();
    out.innerHTML = `<div class="report-preview"><b>${esc(d.title)}</b>\n${esc(d.text)}</div>`;
  } catch { out.innerHTML = `<span class="none">Couldn't reach BAMF.</span>`; }
};
$("reportSend").onclick = async () => {
  const out = $("reportResult");
  out.innerHTML = `<span class="scan-progress">Sending…</span>`;
  try {
    const r = await fetch("/api/reports/send", { method: "POST" });
    const d = await r.json();
    out.innerHTML = d.ok ? `<span class="scan-progress">Sent.</span><div class="report-preview"><b>${esc(d.title)}</b>\n${esc(d.text)}</div>`
      : `<span class="none">${esc(d.error || "Not sent.")}</span>` + (d.text ? `<div class="report-preview"><b>${esc(d.title)}</b>\n${esc(d.text)}</div>` : "");
    if (d.ok) loadSettings();
  } catch { out.innerHTML = `<span class="none">Couldn't reach BAMF.</span>`; }
};

// ---- Layout export and import ----
$("layoutExport").onclick = async () => {
  try {
    const r = await fetch("/api/layout");
    if (!r.ok) throw new Error("HTTP " + r.status);
    const blob = await r.blob();
    const a = document.createElement("a");
    a.href = URL.createObjectURL(blob);
    a.download = `bamf-layout-${new Date().toISOString().slice(0, 10)}.json`;
    document.body.appendChild(a); a.click(); a.remove();
    setTimeout(() => URL.revokeObjectURL(a.href), 2000);
    toast("Layout exported");
  } catch { toast("Couldn't export the layout"); }
};
// Fetched rather than linked, so a refusal shows as a message instead of
// being saved to disk as a file called bamf.db.
$("backupDownload").onclick = async () => {
  const b = $("backupDownload"), out = $("backupResult");
  b.disabled = true;
  out.textContent = "Taking a copy\u2026";
  try {
    const r = await fetch("/api/backup");
    if (!r.ok) {
      const d = await r.json().catch(() => ({}));
      out.textContent = d.error || `Couldn't take a backup: ${plainStatus(r.status)}`;
      return;
    }
    const name = ((r.headers.get("Content-Disposition") || "").match(/filename="?([^";]+)"?/) || [])[1] || "bamf-backup.db";
    const blob = await r.blob();
    const a = document.createElement("a");
    a.href = URL.createObjectURL(blob);
    a.download = name;
    document.body.appendChild(a); a.click(); a.remove();
    setTimeout(() => URL.revokeObjectURL(a.href), 10000);
    const mb = blob.size / 1e6;
    out.textContent = `Saved ${name} \u00b7 ${mb >= 1 ? mb.toFixed(1) + " MB" : Math.max(1, Math.round(blob.size / 1e3)) + " kB"}`;
  } catch { out.textContent = "Couldn't reach BAMF."; }
  finally { b.disabled = false; }
};

$("backupRestore").onclick = () => $("backupFile").click();
// ---- Tidy up old devices ----
let tidyCache = null;
function renderTidy() {
  const d = tidyCache;
  if (!d) return;
  const on = $("tidyEnabled");
  on.classList.toggle("on", d.enabled);
  on.setAttribute("aria-pressed", d.enabled ? "true" : "false");
  $("tidyDays").value = d.days;
  const last = d.last ? ` Last tidy ${fmtAgo(d.last.at)}: ${d.last.count} device${d.last.count === 1 ? "" : "s"} forgotten.` : "";
  $("tidyStatus").textContent = (d.would
    ? `${d.would} device${d.would === 1 ? "" : "s"} would be tidied now (${d.wouldNames.slice(0, 4).join(", ")}${d.would > 4 ? ", \u2026" : ""}).`
    : "Nothing to tidy: no device untouched by you has been gone that long.") + last;
}
async function loadTidy() {
  try { const r = await fetch("/api/settings/tidy"); if (r.ok) { tidyCache = await r.json(); renderTidy(); } } catch { /* leave it */ }
}
async function saveTidy(patch) {
  const d = tidyCache || {};
  const out = $("tidyResult");
  try {
    const r = await fetch("/api/settings/tidy", { method: "POST", headers: { "Content-Type": "application/json" },
      body: JSON.stringify({ enabled: d.enabled, days: Number($("tidyDays").value) || d.days, ...patch }) });
    const j = await r.json().catch(() => ({}));
    if (!r.ok) { out.textContent = j.error || `Couldn't save: ${plainStatus(r.status)}`; out.className = "set-result err"; return false; }
    tidyCache = j; renderTidy(); out.textContent = ""; out.className = "set-result";
    return true;
  } catch { out.textContent = "Couldn't reach BAMF."; out.className = "set-result err"; return false; }
}
// Say what happened next to the buttons, where you are looking, as well as in the corner of the page, which is easy to miss.
function tidySay(msg) {
  const out = $("tidyResult");
  out.textContent = msg; out.className = "set-result ok";
  toast(msg);
}
$("tidyEnabled").onclick = async () => {
  const next = !(tidyCache && tidyCache.enabled);
  if (await saveTidy({ enabled: next }))
    tidySay(next ? `Done: devices gone more than ${tidyCache.days} days will be tidied up every day.` : "Done: old devices are left alone.");
};
$("tidySave").onclick = async () => { if (await saveTidy({})) tidySay("Saved."); };
$("tidyRun").onclick = async () => {
  if (!await saveTidy({})) return;
  const n = tidyCache.would;
  if (!n) { tidySay(`Nothing to tidy: no device untouched by you has been gone more than ${tidyCache.days} days.`); return; }
  if (!confirm(`Forget ${n} device${n === 1 ? "" : "s"} that ${n === 1 ? "has" : "have"} been gone more than ${tidyCache.days} days?\n\n${tidyCache.wouldNames.slice(0, 8).join("\n")}${n > 8 ? "\n\u2026" : ""}\n\nThey go to the Forgotten tab, where each can be brought back.`)) return;
  try {
    const r = await fetch("/api/tidy/run", { method: "POST" });
    const j = await r.json().catch(() => ({}));
    if (!r.ok) { const out = $("tidyResult"); out.textContent = j.error || `Couldn't tidy up: ${plainStatus(r.status)}`; out.className = "set-result err"; return; }
    tidySay(`Done: ${j.count} device${j.count === 1 ? "" : "s"} forgotten. They are on the Forgotten tab.`);
    await refresh();
    loadTidy();
  } catch { const out = $("tidyResult"); out.textContent = "Couldn't reach BAMF."; out.className = "set-result err"; }
};

$("settingsExport").onclick = () => { location.href = "/api/settings/export"; };
$("settingsImport").onclick = () => $("settingsFile").click();
$("settingsFile").onchange = async () => {
  const f = $("settingsFile").files[0];
  $("settingsFile").value = "";
  if (!f) return;
  let body;
  try { body = JSON.parse(await f.text()); } catch { toast("That isn't a JSON file"); return; }
  if (!confirm(`Apply the settings in ${f.name}?

They replace the same settings here, and the alert rules and other BAMF servers if the file has them. Passwords, webhook URLs, this site's networks and the devices aren't touched.`)) return;
  try {
    const r = await fetch("/api/settings/import", { method: "POST", headers: { "Content-Type": "application/json" }, body: JSON.stringify(body) });
    const d = await r.json().catch(() => ({}));
    if (!r.ok) { toast(esc(d.error || `Couldn't import: ${plainStatus(r.status)}`)); return; }
    const parts = [`${d.applied} setting${d.applied === 1 ? "" : "s"}`];
    if (d.rules) parts.push(`${d.rules} alert rule${d.rules === 1 ? "" : "s"}`);
    if (d.remotes) parts.push(`${d.remotes} other server${d.remotes === 1 ? "" : "s"}`);
    toast(`Settings imported: ${parts.join(", ")}` +
      (d.rulesSkipped ? `. ${d.rulesSkipped} rule${d.rulesSkipped === 1 ? " was" : "s were"} about one device and left out.` : ""));
    await refresh();
    loadSettings();
  } catch { toast("Couldn't reach BAMF"); }
};

// ---- Settings → Alerts: unusual activity ----
async function loadUnusualSetting() {
  try {
    const r = await fetch("/api/unusual");
    if (!r.ok) return;
    const d = await r.json();
    setToggleState($("setUnusual"), d.enabled);
    $("unusualStatus").textContent = !d.enabled ? "Off."
      : `On, watching ${d.watching} device${d.watching === 1 ? "" : "s"}` + (d.learning ? `; ${d.learning} still learning.` : ".");
  } catch { /* the next look shows it */ }
}
$("setUnusual").onclick = async () => {
  const on = !$("setUnusual").classList.contains("on");
  try {
    const r = await fetch("/api/settings/unusual", { method: "POST", headers: { "Content-Type": "application/json" }, body: JSON.stringify({ enabled: on }) });
    if (!r.ok) throw new Error();
    toast(on ? "BAMF will say when something isn't normal" : "Unusual activity off");
    loadUnusualSetting();
  } catch { toast("Couldn't save that"); }
};

// ---- Settings → System: nightly backups ----
function renderBackup(b) {
  if (!b) return;
  setToggleState($("backupNightly"), b.enabled);
  $("backupHour").value = String(b.hour);
  if (document.activeElement !== $("backupKeep")) $("backupKeep").value = b.keep;
  if (document.activeElement !== $("backupCopyTo")) $("backupCopyTo").value = b.copyTo || "";
  $("backupCopySource").innerHTML = b.copyToSource === "file"
    ? `Set in <span class="mono">appsettings.json</span>; saving here replaces it.`
    : b.copyToSource === "settings" ? `<a href="#" id="backupCopyReset">Use appsettings.json's instead</a>` : "";
  const reset = $("backupCopyReset");
  if (reset) reset.onclick = e => { e.preventDefault(); resetCopyTo(); };
  const st = $("backupStatus"), last = b.last;
  const kept = b.count ? ` ${b.count} kept, ${fmtBytes(b.totalBytes)} in all.` : "";
  const copy = b.copyTo ? ` Also copied to <span class="mono">${esc(b.copyTo)}</span>.` : "";
  st.classList.toggle("bad", !!(last && last.error));
  st.innerHTML = last && last.error ? `<b>The last backup failed</b> (${esc(fmtAgo(last.at))}): ${esc(last.error)}`
    : last && last.file ? `Last: <span class="mono">${esc(last.file)}</span>, ${fmtBytes(last.size)}, ${esc(fmtAgo(last.at))}.${kept}${copy}`
    : (b.enabled ? "None yet. The first is taken tonight." : "Off.") + kept + copy;
}
async function saveBackup(body, done) {
  const out = $("backupNowResult");
  try {
    const r = await fetch("/api/settings/backup", { method: "POST", headers: { "Content-Type": "application/json" }, body: JSON.stringify(body) });
    const d = await r.json().catch(() => ({}));
    if (!r.ok) throw new Error(d.error || "HTTP " + r.status);
    renderBackup(d);
    out.textContent = done; out.className = "set-result ok";
  } catch (err) { out.textContent = plainError(err); out.className = "set-result err"; }
}
$("backupNightly").onclick = () => {
  const on = !$("backupNightly").classList.contains("on");
  saveBackup({ enabled: on }, on ? "Nightly backups on." : "Nightly backups off.");
};
$("backupHour").onchange = () => saveBackup({ hour: Number($("backupHour").value) }, "Saved.");
$("backupSave").onclick = () => saveBackup({ keep: Number($("backupKeep").value) }, "Saved.");
$("backupCopySave").onclick = () => {
  const v = $("backupCopyTo").value.trim();
  $("backupNowResult").textContent = v ? "Checking BAMF can write there\u2026" : "";
  saveBackup({ copyTo: v }, v ? "Saved. Each night's backup is copied there too." : "No second copy.");
};
async function resetCopyTo() {
  try {
    const r = await fetch("/api/settings/backup/copyto/reset", { method: "POST" });
    if (r.ok) { renderBackup(await r.json()); $("backupNowResult").textContent = "Back to appsettings.json's."; $("backupNowResult").className = "set-result ok"; }
  } catch { /* the next look shows it */ }
}
// The backups kept on the server, each with a Restore button.
async function loadSavedBackups() {
  const box = $("backupSaved");
  try {
    const r = await fetch("/api/backup/saved");
    if (!r.ok) { box.textContent = "Couldn't read the list."; return; }
    const list = await r.json();
    box.innerHTML = "";
    if (!list.length) { box.innerHTML = `<div class="watch-note">None yet.</div>`; return; }
    for (const b of list) {
      const row = document.createElement("div");
      row.className = "bk-row";
      const when = new Date(b.at).toLocaleString([], { dateStyle: "medium", timeStyle: "short" });
      row.innerHTML = `<span class="bk-what"><span class="bk-when">${esc(when)}</span><span class="bk-kind">${esc(b.kind)} · ${fmtBytes(b.size)}</span></span>`;
      const go = document.createElement("button");
      go.type = "button";
      go.className = "toggle";
      go.textContent = "Restore";
      go.title = b.name;
      go.onclick = () => restoreSaved(b, when);
      row.appendChild(go);
      box.appendChild(row);
    }
  } catch { box.textContent = "Couldn't reach BAMF."; }
}
async function restoreSaved(b, when) {
  if (!confirm(`Put back the backup from ${when} (${b.name})?\n\nEvery device and its history, the names, notes and tags, the Map, the floor plans, alert rules and the settings saved here become what they were then. The database it replaces is kept first, in this same list, so this can be undone.`)) return;
  const out = $("backupResult");
  out.textContent = "Restoring\u2026";
  try {
    const r = await fetch("/api/backup/saved/restore", { method: "POST", headers: { "Content-Type": "application/json" }, body: JSON.stringify({ name: b.name }) });
    const d = await r.json().catch(() => ({}));
    if (!r.ok) { out.textContent = d.error || `Couldn't restore it: ${plainStatus(r.status)}`; return; }
    out.textContent = `Restored. The database it replaced is kept as ${d.kept}. Reloading\u2026`;
    setTimeout(() => location.reload(), 1500);
  } catch { out.textContent = "Couldn't reach BAMF."; }
}
$("backupSavedBox").ontoggle = () => { if ($("backupSavedBox").open) loadSavedBackups(); };
$("backupNow").onclick = async () => {
  const b = $("backupNow"), out = $("backupNowResult");
  b.disabled = true; out.textContent = "Backing up…"; out.className = "set-result";
  try {
    const r = await fetch("/api/settings/backup/run", { method: "POST" });
    const d = await r.json().catch(() => ({}));
    if (!r.ok) throw new Error(d.error || "HTTP " + r.status);
    renderBackup(d);
    if ($("backupSavedBox").open) loadSavedBackups();
    out.textContent = "Done."; out.className = "set-result ok";
  } catch (err) { out.textContent = plainError(err); out.className = "set-result err"; }
  finally { b.disabled = false; }
};
$("backupFile").onchange = async () => {
  const f = $("backupFile").files[0];
  $("backupFile").value = "";
  if (!f) return;
  if (!confirm(`Replace everything BAMF knows with ${f.name}?\n\nEvery device and its history, the names, notes and tags, the Map, the floor plans, alert rules and the settings saved here become what's in the backup. The database it replaces is kept on the server first, in backups beside it.`)) return;
  const out = $("backupResult");
  out.textContent = "Restoring\u2026";
  try {
    const r = await fetch("/api/backup/restore", { method: "POST", headers: { "Content-Type": "application/octet-stream" }, body: f });
    const d = await r.json().catch(() => ({}));
    if (!r.ok) { out.textContent = d.error || `Couldn't restore it: ${plainStatus(r.status)}`; return; }
    out.textContent = `Restored. The database it replaced is kept as ${d.kept}. Reloading\u2026`;
    setTimeout(() => location.reload(), 1500);
  } catch { out.textContent = "Couldn't reach BAMF."; }
};

$("layoutImport").onclick = () => $("layoutFile").click();
$("layoutFile").onchange = async () => {
  const f = $("layoutFile").files[0];
  $("layoutFile").value = "";
  if (!f) return;
  let body;
  try { body = JSON.parse(await f.text()); } catch { toast("That isn't a JSON file"); return; }
  const n = (body.switches || []).length, m = (body.devices || []).length;
  if (!confirm(`Replace the recorded layout with this file (${n} switch${n === 1 ? "" : "es"}, ${m} device${m === 1 ? "" : "s"})? Everything recorded here is replaced. The devices themselves aren't affected.`)) return;
  try {
    const r = await fetch("/api/layout", { method: "POST", headers: { "Content-Type": "application/json" }, body: JSON.stringify(body) });
    const d = await r.json();
    if (!r.ok) { toast(esc(d.error || "Couldn't import")); return; }
    toast(`Layout imported: ${d.switches} switch${d.switches === 1 ? "" : "es"}, ${d.devices} device${d.devices === 1 ? "" : "s"}` +
      (d.skipped.length ? `. ${d.skipped.length} device${d.skipped.length === 1 ? " isn't" : "s aren't"} known here yet: import again once BAMF has seen ${d.skipped.length === 1 ? "it" : "them"}.` : ""));
    await refresh();
    loadSettings();
  } catch { toast("Couldn't reach BAMF"); }
};

// Tools ▾ → Notifications… used to open a dialog; it now goes to the card, so
// the old habit still lands somewhere sensible.
// ---- The alerts-off banner ----
// Nothing on the dashboard said when alerts weren't going anywhere: the only
// sign was a line inside Settings. A viewer can't save a webhook, so they
// aren't told about something they can't fix.
// The Pause alerts button in the header, and the bar that says alerts are paused.
function renderPause() {
  const open = $("pauseOpen");
  const bar = $("pauseBar");
  if (!bar) return;
  const until = pauseEnabled && alertsPausedUntil && new Date(alertsPausedUntil) > new Date() ? alertsPausedUntil : null;
  if (open) {
    open.hidden = !pauseEnabled || role === "viewer";
    open.textContent = until ? `Alerts paused until ${snoozeClock(until)}` : "Pause alerts";
    open.classList.toggle("held", !!until);
  }
  bar.hidden = !until;
  if (until) $("pauseUntil").textContent = snoozeClock(until);
  $("pauseResume").hidden = role === "viewer";
  const box = $("pauseEnabled");
  if (box) box.checked = pauseEnabled;
}
$("restartAlertEnabled").onchange = async () => {
  const enabled = $("restartAlertEnabled").checked;
  try {
    const r = await fetch("/api/settings/restart-alert", { method: "POST", headers: { "Content-Type": "application/json" }, body: JSON.stringify({ enabled }) });
    if (!r.ok) throw new Error();
    restartAlertEnabled = enabled;
    toast(enabled ? "BAMF will say when it starts again after stopping unexpectedly" : "BAMF won't say when it restarts");
  } catch { $("restartAlertEnabled").checked = !enabled; toast("Couldn't save that"); }
};
// The low disk space alert: its switch and the percentage, saved together.
async function saveDiskAlert() {
  const enabled = $("diskAlertEnabled").checked, percent = Number($("diskAlertPercent").value);
  try {
    const r = await fetch("/api/settings/disk-alert", { method: "POST", headers: { "Content-Type": "application/json" }, body: JSON.stringify({ enabled, percent: percent || null }) });
    const d = await r.json().catch(() => ({}));
    if (!r.ok) { toast(esc(d.error || "Couldn't save that")); loadDiskAlertSettings(); return; }
    $("diskAlertPercent").value = d.percent;
    toast(enabled ? `BAMF will warn when its disk has under ${d.percent}% free` : "The low disk space alert is off");
    loadHealth();
  } catch { toast("Couldn't reach BAMF"); }
}
async function loadDiskAlertSettings() {
  try {
    const r = await fetch("/api/health");
    if (!r.ok) return;
    const d = await r.json();
    $("diskAlertEnabled").checked = d.alert.enabled;
    $("diskAlertPercent").value = d.alert.percent;
  } catch { /* leave it */ }
}
$("diskAlertEnabled").onchange = saveDiskAlert;
$("diskAlertPercent").onchange = saveDiskAlert;
// How alerts are sent: retried, grouped under a switch, and calmed for a flapping device.
async function loadAlertBehaviour() {
  try {
    const r = await fetch("/api/settings/alert-behaviour");
    if (!r.ok) return;
    const d = await r.json();
    $("behRetry").checked = d.retry; $("behCascade").checked = d.cascade; $("behFlapAlert").checked = d.flapAlert;
    $("behFlapHold").checked = d.flapHold; $("behFlapDrops").value = d.flapDrops;
  } catch { /* leave it */ }
}
async function saveAlertBehaviour(patch, what) {
  try {
    const r = await fetch("/api/settings/alert-behaviour", { method: "POST", headers: { "Content-Type": "application/json" }, body: JSON.stringify(patch) });
    const d = await r.json().catch(() => ({}));
    if (!r.ok) { toast(esc(d.error || "Couldn't save that")); loadAlertBehaviour(); return; }
    $("behRetry").checked = d.retry; $("behCascade").checked = d.cascade; $("behFlapAlert").checked = d.flapAlert;
    $("behFlapHold").checked = d.flapHold; $("behFlapDrops").value = d.flapDrops;
    toast(what);
  } catch { toast("Couldn't reach BAMF"); }
}
$("behRetry").onchange = () => saveAlertBehaviour({ retry: $("behRetry").checked }, $("behRetry").checked ? "Failed alerts will be tried again" : "Failed alerts won't be tried again");
$("behCascade").onchange = () => saveAlertBehaviour({ cascade: $("behCascade").checked }, $("behCascade").checked ? "Devices behind a switch that went down share one alert" : "Each device alerts on its own");
$("behFlapAlert").onchange = () => saveAlertBehaviour({ flapAlert: $("behFlapAlert").checked, flapDrops: Number($("behFlapDrops").value) || null }, $("behFlapAlert").checked ? "BAMF will say when a device keeps dropping" : "Flapping devices aren't called out");
$("behFlapDrops").onchange = () => saveAlertBehaviour({ flapDrops: Number($("behFlapDrops").value) || null }, "Saved");
$("behFlapHold").onchange = () => saveAlertBehaviour({ flapHold: $("behFlapHold").checked }, $("behFlapHold").checked ? "A flapping device's own alerts are held back" : "A flapping device's alerts are sent as usual");
$("pauseEnabled").onchange = async () => {
  const enabled = $("pauseEnabled").checked;
  try {
    const r = await fetch("/api/settings/pause", { method: "POST", headers: { "Content-Type": "application/json" }, body: JSON.stringify({ enabled }) });
    if (!r.ok) throw new Error();
    pauseEnabled = enabled;
    if (!enabled) alertsPausedUntil = null;
    renderPause();
    toast(enabled ? "Pause alerts is in the header" : "Pause alerts is off");
  } catch { $("pauseEnabled").checked = !enabled; toast("Couldn't save that"); }
};
function renderAlertsOff() {
  $("alertsOff").hidden = alertsConfigured || alertsNudgeOff || role === "viewer";
}
$("alertsOffSetup").onclick = () => {
  showView("settings/alerts");
  setTimeout(() => {
    // Straight to the phone setup: for most people that's the whole answer.
    if ($("phonePanel").hidden) $("phoneSetup").click();
    $("phoneSetup").scrollIntoView({ behavior: "smooth", block: "center" });
  }, 150);
};
$("alertsOffDismiss").onclick = async () => {
  alertsNudgeOff = true;
  renderAlertsOff();
  try {
    const r = await fetch("/api/settings/alertnudge", { method: "POST",
      headers: { "Content-Type": "application/json" }, body: JSON.stringify({ off: true }) });
    if (!r.ok) throw new Error();
    toast("Won't remind you. Settings \u2192 Notifications is where alerts are set up.");
  } catch {
    alertsNudgeOff = false;
    renderAlertsOff();
    toast("Couldn't reach BAMF");
  }
};

$("notifyUrl").onkeydown = e => { if (e.key === "Enter") { e.preventDefault(); $("notifySave").click(); } };

// Notes dialog. Same shape as the notifications one: backdrop click and
// Cancel both close without saving, Clear saves an empty note.
$("noteSave").onclick = () => saveNoteDialog($("noteText").value);
$("noteClear").onclick = () => saveNoteDialog("");
$("tagsCancel").onclick = closeTagsDialog;
$("tagsSave").onclick = saveTagsDialog;
$("tagsText").addEventListener("input", renderTagPick);
$("tagsText").addEventListener("keydown", e => { if (e.key === "Enter") { e.preventDefault(); saveTagsDialog(); } });
$("tagsModal").onclick = e => { if (e.target.id === "tagsModal") closeTagsDialog(); };
$("homeGroup").onchange = () => render();
$("cardsClose").onclick = closeCardsDialog;
$("cardsAdd").onclick = () => {
  const id = Number($("cardsPick").value);
  if (!id) { showErr("cardsErr", "Pick the device to combine into this one."); return; }
  if (cardsHost) combineCard(id, cardsHost.id);
};
$("cardsModal").onclick = e => { if (e.target.id === "cardsModal") closeCardsDialog(); };
$("gwCancel").onclick = closeGatewayDialog;
$("gwSave").onclick = saveGatewayDialog;
$("gwModal").onclick = e => { if (e.target.id === "gwModal") closeGatewayDialog(); };
$("noteCancel").onclick = closeNoteDialog;
$("noteModal").onclick = e => { if (e.target.id === "noteModal") closeNoteDialog(); };
$("noteText").onkeydown = e => {
  if (e.key === "Escape") { e.preventDefault(); closeNoteDialog(); }
  // Enter inserts a newline as usual; Ctrl/Cmd+Enter saves.
  if (e.key === "Enter" && (e.ctrlKey || e.metaKey)) { e.preventDefault(); $("noteSave").click(); }
};

// Switch layout dialogs: same shape as the notes one.
$("plugSwitch").onchange = () => syncPlugPort(0);
$("plugSave").onclick = savePlugDialog;
$("plugCancel").onclick = closePlugDialog;
$("plugNewSwitch").onclick = () => { const h = plugHost; closePlugDialog(); openSwitchDialog(null, null, h); };
$("plugModal").onclick = e => { if (e.target.id === "plugModal") closePlugDialog(); };
$("swHost").onchange = () => {
  // Picking the switch's own device names it after that device, unless a name was typed.
  const h = hosts.find(x => x.id === Number($("swHost").value));
  if (h && !$("swName").value.trim()) $("swName").value = nameOrIp(h);
  syncSwitchDialog(0);
};
$("swUp").onchange = () => syncSwitchDialog(0);
$("swKind").onchange = () => {
  const kind = $("swKind").value;
  if (!swEditing) {
    $("swTitle").textContent = `Add a ${kindNoun(kind)}`;
    // Swap the starting port count, unless one was already typed in.
    if (Object.values(KIND_PORTS).includes(Number($("swPorts").value))) $("swPorts").value = KIND_PORTS[kind];
    if (kind === "router") pickGatewayForSwitch();
  }
  syncSwitchDialog(0);
};
$("swSave").onclick = saveSwitchDialog;
$("swAddSsid").onclick = () => { swThenSsid = true; saveSwitchDialog(); };
$("swDelete").onclick = deleteSwitchDialog;
$("swCancel").onclick = () => {
  const back = closeSwitchDialog();
  if (back) { const h = hosts.find(x => x.id === back.id); if (h) openPlugDialog(h); }
};
$("swModal").onclick = e => { if (e.target.id === "swModal") closeSwitchDialog(); };
$("swName").onkeydown = e => { if (e.key === "Enter") { e.preventDefault(); saveSwitchDialog(); } };
$("swAdd").onclick = () => openSwitchDialog(null);
$("plugFind").onclick = () => { const h = plugHost; closePlugDialog(); if (h) jumpToHost(h.id); };
$("plugBlinkBtn").onclick = () => { if (plugHost) startBlink(plugHost, "plugBlink"); };
$("plugType").onclick = () => { const h = plugHost; closePlugDialog(); if (h) openTypeDialog(h); };
$("typeCancel").onclick = closeTypeDialog;
$("typeModal").onclick = e => { if (e.target.id === "typeModal") closeTypeDialog(); };
$("blinkBarStop").onclick = stopBlink;
$("portsFindBtn").onclick = () => {
  const h = hosts.find(x => x.id === Number($("portsFindHost").value));
  if (h) startBlink(h, "portsBlink");
};
$("portsSave").onclick = savePortsDialog;
$("portsCancel").onclick = closePortsDialog;
$("portsEditSwitch").onclick = () => { const sw = portsSwitch; closePortsDialog(); if (sw) openSwitchDialog(sw); };
$("portsModal").onclick = e => { if (e.target.id === "portsModal") closePortsDialog(); };

// One Escape to close whatever is open, innermost first: a dialog, then an
// open ⋯ menu, then an expanded History panel. Bound on the document so it
// works wherever focus happens to be, not only inside the note field.
document.addEventListener("keydown", e => {
  // "/" jumps to the search box from anywhere that isn't already a text field.
  if (e.key === "/" && !e.ctrlKey && !e.metaKey && !e.altKey) {
    const t = e.target;
    const typing = t && (t.tagName === "INPUT" || t.tagName === "TEXTAREA" || t.tagName === "SELECT" || t.isContentEditable);
    // On the Map the same key goes to the box that finds a device on the map.
    const box = view === "map" ? $("mapFind") : $("search");
    if (!typing) { e.preventDefault(); box.focus(); box.select(); }
    return;
  }
  if (e.key !== "Escape") return;
  if (document.activeElement === $("search")) {
    if ($("search").value) { $("search").value = ""; query = ""; render(); }
    $("search").blur();
    return;
  }
  if (!$("freeModal").hidden) { $("freeModal").hidden = true; return; }
  if (!$("newsModal").hidden) { closeNews(); return; }
  if (floorArmed !== null || floorArmedGroup !== null) { floorArmed = null; floorArmedGroup = null; renderFloor(); return; }
  if (!$("tagsModal").hidden) { closeTagsDialog(); return; }
  if (!$("cardsModal").hidden) { closeCardsDialog(); return; }
  if (!$("gwModal").hidden) { closeGatewayDialog(); return; }
  if (!$("bulkModal").hidden) { closeBulkModal(); return; }
  if (!$("snoozeModal").hidden) { closeSnoozeDialog(); return; }
  if (!$("snmpModal").hidden) { closeSnmpDialog(); return; }
  if (!$("kindModal").hidden) { closeKindDialog(); return; }
  if (!$("noteModal").hidden) { closeNoteDialog(); return; }
  if (!$("detailsModal").hidden) { closeDetailsDialog(); return; }
  if (!$("swModal").hidden) { closeSwitchDialog(); return; }
  if (!$("plugModal").hidden) { closePlugDialog(); return; }
  if (!$("portsModal").hidden) { closePortsDialog(); return; }
  if (!$("typeModal").hidden) { closeTypeDialog(); return; }
  if (!$("secretModal").hidden) { closeSecret(); return; }
  if (!$("scanModal").hidden) { $("scanModal").hidden = true; return; }
  if (blink) { stopBlink(); return; }
  if (mapExpanded) { toggleMapExpanded(mapExpanded); return; }
  const openMenu = document.querySelector(".row-menu.show");
  if (openMenu) { openMenu.classList.remove("show"); return; }
  if (toolsOpen) { toolsOpen = false; $("toolsMenu").classList.remove("show"); return; }
  if (scanOpen) { closeScanMenu(); $("scanBtn").focus(); return; }
  if (guessFilter !== null) { guessFilter = null; render(); return; }
  if (expandedId !== null) { expandedId = null; render(); }
});

// Copy that also works on a plain http:// LAN address, where the browser
// leaves navigator.clipboard undefined because the page isn't a secure context.
async function copyText(text) {
  try { await navigator.clipboard.writeText(text); return true; } catch {}
  try {
    const t = document.createElement("textarea");
    t.value = text;
    t.style.cssText = "position:fixed;top:-1000px;opacity:0";
    document.body.appendChild(t);
    t.select();
    const ok = document.execCommand("copy");
    t.remove();
    return ok;
  } catch { return false; }
}

// ---- Phone alerts without Discord: ntfy, with the topic picked for you ----
// The topic name is the only thing keeping the channel private, so it's 12
// random characters from an alphabet with no lookalikes to mistype.
function newPhoneTopic() {
  const n = new Uint8Array(12);
  if (window.crypto && crypto.getRandomValues) crypto.getRandomValues(n);
  else for (let i = 0; i < n.length; i++) n[i] = Math.floor(Math.random() * 256);
  const ALPHA = "abcdefghijkmnpqrstuvwxyz23456789";
  return "bamf-" + [...n].map(v => ALPHA[v % ALPHA.length]).join("");
}
function phoneUrl() { return "https://ntfy.sh/" + $("phoneTopic").textContent; }

$("phoneSetup").onclick = () => {
  const panel = $("phonePanel");
  panel.hidden = !panel.hidden;
  $("phoneSetup").setAttribute("aria-expanded", String(!panel.hidden));
  if (!panel.hidden && !$("phoneTopic").textContent) $("phoneTopic").textContent = newPhoneTopic();
};
$("phoneNew").onclick = () => { $("phoneTopic").textContent = newPhoneTopic(); };
$("phoneCopy").onclick = async () => {
  toast(await copyText(phoneUrl()) ? "Copied " + phoneUrl() : phoneUrl());
};
$("phoneUse").onclick = () => {
  $("notifyUrl").value = phoneUrl();
  $("notifyFormat").value = "ntfy";
  $("notifySave").click();
};

async function saveWebhook(url) {
  const r = await fetch("/api/settings/webhook", {
    method: "POST",
    headers: { "Content-Type": "application/json" },
    body: JSON.stringify({ url, format: $("notifyFormat").value }),
  });
  return { ok: r.ok, data: await r.json() };
}

async function saveWebhookToken(body) {
  const r = await fetch("/api/settings/webhooktoken", { method: "POST", headers: { "Content-Type": "application/json" }, body: JSON.stringify(body) });
  return { ok: r.ok, data: await r.json().catch(() => ({})) };
}

$("notifyTokenClear").onclick = async () => {
  const out = $("notifyResult");
  try {
    const { ok, data } = await saveWebhookToken({ clear: true });
    if (!ok) { out.innerHTML = `<span class="none">${esc(data.error || "Could not remove the token.")}</span>`; return; }
    $("notifyToken").value = "";
    setWebhookHasToken(false);
    toast("Access token removed");
  } catch { out.innerHTML = '<span class="none">Could not remove the token - see server logs.</span>'; }
};

$("notifySave").onclick = async () => {
  const url = $("notifyUrl").value.trim();
  const token = $("notifyToken").value.trim();
  const out = $("notifyResult");
  // A token can be added to a webhook that is already saved without pasting its address again.
  if (!url && !(token && webhookConfigured)) { out.innerHTML = '<span class="scan-progress">Paste a webhook URL first.</span>'; return; }
  out.innerHTML = '<span class="scan-progress">Saving…</span>';
  try {
    let data = {};
    if (url) {
      const saved = await saveWebhook(url);
      if (!saved.ok) { out.innerHTML = `<span class="none">${esc(saved.data.error || "Could not save that URL.")}</span>`; return; }
      data = saved.data;
    }
    let insecureToken = false;
    if (token) {
      const t = await saveWebhookToken({ token });
      if (!t.ok) { out.innerHTML = `<span class="none">${esc(t.data.error || "Could not save that token.")}</span>`; return; }
      insecureToken = !!t.data.insecure;
      $("notifyToken").value = "";
    }

    out.innerHTML = '<span class="scan-progress">Saved — sending a test…</span>';
    const t = await fetch("/api/webhook/test", { method: "POST" });
    const td = await t.json();
    if (td.ok) {
      out.innerHTML = `<span class="scan-progress">Test sent${data.discord ? " — check your Discord channel" : ""}.</span>`
        + (data.insecure ? '<div class="none">Note: this is an http:// URL, so alerts travel in plaintext.</div>' : "")
        + (insecureToken ? '<div class="none">Note: this is an http:// address, so the access token travels unencrypted.</div>' : "")
        + (data.tokenDropped ? '<div class="none">The saved access token was removed because this address is on a different server. Add one again if it needs one.</div>' : "");
      toast("Notifications on");
    } else {
      out.innerHTML = `<span class="none">Saved, but the test failed: ${esc(td.error || "unknown error")}</span>`;
    }
    await refresh();
    $("notifyCurrent").textContent = "Currently saved: " + (webhookMasked || "(saved)");
    $("notifyClear").style.display = "";
    setWebhookHasToken(webhookHasToken);   // the poll above has what the server now says
  } catch { out.innerHTML = '<span class="none">Could not save — see server logs.</span>'; }
};

$("notifyClear").onclick = async () => {
  try {
    await saveWebhook("");
    await refresh();
    $("notifyUrl").value = "";
    $("notifyResult").innerHTML = "";
    fillNotify();
    toast("Webhook removed — notifications off");
  } catch { toast("Could not remove the webhook"); }
};

// Opens a new GitHub issue with the version details already filled in, so a
// report arrives with the one fact that's always needed and always forgotten.
// The Feedback address, shared by the header link and Tools > Feedback: a new
// issue on this build's own tracker (it follows Bamf:UpdateRepo, so a fork's
// reports go to the fork), pre-filled with a skeleton, the version and build
// stamp, and the browser. Deliberately carries nothing about the network being
// monitored - no device names, addresses or counts.
function feedbackHref() {
  const base = repoUrl || "https://github.com/rhc52980/BAMF_Network_Monitor";
  const body = [
    "**What happened?**", "", "",
    "**What did you expect instead?**", "", "",
    "**Steps to reproduce**", "", "",
    "---",
    `BAMF ${appVersion || "?"}${buildDate ? ` (built ${buildDate} UTC)` : ""}`,
    navigator.userAgent,
  ].join("\n");
  return `${base}/issues/new?body=${encodeURIComponent(body)}`;
}
$("feedback").onclick = () => window.open(feedbackHref(), "_blank", "noopener");

// Settings → Alerts → Test: the saved main webhook, without pasting it again.
$("notifyTest").onclick = async () => {
  const btn = $("notifyTest");
  btn.disabled = true;
  btn.textContent = "Sending\u2026";
  try {
    const r = await fetch("/api/webhook/test", { method: "POST" });
    const data = await r.json();
    toast(data.ok ? "Test sent to the main webhook" : "Webhook test failed: " + (data.error || "unknown error"));
  } catch (e) {
    toast("Webhook test failed \u2014 see server logs");
  }
  btn.disabled = false;
  btn.textContent = "Test";
};

$("exportCsv").onclick = () => {
  const rows = applySort(visible());
  const cols = ["name","dnsHostname","ip","mac","vendor","deviceGuess","deviceType","mapIcon","network","online","known","ignored","firstSeen","lastSeen","switch","switchPort","portLocation"];
  const cell = v => {
    v = String(v ?? "");
    return /[",\n]/.test(v) ? '"' + v.replace(/"/g, '""') + '"' : v;
  };
  const lines = [cols.join(",")];
  for (const h of rows) {
    lines.push([
      dispName(h), h.hostname === "\u2014" ? "" : h.hostname, h.ip, h.mac, h.vendor,
      h.osGuess || "", h.typeName || "", h.deviceType ? typeLabel(h.deviceType) : "", h.subnet, h.online, h.known, h.ignored, h.firstSeen, h.lastSeen,
      switches.find(s => s.id === h.switchId)?.name || "", h.switchId && h.switchPort ? h.switchPort : "",
      h.switchId && h.switchPort ? portLabel(switches.find(s => s.id === h.switchId), h.switchPort) : ""
    ].map(cell).join(","));
  }
  const blob = new Blob([lines.join("\r\n")], { type: "text/csv" });
  const a = document.createElement("a");
  a.href = URL.createObjectURL(blob);
  a.download = "bamf-hosts-" + new Date().toISOString().slice(0, 10) + ".csv";
  a.click();
  URL.revokeObjectURL(a.href);
};

document.addEventListener("click", (e) => {
  if (!e.target.closest(".more-wrap"))
    document.querySelectorAll(".row-menu.show").forEach(m => m.classList.remove("show"));
});

// Row menus are position: fixed so the table can't clip them. Open below the
// ⋯ button, right-aligned to it; flip above when there's no room below.
function placeRowMenu(menu, btn) {
  const r = btn.getBoundingClientRect();
  const mw = menu.offsetWidth, mh = menu.offsetHeight;
  const vw = document.documentElement.clientWidth, vh = window.innerHeight, pad = 8;
  let left = r.right - mw;
  if (left < pad) left = r.left;
  left = Math.max(pad, Math.min(left, vw - mw - pad));
  let top = r.bottom + 4;
  if (top + mh > vh - pad) {
    const above = r.top - 4 - mh;
    top = above >= pad ? above : Math.max(pad, vh - mh - pad);
  }
  menu.style.left = left + "px";
  menu.style.top = top + "px";
}
// A fixed menu would drift off its row, so close it when anything scrolls
// (capture catches the table's sideways scroll too) or the window resizes.
const closeRowMenus = (e) => {
  if (e && e.target instanceof Element && e.target.closest(".row-menu")) return;
  document.querySelectorAll(".row-menu.show").forEach(m => m.classList.remove("show"));
};
window.addEventListener("scroll", closeRowMenus, true);
window.addEventListener("resize", closeRowMenus);

document.querySelectorAll(".stat.clickable").forEach(s => s.onclick = () => {
  filter = s.dataset.jump;
  document.querySelectorAll(".tab").forEach(x => x.classList.toggle("active", x.dataset.filter === filter));
  showView("devices");
});

let toolsOpen = false;
$("toolsBtn").onclick = (e) => {
  e.stopPropagation();
  if (scanOpen) closeScanMenu();
  toolsOpen = !toolsOpen;
  $("toolsMenu").classList.toggle("show", toolsOpen);
};
document.addEventListener("click", (e) => {
  if (toolsOpen && !e.target.closest(".tools-menu-wrap")) {
    toolsOpen = false;
    $("toolsMenu").classList.remove("show");
  }
});

// ---------- Settings ----------
// Loaded on demand rather than folded into the 10s poll: it is read rarely, and
// refreshing it under someone mid-edit would overwrite what they were typing.
let settingsData = null;

function setMsg(text, kind) {
  for (const id of ["setResult", "setResultSys"]) {
    const el = $(id);
    el.textContent = text;
    el.className = "set-result" + (kind ? " " + kind : "");
  }
}

async function loadSettings() {
  setMsg("");
  try {
    const r = await fetch("/api/settings");
    if (!r.ok) throw new Error("HTTP " + r.status);
    settingsData = await r.json();
  } catch (e) {
    setMsg("Couldn't load settings: " + plainError(e), "err");
    return;
  }
  const e = settingsData.editable, ro = settingsData.readOnly;
  loadAlertBehaviour();
  loadTidy();
  loadHeartbeat();
  loadDiskAlertSettings();
  renderHttps(e.https);
  $("setInterval").value = e.scanIntervalSeconds;
  $("setInterval").min = settingsData.minIntervalSeconds;
  $("setConcurrency").value = e.pingConcurrency;
  $("setRetention").value = e.historyRetentionDays;
  $("setMisses").value = e.offlineAfterMissedScans;
  const mdnsBtn = $("setMdns");
  mdnsBtn.classList.toggle("on", !!e.mdnsListen);
  mdnsBtn.setAttribute("aria-pressed", e.mdnsListen ? "true" : "false");
  const ms = e.mdnsStatus || {};
  $("setMdnsStatus").textContent = !e.mdnsListen
    ? "Off."
    : ms.running
      ? `Listening on ${(ms.interfaces || []).join(", ")} · ${ms.packets || 0} announcements heard.`
      : (ms.error ? `Not listening: ${ms.error}` : "Starting on the next scan.");

  fillReport(e.report || {});
  if (typeof e.networkScore === "boolean") networkScore = e.networkScore;
  renderScoreToggle();
  if (typeof e.allQuiet === "boolean") { allQuiet = e.allQuiet; allQuietHour = e.allQuietHour ?? 8; }
  fillAllQuiet(null);
  fetch("/api/all-quiet").then(r => r.ok ? r.json() : null).then(q => { if (q) fillAllQuiet(q); }).catch(() => {});
  rulesData = e.rules || null;
  fillRules();
  if (typeof e.arpWatch === "boolean") arpWatch = e.arpWatch;
  if (typeof e.certWatch === "boolean") certWatch = e.certWatch;
  if (typeof e.ipv6Watch === "boolean") ipv6Watch = e.ipv6Watch;
  if (typeof e.routerAdvertWatch === "boolean") raWatch = e.routerAdvertWatch;
  if (typeof e.dnsBypassWatch === "boolean") dnsBypassWatch = e.dnsBypassWatch;
  if (typeof e.dnsBypassAlert === "boolean") dnsBypassAlert = e.dnsBypassAlert;
  if (typeof e.sameDeviceHints === "boolean") sameHints = e.sameDeviceHints;
  if (typeof e.networkNamesInAlerts === "boolean") netNamesAlerts = e.networkNamesInAlerts;
  if (typeof e.offHoursAlert === "boolean") offHoursAlert = e.offHoursAlert;
  clockCache = { enabled: e.clockCheck === true, serverSetting: e.clockServer || "", maxSeconds: e.clockMaxSeconds || 30, last: clockCache && clockCache.last, server: clockCache && clockCache.server };
  loadClock();
  loadDdns();
  loadEscalation();
  loadDnsFilter();
  loadGear();
  loadFirewalls();
  loadOui();
  loadChecks();
  if (typeof e.takeoverAlert === "boolean") takeoverAlert = e.takeoverAlert;
  if (typeof e.dnsWatch === "boolean") dnsWatch = e.dnsWatch;
  if (typeof e.wanQuality === "boolean") wanQualityAlert = e.wanQuality;
  if (typeof e.latencyAlert === "boolean") latencyAlert = e.latencyAlert;
  if (typeof e.latencyAlertMs === "number") latencyAlertMs = e.latencyAlertMs;
  if (typeof e.flowWatch === "boolean") flowWatch = e.flowWatch;
  if (typeof e.spikeAlert === "boolean") spikeAlert = e.spikeAlert;
  if (typeof e.firstWeekReport === "boolean") firstWeekReport = e.firstWeekReport;
  renderArpWatchToggle();
  renderCertWatchToggle();
  renderIpv6WatchToggle();
  renderRaWatchToggle();
  renderBypassToggles();
  renderOffHoursToggle();
  renderTakeoverToggle();
  renderLatencyAlert();
  if (typeof e.addressWatch === "boolean") addressWatch = e.addressWatch;
  if (typeof e.addressWatchMinutes === "number") addressWatchMinutes = e.addressWatchMinutes;
  if (typeof e.signInAlert === "boolean") signInAlert = e.signInAlert;
  renderFlowToggles();
  renderLatencyAlert();
  renderSignInAlert();
  loadWan(true).then(renderAddressWatch);
  loadSecurity().then(renderDnsWatch);
  loadGreyNoise().then(renderGreyNoiseToggle);
  loadWan(true).then(renderWanToggle);
  loadSpeed().then(renderSpeedSetting);
  $("setNewDays").value = newDays;
  loadRouterImport();
  loadAuth();

  // The instant-apply toggles and the notifications card draw from the last
  // /api/hosts poll rather than this endpoint, so refresh them here too.
  renderArpToggle();
  renderRandToggle();
  renderLatencyToggle();
  renderTrafficToggle();
  renderHolidayToggle();
  renderUpdateToggle();
  fillNotify();

  // As they are now, not as of the last scan, so one just added shows at once.
  const nets = (e.networks && e.networks.list) || ro.subnets || [];
  const tbl = $("setNetTable");
  tbl.innerHTML = "";
  if (!nets.length) {
    $("setNetNote").textContent = "No networks configured.";
  } else {
    $("setNetNote").textContent = "";
    const paused = new Set(e.disabledSubnets || []);
    nets.forEach(net => {
      const override = e.subnetIntervalOverrides ? e.subnetIntervalOverrides[net] : undefined;
      const effective = e.subnetIntervalSeconds ? e.subnetIntervalSeconds[net] : undefined;
      const isOn = !paused.has(net);
      const tr = document.createElement("tr");
      tr.classList.toggle("set-net-paused", !isOn);

      // Same pill switch as the header toggles, so "on" reads the same way
      // everywhere. Only flips local state; nothing is sent until Save.
      const tdOn = document.createElement("td");
      const sw = document.createElement("button");
      sw.type = "button";
      sw.className = "arp-toggle set-net-toggle" + (isOn ? " on" : "");
      sw.dataset.net = net;
      sw.title = isOn ? "Scanning - click to pause this network" : "Paused - click to resume scanning";
      sw.setAttribute("aria-pressed", isOn ? "true" : "false");
      sw.innerHTML = '<span class="pill"></span>';
      tdOn.appendChild(sw);
      tr.appendChild(tdOn);

      const tdNet = document.createElement("td");
      tdNet.className = "set-net";
      tdNet.textContent = net;
      // A name of your own for it (Home, Guest, IoT), shown beside the range everywhere the network appears. Saved as you leave the box.
      const lab = document.createElement("input");
      lab.className = "modal-input set-net-label";
      lab.type = "text"; lab.maxLength = 40; lab.placeholder = "Name, e.g. IoT";
      lab.value = networkLabels[net] || "";
      lab.setAttribute("aria-label", `A name for ${net}`);
      lab.title = "Shown with the range on the tabs, in the list and on the Map. Leave it empty for the range alone. Devices stay filed by the range.";
      lab.onchange = () => saveNetworkLabel(net, lab);
      lab.onkeydown = e => { if (e.key === "Enter") { e.preventDefault(); lab.blur(); } };
      tdNet.appendChild(lab);
      tr.appendChild(tdNet);

      const tdEff = document.createElement("td");
      tdEff.className = "set-eff";
      const noIf = isOn && scanModes[net] === "skipped";
      tdEff.textContent = !isOn ? "paused" : (effective === undefined ? "" : "every " + effective + "s");
      if (noIf) {
        tdEff.appendChild(document.createTextNode(" \u00b7 no interface on this machine"));
        tdEff.title = "This machine has no address on this network, so scanning it finds nothing. Remove it from Bamf:Subnets, or add a NIC on it.";
        tr.classList.add("set-net-paused");
      }
      if (isOn && !noIf && subnetNextDue[net]) {
        // Ticks along with the header countdown; see the interval near it.
        const due = document.createElement("span");
        due.dataset.dueNet = net; due.dataset.dueFmt = "in";
        due.textContent = dueText(subnetNextDue[net], "in");
        tdEff.appendChild(document.createTextNode(" \u00b7 "));
        tdEff.appendChild(due);
      }
      tr.appendChild(tdEff);

      const tdIn = document.createElement("td");
      const input = document.createElement("input");
      input.className = "modal-input set-net-input";
      input.type = "number";
      input.min = settingsData.minIntervalSeconds;
      input.step = "1";
      input.placeholder = "default";
      input.setAttribute("aria-label", `Scan interval in seconds for ${net}`);
      input.dataset.net = net;
      input.disabled = !isOn;
      if (override !== undefined) input.value = override;
      tdIn.appendChild(input);
      tr.appendChild(tdIn);

      const tdRm = document.createElement("td");
      tdRm.className = "set-net-rm-cell";
      const ed = document.createElement("button");
      ed.type = "button";
      ed.className = "set-net-edit";
      ed.textContent = "\u270e";
      ed.title = `Change ${net} to another range. Its devices move with it.`;
      ed.setAttribute("aria-label", `Change ${net}`);
      ed.onclick = () => editNetworkDialog(net);
      tdRm.appendChild(ed);
      if (nets.length > 1) {
        const rm = document.createElement("button");
        rm.type = "button";
        rm.className = "set-net-rm";
        rm.textContent = "\u00d7";
        rm.title = `Stop scanning ${net} and take it off the list. You choose what happens to its devices.`;
        rm.setAttribute("aria-label", `Remove ${net}`);
        rm.onclick = () => removeNetworkDialog(net);
        tdRm.appendChild(rm);
      }
      tr.appendChild(tdRm);

      sw.onclick = () => {
        const nowOn = !sw.classList.contains("on");
        sw.classList.toggle("on", nowOn);
        sw.setAttribute("aria-pressed", nowOn ? "true" : "false");
        sw.title = nowOn ? "Scanning - click to pause this network" : "Paused - click to resume scanning";
        tr.classList.toggle("set-net-paused", !nowOn);
        input.disabled = !nowOn;
        tdEff.textContent = nowOn
          ? (effective === undefined ? "" : "now every " + effective + "s")
          : "paused";
      };

      tbl.appendChild(tr);
    });
  }

  renderNetworkSource(e.networks);
  renderOtherNetworks(nets);
  renderIntegrations(e, ro);
  renderBackup(e.backup);
  loadUnusualSetting();
  loadServiceWatch();
  loadWatchlists();
  loadSyslog();
  loadDhcpProbe();

  const roEl = $("setReadOnly");
  roEl.innerHTML = "";
  [
    ["Networks", (ro.subnets || []).join(", ") || "—"],
    ["Listening on", ro.urls || "—"],
    ["Database", ro.databasePath || "—"],
    ["OUI auto-download", ro.autoDownloadOui ? "on" : "off"],
    ["Update repo", ro.updateRepo || "—"],
  ].forEach(([k, v]) => {
    const dk = document.createElement("div");
    dk.className = "set-ro-k";
    dk.textContent = k;
    const dv = document.createElement("div");
    dv.className = "set-ro-v";
    dv.textContent = v;
    roEl.appendChild(dk);
    roEl.appendChild(dv);
  });
}

async function saveSettings() {
  const body = {
    scanIntervalSeconds: Number($("setInterval").value),
    pingConcurrency: Number($("setConcurrency").value),
    historyRetentionDays: Number($("setRetention").value),
    offlineAfterMissedScans: Number($("setMisses").value),
    mdnsListen: $("setMdns").classList.contains("on"),
    subnetIntervalSeconds: {},
  };
  // Sent as a whole map, so clearing a box removes that override rather than
  // leaving the previously saved value in place.
  document.querySelectorAll(".set-net-input").forEach(i => {
    const v = i.value.trim();
    if (v !== "") body.subnetIntervalSeconds[i.dataset.net] = Number(v);
  });
  // Likewise the paused list is sent whole: switching a network back on means
  // it is absent from the list, not present with a flag.
  body.disabledSubnets = [...document.querySelectorAll(".set-net-toggle")]
    .filter(b => !b.classList.contains("on"))
    .map(b => b.dataset.net);

  setMsg("Saving…");
  try {
    const r = await fetch("/api/settings/scan", {
      method: "POST",
      headers: { "Content-Type": "application/json" },
      body: JSON.stringify(body),
    });
    if (!r.ok) {
      const d = await r.json().catch(() => ({}));
      setMsg(d.error || ("Save failed: " + plainStatus(r.status)), "err");
      return;
    }
    await loadSettings();
    setMsg("Saved — applies on the next scan.", "ok");
  } catch (e) {
    setMsg("Save failed: " + plainError(e), "err");
  }
}

// ---- The first-run setup ----
// Save a network's name, and show it everywhere at once.
async function saveNetworkLabel(net, input) {
  const res = $("setNetResult");
  try {
    const r = await fetch("/api/settings/network-label", {
      method: "POST", headers: { "Content-Type": "application/json" }, body: JSON.stringify({ network: net, label: input.value }),
    });
    const d = await r.json().catch(() => ({}));
    if (!r.ok) { res.className = "set-result err"; res.textContent = d.error || plainStatus(r.status); return; }
    networkLabels = d;
    input.value = networkLabels[net] || "";
    res.className = "set-result ok"; res.textContent = input.value ? `${net} is now ${input.value}.` : `${net} has no name now.`;
    netTabSig = null; mapSig = null;
    render();
    if (typeof renderMap === "function") renderMap();
  } catch { res.className = "set-result err"; res.textContent = "Couldn't reach BAMF."; }
}

// Shown once, on a new install: which networks, and a password. The server
// only offers it when BAMF made its database at this start.
let setupNets = [];   // { network, iface, problem, on }
async function checkSetup() {
  let s;
  try {
    const r = await fetch("/api/setup");
    if (!r.ok) return;
    s = await r.json();
  } catch { return; }
  if (!s.pending) return;
  const n = s.networks;
  setupNets = (n.found || []).map(f => ({ network: f.network, iface: f.interface, problem: f.problem, on: !f.problem && n.list.includes(f.network) }));
  for (const net of n.list) if (!setupNets.some(x => x.network === net)) setupNets.push({ network: net, iface: "", problem: null, on: true });
  renderSetupNets();
  $("setupPwAsk").hidden = !!s.password;
  $("setupPwSet").hidden = !s.password;
  $("setupPw").placeholder = `At least ${s.minLength} characters`;
  $("setupModal").hidden = false;
  (s.password ? $("setupGo") : $("setupPw")).focus();
}
function renderSetupNets() {
  const box = $("setupNets");
  box.innerHTML = "";
  if (!setupNets.length) {
    box.innerHTML = '<p class="modal-help">BAMF didn\'t find a network it can watch on this machine. Add one below.</p>';
    return;
  }
  for (const n of setupNets) {
    const row = document.createElement("label");
    row.className = "setup-net" + (n.problem ? " off" : "");
    const cb = document.createElement("input");
    cb.type = "checkbox";
    cb.checked = n.on;
    cb.disabled = !!n.problem;
    cb.onchange = () => { n.on = cb.checked; };
    const name = document.createElement("span");
    name.className = "mono";
    name.textContent = n.network;
    row.append(cb, name);
    if (n.iface || n.problem) {
      const why = document.createElement("span");
      why.className = "if";
      why.textContent = n.problem ? "Can't be watched from here: " + n.problem : n.iface;
      row.appendChild(why);
    }
    box.appendChild(row);
  }
}
function setupMsg(text, kind) {
  const el = $("setupMsg");
  el.textContent = text;
  el.className = "set-result" + (kind ? " " + kind : "");
}
$("setupNetAdd").onclick = () => {
  const v = $("setupNetNew").value.trim();
  if (!v) return;
  if (!setupNets.some(n => n.network === v)) setupNets.push({ network: v, iface: "", problem: null, on: true });
  $("setupNetNew").value = "";
  renderSetupNets();
  setupMsg("");
};
$("setupNetNew").onkeydown = e => { if (e.key === "Enter") $("setupNetAdd").click(); };
async function finishSetup(skip) {
  const body = { skip };
  if (!skip) {
    body.networks = setupNets.filter(n => n.on).map(n => n.network);
    if (!body.networks.length) { setupMsg("Tick at least one network.", "err"); return; }
    if (!$("setupPwAsk").hidden) {
      body.open = $("setupOpen").checked;
      if (!body.open) {
        if ($("setupPw").value !== $("setupPw2").value) { setupMsg("The two passwords aren't the same.", "err"); $("setupPw2").focus(); return; }
        body.password = $("setupPw").value;
      }
    }
  }
  setupMsg("Saving…");
  try {
    const r = await fetch("/api/setup", {
      method: "POST",
      headers: { "Content-Type": "application/json" },
      body: JSON.stringify(body),
    });
    const d = await r.json().catch(() => ({}));
    if (!r.ok && r.status !== 409) { setupMsg(d.error || "Couldn't save: " + plainStatus(r.status), "err"); return; }
  } catch (e) {
    setupMsg("Couldn't save: " + plainError(e), "err");
    return;
  }
  $("setupModal").hidden = true;
  if (!skip) toast("BAMF is set up and scanning.");
  refresh();
}
$("setupGo").onclick = () => finishSetup(false);
$("setupSkip").onclick = () => finishSetup(true);
$("setupOpen").onchange = () => {
  const open = $("setupOpen").checked;
  $("setupPw").disabled = $("setupPw2").disabled = open;
};

// ---- Settings → Scanning → Networks: adding and removing ----
// Networks saved here replace appsettings.json's list; only private ones no
// bigger than a sweep covers can be added (the server says why if not).
function renderNetworkSource(n) {
  if (!n) return;
  const found = $("setNetFound");
  const extra = (n.found || []).filter(f => !f.problem && !n.list.includes(f.network));
  found.hidden = !extra.length;
  found.innerHTML = "";
  if (extra.length) {
    found.append("On this machine: ");
    for (const f of extra) {
      const b = document.createElement("button");
      b.type = "button";
      b.textContent = `+ ${f.network} (${f.interface})`;
      b.title = `Scan ${f.network} too: this machine is on it, through ${f.interface}.`;
      b.onclick = () => saveNetworks([...n.list, f.network], `Added ${f.network}.`);
      found.appendChild(b);
    }
  }
  const src = $("setNetSource");
  if (n.source === "settings") {
    src.innerHTML = "These networks are saved here. ";
    const back = document.createElement("button");
    back.type = "button";
    back.textContent = "Use appsettings.json's instead";
    back.onclick = async () => {
      try { await fetch("/api/settings/networks/reset", { method: "POST" }); } catch { }
      await loadSettings();
    };
    src.appendChild(back);
  } else {
    src.innerHTML = n.source === "file"
      ? "These networks come from <span class=\"mono\">appsettings.json</span>. Adding or removing one here saves the list here instead."
      : "No networks are listed in <span class=\"mono\">appsettings.json</span>, so BAMF scans every network this machine is on.";
  }
}
function netMsg(text, kind) {
  const el = $("setNetResult");
  el.textContent = text;
  el.className = "set-result" + (kind ? " " + kind : "");
}
async function saveNetworks(list, done) {
  netMsg("Saving…");
  try {
    const r = await fetch("/api/settings/networks", {
      method: "POST",
      headers: { "Content-Type": "application/json" },
      body: JSON.stringify({ networks: list }),
    });
    const d = await r.json().catch(() => ({}));
    if (!r.ok) { netMsg(d.error || "Couldn't save: " + plainStatus(r.status), "err"); return false; }
    await loadSettings();
    netMsg(done + " Scanning now.", "ok");
    return true;
  } catch (e) {
    netMsg("Couldn't save: " + plainError(e), "err");
    return false;
  }
}
async function addNetwork() {
  const box = $("setNetNew");
  const v = box.value.trim();
  if (!v) { netMsg("Type a network first, like 192.168.1.0/24.", "err"); box.focus(); return; }
  const list = (settingsData?.editable?.networks?.list) || [];
  if (await saveNetworks([...list, v], `Added ${v}.`)) box.value = "";
}
// ---- Settings → Scanning → Networks: changing one, and removing one with a say in its devices ----
// A network's devices are filed under its name, so a new range has to carry them
// along, and taking one away has to say what becomes of them.
function closeNetAction() { const b = $("setNetAction"); b.hidden = true; b.innerHTML = ""; }
async function netUsage(net, to) {
  try {
    const r = await fetch("/api/settings/networks/usage?network=" + encodeURIComponent(net) + (to ? "&to=" + encodeURIComponent(to) : ""));
    const d = await r.json().catch(() => ({}));
    return r.ok ? d : { error: d.error || "Couldn't check: " + plainStatus(r.status) };
  } catch (e) { return { error: "Couldn't check: " + plainError(e) }; }
}
const devs = n => n + " device" + (n === 1 ? "" : "s");
async function postNetAction(url, body, note) {
  note.className = "sna-note"; note.textContent = "Saving…";
  try {
    const r = await fetch(url, { method: "POST", headers: { "Content-Type": "application/json" }, body: JSON.stringify(body) });
    const d = await r.json().catch(() => ({}));
    if (!r.ok) { note.className = "sna-note err"; note.textContent = d.error || "Couldn't save: " + plainStatus(r.status); return null; }
    return d;
  } catch (e) { note.className = "sna-note err"; note.textContent = "Couldn't save: " + plainError(e); return null; }
}
function doneNetAction(text) {
  closeNetAction();
  loadSettings();
  refresh();
  netMsg(text + " Scanning now.", "ok");
}
async function editNetworkDialog(net) {
  const box = $("setNetAction");
  box.hidden = false;
  box.innerHTML = `<div class="sna-title">Change <span class="mono">${esc(net)}</span> to</div>
    <input class="modal-input" id="snaTo" value="${esc(net)}" aria-label="The network it should become" autocomplete="off" spellcheck="false">
    <div class="sna-note" id="snaNote">Checking…</div>
    <label class="sna-opt" id="snaForgetRow" hidden><input type="checkbox" id="snaForget"><span id="snaForgetText"></span></label>
    <div class="sna-btns"><button type="button" class="export-btn" id="snaSave">Save</button><button type="button" class="export-btn" id="snaCancel">Cancel</button></div>`;
  const to = $("snaTo"), note = $("snaNote"), row = $("snaForgetRow");
  let seq = 0, timer = null;
  const check = async () => {
    const mine = ++seq, v = to.value.trim();
    const d = await netUsage(net, v);
    if (mine !== seq) return;
    row.hidden = true;
    if (d.error) { note.className = "sna-note err"; note.textContent = d.error; return; }
    note.className = "sna-note";
    if (!d.devices) { note.textContent = "No devices are filed under it, so nothing has to move."; return; }
    const stay = d.devices - d.fitsNew;
    note.textContent = `${devs(d.devices)} ${d.devices === 1 ? "is" : "are"} filed under it. ${d.fitsNew ? `${d.fitsNew} fit${d.fitsNew === 1 ? "s" : ""} the new range and move${d.fitsNew === 1 ? "s" : ""} with it, with their history.` : "None of them are in the new range."}`
      + (stay ? ` The other ${stay} stay under ${net}, which then stays in the network tabs until they're gone.` : "");
    if (stay) { row.hidden = false; $("snaForgetText").textContent = `Forget the ${stay} that don't fit (hidden, and brought back from the Forgotten tab)`; }
  };
  to.oninput = () => { clearTimeout(timer); timer = setTimeout(check, 300); };
  to.onkeydown = e => { if (e.key === "Enter") $("snaSave").click(); if (e.key === "Escape") { e.stopPropagation(); closeNetAction(); } };
  $("snaCancel").onclick = closeNetAction;
  $("snaSave").onclick = async () => {
    const v = to.value.trim();
    if (!v) { note.className = "sna-note err"; note.textContent = "Type the network it should become."; return; }
    const d = await postNetAction("/api/settings/networks/edit", { from: net, to: v, forgetLeft: $("snaForget").checked && !row.hidden }, note);
    if (!d) return;
    doneNetAction(`Changed ${net} to ${d.network}` + (d.moved ? `, and moved ${devs(d.moved)} with it.` : ".") + (d.forgotten ? ` Forgot ${d.forgotten}.` : ""));
  };
  to.focus();
  to.select();
  check();
}
async function removeNetworkDialog(net) {
  const u = await netUsage(net);
  if (u.error) { netMsg(u.error, "err"); return; }
  // Nothing under it: no choice to make.
  if (!u.devices) {
    const d = await postNetAction("/api/settings/networks/remove", { network: net, devices: "keep" }, $("setNetResult"));
    if (d) doneNetAction(`Removed ${net}.`);
    return;
  }
  const box = $("setNetAction");
  box.hidden = false;
  const moves = u.moveTo || [];
  const it = u.devices === 1 ? "it" : "them";
  box.innerHTML = `<div class="sna-title">Stop scanning <span class="mono">${esc(net)}</span></div>
    <div class="sna-note">${devs(u.devices)} ${u.devices === 1 ? "is" : "are"} filed under it${u.online ? ` (${u.online} online)` : ""}. What should happen to ${it}?</div>
    <label class="sna-opt"><input type="radio" name="snaDev" value="keep" checked><span>Keep ${it} as ${u.devices === 1 ? "it is" : "they are"}<small>Stays in the list with its history. ${esc(net)} stays among the network tabs until nothing is under it.</small></span></label>
    ${moves.length ? `<label class="sna-opt"><input type="radio" name="snaDev" value="move"><span>Move the ones another network holds into<select id="snaMoveTo" aria-label="The network to move them to">${moves.map(m => `<option value="${esc(m.network)}">${esc(m.network)} (${m.count})</option>`).join("")}</select><small>With their history. Any it doesn't hold stay under ${esc(net)}.</small></span></label>` : ""}
    <label class="sna-opt"><input type="radio" name="snaDev" value="forget"><span>Forget ${it}<small>Hidden from the lists, not deleted: bring ${it} back from the Forgotten tab.</small></span></label>
    <div class="sna-note" id="snaNote"></div>
    <div class="sna-btns"><button type="button" class="export-btn" id="snaGo">Remove ${esc(net)}</button><button type="button" class="export-btn" id="snaCancel">Cancel</button></div>`;
  $("snaCancel").onclick = closeNetAction;
  $("snaGo").onclick = async () => {
    const devices = box.querySelector("input[name=snaDev]:checked").value;
    const d = await postNetAction("/api/settings/networks/remove", { network: net, devices, moveTo: devices === "move" ? $("snaMoveTo").value : undefined }, $("snaNote"));
    if (!d) return;
    doneNetAction(`Removed ${net}.` + (d.moved ? ` Moved ${devs(d.moved)}.` : "") + (d.forgotten ? ` Forgot ${devs(d.forgotten)}.` : ""));
  };
}
// ---- Settings → Security → HTTPS ----
// A certificate BAMF makes itself; HTTPS starts with it at the next restart.
function renderHttps(h) {
  if (!h) return;
  const st = $("httpsStatus"), c = h.certificate;
  const addr = `https://${location.hostname}:${h.port}/`;
  const restart = ` ${esc(h.restart)}`;
  st.classList.toggle("bad", h.state === "problem");
  st.innerHTML =
    h.state === "file" ? "<b>On</b>, set in <span class=\"mono\">appsettings.json</span> with its own certificate."
    : h.state === "on" ? `<b>On</b> at <a href="${esc(addr)}">${esc(addr)}</a>, beside plain HTTP.` + (location.protocol === "https:" ? "" : " You're on HTTP now; that link is the encrypted way in.")
    : h.state === "problem" ? `<b>Not on:</b> ${esc(h.problem || "")}`
    : h.state === "restart" && c ? `<b>Ready.</b> HTTPS starts on port ${h.port} the next time BAMF starts.` + restart + " If the machine has a firewall, let that port through too."
    : h.state === "restart" ? `<b>Turned off.</b> HTTPS stops the next time BAMF starts.` + restart
    : "<b>Off.</b> The dashboard is served over plain HTTP.";
  const info = $("httpsCert");
  info.hidden = !c || h.state === "file";
  if (c) {
    const fp = c.fingerprint.match(/.{2}/g).join(":");
    info.innerHTML = `For <span class="mono">${c.names.map(esc).join(", ")}</span><br>`
      + `Good until ${esc(new Date(c.expires).toLocaleDateString())}${httpsExpiry(c.expires)}<br>`
      + `SHA-256 fingerprint, to check against the browser's warning: <span class="mono">${esc(fp)}</span>`;
  }
  $("httpsCreate").hidden = h.state === "file";
  $("httpsCreate").textContent = c ? "New certificate" : "Make a certificate and turn HTTPS on";
  $("httpsDownload").hidden = !c || h.state === "file";
  $("httpsRemove").hidden = !c || h.state === "file";
}
// Within a month of the end, or past it: time for a new one.
function httpsExpiry(iso) {
  const days = Math.ceil((new Date(iso) - Date.now()) / 86400000);
  return days <= 0 ? `<b class="https-late">, and it has passed. Make a new certificate.</b>`
    : days <= 30 ? `<b class="https-late">, ${days} day${days === 1 ? "" : "s"} from now. Make a new certificate soon.</b>` : "";
}
async function httpsAction(action, done) {
  intMsgHttps("Working…");
  try {
    const r = await fetch("/api/settings/https", { method: "POST", headers: { "Content-Type": "application/json" }, body: JSON.stringify({ action }) });
    const d = await r.json().catch(() => ({}));
    if (!r.ok) throw new Error(d.error || "HTTP " + r.status);
    renderHttps(d);
    intMsgHttps(done, "ok");
  } catch (err) { intMsgHttps(plainError(err), "err"); }
}
function intMsgHttps(text, kind) {
  const el = $("httpsResult");
  el.textContent = text;
  el.className = "set-result" + (kind ? " " + kind : "");
}
$("httpsCreate").onclick = () => {
  const had = settingsData?.editable?.https?.certificate;
  if (had && !confirm("Make a new certificate? It replaces this one at the next restart, and a device that trusted the old one will warn again.")) return;
  httpsAction("create", "Made.");
};
$("httpsRemove").onclick = () => {
  if (!confirm("Turn HTTPS off? It stops when BAMF restarts, and the https:// address stops working then.")) return;
  httpsAction("remove", "Removed.");
};
$("setNetAdd").onclick = addNetwork;
$("setNetNew").onkeydown = e => { if (e.key === "Enter") addNetwork(); };

// ---- Settings → System: MQTT, other BAMF servers, the webhooks' token ----
// Each saved here replaces appsettings.json's. Passwords and the token are
// write-only: the page is only ever told whether one is saved.
let remotesList = [];
function intMsg(id, text, kind) {
  const el = $(id);
  el.textContent = text;
  el.className = "set-result" + (kind ? " " + kind : "");
}
const pill = (id, on) => { const b = $(id); b.classList.toggle("on", !!on); b.setAttribute("aria-pressed", on ? "true" : "false"); };
["mqttTls", "mqttDiscovery"].forEach(id => { $(id).onclick = () => pill(id, !$(id).classList.contains("on")); });
function renderIntegrations(e, ro, statusOnly) {
  const m = e.mqtt;
  if (m && !statusOnly) {
    $("mqttServer").value = m.server || "";
    $("mqttPort").value = m.server ? m.port : "";
    $("mqttUser").value = m.username || "";
    $("mqttPass").value = "";
    $("mqttPass").placeholder = m.password ? "Saved; type to change" : "None";
    pill("mqttTls", m.tls);
    pill("mqttDiscovery", m.discovery);
    $("mqttPrefix").value = m.topicPrefix || "bamf";
    $("mqttReset").hidden = m.source !== "settings";
  }
  if (m) {
    const st = $("mqttStatus");
    const from = m.source === "file" ? " Set in <span class=\"mono\">appsettings.json</span>; saving here replaces it." : "";
    st.classList.toggle("bad", !!(m.server && !m.connected && m.error));
    st.innerHTML = !m.server ? "Off." + from
      : m.connected ? `<b>Connected</b> to ${esc(m.server)}:${m.port} · ${Number(m.published || 0).toLocaleString()} published` + (m.lastPublish ? `, last ${fmtAgo(m.lastPublish)}` : "") + "." + from
      : `<b>Not connected</b> to ${esc(m.server)}:${m.port}` + (m.error ? ": " + esc(m.error) : ", trying") + "." + from;
  }
  const r = e.remotes;
  if (r) {
    remotesList = r.list.map(x => ({ name: x.name, url: x.url, password: x.password }));
    const status = new Map((ro.remotes || []).map(s => [s.name, s]));
    const tbl = $("remotesTable");
    tbl.innerHTML = "";
    if (!remotesList.length) {
      tbl.innerHTML = `<tr><td class="rm-none">None yet.</td></tr>`;
    }
    for (const x of remotesList) {
      const s = status.get(x.name);
      const tr = document.createElement("tr");
      const state = !s || s.error === "not fetched yet" ? "not read yet" : s.ok ? `${s.hosts} devices, ${s.version || "?"}, fetched ${fmtAgo(s.fetchedUtc)}` : "unreachable" + (s.error ? ": " + s.error : "");
      tr.innerHTML = `<td><b>${esc(x.name)}</b><div class="rm-url">${esc(x.url)}</div></td>
        <td class="set-eff">${esc(state)}${x.password ? " · password saved" : ""}</td><td class="set-net-rm-cell"></td>`;
      const rm = document.createElement("button");
      rm.type = "button";
      rm.className = "set-net-rm";
      rm.textContent = "\u00d7";
      rm.title = `Stop reading ${x.name}; its devices go from this dashboard.`;
      rm.setAttribute("aria-label", `Remove ${x.name}`);
      rm.onclick = () => saveRemotes(remotesList.filter(y => y !== x), `Removed ${x.name}.`);
      tr.lastElementChild.appendChild(rm);
      tbl.appendChild(tr);
    }
    $("remotesReset").hidden = r.source !== "settings";
  }
  const h = e.hookToken;
  if (h) {
    $("hookStatus").innerHTML = h.source === "settings" ? "<b>A token is set</b>, here."
      : h.source === "file" ? "<b>A token is set</b>, in <span class=\"mono\">appsettings.json</span>. Making a new one here replaces it."
      : "<b>No token.</b> The webhooks are as open as the dashboard: with a password, they need it; without one, anyone can call them.";
    $("hookReset").hidden = h.source !== "settings";
  }
}
// A few seconds after a save, once BAMF has tried the broker or the servers.
function refreshIntegrationsSoon() {
  setTimeout(async () => {
    if (view !== "settings") return;
    try {
      const r = await fetch("/api/settings");
      if (r.ok) { const s = await r.json(); renderIntegrations(s.editable, s.readOnly, true); }
    } catch { /* the next visit shows it */ }
  }, 4000);
}
async function postSetting(url, body) {
  const r = await fetch(url, { method: "POST", headers: { "Content-Type": "application/json" }, body: body === undefined ? undefined : JSON.stringify(body) });
  const d = await r.json().catch(() => ({}));
  if (!r.ok) throw new Error(d.error || "HTTP " + r.status);
  return d;
}
// ---- Heartbeat ----
let heartbeatCache = null;
function renderHeartbeat() {
  const d = heartbeatCache;
  if (!d) return;
  const on = $("hbEnabled");
  on.classList.toggle("on", d.enabled);
  on.setAttribute("aria-pressed", d.enabled ? "true" : "false");
  $("hbMinutes").value = d.minutes;
  $("hbUrl").value = "";
  $("hbUrl").placeholder = d.configured ? `Saved: ${d.masked}` : "https://hc-ping.com/\u2026";
  const last = d.last || {};
  $("hbStatus").textContent = !d.enabled ? "Off."
    : last.ok === null || last.ok === undefined ? "On. The first visit is about to go."
    : last.ok ? `On. Last visit ${fmtAgo(last.at)}, every ${d.minutes} minute${d.minutes === 1 ? "" : "s"}.`
    : `On, but the last visit failed: ${last.error}`;
  $("hbClear").hidden = !d.configured;
}
async function loadHeartbeat() {
  try { const r = await fetch("/api/settings/heartbeat"); if (r.ok) { heartbeatCache = await r.json(); renderHeartbeat(); } } catch { /* leave it */ }
}
async function saveHeartbeat(patch) {
  const d = heartbeatCache || {};
  const body = { enabled: d.enabled, minutes: Number($("hbMinutes").value) || d.minutes, ...patch };
  if (!("url" in body) && $("hbUrl").value.trim()) body.url = $("hbUrl").value.trim();
  const out = $("hbResult");
  try {
    const r = await fetch("/api/settings/heartbeat", { method: "POST", headers: { "Content-Type": "application/json" }, body: JSON.stringify(body) });
    const j = await r.json().catch(() => ({}));
    if (!r.ok) { out.textContent = j.error || `Couldn't save: ${plainStatus(r.status)}`; out.className = "set-result err"; return false; }
    heartbeatCache = j; renderHeartbeat();
    out.textContent = ""; out.className = "set-result";
    loadConnections().then(renderServices);
    return true;
  } catch { out.textContent = "Couldn't reach BAMF."; return false; }
}
$("hbEnabled").onclick = async () => {
  const next = !(heartbeatCache && heartbeatCache.enabled);
  if (await saveHeartbeat({ enabled: next })) toast(next ? "Heartbeat on" : "Heartbeat off");
};
$("hbSave").onclick = async () => { if (await saveHeartbeat({})) toast("Heartbeat saved"); };
$("hbClear").onclick = async () => {
  if (!confirm("Forget the saved heartbeat address? The heartbeat stops.")) return;
  if (await saveHeartbeat({ url: "", enabled: false })) toast("Heartbeat address cleared");
};
$("hbTest").onclick = async () => {
  const out = $("hbResult"), b = $("hbTest");
  if ($("hbUrl").value.trim() && !(await saveHeartbeat({}))) return;
  b.disabled = true; out.textContent = "Visiting\u2026"; out.className = "set-result";
  try {
    const r = await fetch("/api/heartbeat/test", { method: "POST" });
    const j = await r.json().catch(() => ({}));
    out.textContent = !r.ok ? (j.error || plainStatus(r.status)) : j.ok ? "It answered. Check that the service shows the visit." : (j.error || "It didn't answer.");
    out.className = "set-result" + (r.ok && j.ok ? " ok" : " err");
    loadHeartbeat();
  } catch { out.textContent = "Couldn't reach BAMF."; }
  finally { b.disabled = false; }
};

$("mqttSave").onclick = async () => {
  intMsg("mqttResult", "Saving…");
  try {
    await postSetting("/api/settings/mqtt", {
      server: $("mqttServer").value.trim(),
      port: $("mqttPort").value ? Number($("mqttPort").value) : 1883,
      username: $("mqttUser").value.trim(),
      password: $("mqttPass").value === "" ? null : $("mqttPass").value,
      tls: $("mqttTls").classList.contains("on"),
      discovery: $("mqttDiscovery").classList.contains("on"),
      topicPrefix: $("mqttPrefix").value.trim() || "bamf",
    });
    await loadSettings();
    intMsg("mqttResult", "Saved.", "ok");
    refreshIntegrationsSoon();
  } catch (err) { intMsg("mqttResult", plainError(err), "err"); }
};
$("mqttReset").onclick = async () => {
  try { await postSetting("/api/settings/mqtt/reset"); await loadSettings(); intMsg("mqttResult", "Back to appsettings.json's.", "ok"); }
  catch (err) { intMsg("mqttResult", plainError(err), "err"); }
};
async function saveRemotes(list, done) {
  intMsg("remotesResult", "Saving…");
  try {
    await postSetting("/api/settings/remotes", { remotes: list.map(x => ({ name: x.name, url: x.url, password: x.newPassword ?? null })) });
    await loadSettings();
    intMsg("remotesResult", done, "ok");
    refreshIntegrationsSoon();
    return true;
  } catch (err) { intMsg("remotesResult", plainError(err), "err"); return false; }
}
$("remoteAdd").onclick = async () => {
  const name = $("remoteName").value.trim(), url = $("remoteUrl").value.trim(), pass = $("remotePass").value;
  if (!name || !url) { intMsg("remotesResult", "Give it a name and the address it opens at.", "err"); return; }
  // Adding one with a name already there replaces it, password and all.
  const list = remotesList.filter(x => x.name.toLowerCase() !== name.toLowerCase());
  list.push({ name, url, newPassword: pass });
  if (await saveRemotes(list, `Saved ${name}. Reading it now.`)) { $("remoteName").value = $("remoteUrl").value = $("remotePass").value = ""; }
};
$("remotesReset").onclick = async () => {
  try { await postSetting("/api/settings/remotes/reset"); await loadSettings(); intMsg("remotesResult", "Back to appsettings.json's.", "ok"); }
  catch (err) { intMsg("remotesResult", plainError(err), "err"); }
};
$("hookNew").onclick = async () => {
  if (settingsData?.editable?.hookToken?.source && !confirm("Make a new token? Anything using the current one stops working until it's given the new one.")) return;
  try {
    const d = await postSetting("/api/settings/hooktoken", { action: "generate" });
    $("hookToken").textContent = d.token;
    $("hookShow").hidden = false;
    await loadSettings();
    intMsg("hookResult", "Saved.", "ok");
  } catch (err) { intMsg("hookResult", plainError(err), "err"); }
};
$("hookReset").onclick = async () => {
  try { await postSetting("/api/settings/hooktoken", { action: "reset" }); $("hookShow").hidden = true; await loadSettings(); intMsg("hookResult", "Back to appsettings.json's.", "ok"); }
  catch (err) { intMsg("hookResult", plainError(err), "err"); }
};

// ---- Settings → Security → Sign-in ----
let authInfo = null;
async function loadAuth() {
  try {
    const r = await fetch("/api/auth");
    if (r.ok) authInfo = await r.json();
  } catch { }
  renderAuth();
}
function renderAuth() {
  const a = authInfo;
  if (!a) return;
  const where = s => s === "file" ? "Set in <span class=\"mono\">appsettings.json</span>. Saving one here replaces it." : "Set here.";
  $("authStatus").innerHTML = a.required
    ? "BAMF asks for a password." + (a.role === "viewer" ? " You're signed in with the view-only one." : "")
    : "<b>Anyone who can reach BAMF can open it and change things.</b> Set a main password and it will ask for one.";
  $("authCurrentRow").hidden = !a.required;
  $("authMainState").innerHTML = a.main ? where(a.main) : "Not set.";
  $("authViewerState").innerHTML = !a.main ? "Needs a main password first." : a.viewer ? where(a.viewer) : "Not set.";
  $("authViewer").disabled = $("authViewerSave").disabled = !a.main;
  $("authMainRemove").hidden = a.main !== "settings";
  $("authViewerRemove").hidden = a.viewer !== "settings";
  $("authSignOut").hidden = !a.session;
  $("authMain").placeholder = a.main ? "New password" : `At least ${a.minLength} characters`;
  $("authViewer").placeholder = a.viewer ? "New password" : `At least ${a.minLength} characters`;
}
function authMsg(text, kind) {
  const el = $("authResult");
  el.textContent = text;
  el.className = "set-result" + (kind ? " " + kind : "");
}
async function savePassword(role, remove) {
  const box = $(role === "viewer" ? "authViewer" : "authMain");
  if (!remove && !box.value) { authMsg("Type the new password first.", "err"); box.focus(); return; }
  if (remove && role === "admin" && !confirm("Remove the main password? Anyone who can reach BAMF will be able to open it and change things, and the view-only password goes too.")) return;
  authMsg("Saving…");
  try {
    const r = await fetch("/api/settings/password", {
      method: "POST",
      headers: { "Content-Type": "application/json" },
      body: JSON.stringify({ role, current: $("authCurrent").value, password: remove ? "" : box.value }),
    });
    const d = await r.json().catch(() => ({}));
    if (!r.ok) { authMsg(d.error || "Couldn't save: " + plainStatus(r.status), "err"); return; }
    box.value = "";
    $("authCurrent").value = "";
    await loadAuth();
    authMsg(remove ? "Removed." : role === "viewer" ? "View-only password saved." : "Saved. This browser is signed in with it.", "ok");
  } catch (e) {
    authMsg("Couldn't save: " + plainError(e), "err");
  }
}
$("authMainSave").onclick = () => savePassword("admin", false);
$("authMainRemove").onclick = () => savePassword("admin", true);
$("authViewerSave").onclick = () => savePassword("viewer", false);
$("authViewerRemove").onclick = () => savePassword("viewer", true);
$("authMain").onkeydown = e => { if (e.key === "Enter") savePassword("admin", false); };
$("authViewer").onkeydown = e => { if (e.key === "Enter") savePassword("viewer", false); };
$("authSignOut").onclick = async () => {
  try { await fetch("/api/signout", { method: "POST" }); } catch { }
  location.href = "/signin";
};

$("setSave").onclick = saveSettings;
// History retention sits under System, but it's saved with the scanning
// settings, so its Save is the same one.
$("setSaveSys").onclick = saveSettings;
$("setMdns").onclick = () => {
  const b = $("setMdns");
  const on = !b.classList.contains("on");
  b.classList.toggle("on", on);
  b.setAttribute("aria-pressed", on ? "true" : "false");
};
$("setReset").onclick = async () => {
  if (!confirm("Discard the settings saved here and go back to appsettings.json?")) return;
  setMsg("Resetting…");
  try {
    const r = await fetch("/api/settings/scan/reset", { method: "POST" });
    if (!r.ok) throw new Error("HTTP " + r.status);
    await loadSettings();
    setMsg("Reset — appsettings.json is authoritative again.", "ok");
  } catch (e) {
    setMsg("Reset failed: " + plainError(e), "err");
  }
};

// ---- Settings sections ----
// One section at a time, picked from the list down the side. Each has an
// address of its own, /#settings/internet and so on, so a link or the alerts
// banner can open the right one. Typing in "Find a setting" shows every
// section at once, cut down to the settings that match.
const SET_SECS = [...document.querySelectorAll("#setNav [data-sec]")].map(b => b.dataset.sec);
let setSec = SET_SECS[0];
function showSetSec(sec) {
  if (!SET_SECS.includes(sec)) sec = SET_SECS[0];
  setSec = sec;
  if ($("setFind").value) { $("setFind").value = ""; findSetting(""); }
  document.querySelectorAll(".set-sec").forEach(x => x.classList.toggle("show", x.dataset.sec === sec));
  document.querySelectorAll("#setNav [data-sec]").forEach(b => b.classList.toggle("active", b.dataset.sec === sec));
  if (sec === "appearance") renderThemeLib();
}
function findSetting(text) {
  const q = text.trim().toLowerCase();
  $("settingsWrap").classList.toggle("searching", !!q);
  let any = false;
  document.querySelectorAll(".set-sec").forEach(sec => {
    let hit = false;
    sec.querySelectorAll(".set-card").forEach(card => {
      if (!q) { card.classList.remove("set-miss"); card.querySelectorAll(".set-miss").forEach(r => r.classList.remove("set-miss")); return; }
      const title = (card.querySelector(".set-card-title")?.textContent || "").toLowerCase().includes(q);
      const rows = card.querySelectorAll(".set-row");
      let found = title;
      if (rows.length) rows.forEach(r => { const m = title || r.textContent.toLowerCase().includes(q); r.classList.toggle("set-miss", !m); found ||= m; });
      else found = card.textContent.toLowerCase().includes(q);
      card.classList.toggle("set-miss", !found);
      hit ||= found;
    });
    // The Save and Reset under the networks go with the cards above them, so
    // they show only while one of those does.
    sec.querySelectorAll(":scope > .set-actions").forEach(x => {
      let keep = false;
      for (let el = x.previousElementSibling; el; el = el.previousElementSibling)
        if (el.classList.contains("set-card") && !el.classList.contains("set-miss")) keep = true;
      x.classList.toggle("set-miss", !!q && !keep);
    });
    sec.classList.toggle("show", q ? hit : sec.dataset.sec === setSec);
    any ||= hit;
  });
  document.querySelectorAll("#setNav [data-sec]").forEach(b => b.classList.toggle("active", !q && b.dataset.sec === setSec));
  // System's Save is for history retention, the row just above it.
  $("setSaveSys").parentElement.classList.toggle("set-miss", !!q && $("setRetention").closest(".set-row").classList.contains("set-miss"));
  $("setNoMatch").hidden = !q || any;
}
document.querySelectorAll("#setNav [data-sec]").forEach(b => b.onclick = () => showView("settings/" + b.dataset.sec));
$("setFind").oninput = e => findSetting(e.target.value);
$("setFind").onkeydown = e => { if (e.key === "Escape" && e.target.value) { e.stopPropagation(); e.target.value = ""; findSetting(""); } };
showSetSec(setSec);

// ---- The clock check ----
// Is this machine's clock right? The switch, the server and allowance, and Check now.
let clockCache = null;
async function loadClock() {
  try { const r = await fetch("/api/clock"); if (r.ok) clockCache = await r.json(); } catch { /* keep what it had */ }
  renderClock();
}
function clockLine() {
  const c = clockCache;
  if (!c) return "";
  const l = c.last, off = c.enabled ? "" : "Off. ";
  if (!l) return c.enabled ? "On, not asked yet." : "Off.";
  const when = fmtAgo(l.at);
  if (l.error) return `${off}Asked ${when}: ${l.error}`;
  const gap = Math.abs(l.offsetSeconds), word = l.offsetSeconds > 0 ? "behind" : "ahead";
  const how = gap < 1 ? `${Math.round(gap * 1000)} ms` : gap < 120 ? `${gap.toFixed(1)} s` : `${Math.round(gap / 60)} min`;
  return `${off}Asked ${l.server} ${when}: this clock is ${how} ${word}${gap > c.maxSeconds ? ", more than the " + c.maxSeconds + " s you allow" : ", within the " + c.maxSeconds + " s you allow"}.`;
}
function renderClock() {
  const t = $("setClockCheck");
  if (!t || !clockCache) return;
  setToggleState(t, clockCache.enabled);
  t.title = clockCache.enabled ? "The clock is checked every six hours - click to stop" : "Click to check this machine's clock every six hours";
  $("setClockStatus").textContent = clockLine();
  $("setClockServer").placeholder = clockCache.server && !clockCache.serverSetting ? clockCache.server : "pool.ntp.org";
  if (document.activeElement !== $("setClockServer")) $("setClockServer").value = clockCache.serverSetting || "";
  if (document.activeElement !== $("setClockMax")) $("setClockMax").value = clockCache.maxSeconds;
}
$("setClockCheck").onclick = async () => {
  const next = !(clockCache && clockCache.enabled);
  $("setClockStatus").textContent = next ? "Asking…" : "";
  try {
    const r = await fetch("/api/settings/clock-check", { method: "POST", headers: { "Content-Type": "application/json" }, body: JSON.stringify({ enabled: next }) });
    if (!r.ok) throw new Error("HTTP " + r.status);
    clockCache = await r.json(); renderClock();
    toast(next ? "Clock check on" : "The clock check is off");
  } catch (e) { console.error(e); toast("Couldn't save that - see the server log"); renderClock(); }
};
$("setClockSave").onclick = async () => {
  try {
    const r = await fetch("/api/settings/clock", { method: "POST", headers: { "Content-Type": "application/json" },
      body: JSON.stringify({ server: $("setClockServer").value.trim(), maxSeconds: Math.round(Number($("setClockMax").value)) }) });
    const d = await r.json().catch(() => ({}));
    if (!r.ok) { toast(d.error || "Couldn't save that"); return; }
    clockCache = d; renderClock(); toast("Clock check settings saved");
  } catch (e) { console.error(e); toast("Couldn't save that - see the server log"); }
};
$("setClockRun").onclick = async () => {
  $("setClockStatus").textContent = "Asking…";
  try {
    const r = await fetch("/api/clock/run", { method: "POST" });
    const d = await r.json().catch(() => ({}));
    if (!r.ok) { toast(d.error || "Couldn't ask"); renderClock(); return; }
    clockCache = d; renderClock();
  } catch (e) { console.error(e); toast("Couldn't ask - see the server log"); renderClock(); }
};

// ---- The dynamic DNS hook ----
// Calls the update URL when the public address changes. The URL is never shown again once saved.
let ddnsCache = null;
async function loadDdns() {
  try { const r = await fetch("/api/ddns"); if (r.ok) ddnsCache = await r.json(); } catch { /* keep what it had */ }
  renderDdns();
}
function ddnsLine() {
  const d = ddnsCache;
  if (!d) return "";
  const l = d.last, off = d.enabled ? "" : "Off. ";
  if (!d.hasUrl) return "Off. No update URL saved.";
  if (!l) return d.enabled ? "On, not updated yet." : `Off. Saved: ${d.url}`;
  const when = fmtAgo(l.at);
  if (l.ok) return `${off}Updated ${when} to ${l.ip}${l.reply ? ` (the provider said: ${l.reply})` : ""}.`;
  return `${off}Last tried ${when}: ${l.error || "it failed"}`;
}
function renderDdns() {
  const t = $("setDdns");
  if (!t || !ddnsCache) return;
  setToggleState(t, ddnsCache.enabled);
  t.title = ddnsCache.enabled ? "The update URL is called when the address changes - click to stop" : "Click to keep a name pointing at this network";
  $("setDdnsStatus").textContent = ddnsLine();
  $("setDdnsUrl").placeholder = ddnsCache.hasUrl ? `${ddnsCache.url} (saved; type a new one to replace it)` : "https://\u2026";
  $("setDdnsForget").hidden = !ddnsCache.hasUrl;
  $("setDdnsRun").hidden = !ddnsCache.hasUrl;
}
async function postDdns(path, body, busy) {
  $("setDdnsStatus").textContent = busy;
  try {
    const r = await fetch(path, { method: "POST", headers: { "Content-Type": "application/json" }, body: body ? JSON.stringify(body) : undefined });
    const d = await r.json().catch(() => ({}));
    if (!r.ok) { toast(d.error || "Couldn't do that"); renderDdns(); return false; }
    ddnsCache = d; renderDdns(); return true;
  } catch (e) { console.error(e); toast("Couldn't do that - see the server log"); renderDdns(); return false; }
}
$("setDdns").onclick = async () => {
  const next = !(ddnsCache && ddnsCache.enabled);
  if (await postDdns("/api/settings/ddns", { enabled: next }, next ? "Updating\u2026" : "")) toast(next ? "Dynamic DNS update on" : "Dynamic DNS update off");
};
$("setDdnsSave").onclick = async () => {
  const url = $("setDdnsUrl").value.trim();
  if (!url) { toast("Type the update URL first"); return; }
  if (await postDdns("/api/settings/ddns", { url }, "Saving\u2026")) { $("setDdnsUrl").value = ""; toast("Update URL saved"); }
};
$("setDdnsRun").onclick = () => postDdns("/api/ddns/run", null, "Updating\u2026");
$("setDdnsForget").onclick = async () => {
  if (!confirm("Forget the saved update URL? The update is switched off too.")) return;
  if (await postDdns("/api/settings/ddns", { url: "" }, "")) toast("Update URL forgotten");
};

// ---- Escalating alerts nobody acknowledges ----
// The switch, how long to wait, where it goes and which alerts it watches. The Alerts card on Activity reads the same state.
let escCache = null;
const ESC_LABELS = { security: "Security", status: "Rules and checks" };
async function loadEscalation() {
  try { const r = await fetch("/api/escalation"); if (r.ok) escCache = await r.json(); } catch { /* keep what it had */ }
  renderEscalation();
  if (typeof renderAlertsCard === "function" && typeof alertsCache !== "undefined") renderAlertsCard();
}
function escDestinations() {
  const list = [];
  if (typeof webhookConfigured !== "undefined" && webhookConfigured) list.push({ id: "main", name: "Main webhook" });
  for (const d of destData()) list.push({ id: d.id, name: d.name });
  return list;
}
function renderEscalation() {
  const t = $("setEsc");
  if (!t || !escCache) return;
  setToggleState(t, escCache.enabled);
  t.title = escCache.enabled ? "Unacknowledged alerts are sent on - click to stop" : "Click to send on alerts nobody acknowledges";
  $("setEscStatus").textContent = escCache.enabled ? `On. ${escCache.waiting ? escCache.waiting + " waiting now." : "Nothing waiting."}` : "Off.";
  if (document.activeElement !== $("setEscMin")) $("setEscMin").value = escCache.minutes;
  const sel = $("setEscTo");
  if (document.activeElement !== sel) {
    sel.innerHTML = `<option value="">(choose a destination)</option>` + escDestinations().map(d => `<option value="${esc(d.id)}">${esc(d.name)}</option>`).join("");
    sel.value = escCache.to || "";
  }
  const box = $("setEscKinds");
  if (!box.contains(document.activeElement)) {
    box.innerHTML = "";
    for (const g of escCache.groups) {
      const l = document.createElement("label");
      l.innerHTML = `<input type="checkbox" value="${g}"${escCache.kinds.includes(g) ? " checked" : ""}> <span></span>`;
      l.querySelector("span").textContent = ESC_LABELS[g] || g;
      box.appendChild(l);
    }
  }
}
async function postEscalation(body, ok) {
  try {
    const r = await fetch("/api/settings/escalation", { method: "POST", headers: { "Content-Type": "application/json" }, body: JSON.stringify(body) });
    const d = await r.json().catch(() => ({}));
    if (!r.ok) { toast(d.error || "Couldn't save that"); renderEscalation(); return false; }
    escCache = d; renderEscalation();
    if (typeof renderAlertsCard === "function") renderAlertsCard();
    if (ok) toast(ok);
    return true;
  } catch (e) { console.error(e); toast("Couldn't save that - see the server log"); renderEscalation(); return false; }
}
$("setEsc").onclick = () => {
  const next = !(escCache && escCache.enabled);
  postEscalation({ enabled: next }, next ? "Escalation on" : "Escalation off");
};
$("setEscSave").onclick = () => postEscalation({
  minutes: Math.round(Number($("setEscMin").value)), to: $("setEscTo").value, kinds: [...$("setEscKinds").querySelectorAll("input:checked")].map(i => i.value),
}, "Escalation settings saved");

// The main webhook's devices: only those with a tag, never those with another.
$("mainRouteSave").onclick = async () => {
  try {
    const r = await fetch("/api/settings/webhookroute", { method: "POST", headers: { "Content-Type": "application/json" }, body: JSON.stringify({ tags: splitTags($("mainTags").value), notTags: splitTags($("mainNotTags").value) }) });
    const d = await r.json();
    if (!r.ok) throw new Error();
    settingsData.editable.webhookTags = d.tags; settingsData.editable.webhookNotTags = d.notTags;
    renderDestinations();
    toast(d.tags.length || d.notTags.length ? "The main webhook's devices saved" : "The main webhook is for every device");
  } catch { toast("Couldn't save that - see the server log"); }
};

// ---- The Pi-hole / AdGuard Home reader ----
// Off by default. The switch, where it is and the login (never shown again); its card on Activity reads the same state.
async function loadDnsFilter() {
  try { const r = await fetch("/api/dns-filter"); if (r.ok) dnsFilterCache = await r.json(); } catch { /* keep what it had */ }
  renderDnsFilter();
  if (typeof renderDnsFilterCard === "function") renderDnsFilterCard();
}
function dnsFilterName() { const p = dnsFilterCache && dnsFilterCache.provider; return p === "adguard" ? "AdGuard Home" : p === "nextdns" ? "NextDNS" : "Pi-hole"; }
function dnsFilterWhere(d) { return d.provider === "nextdns" ? `profile ${d.profile}` : d.url; }
// Which boxes belong to the filter chosen in the list: NextDNS has a profile ID and a key, no address.
function renderDnsFilterFields(d) {
  const kind = $("setDnsFilterKind").value, cloud = kind === "nextdns";
  $("setDnsFilterUrl").hidden = cloud; $("setDnsFilterProfile").hidden = !cloud;
  $("setDnsFilterUser").hidden = kind !== "adguard"; $("setDnsFilterInsecureBox").hidden = cloud;
  $("setDnsFilterSecret").placeholder = d && d.hasSecret && d.provider === kind ? "saved (type to replace)" : cloud ? "API key" : "password";
  $("setDnsFilterSecret").setAttribute("aria-label", cloud ? "NextDNS API key" : "Password or app password");
}
function renderDnsFilter() {
  const t = $("setDnsFilter"), d = dnsFilterCache;
  if (!t || !d) return;
  setToggleState(t, d.enabled);
  t.title = d.enabled ? "The filter is read every five minutes - click to stop" : "Click to read your Pi-hole, AdGuard Home or NextDNS";
  const l = d.last;
  $("setDnsFilterStatus").textContent = !d.configured ? (d.provider === "nextdns" ? "Off. No profile ID saved." : "Off. No address saved.") : l && l.error ? `${d.enabled ? "" : "Off. "}Tried ${fmtAgo(l.at)}: ${l.error}`
    : l ? `${d.enabled ? "On" : "Off"}. ${dnsFilterName()} ${d.provider === "nextdns" ? "" : "at "}${dnsFilterWhere(d)}: ${l.total.toLocaleString()} lookups in the last day, ${l.blocked.toLocaleString()} blocked, read ${fmtAgo(l.at)}.`
    : d.enabled ? "On, not read yet." : `Off. Saved: ${dnsFilterName()} ${d.provider === "nextdns" ? "" : "at "}${dnsFilterWhere(d)}.`;
  if (document.activeElement !== $("setDnsFilterKind")) $("setDnsFilterKind").value = d.provider;
  if (document.activeElement !== $("setDnsFilterUrl")) $("setDnsFilterUrl").value = d.url || "";
  if (document.activeElement !== $("setDnsFilterUser")) $("setDnsFilterUser").value = d.user || "";
  if (document.activeElement !== $("setDnsFilterProfile")) $("setDnsFilterProfile").value = d.profile || "";
  $("setDnsFilterInsecure").checked = !!d.insecure;
  renderDnsFilterFields(d);
  $("setDnsFilterRun").hidden = !d.configured; $("setDnsFilterForget").hidden = !d.configured;
  renderClientLog(d);
}
// The router's own DNS log, which says which device asked for what NextDNS blocked. Only offered with NextDNS: Pi-hole and AdGuard Home see the devices themselves.
function renderClientLog(d) {
  const show = d.provider === "nextdns", cl = d.clientLog || {};
  $("setClientLogRow").hidden = !show; $("setClientLogFieldsRow").hidden = !show;
  if (!show) return;
  setToggleState($("setClientLog"), !!cl.on);
  $("setClientLog").title = cl.on ? "The router's DNS log is read every five minutes - click to stop" : "Click to read the router's DNS log";
  const lg = d.last && d.last.log;
  // The older log files, when a folder of them is saved: how many were read, or why they can't be.
  const older = !cl.archive ? "" : cl.archiveError ? ` Older files: ${cl.archiveError}`
    : ` Older files: ${Number(cl.archiveFiles || 0).toLocaleString()} read.`;
  $("setClientLogStatus").textContent = !cl.path ? "Off. No log file saved."
    : !cl.on ? `Off. Saved: ${cl.path}.`
    : lg && lg.error ? `On, but it can't be used: ${lg.error}`
    : lg ? `On. ${lg.attributed.toLocaleString()} of the last day's blocked lookups matched to the device that asked; ${Number(cl.lines).toLocaleString()} lookups read from the log.${older}`
    : cl.error ? `On, but it can't be used: ${cl.error}` : "On, not read yet.";
  if (document.activeElement !== $("setClientLogPath")) $("setClientLogPath").value = cl.path || "";
  if (document.activeElement !== $("setClientLogArchive")) $("setClientLogArchive").value = cl.archive || "";
  if (document.activeElement !== $("setClientLogGateway")) $("setClientLogGateway").value = cl.gateway || "";
  // The names NextDNS lists, to pick the router from.
  const names = ((d.last && d.last.clients) || []).filter(c => !c.viaLog && c.name && c.name !== "Not identified").map(c => c.name);
  $("setClientLogGatewayList").innerHTML = names.map(n => `<option value="${esc(n)}"></option>`).join("");
}
async function postDnsFilter(path, body, busy, ok) {
  $("setDnsFilterStatus").textContent = busy;
  try {
    const r = await fetch(path, { method: "POST", headers: { "Content-Type": "application/json" }, body: body ? JSON.stringify(body) : undefined });
    const d = await r.json().catch(() => ({}));
    if (!r.ok) { toast(d.error || "Couldn't do that"); renderDnsFilter(); return false; }
    dnsFilterCache = d; renderDnsFilter(); if (typeof renderDnsFilterCard === "function") renderDnsFilterCard();
    if (ok) toast(ok);
    return true;
  } catch (e) { console.error(e); toast("Couldn't do that - see the server log"); renderDnsFilter(); return false; }
}
$("setDnsFilter").onclick = () => {
  const next = !(dnsFilterCache && dnsFilterCache.enabled);
  postDnsFilter("/api/settings/dns-filter", { enabled: next }, next ? "Reading\u2026" : "", next ? "Reading your DNS filter" : "The DNS filter is no longer read");
};
$("setDnsFilterKind").onchange = () => { renderDnsFilterFields(dnsFilterCache); if (dnsFilterCache) renderClientLog({ ...dnsFilterCache, provider: $("setDnsFilterKind").value }); };
$("setClientLog").onclick = () => {
  const cl = (dnsFilterCache && dnsFilterCache.clientLog) || {}, next = !cl.on;
  if (next && !cl.path) { toast("Save the path of the router's DNS log first"); return; }
  postDnsFilter("/api/settings/dns-filter", { clientLogOn: next }, next ? "Reading\u2026" : "", next ? "Reading the router's DNS log" : "The router's DNS log is no longer read");
};
$("setClientLogSave").onclick = () => {
  const path = $("setClientLogPath").value.trim();
  postDnsFilter("/api/settings/dns-filter", { clientLogPath: path, clientLogGateway: $("setClientLogGateway").value.trim(), clientLogArchive: $("setClientLogArchive").value.trim() }, "Saving\u2026", path ? "Saved" : "The router's DNS log is forgotten");
};
$("setDnsFilterSave").onclick = async () => {
  const kind = $("setDnsFilterKind").value;
  // NextDNS has a profile ID in place of an address, and its certificate is always checked.
  const body = kind === "nextdns" ? { provider: kind, profile: $("setDnsFilterProfile").value.trim() }
    : { provider: kind, url: $("setDnsFilterUrl").value.trim(), user: $("setDnsFilterUser").value.trim(), insecure: $("setDnsFilterInsecure").checked };
  if ($("setDnsFilterSecret").value !== "") body.secret = $("setDnsFilterSecret").value;
  if (kind === "nextdns" ? !body.profile : !body.url) { toast(kind === "nextdns" ? "Type your NextDNS profile ID first" : "Type the address of its web page first"); return; }
  if (await postDnsFilter("/api/settings/dns-filter", body, "Saving\u2026", "Saved")) $("setDnsFilterSecret").value = "";
};
$("setDnsFilterRun").onclick = () => postDnsFilter("/api/dns-filter/run", null, "Reading\u2026");
$("setDnsFilterForget").onclick = async () => {
  if (!confirm("Forget the address (or profile ID) and the password? Reading is switched off too.")) return;
  if (await postDnsFilter("/api/settings/dns-filter", { url: "", profile: "", secret: "", user: "", enabled: false }, "", "Forgotten")) $("setDnsFilterSecret").value = "";
};

// ---- Settings → Your network → Network gear ----
// Three features, each its own switch and all off by default: draw the Map from the gear, Wi-Fi quality, gear health.
// Networks BAMF lists devices on without scanning them (read from the gateway, or seen before): there is nothing to switch or time for
// them, but each can still be given a name.
let scannedNets = [];
// The networks to offer a name for: those the gateway lists and those devices were seen on, minus the ones being scanned. A forgotten
// device or another BAMF's network doesn't count.
function unscannedNetworks(scanned, gearNets, hostList) {
  const scanning = new Set(scanned);
  return [...new Set([...gearNets, ...hostList.filter(h => !h.remote && !h.forgotten && h.subnet).map(h => h.subnet)])].filter(n => !scanning.has(n)).sort();
}
function renderOtherNetworks(scanned) {
  if (scanned) scannedNets = scanned;
  const box = $("setNetOther");
  if (!box) return;
  const others = unscannedNetworks(scannedNets, ((gearCache && gearCache.vlans && gearCache.vlans.networks) || []).map(x => x.network), hosts);
  box.hidden = !others.length;
  const tbl = $("setNetOtherTable");
  if (tbl.dataset.sig === others.join("|") && tbl.contains(document.activeElement)) return;   // leave a box being typed in
  tbl.dataset.sig = others.join("|");
  tbl.innerHTML = "";
  for (const net of others) {
    const count = hosts.filter(h => !h.forgotten && !h.remote && onNet(h, net)).length;
    const tr = document.createElement("tr");
    const td = document.createElement("td");
    td.className = "set-net";
    td.textContent = net;
    const lab = document.createElement("input");
    lab.className = "modal-input set-net-label";
    lab.type = "text"; lab.maxLength = 40; lab.placeholder = "Name, e.g. IoT";
    lab.value = networkLabels[net] || "";
    lab.setAttribute("aria-label", `A name for ${net}`);
    lab.title = "Shown with the range on the tabs and in the list. Leave it empty for the range alone.";
    lab.onchange = () => saveNetworkLabel(net, lab);
    lab.onkeydown = e => { if (e.key === "Enter") { e.preventDefault(); lab.blur(); } };
    td.appendChild(lab);
    const tdN = document.createElement("td");
    tdN.className = "set-eff";
    tdN.textContent = `${count} device${count === 1 ? "" : "s"} · not scanned`;
    tr.append(td, tdN);
    tbl.appendChild(tr);
  }
}

let gearCache = null;
async function loadGear() {
  try { const r = await fetch("/api/gear"); if (r.ok) gearCache = await r.json(); } catch { /* keep what it had */ }
  renderOtherNetworks();
  renderGear();
}
function fmtUptime(sec) {
  if (!sec || sec < 0) return "";
  const d = Math.floor(sec / 86400), h = Math.floor(sec % 86400 / 3600), m = Math.floor(sec % 3600 / 60);
  return d ? `${d} d ${h} h` : h ? `${h} h ${m} min` : `${m} min`;
}
const gearKindName = k => k === "ap" ? "Access point" : k === "router" ? "Router" : "Switch";
function renderGear() {
  const g = gearCache;
  if (!g || !$("gearCard")) return;
  renderGearGateway();
  const f = g.features;
  setToggleState($("setGearMap"), f.map); setToggleState($("setGearWifi"), f.wifi); setToggleState($("setGearHealth"), f.health);
  const n = (x, one, many) => `${x} ${x === 1 ? one : many || one + "s"}`;
  const noSource = !g.unifi.configured && !g.snmpSwitches;
  const wait = on => on && noSource ? " No source yet: add your UniFi controller below." : "";
  $("setGearMapStatus").textContent = f.map ? `On.${g.drawn.gear || g.drawn.placements ? ` BAMF has drawn ${n(g.drawn.gear, "piece of gear", "pieces of gear")} and placed ${n(g.drawn.placements, "device")}.` : ""}${wait(true)}` : "Off.";
  const weak = g.wifi.filter(w => w.weak).length;
  $("setGearWifiStatus").textContent = f.wifi ? `On.${g.wifi.length ? ` ${n(g.wifi.length, "Wi-Fi device")}, ${weak} weak.` : ""}${g.unifi.configured ? "" : " This needs a UniFi controller: add it below."}` : "Off.";
  const attention = g.gear.filter(x => x.attention).length;
  $("setGearHealthStatus").textContent = f.health ? `On.${g.gear.length ? ` ${n(g.gear.length, "piece of gear", "pieces of gear")}, ${attention ? attention + " needing a look" : "nothing urgent"}.` : ""}${wait(true)}` : "Off.";

  const u = g.unifi;
  $("setGearUnifiNote").textContent = u.fromRouterImport ? `Using the UniFi login from Router import (${u.url}). Saving one here uses that instead.` : u.configured ? `Saved: ${u.url}.` : "Not set up.";
  for (const [id, v] of [["setGearUnifiUrl", u.fromRouterImport ? "" : u.url], ["setGearUnifiUser", u.fromRouterImport ? "" : u.user], ["setGearUnifiSite", u.fromRouterImport ? "" : u.site]])
    if (document.activeElement !== $(id)) $(id).value = v || "";
  $("setGearUnifiSecret").placeholder = u.hasSecret && !u.fromRouterImport ? "saved (type to replace)" : "password";
  $("setGearUnifiVerify").checked = !!u.verify && !u.fromRouterImport;
  $("setGearUnifiForget").hidden = !u.configured || u.fromRouterImport;
  $("setGearRun").hidden = !(f.map || f.wifi || f.health || f.vlans || f.events);

  // What each source last said.
  $("gearSources").innerHTML = g.sources.map(s => `<div class="gear-src ${esc(s.state)}"><span class="dot"></span><span><strong>${esc(s.name)}</strong> <span class="why">${esc(s.detail)}${s.at ? " · " + esc(fmtAgo(s.at)) : ""}</span></span></div>`).join("");

  // The gear itself.
  $("gearHealthBox").hidden = !f.health || !g.gear.length;
  $("gearTable").innerHTML = g.gear.length ? `<tr><th>Name</th><th>Firmware</th><th>Up for</th><th>PoE</th><th></th></tr>` + [...g.gear].sort((a, b) => b.attention - a.attention || a.name.localeCompare(b.name)).map(x => {
    const name = x.hostId ? `<a href="#" class="gear-open" data-id="${x.hostId}">${esc(x.name)}</a>` : esc(x.name);
    return `<tr><td>${name}<span class="issue">${esc(gearKindName(x.kind))}${x.model ? " · " + esc(x.model) : ""}${x.ip ? " · " + esc(x.ip) : ""}</span></td>` +
      `<td>${esc(x.version || "—")}</td><td>${esc(fmtUptime(x.uptimeSeconds) || "—")}${x.reboots ? `<span class="issue">${x.reboots} restart${x.reboots === 1 ? "" : "s"} seen</span>` : ""}</td>` +
      `<td>${x.poe != null ? `${x.poe} W${x.poeBudget ? " of " + x.poeBudget : ""}` : "—"}</td>` +
      `<td>${x.issues.map(i => `<span class="issue ${esc(i.level)}">${esc(i.text)}</span>`).join("") || '<span class="issue">All good.</span>'}</td></tr>`;
  }).join("") : "";
  $("gearTable").querySelectorAll(".gear-open").forEach(a => a.onclick = ev => { ev.preventDefault(); if (typeof jumpToHost === "function") jumpToHost(+a.dataset.id); });

  // The Wi-Fi devices, weakest first.
  $("gearWifiBox").hidden = !f.wifi || !g.wifi.length;
  $("gearWifiTable").innerHTML = g.wifi.length ? `<tr><th>Device</th><th>Signal</th><th>Connected to</th><th>Speed</th></tr>` + g.wifi.slice(0, 25).map(w =>
    `<tr><td>${esc(w.name)}</td><td class="sig ${esc(w.quality)}">${w.signal != null ? w.signal + " dBm · " + esc(w.quality) : "—"}</td>` +
    `<td>${esc(w.ap)}${w.ssid ? " · " + esc(w.ssid) : ""}${w.band ? " · " + esc(w.band) : ""}${w.channel ? " ch " + w.channel : ""}</td>` +
    `<td>${w.tx != null ? `↓${w.tx}${w.rx != null ? " ↑" + w.rx : ""} Mbps` : "—"}</td></tr>`).join("") +
    (g.wifi.length > 25 ? `<tr><td colspan="4" class="issue">…and ${g.wifi.length - 25} more, each shown on its device.</td></tr>` : "") : "";
}
async function postGear(path, body, busy, ok) {
  if (busy) $("setGearMapStatus").textContent = busy;
  try {
    const r = await fetch(path, { method: "POST", headers: { "Content-Type": "application/json" }, body: body ? JSON.stringify(body) : undefined });
    const d = await r.json().catch(() => ({}));
    if (!r.ok) { toast(d.error || "Couldn't do that"); renderGear(); return false; }
    gearCache = d; renderGear(); renderOtherNetworks(); if (typeof refresh === "function") refresh();
    if (typeof loadFirewalls === "function") loadFirewalls();      // the Firewalls card says whether Devices on other networks is on
    if (ok) toast(ok);
    return true;
  } catch (e) { console.error(e); toast("Couldn't do that - see the server log"); renderGear(); return false; }
}
$("setGearMap").onclick = () => { const on = !(gearCache && gearCache.features.map); postGear("/api/settings/gear", { map: on }, on ? "Reading\u2026" : "", on ? "Drawing the Map from your gear" : "What it drew is gone; what you recorded stays"); };
$("setGearWifi").onclick = () => { const on = !(gearCache && gearCache.features.wifi); postGear("/api/settings/gear", { wifi: on }, on ? "Reading\u2026" : "", on ? "Reading Wi-Fi quality" : "Wi-Fi readings forgotten"); };
$("setGearHealth").onclick = () => { const on = !(gearCache && gearCache.features.health); postGear("/api/settings/gear", { health: on }, on ? "Reading\u2026" : "", on ? "Watching the health of your gear" : "Gear health forgotten"); };
$("setGearUnifiSave").onclick = async () => {
  const body = { unifiUrl: $("setGearUnifiUrl").value.trim(), unifiUser: $("setGearUnifiUser").value.trim(), unifiSite: $("setGearUnifiSite").value.trim(), unifiVerify: $("setGearUnifiVerify").checked };
  if ($("setGearUnifiSecret").value !== "") body.unifiSecret = $("setGearUnifiSecret").value;
  if (!body.unifiUrl) { toast("Type the controller's address first"); return; }
  if (await postGear("/api/settings/gear", body, "Saving\u2026", "Saved")) { $("setGearUnifiSecret").value = ""; if (gearCache.features.map || gearCache.features.wifi || gearCache.features.health || gearCache.features.vlans || gearCache.features.events) postGear("/api/gear/run", null, "Reading\u2026"); }
};
$("setGearRun").onclick = () => postGear("/api/gear/run", null, "Reading\u2026", "Read");
$("setGearUnifiForget").onclick = async () => {
  if (!confirm("Forget the controller's address and password? What it drew on the Map, and its Wi-Fi and health readings, go with it. Anything you recorded yourself stays.")) return;
  if (await postGear("/api/settings/gear", { unifiUrl: "", unifiUser: "", unifiSecret: "", unifiSite: "", unifiVerify: false }, "", "Forgotten")) $("setGearUnifiSecret").value = "";
};

// ---- Settings → System → Vendor names ----
let ouiCache = null;
async function loadOui() {
  try { const r = await fetch("/api/oui"); if (r.ok) ouiCache = await r.json(); } catch { /* keep what it had */ }
  renderOui();
}
function ouiLine(o) {
  if (!o) return "";
  if (o.busy) return "Downloading\u2026";
  const failed = o.lastError ? ` The last try${o.lastAttempt ? " " + fmtAgo(o.lastAttempt) : ""} failed: ${o.lastError}` : "";
  if (o.source === "registry") return `${o.entries.toLocaleString()} vendors, fetched ${o.updatedAt ? fmtAgo(o.updatedAt) : "earlier"}.${failed}`;
  return `Only the short built-in list of ${o.entries} vendors so far. ${o.auto ? "BAMF is fetching the full list in the background and tries again if that fails." : "Automatic download is off: press Refresh now to fetch the full list."}${failed}`;
}
function renderOui() {
  if (!$("setOuiStatus")) return;
  $("setOuiStatus").textContent = ouiLine(ouiCache);
}
$("setOuiRefresh").onclick = async () => {
  const btn = $("setOuiRefresh");
  btn.disabled = true; $("setOuiStatus").textContent = "Downloading\u2026";
  try {
    const r = await fetch("/api/oui/refresh", { method: "POST" });
    const d = await r.json().catch(() => ({}));
    if (!r.ok) { toast(d.error || "Couldn't do that"); }
    else {
      ouiCache = d;
      toast(d.lastError && d.source !== "registry" ? "Couldn't download the vendor names" : d.lastError ? "Couldn't download a newer list" : `Vendor names updated: ${d.entries.toLocaleString()} vendors`);
    }
  } catch (e) { console.error(e); toast("Couldn't do that - see the server log"); }
  btn.disabled = false; renderOui();
};

// ---- Settings → Your network → Firewalls ----
let fwCache = null, fwAdding = null;
async function loadFirewalls() {
  try { const r = await fetch("/api/firewalls"); if (r.ok) fwCache = await r.json(); } catch { /* keep what it had */ }
  renderFirewalls();
}
function renderFirewalls() {
  const f = fwCache;
  if (!f || !$("firewallsCard")) return;
  // A firewall shows once it is saved, or while it is being added.
  const shown = id => { const s = f.sources.find(x => x.id === id); return !!((s && s.configured) || fwAdding === id); };
  const showFw = shown("firewalla"), showOpn = shown("opnsense"), showPf = shown("pfsense");
  const addable = f.available.filter(a => !shown(a.id));
  $("fwKind").innerHTML = addable.map(a => `<option value="${esc(a.id)}">${esc(a.name)}</option>`).join("");
  $("fwAddRow").hidden = !addable.length;
  $("fwEmpty").hidden = showFw || showOpn || showPf;
  $("fwBox").hidden = !showFw;
  $("opnBox").hidden = !showOpn;
  $("pfBox").hidden = !showPf;
  if (showFw) renderFirewalla(f, f.sources.find(s => s.id === "firewalla") || {});
  if (showOpn) renderOpnsense(f, f.sources.find(s => s.id === "opnsense") || {});
  if (showPf) renderPfsense(f, f.sources.find(s => s.id === "pfsense") || {});
}
// When a firewall was last really asked and answered: not when BAMF last looked at the answer it was holding, so a firewall that has gone
// quiet is told from one that is fine. A read older than three times its interval (and at least ten minutes) is called a problem.
function fwReadLine(src, who) {
  const every = Number(src.every) || 60;
  const when = every === 60 ? "minute" : every % 60 === 0 ? `${every / 60} minutes` : `${every} seconds`;
  if (!src.lastRead) return `Not read from ${who} yet.`;
  const stale = (Date.now() - new Date(src.lastRead)) / 1000 > Math.max(3 * every, 600);
  const alarms = src.alarms && src.alarmsLastRead ? ` Alarms last read ${fmtAgo(src.alarmsLastRead)}.` : "";
  return stale
    ? `Last good read from ${who}: ${fmtAgo(src.lastRead)}. It should be about every ${when}, so something is wrong: see the status above.${alarms}`
    : `Last read from ${who}: ${fmtAgo(src.lastRead)}, about every ${when}.${alarms}`;
}
function renderPfsense(f, src) {
  setToggleState($("pfOn"), !!src.on);
  if (document.activeElement !== $("pfUrl")) $("pfUrl").value = src.url || "";
  $("pfKey").placeholder = src.hasKey ? "saved (type to replace)" : "API key";
  $("pfVerify").checked = !!src.verify;
  $("pfNote").hidden = !src.fromRouterImport;
  $("pfNote").textContent = src.fromRouterImport ? `Using the pfSense login from Router import (${src.url}). Saving one here uses that instead.` : "";
  $("pfRemove").hidden = !!src.fromRouterImport;            // nothing is saved here to remove
  const waitingOn = src.on && !f.devicesOn;
  $("pfStatus").textContent = !src.on ? "Off." : waitingOn ? "On, but waiting: switch on Devices on other networks above." :
    src.detail ? `${src.state === "error" ? "Problem: " : "On. "}${src.detail}${src.at ? " \u00b7 " + fmtAgo(src.at) : ""}` : "On.";
  $("pfRead").textContent = !src.on || waitingOn ? "" : fwReadLine(src, "pfSense");
  $("pfOn").title = src.url && src.hasKey ? "" : "Give it the address and the API key first";
}
function renderFirewalla(f, src) {
  setToggleState($("fwOn"), !!src.on);
  if (document.activeElement !== $("fwUrl")) $("fwUrl").value = src.url || "";
  $("fwToken").placeholder = src.hasToken ? "saved (type to replace)" : "Read Only token";
  $("fwMinutes").innerHTML = f.intervals.map(m => `<option value="${m}"${m === src.minutes ? " selected" : ""}>${m}</option>`).join("");
  const waitingOn = src.on && !f.devicesOn;
  $("fwStatus").textContent = !src.on ? "Off." : waitingOn ? "On, but waiting: switch on Devices on other networks above." :
    src.detail ? `${src.state === "error" ? "Problem: " : "On. "}${src.detail}${src.at ? " · " + fmtAgo(src.at) : ""}` : "On.";
  $("fwRead").textContent = !src.on || waitingOn ? "" : fwReadLine(src, "Firewalla");
  $("fwOn").title = src.url && src.hasToken ? "" : "Give it the address and the token first";
  setToggleState($("fwTotals"), !!src.totals);
  $("fwTotalStatus").textContent = !src.totals ? "Off." : !src.on ? "On, but waiting: switch Firewalla on above." :
    src.totalDetail ? `${src.totalState === "error" ? "Problem: " : "On. "}${src.totalDetail}${src.totalAt ? " \u00b7 " + fmtAgo(src.totalAt) : ""}` : "On.";
  setToggleState($("fwTotalsHistory"), !!src.totalsHistory);
  $("fwTotalsHistory").title = src.totals ? "" : "Switch on Bandwidth totals first";
  $("fwTotalsHistoryStatus").textContent = !src.totalsHistory ? "Off." : !src.totals ? "On, but waiting: switch on Bandwidth totals above." : !src.on ? "On, but waiting: switch Firewalla on above." :
    src.totalsHistoryDays > 0 ? `On. ${src.totalsHistoryDays} day${src.totalsHistoryDays === 1 ? "" : "s"} kept so far.` : "On. Nothing kept yet: the first reading comes with the next read.";
  setToggleState($("fwNames"), !!src.names);
  $("fwNameStatus").textContent = !src.names ? "Off." : !src.on ? "On, but waiting: switch Firewalla on above." :
    src.nameDetail ? `${src.nameState === "error" ? "Problem: " : "On. "}${src.nameDetail}${src.nameAt ? " · " + fmtAgo(src.nameAt) : ""}` : "On.";
  setToggleState($("fwAlarms"), !!src.alarms);
  $("fwAlarmStatus").textContent = !src.alarms ? "Off." : !src.on ? "On, but waiting: switch Firewalla on above." : !f.alertsOn ? "On, but waiting: switch on Gateway events and tick Threats above." :
    src.alarmDetail ? `${src.alarmState === "error" ? "Problem: " : "On. "}${src.alarmDetail}${src.alarmAt ? " · " + fmtAgo(src.alarmAt) : ""}` : "On.";
  const alarmWait = !src.alarms ? "On, but waiting: switch on Security alarms above." : !src.on ? "On, but waiting: switch Firewalla on above." : "";
  setToggleState($("fwAlarmQuiet"), !!src.alarmQuiet);
  $("fwAlarmQuietStatus").textContent = !src.alarmQuiet ? "Off." : alarmWait || "On. Repeats of an alarm already told today are held back and counted.";
  setToggleState($("fwAlarmHistory"), !!src.alarmHistory);
  $("fwAlarmHistoryStatus").textContent = !src.alarmHistory ? "Off." : alarmWait ||
    (src.alarmHistoryCount ? `On. ${src.alarmHistoryCount} alarm${src.alarmHistoryCount === 1 ? "" : "s"} kept so far, for ${src.alarmHistoryDays} days.` : "On. Nothing kept yet: alarms are added as BAMF reads them.");
  renderFwCountries(f, src);
}
// ---- The country picker: the countries being watched as chips, and a search box that adds one. Adding and removing save at once, as the limits do.
let fwCtyChoices = null, fwCtyFailed = false, fwCtyWanted = null, fwCtyPending = 0, fwCtyChain = Promise.resolve(), fwCtyActive = -1, fwCtyShown = [];
const FW_CTY_MOST = 10;
// Other names people type for a country the list names another way. The server insists on GB for the United Kingdom, which people don't guess.
const FW_CTY_ALIASES = {
  uk: "GB", "great britain": "GB", britain: "GB", england: "GB", scotland: "GB", wales: "GB", usa: "US", america: "US", "united states of america": "US",
  holland: "NL", "the netherlands": "NL", "ivory coast": "CI", burma: "MM", turkiye: "TR", "czech republic": "CZ", swaziland: "SZ", uae: "AE",
  macau: "MO", "cabo verde": "CV",
};
// Lower case, without accents or punctuation, so "Côte d'Ivoire" is found by "cote" and "d ivoire".
const fwFold = s => String(s ?? "").normalize("NFD").replace(/[\u0300-\u036f]/g, "").toLowerCase().replace(/[^a-z0-9]+/g, " ").trim();
// The countries that match what was typed, best first: a code that is exactly it, then a name starting with it, a word starting with it, or holding it.
// Countries already watched are left out. At most `most`.
function fwCtyMatch(query, choices, taken, most = 8) {
  const q = fwFold(query);
  if (!q) return [];
  const gone = new Set((taken || []).map(c => String(c).toUpperCase()));
  const aliasRank = new Map();
  for (const [alias, code] of Object.entries(FW_CTY_ALIASES)) {
    if (alias === q) aliasRank.set(code, 0);
    else if (q.length >= 3 && alias.startsWith(q) && !aliasRank.has(code)) aliasRank.set(code, 2);
  }
  const ranked = [];
  for (const c of choices || []) {
    if (gone.has(c.code)) continue;
    const key = c.key ??= fwFold(c.name);
    let rank = -1;
    if (q.length === 2 && c.code.toLowerCase() === q) rank = 0;
    else if (aliasRank.has(c.code)) rank = aliasRank.get(c.code);
    else if (key.startsWith(q)) rank = 1;
    else if (key.split(" ").some(w => w.startsWith(q))) rank = 2;
    else if (q.length >= 3 && key.includes(q)) rank = 3;
    if (rank >= 0) ranked.push({ rank, c });
  }
  ranked.sort((a, b) => a.rank - b.rank || a.c.name.localeCompare(b.c.name));
  return ranked.slice(0, most).map(r => r.c);
}
// Two letters typed in full that are not in the list can still be used, as the old box allowed. Not UK and the like: those have a name.
function fwCtyCodeRow(query, choices, taken) {
  const q = String(query ?? "").trim();
  if (!/^[a-z]{2}$/i.test(q)) return null;
  const code = q.toUpperCase();
  if (FW_CTY_ALIASES[fwFold(q)] || (choices || []).some(c => c.code === code) || (taken || []).some(c => String(c).toUpperCase() === code)) return null;
  return code;
}
function fwCtyOptions(query, choices, taken) {
  const found = fwCtyMatch(query, choices, taken).map(c => ({ code: c.code, text: c.name }));
  const raw = fwCtyCodeRow(query, choices, taken);
  if (raw) found.push({ code: raw, text: `Use the code ${raw}`, raw: true });
  return found;
}
function fwCtyChipsHtml(list, labels) {
  if (!list.length) return `<span class="set-hint">No countries yet. Search below to add one.</span>`;
  return list.map(code => {
    const label = labels[code] || code;
    return `<button type="button" class="chip-btn" data-code="${esc(code)}" title="Stop watching ${esc(label)}" aria-label="Stop watching ${esc(label)}">${esc(label)} \u00d7</button>`;
  }).join("");
}
// What the chips and the box show: the saved list, or what you have just changed until its save has answered, so two quick changes can't undo each other.
function renderFwCtyPicker(src, on, list) {
  if (fwCtyPending === 0) fwCtyWanted = list.slice();
  const wanted = fwCtyWanted || list;
  const labels = { ...(src.countryLabels || {}) };
  for (const c of fwCtyChoices || []) if (wanted.includes(c.code) && !labels[c.code]) labels[c.code] = `${c.name} (${c.code})`;
  $("fwCtyChips").innerHTML = fwCtyChipsHtml(wanted, labels);
  for (const b of $("fwCtyChips").querySelectorAll("button")) b.disabled = !on;
  const full = wanted.length >= FW_CTY_MOST;
  $("fwCtyAdd").disabled = !on || full;
  $("fwCtyAdd").title = !on ? "Switch on Watch countries first" : full ? `${FW_CTY_MOST} is the most` : "";
  $("fwCtyAddNote").textContent = on && full ? `${FW_CTY_MOST} is the most: remove one to add another.`
    : fwCtyFailed ? "The country list didn't load, so type a two-letter code, like DE, and press Enter." : "";
}
function fwCtyRedraw() { const s = fwCtySource(); renderFwCtyPicker(s, !!s.countries, s.countryList || []); }
// Saves the list as it now stands, one save after another; when the last has answered, what the server holds is shown again (which undoes a change it refused).
function fwCtyCommit(next, ok) {
  fwCtyWanted = next; fwCtyPending++;
  fwCtyRedraw();
  fwCtyChain = fwCtyChain
    .then(() => postFirewalls("/api/settings/firewalls", { id: "firewalla", countryList: fwCtyWanted.slice() }, "", ok))
    .finally(() => { fwCtyPending--; if (fwCtyPending === 0) fwCtyRedraw(); });
}
async function fwCtyLoadChoices() {
  if (fwCtyChoices) return;
  try { const r = await fetch("/api/countries"); if (!r.ok) throw new Error("HTTP " + r.status); fwCtyChoices = await r.json(); }
  catch { fwCtyFailed = true; fwCtyChoices = []; fwCtyRedraw(); }
}
function fwCtyClose() { $("fwCtyOptions").hidden = true; $("fwCtyAdd").setAttribute("aria-expanded", "false"); $("fwCtyAdd").setAttribute("aria-activedescendant", ""); fwCtyActive = -1; }
function fwCtyShow() {
  const q = $("fwCtyAdd").value;
  fwCtyShown = q.trim() ? fwCtyOptions(q, fwCtyChoices, fwCtyWanted || []) : [];
  fwCtyActive = fwCtyShown.length ? 0 : -1;
  $("fwCtyOptions").innerHTML = fwCtyShown.map((o, i) =>
    `<li role="option" id="fwCtyOpt${i}" data-i="${i}" aria-selected="${i === fwCtyActive}"><span>${esc(o.text)}</span>${o.raw ? "" : `<span class="code">${esc(o.code)}</span>`}</li>`).join("");
  $("fwCtyOptions").hidden = !fwCtyShown.length;
  $("fwCtyAdd").setAttribute("aria-expanded", String(!$("fwCtyOptions").hidden));
  $("fwCtyAdd").setAttribute("aria-activedescendant", fwCtyActive >= 0 ? "fwCtyOpt0" : "");
  if (q.trim() && !fwCtyShown.length && fwCtyChoices) $("fwCtyAddNote").textContent = `No country matches "${q.trim().slice(0, 30)}".`;
  else fwCtyRedraw();
}
function fwCtyMove(step) {
  if (!fwCtyShown.length) return;
  fwCtyActive = (fwCtyActive + step + fwCtyShown.length) % fwCtyShown.length;
  fwCtyShown.forEach((_, i) => { const li = $("fwCtyOptions").querySelector ? $("fwCtyOptions").querySelector("#fwCtyOpt" + i) : null; if (li) li.setAttribute("aria-selected", String(i === fwCtyActive)); });
  $("fwCtyAdd").setAttribute("aria-activedescendant", "fwCtyOpt" + fwCtyActive);
  const act = $("fwCtyOptions").querySelector ? $("fwCtyOptions").querySelector("#fwCtyOpt" + fwCtyActive) : null;
  if (act && act.scrollIntoView) act.scrollIntoView({ block: "nearest" });
}
function fwCtyPick(i) {
  const o = fwCtyShown[i];
  if (!o) return;
  const wanted = fwCtyWanted || [];
  if (wanted.includes(o.code)) return;
  if (wanted.length >= FW_CTY_MOST) { toast(`Watch at most ${FW_CTY_MOST} countries.`); return; }
  $("fwCtyAdd").value = "";
  fwCtyClose();
  fwCtyCommit([...wanted, o.code], `${o.raw ? o.code : o.text} added`);
}
$("fwCtyAdd").onfocus = () => { fwCtyLoadChoices(); };
$("fwCtyAdd").oninput = async () => { await fwCtyLoadChoices(); fwCtyShow(); };
$("fwCtyAdd").onkeydown = e => {
  const open = !$("fwCtyOptions").hidden;
  if (e.key === "ArrowDown") { e.preventDefault(); if (open) fwCtyMove(1); else fwCtyShow(); }
  else if (e.key === "ArrowUp") { e.preventDefault(); fwCtyMove(-1); }
  else if (e.key === "Enter") { e.preventDefault(); if (fwCtyActive >= 0) fwCtyPick(fwCtyActive); }
  else if (e.key === "Escape" && open) { e.preventDefault(); e.stopPropagation(); fwCtyClose(); }
  else if (e.key === "Tab") fwCtyClose();
};
$("fwCtyAdd").onblur = () => fwCtyClose();
// Pressing an option must not take the focus off the box, or the list would close before the press counted.
$("fwCtyOptions").onmousedown = e => { e.preventDefault(); const li = e.target.closest ? e.target.closest("li") : null; if (li) fwCtyPick(+li.dataset.i); };
$("fwCtyChips").onclick = e => {
  const b = e.target.closest ? e.target.closest("button") : null;
  if (!b || b.disabled) return;
  const code = b.dataset.code;
  fwCtyCommit((fwCtyWanted || []).filter(c => c !== code), `${(b.getAttribute("aria-label") || "").replace(/^Stop watching /, "") || code} is no longer watched`);
};

// Watching countries: the switch, the list, the first-contact alert, and what is left out. Everything below the switch waits for it.
function fwCtyLabel(h) { const n = dispName(h); return (n && n !== "\u2014" ? n : h.ip) + (h.ip && n && n !== h.ip && n !== "\u2014" ? " \u00b7 " + h.ip : ""); }
function renderFwCountries(f, src) {
  const on = !!src.countries, list = src.countryList || [], left = src.countryExcludedDevices || [], leftTags = src.countryExcludedTags || [];
  setToggleState($("fwCountries"), on);
  const waiting = !src.on ? "On, but waiting: switch Firewalla on above." : !list.length ? "On, but waiting: add a country below." : "";
  $("fwCountryStatus").textContent = !on ? "Off." : waiting ||
    (src.countryDetail ? `${src.countryState === "error" ? "Problem: " : "On. "}${src.countryDetail}${src.countryAt ? " \u00b7 " + fmtAgo(src.countryAt) : ""}` : "On.");
  $("fwCountryRead").textContent = on && !waiting ? fwReadLine({ lastRead: src.countriesLastRead, every: src.countryEvery }, "Firewalla") : "";
  const why = on ? "" : "Switch on Watch countries first";
  renderFwCtyPicker(src, on, list);
  setToggleState($("fwCtyFirst"), !!src.countryFirst);
  $("fwCtyFirstStatus").textContent = !src.countryFirst ? "Off." : !on ? "On, but waiting: switch on Watch countries above." : !list.length ? "On, but waiting: add a country above." : "On.";
  renderFwCountryLimits(src, on, list, why);
  const mine = new Set(left.map(d => d.mac));
  const seen = new Set();
  const devs = (typeof hosts !== "undefined" ? hosts : []).filter(h => h.mac && !mine.has(h.mac.toUpperCase()) && !seen.has(h.mac.toUpperCase()) && seen.add(h.mac.toUpperCase()))
    .sort((a, b) => fwCtyLabel(a).localeCompare(fwCtyLabel(b)));
  $("fwCtyDevice").innerHTML = devs.length ? devs.map(h => `<option value="${esc(h.mac.toUpperCase())}">${esc(fwCtyLabel(h))}</option>`).join("") : `<option value="">No more devices</option>`;
  const tags = (src.tags || []).filter(t => !leftTags.some(x => x.toLowerCase() === t.toLowerCase()));
  $("fwCtyTag").innerHTML = tags.length ? tags.map(t => `<option value="${esc(t)}">${esc(t)}</option>`).join("") : `<option value="">${(src.tags || []).length ? "No more tags" : "No tags yet"}</option>`;
  for (const id of ["fwCtyFirst", "fwCtyDevice", "fwCtyTag"]) { $(id).disabled = !on; $(id).title = why; }
  $("fwCtyDevAdd").disabled = !on || !devs.length; $("fwCtyDevAdd").title = why;
  $("fwCtyTagAdd").disabled = !on || !tags.length; $("fwCtyTagAdd").title = why;
  $("fwCtyLeft").innerHTML = left.length || leftTags.length
    ? left.map(d => `<button type="button" class="chip-btn" data-mac="${esc(d.mac)}" title="Count this device again" aria-label="Count ${esc(d.name)} again">${esc(d.name)} \u00d7</button>`).join("") +
      leftTags.map(t => `<button type="button" class="chip-btn" data-tag="${esc(t)}" title="Count devices with this tag again" aria-label="Count devices tagged ${esc(t)} again">tag: ${esc(t)} \u00d7</button>`).join("")
    : `<span class="set-hint">Nothing is left out: every device counts.</span>`;
  for (const b of $("fwCtyLeft").querySelectorAll("button")) b.disabled = !on;
}
// A limit is kept in bytes and shown in the largest unit that makes it a whole number: 100 MB, 500 kB, 2 GB. Decimal, like every figure in BAMF.
function fwLimitSplit(bytes) {
  for (const [unit, size] of [["GB", 1e9], ["MB", 1e6], ["kB", 1e3]]) if (bytes >= size && bytes % size === 0) return { n: bytes / size, unit };
  return { n: Math.max(1, Math.round(bytes / 1e3)), unit: "kB" };
}
const fwLimitBytes = (n, unit) => n * ({ kB: 1e3, MB: 1e6, GB: 1e9 }[unit] || 1e6);
const fwLimitText = bytes => { const { n, unit } = fwLimitSplit(bytes); return `${n} ${unit}`; };
// The two upload alerts and the limits behind the first one. Like the rest of the country settings they wait for the Watch countries switch.
function renderFwCountryLimits(src, on, list, why) {
  const rules = src.countryLimits || [], global = src.countryLimitBytes || src.countryLimitDefaultBytes || 1e8, names = src.countryLabels || {};
  const waiting = !on ? "waiting: switch on Watch countries above." : !list.length ? "waiting: add a country above." : "";
  setToggleState($("fwCtyLimit"), !!src.countryLimit);
  $("fwCtyLimitStatus").textContent = !src.countryLimit ? "Off." : waiting ? "On, but " + waiting :
    `On. ${fwLimitText(global)} a day${rules.length ? ", with " + (rules.length === 1 ? "1 other limit" : rules.length + " other limits") : ""}.`;
  const total = src.countryTotalBytes || src.countryTotalDefaultBytes || 1e9;
  setToggleState($("fwCtyTotal"), !!src.countryTotal);
  $("fwCtyTotalStatus").textContent = !src.countryTotal ? "Off." : waiting ? "On, but " + waiting : `On. ${fwLimitText(total)} a day to each country.`;
  if (document.activeElement !== $("fwCtyTotalAmount") && document.activeElement !== $("fwCtyTotalUnit")) {
    const t = fwLimitSplit(total);
    $("fwCtyTotalAmount").value = t.n; $("fwCtyTotalUnit").value = t.unit;
  }
  setToggleState($("fwCtyUsual"), !!src.countryUsual);
  const quiet = src.countryUsualQuietDays || 7, tracked = src.countryTrackedDays || 0;
  $("fwCtyUsualStatus").textContent = !src.countryUsual ? "Off." : waiting ? "On, but " + waiting :
    tracked < quiet ? `On. Learning what is usual: ${tracked} of ${quiet} days so far, so no alerts yet.` : "On.";
  // The boxes show what is saved, unless you are in the middle of typing in them.
  if (document.activeElement !== $("fwCtyLimitAmount") && document.activeElement !== $("fwCtyLimitUnit")) {
    const g = fwLimitSplit(global);
    $("fwCtyLimitAmount").value = g.n; $("fwCtyLimitUnit").value = g.unit;
  }
  const ruleFor = (kind, key) => rules.find(r => r.kind === kind && r.key.toLowerCase() === key.toLowerCase());
  // Everything stays in the lists, so a limit can be changed: the ones that have a limit say what it is.
  const marked = (label, kind, key) => { const r = ruleFor(kind, key); return r ? `${label} \u00b7 limit ${fwLimitText(r.bytes)}` : label; };
  const fill = (id, html) => { const el = $(id), keep = el.value; el.innerHTML = html; if (keep && [...(el.options || [])].some(o => o.value === keep)) el.value = keep; };
  const seen = new Set();
  const devs = (typeof hosts !== "undefined" ? hosts : []).filter(h => h.mac && !seen.has(h.mac.toUpperCase()) && seen.add(h.mac.toUpperCase()))
    .sort((a, b) => fwCtyLabel(a).localeCompare(fwCtyLabel(b)));
  fill("fwCtyRuleDevice", devs.length ? devs.map(h => `<option value="${esc(h.mac.toUpperCase())}">${esc(marked(fwCtyLabel(h), "device", h.mac))}</option>`).join("") : `<option value="">No devices yet</option>`);
  const tags = src.tags || [];
  fill("fwCtyRuleTag", tags.length ? tags.map(t => `<option value="${esc(t)}">${esc(marked(t, "tag", t))}</option>`).join("") : `<option value="">No tags yet</option>`);
  fill("fwCtyRuleCountry", list.length ? list.map(c => `<option value="${esc(c)}">${esc(marked(names[c] || c, "country", c))}</option>`).join("") : `<option value="">No countries yet</option>`);
  for (const id of ["fwCtyLimit", "fwCtyUsual", "fwCtyTotal", "fwCtyTotalAmount", "fwCtyTotalUnit", "fwCtyTotalSave", "fwCtyLimitAmount", "fwCtyLimitUnit", "fwCtyLimitSave", "fwCtyRuleDevice", "fwCtyRuleTag", "fwCtyRuleAmount", "fwCtyRuleUnit", "fwCtyRuleCountry", "fwCtyRuleCountryAmount", "fwCtyRuleCountryUnit"]) { $(id).disabled = !on; $(id).title = why; }
  $("fwCtyRuleDevAdd").disabled = !on || !devs.length; $("fwCtyRuleDevAdd").title = why;
  $("fwCtyRuleTagAdd").disabled = !on || !tags.length; $("fwCtyRuleTagAdd").title = why;
  $("fwCtyRuleCountryAdd").disabled = !on || !list.length; $("fwCtyRuleCountryAdd").title = why;
  $("fwCtyRules").innerHTML = rules.length
    ? rules.map(r => {
        const text = fwLimitText(r.bytes), what = r.kind === "tag" ? "tag " + r.name : r.name, at = `data-kind="${esc(r.kind)}" data-key="${esc(r.key)}"`;
        return `<span class="chip-pair"><button type="button" class="chip-btn" data-act="edit" ${at} title="Change this limit" aria-label="Change the ${text} limit for ${esc(what)}">${r.kind === "tag" ? "tag: " : ""}${esc(r.name)} \u00b7 ${text}</button>` +
          `<button type="button" class="chip-btn" data-act="remove" ${at} title="Use the limit for every device again" aria-label="Remove the ${text} limit for ${esc(what)}">\u00d7</button></span>`;
      }).join("")
    : `<span class="set-hint">No other limits: every device has the one above.</span>`;
  for (const b of $("fwCtyRules").querySelectorAll("button")) b.disabled = !on;
}
function renderOpnsense(f, src) {
  setToggleState($("opnOn"), !!src.on);
  if (document.activeElement !== $("opnUrl")) $("opnUrl").value = src.url || "";
  $("opnKey").placeholder = src.hasKey ? "saved (type to replace)" : "API key";
  $("opnSecret").placeholder = src.hasSecret ? "saved (type to replace)" : "API secret";
  $("opnVerify").checked = !!src.verify;
  $("opnNote").hidden = !src.fromRouterImport;
  $("opnNote").textContent = src.fromRouterImport ? `Using the OPNsense login from Router import (${src.url}). Saving one here uses that instead.` : "";
  $("opnRemove").hidden = !!src.fromRouterImport;           // nothing is saved here to remove
  $("opnStatus").textContent = !src.on ? "Off." : src.detail ? `${src.state === "error" ? "Problem: " : "On. "}${src.detail}${src.at ? " · " + fmtAgo(src.at) : ""}` : "On.";
  $("opnRead").textContent = !src.on || src.state === "waiting" ? "" : fwReadLine(src, "OPNsense");
  $("opnOn").title = src.url && src.hasKey && src.hasSecret ? "" : "Give it the address, the API key and the secret first";
}
async function postFirewalls(path, body, busy, ok) {
  if (busy) $("fwStatus").textContent = busy;
  try {
    const r = await fetch(path, { method: "POST", headers: { "Content-Type": "application/json" }, body: JSON.stringify(body) });
    const d = await r.json().catch(() => ({}));
    if (!r.ok) { toast(d.error || "Couldn't do that"); renderFirewalls(); return null; }
    if (path === "/api/settings/firewalls") {
      fwCache = d; renderFirewalls();
      if (typeof loadGear === "function") loadGear();
      if (typeof loadFwTotals === "function") loadFwTotals();      // the card on Activity follows the switch
      if (typeof loadFwCountries === "function") loadFwCountries();
      if (typeof loadFwAlarms === "function") loadFwAlarms();
      if (typeof refresh === "function") refresh();
    }
    if (ok) toast(ok);
    return d;
  } catch (e) { console.error(e); toast("Couldn't do that - see the server log"); renderFirewalls(); return null; }
}
const fwHas = (id, what) => !!(fwCache && fwCache.sources.some(s => s.id === id && s[what]));
$("fwAdd").onclick = () => {
  fwAdding = $("fwKind").value; renderFirewalls();
  const first = fwAdding === "opnsense" ? "opnUrl" : fwAdding === "pfsense" ? "pfUrl" : "fwUrl";
  if ($(first)) $(first).focus();
};

// Firewalla
$("fwSave").onclick = async () => {
  const body = { id: "firewalla", minutes: +$("fwMinutes").value };
  const url = $("fwUrl").value.trim();
  if (!url) { toast("Type the address you sign in to Firewalla MSP with"); return; }
  body.url = url;
  if ($("fwToken").value !== "") body.token = $("fwToken").value;
  else if (!fwHas("firewalla", "hasToken")) { toast("Paste the Read Only token first"); return; }
  if (await postFirewalls("/api/settings/firewalls", body, "Saving\u2026", "Saved")) { $("fwToken").value = ""; fwAdding = null; renderFirewalls(); }
};
$("fwOn").onclick = () => {
  const on = !fwHas("firewalla", "on");
  postFirewalls("/api/settings/firewalls", { id: "firewalla", on }, on ? "Reading\u2026" : "", on ? "Reading Firewalla" : "Firewalla switched off");
};
$("fwTotals").onclick = () => {
  const on = !fwHas("firewalla", "totals");
  postFirewalls("/api/settings/firewalls", { id: "firewalla", totals: on }, "", on ? "Showing Firewalla's bandwidth totals on Activity" : "Bandwidth totals taken back");
};
$("fwTotalsHistory").onclick = () => {
  const on = !fwHas("firewalla", "totalsHistory");
  postFirewalls("/api/settings/firewalls", { id: "firewalla", totalsHistory: on }, "", on ? "Keeping a daily history of the totals" : "Daily history switched off");
};
$("fwNames").onclick = () => {
  const on = !fwHas("firewalla", "names");
  postFirewalls("/api/settings/firewalls", { id: "firewalla", names: on }, "", on ? "Using Firewalla's device names" : "Firewalla's names taken back");
};
$("fwAlarms").onclick = () => {
  const on = !fwHas("firewalla", "alarms");
  postFirewalls("/api/settings/firewalls", { id: "firewalla", alarms: on }, "", on ? "Reading Firewalla's alarms" : "Alarms switched off");
};
$("fwAlarmQuiet").onclick = () => {
  const on = !fwHas("firewalla", "alarmQuiet");
  postFirewalls("/api/settings/firewalls", { id: "firewalla", alarmQuiet: on }, "", on ? "Repeated alarms will be held back and counted" : "Every alarm will be told again");
};
$("fwAlarmHistory").onclick = () => {
  const on = !fwHas("firewalla", "alarmHistory");
  postFirewalls("/api/settings/firewalls", { id: "firewalla", alarmHistory: on }, "", on ? "Keeping a history of Firewalla's alarms" : "Alarm history switched off, and what it kept is gone");
};
$("fwCountries").onclick = () => {
  const on = !fwHas("firewalla", "countries");
  postFirewalls("/api/settings/firewalls", { id: "firewalla", countries: on }, "", on ? "Watching countries: add the ones to watch below" : "Country watching switched off, and what it kept is gone");
};
$("fwCtyFirst").onclick = () => {
  const on = !fwHas("firewalla", "countryFirst");
  postFirewalls("/api/settings/firewalls", { id: "firewalla", countryFirst: on }, "", on ? "You'll be alerted when a device first talks to a watched country" : "First-contact alert switched off");
};
$("fwCtyLimit").onclick = () => {
  const on = !fwHas("firewalla", "countryLimit");
  postFirewalls("/api/settings/firewalls", { id: "firewalla", countryLimit: on }, "", on ? "You'll be alerted when a device sends a watched country over its limit" : "Upload alert switched off");
};
$("fwCtyTotal").onclick = () => {
  const on = !fwHas("firewalla", "countryTotal");
  postFirewalls("/api/settings/firewalls", { id: "firewalla", countryTotal: on }, "", on ? "You'll be alerted when all devices together send a watched country over the total" : "Total alert switched off");
};
$("fwCtyUsual").onclick = () => {
  const on = !fwHas("firewalla", "countryUsual");
  postFirewalls("/api/settings/firewalls", { id: "firewalla", countryUsual: on }, "", on ? "You'll be alerted when a device sends far more than usual" : "More-than-usual alert switched off");
};
// A limit is a whole number of kB, MB or GB, from 1 kB to 100 GB; anything else is said at once, beside the box, instead of being sent.
// The total for all devices is checked the same way, up to 1000 GB (1 TB).
function fwCtyBytes(amountId, unitId, total = false) {
  const src = fwCtySource(), least = src.countryLimitLeast || 1e3, most = total ? src.countryTotalMost || 1e12 : src.countryLimitMost || 1e11;
  const raw = $(amountId).value.trim(), n = Number(raw), bytes = fwLimitBytes(n, $(unitId).value);
  if (raw === "" || !Number.isInteger(n) || n < 1 || bytes < least || bytes > most) {
    toast(`Type a whole number and choose kB, MB or GB: ${total ? "a total is from 1 kB to 1000 GB" : "a limit is from 1 kB to 100 GB"}`);
    $(amountId).focus(); return null;
  }
  return bytes;
}
const fwCtySaveLimit = () => { const bytes = fwCtyBytes("fwCtyLimitAmount", "fwCtyLimitUnit"); if (bytes) postFirewalls("/api/settings/firewalls", { id: "firewalla", countryLimitBytes: bytes }, "", "Limit saved"); };
$("fwCtyLimitSave").onclick = fwCtySaveLimit;
const fwCtySaveTotal = () => { const bytes = fwCtyBytes("fwCtyTotalAmount", "fwCtyTotalUnit", true); if (bytes) postFirewalls("/api/settings/firewalls", { id: "firewalla", countryTotalBytes: bytes }, "", "Total saved"); };
$("fwCtyTotalSave").onclick = fwCtySaveTotal;
$("fwCtyTotalAmount").onkeydown = e => { if (e.key === "Enter") { e.preventDefault(); fwCtySaveTotal(); } };
$("fwCtyLimitAmount").onkeydown = e => { if (e.key === "Enter") { e.preventDefault(); fwCtySaveLimit(); } };
// Pressing the button again for the same device, tag or country replaces its limit, so changing one is the same as setting one.
const fwCtyRuleAdd = (kind, key, amountId = "fwCtyRuleAmount", unitId = "fwCtyRuleUnit") => {
  if (!key) return;
  const bytes = fwCtyBytes(amountId, unitId); if (!bytes) return;
  const rules = (fwCtySource().countryLimits || []).filter(r => !(r.kind === kind && r.key.toLowerCase() === key.toLowerCase())).map(r => ({ kind: r.kind, key: r.key, bytes: r.bytes }));
  postFirewalls("/api/settings/firewalls", { id: "firewalla", countryLimits: [...rules, { kind, key, bytes }] }, "", "Limit saved");
};
$("fwCtyRuleDevAdd").onclick = () => fwCtyRuleAdd("device", $("fwCtyRuleDevice").value);
$("fwCtyRuleTagAdd").onclick = () => fwCtyRuleAdd("tag", $("fwCtyRuleTag").value);
$("fwCtyRuleCountryAdd").onclick = () => fwCtyRuleAdd("country", $("fwCtyRuleCountry").value, "fwCtyRuleCountryAmount", "fwCtyRuleCountryUnit");
// Pressing a limit's name puts it in the boxes above to change; the cross takes it away.
function fwCtyLoadRule(rule) {
  const { n, unit } = fwLimitSplit(rule.bytes);
  const [select, amount, unitBox, button] = rule.kind === "country" ? ["fwCtyRuleCountry", "fwCtyRuleCountryAmount", "fwCtyRuleCountryUnit", "Limit country"]
    : rule.kind === "tag" ? ["fwCtyRuleTag", "fwCtyRuleAmount", "fwCtyRuleUnit", "Limit tag"] : ["fwCtyRuleDevice", "fwCtyRuleAmount", "fwCtyRuleUnit", "Limit device"];
  $(select).value = rule.key; $(amount).value = n; $(unitBox).value = unit; $(amount).focus();
  toast(`Change the limit for ${rule.name}, then press ${button}`);
}
$("fwCtyRules").onclick = e => {
  const b = e.target.closest("button"); if (!b) return;
  const all = fwCtySource().countryLimits || [], rule = all.find(r => r.kind === b.dataset.kind && r.key === b.dataset.key);
  if (b.dataset.act === "edit") { if (rule) fwCtyLoadRule(rule); return; }
  const rules = all.filter(r => r !== rule).map(r => ({ kind: r.kind, key: r.key, bytes: r.bytes }));
  postFirewalls("/api/settings/firewalls", { id: "firewalla", countryLimits: rules }, "", "Limit removed");
};
const fwCtySource = () => (fwCache && fwCache.sources.find(s => s.id === "firewalla")) || {};
$("fwCtyDevAdd").onclick = () => {
  const mac = $("fwCtyDevice").value;
  if (mac) postFirewalls("/api/settings/firewalls", { id: "firewalla", excludeMacs: [...(fwCtySource().countryExcludedDevices || []).map(d => d.mac), mac] }, "", "Left out");
};
$("fwCtyTagAdd").onclick = () => {
  const tag = $("fwCtyTag").value;
  if (tag) postFirewalls("/api/settings/firewalls", { id: "firewalla", excludeTags: [...(fwCtySource().countryExcludedTags || []), tag] }, "", "Left out");
};
$("fwCtyLeft").onclick = e => {
  const b = e.target.closest("button"); if (!b) return;
  const s = fwCtySource();
  if (b.dataset.mac) postFirewalls("/api/settings/firewalls", { id: "firewalla", excludeMacs: (s.countryExcludedDevices || []).map(d => d.mac).filter(m => m !== b.dataset.mac) }, "", "Counted again");
  else if (b.dataset.tag) postFirewalls("/api/settings/firewalls", { id: "firewalla", excludeTags: (s.countryExcludedTags || []).filter(t => t !== b.dataset.tag) }, "", "Counted again");
};
$("fwTest").onclick = async () => {
  const body = { id: "firewalla" };
  if ($("fwUrl").value.trim()) body.url = $("fwUrl").value.trim();
  if ($("fwToken").value !== "") body.token = $("fwToken").value;
  const out = $("fwTestResult");
  $("fwTest").disabled = true; out.textContent = "Testing\u2026";
  const d = await postFirewalls("/api/firewalls/test", body, "", "");
  $("fwTest").disabled = false;
  out.textContent = d ? `Connected: ${d.boxes === 1 ? "1 box" : d.boxes + " boxes"}${d.boxNames.length ? " (" + d.boxNames.join(", ") + ")" : ""}, ${d.devices} devices listed, ${d.online} online.` : "";
};
$("fwRemove").onclick = async () => {
  if (!confirm("Remove Firewalla? BAMF forgets its address and token and stops reading it. Devices it already found stay until you take their network off the list under Devices on other networks.")) return;
  if (await postFirewalls("/api/settings/firewalls", { id: "firewalla", remove: true }, "", "Firewalla removed")) { $("fwToken").value = ""; $("fwTestResult").textContent = ""; fwAdding = null; renderFirewalls(); }
};

// pfSense
$("pfSave").onclick = async () => {
  const body = { id: "pfsense", verify: $("pfVerify").checked };
  const url = $("pfUrl").value.trim();
  if (!url) { toast("Type the firewall's address first"); return; }
  body.url = url;
  if ($("pfKey").value !== "") body.key = $("pfKey").value.trim();
  else if (!fwHas("pfsense", "hasKey")) { toast("Paste the API key first"); return; }
  if (await postFirewalls("/api/settings/firewalls", body, "", "Saved")) { $("pfKey").value = ""; fwAdding = null; renderFirewalls(); }
};
$("pfOn").onclick = () => {
  const on = !fwHas("pfsense", "on");
  postFirewalls("/api/settings/firewalls", { id: "pfsense", on }, "", on ? "Reading pfSense" : "pfSense switched off");
};
$("pfTest").onclick = async () => {
  const body = { id: "pfsense", verify: $("pfVerify").checked };
  if ($("pfUrl").value.trim()) body.url = $("pfUrl").value.trim();
  if ($("pfKey").value !== "") body.key = $("pfKey").value.trim();
  const out = $("pfTestResult");
  $("pfTest").disabled = true; out.textContent = "Testing\u2026";
  const d = await postFirewalls("/api/firewalls/test", body, "", "");
  $("pfTest").disabled = false;
  out.textContent = d ? `Connected: ${d.entries} ARP ${d.entries === 1 ? "entry" : "entries"}, ${d.devices} ${d.devices === 1 ? "device" : "devices"} BAMF can use.` : "";
};
$("pfRemove").onclick = async () => {
  if (!confirm("Remove pfSense? BAMF forgets the address and API key saved here and stops reading it. Devices it already found stay until you take their network off the list under Devices on other networks.")) return;
  if (await postFirewalls("/api/settings/firewalls", { id: "pfsense", remove: true }, "", "pfSense removed")) { $("pfKey").value = ""; $("pfTestResult").textContent = ""; fwAdding = null; renderFirewalls(); }
};

// OPNsense
$("opnSave").onclick = async () => {
  const body = { id: "opnsense", verify: $("opnVerify").checked };
  const url = $("opnUrl").value.trim();
  if (!url) { toast("Type the firewall's address first"); return; }
  body.url = url;
  if ($("opnKey").value !== "") body.key = $("opnKey").value.trim();
  else if (!fwHas("opnsense", "hasKey")) { toast("Paste the API key first"); return; }
  if ($("opnSecret").value !== "") body.secret = $("opnSecret").value.trim();
  else if (!fwHas("opnsense", "hasSecret")) { toast("Paste the API secret first"); return; }
  if (await postFirewalls("/api/settings/firewalls", body, "", "Saved")) { $("opnKey").value = ""; $("opnSecret").value = ""; fwAdding = null; renderFirewalls(); }
};
$("opnOn").onclick = () => {
  const on = !fwHas("opnsense", "on");
  postFirewalls("/api/settings/firewalls", { id: "opnsense", on }, "", on ? "Reading OPNsense" : "OPNsense switched off");
};
$("opnTest").onclick = async () => {
  const body = { id: "opnsense", verify: $("opnVerify").checked };
  if ($("opnUrl").value.trim()) body.url = $("opnUrl").value.trim();
  if ($("opnKey").value !== "") body.key = $("opnKey").value.trim();
  if ($("opnSecret").value !== "") body.secret = $("opnSecret").value.trim();
  const out = $("opnTestResult");
  $("opnTest").disabled = true; out.textContent = "Testing\u2026";
  const d = await postFirewalls("/api/firewalls/test", body, "", "");
  $("opnTest").disabled = false;
  out.textContent = d ? `Connected: ${d.hosts} ${d.hosts === 1 ? "device" : "devices"} in its ARP table${d.gateways ? `, ${d.gateways} internet ${d.gateways === 1 ? "connection" : "connections"}` : ""}.` : "";
};
$("opnRemove").onclick = async () => {
  if (!confirm("Remove OPNsense? BAMF forgets the address, API key and secret saved here and stops reading it. Devices it already found stay until you take their network off the list under Devices on other networks.")) return;
  if (await postFirewalls("/api/settings/firewalls", { id: "opnsense", remove: true }, "", "OPNsense removed")) { $("opnKey").value = ""; $("opnSecret").value = ""; $("opnTestResult").textContent = ""; fwAdding = null; renderFirewalls(); }
};

// Devices the gateway lists that BAMF has no record of: on a network BAMF scans and its scan missed them, or on one it doesn't read.
function renderGearUnseen(u, on) {
  const el = $("gearUnseen");
  if (!on || !u) { el.innerHTML = ""; return; }
  if (!u.listed) { el.innerHTML = `<div class="why">The gateway hasn't listed any devices yet.</div>`; return; }
  if (!u.total) { el.innerHTML = `<div class="why">Every device the gateway lists is one BAMF has.</div>`; return; }
  const rows = u.devices.map(d => {
    const who = d.name || d.vendor || d.mac;
    const why = d.scanned ? "BAMF scans this network and hasn't found it" : "on a network BAMF doesn't scan or read";
    return `<div class="gear-net"><span class="mono">${esc(d.ip)}</span><span>${esc(who)}</span><span class="why">${esc(d.network)} \u00b7 ${why}</span></div>`;
  }).join("");
  const more = u.total > u.shown ? `<div class="why">and ${u.total - u.shown} more.</div>` : "";
  el.innerHTML = `<div class="set-sub">Listed by the gateway, not in BAMF (${u.total})</div>${rows}${more}` +
    `<div class="why">A device that is asleep, or that ignores ARP, can be missed by a scan; one on a network above can be read by adding that network.</div>`;
}

// Networks read from the gateway, and the gateway's own events. Both off until switched on, the events kind by kind.
function renderGearGateway() {
  const g = gearCache;
  if (!g || !$("gearCard")) return;
  const f = g.features, v = g.vlans, ev = g.events;
  const n = (x, one, many) => `${x} ${x === 1 ? one : many || one + "s"}`;
  setToggleState($("setGearVlan"), f.vlans); setToggleState($("setGearEvent"), f.events);
  const devices = v.networks.reduce((a, x) => a + x.devices, 0);
  $("setGearVlanStatus").textContent = !f.vlans ? "Off." : v.networks.length ? `On. ${n(v.networks.length, "network")} read, ${n(devices, "device")}.` : "On. Add a network below to start.";
  $("gearVlanBox").hidden = !f.vlans;
  $("gearVlanList").innerHTML = v.networks.length ? v.networks.map(x => `<div class="gear-net"><span class="mono">${esc(x.network)}</span><span class="why">${n(x.devices, "device")}, ${x.online} online</span><button type="button" class="rm" data-net="${esc(x.network)}" title="Stop reading this network. Its devices are hidden, not deleted." aria-label="Stop reading ${esc(x.network)}">\u00d7</button></div>`).join("") : `<div class="why">None yet.</div>`;
  $("gearVlanList").querySelectorAll(".rm").forEach(b => b.onclick = () => postGear("/api/settings/gear", { vlanNetworks: v.networks.map(x => x.network).filter(x => x !== b.dataset.net) }, "", "Taken off the list; its devices are hidden"));
  $("gearVlanSuggest").innerHTML = v.suggestions.length ? `<span>The gateway lists devices on:</span>` + v.suggestions.map(s => `<button type="button" data-net="${esc(s.network)}" title="Read ${esc(s.network)} from the gateway">${esc(s.network)} · ${n(s.devices, "device")}</button>`).join("") : "";
  $("gearVlanSuggest").querySelectorAll("button").forEach(b => b.onclick = () => postGear("/api/settings/gear", { vlanNetworks: [...v.networks.map(x => x.network), b.dataset.net] }, "", "Reading " + b.dataset.net));

  renderGearUnseen(v.unseen, f.vlans);

  $("gearEventBox").hidden = !f.events;
  $("setGearEvWan").checked = !!ev.wan; $("setGearEvThreats").checked = !!ev.threats;
  const kinds = [ev.wan && "connection changes", ev.threats && "threats"].filter(Boolean);
  $("setGearEventStatus").textContent = !f.events ? "Off." : kinds.length ? `On, for ${kinds.join(" and ")}.` : "On, but no kind is ticked, so nothing is read or sent.";
  $("gearEventLog").innerHTML = ev.recent.length ? `<div class="set-sub">Told you recently</div>` + ev.recent.map(e => `<div class="gear-src ${e.kind === "threat" ? "error" : "waiting"}"><span class="dot"></span><span>${esc(e.title)} <span class="why">· ${esc(fmtAgo(e.at))}</span></span></div>`).join("") : "";
}
$("setGearVlan").onclick = () => { const on = !(gearCache && gearCache.features.vlans); postGear("/api/settings/gear", { vlans: on }, on ? "Reading\u2026" : "", on ? "Reading the networks you add from the gateway" : "Those networks' devices are hidden, not deleted"); };
$("setGearEvent").onclick = () => { const on = !(gearCache && gearCache.features.events); postGear("/api/settings/gear", { events: on }, on ? "Reading\u2026" : "", on ? "Tick the kinds of event you want" : "Gateway events forgotten"); };
$("setGearEvWan").onchange = () => postGear("/api/settings/gear", { eventWan: $("setGearEvWan").checked }, "", $("setGearEvWan").checked ? "Watching internet connections" : "No longer watching internet connections");
$("setGearEvThreats").onchange = () => postGear("/api/settings/gear", { eventThreats: $("setGearEvThreats").checked }, "", $("setGearEvThreats").checked ? "Watching for threats" : "No longer watching for threats");
$("setGearVlanAdd").onclick = async () => {
  const v = $("setGearVlanNet").value.trim();
  if (!v) { toast("Type a network, like 192.168.10.0/24"); return; }
  if (await postGear("/api/settings/gear", { vlanNetworks: [...gearCache.vlans.networks.map(x => x.network), v] }, "", "Added")) $("setGearVlanNet").value = "";
};
$("setGearVlanNet").onkeydown = e => { if (e.key === "Enter") $("setGearVlanAdd").click(); };

// ---- Settings → Your network → Checks on your network ----
// The cutover snapshot (a button), the segmentation rules and the DHCP pools (each off until switched on).
let cutCache = null, segCache = null, poolCache = null, segDraft = null, poolDraft = null, rangeCache = null, rangeDraft = null;
const SEG_PRESETS = [
  ["Cameras", ["camera", "cam", "doorbell", "nvr"]],
  ["TVs and streamers", ["tv", "roku", "chromecast", "firetv", "apple tv"]],
  ["Printers", ["printer", "mfc"]],
  ["Smart speakers", ["sonos", "echo", "homepod", "speaker"]],
  ["Smart home", ["iot", "thermostat", "plug", "bulb", "hue"]],
  ["Game consoles", ["xbox", "playstation", "nintendo"]],
  ["Something else (your own words)", []],
];
async function loadChecks() {
  try { const r = await fetch("/api/cutover"); if (r.ok) cutCache = await r.json(); } catch { /* keep */ }
  try { const r = await fetch("/api/segmentation"); if (r.ok) segCache = await r.json(); } catch { /* keep */ }
  try { const r = await fetch("/api/pools"); if (r.ok) poolCache = await r.json(); } catch { /* keep */ }
  try { const r = await fetch("/api/ranges"); if (r.ok) rangeCache = await r.json(); } catch { /* keep */ }
  segDraft = null; poolDraft = null; rangeDraft = null;
  renderChecks();
}
function renderChecks() {
  if (!$("checksCard")) return;
  renderCutover(); renderSeg(); renderPools(); renderRangesSettings();
}
async function postChecks(path, body, ok) {
  try {
    const r = await fetch(path, { method: "POST", headers: { "Content-Type": "application/json" }, body: body ? JSON.stringify(body) : undefined });
    const d = await r.json().catch(() => ({}));
    if (!r.ok) { toast(d.error || "Couldn't do that"); return null; }
    if (ok) toast(ok);
    return d;
  } catch (e) { console.error(e); toast("Couldn't do that - see the server log"); return null; }
}

// -- the cutover check
function cutItem(i, extra) { return `<div class="item"><b>${esc(i.name)}</b> ${esc(i.ip)}${i.network ? " · " + esc(i.network) : ""}${extra || ""}</div>`; }
function renderCutover() {
  const c = cutCache;
  if (!c) return;
  $("cutList").innerHTML = c.snapshots.length ? c.snapshots.map(s => `<div class="gear-net"><span><strong>${esc(s.name)}</strong> <span class="why">· ${esc(fmtExact(s.at))} · ${s.devices} devices, ${s.online} online</span></span><button type="button" class="toggle" data-cmp="${s.id}">Compare with now</button><button type="button" class="rm" data-del="${s.id}" title="Delete this snapshot" aria-label="Delete ${esc(s.name)}">\u00d7</button></div>`).join("") : `<div class="why">No snapshot yet.</div>`;
  $("cutList").querySelectorAll("[data-cmp]").forEach(b => b.onclick = () => compareCutover(+b.dataset.cmp));
  $("cutList").querySelectorAll("[data-del]").forEach(b => b.onclick = async () => {
    if (!confirm("Delete this snapshot?")) return;
    const r = await fetch("/api/cutover/" + b.dataset.del, { method: "DELETE" });
    if (r.ok) { $("cutResult").innerHTML = ""; loadChecks(); }
  });
}
async function compareCutover(id) {
  const box = $("cutResult");
  box.innerHTML = `<div class="why">Comparing\u2026</div>`;
  const r = await fetch(`/api/cutover/${id}/compare`);
  if (!r.ok) { box.innerHTML = ""; toast("Couldn't compare"); return; }
  const d = await r.json();
  const n = x => x.length;
  const part = (title, list, render, open) => list.length ? `<details${open ? " open" : ""}><summary>${esc(title)} (${list.length})</summary>${list.map(render).join("")}</details>` : "";
  box.innerHTML = `<div class="chk-cut"><div class="sum">${esc(d.snapshot.name)}: ${n(d.back) + n(d.moved)} of ${d.wasOnline} devices that were on are back${n(d.moved) ? ` (${n(d.moved)} at a new address)` : ""}, ${n(d.missing) + n(d.sameName)} haven't returned, ${n(d.added)} ${n(d.added) === 1 ? "is" : "are"} new.</div>` +
    part("Not back", d.missing, i => cutItem(i, i.lastSeen ? ` · last seen ${esc(fmtAgo(i.lastSeen))}` : ""), true) +
    part("Probably the same device, new hardware address", d.sameName, p => `<div class="item"><b>${esc(p.was.name)}</b> ${esc(p.was.mac)} \u2192 ${esc(p.now.mac)} · now ${esc(p.now.ip)}</div>`, true) +
    part("Back at a new address or network", d.moved, i => cutItem(i, ` · was ${esc(i.wasIp)}${i.wasNetwork && i.wasNetwork !== i.network ? " on " + esc(i.wasNetwork) : ""}`), true) +
    part("New since the snapshot", d.added, i => cutItem(i), false) +
    part("Back, unchanged", d.back, i => cutItem(i), false) +
    (d.wasOffline ? `<div class="item">${d.wasOffline} more were already off when the snapshot was taken, so aren't expected back.</div>` : "") + `</div>`;
}
$("cutTake").onclick = async () => {
  const d = await postChecks("/api/cutover", { name: $("cutName").value.trim() }, "Snapshot taken");
  if (d) { $("cutName").value = ""; cutCache = d; renderCutover(); }
};

// -- the segmentation check
function renderSeg() {
  const s = segCache;
  if (!s) return;
  setToggleState($("setSeg"), s.enabled);
  $("segBox").hidden = !s.enabled && !s.rules.length && !segDraft;
  const f = s.findings;
  $("setSegStatus").textContent = !s.enabled ? (s.rules.length ? `Off. ${s.rules.length} rule${s.rules.length === 1 ? "" : "s"} saved.` : "Off.") : !s.rules.length ? "On. Add a rule below." : f.length ? `On. ${f.length} device${f.length === 1 ? "" : "s"} break a rule.` : "On. Every device is where the rules say.";
  $("setSegAlert").checked = !!s.alert;
  const rules = segDraft || s.rules.map(r => ({ ...r, words: [...r.words] }));
  const nets = s.networks;
  $("segRules").innerHTML = rules.map((r, i) => `<div class="chk-row" data-i="${i}">
    <input class="modal-input" data-f="label" value="${esc(r.label)}" placeholder="Name, like Cameras" aria-label="Rule name">
    <input class="modal-input" data-f="words" value="${esc(r.words.join(", "))}" placeholder="words in the name, separated by commas" aria-label="Words">
    <input class="modal-input" data-f="tag" value="${esc(r.tag)}" placeholder="or a tag" size="10" aria-label="Tag">
    <select class="modal-input" data-f="where" aria-label="Belong on or never on"><option value="on"${r.where === "on" ? " selected" : ""}>belong on</option><option value="off"${r.where === "off" ? " selected" : ""}>never on</option></select>
    <select class="modal-input" data-f="network" aria-label="Network">${[...new Set([...(r.network ? [r.network] : []), ...nets])].map(n => `<option${n === r.network ? " selected" : ""}>${esc(n)}</option>`).join("")}</select>
    <button type="button" class="rm" data-rm="${i}" title="Remove this rule" aria-label="Remove ${esc(r.label)}">\u00d7</button></div>`).join("");
  $("segRules").querySelectorAll("[data-rm]").forEach(b => b.onclick = () => { segDraft = readSegRules(); segDraft.splice(+b.dataset.rm, 1); renderSeg(); });
  $("segPreset").innerHTML = SEG_PRESETS.map(([name], i) => `<option value="${i}">${esc(name)}</option>`).join("");
  $("segFindings").innerHTML = s.enabled && f.length ? `<div class="set-sub">Devices that break a rule</div>` + f.map(x => `<div class="chk-find" data-host="${x.hostId}" title="Show this device"><span><strong>${esc(x.name)}</strong> ${esc(x.ip)}</span><span class="why">on ${esc(x.network)}; ${esc(x.rule)} ${x.where === "on" ? "belong on " + esc(x.expected) : "should never be there"} (${esc(x.why)})</span></div>`).join("") : "";
  $("segFindings").querySelectorAll("[data-host]").forEach(r => r.onclick = () => jumpToHost(+r.dataset.host));
}
function readSegRules() {
  return [...$("segRules").querySelectorAll(".chk-row")].map((row, i) => {
    const v = f => row.querySelector(`[data-f=${f}]`).value;
    const old = (segDraft || (segCache && segCache.rules) || [])[i];
    return { id: old ? old.id : "", label: v("label").trim(), words: v("words").split(",").map(w => w.trim()).filter(Boolean), tag: v("tag").trim(), type: old ? old.type || "" : "", where: v("where"), network: v("network") };
  });
}
$("setSeg").onclick = async () => {
  const on = !(segCache && segCache.enabled);
  const d = await postChecks("/api/settings/segmentation", { enabled: on }, on ? "Checking where devices are" : "The segmentation check is off");
  if (d) { segCache = d; renderSeg(); }
};
$("setSegAlert").onchange = async () => { const d = await postChecks("/api/settings/segmentation", { alert: $("setSegAlert").checked }, $("setSegAlert").checked ? "You'll hear about a device that newly breaks a rule" : "No alerts for rules"); if (d) { segCache = d; renderSeg(); } };
$("segAdd").onclick = () => {
  segDraft = readSegRules();
  const [name, words] = SEG_PRESETS[+$("segPreset").value];
  segDraft.push({ id: "", label: words.length ? name : "", words: [...words], tag: "", type: "", where: "on", network: (segCache.networks[0] || "") });
  renderSeg();
};
$("segSave").onclick = async () => {
  const d = await postChecks("/api/settings/segmentation", { rules: readSegRules() }, "Rules saved");
  if (d) { segCache = d; segDraft = null; renderSeg(); }
};

// -- address pool pressure
function renderPools() {
  const p = poolCache;
  if (!p) return;
  setToggleState($("setPool"), p.enabled);
  $("poolBox").hidden = !p.enabled && !p.manual.length;
  const hot = p.pools.filter(x => x.percent >= p.percent).length;
  $("setPoolStatus").textContent = !p.enabled ? "Off." : !p.pools.length ? (p.controller.error ? `On. The controller said: ${p.controller.error}` : "On. No pool yet: connect a UniFi controller above, or add one below.") : hot ? `On. ${hot} pool${hot === 1 ? " is" : "s are"} over ${p.percent}%.` : `On. ${p.pools.length} pool${p.pools.length === 1 ? "" : "s"}, none over ${p.percent}%.`;
  $("setPoolAlert").checked = !!p.alert;
  if (document.activeElement !== $("setPoolPercent")) $("setPoolPercent").value = p.percent;
  $("poolUsage").innerHTML = p.pools.map(x => `<div class="chk-pool"><strong>${esc(x.name || x.network)}</strong> <span class="why">${esc(x.network)} · ${esc(x.start)} to ${esc(x.end)} · from ${x.source === "unifi" ? "your UniFi controller" : x.source === "range" ? "your address ranges" : "you"}</span><div class="chk-bar ${x.percent >= 95 ? "full" : x.percent >= p.percent ? "warn" : ""}"><i style="width:${Math.min(100, x.percent)}%"></i></div><span class="why">${x.used} of ${x.size} addresses held · ${x.percent}%</span></div>`).join("");
  const nets = (segCache && segCache.networks) || [];
  const rows = poolDraft || p.manual.map(m => ({ ...m }));
  $("poolManual").innerHTML = rows.length ? rows.map((r, i) => `<div class="chk-row" data-i="${i}">
    <input class="modal-input" data-f="name" value="${esc(r.name)}" placeholder="Name" size="10" aria-label="Pool name">
    <select class="modal-input" data-f="network" aria-label="Network">${[...new Set([...(r.network ? [r.network] : []), ...nets])].map(n => `<option${n === r.network ? " selected" : ""}>${esc(n)}</option>`).join("")}</select>
    <input class="modal-input" data-f="start" value="${esc(r.start)}" placeholder="first address" size="14" aria-label="First address handed out">
    <input class="modal-input" data-f="end" value="${esc(r.end)}" placeholder="last address" size="14" aria-label="Last address handed out">
    <button type="button" class="rm" data-rm="${i}" title="Remove this pool" aria-label="Remove pool">\u00d7</button></div>`).join("") : `<div class="why">None. A UniFi controller's ranges are read by themselves.</div>`;
  $("poolManual").querySelectorAll("[data-rm]").forEach(b => b.onclick = () => { poolDraft = readPools(); poolDraft.splice(+b.dataset.rm, 1); renderPools(); });
}
function readPools() {
  return [...$("poolManual").querySelectorAll(".chk-row")].map(row => { const v = f => row.querySelector(`[data-f=${f}]`).value.trim(); return { name: v("name"), network: v("network"), start: v("start"), end: v("end") }; });
}
async function postPools(body, ok) {
  const d = await postChecks("/api/settings/pools", body, ok);
  if (d) { poolCache = d; poolDraft = null; renderPools(); }
  return d;
}
$("setPool").onclick = () => postPools({ enabled: !(poolCache && poolCache.enabled) }, poolCache && poolCache.enabled ? "Address pools are no longer watched" : "Watching address pools");
$("setPoolAlert").onchange = () => postPools({ alert: $("setPoolAlert").checked }, $("setPoolAlert").checked ? "You'll hear when a pool is nearly full" : "No alerts for pools");
$("setPoolPercent").onchange = () => postPools({ percent: +$("setPoolPercent").value }, "Saved");
$("poolAdd").onclick = () => { poolDraft = readPools(); poolDraft.push({ name: "", network: (segCache && segCache.networks[0]) || "", start: "", end: "" }); renderPools(); };
$("poolSave").onclick = () => postPools({ pools: readPools() }, "Pools saved");

// -- address ranges
function renderRangesSettings() {
  const d = rangeCache;
  if (!d) return;
  setToggleState($("setRanges"), d.enabled);
  $("rangesBox").hidden = !d.enabled && !d.stored.length;
  const own = d.ranges.filter(r => !r.derived).length;
  $("setRangesStatus").textContent = !d.enabled ? (d.stored.length ? `Off. ${d.stored.length} range${d.stored.length === 1 ? " is" : "s are"} kept.` : "Off.")
    : !d.ranges.length ? "On. No range yet: add one below." : `On. ${own} range${own === 1 ? "" : "s"} of yours${d.ranges.length > own ? `, and ${d.ranges.length - own} DHCP pool${d.ranges.length - own === 1 ? "" : "s"} taken from the address pool check` : ""}.`;
  $("setRangesCheck").checked = !!d.check;
  $("setRangesAlert").checked = !!d.alert;
  $("setRangesAlert").disabled = !d.check;
  $("rangesUsage").innerHTML = d.enabled ? d.ranges.map((r, i) => `<div class="chk-pool"><strong>${esc(r.name)}</strong> <span class="why">${esc(RANGE_KIND[r.kind] || r.kind)} · ${esc(r.network)} · ${esc(r.start)} to ${esc(r.end)}${r.derived ? ` · from ${r.source === "unifi" ? "your UniFi controller" : "the address pool check"}` : ""}</span>${r.derived ? ` <button type="button" class="toggle" data-keep="${i}" title="Make it one of your own ranges, so you can rename or change it">Keep as my range</button>` : ""}
    <div class="chk-bar ${r.percent >= 95 && r.kind === "dhcp" ? "full" : ""}"><i style="width:${Math.min(100, r.percent)}%"></i></div><span class="why">${r.used} of ${r.size} in use (${r.online} online)${r.nextFree ? ` · next free address ${esc(r.nextFree)}` : ""}</span></div>`).join("") : "";
  $("rangesUsage").querySelectorAll("[data-keep]").forEach(b => b.onclick = () => {
    const r = d.ranges[+b.dataset.keep];
    rangeDraft = readRanges(); rangeDraft.push({ id: "", name: r.name, network: r.network, start: r.start, end: r.end, kind: r.kind });
    renderRangesSettings();
    $("rangesSave").focus();
  });
  const nets = d.networks || [];
  const rows = rangeDraft || d.stored.map(m => ({ ...m }));
  $("rangesEdit").innerHTML = rows.length ? rows.map((r, i) => `<div class="chk-row" data-i="${i}" data-id="${esc(r.id || "")}">
    <input class="modal-input" data-f="name" value="${esc(r.name)}" placeholder="Name" size="14" aria-label="Range name">
    <select class="modal-input" data-f="network" aria-label="Network">${[...new Set([...(r.network ? [r.network] : []), ...nets])].map(n => `<option${n === r.network ? " selected" : ""}>${esc(n)}</option>`).join("")}</select>
    <select class="modal-input" data-f="kind" aria-label="What the range is">${d.kinds.map(k => `<option value="${esc(k.id)}"${k.id === r.kind ? " selected" : ""}>${esc(k.label)}</option>`).join("")}</select>
    <input class="modal-input" data-f="start" value="${esc(r.start)}" placeholder="first, e.g. 10" size="13" aria-label="First address">
    <input class="modal-input" data-f="end" value="${esc(r.end)}" placeholder="last, e.g. 200" size="13" aria-label="Last address">
    <button type="button" class="rm" data-rm="${i}" title="Remove this range" aria-label="Remove range">×</button></div>`).join("") : `<div class="why">None yet.</div>`;
  $("rangesEdit").querySelectorAll("[data-rm]").forEach(b => b.onclick = () => { rangeDraft = readRanges(); rangeDraft.splice(+b.dataset.rm, 1); renderRangesSettings(); });
  const f = d.findings || [];
  $("rangesFindings").innerHTML = d.enabled && d.check && f.length ? `<div class="set-sub">Devices that aren't where their range says</div>` + f.map(x => `<div class="chk-find" data-host="${x.hostId}" title="Show this device"><span><strong>${esc(x.name)}</strong> ${esc(x.ip)}</span><span class="why">${esc(x.why)}</span></div>`).join("")
    : d.enabled && d.check ? `<div class="why">Every device is where its range says.</div>` : "";
  $("rangesFindings").querySelectorAll("[data-host]").forEach(r => r.onclick = () => jumpToHost(+r.dataset.host));
}
function readRanges() {
  return [...$("rangesEdit").querySelectorAll(".chk-row")].map(row => { const v = f => row.querySelector(`[data-f=${f}]`).value.trim(); return { id: row.dataset.id || "", name: v("name"), network: v("network"), kind: v("kind"), start: v("start"), end: v("end") }; });
}
async function postRanges(body, ok) {
  const d = await postChecks("/api/settings/ranges", body, ok);
  if (d) { rangeCache = d; rangeDraft = null; renderRangesSettings(); try { const r = await fetch("/api/pools"); if (r.ok) { poolCache = await r.json(); renderPools(); } } catch { /* keep */ } await refresh(); rangesData = null; loadRanges(true); }
  return d;
}
$("setRanges").onclick = () => postRanges({ enabled: !(rangeCache && rangeCache.enabled) }, rangeCache && rangeCache.enabled ? "Address ranges are off. What you made is kept" : "Address ranges are on");
$("setRangesCheck").onchange = () => postRanges({ check: $("setRangesCheck").checked }, $("setRangesCheck").checked ? "Checking devices against their range" : "No longer checking devices against their range");
$("setRangesAlert").onchange = () => postRanges({ alert: $("setRangesAlert").checked }, $("setRangesAlert").checked ? "You'll hear when a device turns up out of place" : "No alerts for ranges");
$("rangesAdd").onclick = () => { rangeDraft = readRanges(); rangeDraft.push({ id: "", name: "", network: (rangeCache && rangeCache.networks[0]) || "", kind: "static", start: "", end: "" }); renderRangesSettings(); };
$("rangesSave").onclick = () => postRanges({ ranges: readRanges() }, "Ranges saved");
