# Messages between .NET and a local page

Serve `FrameScript.Source` before the frontend entry point. Register commands during window configuration. Binding a command or setting `WindowOptions.EnableEvents = true` enables the document challenge and the `frame-ready` event. Each window has its own command list. Keep untrusted scripts and child frames out of privileged pages. See the [document policy](architecture.md).

Every document load gets a fresh command token and a separate delivery channel. The host puts the channel on each `call`, `callDialog` and `invoke` reply, including errors, and on events and resume notifications. The adapter checks the channel before matching the request ID and version. A reload can safely reuse ID 1 even if the provider still has a reply queued for the previous page. Resuming a retained page keeps its channel.

Use `<FrameCopyBridge>true</FrameCopyBridge>` for local files, `web.MapFrameScript()` for ASP.NET Core, or serve `FrameScript.Source` directly. Each takes the script from the restored package. See [upgrading an HTML project](distribution.md#keep-the-bridge-in-sync). The adapter ignores challenges without a channel and drops unscoped replies from older hosts. If an older host supplies a channel only for events, commands may time out. Update any cached copy of the script alongside the host.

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
| `busy` | Concurrent request limit reached or the renderer has paused commands for a session quit |
| `timeout`, `cancelled` | Deadline elapsed, caller aborted or document changed |
| `handler_failed` | Application code failed or could not produce the response |

Commands have case-sensitive names of 1–64 ASCII letters or digits. Each page may have up to 32 pending requests. Typed work is also bounded to 32 active handlers per window, including cancelled work until the handler exits. The default deadline is 30 seconds. Supply an integer from 1 through 120,000 milliseconds to override it. Cancellation is cooperative and does not roll back side effects. At application exit, FRAME [waits for handlers to finish](closing.md#graceful-asynchronous-shutdown) within a shared deadline. Use idempotent operations when a retry can change state.

The entire typed request envelope fits in 65,536 UTF-16 code units and 32 levels of JSON nesting. Responses are limited to 65,536 encoded UTF-8 bytes. Use an application-owned endpoint for large transfers or streaming. Input is validated before dispatch. Malformed envelopes, untrusted senders and replayed sequence numbers receive no reply. A new navigation, document commit or window close invalidates outstanding work. A late callback cannot deliver its result to a replacement document.

When an approved navigation stops before commit and the original document survives, the bridge keeps its subscriptions and sequence numbers. Pending calls through the last ID accepted by the host settle as `cancelled` for typed requests or null for legacy requests. Messages sent while navigation is pending can be dropped before they reach the host and remain subject to their deadlines.

## Diagnosing a failed command

Subscribe to `FrameApp.BridgeError` before calling `Run`. FRAME does no logging by default. For local debugging, you can set a breakpoint inside this callback and inspect `error.Exception`.

```csharp
app.BridgeError += error =>
{
    Console.Error.WriteLine(
        $"{error.WindowId} {error.Command} {error.Stage} {error.Code} " +
        $"{error.JsonPath} {error.Exception?.GetType().Name}");
};
```

For example, sending a string in an integer field can produce `main canSearch Deserialize invalid_payload $.limit JsonException`. If the handler throws, the stage is `Handler`. Encoding failures use `Serialize`, and lookup failures or timeouts use `Dispatch`. The original exception and JSON path are available when supplied by the failing operation. Those fields may contain private data. Choose what to record before enabling diagnostics in production. The page still gets the same error code for `invoke` or null for `call`.

Notifications follow the failure reply. Dispatch rejections and synchronous bindings run on the dispatcher. Async completions use worker threads and can overlap. Keep callbacks short, use `app.Post` for UI work and handle your own logging failures. FRAME ignores observer exceptions. This is best-effort debugging information. Cancellations, rejected envelopes and replies discarded after navigation produce no notification. Shutdown can suppress pending callbacks.

## Opting in to strict request validation

`BindAsync` uses the JSON metadata you supply. With ordinary `System.Text.Json` defaults, `{ query: "books", limti: 5 }` can reach the handler with `Limit = 0`. The serializer ignores the misspelled field and supplies the default value for the missing integer. Accepting extra fields can help older handlers work with newer pages. If a command needs an exact set of fields, give it a separate source-generated context.

Call `SearchCommands.Register(window)` during window configuration. This example requires both constructor arguments, rejects a null `query` and disallows unknown fields.

```csharp
#nullable enable
using Frame;
using System.Text.Json.Serialization;
using System.Threading.Tasks;

internal record SearchRequest(string Query, int Limit);

[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    RespectRequiredConstructorParameters = true,
    RespectNullableAnnotations = true,
    UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow)]
[JsonSerializable(typeof(SearchRequest))]
[JsonSerializable(typeof(bool))]
internal partial class StrictSearchJson : JsonSerializerContext;

internal static class SearchCommands
{
    public static void Register(IFrameBindings window) =>
        window.BindAsync("canSearch", StrictSearchJson.Default.SearchRequest,
            StrictSearchJson.Default.Boolean, (request, _) => ValueTask.FromResult(
                !string.IsNullOrWhiteSpace(request.Query) && request.Limit is >= 1 and <= 100));
}
```

With this context, `invoke` rejects with `invalid_payload` before the handler runs if `limit` is missing, a field name is misspelled, `query` is null or `limit` is a string such as `"5"`.

An explicit `{ query: "books", limit: 0 }` passes deserialization. The handler applies the application's range check and returns `false`. Check business rules and authorization in the handler that performs the operation, even if the page also validates input.

## Sending events from .NET

Use `TryEmit` on the dispatcher for small, one-way updates. Subscribe with `frameDesktop.on` before or after the initial challenge. A window that only publishes events can set `EnableEvents = true` without binding any commands.

For example, suppose an application service named `jobs` exposes an integer `Completed` and an `Action<int>` event named `ProgressChanged`. Let the page ask for the current value after subscribing so an update during startup is harmless.

```csharp
ui.Open("monitor", new WindowOptions("Monitor", origin), window =>
{
    void Publish(int count) => window.TryEmit("progress", count, MonitorJson.Default.Int32);
    void OnProgress(int count) => ui.Post(() => Publish(count));

    window.Bind("refresh", () => { Publish(jobs.Completed); return null; });
    jobs.ProgressChanged += OnProgress;
    window.Closed += () => jobs.ProgressChanged -= OnProgress;
});

[JsonSerializable(typeof(int))]
internal partial class MonitorJson : JsonSerializerContext;
```

```js
const desktop = window.frameDesktop;
const unsubscribe = desktop.on("progress", count => console.log(count));
const refresh = () => desktop.call("refresh");
if (desktop.ready) refresh();
else window.addEventListener("frame-ready", refresh, { once: true });
// Call unsubscribe() when the component unmounts.
```

Each registration returns its own idempotent unsubscribe function. FRAME clears listeners on page exit or a replacement challenge and reports listener errors without interrupting other subscribers. React components can return the unsubscribe function from an effect.

Event names follow the command naming rules. The full JSON envelope must fit in 65,536 UTF-8 bytes. Invalid names and serialization errors throw. `TryEmit` returns false if the window lacks an active bridge, has a pending navigation, closes during serialization or exceeds the size limit. A true result means FRAME handed the message to the provider. There is no acknowledgment, buffering for future subscribers or replay after a reload. Coalesce high-frequency updates in the application.

The target is the document active **when the dispatcher executes** `TryEmit`. A new document has a fresh channel and drops late events from its predecessor. Use command results for data tied to a specific request. Avoid posting private results from a worker to whichever page becomes active later.

## Using TypeScript

The React template includes [desktop.ts](../samples/React/desktop.ts). Add your command signatures to its `FrameCommands` interface or extend the interface from an imported module. For the `lookup` binding above, add this to a file alongside `desktop.ts`.

```ts
import { isFrameError, onDesktopReady } from "./desktop";

declare module "./desktop" {
  interface FrameCommands {
    lookup: { request: { id: number }; response: { id: number; title: string } };
  }
  interface FrameEvents {
    progress: number;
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

Commands outside the map return `Promise<unknown>`. Event listeners receive the type in `FrameEvents`, or `unknown` for an unlisted name. The .NET application still has to bind each command and validate its inputs.

## Generating TypeScript declarations

If you want the compiler to check command names and payloads against C#, install the optional package from the [same feed](distribution.md#try-the-pr-build). The Desktop package and both templates work without it. You can use a small .NET console project for generation so your application ships without tooling and the frontend can compile after the types exist.

```sh
dotnet add package UnassertedLabs.Frame.TypeScript --version 0.1.0-preview.1
```

Share the [SearchCommands example](#opting-in-to-strict-request-validation) between the host and generator, for example by linking the same C# source file into both projects. In the host, pass `SearchCommands.Register` to `ui.Open("main", options, SearchCommands.Register)`. In the console project, use this `Program.cs`.

```csharp
using Frame.TypeScript;

var types = new TypeScriptBindings();
SearchCommands.Register(types);
types.Event("searchReady", StrictSearchJson.Default.Boolean);
File.WriteAllText("frame.generated.d.ts", types.Generate());
```

Run `dotnet run` in the console project. Include the resulting file in your frontend's TypeScript project and rerun generation whenever contracts change. The collector runs the registration code, never the handlers. Keep registration free of startup work. List each event explicitly with the same JSON metadata as `TryEmit`. Declaring an event does not send it or enable events on a window.

```ts
async function checkSearch() {
  const api = window.frameDesktop;
  if (!api?.ready) return;
  const allowed = await api.invoke("canSearch", { query: "books", limit: 5 });
  // allowed is boolean. A missing limit or misspelled command fails type checking.
  console.log(allowed);
}
```

Generate a separate module for each window with different bindings. If you already declare `Window.frameDesktop` (as in the React starter), call `types.Generate(declareWindow: false)` and import the generated type where you use that window. Keep a single global declaration.

```ts
import type { FrameDesktop as SearchDesktop } from "./frame.generated";
const search = window.frameDesktop as SearchDesktop | undefined;
```

The generator uses the supplied JSON metadata for wire names, required constructor arguments, arrays, dictionaries and nullability. Reference replies may be null. Recursive references and shapes the exporter cannot describe can appear as `unknown`. String enum unions list the names from the JSON schema. If your converter allows numeric fallback, validate enum values before returning them or disable that fallback.

These are compile-time declarations. The bridge script, serializer settings, business rules and application startup stay under your control. See [numeric input, output and precision](typescript.md) and the [standalone generator and strict TypeScript checks](../tests/TypeScriptConsumer).

## Routes and larger transfers

For a hash router, keep a single entry URL. For a history router, list every additional trusted document path in `WindowOptions.AdditionalPaths` (for example, `["/jobs", "/settings"]`) and serve the entry page at those paths on reload. A history change can affect the source URL checked for bridge calls even if the browser never requested another page.

If a navigation stops after an unannounced history change, FRAME asks the surviving adapter to confirm the original token with a one-time identifier. Commands and events stay paused until that proof arrives from an allowed URL. The handshake works even when all 32 application slots are in use.

For streaming or large payloads, use an application-owned endpoint. Keep API paths out of `AdditionalPaths`, which grants document navigation. The React sample's content policy blocks fetch by default. If using a same-origin API, allow `connect-src 'self'` and enforce access control on the endpoint itself. A loopback listener can also receive requests from clients outside the WebView.

## Dispatcher commands

Register a synchronous handler such as `window.Bind("pick", () => window.Choose(Picker.File))`. The dispatcher runs these handlers one at a time. Both page APIs take only a command name and resolve to the handler's string or null.

- `await frameDesktop.callDialog("pick")` preserves a null selection and rejects with a `FrameError` on failure. Examples include `busy` for a nested dispatcher call, `unknown_command` for an unbound name and `handler_failed` for a handler exception.
- `await frameDesktop.call("pick")` also resolves to null on failure, for compatibility.

Both start with a 120-second dispatch deadline. When the handler opens [Choose or ChooseSaveFile](dialogs.md) on the same window, the host signals the matching request to stop its timer. That slot stays occupied until the reply or document invalidation. Other calls keep their deadlines. A timeout cannot abort synchronous code. Keep the handler short outside the picker and move slow work to `BindAsync` or an application queue. Deploy the host and script together.
