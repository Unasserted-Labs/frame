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

The example assumes the host knows about every edit. If the editor lives in the page, the last keystroke can race a host-side dirty flag. The [Notes sample](../samples/Notes) vetoes the first close, freezes the editor, saves its current contents and requests close again only after the save succeeds.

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

FRAME ignores nested close and quit requests during a decision. If a handler throws, FRAME cancels the request and records the exception type through .NET tracing. Use `Closed` for cleanup after destruction. FRAME calls each subscriber even if an earlier one throws. The native backend keeps other windows running and surfaces cleanup errors from `Run` when the loop ends.

If a modal callback admits an edit during quit confirmation, call `ui.InvalidateQuit()` on the dispatcher before applying the edit. Both application quit and closing the last foreground window recheck that consent before proceeding. Use `request.Cancel` to veto an ordinary close or dismissal.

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

If the system loses the tray icon, FRAME allows ten seconds for it to return. A session that still has no icon and no renderer then requests an orderly quit. A live renderer keeps its normal close checks.

An `Open` request during normal renderer cleanup can outlive its dispatcher. FRAME keeps one pending launch factory per role until the watched window acknowledges focus. If the window has closed, the owner can reopen it once the old process exits successfully. Keep launch factories valid for deferred use. Committing a session quit or disposing the owner prevents a restart.

The built-in tray Quit command, Command-Q in a watched renderer, and `ui.Exit()` in that renderer all request a session quit. Use `window.Close()` to close only one window. A custom owner command can await `session.RequestQuitAsync()`. A true result means the owner's stop callback returned successfully. The owner should then dispose the session as part of shutdown.

If the stop callback throws after commitment, FRAME disposes the session so the renderers can finish shutdown. It never retries the callback. Awaiting `RequestQuitAsync()` surfaces the error, including any additional cleanup failures. For built-in quit requests, FRAME reports the exception type through .NET tracing. The owner is still responsible for stopping its own services.

Each renderer runs its normal `Quitting` and `Closing` checks once. The owner then asks each renderer to prepare for shutdown. Both steps share a five-second deadline. A missing watcher, timeout, veto or change of participants cancels the request.

Use `ui.QuitState` on the dispatcher to coordinate application edits. FRAME raises `ui.QuitStateChanged` synchronously on that thread.

| State | What the application should do |
| --- | --- |
| `Running` | Accept edits. Call `ui.InvalidateQuit()` immediately before changing state so an earlier approval cannot stand. Opening a new window, committing a replacement document, reporting a failure or replacing a failed view invalidates it automatically. |
| `Prepared` | Pause edits before returning from the notification. If pausing is unsafe, call `ui.InvalidateQuit()` inside this notification to veto. An exception from a preparation handler also vetoes. |
| `Committed` | Keep edits paused until shutdown. The owner accepted the quit. |

For example, an editor that owns its input and background writes can coordinate them as follows.

```csharp
ui.QuitStateChanged += state =>
{
    if (state == SessionQuitState.Prepared && !editor.TryPauseEdits())
        ui.InvalidateQuit();
    if (state == SessionQuitState.Running)
        editor.ResumeEdits();
};

void ApplyEdit(string text)
{
    if (ui.QuitState != SessionQuitState.Running) return;
    ui.InvalidateQuit();
    editor.Apply(text);
}
```

After preparation succeeds the renderer has promised to stay paused. `InvalidateQuit()` now throws `InvalidOperationException`. Gate the edit **before** modifying the document. Throughout `Prepared` and `Committed`, `Open` and `ToggleFlyout` also throw, new bridge calls return `null` (legacy) or `busy` (typed), and ordinary close and quit requests are ignored. Cancellation messages, existing workers and dispatcher posts can still run. FRAME cannot pause page-local input, timers or application workers. If they cannot pause synchronously, veto and arrange a retry once they are ready.

On abort, including a peer veto or timeout, prepared renderers return to `Running` on their dispatcher. The owner sends the outcome before allowing a retry. Losing the quit channel before commitment also releases preparation and restores local quit checks. A committed renderer stays paused.

After the decision, the owner allows one additional second across all renderers to send the outcome and, on acceptance, receive acknowledgments before calling the stop callback. A blocked dispatcher or a crash can prevent delivery of the final notification. Loss of the owner's input stream still forces shutdown, so keep recoverable state outside the view.

For asynchronous confirmation, cancel synchronously, finish the work and post `ui.Exit` when ready to recheck. The session coalesces concurrent owner calls and remembers a renderer retry during a veto. FRAME supplies no confirmation dialog or save policy. Forced disposal and loss of the owner's input stream still bypass consent.

Disposal signals all child processes before waiting for them to exit. `DesktopSession.RendererExitTimeout` is a shared grace period for the children, defaulting to eight seconds. Allow more time than the renderer's `ShutdownTimeout` for any additional service and process teardown. The owner may terminate a child that exceeds its budget. This is separate from the five-second vote before a user-initiated quit.
