// Device details: what you know about a device that BAMF can't see from the network. Make, model, serial number, firmware, purchase and
// warranty dates, power draw, whether its address is fixed, and rows of your own. Off until switched on in Settings. The server sends
// each device's details with the list while it is on (h.details), so search and the row's flag read it without another request.

const DETAIL_ADDRESS = { static: "Static address", reserved: "Reserved address", dynamic: "Dynamic address" };

// Every piece of text a search should match: the fixed fields, and your own rows by label and by value.
function detailsFields(h) {
  const d = h && h.details;
  if (!d) return [];
  return [d.make, d.model, d.serial, d.firmware, d.purchased, d.boughtFrom, d.warranty, d.watts != null ? d.watts + " W" : "",
    DETAIL_ADDRESS[d.address], ...(d.custom || []).flatMap(c => [c.label, c.value])].filter(Boolean);
}

// One line for the row's flag: "Ubiquiti U7 Pro · S/N SN-1234 · warranty to 2027-11-02".
function detailsSummary(h) {
  const d = h && h.details;
  if (!d) return "";
  return [[d.make, d.model].filter(Boolean).join(" "), d.serial && "S/N " + d.serial, d.firmware && "firmware " + d.firmware,
    d.warranty && "warranty to " + d.warranty, d.watts != null && d.watts + " W", DETAIL_ADDRESS[d.address]].filter(Boolean).join(" · ");
}

// How far off a warranty date is, in words. The whole of the day it ends on still counts.
function warrantyNote(date, now = Date.now()) {
  if (!/^\d{4}-\d{2}-\d{2}$/.test(date || "")) return "";
  const end = new Date(date + "T23:59:59");
  if (isNaN(end)) return "";
  const days = Math.floor((end - now) / 864e5);
  if (days < 0) { const ago = -days; return ago === 1 ? "Ended yesterday" : ago < 120 ? `Ended ${ago} days ago` : `Ended about ${Math.round(ago / 30)} months ago`; }
  if (days === 0) return "Ends today";
  if (days === 1) return "Ends tomorrow";
  return days < 120 ? `Ends in ${days} days` : `Ends in about ${Math.round(days / 30)} months`;
}

let detailsHost = null;
const detailsReadOnly = () => role === "viewer";

function detailsRow(label = "", value = "") {
  const row = document.createElement("div");
  row.className = "det-row";
  const l = document.createElement("input");
  l.className = "modal-input"; l.placeholder = "Label (GPU)"; l.maxLength = 40; l.value = label; l.setAttribute("aria-label", "Label");
  const v = document.createElement("input");
  v.className = "modal-input"; v.placeholder = "Value (RTX 4070)"; v.maxLength = 200; v.value = value; v.setAttribute("aria-label", "Value");
  const x = document.createElement("button");
  x.type = "button"; x.className = "toggle det-x"; x.textContent = "×"; x.title = "Remove this row"; x.setAttribute("aria-label", "Remove this row");
  x.onclick = () => row.remove();
  if (detailsReadOnly()) { l.readOnly = v.readOnly = true; x.hidden = true; }
  row.append(l, v, x);
  return row;
}

function openDetailsDialog(host) {
  detailsHost = host;
  const d = host.details || {};
  $("detailsTitle").textContent = (host.details ? "HW specs — " : "Add HW specs — ") + dispName(host);
  $("detailsSub").textContent = host.ip + " · " + host.mac;
  const set = (id, val) => { const el = $(id); el.value = val == null ? "" : val; el.disabled = detailsReadOnly(); };
  set("detMake", d.make); set("detModel", d.model); set("detSerial", d.serial); set("detFirmware", d.firmware);
  set("detPurchased", d.purchased); set("detBoughtFrom", d.boughtFrom); set("detWarranty", d.warranty); set("detWatts", d.watts); set("detAddress", d.address);
  $("detRows").textContent = "";
  for (const c of d.custom || []) $("detRows").appendChild(detailsRow(c.label, c.value));
  $("detAddRow").hidden = $("detailsSave").hidden = detailsReadOnly();
  $("detailsClear").hidden = detailsReadOnly() || !host.details;
  showErr("detailsErr", "");
  updateWarrantyNote();
  $("detailsModal").hidden = false;
  (detailsReadOnly() ? $("detailsCancel") : $("detMake")).focus();
}
function closeDetailsDialog() { $("detailsModal").hidden = true; detailsHost = null; }
function updateWarrantyNote() { $("detWarrantyNote").textContent = warrantyNote($("detWarranty").value); }

