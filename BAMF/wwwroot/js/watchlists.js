// Destination watchlists: names you want to hear about, checked against your router's DNS log and (for connections) the ssl.log beside it. The card on
// Activity lists the lists with what each caught and has the editor and the recent catches; Settings → Alerts has the switch. A LOOKUP is the device asking
// for the name; a CONNECTION is a secure handshake that finished. A lookup is not a connection, and each catch in the history says which it was.
let wlCache = null;
let wlEditing = null;                       // null, "new", or the id of the list being edited
let wlSome = new Set(), wlExcept = new Set();

function wlWhen(iso) {
  const d = new Date(iso);
  if (isNaN(d)) return "";
  const today = new Date().toDateString() === d.toDateString();
  return today ? d.toLocaleTimeString([], { hour: "numeric", minute: "2-digit" })
    : d.toLocaleDateString([], { month: "short", day: "numeric" }) + ", " + d.toLocaleTimeString([], { hour: "numeric", minute: "2-digit" });
}
function wlHours(n) { return n === 1 ? "hour" : "hours"; }
function wlCount(n, one, many) { return `${n} ${n === 1 ? one : many}`; }

async function loadWatchlists() {
  try {
    const r = await fetch("/api/watchlists");
    if (!r.ok) return;
    wlCache = await r.json();
    renderWatchlists();
    renderWatchlistSetting();
  } catch { /* keep the last */ }
}

function renderWatchlistSetting() {
  const d = wlCache, t = $("setWatchlists");
  if (!d || !t) return;
  setToggleState(t, d.enabled);
  const active = d.lists.filter(l => l.on).length;
  $("watchlistStatus").textContent = !d.enabled ? "Off."
    : !d.lists.length ? "On. No lists yet: add one on the Activity tab."
    : `On, ${wlCount(active, "list is", "lists are")} watching.`;
}

function wlLogProblem(d) {
  if (!d.enabled || !d.lists.some(l => l.on)) return "";
  if (!d.log.set) return "BAMF doesn't know where your router's DNS log is yet, so nothing is being watched. Set it under Settings → Scanning, in The router's DNS log: the path of dns.log as BAMF sees it, such as /dns-log/dns.log.";
  const wantsConnections = d.lists.some(l => l.on && l.alert !== "lookups");
  return [d.log.error, wantsConnections ? d.log.connectionsError : ""].filter(Boolean).join(" ");
}

// How old each log's newest line is, so a log the router has stopped writing shows. An hour without one lookup or connection doesn't happen on a
// working network. A log with a problem is left to the warning above.
const wlQuietAfter = 3600 * 1000;
function wlLogTimes(d, now) {
  const on = d.lists.filter(l => l.on);
  if (!d.enabled || !on.length || !d.log.set) return [];
  const part = (name, at) => at
    ? { text: `${name} ${fmtAgo(at)}`, quiet: now - new Date(at) > wlQuietAfter }
    : { text: `${name}: no entry read yet`, quiet: false };
  const out = [];
  if (!d.log.error) out.push(part("DNS log", d.log.newestDns));
  if (on.some(l => l.alert === "connections" || l.alert === "both") && !d.log.connectionsError) out.push(part("SSL log", d.log.newestSsl));
  return out;
}
function renderWatchlistTimes() {
  const box = $("wlTimes"), parts = wlLogTimes(wlCache, Date.now());
  box.hidden = !parts.length;
  box.innerHTML = parts.length
    ? "Newest entry: " + parts.map(p => p.quiet ? `<span class="wl-quiet">${esc(p.text)} (nothing new for over an hour: check the router is still logging)</span>` : `<span>${esc(p.text)}</span>`).join(" · ")
    : "";
}

