declare global {
  interface Window {
    frameDesktop?: {
      readonly ready: boolean;
      call(command: "ping" | "chooseFolder" | "mounted" | "openWorkspace" | "dismiss"): Promise<string | null>;
    };
  }
}

// Shared by both pages. A component can mount before or after the native
// challenge. A regular browser has no bridge and leaves the controls disabled.
export function onDesktopReady(callback: () => void): () => void {
  if (window.frameDesktop?.ready) callback();
  else window.addEventListener("frame-ready", callback, { once: true });
  return () => window.removeEventListener("frame-ready", callback);
}
