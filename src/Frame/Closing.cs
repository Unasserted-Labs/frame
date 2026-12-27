using System.ComponentModel;

namespace Frame;

/// <summary>What an accepted request will do to this window.</summary>
public enum WindowCloseReason
{
    /// <summary>Destroy this window, including the last window of a foreground application.</summary>
    Close,
    /// <summary>Hide or suspend the view under its dismissal policy, possibly with later eviction.</summary>
    Dismiss,
    /// <summary>Exit the application and release all its windows together.</summary>
    Quit
}

/// <summary>Admission of new work in a renderer participating in a desktop session quit.</summary>
public enum SessionQuitState
{
    /// <summary>Normal operation, including the initial round of close checks.</summary>
    Running,
    /// <summary>Pause application edits until the session owner decides.</summary>
    Prepared,
    /// <summary>The owner accepted the quit. Keep edits paused through shutdown.</summary>
    Committed
}

/// <summary>Set Cancel synchronously to keep the window open.</summary>
public sealed class WindowClosingEventArgs(WindowCloseReason reason) : CancelEventArgs
{
    /// <summary>The requested action.</summary>
    public WindowCloseReason Reason { get; } = reason;
}

public sealed partial class FrameWindow
{
    /// <summary>
    /// Raised before closing, dismissing or quitting. For async decisions, cancel first,
    /// then post a new request after saving. Forced shutdown and eviction bypass this event.
    /// </summary>
    public event EventHandler<WindowClosingEventArgs>? Closing;

    internal bool AllowsClose(WindowCloseReason reason)
    {
        if (Closing is not { } handlers) return true;
        var started = navigation;
        return FrameApp.Approve(this, handlers, new WindowClosingEventArgs(reason)) &&
            started == navigation && !IsClosed;
    }
}

public sealed partial class FrameApp
{
    // A native dialog can pump more close messages while a handler is running.
    private bool deciding;

    /// <summary>
    /// Raised before Exit, a native quit request or the last foreground window closes.
    /// Set Cancel synchronously to keep running. Lifetime cancellation always stops the loop.
    /// </summary>
    public event EventHandler<CancelEventArgs>? Quitting;

    private bool AllowsQuit() =>
        Quitting is not { } handlers || Approve(this, handlers, new CancelEventArgs());

    internal bool ApproveClose(FrameWindow window, WindowCloseReason reason)
    {
        if (deciding || stopping || QuitState != SessionQuitState.Running) return false;
        deciding = true;
        try
        {
            var revision = QuitRevision;
            if (!window.AllowsClose(reason)) return false;
            // Closing the last foreground window is also a quit decision. Either
            // callback can run a nested dispatcher turn that withdraws approval.
            if (reason == WindowCloseReason.Close && !background && windows.Count == 1)
                return AllowsQuit() && revision == QuitRevision && !window.IsClosed && !stopping;
            return !window.IsClosed && !stopping;
        }
        finally { deciding = false; }
    }

    internal Action? SessionQuit { get; set; }
    internal long QuitRevision { get; private set; }
    // A committed replacement invalidates consent even between renderer voting rounds.
    internal void DocumentChanged() => ++QuitRevision;

    /// <summary>Read on the dispatcher before admitting an application edit.</summary>
    public SessionQuitState QuitState { get; private set; }

    /// <summary>
    /// Raised synchronously on the dispatcher before a renderer makes a binding promise,
    /// then again on abort (Running) or acceptance (Committed). Pause edits on Prepared.
    /// Call InvalidateQuit inside that notification if the application cannot pause.
    /// </summary>
    public event Action<SessionQuitState>? QuitStateChanged;

    /// <summary>
    /// Withdraw pending consent on the dispatcher before changing application state.
    /// Throws InvalidOperationException once the renderer has promised to stay paused.
    /// Opening a window already invalidates prior consent.
    /// </summary>
    public void InvalidateQuit()
    {
        VerifyAccess();
        if (!deciding) RequireRunning();
        ++QuitRevision;
    }

    private void RequireRunning()
    {
        if (QuitState != SessionQuitState.Running)
            throw new InvalidOperationException("The renderer is paused for a session quit.");
    }

    internal bool PrepareQuit(long? approvedRevision)
    {
        VerifyAccess();
        if (deciding || stopping || QuitState != SessionQuitState.Running || approvedRevision != QuitRevision)
            return false;
        // Close admission before notifying the application. A modal callback can pump messages.
        deciding = true;
        try
        {
            if (SetQuitState(SessionQuitState.Prepared) && !stopping &&
                QuitState == SessionQuitState.Prepared && approvedRevision == QuitRevision) return true;
        }
        finally { deciding = false; }
        FinishQuit(false);
        return false;
    }

    internal void FinishQuit(bool committed)
    {
        VerifyAccess();
        if (QuitState != SessionQuitState.Prepared) return;
        // A modal loop can deliver an abort or disconnect inside the preparation
        // notification. Let PrepareQuit unwind before announcing Running to anyone.
        if (deciding) { ++QuitRevision; return; }
        SetQuitState(committed ? SessionQuitState.Committed : SessionQuitState.Running);
    }

    private bool SetQuitState(SessionQuitState state)
    {
        QuitState = state;
        if (QuitStateChanged is not { } handlers) return true;
        bool ok = true;
        foreach (var handler in Delegate.EnumerateInvocationList(handlers))
        {
            try { handler(state); }
            catch (Exception error)
            {
                // Fail closed during preparation, but always notify the remaining listeners on abort.
                LifetimeErrors.Report("FRAME quit state handler threw {0}.", error);
                ok = false;
            }
        }
        return ok;
    }

    private bool ApproveQuit()
    {
        if (deciding || stopping || QuitState != SessionQuitState.Running) return false;
        if (SessionQuit != null)
        {
            // Keep the requesting renderer alive until all peers have agreed.
            SessionQuit();
            return false;
        }
        if (!CanQuit()) return false;
        BeginStopping();
        return true;
    }

    internal bool CanQuit()
    {
        VerifyAccess();
        if (deciding || stopping || QuitState != SessionQuitState.Running) return false;
        deciding = true;
        try
        {
            var revision = QuitRevision;
            if (!AllowsQuit() || stopping) return false;
            // Consult every view, even hidden ones, before letting the backend tear down any.
            var pending = windows.Values.ToArray();
            foreach (var window in pending)
                if (window.IsClosed || !window.AllowsClose(WindowCloseReason.Quit) || stopping) return false;

            // A nested event loop may have opened or replaced a document during confirmation.
            return revision == QuitRevision && windows.Count == pending.Length && !pending.Any(window => window.IsClosed);
        }
        finally { deciding = false; }
    }

    internal static bool Approve<T>(object sender, EventHandler<T> handlers, T args) where T : CancelEventArgs
    {
        foreach (var handler in Delegate.EnumerateInvocationList(handlers))
        {
            try { handler(sender, args); }
            catch (Exception error)
            {
                // A broken confirmation must not destroy unsaved work or escape the native callback.
                LifetimeErrors.Report("FRAME cancelled a close request after a handler threw {0}.", error);
                return false;
            }
            if (args.Cancel) return false;
        }
        return true;
    }
}
