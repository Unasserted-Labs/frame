# Protect unsaved work

Attach handlers in the window configuration callback. FRAME runs them synchronously on the dispatcher. A cancelled request leaves the window and its bindings intact. This example uses an editor's own confirmation UI and save routine.

```csharp
ui.Open("notes", new WindowOptions("Notes", page), window =>
{
    window.Closing += (_, request) =>
    {
        if (!editor.HasUnsavedChanges) return;

        // Return to the event loop before showing the confirmation UI.
        request.Cancel = true;
        editor.AskToSave(request.Reason);
    };
});
```

If confirmation involves a worker or a web dialog, cancel **before** returning from the handler. Do not await a decision inside the handler. Keep one confirmation active per document, save the intended revision and check that it is still current before clearing the dirty flag. Use [ChooseSaveFile](dialogs.md) on the dispatcher if the user needs a destination. Leave the document dirty on cancellation or a write failure.

After saving, post a new request to the dispatcher. It runs the checks again, including checks for changes made while the dialog was visible.

```csharp
ui.Post(() =>
{
    if (window.IsClosed || editor.HasUnsavedChanges) return;
    switch (reason)
    {
        case WindowCloseReason.Quit: ui.Exit(); break;
        case WindowCloseReason.Dismiss: window.Dismiss(); break;
        case WindowCloseReason.Close: window.Close(); break;
    }
});
```

| Request | Checks before acting |
| --- | --- |
| Title bar close, Escape on a flyout, or `Dismiss()` | `Closing` with `Close` for destruction or `Dismiss` for a retention policy. A veto also prevents hiding or starting a retention timer. |
| `Close()` | `Closing` with `Close`, independent of retention policy. The last foreground window also checks `FrameApp.Quitting`. A background loop remains alive. |
| `Exit()` or native application quit, including Command-Q | `Quitting` first, then `Closing` with `Quit` on each live window, including retained views. The first veto stops the request before any view is torn down. |

FRAME ignores nested close and quit requests during a decision. If a handler throws, FRAME cancels the request and records the exception type through .NET tracing. Use `Closed` for cleanup after destruction.

The cancellation token passed to `Run`, loss of a desktop session owner and unhandled window failure are forced shutdown paths. Retention expiry and `ReleaseRetainedWindows()` can reclaim a dismissed view without another prompt. Protect a dirty view at dismissal and keep recoverable drafts outside the browser process. The hooks cannot prevent forced termination by the operating system.

## Graceful asynchronous shutdown

The synchronous `Closing` and `Quitting` hooks decide whether to proceed. Use them for anything that might keep a window open. Once the application loop exits, FRAME stops accepting UI work and cancels outstanding bridge requests. It then waits for `BindAsync` handlers to return, including handlers from closed or reloaded views. This includes awaited cleanup in a handler's `finally` block. A background application still exits only when its loop stops.

Register optional application cleanup on the dispatcher. In this example the application supplies an asynchronous `FlushAsync` method and the opening code.

```csharp
var app = FrameDesktop.Create("Monitor");
app.ShutdownTimeout = TimeSpan.FromSeconds(5);
int code = web.RunDesktopParallel(app, ui =>
{
    ui.OnShutdown(async deadline => await monitor.FlushAsync(deadline));
    OpenMonitor(ui);
});
if (app.ShutdownTimedOut) LogIncompleteShutdown();
return code;
```

- Callbacks run once, in registration order, on a worker after bridge handlers finish. The dispatcher is already closed. Do not post UI work or await a response from the page. For a normal window-driven exit, `RunDesktop` and `RunDesktopParallel` call `StopAsync` and dispose the host afterwards. An external host stop may have started earlier.
- One budget covers the entire drain and all callbacks. Set `ShutdownTimeout` before `Run` to a positive finite duration from one millisecond through `int.MaxValue` milliseconds. Five seconds is the default. On expiry, FRAME signals the deadline token, skips unstarted callbacks and sets `ShutdownTimedOut`. A timeout alone produces a nonzero exit code. If a callback throws, FRAME still attempts the remaining callbacks within the budget and throws an `AggregateException` for the failures already recorded. If a later callback times out, the earlier failures still surface and `ShutdownTimedOut` is true. The caller cannot observe exceptions from work that continues after the deadline through `Run`.
- FRAME can only wait for work it knows about. Await work in the registered handler or use `OnShutdown` to stop and await application-owned tasks. The bridge request token is cancelled when the window closes. Use a separate bounded token for any final write that must continue after cancellation. No forced exit or timeout guarantees persistence. Uncooperative work may outlive the host.
- Closing a window while the app keeps running still cancels its requests immediately. A veto leaves the workers running. Lifetime cancellation and loss of the owner bypass vetoes and still allow bounded cleanup when the managed loop can unwind.

When more than one stage fails, `Run`, `RunDesktop` and `RunDesktopParallel` preserve the failures together. For example, a failure in the UI startup callback can coincide with a failed export and a service disposal error. Inspect `AggregateException.Flatten().InnerExceptions` to report every failure. A single stage keeps its existing exception type and stack.

### Detect incomplete work

Waiting for a bridge handler to finish says nothing about whether its business operation succeeded. A cancelled request has no page waiting for an error reply. Record any failed rollback in application state and validate it during shutdown if it should fail the process. For example, an application with a durable reservation journal could register the following callback.

```csharp
ui.OnShutdown(async deadline =>
{
    await reservations.FlushAsync(deadline);
    if (reservations.HasPendingRollbacks)
        throw new InvalidOperationException("Some reservations still need recovery.");
});
```

On the next start, check the same journal for pending work. A forced termination can skip every callback.

## Multiple renderer processes

Use `DesktopSession` when the tray belongs to a separate owner process. Start it with a nonblocking stop callback. In each renderer, read the private launch line, open the window, then call `DesktopSession.WatchOwner(ui, window)` once on the dispatcher. Keep the owner and its renderers on the same version.

The built-in tray Quit command, Command-Q in a watched renderer, and `ui.Exit()` in that renderer all request a session quit. Use `window.Close()` to close only one window. A custom owner command can await `session.RequestQuitAsync()`. A true result means the owner invoked its stop callback. The owner should then dispose the session as part of shutdown.

Each renderer runs its normal `Quitting` and `Closing` checks. All must agree within five seconds. A missing watcher, a timeout, a veto or a change of participants cancels the request. The owner checks that approvals are still current without running the handlers twice. Opening a window invalidates a prior vote automatically. Call `ui.InvalidateQuit()` on the dispatcher if application state changes while peers are deciding. A final approval is a commitment to shut down. Keep recoverable state outside the view.

For asynchronous confirmation, cancel synchronously, finish the work and post `ui.Exit` when ready to recheck. The session coalesces concurrent owner calls and remembers a renderer retry during a veto. FRAME supplies no confirmation dialog or save policy. Forced disposal and loss of the owner's input stream still bypass consent.

Disposal signals all child processes before waiting for them to exit. `DesktopSession.RendererExitTimeout` is a shared grace period for the children, defaulting to eight seconds. Allow more time than the renderer's `ShutdownTimeout` for any additional service and process teardown. The owner may terminate a child that exceeds its budget. This is separate from the five-second vote before a user-initiated quit.
