// Device panel (a mockup): click a device and everything about it, and every control for it, sits in one panel beside the list instead of
// in the ⋯ menu and a dozen separate dialogs. Name, note and tags are edited right there and save as you leave them; the rest opens the
// dialog it always did, from the section it belongs to. It reads the device from the same list the table draws, so it needs no new data.
// Off until switched on in Settings > Appearance (a browser setting, like the row density); off, the rows are exactly as they were.

const DEVPANEL_KEY = "bamf-device-panel";
const devicePanelOn = () => { try { return localStorage.getItem(DEVPANEL_KEY) === "on"; } catch { return false; } };
let devPanelId = null;
let dpSavedNote = 0;            // the device whose note was just saved, so the redraw that follows can say so
const devPanelExtra = {};      // id -> { ports, timeline }, fetched when the panel opens for a device

// The pieces of the panel that are plain text, kept apart so they can be tested.
function dpStatusLine(h) {
  const when = h.online ? "online" : h.lastSeen ? "offline · last seen " + fmtAgo(h.lastSeen) : "offline";
  return `${when} · ${h.ip}`;
}
function dpUptime(h) {
  const parts = [];
  if (h.uptime7 != null) parts.push(`${h.uptime7}% over 7 days`);
  if (h.uptime30 != null) parts.push(`${h.uptime30}% over 30 days`);
  return parts.join(" · ");
}

function dpRow(label, value, action) {
  return `<div class="dp-row"><span class="dp-k">${esc(label)}</span><span class="dp-v">${value}</span>${action || ""}</div>`;
}
const dpBtn = (act, text, extra = "") => `<button type="button" class="dp-edit" data-act="${act}" ${extra}>${text}</button>`;

function dpSection(title, hint, body, open = true) {
  return `<details class="dp-sec"${open ? " open" : ""}><summary>${esc(title)}${hint ? ` <span class="dp-hint">${esc(hint)}</span>` : ""}</summary><div class="dp-body">${body}</div></details>`;
}

