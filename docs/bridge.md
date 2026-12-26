# Calling .NET from a local page

Serve `FrameScript.Source` before the frontend entry point. Register commands during window configuration. At least one command is required for FRAME to send the page a challenge and raise `frame-ready`. Each window has its own command list. Keep untrusted scripts and child frames out of privileged pages. See the [document policy](architecture.md).

## Typed commands

Bind a request and response with source-generated `System.Text.Json` metadata. These handlers run concurrently on worker threads. Use `FrameApp.Post` to manipulate a window, and observe the cancellation token in services and database queries.

```csharp
using Frame;
using System.Text.Json.Serialization;

var app = FrameDesktop.Create("Reader");
return app.Run(ui => ui.Open("main",
    new WindowOptions("Reader", new Uri(Path.Combine(AppContext.BaseDirectory, "index.html"))),
    window => window.BindAsync("lookup", ReaderJson.Default.Lookup, ReaderJson.Default.Entry,
        async (request, cancellation) =>
        {
            // Substitute the application's own authorized data source.
            await Task.Delay(10, cancellation);
            return new Entry(request.Id, "Getting started");
        })));

record Lookup(int Id);
record Entry(int Id, string Title);

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(Lookup))]
[JsonSerializable(typeof(Entry))]
internal partial class ReaderJson : JsonSerializerContext;
```

In the page, pass a non-null JSON value matching the request type. Multiple calls can finish in any order.

```js
const controller = new AbortController();
async function load() {
  try {
    const entry = await window.frameDesktop.invoke("lookup", { id: 42 }, {
      signal: controller.signal,
      timeoutMs: 5000
    });
    document.querySelector("h1").textContent = entry.title;
  } catch (error) {
    if (error.code !== "cancelled") console.error(error.code);
  }
}

if (window.frameDesktop.ready) load();
else window.addEventListener("frame-ready", load, { once: true });
window.addEventListener("pagehide", () => controller.abort(), { once: true });
```

A failed `invoke` rejects with a `FrameError` and a stable `code`. FRAME keeps .NET exception messages on the host. Represent expected business errors in the response type.

| Code | Meaning |
| --- | --- |
| `not_ready`, `transport_unavailable` | Missing document challenge or failed send |
| `invalid_command`, `unknown_command` | Invalid name or no matching typed handler |
| `invalid_options`, `invalid_payload` | Invalid deadline, signal or input |
| `request_too_large`, `response_too_large` | Message exceeds the bridge limit |
| `busy` | Concurrent request limit reached |
| `timeout`, `cancelled` | Deadline elapsed, caller aborted or document changed |
| `handler_failed` | Application code failed or could not produce the response |

Commands have case-sensitive names of 1–64 ASCII letters or digits. Each page may have up to 32 pending requests. Typed work is also bounded to 32 active handlers per window, including cancelled work until the handler exits. The default deadline is 30 seconds. Supply an integer from 1 through 120,000 milliseconds to override it. Cancellation is cooperative and does not roll back side effects. Use idempotent operations when a retry can change state.

The entire typed request envelope fits in 65,536 UTF-16 code units and 32 levels of JSON nesting. Responses are limited to 65,536 encoded UTF-8 bytes. Use an application-owned endpoint for large transfers or streaming. Input is validated before dispatch. Malformed envelopes, untrusted senders and replayed sequence numbers receive no reply. A new navigation, document commit or window close invalidates outstanding work. A late callback cannot deliver its result to a replacement document.

## Using TypeScript

The React template includes [desktop.ts](../samples/React/desktop.ts). Add your command signatures to its `FrameCommands` interface or extend the interface from an imported module. For the `lookup` binding above, add this to a file alongside `desktop.ts`.

```ts
import { isFrameError, onDesktopReady } from "./desktop";

declare module "./desktop" {
  interface FrameCommands {
    lookup: { request: { id: number }; response: { id: number; title: string } };
  }
}

onDesktopReady(async () => {
  const desktop = window.frameDesktop;
  if (!desktop) return;
  try {
    const entry = await desktop.invoke("lookup", { id: 42 }, { timeoutMs: 5000 });
    console.log(entry.title);
  } catch (error) {
    if (isFrameError(error) && error.code === "cancelled") return;
    throw error;
  }
});
```

Commands outside the map return `Promise<unknown>`. The map helps TypeScript check calls and infer results. The .NET application still has to bind each command and validate its inputs.

## Dispatcher commands

For a synchronous picker or a simple action, use `window.Bind("pick", () => window.Choose(Picker.File))` and `await frameDesktop.call("pick")`. This existing API accepts no arguments and returns a string or null. The page can have several calls outstanding, but the dispatcher runs these handlers serially. A nested picker request, unknown name, handler exception, timeout or cancellation resolves to null. Synchronous work already underway cannot be aborted. Prefer `BindAsync` and `invoke` when a caller must distinguish failure from a valid null result.
