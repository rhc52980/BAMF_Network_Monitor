// The Activity tab: the feed and the events, alerts, the log of settings
// changes, top talkers, network hygiene, what changed, and devices only on IPv6.


async function loadFeed() {
  const r = await fetch("/api/events");
  if (!r.ok) throw new Error("API " + r.status);
  return r.json();
}

// Where a device's traffic figure comes from, for its tooltip.
function trafficSince(t) {
  if (t && t.source === "switch") return `counted by ${t.where || "the switch"} since BAMF started reading it`;
  if (t && t.source === "router") return `counted by ${t.where || "the router"} since BAMF started reading it`;
  return "since the monitor started";
}
async function loadTraffic() {
  const r = await fetch("/api/traffic");
  if (!r.ok) throw new Error("API " + r.status);
  return r.json();
}
// The Activity tab's two cards: who's moving the most bytes, and the DHCP
// and DNS servers in use with any alerts about them.
// The Activity tab's log of settings changes.
// ---- What is new on Activity since this browser last opened it ----
// The number on the tab. "Seen" is a server time kept in this browser; opening Activity moves it to now.
const ACTIVITY_SEEN_KEY = "bamf-activity-seen", ACTIVITY_BADGE_KEY = "bamf-activity-badge";
function activityBadgeOn() { try { return localStorage.getItem(ACTIVITY_BADGE_KEY) !== "off"; } catch { return true; } }
function activitySeenAt() { try { return localStorage.getItem(ACTIVITY_SEEN_KEY); } catch { return null; } }
function renderActivityBadge(n) {
  const el = $("activityCount");
  if (!el) return;
  el.hidden = !n || !activityBadgeOn() || view === "activity";
  if (!el.hidden) {
    el.textContent = n > 99 ? "99+" : n;
    el.title = `${n} new on Activity since you last looked`;
  }
}
// Marking which ones are new (a browser setting, off until switched on). When Activity opens, the time this browser last looked is
// held for the whole visit, even though "seen" moves to now straight away, and anything newer is tagged. Leaving Activity lets go of it.
const ACTIVITY_MARKS_KEY = "bamf-activity-marks";
function activityMarksOn() { try { return localStorage.getItem(ACTIVITY_MARKS_KEY) === "on"; } catch { return false; } }
let activityVisit = false, activityNewSince = null;
function isNewOnActivity(at) {
  if (!activityNewSince) return false;
  const a = Date.parse(at), s = Date.parse(activityNewSince);
  return !isNaN(a) && !isNaN(s) && a > s;
}
// Called with the time last looked, each time the count is worked out. True when this is the start of a visit with something to mark.
function noteActivityVisit(since) {
  if (view !== "activity") { activityVisit = false; activityNewSince = null; return false; }
  if (activityVisit) return false;
  activityVisit = true;
  activityNewSince = activityMarksOn() && since ? since : null;
  return !!activityNewSince;
}
// The line above a card's list saying how many are new, or nothing when there are none or the marks are off.
function newNote(n) {
  return n && activityNewSince ? `<div class="new-note"><span class="new-tag">new</span>${n} since you last looked ${esc(fmtAgo(activityNewSince))}</div>` : "";
}
async function loadUnseen() {
  try {
    const since = activitySeenAt();
    if (noteActivityVisit(since)) { renderAlertsCard(); renderProblems(); }
    // Looking at Activity now, or never looked: nothing is new; just note the time.
    const open = view === "activity" || !since;
    const r = await fetch("/api/activity/unseen" + (open ? "" : "?since=" + encodeURIComponent(since)));
    if (!r.ok) return;
    const d = await r.json();
    if (open) { try { localStorage.setItem(ACTIVITY_SEEN_KEY, d.now); } catch { /* private window */ } renderActivityBadge(0); }
    else renderActivityBadge((d.alerts || 0) + (d.problems || 0));
  } catch { /* the next refresh tries again */ }
}

// ---- Disk and database: how much room BAMF has ----
let healthCache = null;
async function loadHealth() {
  try { const r = await fetch("/api/health"); if (r.ok) { healthCache = await r.json(); renderHealth(); } } catch { /* keep the last */ }
}
function renderHealth() {
  const d = healthCache;
  if (!d || !$("healthBody")) return;
  const low = (d.volumes || []).some(v => v.low);
  $("healthSub").textContent = low ? "A drive BAMF writes to is running low. When a disk fills, backups fail and BAMF can stop recording."
    : d.alert.enabled ? `Fine. BAMF says so when a drive has under ${d.alert.percent}% (or half a gigabyte) free.` : "The low disk space alert is off (Settings \u2192 System).";
  const rows = [
    `<div class="health-row"><span>Database</span><b>${esc(fmtBytes(d.databaseBytes))}</b><span class="sub">${Number(d.historyRows).toLocaleString()} history events</span></div>`,
    `<div class="health-row"><span>Backups</span><b>${esc(fmtBytes(d.backupBytes))}</b><span class="sub">${d.backups} kept</span></div>`,
  ];
  for (const v of d.volumes || []) {
    const used = Math.max(0, Math.min(100, 100 - v.freePercent));
    rows.push(`<div class="health-vol${v.low ? " low" : ""}"><div class="health-row"><span>${esc(v.role)}</span><b>${esc(fmtBytes(v.freeBytes))} free</b><span class="sub">${v.freePercent}% of ${esc(fmtBytes(v.totalBytes))}</span></div>` +
      `<div class="health-bar"><i style="width:${used}%"></i></div></div>`);
  }
  $("healthBody").innerHTML = rows.join("");
}

// ---- Problems: BAMF's own warnings and errors since it started ----
let problemsCache = null;
async function loadProblems() {
  try { const r = await fetch("/api/problems"); if (r.ok) { problemsCache = await r.json(); renderProblems(); } } catch { /* keep the last */ }
}
// "ScannerService" -> "Scanner", "RemoteService" -> "Remote", "WanWatch" -> "Wan watch"
function problemSource(name) {
  return String(name).replace(/Service$/, "").replace(/([a-z])([A-Z])/g, "$1 $2").replace(/^./, c => c.toUpperCase()).replace(/ ([A-Z])/g, (m, c) => " " + c.toLowerCase());
}
function renderProblems() {
  const d = problemsCache;
  if (!d || !$("problemsBody")) return;
  const rows = d.rows || [];
  $("problemsSub").textContent = rows.length
    ? `What went wrong inside BAMF since it started ${fmtAgo(d.since)}, newest first. A problem that repeats is one row with a count.`
    : `Nothing has gone wrong inside BAMF since it started ${fmtAgo(d.since)}. A webhook that won't take an alert, a router that refuses a password and a scan that fails would show here.`;
  $("problemsClear").hidden = !rows.length || role === "viewer";
  const fresh = r => isNewOnActivity(r.last);
  $("problemsBody").innerHTML = newNote(rows.filter(fresh).length) + rows.slice(0, 25).map(r =>
    `<div class="problem-row${fresh(r) ? " is-new" : ""}"><span class="wan-dot ${r.level === "error" ? "down" : "slow"}"></span><span class="problem-main">` +
    `<span class="problem-msg">${fresh(r) ? `<span class="new-tag">new</span>` : ""}${esc(r.message)}</span>` +
    `<span class="problem-sub">${esc(problemSource(r.source))} \u00b7 ${esc(fmtAgo(r.last))}${r.count > 1 ? ` \u00b7 ${r.count} times, since ${esc(fmtAgo(r.first))}` : ""}</span></span></div>`).join("") +
    (rows.length > 25 ? `<div class="sub" style="margin-top:6px">And ${rows.length - 25} older.</div>` : "");
}
$("problemsClear").onclick = async () => {
  try { await fetch("/api/problems/clear", { method: "POST" }); } catch { /* the next load says */ }
  loadProblems();
};