function devicePanelHtml(h) {
  const edit = role !== "viewer" && !h.remote;
  const x = devPanelExtra[h.id] || {};
  const addrs = cardRows(h);
  const sw = h.switchId ? switches.find(s => s.id === h.switchId) : null;
  const gws = gwNetsOf(h);
  const open = (x.ports || []).filter(p => p.open);
  const tl = (x.timeline || []).slice(0, 12);
  const kindWord = h.typeName ? `${esc(h.typeName)} <span class="dp-dim">(your type)</span>` : h.osGuess ? esc(h.osGuess) : "—";

  const head = `<div class="dp-head">
      <span class="led ${h.online ? "on" : ""}" title="${h.online ? "online" : "offline"}"></span>
      <div class="dp-title">
        <div class="dp-name${edit ? " editable" : ""}" id="dpName" title="${edit ? "Click to rename" : ""}">${esc(dispName(h))}</div>
        <div class="dp-sub">${esc(dpStatusLine(h))}</div>
      </div>
      <div class="dp-nav"><button type="button" data-act="prev" title="Previous device" aria-label="Previous device">‹</button><button type="button" data-act="next" title="Next device" aria-label="Next device">›</button><button type="button" data-act="close" title="Close (Esc)" aria-label="Close">×</button></div>
    </div>
    <div class="dp-chips"><span class="badge ${h.known ? "known" : "unknown"}">${h.known ? "known" : "unknown"}</span>${h.ignored ? `<span class="badge ignored">ignored</span>` : ""}${rangeChipHtml(h)}${h.subnet ? `<span class="dp-net">${esc(netName(h.subnet))}</span>` : ""}</div>`;

  const actions = edit ? `<div class="dp-actions">
      <button type="button" data-act="known" class="${h.known ? "on" : ""}">${h.known ? "Known" : "Mark known"}</button>
      <button type="button" data-act="ignore" class="${h.ignored ? "on" : ""}">${h.ignored ? "Ignored" : "Ignore"}</button>
      <button type="button" data-act="snooze" class="${h.snoozedUntil ? "on" : ""}">${h.snoozedUntil ? "Snoozed" : "Snooze"}</button>
      <button type="button" data-act="watch" class="${h.watched ? "on" : ""}" title="Watch this device: it shows on Who's home and a down-alert matters">${h.watched ? "Watching" : "Watch"}</button>
      ${h.online ? "" : `<button type="button" data-act="wake">Wake</button>`}
    </div>` : "";

  const overview = dpSection("Overview", "", [
    dpRow(addrs.length > 1 ? "Addresses" : "Address", addrs.map(a => `<div><a class="mono" href="${esc(a.linkUrl || ("http://" + a.ip))}" target="_blank" rel="noopener">${esc(a.ip)}</a>${a.subnet && a.subnet !== h.subnet ? ` <span class="dp-dim">${esc(netName(a.subnet))}</span>` : ""}${(a.mac || (h.interfaces && h.mac)) ? ` <span class="mono dp-dim">${esc(a.mac || h.mac)}</span>` : ""}</div>`).join("")),
    (h.ipv6 || []).length ? dpRow("IPv6", h.ipv6.map(a => `<div class="mono">${esc(a)}</div>`).join("")) : "",
    dpRow(macsOf(h).length > 1 ? "MACs" : "MAC", macsOf(h).map(m => `<div class="mono">${esc(m)}</div>`).join("")),
    dpRow("Vendor", esc(h.vendor || "—")),
    dpRow("Type", kindWord, edit ? dpBtn("type", "Change") : ""),
    h.range ? dpRow("Range", `${esc(h.range.name)} <span class="dp-dim">${esc(RANGE_KIND[h.range.kind] || h.range.kind)} · ${esc(h.range.start)} to ${esc(h.range.end)}</span>`) : "",
    dpRow("First seen", `${esc(fmtAgo(h.firstSeen))} <span class="dp-dim">${esc(fmtExact(h.firstSeen))}</span>`),
    dpRow("Last seen", `${esc(fmtAgo(h.lastSeen))} <span class="dp-dim">${esc(fmtExact(h.lastSeen))}</span>`),
    dpUptime(h) ? dpRow("Uptime", esc(dpUptime(h))) : "",
    h.latencyMs != null ? dpRow("Latency", `${h.latencyMs} ms`) : "",
  ].join(""));

  const about = dpSection("About it", "", [
    `<div class="dp-field"><div class="dp-k">Tags</div><div class="dp-tags">${(h.tags || []).map(t => `<span class="tag-chip">${esc(t)}${edit ? `<button type="button" class="dp-x" data-tag="${esc(t)}" title="Remove this tag" aria-label="Remove tag ${esc(t)}">×</button>` : ""}</span>`).join("")}${edit ? `<input class="dp-tag-in" id="dpTagIn" placeholder="+ add a tag" maxlength="30" aria-label="Add a tag" list="dpTagList"><datalist id="dpTagList">${(typeof allTags === "function" ? allTags() : []).map(t => `<option value="${esc(t)}">`).join("")}</datalist>` : (h.tags || []).length ? "" : `<span class="dp-dim">none</span>`}</div></div>`,
    `<div class="dp-field"><div class="dp-k">Note <span class="dp-saved" id="dpNoteSaved">${dpSavedNote === h.id ? "saved" : ""}</span></div>${edit ? `<textarea class="dp-note" id="dpNote" rows="3" maxlength="1000" placeholder="Anything worth remembering about this device">${esc(h.note || "")}</textarea>` : `<div class="dp-v">${h.note ? esc(h.note) : `<span class="dp-dim">none</span>`}</div>`}</div>`,
    deviceDetailsEnabled && !h.remote ? dpRow("HW specs", h.details ? esc(detailsSummary(h)) : `<span class="dp-dim">none recorded</span>`, dpBtn("specs", h.details ? "Edit" : "Add")) : "",
  ].join(""));

  const network = dpSection("Network", "", [
    dpRow("Plugged into", sw ? `${esc(sw.name)}${h.switchPort ? ` · port ${h.switchPort}` : ""}` : `<span class="dp-dim">not recorded</span>`, edit ? dpBtn("plug", sw ? "Change" : "Record") : ""),
    dpRow("Gateway", gws.length ? "of " + gws.map(n => esc(netName(n))).join(", ") : `<span class="dp-dim">no</span>`, edit ? dpBtn("gateway", "Edit") : ""),
    dpRow("Network cards", h.interfaces ? `${h.interfaces.length + 1} combined` : `<span class="dp-dim">one</span>`, edit ? dpBtn("cards", "Edit") : ""),
    h.wifi ? dpRow("Wi-Fi", `${h.wifi.signal != null ? h.wifi.signal + " dBm " : ""}<span class="dp-dim">${esc(h.wifi.ap || "")}${h.wifi.ssid ? " · " + esc(h.wifi.ssid) : ""}</span>`) : "",
    dpRow("Open ports", open.length ? `<span class="dp-ports">${open.map(p => `<span class="port-chip">${p.port}${p.service ? " " + esc(p.service) : ""}</span>`).join("")}</span>` : `<span class="dp-dim">${x.ports ? "none found" : "…"}</span>`, edit ? dpBtn("scan", "Scan") : ""),
    h.traffic ? dpRow("Traffic", `↓ ${esc(fmtRate(h.traffic.rx))} ↑ ${esc(fmtRate(h.traffic.tx))} <span class="dp-dim">${esc(fmtBytes(h.traffic.rxTotal))} in, ${esc(fmtBytes(h.traffic.txTotal))} out</span>`) : "",
  ].join(""));

  const alerts = edit ? dpSection("Alerts and schedule", "", [
    dpRow("Snooze", h.snoozedUntil ? `until ${esc(snoozeClock(h.snoozedUntil))}` : `<span class="dp-dim">not snoozed</span>`, dpBtn("snooze", h.snoozedUntil ? "Change" : "Snooze")),
    dpRow("Off hours", h.offHours ? esc(h.offHours.text || `${h.offHours.from}–${h.offHours.to}`) : `<span class="dp-dim">none</span>`, dpBtn("offhours", h.offHours ? "Change" : "Set")),
  ].join("")) : "";

  const history = dpSection("History", "", `<div class="dp-spark" id="dpSpark"></div>` + dpBtn("history", "Open the full history", `style="margin-bottom:8px"`) + (tl.length
    ? `<div class="tl">${tl.map(t => `<div class="tl-item k-${esc(t.kind.startsWith("alert") ? "alert" : t.kind)}"><span class="when">${esc(fmtExact(t.at))}</span><span class="ico"></span><span>${esc(t.text)}</span></div>`).join("")}</div>`
    : `<div class="dp-dim">${x.timeline ? "Nothing recorded yet." : "…"}</div>`), false);

  const tools = !h.remote ? dpSection("Tools", "", `<div class="dp-tools">
      <button type="button" data-act="identify">Identify</button>
      ${networkToolsEnabled && role !== "viewer" ? `<button type="button" data-act="ping">Ping</button><button type="button" data-act="trace">Trace route</button><button type="button" data-act="http">HTTP check</button>` : ""}
      <button type="button" data-act="3d">Show in 3D</button>
    </div>`, false) : "";

  return head + actions + `<div class="dp-scroll">${overview}${about}${network}${alerts}${history}${tools}</div>`;
}

