# Detect a frontend that fails to start

A document can load successfully even when its entry script is missing or throws. Set `WindowOptions.FrontendTimeout` to detect this case. Leave it unset for windows that need no acknowledgment.

| Signal | What it tells you |
| --- | --- |
| `window.Ready` | An allowed document finished loading. This ends the first document's `StartupTimeout`, which defaults to one minute. |
| `frame-ready` or `window.frameDesktop.ready` | The page can use the [bridge](bridge.md). |
| `window.MarkFrontendReady()` | Your host received the application's signal that the UI is usable. This ends the current document's `FrontendTimeout`. |

## Acknowledge the current document

Choose a point such as the first usable screen after loading required data. Register an ordinary command on the host. The example calls it `mounted`, but any valid command name works.

```csharp
var options = new WindowOptions("Reader", page)
{
    FrontendTimeout = TimeSpan.FromSeconds(10)
};
ui.Open("main", options, window =>
{
    window.Bind("mounted", () =>
    {
        window.MarkFrontendReady();
        return "ok";
    });
});
```

Load `frame.js` before the entry script. Call the following function from your application's mount callback. It handles either order of UI and bridge startup.

```js
function reportMounted() {
  async function send() {
    if (await window.frameDesktop.call("mounted") !== "ok")
      console.error("Desktop did not acknowledge startup.");
  }
  if (window.frameDesktop?.ready) send();
  else window.addEventListener("frame-ready", send, { once: true });
}
```

Call `MarkFrontendReady` directly in the authenticated dispatcher handler. A callback posted for later could run after a different page loads. Repeated acknowledgments are harmless. A full reload needs a fresh acknowledgment. Fragment changes and cancelled navigations preserve the original deadline. A new commit retires it and the next successful load starts a fresh interval. Hiding or suspending a window leaves the timer running. Closing cancels it.

## Recover from a missed deadline

A timeout revokes the document's bridge access, cancels its requests and raises `Failed` on the dispatcher. With no handler, FRAME closes that window and a normal loop exit returns 1. To retry once, add this handler inside the configuration callback above.

```csharp
var retried = false;
window.Failed += failure =>
{
    if (!retried && failure.Kind == WindowFailureKind.FrontendTimeout)
    {
        retried = true;
        window.Retry();
        return;
    }
    Console.Error.WriteLine($"Reader failed ({failure.Kind}).");
    window.Close();
};
```

`Retry` keeps the bindings and opens the original page with fresh startup and frontend deadlines. A dismissed window waits until the next `Show` or `Focus` and remains eligible for eviction. When handling failures yourself, set your application's exit status if needed.

## Try the starters' recovery prompt

The [HTML](../templates/content/Html/Program.cs) and [React](../templates/content/React/Program.cs) starters allow ten seconds after load. Their shared [recovery code](../templates/content/Html/StarterRecovery.cs) uses a native panel that works without a WebView.

- On the first page failure, choose **Retry** to replace the view or close the panel to exit. A fresh `mounted` call clears the failure status. The app offers one retry per run.
- A second failure offers **Exit**. A missing or incompatible WebView2 Runtime goes straight to installation guidance and **Exit**.
- Run `dotnet run -- --smoke` in either generated project for a three-second mount deadline. Smoke mode skips the prompt, closes the window and returns a nonzero status on failure.

To try recovery in a generated HTML app, run `dotnet build`, temporarily rename `bin/Debug/net10.0/app.js`, then run `dotnet run --no-build`. When the prompt appears, restore the original filename and choose **Retry**. For an unexpected `FrontendTimeout`, check the published assets, the [matching bridge script](distribution.md#keep-the-bridge-in-sync) and the browser console.

## Recover interrupted work

A replacement document starts with fresh JavaScript state. A cancelled bridge call may already have changed a file or completed another operation. Check application state before retrying a write.

[Notes](../samples/Notes/README.md#review-an-interrupted-save) keeps a draft snapshot in .NET until the file replacement succeeds. A new page can show that snapshot for review before any further writes. Run `dotnet run -c Release --project samples/Notes -- --interrupted` from the repository root to try both choices with disposable data.
