import assert from 'node:assert/strict';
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
  async function fails(promise, code) {
    try { await promise; }
    catch (e) { check(e.name === 'FrameError' && e.code === code, 'unexpected error ' + e); return; }
    throw Error('expected ' + code);
  }
  const api = window.frameDesktop;
  await fails(api.invoke('foo', {}), 'not_ready');
  const deliver = obj => window.deliverRaw(JSON.stringify(obj));
  check(Object.isFrozen(api) && !api.ready, 'initial state');
  check((await api.call('mounted')) === null && !sent.length, 'premature send');
  deliverRaw('{');
  deliver({ v: 2, token: 'wrong version' });
  deliver({ v: 1, token: 'no channel' });
  deliver({ v: 1, token: 'empty channel', channel: '' });
  check(!api.ready && !readyCount, 'invalid challenge');
  const token = 'A'.repeat(64);
  const channel = '850bdd50-15dc-4eb4-85c1-633d75fff925';
  const event = { v: 2, channel, event: 'progress', value: { completed: 2 } };
  const events = [];
  const listener = value => events.push(value);
  const remove = api.on('progress', listener);
  deliver(event);
  deliver({ v: 1, token, channel });
  check(api.ready && readyCount === 1, 'ready event');
  deliver({ ...event, channel: 'other' });
  deliver({ ...event, v: 1 });
  deliver({ ...event, event: 'Progress' });
  deliver({ ...event, value: undefined });
  deliver({ ...event, value: 'x'.repeat(65536) });
  check(!events.length, 'ignore premature, malformed, stale and unmatched events');
  const errors = [];
  window.reportError = error => errors.push(error.message);
  api.on('progress', () => { throw Error('sync'); });
  api.on('progress', async () => { throw Error('async'); });
  const removeSecond = api.on('progress', listener);
  deliver(event);
  await Promise.resolve();
  check(errors.join() === 'sync,async' && events.length === 2 && events[1].completed === 2,
        'listener failures are reported and isolated');
  remove();
  remove();
  deliver({ ...event, value: null });
  check(events.length === 3 && events[2] === null, 'idempotent unsubscribe preserves duplicate subscription');
  removeSecond();
  const staleSubscription = api.on('progress', listener);
  for (const args of [['', listener], ['other name', listener], ['x'.repeat(65), listener], ['valid', 2]]) {
    let invalid = false;
    try { api.on(...args); } catch (error) { invalid = error instanceof TypeError; }
    check(invalid, 'invalid subscription');
  }
  for (const invalid of [null, 1, {}, '', 'two words', 'x'.repeat(65)]) {
    check(await api.call(invalid) === null && !sent.length, 'invalid command ignored');
  }
  let value = 'pending';
  const reply = api.call('mounted').then(x => value = x);
  check(JSON.stringify(sent[0]) === JSON.stringify({v:1, id:1, token, command:'mounted'}), 'envelope');
  const second = api.call('expand');
  check(sent.length === 2, 'two pending requests');
  deliver({ v:1, channel, id:2, value:'second' });
  check((await second) === 'second', 'out of order response');
  await Promise.resolve();
  check(value === 'pending', 'unmatched reply');
  deliver({ v:1, channel, id:1, value:'ok' });
  check((await reply) === 'ok', 'matching reply');
  let resumed = 0;
  window.addEventListener('frame-resumed', () => ++resumed);
  deliver({ v:1, resumed:true });
  deliver({ v:1, channel:'old', resumed:true });
  check(resumed === 0, 'ignore stale or unscoped resume');
  deliver({ v:1, channel, resumed:true });
  check(resumed === 1 && readyCount === 1, 'resume preserves the original challenge');
  window.refuseSend = true;
  check(await api.call('compact') === null, 'failed transport settles the request');
  window.refuseSend = false;
  const previous = api.call('compact');
  check(sent[2].id === 4, 'retry after transport error');
  const nextChannel = '73c8543c-52c4-4adc-a9f2-e03a6316a3ba';
  deliver({ v: 1, token: 'B'.repeat(64), channel: nextChannel });
  check(await previous === null, 'new challenge releases the previous request');
  deliver({ ...event, channel: nextChannel });
  check(events.length === 3, 'new challenge releases old listeners');
  api.on('progress', listener);
  staleSubscription();
  deliver(event);
  check(events.length === 3, 'a late delivery cannot reach a replacement document');
  const task = api.call('compact');
  check(sent[3].id === 5 && sent[3].token === 'B'.repeat(64), 'use the new challenge');
  deliver({ v: 1, channel: nextChannel, id: 5, value: null });
  check(await task === null, 'legacy unknown command returns null');
  const payload = { name: '猫', nested: [2, false] };
  const alpha = api.invoke('search', payload);
  const beta = api.invoke('search', { name: 'β' }, { timeoutMs: 500 });
  check(sent.at(-2).v === 2 && sent.at(-2).payload.name === '猫' &&
        sent.at(-2).timeoutMs === 30000 && sent.at(-1).timeoutMs === 500, 'typed envelopes');
  deliver({ v: 1, channel: nextChannel, id: 6, value: 'wrong version' });
  deliver({ ...event, channel: nextChannel, id: 6 });
  deliver({ ...event, channel: nextChannel });
  check(events.length === 4, 'event cannot settle a command or include its id');
  deliver({ v: 2, channel: nextChannel, id: 7, value: payload });
  check((await beta).nested[1] === false, 'typed response');
  deliver({ v: 2, channel: nextChannel, id: 6, error: 'unknown_command' });
  await fails(alpha, 'unknown_command');

  const controller = new AbortController();
  const cancelled = api.invoke('search', payload, { signal: controller.signal });
  controller.abort();
  await fails(cancelled, 'cancelled');
  check(sent.at(-1).cancel === 8 && sent.at(-1).id === 9, 'cancel notifies host');
  deliver({ v: 2, channel: nextChannel, id: 8, value: 'late' });
  await fails(api.invoke('search', payload, { timeoutMs: 10 }), 'timeout');
  check(sent.at(-1).cancel === 10, 'timeout notifies host');
  const count = sent.length;
  await fails(api.invoke('search', payload, { signal: controller.signal }), 'cancelled');
  await fails(api.invoke('search', payload, { timeoutMs: 120001 }), 'invalid_options');
  for (const options of [null, 10, 'slow', [], { get timeoutMs() { throw Error('bad input'); } }]) {
    await fails(api.invoke('search', payload, options), 'invalid_options');
  }
  await fails(api.invoke('search', 'a'.repeat(65536)), 'request_too_large');
  await fails(api.invoke('search', 1n), 'invalid_payload');
  await fails(api.invoke('search', { toJSON() {} }), 'invalid_payload');
  await fails(api.invoke('search', Array.from({ length: 32 }).reduce(v => [v], 1)), 'invalid_payload');
  check(sent.length === count, 'failed validation cannot dispatch');
  const stale = api.invoke('search', payload);
  const oldId = sent.at(-1).id;
  location.href += '#next';
  const fresh = api.invoke('search', payload);
  const newId = sent.at(-1).id;
  dispatchEvent(Object.assign(new Event('hashchange'), { newURL: location.href }));
  check(sent.at(-2).hashChanged === true && sent.at(-2).token === 'B'.repeat(64), 'authenticate hash changes');
  check(sent.at(-1).cancel === oldId, 'a hash change cancels only stale work');
  await fails(stale, 'cancelled');
  deliver({ v: 2, channel: nextChannel, id: oldId, value: 'stale' });
  deliver({ v: 2, channel: nextChannel, id: newId, value: 'fresh' });
  check(await fresh === 'fresh', 'keep work for the new hash');

  const interrupted = Array.from({length: 31}, () => api.invoke('search', payload));
  const legacy = api.call('compact');
  const cutoff = sent.at(-1).id;
  const cancel = { v: 1, channel: nextChannel, cancelThrough: cutoff };
  const confirm = '309ff7d2-3acc-4aa9-89d7-50ae9912e189';
  deliver({ v: 1, channel, confirm });
  deliver({ v: 1, channel: nextChannel, confirm, extra: true });
  check(sent.at(-1).id === cutoff, 'ignore stale and malformed confirmation requests');
  deliver({ v: 1, channel: nextChannel, confirm });
  check(sent.at(-1).id === cutoff + 1 && sent.at(-1).token === 'B'.repeat(64) &&
        sent.at(-1).confirm === confirm, 'confirm a surviving page even with all slots busy');
  deliver({ ...cancel, channel });
  deliver({ ...cancel, cancelThrough: cutoff + 2 });
  deliver({ ...cancel, v: 2 });
  await fails(api.invoke('search', payload), 'busy');
  const cancelledBatch = Promise.all(interrupted.map(p => fails(p, 'cancelled')));
  deliver(cancel);
  await cancelledBatch;
  check(await legacy === null && api.ready && readyCount === 2, 'release slots without a new challenge');
  const afterStop = api.invoke('search', payload);
  deliver(cancel);
  deliver({ v: 2, channel: nextChannel, id: cutoff + 2, value: 'active' });
  check(await afterStop === 'active', 'delayed cancellation cannot affect later requests');

  const batch = Array.from({length: 32}, () => api.invoke('search', payload));
  await fails(api.invoke('search', payload), 'busy');
  const all = Promise.all(batch.map(p => fails(p, 'cancelled')));
  deliver({ v: 1, token: 'C'.repeat(64), channel: '415146f4-8ed4-4104-b7c7-7eedd4048a05' });
  await all;
  const closing = api.call('compact');
  api.on('progress', listener);
  dispatchEvent(new Event('pagehide'));
  check((await closing) === null && !api.ready, 'page exit');
  deliver({ v: 1, token, channel });
  deliver(event);
  check(events.length === 4, 'page exit removes listeners');
}

