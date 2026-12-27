// Retry only idempotent reads. A newly loaded page can share the host's worker
// budget with cancelled handlers finishing their cleanup in the old document.
async function readPage(api, offset) {
  for (const delay of [0, 100, 200, 400]) {
    if (delay) await new Promise(resolve => setTimeout(resolve, delay));
    try { return await api.invoke("read", offset); }
    catch (error) {
      if (error.code !== "busy" || delay === 400) throw error;
    }
  }
}

async function start() {
  const api = window.frameDesktop;
  const draft = document.getElementById("draft");
  const status = document.getElementById("status");
  let timer;
  let closing = false;
  let writes = Promise.resolve();

  function save(text) {
    // Preserve edit order. A failed save must not poison the next explicit save.
    writes = writes.catch(() => {}).then(() => api.invoke("save", text));
    return writes;
  }

  function failed() {
    status.textContent = "Could not save. Keep this window open and try again.";
  }

  try {
    let text = "";
    for (;;) {
      const page = await readPage(api, text.length);
      text += page.text;
      if (page.last) break;
    }
    draft.value = text;
    draft.oninput = () => {
      clearTimeout(timer);
      status.textContent = "Unsaved changes";
      timer = setTimeout(async () => {
        const snapshot = draft.value;
        try {
          await save(snapshot);
          if (draft.value === snapshot) status.textContent = "Saved";
        } catch { failed(); }
      }, 250);
    };
    api.on("flush", async () => {
      if (closing) return;
      closing = true;
      draft.readOnly = true;
      clearTimeout(timer);
      try {
        // Snapshot the actual editor even if the last input event hasn't reached .NET.
        const snapshot = draft.value;
        await save(snapshot);
        if (snapshot === draft.value && await api.call("finishClose") === "ok") return;
      } catch { /* Keep the draft editable on failure. */ }
      closing = false;
      draft.readOnly = false;
      failed();
    });
    if (await api.call("mounted") !== "ok") throw new Error();
    if (!closing) {
      draft.readOnly = false;
      status.textContent = "Autosave enabled";
    }
  } catch {
    status.textContent = "Unable to restore the draft.";
  }
}

if (window.frameDesktop?.ready) start();
else window.addEventListener("frame-ready", start, { once: true });