async function loadDevicePanelExtra(id) {
  const get = async path => { try { const r = await fetch(path); return r.ok ? await r.json() : []; } catch { return []; } };
  const [ports, timeline] = await Promise.all([get(`/api/hosts/${id}/ports`), get(`/api/hosts/${id}/timeline`)]);
  devPanelExtra[id] = { ports, timeline };
  if (devPanelId === id) renderDevicePanel(true);
}

function openDevicePanel(id) {
  if (!devicePanelOn()) return;
  devPanelId = id;
  renderDevicePanel(true);
  loadDevicePanelExtra(id);
}
function closeDevicePanel() {
  devPanelId = null;
  renderDevicePanel(true);
  document.querySelectorAll("tbody tr.dp-sel").forEach(r => r.classList.remove("dp-sel"));
}
function stepDevicePanel(dir) {
  const ids = [...document.querySelectorAll("tbody tr[data-id]")].map(r => +r.dataset.id);
  const i = ids.indexOf(devPanelId);
  if (i < 0 || !ids.length) return;
  openDevicePanel(ids[(i + dir + ids.length) % ids.length]);
}

// The row's "›" buttons say Open or Close to match whichever device the panel is showing.
function syncPanelArrows(openId) {
  document.querySelectorAll("tbody tr .dp-open").forEach(b => {
    const on = +b.closest("tr").dataset.id === openId;
    b.setAttribute("aria-expanded", String(on));
    b.title = on ? "Close the device panel" : "Open the device panel";
    b.setAttribute("aria-label", b.getAttribute("aria-label").replace(/^(Open|Close)/, on ? "Close" : "Open"));
  });
}

