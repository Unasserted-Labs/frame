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
  const listeners = new Map();
  let token, documentChannel, id = 0;

  function error(code) {
    return Object.assign(new Error('FRAME: ' + code), { name: 'FrameError', code });
  }

  function invalidate() {
    token = documentChannel = undefined;
    for (const group of listeners.values()) group.clear();
    listeners.clear();
    for (const task of pending.values()) task.finish('cancelled');
  }

  function validName(name) {
    return typeof name === 'string' && /^[A-Za-z0-9]{1,64}$/.test(name);
  }

  function on(name, listener) {
    if (!validName(name) || typeof listener !== 'function') throw new TypeError('Invalid FRAME subscription');
    if (!listeners.has(name)) listeners.set(name, new Set());
    const group = listeners.get(name);
    // Registering the same listener twice creates independent subscriptions.
    const callback = value => listener(value);
    group.add(callback);
    return () => {
      if (group.delete(callback) && !group.size) listeners.delete(name);
    };
  }

  function report(error) {
    if (window.reportError) window.reportError(error);
    else console.error(error);
  }

  function emit({ event, value }) {
    const group = listeners.get(event);
    if (!group) return;
    for (const callback of [...group]) {
      if (!group.has(callback)) continue;
      try {
        const result = callback(value);
        if (typeof result?.then === 'function') Promise.resolve(result).catch(report);
      } catch (error) { report(error); }
    }
  }

  channel.receiveMessage(raw => {
    if (typeof raw !== 'string' || raw.length > 65536) return;
    let reply;
    try { reply = JSON.parse(raw); } catch { return; }
    if (typeof reply?.channel !== 'string' || !reply.channel) return;
    if (reply.v === 1 && typeof reply.token === 'string' && reply.token && Object.keys(reply).length === 3) {
      // Preserve subscriptions installed before the initial challenge.
      if (token) invalidate();
      token = reply.token;
      documentChannel = reply.channel;
      window.dispatchEvent(new Event('frame-ready'));
      return;
    }
    // A transport may deliver a queued response after a reload has reused the request id.
    if (!token || reply.channel !== documentChannel) return;
    if (reply.event !== undefined) {
      if (reply.v === 2 && validName(reply.event) && Object.keys(reply).length === 4 &&
          Object.prototype.hasOwnProperty.call(reply, 'value')) emit(reply);
    } else if (reply.v === 1 && reply.revoked === true && Object.keys(reply).length === 3) {
      invalidate();
    } else if (reply.v === 1 && reply.resumed === true && Object.keys(reply).length === 3) {
      window.dispatchEvent(new Event('frame-resumed'));
    } else if (reply.v === 1 && typeof reply.confirm === 'string' && reply.confirm.length === 36 &&
               Object.keys(reply).length === 3) {
      // A history router may have changed paths without sending a command.
      // This control reply must work even when all application slots are in use.
      try { channel.sendMessage(JSON.stringify({ v: 1, id: ++id, token, confirm: reply.confirm })); }
      catch { /* The host keeps the document paused without proof. */ }
    } else if (reply.v === 1 && Number.isSafeInteger(reply.cancelThrough) && reply.cancelThrough > 0 &&
               reply.cancelThrough <= id && Object.keys(reply).length === 3) {
      for (const [key, task] of pending)
        if (key <= reply.cancelThrough) task.finish('cancelled');
    } else {
      const task = pending.get(reply.id);
      if (!task || task.version !== reply.v || Object.keys(reply).length !== 4) return;
      // Pause the dispatch deadline only for a matching native picker. The final
      // reply (or document invalidation) still owns the pending slot.
      if (reply.v !== 2 && reply.dialog === true) clearTimeout(task.timer);
      else if (reply.v !== 1 && typeof reply.error === 'string') task.finish(reply.error);
      else if (Object.prototype.hasOwnProperty.call(reply, 'value') &&
               (reply.v === 2 || reply.value === null || typeof reply.value === 'string'))
        task.finish(null, reply.value);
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
    if (!validName(command)) return fail('invalid_command');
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
      pending.set(request.id, { version, finish, cancel, timer, href: location.href });
      signal?.addEventListener('abort', abort, { once: true });
      try { channel.sendMessage(raw); }
      catch { finish('transport_unavailable'); }
    });
  }

  window.frameDesktop = Object.freeze({
    get ready() { return Boolean(token); },
    on,
    call(command) { return send(1, command, undefined, 120000); },
    callDialog(command) { return send(3, command, undefined, 120000); },
    invoke(command, payload, options = {}) {
      // Validate the options before allocating a request ID or touching the transport.
      try {
        if (options === null || typeof options !== 'object' || Array.isArray(options))
          return Promise.reject(error('invalid_options'));
        const { timeoutMs = 30000, signal } = options;
        return send(2, command, payload, timeoutMs, signal);
      } catch {
        return Promise.reject(error('invalid_options'));
      }
    }
  });
  addEventListener('hashchange', event => {
    // pushState may have moved to another allowed route since our last call.
    // Report the completed fragment transition before application listeners run.
    if (token && event.newURL === location.href) {
      try { channel.sendMessage(JSON.stringify({ v: 1, id: ++id, token, hashChanged: true })); }
      catch { /* Pending work still observes its local cancellation below. */ }
    }
    for (const task of pending.values())
      if (task.href !== location.href) task.cancel('cancelled');
  });
  addEventListener('pagehide', invalidate);
})();