async function loadSettingsLog() {
  try {
    const r = await fetch("/api/settings/log");
    if (r.ok) renderSettingsLog(await r.json());
  } catch { /* the next refresh tries again */ }
}
// What isn't normal for a device, learned from its history; each with
// "That's normal", which stops that being flagged for it for 30 days.
async function loadUnusual() {
  try {
    const r = await fetch("/api/unusual");
    if (r.ok) renderUnusual(await r.json());
  } catch { /* the next refresh tries again */ }
}
function renderUnusual(d) {
  $("unusualSub").textContent = !d.enabled ? "Off. Settings \u2192 Alerts switches it on."
    : `Watching ${d.watching} device${d.watching === 1 ? "" : "s"} for what isn't normal for them` +
      (d.learning ? `; ${d.learning} still learning (each needs ${d.learnDays} days of history).` : ".");
  const body = $("unusualBody");
  body.innerHTML = "";
  if (!d.items.length) {
    body.innerHTML = `<div class="watch-note">${d.enabled ? "Nothing unusual in the last day." : ""}</div>`;
    return;
  }
  for (const u of d.items) {
    const row = document.createElement("div");
    row.className = "alert-item k-unusual" + (u.open ? " open" : "");
    row.innerHTML = `<div><b>${esc(u.title)}</b><span class="when">${u.open ? "now" : esc(fmtAgo(u.at))}</span></div><div class="det">${esc(u.detail)}${u.hostId ? ` <a class="to3d" href="#3d/${Number(u.hostId)}">Show in 3D</a>` : ""}</div>`;
    if (u.normal) {
      const note = document.createElement("span");
      note.className = "unusual-ok marked";
      note.textContent = "Marked normal";
      row.appendChild(note);
      body.appendChild(row);
      continue;
    }
    const ok = document.createElement("button");
    ok.type = "button";
    ok.className = "toggle unusual-ok";
    ok.textContent = "That's normal";
    ok.title = "Don't flag this device for this again for 30 days";
    ok.onclick = async () => {
      ok.disabled = true;
      try {
        const res = await fetch(`/api/unusual/${u.id}/normal`, { method: "POST" });
        if (res.ok) { toast("Noted: not flagged for that again for 30 days"); loadUnusual(); }
        else { ok.disabled = false; toast("Couldn't save that"); }
      } catch { ok.disabled = false; toast("Couldn't reach BAMF"); }
    };
    row.appendChild(ok);
    body.appendChild(row);
  }
}
// The network score: one number, the word for it, why it isn't 100, and which way it's going.
let scoreCache = null;
async function loadScore() {
  try { const r = await fetch("/api/score"); if (r.ok) { scoreCache = await r.json(); renderScore(); } } catch { /* keep the last */ }
}
function renderScore() {
  const d = scoreCache;
  if (!d || !$("scoreBody")) return;
  if (!d.enabled) { $("scoreSub").textContent = "Off. Settings → Alerts switches it on."; $("scoreBody").innerHTML = ""; return; }
  const hist = d.history || [];
  const today = new Date().toISOString().slice(0, 10);
  const earlier = hist.filter(h => h.date !== today);
  const prev = earlier.length ? earlier[earlier.length - 1] : null;
  const trend = prev ? (d.value > prev.value ? ` · up from ${prev.value}` : d.value < prev.value ? ` · down from ${prev.value}` : " · same as before") : "";
  $("scoreSub").textContent = `From what BAMF knows now: starts at 100 and loses points for each thing worth fixing${hist.length > 1 ? `, one reading a day kept for ${hist.length} days` : ""}.`;
  const cls = d.value >= 90 ? "up" : d.value >= 75 ? "" : d.value >= 50 ? "slow" : "down";
  const reasons = (d.reasons || []).map(r => `<div class="health-row"><span>${esc(r.text)}</span><b>−${r.points}</b></div>`).join("");
  $("scoreBody").innerHTML = `<div class="wan-state"><span class="wan-dot ${cls}"></span><span class="wan-now score-num">${d.value}</span><span class="wan-ms">${esc(d.word)}${esc(trend)}</span></div>` +
    (reasons || `<div class="watch-note">Nothing is taking points off.</div>`);
}
// Where each device talks on the internet, as the traffic monitor hears it: how many outside networks, how many
// are new this week, and the biggest three. A device with a small fixed set is "watched": a new one raises an alert.
let flowsCache = null;
async function loadFlows() {
  try { const r = await fetch("/api/flows"); if (r.ok) { flowsCache = await r.json(); renderFlows(); } } catch { /* keep the last */ }
}
function renderFlows() {
  const d = flowsCache;
  if (!d || !$("flowsBody")) return;
  const devices = d.devices || [];
  const watched = devices.filter(x => x.watched).length, learning = devices.filter(x => x.learning).length;
  $("flowsSub").textContent = !d.enabled ? "Off. Settings → Security switches it on."
    : !d.listening ? (devices.length ? "The traffic monitor isn't listening now; this is what was heard before. Settings → Scanning → Traffic monitor."
      : "The traffic monitor isn't listening, so nothing is heard. Settings → Scanning → Traffic monitor.")
    : !devices.length ? "Listening. Nothing has talked to the internet within earshot yet: on a switched network BAMF hears its own traffic and what devices broadcast; a mirrored switch port lets it hear everything."
    : `${devices.length} device${devices.length === 1 ? "" : "s"} heard talking to the internet` +
      (watched ? `; ${watched} with a small fixed set of servers, which alert when they gain one` : "") +
      (learning ? `; ${learning} still learning (each needs ${d.learnDays} days).` : ".");
  $("flowsBody").innerHTML = devices.slice(0, 12).map(x => {
    const tag = x.learning ? " · learning" : x.watched ? " · watched" : "";
    const top = (x.top || []).map(t => `${esc(t.sample)}${t.bytes ? " " + esc(fmtBytes(t.bytes)) : ""}`).join(" · ");
    return `<div class="health-row"><span>${esc(x.name)}${tag}</span><b>${x.networks} network${x.networks === 1 ? "" : "s"}${x.newThisWeek ? `, ${x.newThisWeek} new this week` : ""}</b><span class="sub">${top}</span></div>`;
  }).join("") + (devices.length > 12 ? `<div class="sub" style="margin-top:6px">And ${devices.length - 12} more.</div>` : "");
}
function renderSettingsLog(list) {
  $("setLogBody").innerHTML = list.length ? list.slice(0, 15).map(c =>
    `<div class="alert-item k-settings"><div><b>${esc(c.what)}</b><span class="when">${esc(fmtAgo(c.at))}</span></div>`
    + `<div class="det">With ${esc(c.who)}${c.address ? ", from " + esc(c.address) : ""}</div></div>`).join("")
    : `<div class="watch-note">Nothing changed yet. Each change made in Settings is listed here.</div>`;
}
function renderAlertsCard() {
  const body = $("alertsBody");
  const list = alertsCache || [];
  $("alertsClear").hidden = !list.length || role === "viewer";
  // With escalation on, each alert can be acknowledged, and the card says what is waiting and where it goes.
  const esc_ = typeof escCache !== "undefined" && escCache && escCache.enabled ? escCache : null;
  const shown = list.slice(0, 12);
  const waiting = a => esc_ && !a.acked && !a.escalated && a.key;
  // An alert that was about one device says which, so it can open it.
  const showDevice = a => a.hostId ? ` <button type="button" class="toggle ack-btn" data-host="${Number(a.hostId)}" title="Show the device this alert was about">Show device</button>` : "";
  $("alertsAckAll").hidden = !esc_ || role === "viewer" || !shown.some(waiting);
  const note = $("alertsEscNote");
  note.hidden = !esc_;
  if (esc_) note.textContent = `${esc_.waiting ? `${esc_.waiting} waiting to be acknowledged. ` : ""}An alert nobody acknowledges in ${esc_.minutes} min goes to ${esc_.toName || "your chosen destination"}.`;
  // Wake notes aren't counted on the tab, so they aren't marked either.
  const fresh = a => a.kind !== "wake" && isNewOnActivity(a.at);
  const newShown = shown.filter(fresh).length, newAll = list.filter(fresh).length;
  body.innerHTML = list.length ? newNote(newAll) + shown.map(a => {
    const state = a.acked ? `<span class="when">acknowledged ${esc(fmtAgo(a.acked))}</span>` : a.escalated ? `<span class="when">sent on ${esc(fmtAgo(a.escalated))}</span>`
      : waiting(a) && role !== "viewer" ? `<button type="button" class="toggle ack-btn" data-ack="${esc(a.key)}">Acknowledge</button>` : "";
    return `<div class="alert-item k-${esc(a.kind)}${fresh(a) ? " is-new" : ""}"><div>${fresh(a) ? `<span class="new-tag">new</span>` : ""}<b>${esc(a.title)}</b><span class="when">${esc(fmtAgo(a.at))}</span>${state}${showDevice(a)}</div><div class="det">${esc(a.detail)}</div></div>`;
  }).join("") + (newAll > newShown ? `<div class="watch-note">And ${newAll - newShown} more new, older than these.</div>` : "")
    : `<div class="watch-note">Nothing yet. Rules, the port watch and the DHCP/DNS watch put their alerts here.</div>`;
}
async function ackAlerts(body) {
  try {
    const r = await fetch("/api/alerts/ack", { method: "POST", headers: { "Content-Type": "application/json" }, body: JSON.stringify(body) });
    if (!r.ok) throw new Error();
    const a = await (await fetch("/api/alerts")).json();
    alertsCache = a; renderAlertsCard();
    if (typeof loadEscalation === "function") loadEscalation();
  } catch { toast("Couldn't acknowledge that"); }
}
$("alertsBody").addEventListener("click", ev => {
  const b = ev.target.closest("[data-ack]"); if (b) { ackAlerts({ key: b.dataset.ack }); return; }
  const d = ev.target.closest("[data-host]"); if (d && typeof jumpToHost === "function") jumpToHost(Number(d.dataset.host));
});
$("alertsAckAll").onclick = () => ackAlerts({ all: true });

$("alertsClear").onclick = async () => {
  const n = (alertsCache || []).length;
  if (!confirm(`Clear ${n === 1 ? "the alert" : "all " + n + " alerts"} from the list? They stop counting toward the network score's security alerts this week, and are gone from each device's history. What was sent to your webhook isn't touched.`)) return;
  try {
    const r = await fetch("/api/alerts/clear", { method: "POST" });
    if (!r.ok) throw new Error();
    alertsCache = [];
    renderAlertsCard();
    toast("Alerts cleared");
    if (typeof loadScore === "function") loadScore();
    if (typeof loadUnseen === "function") loadUnseen();
  } catch { toast("Couldn't clear the alerts"); }
};

// ---- Only on IPv6 ----
let ipv6Cache = null, ipv6At = 0;
function loadIpv6() {
  if (ipv6Cache && Date.now() - ipv6At < 60e3) { renderIpv6(); return; }
  fetch("/api/ipv6").then(r => r.ok ? r.json() : null).then(d => { if (d) { ipv6Cache = d; ipv6At = Date.now(); } renderIpv6(); }).catch(() => {});
}
function renderIpv6() {
  const d = ipv6Cache, card = document.getElementById("v6Card");
  if (!d || !card) return;
  card.hidden = !d.enabled || !d.onlyIpv6.length;
  $("v6Body").innerHTML = d.onlyIpv6.slice(0, 12).map(x =>
    `<div class="chg-item"><span class="mono">${esc(x.mac)}</span><span class="det">${esc(x.vendor || "")}</span><span class="when">${esc(fmtAgo(x.lastSeen))}</span></div>` +
    `<div class="chg-more mono">${[...x.addresses].map(esc).join(" · ")}</div>`).join("");
}

// ---- What changed ----
// Arrivals, departures, moved addresses, ports that opened or closed, and
// the alerts raised, over the last day, week or month. Fetched at most once
// a minute while Activity is open, or when the period changes.
let changesCache = null, changesAt = 0;
function loadChanges(force) {
  if (!force && changesCache && Date.now() - changesAt < 60e3 && changesCache.days == document.getElementById("chgDays").value) { renderChanges(); return; }
  fetch("/api/changes?days=" + document.getElementById("chgDays").value).then(r => r.ok ? r.json() : null)
    .then(c => { if (c) { changesCache = c; changesAt = Date.now(); } renderChanges(); }).catch(() => {});
}
function renderChanges() {
  const c = changesCache, body = $("chgBody");
  if (!c || !body) return;
  const port = x => `${x.port}${x.service ? " " + x.service : ""}`;
  const secs = [
    ["Arrived", c.arrived, x => x.detail],
    ["Left", c.left, () => "last seen"],
    ["Moved address", c.moved, x => x.detail],
    ["Ports opened", c.opened, port],
    ["Ports closed", c.closed, port],
    ["Changed", c.drifted || [], x => x.detail],
  ].filter(([, list]) => list.length);
  const kinds = { rule: "rules", port: "port", security: "security", cert: "certificate", dhcp: "DHCP", dns: "DNS", wake: "wake", schedule: "off hours", clock: "clock", pool: "address pool" };
  const alerts = Object.entries(c.alerts || {}).filter(([, n]) => n > 0);
  const total = secs.reduce((n, [, l]) => n + l.length, 0);
  $("chgSub").textContent = !total && !alerts.length ? "Nothing changed." : secs.map(([t, l]) => `${l.length} ${t.toLowerCase()}`).join(" · ");
  body.innerHTML = "";
  for (const [title, list, detail] of secs) {
    const sec = document.createElement("div");
    sec.className = "chg-sec";
    sec.innerHTML = `<h4>${esc(title)} (${list.length})</h4>`;
    for (const x of list.slice(0, 5)) {
      const row = document.createElement("div");
      row.className = "chg-item" + (x.hostId ? " link" : "");
      row.innerHTML = `<span>${esc(x.name || x.ip)}</span><span class="det">${esc(detail(x) || "")}</span><span class="when">${esc(fmtAgo(x.at))}</span>`;
      if (x.hostId) { row.title = "Show this device"; row.onclick = () => jumpToHost(x.hostId); }
      sec.appendChild(row);
    }
    if (list.length > 5) sec.insertAdjacentHTML("beforeend", `<div class="chg-more">and ${list.length - 5} more</div>`);
    body.appendChild(sec);
  }
  if (alerts.length) body.insertAdjacentHTML("beforeend", `<div class="chg-sec"><h4>Alerts</h4><div class="chg-item"><span>${
    alerts.map(([k, n]) => `${n} ${esc(kinds[k] || k)}`).join(" · ")}</span></div></div>`);
}
document.getElementById("chgDays").onchange = () => loadChanges(true);

// ---- Compared with last week (or last month) ----
// The same numbers for this stretch and the one before, with the difference and whether it's the good way.
let compareCache = null, compareAt = 0;
function loadCompare(force) {
  const days = $("cmpDays").value;
  if (!force && compareCache && Date.now() - compareAt < 60e3 && compareCache.days == days) { renderCompare(); return; }
  fetch("/api/compare?days=" + days).then(r => r.ok ? r.json() : null)
    .then(c => { if (c) { compareCache = c; compareAt = Date.now(); } renderCompare(); }).catch(() => {});
}
function renderCompare() {
  const c = compareCache, body = $("cmpBody");
  if (!c || !body) return;
  const fmt = m => m.unit === "bytes" ? fmtBytes(m.now) : m.unit === "min" ? `${Math.round(m.now)} min` : m.key === "score" ? m.now.toFixed(1) : String(Math.round(m.now));
  const fmtDiff = m => { const d = Math.abs(m.now - m.before); return m.unit === "bytes" ? fmtBytes(d) : m.unit === "min" ? `${Math.round(d)} min` : m.key === "score" ? d.toFixed(1) : String(Math.round(d)); };
  const moved = c.metrics.filter(m => m.now !== m.before);
  $("cmpSub").textContent = c.summary ? `Over the last ${c.days} days against the ${c.days} before: ${c.summary}.` : `Over the last ${c.days} days against the ${c.days} before: much the same.`;
  body.innerHTML = c.metrics.map(m => {
    const same = m.now === m.before, up = m.now > m.before;
    const good = same ? null : m.better === "up" ? up : m.better === "down" ? !up : null;
    const cls = same ? "" : good === true ? "cmp-good" : good === false ? "cmp-bad" : "cmp-flat";
    const arrow = same ? "=" : up ? "▲" : "▼";
    return `<div class="health-row cmp-row"><span>${esc(m.label)}</span><b>${esc(fmt(m))}</b><span class="cmp-delta ${cls}" title="${esc(fmtDiffTitle(m))}">${arrow}${same ? "" : " " + esc(fmtDiff(m))}</span></div>`;
  }).join("") + (moved.length ? "" : `<div class="watch-note">Nothing moved between the two.</div>`);
  function fmtDiffTitle(m) { return m.now === m.before ? "The same as before" : `Was ${m.unit === "bytes" ? fmtBytes(m.before) : m.unit === "min" ? Math.round(m.before) + " min" : m.key === "score" ? m.before.toFixed(1) : Math.round(m.before)}`; }
}
$("cmpDays").onchange = () => loadCompare(true);