// What a list tells you about, and what each row in the history was. Always words: colour never carries it alone.
const wlAlertText = { lookups: "tells you about lookups", connections: "tells you about connections", both: "tells you about lookups and connections" };
const wlKindText = {
  lookup: "Looked up", connected: "Connected", incomplete: "Didn't complete", sinkholed: "Answer blocked",
};
function wlHitWhat(h) {
  const dom = `<span class="wl-dom">${esc(h.domain)}</span>`, who = `<b>${esc(h.device)}</b>`;
  if (h.kind === "connected") return `${who} connected to ${dom}`;
  if (h.kind === "incomplete") return `${who} started a connection to ${dom}, but it didn't complete`;
  if (h.kind === "sinkholed") return `${who} looked up ${dom}, and the filter answered 0.0.0.0`;
  return `${who} looked up ${dom}`;
}
// Where a connection went. Lookups have none, and neither do connections caught before BAMF recorded it.
function wlHitTo(h) {
  return [h.destIp ? `To ${h.destIp}` : "", h.destPort ? `port ${h.destPort}` : "", h.tls || ""].filter(Boolean).join(" · ");
}
function wlHitNote(h) {
  if (h.alerted) return "";
  return h.kind === "lookup" || h.kind === "connected" ? " · no alert (snoozed)" : " · history only";
}

function renderWatchlists() {
  const d = wlCache;
  if (!d || !$("wlBody")) return;
  const lists = d.lists || [];
  $("wlSub").textContent = !d.enabled ? "Off. Settings → Alerts switches it on; lists you add now start working then."
    : !lists.length ? "Hear about it when a device looks up a name you picked. Add a list to start."
    : `${wlCount(lists.length, "list", "lists")}, ${lists.filter(l => l.on).length} on. Checked against your router's logs about every 30 seconds.`;
  const problem = wlLogProblem(d) + (d.enabled && d.log.archiveError ? " " + d.log.archiveError : "");
  $("wlWarn").hidden = !problem.trim();
  $("wlWarn").textContent = problem.trim();
  $("wlNote").textContent = "A lookup means the device asked for the name, not that it connected. A connection means a secure handshake finished. Quiet hours apply.";
  $("wlAddBtn").style.display = lists.length >= d.max ? "none" : "";
  renderWatchlistTimes();
  const body = $("wlBody");
  body.innerHTML = "";
  if (!lists.length) {
    const e = document.createElement("div");
    e.className = "svw-line wl-empty";
    e.textContent = "No lists yet. A list is a few domain names, such as the hosts a gadget calls home to, and which devices to listen for them on.";
    body.appendChild(e);
  }
  for (const l of lists) {
    const shown = l.patterns.slice(0, 3).join(", ") + (l.patterns.length > 3 ? ` and ${l.patterns.length - 3} more` : "");
    const who = l.scope === "some" ? wlCount(l.devices.length, "device", "devices") : "All devices";
    const except = l.except.length ? ` · not ${wlCount(l.except.length, "device", "devices")}` : "";
    const caught = !l.on ? "Off" : l.lastHit ? `Last caught ${wlWhen(l.lastHit)}` : "Nothing caught yet";
    const el = document.createElement("div");
    el.className = "svw-row wl-row";
    el.innerHTML = `<div class="svw-head"><span class="wan-dot ${l.on ? "up" : ""}" role="img" aria-label="${l.on ? "On" : "Off"}"></span><span class="svw-name">${esc(l.name)}</span>` +
      `<span class="svw-stat" title="Catches in the last 7 days">${l.hits7d} in 7 days</span></div>` +
      `<div class="svw-line">${esc(shown)}</div>` +
      `<div class="svw-line">${esc(who)}${esc(except)} · ${esc(wlAlertText[l.alert] || wlAlertText.lookups)} · again after ${l.cooldownHours} ${wlHours(l.cooldownHours)} · ${esc(caught)}</div>` +
      `<div class="wl-actions"><button type="button" class="toggle wl-edit" aria-label="Edit ${esc(l.name)}">Edit</button>` +
      `<button type="button" class="toggle wl-del" aria-label="Delete ${esc(l.name)}">Delete</button></div>`;
    el.querySelector(".wl-edit").onclick = () => wlOpen(l.id);
    el.querySelector(".wl-del").onclick = async () => {
      if (!confirm(`Delete the list "${l.name}"? Its history goes too.`)) return;
      try {
        const res = await fetch(`/api/watchlists/${encodeURIComponent(l.id)}`, { method: "DELETE" });
        if (!res.ok) throw new Error("HTTP " + res.status);
        toast("Deleted " + l.name);
        if (wlEditing === l.id) wlClose();
        loadWatchlists();
      } catch (e) { toast(plainError(e)); }
    };
    body.appendChild(el);
  }
  renderWatchlistHits();
  renderWatchlistEditor();
}

