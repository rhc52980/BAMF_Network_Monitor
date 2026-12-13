// Address ranges: names for stretches of a network's addresses (1-9 infrastructure, 10-200 the DHCP pool, 201-240 static hosts...). Off until
// switched on in Settings. While it is on, each device says which range it is in (h.range, from the list), search finds a device by its range,
// and a network's tab has a bar of its ranges with how full each is and the next free address. The numbers come from /api/ranges.

const RANGE_KIND = { infrastructure: "Infrastructure", dhcp: "DHCP pool", static: "Static hosts", unreserved: "Unreserved", custom: "Custom" };

// What a search should match on a device's range: its name and what kind it is.
function rangeFields(h) {
  return h && h.range ? [h.range.name, RANGE_KIND[h.range.kind]].filter(Boolean) : [];
}

const rangeIp = n => `${Math.floor(n / 16777216) % 256}.${Math.floor(n / 65536) % 256}.${Math.floor(n / 256) % 256}.${n % 256}`;

// The chip on a device's row: the range's name, in the colour of its kind. Clicking it searches for the range.
function rangeChipHtml(h) {
  if (!h.range) return "";
  const r = h.range;
  return `<button type="button" class="range-chip kind-${esc(r.kind)}" data-range="${esc(r.name)}" title="${esc(r.name + " (" + (RANGE_KIND[r.kind] || r.kind).toLowerCase() + "), " + r.start + " to " + r.end + ". Click to see the devices in it.")}">${esc(r.name)}</button>`;
}
function wireRangeChip(tr) {
  const chip = tr.querySelector(".range-chip");
  if (chip) chip.onclick = e => { e.stopPropagation(); query = chip.dataset.range; $("search").value = query; render(); };
}

// The pieces of a network's bar, in order, with what lies between the ranges filled in as gaps. Each carries its share of the bar.
function rangeSegments(bar, list) {
  const total = bar.to - bar.from + 1;
  const segs = [];
  let at = bar.from;
  for (const r of [...list].sort((a, b) => a.from - b.from)) {
    const from = Math.max(r.from, bar.from), to = Math.min(r.to, bar.to);
    if (to < from) continue;
    if (from > at) segs.push({ gap: true, from: at, to: from - 1 });
    segs.push({ r, from, to });
    at = to + 1;
  }
  if (at <= bar.to) segs.push({ gap: true, from: at, to: bar.to });
  return segs.map(s => ({ ...s, pct: 100 * (s.to - s.from + 1) / total }));
}

// What a range says about itself in a tooltip or the list.
function rangeSummary(r) {
  const fill = r.size ? `${r.used} of ${r.size} in use (${r.percent}%)` : "no usable addresses";
  return `${r.name} · ${RANGE_KIND[r.kind] || r.kind} · ${r.start} to ${r.end} · ${fill}` + (r.nextFree ? ` · next free ${r.nextFree}` : "");
}

let rangesData = null, rangesAt = 0, rangesLoading = false;
async function loadRanges(force) {
  if (!rangesEnabled || rangesLoading || (!force && rangesData && Date.now() - rangesAt < 20000)) return;
  rangesLoading = true;
  try {
    const r = await fetch("/api/ranges");
    if (r.ok) { rangesData = await r.json(); rangesAt = Date.now(); }
  } catch { /* keep what we had */ }
  rangesLoading = false;
  renderRangeBar();
}

function renderRangeBar() {
  const box = $("rangeBar");
  if (!box) return;
  const bar = rangesEnabled && view === "devices" && network !== "all" && rangesData && rangesData.enabled && rangesData.bars.find(b => b.network === network);
  if (rangesEnabled && view === "devices" && network !== "all") loadRanges(false);
  if (!bar) { box.hidden = true; box.textContent = ""; return; }
  const list = rangesData.ranges.filter(r => r.network === network);
  const segs = rangeSegments(bar, list);
  box.innerHTML = `<div class="rb-title">Address ranges <span>${esc(netName(network))}</span></div>
    <div class="rb-bar">${segs.map(s => s.gap
      ? `<div class="rb-seg gap" style="width:${s.pct}%" title="Not in any range: ${rangeIp(s.from)} to ${rangeIp(s.to)}"></div>`
      : `<div class="rb-seg kind-${esc(s.r.kind)}" style="width:${s.pct}%" title="${esc(rangeSummary(s.r))}">${s.pct > 11 ? esc(s.r.name) : ""}<i style="width:${Math.min(100, s.r.percent)}%"></i></div>`).join("")}</div>
    <div class="rb-legend">${list.map(r => `<button type="button" class="rb-chip kind-${esc(r.kind)}" data-range="${esc(r.name)}" title="${esc(rangeSummary(r))}">${esc(r.name)}: ${r.used} of ${r.size}${r.nextFree ? ` · next free ${esc(r.nextFree)}` : ""}</button>`).join("")}</div>`;
  box.querySelectorAll(".rb-chip").forEach(b => b.onclick = () => { query = b.dataset.range; $("search").value = query; render(); });
  box.hidden = false;
}
