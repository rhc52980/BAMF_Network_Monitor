// Firewall events (syslog): the card in Settings → Alerts. A firewall that keeps a filter log (OPNsense, pfSense) sends it to BAMF over UDP and BAMF keeps what the
// firewall BLOCKED that one of your devices sent. This file shows the switch, the port and the senders that may send, what the listener is doing, the recent blocks, and
// the lines BAMF didn't understand (kept in memory on the server, so a new kind of line can be taught). Uses wlWhen and wlCount from watchlists.js, loaded before it.
let slCache = null;
let slFormError = "";
let slTimer = null;

async function loadSyslog() {
  try {
    const r = await fetch("/api/syslog");
    if (!r.ok) return;
    slCache = await r.json();
    renderSyslog();
    if (!slTimer) slTimer = setInterval(() => { if (!document.hidden && $("syslogSetCard") && $("syslogSetCard").offsetParent) loadSyslog(); }, 15000);
  } catch { /* keep the last */ }
}

function slStatusText(d) {
  if (!d.enabled) return "Off.";
  if (d.error) return "On, but BAMF couldn't start listening.";
  if (!d.listening) return "Starting…";
  if (!d.allow.length) return `Listening on UDP port ${d.port}, but no sender is listed, so every line is refused.`;
  return `Listening on UDP port ${d.port}${d.since ? ", since " + wlWhen(d.since) : ""}.`;
}

function slProblem(d) {
  if (slFormError) return slFormError;
  if (d.enabled && d.error) return d.error;
  if (d.enabled && d.listening && !d.allow.length) return "Add the address your firewall sends from (under Port and senders), then save. Until then BAMF refuses everything it receives.";
  if (d.enabled && d.listening && d.stats.refused > 0 && d.stats.received === 0)
    return `BAMF is receiving, but not from a listed sender${d.stats.lastRefused ? ": the last line came from " + d.stats.lastRefused : ""}. Add that address if it is your firewall.`;
  return "";
}

function slStatsText(d) {
  if (!d.enabled || !d.listening) return "";
  const s = d.stats, parts = [`${wlCount(s.received, "line", "lines")} received`, `${wlCount(s.blocks, "block", "blocks")} kept`];
  if (s.passed) parts.push(`${s.passed} allowed ${s.passed === 1 ? "packet" : "packets"} skipped`);
  if (s.notUnderstood) parts.push(`${s.notUnderstood} not understood`);
  if (s.noDevice) parts.push(`${s.noDevice} from addresses that aren't one of your devices`);
  if (s.refused) parts.push(`${s.refused} refused`);
  if (s.rateLimited) parts.push(`${s.rateLimited} dropped (too many a second)`);
  if (s.overflow) parts.push(`${s.overflow} dropped (too many different blocks at once)`);
  return parts.join(" · ") + ".";
}

function renderSyslog() {
  const d = slCache;
  if (!d || !$("syslogSetCard")) return;
  setToggleState($("setSyslog"), d.enabled);
  setToggleState($("setSyslogAlert"), d.alertBlocks);
  $("syslogStatus").textContent = slStatusText(d);
  const problem = slProblem(d);
  $("syslogWarn").hidden = !problem;
  $("syslogWarn").textContent = problem;
  // Don't overwrite what is being typed.
  if (document.activeElement !== $("syslogPort")) $("syslogPort").value = d.port;
  if (document.activeElement !== $("syslogAllow")) $("syslogAllow").value = d.allow.join("\n");
  $("syslogStats").textContent = slStatsText(d);
  $("syslogStats").hidden = !$("syslogStats").textContent;
  renderSyslogBlocks(d);
  renderSyslogOdd(d);
}

function renderSyslogBlocks(d) {
  const rows = d.recent || [], box = $("syslogBlocks");
  $("syslogBlocksSum").textContent = rows.length ? `Recent blocks (${rows.length}${rows.length >= 50 ? "+" : ""})` : "Recent blocks";
  box.innerHTML = "";
  if (!rows.length) {
    const e = document.createElement("div");
    e.className = "svw-line wl-empty";
    e.textContent = d.enabled ? "Nothing blocked yet. Each time your firewall blocks one of your devices, it shows here for 14 days."
      : "Nothing yet. Switch this on and point your firewall's remote logging here; blocks it logs for your devices show here for 14 days.";
    box.appendChild(e);
    return;
  }
  for (const b of rows) {
    const where = b.port > 0 ? `${b.dst} on port ${b.port}` : b.dst;
    const e = document.createElement("div");
    e.className = "wl-hit";
    e.innerHTML = `<span class="wl-when">${esc(wlWhen(b.last))}</span>` +
      `<span class="wl-what"><b>${esc(b.device)}</b> was blocked from reaching <span class="wl-dom">${esc(where)}</span> (${esc(b.proto.toUpperCase())})</span>` +
      `<span class="wl-list">${esc(wlCount(b.count, "block", "blocks"))} that hour${b.iface ? " · " + esc(b.iface) : ""}</span>`;
    box.appendChild(e);
  }
}

function renderSyslogOdd(d) {
  const rows = d.unrecognised || [], box = $("syslogOdd");
  $("syslogOddSum").textContent = rows.length ? `Lines BAMF didn't understand (${rows.length}${rows.length >= 50 ? "+" : ""})` : "Lines BAMF didn't understand";
  box.innerHTML = "";
  if (!rows.length) {
    const e = document.createElement("div");
    e.className = "svw-line wl-empty";
    e.textContent = "None yet.";
    box.appendChild(e);
    return;
  }
  for (const o of rows) {
    const e = document.createElement("div");
    e.className = "wl-hit";
    e.innerHTML = `<span class="wl-when">${esc(wlWhen(o.at))} · from ${esc(o.from)}</span><span class="sl-raw">${esc(o.text)}</span>`;
    box.appendChild(e);
  }
}

async function slPost(body) {
  const r = await fetch("/api/settings/syslog", { method: "POST", headers: { "Content-Type": "application/json" }, body: JSON.stringify(body) });
  const data = await r.json().catch(() => ({}));
  if (!r.ok) throw new Error(data.error || plainStatus(r.status));
  return data;
}

$("setSyslog").onclick = async () => {
  const t = $("setSyslog"), on = !t.classList.contains("on");
  t.disabled = true;
  try {
    slCache = await slPost({ enabled: on });
    slFormError = "";
    toast(on ? (slCache.error ? "Firewall events: couldn't start" : "Listening for firewall events") : "Firewall events are off");
    renderSyslog();
  } catch (e) { slFormError = plainError(e); renderSyslog(); }
  finally { t.disabled = false; }
};

$("setSyslogAlert").onclick = async () => {
  const t = $("setSyslogAlert"), on = !t.classList.contains("on");
  t.disabled = true;
  try {
    slCache = await slPost({ alertBlocks: on });
    slFormError = "";
    toast(on ? "Alerts for firewall blocks are on" : "Alerts for firewall blocks are off");
    renderSyslog();
  } catch (e) { slFormError = plainError(e); renderSyslog(); }
  finally { t.disabled = false; }
};

$("syslogSave").onclick = async () => {
  const port = Number($("syslogPort").value);
  if (!Number.isInteger(port) || port < 1 || port > 65535) { slFormError = "Choose a port between 1 and 65535."; renderSyslog(); $("syslogPort").focus(); return; }
  const b = $("syslogSave");
  b.disabled = true;
  try {
    slCache = await slPost({ port, allow: $("syslogAllow").value });
    slFormError = "";
    toast("Saved");
    renderSyslog();
  } catch (e) { slFormError = plainError(e); renderSyslog(); }
  finally { b.disabled = false; }
};