// ---- Same phone, new address? ----
// Records with a made-up MAC that share a name and are never online together, offered as one device. Combining is the ordinary Network cards one.
let sameCache = null;
function loadSameDevice(force) {
  if (!force && sameCache) { renderSameDevice(); return; }
  fetch("/api/same-device").then(r => r.ok ? r.json() : null).then(d => { if (d) sameCache = d; renderSameDevice(); }).catch(() => {});
}
function renderSameDevice() {
  const card = $("sameCard"), body = $("sameBody");
  if (!card || !body) return;
  const groups = (sameCache && sameCache.enabled && sameCache.groups) || [];
  card.hidden = groups.length === 0;
  if (!groups.length) { body.innerHTML = ""; return; }
  $("sameSub").textContent = `${groups.length} ${groups.length === 1 ? "name" : "names"} with more than one made-up MAC address, none of them online together. Combine them and it is one device in the list, with its traffic added up.`;
  body.innerHTML = groups.map(g => `<div class="same-group" data-key="${esc(g.key)}">
      <div class="same-head"><b>${esc(g.name)}</b><span class="sub">${g.members.length} records</span></div>
      ${g.members.map(m => `<div class="health-row"><span>${esc(m.mac)}${m.ignored ? " (ignored)" : ""}</span><span>${esc(m.ip)}</span><span class="sub">${m.online ? "online now" : "last seen " + esc(fmtAgo(m.lastSeen))}</span></div>`).join("")}
      <div class="same-actions"><button type="button" class="toggle" data-same="combine">Combine into one</button> <button type="button" class="toggle" data-same="dismiss">Not the same</button></div>
    </div>`).join("");
}
$("sameBody").addEventListener("click", async ev => {
  const b = ev.target.closest("[data-same]");
  if (!b) return;
  const key = b.closest(".same-group").dataset.key, combine = b.dataset.same === "combine";
  if (combine && !confirm("Combine these records into one device? You can separate them again from the device's Network cards.")) return;
  try {
    const r = await fetch("/api/same-device/" + b.dataset.same, { method: "POST", headers: { "Content-Type": "application/json" }, body: JSON.stringify({ key }) });
    const d = await r.json().catch(() => ({}));
    if (!r.ok) throw new Error(d.error || "HTTP " + r.status);
    toast(combine ? `Combined ${d.combined} ${d.combined === 1 ? "record" : "records"} into one device` + (d.error ? ". " + d.error : "") : "Not offered again unless another record joins");
  } catch (e) { toast(esc(plainError(e))); }
  loadSameDevice(true);
  if (typeof loadHosts === "function") loadHosts();
});

// ---- Notes ----
// One block of free text kept on the server and saved as you type. `notesStamp` is the version this page last saw: a save that finds the
// server holding a newer one is refused, and the person picks which to keep. The refresh that runs while Activity is open never touches the
// box while it is being typed in.
let notesStamp = "", notesTimer = null, notesDirty = false, notesSending = false, notesLoaded = false, notesConflict = null;
function notesSay(text, bad) { const s = $("notesStatus"); if (!s) return; s.textContent = text; s.classList.toggle("notes-bad", !!bad); }
function notesCount() { const ta = $("notesText"); return ta && ta.value.length ? `${ta.value.length.toLocaleString()} characters` : ""; }
async function loadNotes() {
  const ta = $("notesText");
  if (!ta || notesDirty || notesSending || notesConflict || document.activeElement === ta) return;
  try {
    const r = await fetch("/api/notes");
    if (!r.ok) return;
    const d = await r.json();
    ta.readOnly = role === "viewer";
    if (!notesLoaded || d.updatedAt !== notesStamp) { ta.value = d.text || ""; notesStamp = d.updatedAt || ""; notesLoaded = true; }
    if (!notesDirty) notesSay(role === "viewer" ? "View only." : notesCount());
  } catch { /* the next refresh asks again */ }
}
async function saveNotes(keepalive) {
  const ta = $("notesText");
  if (!ta || !notesDirty || notesSending || notesConflict || role === "viewer") return;
  clearTimeout(notesTimer); notesTimer = null;
  const sent = ta.value;
  notesSending = true; notesSay("Saving…");
  try {
    const r = await fetch("/api/notes", { method: "POST", headers: { "Content-Type": "application/json" }, keepalive: !!keepalive, body: JSON.stringify({ text: sent, based: notesStamp }) });
    const d = await r.json().catch(() => ({}));
    if (r.status === 409) { notesConflict = d; notesSay("These notes were saved from somewhere else since you opened them.", true); $("notesConflict").hidden = false; return; }
    if (!r.ok) throw new Error(d.error || "HTTP " + r.status);
    notesStamp = d.updatedAt || "";
    if (ta.value === sent) { notesDirty = false; notesSay("Saved. " + notesCount()); }
    else notesTimer = setTimeout(() => saveNotes(), 300);    // typed more while it was saving
  } catch (e) { notesSay("Couldn't save: " + plainError(e) + " Will try again.", true); notesTimer = setTimeout(() => saveNotes(), 5000); }
  finally { notesSending = false; }
}
function notesResolved() { notesConflict = null; $("notesConflict").hidden = true; }
if ($("notesText")) {
  $("notesText").addEventListener("input", () => {
    notesDirty = true; notesSay("Unsaved…");
    clearTimeout(notesTimer); notesTimer = setTimeout(() => saveNotes(), 800);
  });
  $("notesText").addEventListener("blur", () => saveNotes());
  document.addEventListener("visibilitychange", () => { if (document.visibilityState === "hidden") saveNotes(true); });
  window.addEventListener("pagehide", () => saveNotes(true));
  // Their version replaces the box; mine is saved over theirs by taking the stamp the server just held.
  $("notesTheirs").onclick = () => { const c = notesConflict; if (!c) return; $("notesText").value = c.text || ""; notesStamp = c.updatedAt || ""; notesDirty = false; notesResolved(); notesSay("Showing the saved version. " + notesCount()); };
  $("notesMine").onclick = () => { const c = notesConflict; if (!c) return; notesStamp = c.updatedAt || ""; notesResolved(); saveNotes(); };
}

// ---- Bandwidth, last 24 hours (Firewalla) ----
// What each device downloaded and uploaded over the last day, as a Firewalla counted it. A rolling total, not a rate, so it has a card of
// its own beside Top talkers rather than a column in it. Only there when the totals are switched on.
const FW_DAYS_KEY = "bamf-fw-totals-days";
const FW_RANGES = [1, 7, 30];
function fwDaysSaved() { try { const n = +localStorage.getItem(FW_DAYS_KEY); return FW_RANGES.includes(n) ? n : 1; } catch { return 1; } }
fwTotalsDays = fwDaysSaved();
async function loadFwTotals() {
  try { const r = await fetch("/api/firewalls/totals?days=" + fwTotalsDays); if (r.ok) fwTotalsCache = await r.json(); } catch { /* keep what it had */ }
  renderFwTotalsCard();
}
function setFwTotalsDays(n) {
  if (!FW_RANGES.includes(n) || n === fwTotalsDays) return;
  fwTotalsDays = n;
  try { localStorage.setItem(FW_DAYS_KEY, String(n)); } catch { /* private window */ }
  loadFwTotals();
}
// What the card says about the span it shows. "Last 24 hours" is Firewalla's own rolling day; longer ones are days BAMF kept.
function fwSpanText(d) {
  if (d.days === 1) return "the last 24 hours";
  const got = d.daysRecorded;
  return got >= d.days ? `the last ${d.days} days` : `the ${got} day${got === 1 ? "" : "s"} kept so far`;
}
function renderFwTotalsCard() {
  const card = $("fwTotalsCard"), body = $("fwTotalsBody"), d = fwTotalsCache;
  if (!card || !body) return;
  card.hidden = !d || !d.enabled;
  if (card.hidden) return;
  body.innerHTML = "";
  // The span chips are only there while a daily history is being kept; without it the card is the last 24 hours, as before.
  const range = $("fwTotalsRange");
  range.hidden = !d.history;
  for (const b of range.querySelectorAll("button")) b.setAttribute("aria-pressed", String(+b.dataset.days === d.days));
  $("fwTotalsTitle").textContent = d.days === 1 ? "Bandwidth, last 24 hours" : `Bandwidth, last ${d.days} days`;
  if (!d.at) {
    $("fwTotalsSub").textContent = "Waiting for the first read from Firewalla.";
    $("fwTotalsNote").textContent = "";
    return;
  }
  if (d.days > 1 && d.daysRecorded === 0) {
    $("fwTotalsSub").textContent = "The history starts with the next reading. Come back in a few days.";
    $("fwTotalsNote").textContent = "Each day keeps the last reading Firewalla gave that day, so a week fills in over a week.";
    return;
  }
  $("fwTotalsSub").textContent = `${d.count} device${d.count === 1 ? "" : "s"} moved data in ${fwSpanText(d)}: ${fmtBytes(d.down)} down, ${fmtBytes(d.up)} up, as Firewalla counted it. Read ${fmtAgo(d.at)}.`;
  const max = Math.max(1, ...d.devices.map(x => x.down + x.up));
  for (const x of d.devices) {
    const row = document.createElement("div");
    row.className = "talker fwt";
    row.innerHTML = `<span class="nm" title="${esc(x.mac)}">${esc(x.name)}<small>${esc(x.ip || x.mac)}</small></span>` +
      `<span class="amt" title="Down ${fmtBytes(x.down)} \u00b7 up ${fmtBytes(x.up)}"><b>${fmtBytes(x.down + x.up)}</b><br>\u2193 ${fmtBytes(x.down)} \u2191 ${fmtBytes(x.up)}</span>` +
      `<span class="fwt-bar" aria-hidden="true"><i style="width:${Math.max(2, Math.round(100 * (x.down + x.up) / max))}%"></i></span>`;
    if (x.hostId) { row.style.cursor = "pointer"; row.title = "Show this device"; row.onclick = () => jumpToHost(x.hostId); }
    body.appendChild(row);
  }
  if (!d.devices.length) body.innerHTML = `<div class="watch-note">Firewalla counted no traffic for any device.</div>`;
  const more = d.count > d.devices.length ? `The busiest ${d.devices.length} of ${d.count}. ` : "";
  const gaps = d.days > 1 && d.daysRecorded < d.days ? `Only ${d.daysRecorded} of the last ${d.days} days have a reading${d.since ? ", the first from " + d.since : ""}; a day BAMF wasn't reading isn't counted. ` : "";
  $("fwTotalsNote").textContent = more + gaps + "Down is what the device received.";
}
{
  const range = $("fwTotalsRange");
  if (range) for (const b of range.querySelectorAll("button")) b.onclick = () => setFwTotalsDays(+b.dataset.days);
}