function renderWatchlistHits() {
  const d = wlCache, box = $("wlHits");
  const hits = d.recent || [];
  $("wlHistSum").textContent = hits.length ? `Recent catches (${hits.length}${hits.length >= 50 ? "+" : ""})` : "Recent catches";
  box.innerHTML = "";
  $("wlExport").hidden = !hits.length;
  if (!hits.length) {
    const e = document.createElement("div");
    e.className = "svw-line wl-empty";
    e.textContent = "Nothing caught yet. Each time a device looks up or connects to a name on one of your lists, it shows here for 90 days.";
    box.appendChild(e);
    return;
  }
  for (const h of hits) {
    const e = document.createElement("div");
    e.className = "wl-hit";
    const to = wlHitTo(h);
    e.innerHTML = `<span class="wl-when">${esc(wlWhen(h.at))} · <span class="wl-kind">${esc(wlKindText[h.kind] || wlKindText.lookup)}</span></span>` +
      `<span class="wl-what">${wlHitWhat(h)}</span>` +
      (to ? `<span class="wl-to">${esc(to)}</span>` : "") +
      `<span class="wl-list">${esc(h.list)}${wlHitNote(h)}</span>`;
    box.appendChild(e);
  }
}

// ---- the editor ----
function wlDevRows(box, filterEl, selected, devices) {
  const known = new Set(devices.map(x => x.mac));
  const rows = devices.concat([...selected].filter(m => !known.has(m)).map(m => ({ mac: m, name: "Unknown device", ip: m })));
  const q = filterEl.value.trim().toLowerCase();
  box.innerHTML = "";
  let shown = 0;
  for (const x of rows) {
    if (q && !`${x.name} ${x.ip} ${x.mac}`.toLowerCase().includes(q)) continue;
    shown++;
    const lab = document.createElement("label");
    lab.className = "wl-dev";
    lab.innerHTML = `<input type="checkbox" value="${esc(x.mac)}"${selected.has(x.mac) ? " checked" : ""}> <span class="wl-dev-name">${esc(x.name)}</span>${x.name === x.ip ? "" : ` <span class="wl-dev-ip">${esc(x.ip)}</span>`}`;
    lab.querySelector("input").onchange = ev => { if (ev.target.checked) selected.add(x.mac); else selected.delete(x.mac); wlSyncCounts(); };
    box.appendChild(lab);
  }
  if (!shown) {
    const e = document.createElement("div");
    e.className = "svw-line wl-empty";
    e.textContent = rows.length ? "No device matches that." : "BAMF hasn't found any devices yet.";
    box.appendChild(e);
  }
}
function wlSyncCounts() {
  $("wlExceptSum").textContent = wlExcept.size ? `Leave some devices out (${wlExcept.size} left out)` : "Leave some devices out";
}
function wlScope() { return document.querySelector('input[name="wlScope"]:checked').value; }
function wlRenderDevs() {
  const devices = (wlCache && wlCache.devices) || [];
  $("wlSomeWrap").hidden = wlScope() !== "some";
  wlDevRows($("wlSomeList"), $("wlSomeFilter"), wlSome, devices);
  wlDevRows($("wlExceptList"), $("wlExceptFilter"), wlExcept, devices);
  wlSyncCounts();
}
function renderWatchlistEditor() {
  $("wlEdit").hidden = wlEditing === null;
  if (wlEditing !== null) wlRenderDevs();
}
function wlSay(text, cls) { const r = $("wlResult"); r.textContent = text; r.className = "svw-result" + (cls ? " " + cls : ""); }

