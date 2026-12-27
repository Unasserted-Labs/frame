import assert from "node:assert/strict";
import { readFileSync } from "node:fs";
import { runInNewContext } from "node:vm";

const source = readFileSync(new URL("../../templates/content/Html/app.js", import.meta.url), "utf8");
function start(frameDesktop) {
  const window = new EventTarget();
  window.frameDesktop = frameDesktop;
  const greeting = {};
  let timeout;
  runInNewContext(source, {
    window,
    document: { getElementById: () => greeting },
    setTimeout(callback) { timeout = callback; },
    clearTimeout() { timeout = undefined; }
  });
  return { window, greeting, tick: () => timeout?.() };
}

const preview = start();
preview.tick();
assert.match(preview.greeting.textContent, /dotnet run/);

const failure = start({ ready: true, invoke: async () => { throw { code: "unknown_command" }; } });
await new Promise(setImmediate);
failure.tick();
assert.match(failure.greeting.textContent, /unknown_command/);

const calls = [];
const late = start({
  async invoke(name) { calls.push(name); return "Welcome"; },
  async call(name) { calls.push(name); }
});
late.tick();
late.window.dispatchEvent(new Event("frame-ready"));
await new Promise(setImmediate);
assert.equal(late.greeting.textContent, "Welcome");
assert.deepEqual(calls, ["greet", "mounted"]);
