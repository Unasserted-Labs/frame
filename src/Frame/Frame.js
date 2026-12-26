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
  let token, id = 0, pending;
  channel.receiveMessage(raw => {
    let reply;
    try { reply = JSON.parse(raw); } catch { return; }
    if (reply?.v !== 1) return;
    if (typeof reply.token === 'string') {
      pending?.finish(null);
      token = reply.token;
      window.dispatchEvent(new Event('frame-ready'));
    } else if (token && reply.resumed === true) {
      window.dispatchEvent(new Event('frame-resumed'));
    } else if (pending && reply.id === pending.id) {
      pending.finish(typeof reply.value === 'string' ? reply.value : null);
    }
  });
  window.frameDesktop = Object.freeze({
    get ready() { return Boolean(token); },
    call(command) {
      if (!token || pending || typeof command !== 'string' || !/^[A-Za-z0-9]{1,64}$/.test(command))
        return Promise.resolve(null);
      return new Promise(resolve => {
        const timer = setTimeout(() => finish(null), 120000);
        function finish(value) {
          clearTimeout(timer);
          pending = undefined;
          resolve(value);
        }
        pending = { id: ++id, finish, href: location.href };
        try {
          channel.sendMessage(JSON.stringify({ v: 1, id, token, command }));
        } catch {
          // A closing transport can reject the send synchronously.
          finish(null);
        }
      });
    }
  });
  addEventListener('hashchange', () => {
    if (pending && pending.href !== location.href) pending.finish(null);
  });
  addEventListener('pagehide', () => { token = undefined; pending?.finish(null); });
})();