// ---- Countries (Firewalla) ----
// How much each device sent to and received from the countries being watched: today, or the days BAMF has kept. A day's figure is Firewalla's
// total for the whole day so far. Only there while watching is switched on and at least one country is on the list.
const FW_CTY_KEY = "bamf-fw-countries-days";
function fwCtyDaysSaved() { try { const n = +localStorage.getItem(FW_CTY_KEY); return FW_RANGES.includes(n) ? n : 1; } catch { return 1; } }
fwCountriesDays = fwCtyDaysSaved();
async function loadFwCountries() {
  try { const r = await fetch("/api/firewalls/countries?days=" + fwCountriesDays); if (r.ok) fwCountriesCache = await r.json(); } catch { /* keep what it had */ }
  renderFwCountriesCard();
}
function setFwCountriesDays(n) {
  if (!FW_RANGES.includes(n) || n === fwCountriesDays) return;
  fwCountriesDays = n;
  try { localStorage.setItem(FW_CTY_KEY, String(n)); } catch { /* private window */ }
  loadFwCountries();
}
function renderFwCountriesCard() {
  const card = $("fwCountriesCard"), body = $("fwCountriesBody"), d = fwCountriesCache;
  if (!card || !body) return;
  card.hidden = !d || !d.enabled;
  if (card.hidden) return;
  body.innerHTML = "";
  const range = $("fwCountriesRange");
  for (const b of range.querySelectorAll("button")) b.setAttribute("aria-pressed", String(+b.dataset.days === d.days));
  const where = d.regions.join(", ");
  $("fwCountriesTitle").textContent = d.days === 1 ? `Countries, today (${where})` : `Countries, last ${d.days} days (${where})`;
  if (!d.at) {
    $("fwCountriesSub").textContent = "Waiting for the first read from Firewalla.";
    $("fwCountriesNote").textContent = "";
    fwCountriesExportLink(d);
    return;
  }
  const span = d.days === 1 ? "today" : d.daysKept >= d.days ? `in the last ${d.days} days` : `in the ${d.daysKept} day${d.daysKept === 1 ? "" : "s"} kept so far`;
  $("fwCountriesSub").textContent = d.count
    ? `${d.count} device and country pair${d.count === 1 ? "" : "s"} ${span}: ${fmtBytes(d.up)} sent, ${fmtBytes(d.down)} received, as Firewalla counted it. Read ${fmtAgo(d.at)}.`
    : `No device has talked to ${where} ${span}. Read ${fmtAgo(d.at)}.`;
  const max = Math.max(1, ...d.rows.map(x => x.down + x.up));
  for (const x of d.rows) {
    const row = document.createElement("div");
    row.className = "talker fwt";
    row.innerHTML = `<span class="nm" title="${esc(x.mac)}">${esc(x.name)} <span class="tag-chip" title="${esc(x.country)}">${esc(x.region)}</span><small>${esc(x.ip || x.mac)}</small></span>` +
      `<span class="amt" title="Sent ${fmtBytes(x.up)} \u00b7 received ${fmtBytes(x.down)}"><b>${fmtBytes(x.down + x.up)}</b><br>\u2191 ${fmtBytes(x.up)} \u2193 ${fmtBytes(x.down)}</span>` +
      `<span class="fwt-bar" aria-hidden="true"><i style="width:${Math.max(2, Math.round(100 * (x.down + x.up) / max))}%"></i></span>`;
    if (x.hostId) { row.style.cursor = "pointer"; row.title = "Show this device"; row.onclick = () => jumpToHost(x.hostId); }
    body.appendChild(row);
    body.appendChild(fwDestBlock(x, d));
  }
  const more = d.count > d.rows.length ? `The busiest ${d.rows.length} of ${d.count}. ` : "";
  const gaps = d.days > 1 && d.daysKept < d.days ? `Only ${d.daysKept} of the last ${d.days} days have been kept; a day BAMF wasn't reading isn't counted. ` : "";
  $("fwCountriesNote").textContent = more + gaps + "Sent is what the device uploaded. Devices you leave out under Settings are not shown.";
  fwCountriesExportLink(d);
}
// ---- where it went
// Under each device and country, a button that asks Firewalla for that device's flows to that country and lists the places they went, with what was
// sent and how much of it was blocked. Read when asked, held a few minutes, never stored. The card redraws often, so what is open and what came back
// lives here, not in the rows.
const fwDestState = {};
const FW_DEST_HOLD_MS = 5 * 60 * 1000;
// The panel reads the span the card is showing: today, 7 days or 30. (The server still takes 2, yesterday and today, for pages from before.)
const fwDestSpan = d => (d.days === 7 || d.days === 30 ? d.days : 1);
// How a span reads in a sentence ("... went today") and at the start of one ("Today: ...").
const FW_DEST_SPAN = { 1: ["today", "Today"], 2: ["yesterday and today", "Yesterday and today"], 7: ["in the last 7 days", "The last 7 days"], 30: ["in the last 30 days", "The last 30 days"] };
const fwDestWhen = t => new Date(t).toLocaleString(undefined, { day: "numeric", month: "short", hour: "numeric", minute: "2-digit" });
const fwDestDay = t => new Date(t).toLocaleDateString(undefined, { day: "numeric", month: "short" });
const fwDestKey = (x, d) => `${x.mac}|${x.region}|${fwDestSpan(d)}`;
// A share (0 to 1) as the panel says it: "58%", "<1%" for something there but small, "0%" for nothing.
const fwShare = s => { const p = (s || 0) * 100; return p <= 0 ? "0%" : p < 1 ? "<1%" : Math.round(p) + "%"; };
// The panel's two views of the same read: the places it went, or the ports it used.
function fwDestPorts(r) {
  const ports = r.ports || [];
  const row = (title, sub, conns, bytes, blocked) =>
    `<div class="dest-row"><span class="nm" title="${esc(title)}">${esc(title)}${sub ? `<small>${esc(sub)}</small>` : ""}</span>` +
    `<span class="amt" title="${esc(conns.text)} of the connections, ${esc(bytes.text)} of the traffic">${esc(conns.text)} \u00b7 ${esc(bytes.text)}</span>${blocked}</div>`;
  const flag = (b, n) => b ? `<span class="dest-blocked">${b === n ? "all blocked" : `${b} of ${n} blocked`}</span>` : "";
  const lines = ports.map(p => {
    const name = p.port ? `${(p.protocol || "").toUpperCase()} ${p.port}`.trim() : (p.protocol ? p.protocol.toUpperCase() : "No port");
    const sub = [p.name, `${p.connections.toLocaleString()} connection${p.connections === 1 ? "" : "s"}`, fmtBytes(p.up + p.down)].filter(Boolean).join(" \u00b7 ");
    return row(name, sub, { text: fwShare(p.connectionShare) }, { text: fwShare(p.byteShare) }, flag(p.blocked, p.connections));
  });
  const o = r.portsOther;
  if (o) lines.push(row(`${o.ports.toLocaleString()} other port${o.ports === 1 ? "" : "s"}`, `${o.connections.toLocaleString()} connection${o.connections === 1 ? "" : "s"} \u00b7 ${fmtBytes(o.up + o.down)}`, { text: fwShare(o.connectionShare) }, { text: fwShare(o.byteShare) }, flag(o.blocked, o.connections)));
  const head = `<div class="dest-head" aria-hidden="true"><span>Port</span><span>connections \u00b7 traffic</span></div>`;
  return `<div class="watch-note">Shares are of the connections, and of the bytes sent and received.</div>${head}${lines.join("")}`;
}
function fwDestBody(st, x, d) {
  if (st.loading) return `<div class="watch-note">Asking Firewalla\u2026${fwDestSpan(d) > 2 ? " A longer range can take a few seconds." : ""}</div>`;
  if (st.error) return `<div class="watch-note">${esc(st.error)} <button type="button" class="toggle" data-act="retry">Try again</button></div>`;
  const r = st.data;
  if (!r) return "";
  const [span, lead] = FW_DEST_SPAN[r.days] || FW_DEST_SPAN[1];
  if (!r.matched) return `<div class="watch-note">${r.scanned
    ? `Firewalla sent ${r.scanned.toLocaleString()} flows, but none were ${esc(x.name)}'s to ${esc(r.country)}, so it may not filter flows this way. Tell the developer.`
    : `Firewalla has no flows from ${esc(x.name)} to ${esc(r.country)} ${span}. It may keep less history than that.`}</div>`;
  const placeCount = r.count === 1 ? "1 place" : `${r.count.toLocaleString()} places`;
  const blocked = r.blocked ? `<b>${r.blocked.toLocaleString()} blocked</b>, ${(r.connections - r.blocked).toLocaleString()} allowed.` : "None blocked.";
  // A read that was cut off says how far back it got and, when BAMF's own daily totals allow, how much of the period it covers. One that wasn't says
  // where Firewalla's flows start if that is later than the span, which is how much history it keeps.
  const reach = r.oldest ? `, back to ${fwDestWhen(r.oldest)}` : "";
  const covers = r.truncated && r.periodUp > 0 && r.periodUp >= r.up ? ` They cover ${fmtBytes(r.up)} of the ${fmtBytes(r.periodUp)} sent ${span}.` : "";
  const starts = !r.truncated && r.oldest && r.days > 2 && new Date(r.oldest) - new Date(r.from + "T00:00:00") > 864e5 ? ` Firewalla's flows here start on ${fwDestDay(r.oldest)}.` : "";
  const notes = (r.truncated ? ` Only the newest ${r.scanned.toLocaleString()} flows were read${reach}; older ones aren't here.${covers}` : starts) + (r.count > r.rows.length ? ` The busiest ${r.rows.length} of ${r.count.toLocaleString()} places.` : "");
  const places = r.rows.map(p => {
    const where = p.host || p.ip || "unknown";
    const sub = [p.host ? p.ip : "", [p.port ? ":" + p.port : "", p.protocol ? " " + p.protocol.toUpperCase() : ""].join("").trim()].filter(Boolean).join(" \u00b7 ");
    const flag = p.blocked ? `<span class="dest-blocked">${p.blocked === p.connections ? "all blocked" : `${p.blocked} of ${p.connections} blocked`}</span>` : "";
    return `<div class="dest-row"><span class="nm" title="${esc(where)}">${esc(where)}${sub ? `<small>${esc(sub)}</small>` : ""}</span>` +
      `<span class="amt" title="Sent ${fmtBytes(p.up)} \u00b7 received ${fmtBytes(p.down)}">\u2191 ${fmtBytes(p.up)} \u2193 ${fmtBytes(p.down)}</span>${flag}</div>`;
  }).join("");
  const byPort = st.view === "ports" && !!r.ports;
  const head = `<div class="watch-note">${lead}: ${r.connections.toLocaleString()} connection${r.connections === 1 ? "" : "s"} to ${placeCount}, ${fmtBytes(r.up)} sent, ${fmtBytes(r.down)} received. ${blocked}${notes}</div>`;
  // The switch needs the ports, which a server from before this view doesn't send.
  const sw = r.ports ? `<div class="dest-switch" role="group" aria-label="Show this traffic by"><button type="button" class="toggle" data-act="view" data-view="places" aria-pressed="${!byPort}">Places</button><button type="button" class="toggle" data-act="view" data-view="ports" aria-pressed="${byPort}">Ports</button></div>` : "";
  const link = `/api/firewalls/countries/destinations/export?mac=${encodeURIComponent(x.mac)}&region=${encodeURIComponent(x.region)}&days=${fwDestSpan(d)}&view=${byPort ? "ports" : "places"}`;
  const cut = r.truncated ? ` (newest ${r.scanned.toLocaleString()} flows)` : "";
  const dl = `<div class="dest-download"><a class="toggle" href="${link}" download>Download the ${byPort ? "ports" : "places"} as CSV${cut}</a></div>`;
  return head + sw + (byPort ? fwDestPorts(r) : places) + dl;
}
function fwDestBlock(x, d) {
  const key = fwDestKey(x, d), st = fwDestState[key] || {};
  const el = document.createElement("div");
  el.className = "fwt-dest";
  el.dataset.destKey = key;
  const label = st.loading ? "Asking Firewalla\u2026" : st.open ? "Hide" : "Where did it go?";
  el.innerHTML = `<button type="button" class="toggle" data-act="toggle" aria-expanded="${!!st.open}" aria-label="${esc(st.open ? "Hide" : "Show")} where ${esc(x.name)}'s traffic to ${esc(x.country)} went"${st.loading ? " disabled" : ""}>${label}</button>` +
    (st.open ? `<div class="fwt-dest-body" aria-live="polite">${fwDestBody(st, x, d)}</div>` : "");
  el.onclick = e => {
    const b = e.target && e.target.closest ? e.target.closest("button") : null;
    if (!b) return;
    if (b.dataset.act === "retry") return loadFwDest(x, d);
    if (b.dataset.act === "view") {
      st.view = b.dataset.view === "ports" ? "ports" : "places";
      renderFwCountriesCard();
      // The card is drawn again from scratch, so put the keyboard back on the button that was pressed.
      [...document.querySelectorAll(".fwt-dest")].find(n => n.dataset.destKey === key)?.querySelector(`[data-view="${st.view}"]`)?.focus();
      return;
    }
    if (st.open) { st.open = false; renderFwCountriesCard(); return; }
    if (st.data && Date.now() - st.at < FW_DEST_HOLD_MS) { st.open = true; renderFwCountriesCard(); return; }
    loadFwDest(x, d);
  };
  return el;
}
async function loadFwDest(x, d) {
  const st = fwDestState[fwDestKey(x, d)] ??= {};
  Object.assign(st, { open: true, loading: true, error: "" });
  renderFwCountriesCard();
  try {
    const r = await fetch(`/api/firewalls/countries/destinations?mac=${encodeURIComponent(x.mac)}&region=${encodeURIComponent(x.region)}&days=${fwDestSpan(d)}`);
    const j = await r.json().catch(() => ({}));
    if (r.ok) { st.data = j; st.at = Date.now(); } else st.error = j.error || "Couldn't ask Firewalla.";
  } catch { st.error = "Couldn't reach BAMF. Check that it is running and try again."; }
  st.loading = false;
  renderFwCountriesCard();
}
// The download is a row for each device, country and day in the range the buttons are on; nothing to download, nothing offered.
function fwCountriesExportLink(d) {
  const link = $("fwCountriesExport");
  if (!link) return;
  link.hidden = !d || !d.at || !d.count;
  link.href = "/api/firewalls/countries/export?days=" + (d ? d.days : 1);
  link.textContent = d && d.days > 1 ? `Download the last ${d.days} days as CSV` : "Download today as CSV";
}
{
  const range = $("fwCountriesRange");
  if (range) for (const b of range.querySelectorAll("button")) b.onclick = () => setFwCountriesDays(+b.dataset.days);
}

