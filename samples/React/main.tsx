import { useEffect, useState } from "react";
import { createRoot, type Root } from "react-dom/client";
import { connect } from "./desktop";
import "./style.css";

function FolderPicker() {
  const [connected, setConnected] = useState(false);
  const [busy, setBusy] = useState(false);
  const [path, setPath] = useState("");
  const [error, setError] = useState("");
  const preview = !window.frameDesktop;
  const status = preview ? "Browser preview" : connected ? "Connected" : error ? "Disconnected" : "Connecting…";

  useEffect(() => connect(() => setConnected(true), setError, async desktop => {
    const reply = await desktop.invoke("ping", { message: "hello" }, { timeoutMs: 5000 });
    if (reply.echo !== "hello") throw new Error("Unexpected reply.");
  }), []);

  async function choose() {
    setError("");
    setBusy(true);
    try {
      const selection = await window.frameDesktop?.call("chooseFolder");
      // A cancelled picker returns an empty string. A failed call returns null.
      if (selection == null) throw new Error("Picker unavailable.");
      if (selection) setPath(selection);
    } catch {
      setError("Could not open the folder picker. Try again or restart the app.");
    } finally {
      setBusy(false);
    }
  }

  return (
    <main className="grid min-h-screen place-items-center bg-[#10221e] p-7 text-[#effbf4]">
      <section className="w-full max-w-lg">
        <div className="flex items-center justify-between text-xs text-[#a5cbbe]">
          <span className="font-mono tracking-[0.18em]">FRAME / REACT</span>
          <span role="status">{status}</span>
        </div>
        <h1 className="mt-8 text-3xl font-semibold tracking-tight">Folder picker</h1>
        <p className="mt-2 text-sm text-[#b6cfc4]">
          {preview
            ? <>The native picker requires the desktop app. Stop the preview and run <code>npm run dev</code>.</>
            : "Only the path appears here. No files are opened."}
        </p>
        {error && <p role="alert" className="mt-2 text-sm text-red-200">{error}</p>}
        <output className="my-6 flex gap-3 rounded-xl border border-[#426357] bg-[#19352c] p-4">
          <svg viewBox="0 0 24 24" className="size-6 shrink-0 text-[#99efc5]"
            stroke="currentColor" strokeWidth="1.6" fill="none" aria-hidden="true">
            <path d="M4 5h6l2 2h8a2 2 0 0 1 2 2v9a2 2 0 0 1-2 2H4a2 2 0 0 1-2-2V7a2 2 0 0 1 2-2ZM2 10h20" />
          </svg>
          <span className="max-h-20 overflow-auto font-mono text-sm leading-6 break-all">
            {path || "No folder selected"}
          </span>
        </output>
        <div className="flex items-center gap-6 text-sm font-semibold">
          <button onClick={choose} disabled={!connected || busy}
            className="rounded-lg bg-[#99efc5] px-5 py-3 text-[#10221e] hover:bg-[#b6ffda] disabled:opacity-50">
            {busy ? "Choosing…" : path ? "Change folder" : "Choose folder"}
          </button>
          {path && <button onClick={() => setPath("")} disabled={busy} className="hover:underline">Clear</button>}
        </div>
      </section>
    </main>
  );
}

// Keep one React root when Vite replaces this module.
const root: Root = import.meta.hot?.data.root ?? createRoot(document.getElementById("root")!);
root.render(<FolderPicker />);
if (import.meta.hot) {
  import.meta.hot.data.root = root;
  import.meta.hot.accept();
}
