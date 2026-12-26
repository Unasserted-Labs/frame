import { useEffect, useState } from "react";
import { createRoot } from "react-dom/client";
import "./style.css";

declare global {
  interface Window {
    frameDesktop?: {
      readonly ready: boolean;
      call(command: "ping" | "chooseFolder" | "mounted" | "openWorkspace" | "dismiss"): Promise<string | null>;
    };
  }
}

function FolderPicker() {
  const [connected, setConnected] = useState(false);
  const [busy, setBusy] = useState(false);
  const [path, setPath] = useState("");

  useEffect(() => {
    // React can mount on either side of FRAME's document-ready event.
    async function connect() {
      if (await window.frameDesktop?.call("ping") !== "pong") return;
      await window.frameDesktop?.call("mounted");
      setConnected(true);
    }
    if (window.frameDesktop?.ready) void connect();
    else window.addEventListener("frame-ready", connect, { once: true });
    return () => window.removeEventListener("frame-ready", connect);
  }, []);

  async function choose() {
    setBusy(true);
    try {
      const selection = await window.frameDesktop?.call("chooseFolder");
      if (selection) setPath(selection);
    } finally {
      setBusy(false);
    }
  }

  return (
    <main className="grid min-h-screen place-items-center bg-[#10221e] p-7 text-[#effbf4]">
      <section className="w-full max-w-lg">
        <div className="flex items-center justify-between text-xs text-[#a5cbbe]">
          <span className="font-mono tracking-[0.18em]">FRAME / REACT</span>
          <span role="status">{connected ? "Connected" : "Connecting…"}</span>
        </div>
        <h1 className="mt-8 text-3xl font-semibold tracking-tight">Folder picker</h1>
        <p className="mt-2 text-sm text-[#b6cfc4]">Only the path appears here. No files are opened.</p>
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

createRoot(document.getElementById("root")!).render(<FolderPicker />);
