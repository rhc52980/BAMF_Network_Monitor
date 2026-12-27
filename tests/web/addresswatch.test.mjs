// The public address watch's interval in Settings -> Internet: the choices the dashboard offers are the ones the server accepts, and the
// control is wired to save as soon as it is chosen. Run from the repo root:
//
//   node --test tests/web/*.test.mjs
import { test } from "node:test";
import assert from "node:assert/strict";
import { readFileSync } from "node:fs";

const settings = readFileSync("BAMF/wwwroot/js/settings.js", "utf8");
const html = readFileSync("BAMF/wwwroot/index.html", "utf8");
const watch = readFileSync("BAMF/Services/PublicAddressWatch.cs", "utf8");

test("the dashboard offers exactly the intervals the server accepts, 15 minutes first", () => {
  const server = /Choices = \{ ([\d, ]+) \}/.exec(watch)[1].split(",").map(n => Number(n.trim()));
  const shown = [...settings.match(/const ADDRESS_WATCH_CHOICES = \[(.*?)\];/s)[1].matchAll(/\[(\d+), "([^"]+)"\]/g)].map(m => [Number(m[1]), m[2]]);
  assert.deepEqual(shown.map(c => c[0]), server);
  assert.equal(server[0], 15, "today's behaviour is the first choice and the default");
  assert.deepEqual(shown.map(c => c[1]), ["15 minutes", "30 minutes", "1 hour", "6 hours", "12 hours", "24 hours"]);
  assert.match(watch, /DefaultMinutes = 15/);
});

test("the interval has a labelled control beside the switch, is saved on its own as soon as it is chosen, and follows what the server says", () => {
  assert.match(html, /<select class="modal-input" id="setAddressWatchEvery" aria-label="How often to ask for the public address"><\/select>/);
  assert.match(settings, /\$\("setAddressWatchEvery"\)\.onchange = async \(\) => \{[\s\S]*?body: JSON\.stringify\(\{ minutes \}\)/);
  assert.match(settings, /addressWatchMinutes = d\.minutes/);
  assert.match(settings, /typeof e\.addressWatchMinutes === "number"\) addressWatchMinutes = e\.addressWatchMinutes/);
  // Choosing a time must not switch the watch on or off: the switch sends only its own field.
  assert.match(settings, /body: JSON\.stringify\(\{ enabled: next \}\)/);
});

test("nothing still says it asks every 15 minutes as if that were fixed", () => {
  const hint = /id="setAddressWatchStatus"/.exec(html) && html.slice(html.indexOf("Alert when your public IP address changes"), html.indexOf("setAddressWatchStatus"));
  assert.match(hint, /every 15 minutes unless you pick another time, up to once a day/);
});
