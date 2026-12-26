import { useEffect, useState } from "react";
import { createRoot } from "react-dom/client";
import "./style.css";

function Shortcuts() {
  const [ready, setReady] = useState(false);
  useEffect(() => {
    async function mounted() {
      setReady(await window.frameDesktop?.call("mounted") === "ok");
    }
    if (window.frameDesktop?.ready) void mounted();
    else window.addEventListener("frame-ready", mounted, { once: true });
    return () => window.removeEventListener("frame-ready", mounted);
  }, []);

  return (
    <main className="min-h-screen bg-[#10221e] p-6 text-[#effbf4]">
      <p className="font-mono text-xs tracking-widest text-[#99efc5]">FRAME / REACT</p>
      <h1 className="mt-4 text-2xl font-semibold">Folder picker</h1>
      <p className="mt-1 text-sm text-[#a5cbbe]">Choose a local folder in the workspace.</p>
      <div className="mt-7 flex items-center gap-5 text-sm">
        <button disabled={!ready} onClick={() => window.frameDesktop?.call("openWorkspace")}
          className="rounded-lg bg-[#99efc5] px-4 py-2 font-semibold text-[#10221e]">Open workspace</button>
        <button disabled={!ready} onClick={() => window.frameDesktop?.call("dismiss")}>Dismiss</button>
      </div>
    </main>
  );
}

createRoot(document.getElementById("root")!).render(<Shortcuts />);
