// The device panel: what it says about a device, which controls it offers, and that a view-only login gets none of them. The code is read from
// the dashboard (js/devicepanel.js) and run.
// Run from the repo root:
//
//   node --test tests/web/*.test.mjs
import { test } from "node:test";
import assert from "node:assert/strict";
import { readFileSync } from "node:fs";
import vm from "node:vm";

const src = readFileSync("BAMF/wwwroot/js/devicepanel.js", "utf8");

function take(start) {
  const i = src.indexOf(start);
  assert.notEqual(i, -1, `no "${start}" in js/devicepanel.js`);
  let depth = 0;
  for (let j = src.indexOf("{", i); j < src.length; j++) {
    if (src[j] === "{") depth++;
    else if (src[j] === "}" && --depth === 0) return src.slice(i, j + 1);
  }
  throw new Error(`"${start}" never closes`);
}
const line = start => { const i = src.indexOf(start); assert.notEqual(i, -1, start); return src.slice(i, src.indexOf("\n", i)); };

function panel({ role = "admin", storage = {} } = {}) {
  const ctx = vm.createContext({ localStorage: { getItem: k => storage[k] ?? null } });
  vm.runInContext(`
    let role = ${JSON.stringify(role)}, deviceDetailsEnabled = true, networkToolsEnabled = true;
    const esc = s => String(s).replace(/&/g, "&amp;").replace(/</g, "&lt;").replace(/>/g, "&gt;").replace(/"/g, "&quot;");
    const fmtAgo = () => "5 min ago", fmtExact = () => "Dec 1, 10:00 AM", fmtRate = n => n + " B/s", fmtBytes = n => n + " B";
    const netName = n => n, snoozeClock = () => "tonight", dispName = h => h.customName || h.hostname || "—";
    const RANGE_KIND = { static: "Static hosts" }, rangeChipHtml = () => "", detailsSummary = () => "Acme Box";
    const macsOf = h => h.macs || [h.mac], gwNetsOf = () => [], allTags = () => ["lab"];
    const cardRows = h => [{ ip: h.ip, subnet: h.subnet, current: true }];
    const switches = [{ id: 1, name: "Core switch" }];
    let devPanelExtra = {}, dpSavedNote = 0;
    ${line("const DEVPANEL_KEY")}
    ${line("const devicePanelOn")}
    ${take("function dpStatusLine(")}
    ${take("function dpUptime(")}
    ${take("function dpRow(")}
    const dpBtn = (act, text, extra = "") => \`<button type="button" class="dp-edit" data-act="\${act}" \${extra}>\${text}</button>\`;
    ${take("function dpSection(")}
    ${take("function devicePanelHtml(")}
    globalThis.setExtra = x => { devPanelExtra = x; };
    globalThis.devicePanelOn = devicePanelOn;`, ctx);
  return ctx;
}

const host = (extra = {}) => ({
  id: 7, customName: "Kitchen hub", hostname: "hub", ip: "192.168.10.7", mac: "AA:BB:CC:00:00:07", vendor: "Acme", subnet: "192.168.10.0/24",
  online: true, known: true, ignored: false, tags: ["lab"], note: "Behind the toaster", firstSeen: "x", lastSeen: "x", uptime7: 99.5, uptime30: 97.2,
  typeName: "", osGuess: "Linux", latencyMs: 4, ...extra,
});

test("it is off until switched on, and only the word on switches it on", () => {
  assert.equal(panel().devicePanelOn(), false);
  assert.equal(panel({ storage: { "bamf-device-panel": "on" } }).devicePanelOn(), true);
  assert.equal(panel({ storage: { "bamf-device-panel": "off" } }).devicePanelOn(), false);
});

test("the status line says whether it is up and where", () => {
  const c = panel();
  assert.equal(c.dpStatusLine({ online: true, ip: "10.0.0.5", lastSeen: "x" }), "online · 10.0.0.5");
  assert.equal(c.dpStatusLine({ online: false, ip: "10.0.0.5", lastSeen: "x" }), "offline · last seen 5 min ago · 10.0.0.5");
  assert.equal(c.dpStatusLine({ online: false, ip: "10.0.0.5", lastSeen: "" }), "offline · 10.0.0.5");
});

test("uptime names the weeks it has figures for", () => {
  const c = panel();
  assert.equal(c.dpUptime({ uptime7: 99.5, uptime30: 97.2 }), "99.5% over 7 days · 97.2% over 30 days");
  assert.equal(c.dpUptime({ uptime7: null, uptime30: 80 }), "80% over 30 days");
  assert.equal(c.dpUptime({}), "");
});