// ---- Alarms (Firewalla) ----
// Every alarm BAMF read from Firewalla, told or held back as a repeat, for the days it keeps (30). Only there while the history is switched on.
const FW_ALARM_KEY = "bamf-fw-alarms-days";
const FW_ALARM_BADGE = {
  told: ["Told", "BAMF sent an alert for this alarm."],
  held: ["Held back", "A repeat of an alarm already told today for the same device and destination, so no alert was sent."],
  earlier: ["Earlier", "Already there when BAMF started reading alarms, so no alert and no device is known."],
};
function fwAlarmDaysSaved() { try { const n = +localStorage.getItem(FW_ALARM_KEY); return FW_RANGES.includes(n) ? n : 1; } catch { return 1; } }
fwAlarmsDays = fwAlarmDaysSaved();
async function loadFwAlarms() {
  fwAlarmsState = "loading";
  if (fwAlarmsCache) renderFwAlarmsCard();
  try {
    const r = await fetch("/api/firewalls/alarms?days=" + fwAlarmsDays);
    if (r.ok) { fwAlarmsCache = await r.json(); fwAlarmsState = ""; }
    else if (r.status === 409) { fwAlarmsCache = null; fwAlarmsState = ""; }          // the history is off
    else fwAlarmsState = "failed";
  } catch { fwAlarmsState = "failed"; }
  renderFwAlarmsCard();
}
function setFwAlarmsDays(n) {
  if (!FW_RANGES.includes(n) || n === fwAlarmsDays) return;
  fwAlarmsDays = n;
  try { localStorage.setItem(FW_ALARM_KEY, String(n)); } catch { /* private window */ }
  loadFwAlarms();
}
function renderFwAlarmsCard() {
  const card = $("fwAlarmsCard"), body = $("fwAlarmsBody"), d = fwAlarmsCache;
  if (!card || !body) return;
  card.hidden = !d;
  if (card.hidden) return;
  body.innerHTML = "";
  for (const b of $("fwAlarmsRange").querySelectorAll("button")) b.setAttribute("aria-pressed", String(+b.dataset.days === d.days));
  $("fwAlarmsTitle").textContent = d.days === 1 ? "Firewalla alarms, today" : `Firewalla alarms, last ${d.days} days`;
  const link = $("fwAlarmsExport");
  link.hidden = !d.total;
  link.href = "/api/firewalls/alarms/export?days=" + d.days;
  link.textContent = d.days > 1 ? `Download the last ${d.days} days as CSV` : "Download today as CSV";
  const held = d.rows.filter(x => x.status === "held").length;
  $("fwAlarmsSub").textContent = fwAlarmsState === "loading" ? "Loading\u2026" : d.total
    ? `${d.total} alarm${d.total === 1 ? "" : "s"} ${d.days === 1 ? "today" : `in the last ${d.days} days`}${d.quiet ? `, ${held} held back as repeats` : ""}.`
    : `No alarms ${d.days === 1 ? "today" : `in the last ${d.days} days`}. Alarms appear here as BAMF reads them from Firewalla, from the moment the history was switched on.`;
  for (const x of d.rows) {
    const [label, why] = FW_ALARM_BADGE[x.status] || [x.status, ""];
    const where = x.remote ? ` \u00b7 to ${x.remote}${x.region ? " (" + (x.regionName || x.region) + ")" : ""}` : "";
    const row = document.createElement("div");
    row.className = "fwa";
    row.title = x.message || "";
    row.innerHTML = `<div class="fwa-top"><span class="fwa-title">${esc(x.title)} <span class="tag-chip" title="${esc(why)}">${esc(label)}</span></span>` +
      `<span class="fwa-when" title="${esc(x.at)}">${esc(new Date(x.at).toLocaleString([], { month: "short", day: "numeric", hour: "numeric", minute: "2-digit" }))}</span></div>` +
      `<div class="fwa-sub">${esc(x.who || (x.status === "earlier" ? "Device not looked up" : "Device unknown"))}${esc(where)}</div>`;
    body.appendChild(row);
  }
  $("fwAlarmsNote").textContent = (d.total > d.shown ? `The newest ${d.shown} of ${d.total}. ` : "") +
    (fwAlarmsState === "failed" ? "Couldn't reach BAMF just now, so this may be out of date. " : "") +
    `Kept for ${d.keptDays} days. Hover an alarm for Firewalla's message.`;
}
{
  const range = $("fwAlarmsRange");
  if (range) for (const b of range.querySelectorAll("button")) b.onclick = () => setFwAlarmsDays(+b.dataset.days);
}

// ---- DNS filter (Pi-hole, AdGuard Home or NextDNS) ----
// What the filter says each device asked and had blocked over the last day. Only there when the reader is switched on.
function renderDnsFilterCard() {
  const card = $("dnsFilterCard"), body = $("dnsFilterBody"), d = dnsFilterCache;
  if (!card || !body) return;
  card.hidden = !d || !d.enabled;
  if (card.hidden) return;
  const l = d.last, name = d.provider === "adguard" ? "AdGuard Home" : d.provider === "nextdns" ? "NextDNS" : "Pi-hole";
  $("dnsFilterSub").textContent = !l ? `Waiting for the first read from ${name}.`
    : `${name}: ${l.total.toLocaleString()} lookups in the last day, ${l.blocked.toLocaleString()} blocked (${l.percent}%). Read ${fmtAgo(l.at)}.` + (l.error ? ` The last try failed: ${l.error}` : "");
  // The card is drawn again whenever it is read; a button that had the keyboard keeps it.
  const keep = typeof document !== "undefined" && document.activeElement && document.activeElement.dataset ? document.activeElement.dataset.key : null;
  const clients = ((l && l.clients) || []).filter(c => !c.viaLog), behind = ((l && l.clients) || []).filter(c => c.viaLog);
  const shown = clients.slice(0, 12);
  body.innerHTML = shown.length ? shown.map(c => {
    const pct = c.queries ? Math.round(100 * c.blocked / c.queries) : 0;
    // The router's own row, when the router's log gave some to devices: what is left of its blocked count can be looked at.
    const lg = l && l.log, left = lg ? (lg.several || 0) + (lg.notFound || 0) + (lg.before || 0) : 0;
    const isRouter = !!(d.clientLog && d.clientLog.on && lg && !lg.error && left > 0 && c.blocked > 0 && String(c.name).toLowerCase() === String(lg.gateway).toLowerCase());
    const blocked = isRouter
      ? `<button type="button" class="blk-btn" data-unattr data-key="unattr-open" aria-expanded="${!!dnsUnattr}" title="${dnsUnattr ? "Hide" : "Show"} the blocked lookups that no device could be given">${Number(c.blocked).toLocaleString()} blocked<i aria-hidden="true">${dnsUnattr ? "\u25be" : "\u25b8"}</i></button>${c.queries ? ` (${pct}%)` : ""}`
      : `${Number(c.blocked).toLocaleString()} blocked${c.queries ? ` (${pct}%)` : ""}`;
    return `<div class="health-row bypass-row"${c.hostId ? ` data-host="${c.hostId}" style="cursor:pointer" title="Show this device"` : ""}><span>${esc(c.name || c.ip)}${c.name && c.ip ? `<small> ${esc(c.ip)}</small>` : ""}</span><span>${Number(c.queries).toLocaleString()} lookups · ${blocked}</span></div>` +
      (isRouter ? dnsUnattrPanelHtml(c.name || c.ip) : "");
  }).join("") + (clients.length > shown.length ? `<div class="watch-note">And ${clients.length - shown.length} more.</div>` : "")
    : `<div class="watch-note">${l ? "It hasn't answered any lookups yet." : ""}</div>`;
  // A count made from a sample of the newest blocks says so, or the devices' blocks would look as if they should add up to the total.
  if (l && l.approximate && clients.length) body.innerHTML += `<div class="watch-note">Each device's blocked count is from the newest 1,000 blocked lookups, so on a busy day they add up to less than the ${Number(l.blocked).toLocaleString()} blocked in all.</div>`;
  if (l && l.log) body.innerHTML += dnsLogHtml(l.log, behind);
  const domains = (l && l.domains) || [];
  if (domains.length) body.innerHTML += `<div class="watch-note">Blocked most${d.provider === "nextdns" ? " (of the newest 1,000 blocked lookups)" : ""}:</div>` + domains.map(x => `<div class="health-row"><span>${esc(x.domain)}${x.reason ? `<small> ${esc(x.reason)}</small>` : ""}</span><span>${Number(x.count).toLocaleString()} blocked</span></div>`).join("");
  body.querySelectorAll("[data-host]").forEach(r => r.onclick = () => jumpToHost(Number(r.dataset.host)));
  // Their buttons sit inside a row that opens the device, so they must not also do that.
  body.querySelectorAll("[data-blocks]").forEach(b => b.onclick = e => { e.stopPropagation(); toggleDnsBlocks(b.dataset.mac, b.dataset.ip); });
  body.querySelectorAll("[data-blocks-retry]").forEach(b => b.onclick = e => { e.stopPropagation(); loadDnsBlocks(b.dataset.mac, b.dataset.ip); });
  body.querySelectorAll("[data-unattr]").forEach(b => b.onclick = e => { e.stopPropagation(); toggleDnsUnattr(); });
  body.querySelectorAll("[data-unattr-retry]").forEach(b => b.onclick = e => { e.stopPropagation(); loadDnsUnattr(); });
  if (keep && body.querySelector) { const again = body.querySelector(`[data-key="${CSS.escape(keep)}"]`); if (again && again.focus) again.focus(); }
}

