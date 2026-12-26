import { readFileSync } from 'node:fs';
import { createContext, runInContext } from 'node:vm';

const path = process.argv[2] ?? 'src/Frame/Frame.js';
const base = readFileSync(path, 'utf8').replaceAll('\r\n', '\n').trimEnd() + '\n';
function installMock(mode) {
  window.sent = [];
  window.readyCount = 0;
  window.addEventListener('frame-ready', () => ++window.readyCount);
  const post = raw => {
    if (window.refuseSend) throw Error('Transport unavailable');
    if (typeof raw !== 'string') throw Error('Expected a string on the wire');
    window.sent.push(JSON.parse(raw));
  };
  if (mode === 'webview2') {
    const wv = new EventTarget();
    wv.postMessage = post;
    window.chrome = { webview: wv };
    window.deliverRaw = data => wv.dispatchEvent(new MessageEvent('message', { data }));
  } else if (mode === 'webkit') {
    window.webkit = { messageHandlers: { frame: { postMessage: post } } };
    window.deliverRaw = data => window.__frameReceive(data);
  }
}

async function checkPage() {
  function check(value, label) { if (!value) throw Error(label); }
  const api = window.frameDesktop;
  const deliver = obj => window.deliverRaw(JSON.stringify(obj));
  check(Object.isFrozen(api) && !api.ready, 'initial state');
  check((await api.call('mounted')) === null && !sent.length, 'premature send');
  deliverRaw('{');
  deliver({ v: 2, token: 'wrong version' });
  check(!api.ready && !readyCount, 'invalid challenge');
  const token = 'A'.repeat(64);
  deliver({ v: 1, token });
  check(api.ready && readyCount === 1, 'ready event');
  for (const invalid of [null, 1, {}, '', 'two words', 'x'.repeat(65)]) {
    check(await api.call(invalid) === null && !sent.length, 'invalid command ignored');
  }
  let value = 'pending';
  const reply = api.call('mounted').then(x => value = x);
  check(JSON.stringify(sent[0]) === JSON.stringify({v:1, id:1, token, command:'mounted'}), 'envelope');
  check((await api.call('expand')) === null && sent.length === 1, 'single pending request');
  deliver({ v:1, id:2, value:'wrong' });
  await Promise.resolve();
  check(value === 'pending', 'unmatched reply');
  deliver({ v:1, id:1, value:'ok' });
  check((await reply) === 'ok', 'matching reply');
  let resumed = 0;
  window.addEventListener('frame-resumed', () => ++resumed);
  deliver({ v:1, resumed:true });
  check(resumed === 1 && readyCount === 1, 'resume preserves the original challenge');
  window.refuseSend = true;
  check(await api.call('compact') === null, 'failed transport settles the request');
  window.refuseSend = false;
  const previous = api.call('compact');
  check(sent[1].id === 3, 'retry after transport error');
  deliver({ v: 1, token: 'B'.repeat(64) });
  check(await previous === null, 'new challenge releases the previous request');
  const task = api.call('compact');
  check(sent[2].id === 4 && sent[2].token === 'B'.repeat(64), 'use the new challenge');
  dispatchEvent(new Event('pagehide'));
  check((await task) === null && !api.ready, 'page exit');
}

for (const mode of ['webview2', 'webkit', 'absent']) {
  for (const isChild of [false, true]) {
    const target = new EventTarget();
    const timers = new Set();
    const env = createContext({
      EventTarget, Event, MessageEvent, location: { href: 'http://127.0.0.1:45000/' },
      addEventListener: target.addEventListener.bind(target),
      dispatchEvent: target.dispatchEvent.bind(target),
      setTimeout: (fn, ms) => { const h = setTimeout(fn, ms); timers.add(h); return h; },
      clearTimeout
    });
    try {
      runInContext('globalThis.window = globalThis.self = globalThis.top = globalThis', env);
      if (isChild) runInContext('globalThis.top = {}', env);
      runInContext('(' + installMock.toString() + ')(' + JSON.stringify(mode) + ')', env);
      runInContext(base, env);
      if (isChild || mode === 'absent') {
        if (env.frameDesktop !== undefined) throw Error("Unexpected bridge");
      } else {
        const timeout = new Promise((_, reject) =>
          timers.add(setTimeout(() => reject(Error('No reply')), 2000)));
        await Promise.race([runInContext('(' + checkPage.toString() + ')()', env), timeout]);
      }
      console.log('PASS', mode, isChild ? 'child frame' : 'top frame');
    } finally {
      for (const t of timers) clearTimeout(t);
    }
  }
}
