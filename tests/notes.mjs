import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import { runInNewContext } from 'node:vm';

const source = readFileSync(new URL('../samples/Notes/notes.js', import.meta.url), 'utf8');
function open({ busy = 0, readFailure, save, interrupted = false, closeOnMount = false } = {}) {
  const draft = { readOnly: true }, status = {};
  const review = { hidden: true }, resume = {}, discard = {};
  const calls = [], delays = [], writes = [];
  const timers = new Map();
  let flush;
  const api = {
    ready: true,
    on(name, listener) { assert.equal(name, 'flush'); flush = listener; },
    async call(name) {
      calls.push(name);
      if (name === 'mounted' && closeOnMount) await flush();
      return 'ok';
    },
    async invoke(name, input) {
      if (name === 'read') {
        if (busy-- > 0) throw { code: 'busy' };
        if (readFailure) throw { code: readFailure };
        return input === 0 ? { text: '日🚲', last: false, interrupted } :
               input === 3 ? { text: '本', last: true, interrupted } : null;
      }
      assert.equal(name, 'save');
      writes.push(input);
      return save ? save(input) : true;
    }
  };
  const ready = runInNewContext(source, {
    window: { frameDesktop: api },
    document: { getElementById: id => ({ draft, status, review, resume, discard })[id] },
    setTimeout(fn, ms) {
      if (ms === 250) timers.set(fn, true);
      else { delays.push(ms); queueMicrotask(fn); }
      return fn;
    },
    clearTimeout(fn) { timers.delete(fn); }
  });
  return { ready, draft, status, writes, calls, delays, timers, close: () => flush(),
    review, resume: () => resume.onclick(), discard: () => discard.onclick() };
}

const app = open({ busy: 3 });
await app.ready;
assert.deepEqual(app.delays, [100, 200, 400]);
assert.equal(app.draft.value, '日🚲本');
assert.equal(app.draft.readOnly, false);
// A keystroke immediately followed by a close. The delayed save hasn't run yet.
app.draft.value += 'd';
app.draft.oninput();
assert.equal(app.timers.size, 1);
const closing = app.close();
assert.equal(app.draft.readOnly, true);
await Promise.all([closing, app.close()]);
assert.equal(app.timers.size, 0);
assert.deepEqual(app.writes, ['日🚲本d']);
assert.deepEqual(app.calls, ['mounted', 'finishClose']);

for (const reason of ['busy', 'invalid_payload']) {
  const failed = open({ readFailure: reason });
  await failed.ready;
  assert.deepEqual(failed.delays, reason === 'busy' ? [100, 200, 400] : []);
  assert.equal(failed.draft.readOnly, true);
  assert.deepEqual(failed.calls, []);
}

// Never retry writes blindly, and never grant consent for a stale snapshot.
let fail = true;
const guarded = open({ save() {
  if (fail) throw { code: 'busy' };
  guarded.draft.value = 'changed during save';
  return true;
} });
await guarded.ready;
guarded.draft.value = 'unsaved';
await guarded.close();
assert.deepEqual(guarded.writes, ['unsaved']);
assert.deepEqual(guarded.calls, ['mounted']);
assert.equal(guarded.draft.readOnly, false);
assert.equal(guarded.draft.value, 'unsaved');
fail = false;
await guarded.close();
assert.deepEqual(guarded.calls, ['mounted']);
assert.equal(guarded.draft.readOnly, false);
assert.equal(guarded.draft.value, 'changed during save');

// An interrupted save is for review. Even a close request must not replay it.
const recovered = open({ interrupted: true, busy: 1, closeOnMount: true });
await recovered.ready;
assert.equal(recovered.draft.value, '日🚲本');
assert.equal(recovered.draft.readOnly, true);
assert.equal(recovered.review.hidden, false);
recovered.draft.oninput();
await recovered.close();
assert.equal(recovered.timers.size, 0);
assert.deepEqual(recovered.writes, []);
assert.deepEqual(recovered.calls, ['mounted']);
await recovered.resume();
assert.equal(recovered.review.hidden, true);
assert.equal(recovered.draft.readOnly, false);
assert.deepEqual(recovered.writes, []);
recovered.draft.value += '!';
await recovered.close();
assert.deepEqual(recovered.writes, ['日🚲本!']);
assert.deepEqual(recovered.calls, ['mounted', 'resume', 'finishClose']);

// A stale discard action cannot grant permission to close after a failed save.
const resumed = open({ interrupted: true, save() { throw { code: 'busy' }; } });
await resumed.ready;
await resumed.resume();
await resumed.close();
await resumed.discard();
assert.deepEqual(resumed.calls, ['mounted', 'resume']);
assert.equal(resumed.draft.readOnly, false);
assert.deepEqual(resumed.writes, ['日🚲本']);

const discarded = open({ interrupted: true });
await discarded.ready;
await discarded.discard();
assert.deepEqual(discarded.writes, []);
assert.deepEqual(discarded.calls, ['mounted', 'discardAndClose']);
console.log('PASS Notes paging, read retries, interrupted saves and close handshake');
