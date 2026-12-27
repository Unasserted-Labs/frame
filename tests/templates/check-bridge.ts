// Type-check against the installed React template. This function is never called.
import { isFrameError } from "./desktop";
declare module "./desktop" {
  interface FrameCommands {
    lookup: { request: { id: number }; response: { title: string } };
  }
  interface FrameEvents {
    progress: { completed: number };
  }
}
export async function checkTypes() {
  const bridge = window.frameDesktop!;
  const unsubscribe = bridge.on("progress", value => value.completed.toFixed());
  unsubscribe();
  // @ts-expect-error The registered event has no title property.
  bridge.on("progress", value => value.title);
  // @ts-expect-error Events outside the map carry an unknown payload.
  bridge.on("custom", value => value.completed);
  try {
    const pong = await bridge.invoke("ping", { message: "hello" });
    pong.echo.toUpperCase();
    // @ts-expect-error The starter's typed ping requires a string.
    await bridge.invoke("ping", { message: 42 });
    // @ts-expect-error The typed response exposes only the echo.
    pong.message;
    await bridge.call("customAction");
    (await bridge.callDialog("chooseFolder"))?.toUpperCase();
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
