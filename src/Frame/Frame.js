// Load before the application entry point. The host delivers a fresh challenge on document load.
(() => {
  if (self !== top) return;
  const edge = window.chrome?.webview;
  const kit = window.webkit?.messageHandlers?.frame;
  if (!edge && !kit) return;
  const channel = {
    sendMessage(raw) {
      if (edge) edge.postMessage(raw);
      else kit.postMessage(raw);
    },
    receiveMessage(receive) {
      if (edge) {
        edge.addEventListener("message", e => receive(e.data));
      } else {
        Object.defineProperty(window, "__frameReceive", {
          value: receive
        });
      }
    }
  };
  const pending = new Map();
  let token, id = 0;

  function error(code) {
    return Object.assign(new Error('FRAME: ' + code), { name: 'FrameError', code });
  }

  function invalidate() {
    token = undefined;
    for (const task of pending.values()) task.finish('cancelled');
  }

  channel.receiveMessage(raw => {
    let reply;
    try { reply = JSON.parse(raw); } catch { return; }
    if (reply?.v === 1 && typeof reply.token === 'string') {
      invalidate();
      token = reply.token;
      window.dispatchEvent(new Event('frame-ready'));
    } else if (token && reply?.v === 1 && reply.resumed === true) {
      window.dispatchEvent(new Event('frame-resumed'));
    } else {
      const task = pending.get(reply?.id);
      if (!task || task.version !== reply.v) return;
      if (reply.v === 1) task.finish(null, typeof reply.value === 'string' ? reply.value : null);
      else if (typeof reply.error === 'string') task.finish(reply.error);
      else if (Object.prototype.hasOwnProperty.call(reply, 'value')) task.finish(null, reply.value);
    }
  });

  // Validate the actual serialized shape, including the result of any toJSON methods.
  // Invalid wire envelopes are deliberately ignored by the native side.
  function fitsDepth(value, depth = 1) {
    if (value === null || typeof value !== 'object') return true;
    return depth < 32 && Object.values(value).every(child => fitsDepth(child, depth + 1));
  }

  function send(version, command, payload, timeoutMs, signal) {
    const fail = code => version === 1 ? Promise.resolve(null) : Promise.reject(error(code));
    if (!token) return fail('not_ready');
    if (pending.size >= 32) return fail('busy');
    if (typeof command !== 'string' || !/^[A-Za-z0-9]{1,64}$/.test(command)) return fail('invalid_command');
    if (!Number.isInteger(timeoutMs) || timeoutMs < 1 || timeoutMs > 120000 ||
        (signal != null && !(signal instanceof AbortSignal))) return fail('invalid_options');
    if (signal?.aborted) return fail('cancelled');

    const request = { v: version, id: ++id, token, command };
    if (version === 2) {
      if (payload == null || typeof payload === 'function' || typeof payload === 'symbol') return fail('invalid_payload');
      request.payload = payload;
      request.timeoutMs = timeoutMs;
    }
    let raw;
    try { raw = JSON.stringify(request); } catch { return fail('invalid_payload'); }
    // A custom serializer may have called into the bridge again.
    if (request.id !== id || request.token !== token || signal?.aborted) return fail('cancelled');
    if (raw.length > 65536) return fail('request_too_large');
    if (version === 2) {
      const input = JSON.parse(raw).payload;
      if (input == null || !fitsDepth(input)) return fail('invalid_payload');
    }

    return new Promise((resolve, reject) => {
      const timer = setTimeout(() => cancel('timeout'), timeoutMs);
      const abort = () => cancel('cancelled');
      function finish(code, value) {
        if (!pending.delete(request.id)) return;
        clearTimeout(timer);
        signal?.removeEventListener('abort', abort);
        if (!code) resolve(value);
        else if (version === 1) resolve(null);
        else reject(error(code));
      }
      function cancel(code) {
        finish(code);
        if (version === 2 && token === request.token) {
          try { channel.sendMessage(JSON.stringify({ v: 2, id: ++id, token, cancel: request.id })); }
          catch { /* The host also enforces the deadline. */ }
        }
      }
      pending.set(request.id, { version, finish, cancel, href: location.href });
      signal?.addEventListener('abort', abort, { once: true });
      try { channel.sendMessage(raw); }
      catch { finish('transport_unavailable'); }
    });
  }

  window.frameDesktop = Object.freeze({
    get ready() { return Boolean(token); },
    call(command) { return send(1, command, undefined, 120000); },
    invoke(command, payload, { timeoutMs = 30000, signal } = {}) {
      return send(2, command, payload, timeoutMs, signal);
    }
  });
  addEventListener('hashchange', () => {
    for (const task of pending.values())
      if (task.href !== location.href) task.cancel('cancelled');
  });
  addEventListener('pagehide', invalidate);
})();
