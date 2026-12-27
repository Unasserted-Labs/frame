// Run after npm ci. Accept either the sample or an installed template project.
import assert from "node:assert/strict";
import { spawn, spawnSync } from "node:child_process";
import { once } from "node:events";
import { createInterface } from "node:readline";

const cwd = process.argv[2] ?? "samples/React";
const vite = "http://127.0.0.1:5173";
const desktop = "http://127.0.0.1:42345";

async function start(args, check) {
  const child = spawn(process.execPath, ["dev.mjs", ...args], { cwd, stdio: ["pipe", "pipe", "inherit"] });
  const closed = once(child, "close");
  const timer = setTimeout(() => child.kill(), 30000);
  try {
    const lines = createInterface({ input: child.stdout });
    for await (const line of lines) {
      if (args.length ? line === "FRAME_VITE_READY" : line.includes("127.0.0.1")) {
        await check();
        return;
      }
    }
    assert.fail("Vite exited before reporting readiness");
  } finally {
    if (args.length) child.stdin.end();
    else child.kill();
    const [code] = await closed;
    clearTimeout(timer);
    if (args.length) assert.equal(code, 0, "Vite did not stop cleanly on EOF");
  }
}

const invalid = spawnSync(process.execPath, ["dev.mjs", "https://example.org"], {
  cwd, encoding: "utf8", timeout: 15000
});
assert.equal(invalid.status, 1);
assert.match(invalid.stderr, /Expected a loopback desktop origin/);

await start([], async () => {
  const html = await (await fetch(vite)).text();
  assert.match(html, /\/@vite\/client/);
  assert.doesNotMatch(html, /frame\.js/);
  const collision = spawnSync(process.execPath, ["dev.mjs", desktop], { cwd, encoding: "utf8", timeout: 15000 });
  assert.equal(collision.status, 1);
  assert.match(collision.stderr, /Port 5173 is already in use/);
});

await start([desktop], async () => {
  const module = origin => fetch(vite + "/main.tsx", { headers: { Origin: origin } });
  const response = await module(desktop);
  assert.equal(response.headers.get("access-control-allow-origin"), desktop);
  assert.match(await response.text(), /import\.meta\.hot\.accept/);
  const other = "https://example.org";
  const cors = (await module(other)).headers.get("access-control-allow-origin");
  assert.ok(cors === null || cors === desktop);
});
