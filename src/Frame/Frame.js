// Load before the application entry point. The host delivers a fresh challenge on document load.
(() => {
  const channel = window.external;
  if (self !== top || !channel?.receiveMessage || !channel.sendMessage) return;
  let token, id = 0, pending;
  channel.receiveMessage(raw => {
    let reply;
    try { reply = JSON.parse(raw); } catch { return; }
    if (reply?.v !== 1) return;
    if (typeof reply.token === 'string') {
      token = reply.token;
      window.dispatchEvent(new Event('frame-ready'));
    } else if (pending && reply.id === pending.id) {
      pending.finish(reply.value);
    }
  });
  window.frameDesktop = Object.freeze({
    get ready() { return Boolean(token); },
    call(command) {
      if (!token || pending) return Promise.resolve(null);
      return new Promise(resolve => {
        const timer = setTimeout(() => finish(null), 120000);
        function finish(value) {
          clearTimeout(timer);
          pending = undefined;
          resolve(value);
        }
        pending = { id: ++id, finish, href: location.href };
        channel.sendMessage(JSON.stringify({v: 1, id, token, command}));
      });
    }
  });
  addEventListener('hashchange', () => {
    if (pending && pending.href !== location.href) pending.finish(null);
  });
  addEventListener('pagehide', () => { token = undefined; pending?.finish(null); });
})();