// What the router's own DNS log made of the blocks that reach NextDNS under the router's one name: the devices that asked, and what could not be given to one.
// Every blocked lookup is in exactly one place, so these add up to the router's own count.
function dnsLogHtml(lg, rows) {
  const n = v => Number(v).toLocaleString();
  if (lg.error) return `<div class="watch-note">The router's DNS log couldn't be used: ${esc(lg.error)}</div>`;
  const total = lg.attributed + lg.several + lg.notFound + lg.before;
  let h = `<div class="watch-note">Behind ${esc(lg.gateway)}, by your router's DNS log (${n(lg.attributed)} of ${n(total)}${lg.capped ? "+" : ""} blocked lookups matched to the device that asked):</div>`;
  const shown = rows.slice(0, 12);
  h += shown.length ? shown.map(c => {
    const sub = c.mac && c.name !== c.mac ? c.mac : c.ip && c.name !== c.ip ? c.ip : "";
    const label = c.name || c.mac || c.ip, key = dnsBlocksKey(c.mac, c.ip), open = !!dnsBlocksOpen[key];
    return `<div class="health-row bypass-row dnslog-row"${c.hostId ? ` data-host="${c.hostId}" style="cursor:pointer" title="Show this device"` : ""}><span>${esc(label)}${sub ? `<small> ${esc(sub)}</small>` : ""}</span>` +
      `<button type="button" class="blk-btn" data-blocks data-key="${esc(key)}" data-mac="${esc(c.mac || "")}" data-ip="${esc(c.ip || "")}" aria-expanded="${open}" title="${open ? "Hide" : "Show"} the blocked lookups of ${esc(label)}">${n(c.blocked)} blocked${c.domains ? `<span class="blk-doms"> \u00b7 ${n(c.domains)}${c.domainsPartial ? "+" : ""} ${c.domains === 1 ? "domain" : "domains"}</span>` : ""}<i aria-hidden="true">${open ? "\u25be" : "\u25b8"}</i></button></div>` +
      dnsBlocksPanelHtml(c.mac || "", c.ip || "", label);
  }).join("") + (rows.length > shown.length ? `<div class="watch-note">And ${rows.length - shown.length} more.</div>` : "") +
    `<div class="watch-note"><a class="blk-csv" href="/api/dns-filter/blocks/export" download title="Every lookup held for these devices, for a spreadsheet or a script">Download all devices as CSV</a></div>`
    : `<div class="watch-note">None matched yet.</div>`;
  const rest = [], one = (v, a, b) => v === 1 ? a : b;
  if (lg.several) rest.push(`${n(lg.several)} ${one(lg.several, "was", "were")} asked for by more than one device at that moment, so which one is not known`);
  if (lg.notFound) rest.push(`${n(lg.notFound)} ${one(lg.notFound, "isn't", "aren't")} in the log`);
  if (lg.before) rest.push(`${n(lg.before)} ${one(lg.before, "is", "are")} older than the log${lg.since ? `, which begins ${fmtAgo(lg.since)}` : ""}`);
  if (rest.length) h += `<div class="watch-note">The rest stay with ${esc(lg.gateway)}: ${rest.join("; ")}.</div>`;
  if (lg.capped) h += `<div class="watch-note">BAMF reads up to 10,000 of a day's blocked lookups, and there were more: the extra stay with ${esc(lg.gateway)}.</div>`;
  if (lg.archiveError) h += `<div class="watch-note">The folder of older log files couldn't be read: ${esc(lg.archiveError)}</div>`;
  else if (lg.gaps) h += `<div class="watch-note">Your router starts a new log file every few minutes, so what was asked in between may be missing. Give BAMF the folder where it keeps the older files, in Settings, to fill that in.</div>`;
  return h;
}

// ---- What a device had blocked, lookup by lookup (from the router's own DNS log) ----
// The blocked count on a device found through the router's log is made of lookups that exactly one device asked for. This lists them: when, the name, its type and
// what blocked it. The same list is in the device's History. Nothing is kept by the browser but what is open; BAMF keeps the lookups in memory only.
let dnsBlocksOpen = {};      // client (MAC address, else IP address) -> { state: "loading" | "error" | "ok", data }
const dnsBlocksKey = (mac, ip) => mac || ip || "";
const dnsBlocksUrl = (mac, ip) => "/api/dns-filter/blocks?" + new URLSearchParams({ mac: mac || "", ip: ip || "" }).toString();
const dnsUnattrUrl = "/api/dns-filter/blocks/unattributed", dnsUnattrExportUrl = "/api/dns-filter/blocks/unattributed/export";
const dnsBlocksExportUrl = (mac, ip) => "/api/dns-filter/blocks/export?" + new URLSearchParams({ mac: mac || "", ip: ip || "" }).toString();

// How the list is shown is kept by the browser: the chronological list (the default) or the lookups grouped by domain, and how the groups are sorted.
const DNS_BLK_VIEW_KEY = "bamf-dns-blocks-view", DNS_BLK_SORT_KEY = "bamf-dns-blocks-sort";
const DNS_BLK_SORTS = [["count", "Most lookups"], ["name", "Name A\u2013Z"], ["recent", "Most recent"]];
let dnsBlocksDomOpen = {};   // "device|domain" -> true while a domain's own lookups are showing
function dnsBlocksView() { try { return localStorage.getItem(DNS_BLK_VIEW_KEY) === "domain" ? "domain" : "time"; } catch { return "time"; } }
function dnsBlocksSort() { try { const s = localStorage.getItem(DNS_BLK_SORT_KEY); return DNS_BLK_SORTS.some(x => x[0] === s) ? s : "count"; } catch { return "count"; } }
const dnsDomainKey = name => String(name).trim().replace(/\.$/, "").toLowerCase();   // the server counts names the same way

// The lookups of one device, one entry per name: A and AAAA for a name are one entry that says how many of each. Sorted as asked.
function groupBlockedByDomain(events, sort) {
  const by = new Map();
  for (const e of events) {
    const k = dnsDomainKey(e.domain), ms = Date.parse(e.at) || 0;
    let g = by.get(k);
    if (!g) by.set(k, g = { domain: k, count: 0, firstMs: ms, lastMs: ms, first: e.at, last: e.at, types: new Map(), reasons: new Set(), events: [] });
    g.count++; g.events.push(e);
    if (ms < g.firstMs) { g.firstMs = ms; g.first = e.at; }
    if (ms > g.lastMs) { g.lastMs = ms; g.last = e.at; }
    const t = e.type || "?"; g.types.set(t, (g.types.get(t) || 0) + 1);
    if (e.reason) g.reasons.add(e.reason);
  }
  const byName = (x, y) => x.domain < y.domain ? -1 : x.domain > y.domain ? 1 : 0;
  const order = sort === "name" ? byName : sort === "recent" ? (x, y) => y.lastMs - x.lastMs || byName(x, y) : (x, y) => y.count - x.count || y.lastMs - x.lastMs || byName(x, y);
  return [...by.values()].sort(order);
}

// The list itself, for a read BAMF answered. Shared by the Activity card and a device's History. mac and ip say which device it is.
function dnsBlocksListHtml(d, mac, ip) {
  const n = v => Number(v).toLocaleString();
  if (!d.on) return `<div class="watch-note">The router's DNS log is off, so there is nothing to list.</div>`;
  if (!d.events.length) return `<div class="watch-note">Nothing to list yet. BAMF reads the filter every few minutes, and a lookup is listed only when exactly one device asked for it.</div>`;
  const when = iso => new Date(iso).toLocaleString([], { month: "short", day: "numeric", hour: "numeric", minute: "2-digit", second: "2-digit" });
  const why = e => e.reason ? esc(e.reason) + (e.more ? ` <small>+${n(e.more)} more</small>` : "") : `<small>no reason given</small>`;
  const lookup = e => `<div class="blk-row"><span class="blk-when">${esc(when(e.at))}</span><span class="blk-dom">${esc(e.domain)}</span><span class="blk-type">${esc(e.type || "?")}</span><span class="blk-why">${why(e)}</span></div>`;
  const key = dnsBlocksKey(mac, ip), view = dnsBlocksView(), sort = dnsBlocksSort();
  const groups = groupBlockedByDomain(d.events, sort), doms = groups.length;
  const one = (v, a, b) => v === 1 ? a : b;
  const tab = (id, label) => `<button type="button" class="blk-tab" data-blk-view="${id}" data-key="blk-view-${id}" aria-pressed="${view === id}">${label}</button>`;
  const bar = `<div class="blk-bar"><div class="blk-seg" role="group" aria-label="How to list the lookups">${tab("time", "Newest first")}${tab("domain", "By domain")}</div>` +
    (view === "domain" ? `<label class="blk-sort">Sort by <select data-blk-sort data-key="blk-sort">${DNS_BLK_SORTS.map(([id, label]) => `<option value="${id}"${id === sort ? " selected" : ""}>${label}</option>`).join("")}</select></label>` : "") +
    (key ? `<a class="blk-csv" href="${esc(dnsBlocksExportUrl(mac, ip))}" download title="Every lookup listed here, for a spreadsheet or a script">Download CSV</a>` : "") + `</div>`;
  let body, label;
  if (view === "domain") {
    label = "Blocked lookups by domain";
    body = groups.map(g => {
      const id = key + "|" + g.domain, open = !!dnsBlocksDomOpen[id];
      const types = [...g.types].sort((x, y) => y[1] - x[1] || (x[0] < y[0] ? -1 : 1)).map(([t, c]) => `${esc(t)}${g.types.size > 1 ? ` \u00d7${n(c)}` : ""}`).join(", ");
      const span = g.count === 1 ? esc(when(g.last)) : `first ${esc(when(g.first))}, last ${esc(when(g.last))}`;
      const reasons = g.reasons.size ? esc([...g.reasons].join(", ")) : `<small>no reason given</small>`;
      return `<div class="blk-grp"><button type="button" class="blk-gbtn" data-blk-dom="${esc(id)}" data-key="blk-dom-${esc(id)}" aria-expanded="${open}" title="${open ? "Hide" : "Show"} the ${n(g.count)} ${one(g.count, "lookup", "lookups")} of ${esc(g.domain)}">` +
        `<span class="blk-gdom">${esc(g.domain)}</span><span class="blk-n">${n(g.count)} ${one(g.count, "lookup", "lookups")}</span><i aria-hidden="true">${open ? "\u25be" : "\u25b8"}</i></button>` +
        `<div class="blk-meta"><span>${types}</span><span>${span}</span><span>${reasons}</span></div>` +
        (open ? `<div class="blk-sub">${g.events.map(lookup).join("")}</div>` : "") + `</div>`;
    }).join("");
  } else {
    label = "Blocked lookups, newest first";
    body = d.events.map(lookup).join("");
  }
  const count = d.blocked > d.events.length ? `The newest ${n(d.events.length)} of ${n(d.blocked)} blocked lookups` : `${n(d.events.length)} blocked ${one(d.events.length, "lookup", "lookups")}`;
  return `<div class="blk-note">${count}, ${n(doms)} distinct ${one(doms, "domain", "domains")}. Only lookups that exactly one device asked for are listed. Read ${esc(fmtAgo(d.asOf))}.</div>` + bar +
    `<div class="blk-scroll" tabindex="0" role="region" aria-label="${label}">${body}</div>`;
}

// What the buttons above the list do. They are in the Activity card and in a device's History, and both are drawn again from what they already have.
// Each has a data-key, which is how the card gives the keyboard back to a button after it is redrawn.
function dnsBlocksRedraw(focus) {
  renderDnsFilterCard();
  if (typeof render === "function") render();
  // The same list can be in the Activity card and in a History at once; the one that can be seen is the one that had the keyboard.
  if (focus && typeof document !== "undefined" && document.querySelectorAll) { const el = [...document.querySelectorAll(focus)].find(x => x.offsetParent !== null); if (el && el.focus) el.focus(); }
}
function dnsBlocksControl(ev) {
  const t = ev.target && ev.target.closest ? ev.target.closest("[data-blk-view],[data-blk-sort],[data-blk-dom],[data-unattr-filter]") : null;
  if (!t) return;
  ev.stopPropagation();       // they sit inside rows that open the device
  if (t.dataset.unattrFilter !== undefined) {
    if (ev.type !== "click") return;
    dnsUnattrFilter = t.dataset.unattrFilter;
    dnsBlocksRedraw(`[data-key="unattr-filter-${t.dataset.unattrFilter}"]`);
  } else if (t.dataset.blkView !== undefined) {
    if (ev.type !== "click") return;
    try { localStorage.setItem(DNS_BLK_VIEW_KEY, t.dataset.blkView); } catch { /* private window: it lasts until the page is closed */ }
    dnsBlocksRedraw(`[data-key="blk-view-${t.dataset.blkView}"]`);
  } else if (t.dataset.blkDom !== undefined) {
    if (ev.type !== "click") return;
    const id = t.dataset.blkDom;
    if (dnsBlocksDomOpen[id]) delete dnsBlocksDomOpen[id]; else dnsBlocksDomOpen[id] = true;
    dnsBlocksRedraw(`[data-key="${CSS.escape("blk-dom-" + id)}"]`);
  } else if (ev.type === "change") {
    try { localStorage.setItem(DNS_BLK_SORT_KEY, t.value); } catch { /* as above */ }
    dnsBlocksRedraw('[data-key="blk-sort"]');
  }
}
if (typeof document !== "undefined" && document.addEventListener) { document.addEventListener("click", dnsBlocksControl, true); document.addEventListener("change", dnsBlocksControl, true); }

// One row's open list on the Activity card, with the states it passes through.
function dnsBlocksPanelHtml(mac, ip, name) {
  const st = dnsBlocksOpen[dnsBlocksKey(mac, ip)];
  if (!st) return "";
  const retry = `<button type="button" class="toggle" data-blocks-retry data-mac="${esc(mac)}" data-ip="${esc(ip)}">Try again</button>`;
  const inner = st.state === "loading" ? `<div class="watch-note" role="status">Loading what ${esc(name)} had blocked…</div>`
    : st.state === "error" ? `<div class="watch-note" role="alert">Couldn't load that: BAMF didn't answer. ${retry}</div>`
    : dnsBlocksListHtml(st.data, mac, ip);
  return `<div class="blk-list" id="blk-${esc(dnsBlocksKey(mac, ip).replace(/[^A-Za-z0-9]/g, "-"))}">${inner}</div>`;
}