function createPage(mode, timers, isChild = false) {
  const target = new EventTarget();
  const env = createContext({
    EventTarget, Event, MessageEvent, AbortController, AbortSignal, location: { href: 'http://127.0.0.1:45000/' },
    addEventListener: target.addEventListener.bind(target),
    dispatchEvent: target.dispatchEvent.bind(target),
    setTimeout: (fn, ms) => { const h = setTimeout(fn, ms); timers.add(h); return h; },
    clearTimeout
  });
  runInContext('globalThis.window = globalThis.self = globalThis.top = globalThis', env);
  if (isChild) runInContext('globalThis.top = {}', env);
  runInContext('(' + installMock.toString() + ')(' + JSON.stringify(mode) + ')', env);
  runInContext(base, env);
  return env;
}

// Advance only the JS clock. A picker can outlive the command deadline by hours.
async function checkDialog(mode, timers) {
  const env = createPage(mode, timers);
  let clock = 0;
  const alarms = new Set();
  env.setTimeout = (fn, delay) => {
    const alarm = { fn, when: clock + delay };
    alarms.add(alarm);
    return alarm;
  };
  env.clearTimeout = alarm => alarms.delete(alarm);
  const advance = ms => {
    clock += ms;
    for (const alarm of alarms)
      if (alarm.when <= clock && alarms.delete(alarm)) alarm.fn();
  };
  const channel = '58e74268-044c-4056-9578-99575dd447c8';
  const send = reply => env.deliverRaw(JSON.stringify({ channel, ...reply }));
  const api = env.frameDesktop;
  await assert.rejects(api.callDialog('save'), { code: 'not_ready' });
  send({ v: 1, token: 'A'.repeat(64) });
  await assert.rejects(api.callDialog('bad name'), { code: 'invalid_command' });
  for (const v of [1, 3]) {
    const pick = v === 3 ? api.callDialog : api.call;
    let complete = false;
    const result = pick('save').then(value => { complete = true; return value; });
    const { id, v: version } = env.sent.at(-1);
    assert.equal(version, v);
    const ordinary = api.call('other');
    send({ v, id, dialog: true });
    advance(3_600_000);
    assert.equal(await ordinary, null);
    assert.equal(complete, false);
    send({ v, id, value: 'selected' });
    assert.equal(await result, 'selected');

    const dismissed = pick('save');
    const next = env.sent.at(-1).id;
    send({ v, id: next, dialog: true });
    advance(121000);
    send({ v, id: next, value: null });
    assert.equal(await dismissed, null);
  }
  for (const error of ['handler_failed', 'unknown_command', 'busy', 'response_too_large']) {
    const result = api.callDialog('read');
    send({ v: 3, id: env.sent.at(-1).id, error });
    await assert.rejects(result, { code: error });
  }
  const dropped = api.callDialog('save');
  const id = env.sent.at(-1).id;
  // No legitimate picker start. None of these should suppress the timeout.
  send({ v: 3, id, dialog: true, channel: 'other' });
  send({ v: 1, id, dialog: true });
  send({ v: 3, id, dialog: true, extra: 1 });
  send({ v: 3, id, dialog: 'true' });
  const typed = api.invoke('run', {});
  send({ v: 2, id: env.sent.at(-1).id, dialog: true });
  advance(120000);
  await assert.rejects(dropped, { code: 'timeout' });
  await assert.rejects(typed, { code: 'timeout' });
  const live = api.callDialog('save');
  send({ v: 3, id: env.sent.at(-1).id, dialog: true });
  send({ v: 1, revoked: true, channel: 'other' });
  assert.equal(api.ready, true);
  send({ v: 1, revoked: true });
  await assert.rejects(live, { code: 'cancelled' });
  assert.equal(api.ready, false);
  send({ v: 1, token: 'D'.repeat(64) });
  const stale = api.callDialog('save');
  send({ v: 3, id: env.sent.at(-1).id, dialog: true });
  send({ v: 1, token: 'B'.repeat(64), channel: 'next' });
  await assert.rejects(stale, { code: 'cancelled' });
  assert.equal(alarms.size, 0);
}