test("a device's panel carries its name, its sections and its controls", () => {
  const html = panel().devicePanelHtml(host());
  for (const s of ["Kitchen hub", "Overview", "About it", "Network", "Alerts and schedule", "History", "Tools"]) assert.ok(html.includes(s), s);
  for (const a of ["known", "ignore", "snooze", "watch", "type", "specs", "plug", "gateway", "cards", "offhours", "scan", "ping", "trace", "identify"]) assert.ok(html.includes(`data-act="${a}"`), a);
  assert.ok(html.includes('id="dpNote"') && html.includes("Behind the toaster"));
  assert.ok(html.includes('id="dpTagIn"') && html.includes("lab"));
  assert.ok(html.includes("Core switch") === false, "not plugged in, so no switch named");
  assert.ok(html.includes("99.5% over 7 days"));
});

test("a device that is down offers Wake, and one that is up does not", () => {
  assert.ok(panel().devicePanelHtml(host({ online: false })).includes('data-act="wake"'));
  assert.ok(!panel().devicePanelHtml(host()).includes('data-act="wake"'));
});

test("where it is plugged in comes from the switch layout", () => {
  const html = panel().devicePanelHtml(host({ switchId: 1, switchPort: 4 }));
  assert.ok(html.includes("Core switch") && html.includes("port 4"));
});

test("a view-only login sees everything but gets no control", () => {
  const html = panel({ role: "viewer" }).devicePanelHtml(host());
  assert.ok(html.includes("Kitchen hub") && html.includes("Behind the toaster") && html.includes("99.5% over 7 days"));
  for (const bad of ['id="dpNote"', 'id="dpTagIn"', 'class="dp-x"', 'data-act="known"', 'data-act="snooze"', 'data-act="plug"', 'data-act="ping"', 'data-act="type"']) assert.ok(!html.includes(bad), bad);
  assert.ok(!html.includes("editable"), "the name can't be renamed");
});

test("a device on another BAMF is shown but not changed", () => {
  const html = panel().devicePanelHtml(host({ remote: "Cabin" }));
  assert.ok(html.includes("Kitchen hub"));
  assert.ok(!html.includes('data-act="known"') && !html.includes('id="dpNote"') && !html.includes('data-act="identify"'));
});

test("what a device is called, noted and tagged can't break out of the panel", () => {
  const html = panel().devicePanelHtml(host({ customName: '<img src=x onerror=alert(1)>', note: "</textarea><script>x</script>", tags: ['"><b>'] }));
  assert.ok(!html.includes("<img src=x") && !html.includes("<script>") && !html.includes('"><b>'));
});

test("open ports and the timeline appear once they have loaded", () => {
  const c = panel();
  assert.ok(c.devicePanelHtml(host()).includes("…"), "still loading");
  c.setExtra({ 7: { ports: [{ port: 22, service: "ssh", open: true }, { port: 80, open: false }], timeline: [{ at: "x", kind: "online", text: "Came online" }] } });
  const html = c.devicePanelHtml(host());
  assert.ok(html.includes("22 ssh") && !html.includes(">80<"));
  assert.ok(html.includes("Came online"));
});

test("each row's arrow says Open or Close to match the device the panel shows", () => {
  const arrow = id => {
    const attrs = { "aria-label": "Open the device panel for Hub " + id, "aria-expanded": "false" };
    return { title: "Open the device panel", attrs, closest: () => ({ dataset: { id: String(id) } }),
      setAttribute: (k, v) => { attrs[k] = v; }, getAttribute: k => attrs[k] };
  };
  const rows = [arrow(1), arrow(2)];
  const ctx = vm.createContext({ document: { querySelectorAll: () => rows } });
  vm.runInContext(take("function syncPanelArrows("), ctx);
  ctx.syncPanelArrows(2);
  assert.equal(rows[1].attrs["aria-expanded"], "true");
  assert.equal(rows[1].title, "Close the device panel");
  assert.equal(rows[1].attrs["aria-label"], "Close the device panel for Hub 2");
  assert.equal(rows[0].attrs["aria-expanded"], "false");
  assert.equal(rows[0].attrs["aria-label"], "Open the device panel for Hub 1");
  ctx.syncPanelArrows(null);
  assert.equal(rows[1].attrs["aria-expanded"], "false");
  assert.equal(rows[1].title, "Open the device panel");
});