async function loadDnsBlocks(mac, ip) {
  const key = dnsBlocksKey(mac, ip);
  dnsBlocksOpen[key] = { state: "loading" };
  renderDnsFilterCard();
  try {
    const r = await fetch(dnsBlocksUrl(mac, ip));
    if (!r.ok) throw new Error(String(r.status));
    if (dnsBlocksOpen[key]) dnsBlocksOpen[key] = { state: "ok", data: await r.json() };
  } catch { if (dnsBlocksOpen[key]) dnsBlocksOpen[key] = { state: "error" }; }
  renderDnsFilterCard();
}

function toggleDnsBlocks(mac, ip) {
  const key = dnsBlocksKey(mac, ip);
  if (dnsBlocksOpen[key]) { delete dnsBlocksOpen[key]; renderDnsFilterCard(); return; }
  loadDnsBlocks(mac, ip);
}

// A device's History: the same list, when the router's log is on and it has had blocks.
function dnsBlocksHistoryHtml(d, mac, ip) {
  if (!d || !d.on || !d.events || !d.events.length) return "";
  return `<div class="history-sub">Blocked by your DNS filter<span class="pz-note">${Number(d.blocked).toLocaleString()} in the last day</span></div><div class="blk-hist">${dnsBlocksListHtml(d, mac, ip)}</div>`;
}

// ---- The blocked lookups the router's log couldn't give to one device ----
// The router's own blocked count is what is left after the devices were given theirs. This lists it: when, the name, its type, what blocked it, why it
// wasn't given to a device, and for "several devices asked", which devices could have. Memory only; the same read as the card.
const DNS_WHY = {
  several: ["Several devices asked", "More than one device asked for that name at that moment, so which of them was blocked isn't known. The ones that could have asked are named on each line."],
  notfound: ["Not in the router's log", "The router's log has no question for that name around then. It may have come from the router itself, or from a moment the log is missing."],
  before: ["Older than the log", "Asked before the first line of the log BAMF has, so nothing can be said about who asked."],
};
const DNS_WHY_TAB = { several: "Several devices", notfound: "Not in log", before: "Older than log" };   // short, for the tabs
let dnsUnattr = null;                // null while closed, else { state: "loading" | "error" | "ok", data }
let dnsUnattrFilter = "all";         // all, or one of the reasons above

function dnsUnattrListHtml(d) {
  const n = v => Number(v).toLocaleString();
  if (!d.on) return `<div class="watch-note">The router's DNS log is off, so there is nothing to list.</div>`;
  if (!d.events.length) return `<div class="watch-note">Nothing to list yet. BAMF reads the filter every few minutes; this lists the blocked lookups the log couldn't give to one device.</div>`;
  const when = iso => new Date(iso).toLocaleString([], { month: "short", day: "numeric", hour: "numeric", minute: "2-digit", second: "2-digit" });
  const count = { several: 0, notfound: 0, before: 0 };
  for (const e of d.events) count[e.why] = (count[e.why] || 0) + 1;
  const filter = dnsUnattrFilter !== "all" && count[dnsUnattrFilter] ? dnsUnattrFilter : "all";
  const shown = filter === "all" ? d.events : d.events.filter(e => e.why === filter);
  const tab = (id, label, c) => `<button type="button" class="blk-tab" data-unattr-filter="${id}" data-key="unattr-filter-${id}" aria-pressed="${filter === id}">${label} <span class="blk-n">${n(c)}</span></button>`;
  const bar = `<div class="blk-bar"><div class="blk-seg" role="group" aria-label="Which of these to show">${tab("all", "All", d.events.length)}` +
    Object.keys(DNS_WHY).filter(k => count[k]).map(k => tab(k, DNS_WHY_TAB[k], count[k])).join("") + `</div>` +
    `<a class="blk-csv" href="${dnsUnattrExportUrl}" download title="Every lookup listed here, with why and who could have asked, for a spreadsheet or a script">Download CSV</a></div>`;
  const total = (d.totals.several || 0) + (d.totals.notFound || 0) + (d.totals.before || 0);
  const lead = total > d.held ? `The newest ${n(d.held)} of ${n(total)} blocked lookups` : `${n(d.held)} blocked ${d.held === 1 ? "lookup" : "lookups"}`;
  const rows = shown.map(e => {
    const cand = e.why === "several" && e.candidates.length
      ? `<span class="blk-cand">Could have been: ${e.candidates.map(c => { const id = [c.mac, c.ip].filter(Boolean).join(" \u00b7 "); return c.name && c.name !== c.mac && c.name !== c.ip ? `${esc(c.name)} <small>(${esc(id)})</small>` : esc(id); }).join(", ")}</span>` : "";
    return `<div class="blk-row"><span class="blk-when">${esc(when(e.at))}</span><span class="blk-dom">${esc(e.domain)}</span><span class="blk-type">${esc(e.type || "?")}</span>` +
      `<span class="blk-why">${e.reason ? esc(e.reason) + (e.more ? ` <small>+${n(e.more)} more</small>` : "") : `<small>no reason given</small>`}</span>` +
      `<span class="blk-whybadge">${esc((DNS_WHY[e.why] || [e.why])[0])}</span>${cand}</div>`;
  }).join("");
  return `<div class="blk-note">${lead} the router's log couldn't give to one device. They stay with the router. Read ${esc(fmtAgo(d.asOf))}.</div>` + bar +
    (filter !== "all" ? `<div class="blk-note blk-expl">${esc(DNS_WHY[filter][1])}</div>` : "") +
    `<div class="blk-scroll" tabindex="0" role="region" aria-label="Blocked lookups not given to a device, newest first">${rows}</div>`;
}

function dnsUnattrPanelHtml(name) {
  if (!dnsUnattr) return "";
  const retry = `<button type="button" class="toggle" data-unattr-retry>Try again</button>`;
  const inner = dnsUnattr.state === "loading" ? `<div class="watch-note" role="status">Loading what ${esc(name)} had blocked that no device could be given…</div>`
    : dnsUnattr.state === "error" ? `<div class="watch-note" role="alert">Couldn't load that: BAMF didn't answer. ${retry}</div>`
    : dnsUnattrListHtml(dnsUnattr.data);
  return `<div class="blk-list" id="blk-unattributed">${inner}</div>`;
}

async function loadDnsUnattr() {
  dnsUnattr = { state: "loading" };
  renderDnsFilterCard();
  try {
    const r = await fetch(dnsUnattrUrl);
    if (!r.ok) throw new Error(String(r.status));
    if (dnsUnattr) dnsUnattr = { state: "ok", data: await r.json() };
  } catch { if (dnsUnattr) dnsUnattr = { state: "error" }; }
  renderDnsFilterCard();
}

function toggleDnsUnattr() {
  if (dnsUnattr) { dnsUnattr = null; renderDnsFilterCard(); return; }
  loadDnsUnattr();
}

// ---- Devices that skip your DNS ----
// Which DNS servers each device has asked, against what the network hands out. Needs the traffic monitor to have heard them.
function renderBypass() {
  const card = $("bypassCard"), body = $("bypassBody");
  if (!card || !body) return;
  const b = trafficCache && trafficCache.dnsBypass;
  card.hidden = !b || !b.enabled;
  if (card.hidden) return;
  const st = (trafficCache && trafficCache.status) || {};
  const sub = $("bypassSub");
  if (!b.known) { sub.textContent = "Waiting for a DHCP check, to learn which DNS servers your network hands out. It runs by itself, or press Check now under Network services."; body.innerHTML = ""; return; }
  sub.textContent = `Your network hands out ${b.own.join(", ")}.` + (st.running ? "" : " The traffic monitor isn't running, so this is only what it heard before.");
  body.innerHTML = b.devices.length ? b.devices.map(d => `<div class="health-row bypass-row"${d.hostId ? ` data-host="${d.hostId}" style="cursor:pointer" title="Show this device"` : ""}><span>${esc(d.name)}<small> ${esc(d.ip)}</small></span><span>${d.servers.map(s => `${esc(s.ip)} <small>(${Number(s.queries).toLocaleString()} ${s.queries === 1 ? "lookup" : "lookups"})</small>`).join(", ")}</span></div>`).join("")
      + `<div class="watch-note">Not always a fault: many TVs, cameras and speakers do this. It means a filter or log on your own DNS never sees what they look up.</div>`
    : `<div class="watch-note">${st.running ? "Every device the monitor has heard is asking your own DNS." : "Nothing heard yet."} On a switched network it only hears this machine and broadcasts, unless a switch port mirrors the rest.</div>`;
  body.querySelectorAll("[data-host]").forEach(r => r.onclick = () => jumpToHost(Number(r.dataset.host)));
}

// ---- Network hygiene ----
// Findings from what BAMF already knows: the ports found open on each device
// (by any port scan, the port watch or Check now), the certificates on their
// HTTPS ports, routers that answered a UPnP search, and the ARP watch's
// alerts from the last week. Nothing here scans by itself; Check now does,
// when asked.
function loadSecurity() {
  return fetch("/api/security").then(r => r.ok ? r.json() : null).then(sec => { if (sec) securityCache = sec; return sec; }).catch(() => null);
}
const HY_ORDER = { high: 0, medium: 1, low: 2 };
let hygieneAll = false;
const HY_NOUN = { router: "a router", switch: "a switch", ap: "an access point", camera: "a camera", printer: "a printer", tv: "a TV",
  speaker: "a speaker", phone: "a phone", tablet: "a tablet", game: "a game console", iot: "a smart home device", light: "a light", plug: "a smart plug",
  streamer: "a streaming box", soundbar: "a soundbar", display: "a smart display", projector: "a projector", doorbell: "a doorbell", dome: "a camera",
  thermostat: "a thermostat", lock: "a smart lock", garage: "a garage door opener", sprinkler: "a sprinkler controller", vacuum: "a robot vacuum",
  fridge: "a fridge", washer: "an appliance", purifier: "an air purifier", ac: "an air conditioner", charger: "an EV charger", car: "a car",
  vr: "a VR headset", watch: "a watch", handheld: "a handheld console", ereader: "an e-reader", printer3d: "a 3D printer", modem: "a modem", mesh: "a mesh node" };