async function checkReload(mode, timers) {
  const oldChannel = '850bdd50-15dc-4eb4-85c1-633d75fff925';
  const newChannel = '73c8543c-52c4-4adc-a9f2-e03a6316a3ba';
  for (const reply of [{ v: 2, value: 'old' }, { v: 2, error: 'handler_failed' }, { v: 1, value: 'old' }]) {
    function start(channel, token) {
      const env = createPage(mode, timers);
      env.deliverRaw(JSON.stringify({ v: 1, token, channel }));
      const api = env.frameDesktop;
      const result = reply.v === 1 ? api.call('read') : api.invoke('read', {});
      assert.equal(env.sent[0].id, 1);
      return { env, result };
    }
    const old = start(oldChannel, 'A'.repeat(64));
    const queued = JSON.stringify({ ...reply, channel: oldChannel, id: 1 });
    old.env.dispatchEvent(new Event('pagehide'));
    if (reply.v === 1) assert.equal(await old.result, null);
    else await assert.rejects(old.result, { code: 'cancelled' });

    // A reload has a new JS global at the same URL, starting its sequence at 1 again.
    const fresh = start(newChannel, 'B'.repeat(64));
    fresh.env.deliverRaw(queued);
    fresh.env.deliverRaw(JSON.stringify({ ...reply, id: 1 }));
    fresh.env.deliverRaw(JSON.stringify({ v: reply.v, channel: newChannel, id: 1, value: 'fresh' }));
    assert.equal(await fresh.result, 'fresh');
  }
}

for (const mode of ['webview2', 'webkit', 'absent']) {
  for (const isChild of [false, true]) {
    const timers = new Set();
    try {
      const env = createPage(mode, timers, isChild);
      if (isChild || mode === 'absent') {
        if (env.frameDesktop !== undefined) throw Error("Unexpected bridge");
      } else {
        const timeout = new Promise((_, reject) =>
          timers.add(setTimeout(() => reject(Error('No reply')), 2000)));
        await Promise.race([runInContext('(' + checkPage.toString() + ')()', env), timeout]);
        await Promise.race([checkReload(mode, timers), timeout]);
        await Promise.race([checkDialog(mode, timers), timeout]);
      }
      console.log('PASS', mode, isChild ? 'child frame' : 'top frame');
    } finally {
      for (const t of timers) clearTimeout(t);
    }
  }
}