// What the form holds, as the server takes it. A blank power draw is no figure at all, not zero.
function detailsBody() {
  const watts = $("detWatts").value.trim();
  return {
    make: $("detMake").value, model: $("detModel").value, serial: $("detSerial").value, firmware: $("detFirmware").value,
    purchased: $("detPurchased").value, boughtFrom: $("detBoughtFrom").value, warranty: $("detWarranty").value,
    watts: watts === "" ? null : Number(watts), address: $("detAddress").value,
    custom: [...$("detRows").querySelectorAll(".det-row")].map(r => ({ label: r.children[0].value, value: r.children[1].value })),
  };
}

async function saveDetailsDialog(clear) {
  const h = detailsHost;
  if (!h) return;
  if (clear && !confirm(`Clear everything recorded for ${dispName(h)}?`)) return;
  const btn = $("detailsSave");
  btn.disabled = true;
  try {
    const r = await fetch(`/api/hosts/${h.id}/details`, { method: "POST", headers: { "Content-Type": "application/json" }, body: JSON.stringify(clear ? {} : detailsBody()) });
    const d = await r.json().catch(() => ({}));
    if (!r.ok) { showErr("detailsErr", d.error || `Couldn't save it: ${plainStatus(r.status)}`); return; }
    toast(clear ? `HW specs cleared for ${esc(dispName(h))}` : `HW specs saved for ${esc(dispName(h))}`);
    closeDetailsDialog();
    await refresh();
  } catch { showErr("detailsErr", "Couldn't reach BAMF to save it."); }
  finally { btn.disabled = false; }
}

$("detailsSave").onclick = () => saveDetailsDialog(false);
$("detailsClear").onclick = () => saveDetailsDialog(true);
$("detailsCancel").onclick = closeDetailsDialog;
$("detailsModal").onclick = e => { if (e.target.id === "detailsModal") closeDetailsDialog(); };
$("detAddRow").onclick = () => { const r = detailsRow(); $("detRows").appendChild(r); r.children[0].focus(); };
$("detWarranty").oninput = updateWarrantyNote;
$("detailsModal").addEventListener("keydown", e => {
  if (e.key === "Escape") { e.preventDefault(); e.stopPropagation(); closeDetailsDialog(); }
  if (e.key === "Enter" && (e.ctrlKey || e.metaKey) && !detailsReadOnly()) { e.preventDefault(); $("detailsSave").click(); }
});

// The Settings switch. The server keeps it, so every browser sees the same.
function renderDeviceDetailsSetting() {
  const box = $("setDeviceDetails");
  if (box) box.checked = deviceDetailsEnabled;
  const links = $("detailsExport");
  if (links) links.parentElement.hidden = !deviceDetailsEnabled;
}
$("setDeviceDetails").onchange = async () => {
  const enabled = $("setDeviceDetails").checked;
  try {
    const r = await fetch("/api/settings/device-details", { method: "POST", headers: { "Content-Type": "application/json" }, body: JSON.stringify({ enabled }) });
    if (!r.ok) throw new Error();
    deviceDetailsEnabled = enabled;
    renderDeviceDetailsSetting();
    toast(enabled ? "Devices have an HW specs button now" : "HW specs are off. What you saved is kept");
    await refresh();
  } catch { $("setDeviceDetails").checked = !enabled; toast("Couldn't save that"); }
};
