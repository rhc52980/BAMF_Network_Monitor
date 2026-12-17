// Error text: a failed request is told to the person as what happened and what to do next, never as "Failed to fetch" or "HTTP 500".
// The code is read from the dashboard (js/core.js) and run; the rest of the scripts are read as text.
// Run from the repo root:
//
//   node --test tests/web/*.test.mjs
import { test } from "node:test";
import assert from "node:assert/strict";
import { readFileSync, readdirSync } from "node:fs";
import vm from "node:vm";

const core = readFileSync("BAMF/wwwroot/js/core.js", "utf8");
function take(start) {
  const i = core.indexOf(start);
  assert.notEqual(i, -1, `no "${start}" in js/core.js`);
  let depth = 0;
  for (let j = core.indexOf("{", i); j < core.length; j++) {
    if (core[j] === "{") depth++;
    else if (core[j] === "}" && --depth === 0) return core.slice(i, j + 1);
  }
  throw new Error(`"${start}" never closes`);
}
const logged = [];
const ctx = vm.createContext({ console: { error: (...a) => logged.push(a) } });
vm.runInContext(`${take("function plainStatus")}\n${take("function plainError")}`, ctx);
const plainError = e => vm.runInContext("plainError", ctx)(e);
const plainStatus = c => vm.runInContext("plainStatus", ctx)(c);
const err = (name, message) => Object.assign(new Error(message), { name });

test("a server that can't be reached says so and what to check, in each browser's wording", () => {
  for (const m of ["Failed to fetch", "NetworkError when attempting to fetch resource.", "Load failed"])
    assert.match(plainError(err("TypeError", m)), /^BAMF can't be reached\. Check that it's running/, m);
});

test("a status code becomes a sentence for that kind of failure", () => {
  assert.match(plainError(new Error("HTTP 500")), /problem on the server/);
  assert.match(plainError(new Error("HTTP 503")), /problem on the server/);
  assert.match(plainError(new Error("HTTP 403")), /with this login/);
  assert.match(plainError(new Error("HTTP 401")), /with this login/);
  assert.match(plainError(new Error("HTTP 404")), /may have been removed/);
  assert.match(plainError(new Error("HTTP 429")), /too many requests/);
  assert.match(plainError(new Error("HTTP 400")), /Check what you entered/);
  assert.match(plainStatus(0), /^Something went wrong/);
});

test("a timeout, an unreadable answer and an empty message each get their own sentence", () => {
  assert.match(plainError(err("AbortError", "The user aborted a request.")), /took too long/);
  assert.match(plainError(err("TimeoutError", "signal timed out")), /took too long/);
  assert.match(plainError(err("SyntaxError", "Unexpected token '<', \"<!DOCTYPE \"... is not valid JSON")), /couldn't read/);
  assert.equal(plainError(new Error("")), "Something went wrong. Try again.");
  assert.equal(plainError(undefined), "Something went wrong. Try again.");
});

test("text the server wrote, and a failed connection test, pass through unchanged", () => {
  assert.equal(plainError(new Error("That address is already in use.")), "That address is already in use.");
  // a plain Error that happens to mention a timeout is the server's own report, not this page's request timing out
  assert.equal(plainError(new Error("Connection timed out")), "Connection timed out.");
  // a programming error is not "can't be reached"
  assert.equal(plainError(err("TypeError", "x is undefined")), "x is undefined.");
});

test("the original error is kept in the console", () => {
  logged.length = 0;
  const e = new Error("HTTP 500");
  plainError(e);
  assert.equal(logged.length, 1);
  assert.equal(logged[0][1], e);
});

test("no script shows a bare status code or an error's own message to the person", () => {
  const dir = "BAMF/wwwroot/js/";
  for (const f of readdirSync(dir).filter(f => f.endsWith(".js"))) {
    readFileSync(dir + f, "utf8").split("\n").forEach((line, i) => {
      if (/throw new Error/.test(line)) return; // the sentence is made where the error is caught
      const where = `${f}:${i + 1}`;
      assert.doesNotMatch(line, /\(HTTP |"HTTP " \+|`HTTP \$\{/, `${where} shows a status code`);
      if (f !== "view3d.js" && f !== "core.js") assert.doesNotMatch(line, /\b(e|err)\.message\b/, `${where} shows an error's own message`);
    });
  }
});
