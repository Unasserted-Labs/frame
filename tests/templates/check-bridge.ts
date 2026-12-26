// Type-check against the installed React template. This function is never called.
import { isFrameError } from "./desktop";
declare module "./desktop" {
  interface FrameCommands {
    lookup: { request: { id: number }; response: { title: string } };
  }
}
export async function checkTypes() {
  const bridge = window.frameDesktop!;
  try {
    await bridge.call("customAction");
    await bridge.invoke("search", { text: "runoff" }, { timeoutMs: 5000 });
    const entry = await bridge.invoke("lookup", { id: 42 }, { signal: new AbortController().signal });
    entry.title.toUpperCase();
    // @ts-expect-error The registered request expects a numeric ID.
    await bridge.invoke("lookup", { id: "42" });
    // @ts-expect-error The registered response has no name property.
    entry.name;
  } catch (error) {
    if (isFrameError(error) && error.code === "cancelled") return;
    throw error;
  }
}
