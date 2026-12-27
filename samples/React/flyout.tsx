import { useEffect, useState } from "react";
import { createRoot, type Root } from "react-dom/client";
import { connect } from "./desktop";
import "./style.css";

function Shortcuts() {
  const [ready, setReady] = useState(false);
  const [error, setError] = useState("");
  useEffect(() => connect(() => setReady(true), setError), []);

  async function run(command: "openWorkspace" | "dismiss") {
    if (await window.frameDesktop?.call(command) !== "ok") {
      setError("Desktop command failed. Try again.");
    }
  }

  return (
    <main className="min-h-screen bg-[#10221e] p-6 text-[#effbf4]">
      <p className="font-mono text-xs tracking-widest text-[#99efc5]">FRAME / REACT</p>
      <h1 className="mt-4 text-2xl font-semibold">Folder picker</h1>
      {error ? <p role="alert" className="mt-1 text-sm text-red-200">{error}</p> :
        <p className="mt-1 text-sm text-[#a5cbbe]">{window.frameDesktop
          ? "Choose a local folder in the workspace."
          : "Browser preview. Native commands unavailable."}</p>}
      <div className="mt-7 flex items-center gap-5 text-sm">
        <button disabled={!ready} onClick={() => run("openWorkspace")}
          className="rounded-lg bg-[#99efc5] px-4 py-2 font-semibold text-[#10221e]">Open workspace</button>
        <button disabled={!ready} onClick={() => run("dismiss")}>Dismiss</button>
      </div>
    </main>
  );
}

// Keep one React root when Vite replaces this module.
const root: Root = import.meta.hot?.data.root ?? createRoot(document.getElementById("root")!);
root.render(<Shortcuts />);
if (import.meta.hot) {
  import.meta.hot.data.root = root;
  import.meta.hot.accept();
}
