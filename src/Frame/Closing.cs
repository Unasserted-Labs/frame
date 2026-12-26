using System.ComponentModel;
using System.Diagnostics;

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

    internal bool AllowsClose(WindowCloseReason reason) =>
        Closing is not { } handlers || FrameApp.Approve(this, handlers, new WindowClosingEventArgs(reason));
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
        if (deciding || stopping) return false;
        deciding = true;
        try
        {
            if (!window.AllowsClose(reason)) return false;
            if (reason == WindowCloseReason.Close && !background && windows.Count == 1 && !AllowsQuit())
                return false;
            return !window.IsClosed && !stopping;
        }
        finally { deciding = false; }
    }

    internal Action? SessionQuit { get; set; }
    internal long QuitRevision { get; private set; }

    /// <summary>
    /// Withdraw pending consent if application state changes during a multi-process quit.
    /// Call on the dispatcher. Opening a window already invalidates prior consent.
    /// </summary>
    public void InvalidateQuit()
    {
        VerifyAccess();
        ++QuitRevision;
    }

    private bool ApproveQuit()
    {
        if (deciding || stopping) return false;
        if (SessionQuit != null)
        {
            // Keep the requesting renderer alive until all peers have agreed.
            SessionQuit();
            return false;
        }
        if (!CanQuit()) return false;
        stopping = true;
        return true;
    }

    internal bool CanQuit()
    {
        VerifyAccess();
        if (deciding || stopping) return false;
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
                Trace.TraceError("FRAME cancelled a close request after a handler threw {0}.", error.GetType().Name);
                return false;
            }
            if (args.Cancel) return false;
        }
        return true;
    }
}