// Called after every redraw of the list (the ten-second refresh included). A box being typed in is left alone.
function renderDevicePanel(force) {
  const box = $("devPanel");
  if (!box) return;
  const h = devPanelId !== null && devicePanelOn() && view === "devices" ? hosts.find(x => x.id === devPanelId && !x.forgotten) : null;
  syncPanelArrows(h ? h.id : null);
  if (!h) { box.hidden = true; box.textContent = ""; document.body.classList.remove("dp-open"); if (devPanelId !== null && !devicePanelOn()) devPanelId = null; return; }
  document.body.classList.add("dp-open");
  document.querySelectorAll("tbody tr").forEach(r => r.classList.toggle("dp-sel", +r.dataset.id === devPanelId));
  if (!force && box.contains(document.activeElement) && /^(INPUT|TEXTAREA|SELECT)$/.test(document.activeElement.tagName)) return;
  const keep = box.querySelector(".dp-scroll")?.scrollTop || 0;
  const openSecs = [...box.querySelectorAll("details.dp-sec")].map(d => d.open);
  box.innerHTML = devicePanelHtml(h);
  box.hidden = false;
  if (!force && openSecs.length) box.querySelectorAll("details.dp-sec").forEach((d, i) => { if (openSecs[i] !== undefined) d.open = openSecs[i]; });
  const sc = box.querySelector(".dp-scroll"); if (sc) sc.scrollTop = keep;
  const spark = $("dpSpark"); if (spark) spark.appendChild(buildSpark(h));
  wireDevicePanel(box, h);
}