function hygieneFindings() {
  const out = [];
  const add = (sev, h, title, fix) => out.push({ sev, h, title, fix });
  const live = hosts.filter(h => !h.remote && !h.ignored && !h.forgotten);
  for (const h of live) {
    const p = new Set(h.openPorts || []);
    if (!p.size) continue;
    const kind = deviceKind(h);
    if (p.has(23)) add("high", h, "Telnet is open (port 23)",
      "Telnet sends its password in plain text. Turn it off and use SSH or the device's web page instead.");
    if (p.has(21)) add("medium", h, "FTP is open (port 21)",
      "FTP sends its password in plain text. Use SFTP or file sharing instead, or turn it off if nothing uses it.");
    if (p.has(5900)) add("medium", h, "VNC is open (port 5900)",
      "VNC is often unencrypted and weakly protected. Give it a strong password, or reach it over SSH or a VPN.");
    if (p.has(3389)) add(["desktop", "laptop", "server", "vm", "minipc", "pi"].includes(kind) ? "low" : "medium", h, "Remote Desktop is open (port 3389)",
      "Fine if you use it. If not, turn it off; if you do, keep Network Level Authentication on.");
    if ((p.has(445) || p.has(139)) && !["nas", "server", "desktop", "laptop", "vm", "minipc", "pi"].includes(kind))
      add("medium", h, `File sharing (SMB) is open on ${HY_NOUN[kind] || "a device that isn't a computer"}`,
        "Usually only computers and file servers share files. Check what this one shares, and turn it off if nothing needs it.");
    const web = p.has(80) || p.has(8080), tls = p.has(443) || p.has(8443) || p.has(5001);
    if (web && !tls) {
      const admin = ["router", "switch", "ap", "camera", "printer", "nas", "modem", "mesh", "doorbell", "dome", "printer3d"].includes(kind);
      add(admin ? "medium" : "low", h, admin ? "Settings page over plain HTTP only" : "Web page over plain HTTP only",
        admin ? "Its settings page has no HTTPS, so the password you log in with crosses the network readable. Turn on HTTPS if it has it."
              : "Anything typed into it crosses the network readable. Fine for a status page; not for a login.");
    }
    if (p.has(1883)) add("low", h, "Unencrypted MQTT (port 1883)",
      "Messages, and any MQTT password, cross the network readable. Use port 8883 with TLS if the broker supports it.");
  }
  const sec = securityCache || {};
  for (const c of sec.certs || []) {
    const h = hosts.find(x => x.id === c.hostId);
    if (!h || h.remote || !(h.openPorts || []).includes(c.port) || !c.notAfter) continue;
    const days = Math.floor((new Date(c.notAfter) - Date.now()) / 864e5);
    const date = new Date(c.notAfter).toLocaleDateString([], { year: "numeric", month: "short", day: "numeric" });
    if (days < 0) add("high", h, `Certificate expired on port ${c.port}`,
      `${c.subject || "It"} expired on ${date}. Browsers warn, and anything that checks certificates refuses to connect.`);
    else if (days <= 30) add(days <= 7 ? "high" : "medium", h, `Certificate expires in ${days} day${days === 1 ? "" : "s"} on port ${c.port}`,
      `${c.subject || "It"} runs out on ${date}. Renew it before then.`);
  }
  for (const u of (sec.upnp && sec.upnp.devices) || []) {
    const h = hosts.find(x => x.id === u.hostId) || { ip: u.ip };
    add("high", h, "UPnP port forwarding is on",
      "Any device on your network can open ports on this router to the internet without asking. Turn UPnP off in the router unless a game console or app needs it.");
  }
  // The DNS watch: a resolver answering wrongly for a name with a fixed address, or inventing answers.
  const dns = sec.dnsWatch && sec.dns;
  if (dns) {
    for (const w of dns.wrongAnswers || [])
      add("high", null, `Your DNS says ${w.name} is at ${w.got}`,
        `It is ${w.expected}, and always has been. A resolver (${dns.server}) that answers wrongly for a name like that can send any site's traffic where it likes: check the DNS setting in your router and on this machine, unless you set up a filtering DNS service on purpose.`);
    if (dns.inventsAnswers)
      add("low", null, "Your DNS makes up answers for names that don't exist",
        `Asked about a name nobody has registered, ${dns.server} answered ${dns.invented} instead of "no such name". Providers do it to put adverts on typos; it also breaks software that expects an honest answer. Public resolvers such as 1.1.1.1 or 9.9.9.9 don't.`);
  }
  const gr = greynoiseCache && greynoiseCache.enabled && greynoiseCache.result;
  if (gr && gr.noise)
    add("high", null, `Your public address ${gr.ip} has been seen scanning the internet`,
      "Something behind it may be infected: often a camera, NAS or router in a botnet. Check the traffic monitor's top talkers, and update or reset anything you don't recognise. With a shared provider address it may be a neighbour's.");
  const week = Date.now() - 7 * 864e5;
  for (const a of (alertsCache || []).filter(a => a.kind === "security" && new Date(a.at) > week))
    add("high", null, a.title, a.detail);
  return out.sort((a, b) => HY_ORDER[a.sev] - HY_ORDER[b.sev]);
}
function loadGreyNoise() {
  return fetch("/api/greynoise").then(r => r.ok ? r.json() : null).then(g => { if (g) greynoiseCache = g; return g; }).catch(() => null);
}
// One line about the daily GreyNoise check, for the hygiene card and Settings.
function greyNoiseLine() {
  const g = greynoiseCache;
  if (!g || !g.enabled) return { text: "The daily check is off: switch it on in Settings → Security to have BAMF look once a day.", bad: false };
  const r = g.result;
  if (!r) return { text: "Daily GreyNoise check: on, not run yet.", bad: false };
  if (r.error) return { text: `Daily GreyNoise check: ${r.error} (${fmtAgo(r.checkedAt)})`, bad: false };
  return r.noise
    ? { text: `Daily GreyNoise check: ${r.ip} HAS been seen scanning the internet${r.lastSeen ? ", last on " + r.lastSeen : ""}. Checked ${fmtAgo(r.checkedAt)}.`, bad: true }
    : { text: `Daily GreyNoise check: ${r.ip} not seen scanning the internet. Checked ${fmtAgo(r.checkedAt)}.`, bad: false };
}
function renderHygiene() {
  const body = $("hygieneBody");
  if (!body) return;
  const gl = greyNoiseLine();
  $("gnStatus").textContent = gl.text;
  $("gnStatus").classList.toggle("bad", gl.bad);
  const list = hygieneFindings();
  const sec = securityCache || {};
  const known = hosts.filter(h => !h.remote && (h.openPorts || []).length).length;
  const counts = ["high", "medium", "low"].map(sv => [sv, list.filter(f => f.sev === sv).length]).filter(([, n]) => n);
  $("hygieneSub").textContent = (counts.length ? counts.map(([sv, n]) => `${n} ${sv}`).join(" · ") + ". " : "")
    + (known ? `From the open ports BAMF knows on ${known} device${known === 1 ? "" : "s"}` : "No open ports known yet")
    + (sec.checkedAt ? `; last checked ${fmtAgo(sec.checkedAt)}.` : ". Never checked.");
  body.innerHTML = "";
  if (!list.length) {
    body.innerHTML = `<div class="watch-note">${known ? "Nothing to fix among the ports, certificates and gateways BAMF knows about." : "Nothing to look over yet: no port scan has found anything open."}</div>`;
    return;
  }
  const shown = hygieneAll ? list : list.slice(0, 8);
  for (const f of shown) {
    const row = document.createElement("div");
    row.className = `hy-item ${f.sev}` + (f.h && f.h.id ? " link" : "");
    const who = f.h ? `<span class="who">${esc(nameOrIp(f.h))}${f.h.ip && nameOrIp(f.h) !== f.h.ip ? " · " + esc(f.h.ip) : ""}</span>` : "";
    row.innerHTML = `<span class="hy-sev">${f.sev}</span><div><b>${esc(f.title)}</b>${who}<div class="det">${esc(f.fix)}</div></div>`;
    if (f.h && f.h.id) { row.title = "Show this device"; row.onclick = () => jumpToHost(f.h.id); }
    body.appendChild(row);
  }
  if (list.length > 8) {
    const more = document.createElement("button");
    more.type = "button";
    more.className = "linkish hy-more";
    more.textContent = hygieneAll ? "Show the worst eight" : `Show all ${list.length}`;
    more.onclick = () => { hygieneAll = !hygieneAll; renderHygiene(); };
    body.appendChild(more);
  }
}
// The health check, from the Scan menu: the common ports of every online known
// device, a UPnP search for the router, and every HTTPS certificate.
let healthRunning = false;
async function runHealthCheck() {
  if (healthRunning) return;
  healthRunning = true;
  toast("Health check started: about a minute");
  try {
    const r = await fetch("/api/security/check", { method: "POST" });
    if (r.status === 409) toast("A health check is already running");
    else if (!r.ok) throw new Error("HTTP " + r.status);
    else {
      securityCache = await r.json();
      await refresh();
      const n = hygieneFindings().filter(f => f.sev === "high" || f.sev === "medium").length;
      toast(n ? `Health check done: ${n} thing${n === 1 ? "" : "s"} to look at under Activity` : "Health check done: nothing to fix");
    }
  } catch (e) { console.error(e); toast("The health check failed - see the server log"); }
  finally { healthRunning = false; renderHygiene(); }
}

function renderTrafficCards() {
  const wrap = $("actCards");
  renderAlertsCard();
  const t = trafficCache;
  if (!t) { wrap.hidden = true; return; }
  wrap.hidden = false;
  const st = t.status || {};
  const talkers = $("talkers");
  talkers.innerHTML = "";
  const top = (t.top || []).filter(x => x.rxTotal + x.txTotal > 0);
  const counting = (t.sources || []).filter(s => s.ok);
  const also = counting.length ? `Counted by ${counting.map(s => s.name + (s.kind === "switch" ? " (switch)" : " (router)")).join(", ")}` : "";
  $("talkersSub").textContent = (counting.length && (!st.available || !st.enabled || !st.running)) ? also + "."
    : !st.available ? "Needs the Npcap driver, which isn't installed."
    : !st.enabled ? "Off. Turn on the traffic monitor in Settings → Scanning."
    : !st.running ? "Not running" + (st.error ? ": " + st.error : ".")
    : `Since ${fmtAgo(st.since).replace(" ago", "")} ago on ${(st.interfaces || []).join(", ")} · ${Number(st.frames || 0).toLocaleString()} frames` + (also ? " \u00b7 " + also : "");
  const max = Math.max(1, ...top.map(x => x.rxTotal + x.txTotal));
  for (const x of top) {
    const row = document.createElement("div");
    row.className = "talker";
    const smax = Math.max(1, ...x.strip);
    row.innerHTML = `<span class="nm" title="${esc(x.mac)}${x.cards > 1 ? ` and ${x.cards - 1} more network card${x.cards > 2 ? "s" : ""}, added together` : ""}">${esc(x.name)}<small>${esc(x.ip || x.mac)}${x.cards > 1 ? ` \u00b7 ${x.cards} cards` : ""}</small></span>` +
      `<span class="amt" title="In ${fmtBytes(x.rxTotal)} · out ${fmtBytes(x.txTotal)}"><b>${fmtBytes(x.rxTotal + x.txTotal)}</b><br>${fmtRate(x.rx + x.tx)}</span>` +
      `<span class="strip" title="${x.source && x.source !== "capture" ? `Bytes per minute over the last half hour, from ${esc(x.where || x.source)}` : "Bytes per ten seconds over the last five minutes"}">${x.strip.map(v => `<i style="height:${Math.max(4, Math.round(100 * v / smax))}%"></i>`).join("")}</span>`;
    if (x.hostId) { row.style.cursor = "pointer"; row.onclick = () => jumpToHost(x.hostId); }
    talkers.appendChild(row);
  }
  if ((st.running || counting.length) && !top.length) talkers.innerHTML = `<div class="watch-note">Nothing counted yet.</div>`;
  renderBypass();
  $("talkersNote").textContent = counting.length
    ? "Devices a switch or the router counts show everything they send and get. The rest are what this machine can see: on a switched network, its own traffic plus broadcast."
    : st.running
    ? "What this machine can see. On a switched network: its own traffic, plus broadcast and multicast, so the DHCP and DNS watch covers this machine and broadcast offers. On a mirrored (SPAN) switch port: everything, every device included. A managed switch's Counters (Settings → Your network) count every device without one."
    : "";
  renderServices();
}

function renderFeed() {
  renderSites();
  renderTrafficCards();
  const items = feedCache.filter(e => network === "all" || e.subnet === network);
  const wrap = $("feed");
  wrap.innerHTML = "";
  const fe = $("feedEmpty");
  fe.hidden = items.length > 0;
  if (items.length === 0)
    fe.innerHTML = loadedOnce
      ? "No activity yet. Device online/offline events will appear here as they happen."
      : `<span class="empty-scan">Scanning your network…</span>`;
  let lastDay = "";
  for (const e of items) {
    const d = new Date(e.at);
    const day = d.toLocaleDateString([], { weekday: "short", month: "short", day: "numeric" });
    if (day !== lastDay) {
      lastDay = day;
      const hdr = document.createElement("div");
      hdr.className = "feed-day";
      hdr.textContent = day;
      wrap.appendChild(hdr);
    }
    const row = document.createElement("div");
    row.className = "feed-item";
    const on = e.type === "online";
    row.innerHTML = `
      <span class="dot ${on ? "on" : "off"}"></span>
      <span class="who">${esc(e.name)}</span>
      <span class="what">${on ? "came online" : "went offline"}</span>
      <span class="meta"><span>${esc(e.ip)}</span><span>${esc(e.subnet)}</span><span>${d.toLocaleTimeString([], { hour: "2-digit", minute: "2-digit" })}</span></span>`;
    wrap.appendChild(row);
  }
}

async function loadEvents(id) {
  const r = await fetch(`/api/hosts/${id}/events`);
  if (!r.ok) throw new Error("API " + r.status);
  return r.json();
}