function wlOpen(id) {
  const d = wlCache;
  if (!d) return;
  const l = id === "new" ? null : d.lists.find(x => x.id === id);
  wlEditing = l ? l.id : "new";
  $("wlEditTitle").textContent = l ? `Edit ${l.name}` : "Add a list";
  $("wlName").value = l ? l.name : "";
  $("wlPatterns").value = l ? l.patterns.join("\n") : "";
  document.querySelector(`input[name="wlScope"][value="${l ? l.scope : "all"}"]`).checked = true;
  wlSome = new Set(l ? l.devices : []);
  wlExcept = new Set(l ? l.except : []);
  $("wlSomeFilter").value = ""; $("wlExceptFilter").value = "";
  $("wlExceptWrap").open = wlExcept.size > 0;
  $("wlAlert").value = l ? l.alert || "lookups" : "lookups";
  $("wlCooldown").value = l ? l.cooldownHours : d.defaultCooldownHours;
  $("wlOn").checked = l ? l.on : true;
  wlSay("");
  renderWatchlistEditor();
  $("wlName").focus();
  $("wlEdit").scrollIntoView({ block: "nearest" });
}
function wlClose() { wlEditing = null; wlSay(""); renderWatchlistEditor(); }

$("wlAddBtn").onclick = () => { if (wlEditing === "new") wlClose(); else wlOpen("new"); };
$("wlCancel").onclick = wlClose;
for (const r of document.querySelectorAll('input[name="wlScope"]')) r.onchange = wlRenderDevs;
$("wlSomeFilter").oninput = wlRenderDevs;
$("wlExceptFilter").oninput = wlRenderDevs;

$("wlSave").onclick = async () => {
  const body = {
    name: $("wlName").value.trim(), patterns: $("wlPatterns").value, scope: wlScope(), on: $("wlOn").checked,
    devices: [...wlSome], except: [...wlExcept], alert: $("wlAlert").value, cooldownHours: $("wlCooldown").value === "" ? null : +$("wlCooldown").value,
  };
  if (!body.name) { wlSay("Give the list a name.", "bad"); $("wlName").focus(); return; }
  if (!body.patterns.trim()) { wlSay("Add at least one domain name, like example.com or *.example.com.", "bad"); $("wlPatterns").focus(); return; }
  const editing = wlEditing !== "new";
  $("wlSave").disabled = true;
  wlSay("Saving…");
  try {
    const r = await fetch(editing ? `/api/watchlists/${encodeURIComponent(wlEditing)}` : "/api/watchlists",
      { method: editing ? "PUT" : "POST", headers: { "Content-Type": "application/json" }, body: JSON.stringify(body) });
    const d = await r.json().catch(() => ({}));
    if (!r.ok) { wlSay(d.error || plainStatus(r.status), "bad"); return; }
    toast(editing ? "Saved " + body.name : "Added " + body.name);
    wlClose();
    loadWatchlists();
  } catch (e) { wlSay(plainError(e), "bad"); }
  finally { $("wlSave").disabled = false; }
};

// ---- Settings → Alerts ----
$("setWatchlists").onclick = async () => {
  const t = $("setWatchlists");
  const on = !t.classList.contains("on");
  t.disabled = true;
  try {
    const r = await fetch("/api/settings/watchlists", { method: "POST", headers: { "Content-Type": "application/json" }, body: JSON.stringify({ enabled: on }) });
    if (!r.ok) throw new Error("HTTP " + r.status);
    toast(on ? "Watchlists are on" : "Watchlists are off");
    loadWatchlists();
  } catch (e) { toast(plainError(e)); }
  finally { t.disabled = false; }
};