function wireDevicePanel(box, h) {
  const act = {
    close: closeDevicePanel, prev: () => stepDevicePanel(-1), next: () => stepDevicePanel(1),
    known: async () => { await setKnown(h, !h.known); await refresh(); },
    ignore: async () => { await setIgnored(h, !h.ignored); await refresh(); },
    watch: async () => { await fetch(`/api/hosts/${h.id}/watch`, { method: "POST", headers: { "Content-Type": "application/json" }, body: JSON.stringify({ watched: !h.watched }) }); await refresh(); },
    wake: async () => {
      try { const d = await (await fetch(`/api/hosts/${h.id}/wake`, { method: "POST" })).json(); toast(d.ok ? `Magic packet sent to ${esc(dispName(h))}` : "Wake failed: " + esc(d.error || "unknown")); } catch { toast("Wake failed"); }
    },
    snooze: () => openSnoozeDialog(h), offhours: () => openOffHoursDialog(h), type: () => openKindDialog(h), specs: () => openDetailsDialog(h),
    plug: () => openPlugDialog(h), gateway: () => openGatewayDialog(h), cards: () => openCardsDialog(h),
    scan: () => scanPorts(h, null, null), identify: () => identifyHost(h),
    history: async () => { closeDevicePanel(); await openHistory(h); const row = document.querySelector(`tbody tr[data-id="${h.id}"]`); if (row) row.scrollIntoView({ block: "center" }); },
    ping: () => openTools(h, "ping"), trace: () => openTools(h, "trace"), http: () => openTools(h, "http"), "3d": () => showView("3d/" + h.id),
  };
  box.querySelectorAll("[data-act]").forEach(b => b.onclick = () => act[b.dataset.act] && act[b.dataset.act]());

  // The name: click to type, Enter or leaving the box saves, Escape puts it back.
  const nm = $("dpName");
  if (nm && nm.classList.contains("editable")) nm.onclick = () => {
    if (nm.querySelector("input")) return;
    const input = document.createElement("input");
    input.className = "name-input dp-name-in";
    input.value = h.customName || "";
    input.placeholder = h.hostname && h.hostname !== "—" ? h.hostname : "Name this device";
    input.maxLength = 60;
    nm.textContent = ""; nm.appendChild(input); input.focus(); input.select();
    let done = false;
    const finish = async save => {
      if (done) return; done = true;
      if (save && input.value !== (h.customName || "")) await setName(h, input.value);
      await refresh(); renderDevicePanel(true);
    };
    input.onkeydown = e => { if (e.key === "Enter") finish(true); if (e.key === "Escape") finish(false); };
    input.onblur = () => finish(true);
  };

  // Tags: remove one with its ×, add one by typing and pressing Enter.
  const saveTags = async tags => {
    const r = await fetch(`/api/hosts/${h.id}/tags`, { method: "POST", headers: { "Content-Type": "application/json" }, body: JSON.stringify({ tags }) });
    if (!r.ok) { const d = await r.json().catch(() => ({})); toast(d.error || "Couldn't save the tags"); return; }
    await refresh(); renderDevicePanel(true);
  };
  box.querySelectorAll(".dp-x").forEach(b => b.onclick = () => saveTags((h.tags || []).filter(t => t !== b.dataset.tag)));
  const tin = $("dpTagIn");
  if (tin) tin.onkeydown = e => {
    if (e.key !== "Enter" && e.key !== ",") return;
    e.preventDefault();
    const t = tin.value.trim().replace(/,$/, "");
    if (t && !(h.tags || []).some(x => x.toLowerCase() === t.toLowerCase())) saveTags([...(h.tags || []), t]);
    else tin.value = "";
  };

  // The note saves when you leave the box.
  const note = $("dpNote");
  if (note) note.onblur = async () => {
    if (note.value === (h.note || "")) return;
    await setNote(h, note.value);
    dpSavedNote = h.id;
    setTimeout(() => { dpSavedNote = 0; const e = $("dpNoteSaved"); if (e) e.textContent = ""; }, 2200);
    await refresh();
  };
}

// Click a row anywhere that isn't already a control, to open the panel. The name, the links, the chips and the ⋯ menu keep doing what they did.
function wireRowForPanel(tr, h) {
  if (!devicePanelOn() || view !== "devices") return;
  tr.classList.add("has-panel");
  tr.onclick = e => {
    if (e.target.closest("a, button, input, select, textarea, label, .hostname, .actions-cell, .row-menu, .range-chip, .sel-box, .led-cell")) return;
    openDevicePanel(h.id);
  };
}

document.addEventListener("keydown", e => {
  if (e.key === "Escape" && devPanelId !== null && !document.querySelector(".modal-backdrop:not([hidden])") && !/^(INPUT|TEXTAREA|SELECT)$/.test(document.activeElement && document.activeElement.tagName)) closeDevicePanel();
});

// Settings > Appearance: a browser setting like the row density.
function renderDevicePanelToggle() { const t = $("setDevicePanel"); if (t) setToggleState(t, devicePanelOn()); }
if ($("setDevicePanel")) $("setDevicePanel").onclick = () => {
  try { localStorage.setItem(DEVPANEL_KEY, devicePanelOn() ? "off" : "on"); } catch {}
  renderDevicePanelToggle();
  if (!devicePanelOn()) devPanelId = null;
  render();
};
renderDevicePanelToggle();
