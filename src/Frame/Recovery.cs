namespace Frame;

/// <summary>Failures affecting one web window. Native application loop failures still propagate from Run.</summary>
public enum WindowFailureKind
{
    /// <summary>The engine could not load a document or received an HTTP error.</summary>
    Navigation,
    /// <summary>The page's renderer or its browser process exited unexpectedly.</summary>
    RendererExited,
    /// <summary>The first document did not finish before the configured startup deadline.</summary>
    StartupTimeout,
    /// <summary>A window-specific browser operation such as attachment or sending a reply failed.</summary>
    WebView,
    /// <summary>The required system web runtime is not installed. Install it before retrying.</summary>
    RuntimeMissing,
    /// <summary>The selected web runtime lacks a required capability. Update it before retrying.</summary>
    RuntimeIncompatible,
    /// <summary>The document loaded but its frontend did not acknowledge startup in time.</summary>
    FrontendTimeout
}

/// <summary>Cause of an unexpected renderer exit, as reported by the web engine.</summary>
public enum RendererTerminationReason
{
    /// <summary>The process crashed.</summary>
    Crashed,
    /// <summary>The process ran out of memory or exceeded its memory limit.</summary>
    OutOfMemory,
    /// <summary>The process was explicitly terminated.</summary>
    Terminated,
    /// <summary>The process could not start.</summary>
    LaunchFailed
}

/// <summary>Failure details without sensitive document URLs or native error text.</summary>
/// <param name="Kind">The failing operation.</param>
/// <param name="HttpStatusCode">HTTP error status when supplied by the engine.</param>
public sealed record WindowFailure(WindowFailureKind Kind, int? HttpStatusCode = null)
{
    /// <summary>Cause of <see cref="WindowFailureKind.RendererExited"/> when known. Otherwise null.</summary>
    public RendererTerminationReason? TerminationReason { get; init; }
}

public sealed partial class FrameWindow
{
    private Timer? deadline;
    private long attempt;
    private bool retryOnPresent;

    /// <summary>Last unresolved failure, cleared when the replacement starts.</summary>
    public WindowFailure? LastFailure { get; private set; }

    /// <summary>
    /// Raised on the dispatcher. Call Retry or Close, immediately or after posting a decision.
    /// Without a subscriber, the failed window closes and Run reports a nonzero exit code.
    /// </summary>
    public event Action<WindowFailure>? Failed;

    /// <summary>
    /// Acknowledge the current document on the dispatcher. Call directly from a bound command
    /// when the frontend is usable. Repeated calls are harmless. This does not affect browser startup.
    /// </summary>
    public void MarkFrontendReady()
    {
        _ = Handle;
        // A modal callback may have pumped a full reload before its handler returns.
        if (dispatcherRequest is { } request && request.Channel != documentChannel) return;
        if (document != null && pending == null && deadline != null) StopDeadline();
    }

    internal void Start()
    {
        configurationComplete = true;
        if (options.Panel == null)
            StartDeadline(options.StartupTimeout, WindowFailureKind.StartupTimeout);
        // Attach a new native view directly. Present would resume the failed view's
        // retention policy and cancel its eviction before this attachment succeeds.
        AttachView();
    }

    private void StartDeadline(TimeSpan timeout, WindowFailureKind kind)
    {
        long expected = ++attempt;
        deadline = new Timer(_ => app.PostRequired(() =>
        {
            if (!IsClosed && expected == attempt) OnFailure(new(kind));
        }), null, timeout, Timeout.InfiniteTimeSpan);
    }

    private void StopDeadline()
    {
        ++attempt;
        deadline?.Dispose();
        deadline = null;
    }

    private void OnCommit(Uri target)
    {
        if (LastFailure != null) return;
        // Only a commit retires a loaded document. Keep timing the first load through redirects.
        if (document != null) StopDeadline();
        Loading(target);
    }

    private void OnLoaded(Uri target)
    {
        if (LastFailure != null) return;
        if (committed && Allowed(target))
        {
            StopDeadline();
            if (options.FrontendTimeout is { } timeout)
                StartDeadline(timeout, WindowFailureKind.FrontendTimeout);
        }
        Loaded(target);
    }

    private void DiscardDocument()
    {
        StopDeadline();
        applying = default;
        app.DocumentChanged();
        ++navigation;
        committed = false;
        pending = document = null;
        confirmation = default;
        token = null;
        CancelRequests();
    }

    private void OnFailure(WindowFailure failure)
    {
        if (IsClosed || LastFailure != null) return;
        LastFailure = failure;
        bool revoke = failure.Kind == WindowFailureKind.FrontendTimeout && token != null;
        DiscardDocument();
        // A timed-out frontend can remain visible while the app decides how to recover.
        // Release its pending calls, including pickers whose dispatch timers have stopped.
        if (revoke)
        {
            try { native.Send(BridgeProtocol.Revoked(documentChannel)); }
            catch (Exception error) { LifetimeErrors.Report("Unable to revoke the failed document ({0}).", error); }
        }
        if (Failed is { } handler) handler(failure);
        else
        {
            app.ReportUnhandledFailure();
            Destroy();
        }
    }

    /// <summary>
    /// Recreate the failed view from its original options, preserving bindings, event subscriptions
    /// and the latest explicit resize, zoom and full screen requests.
    /// A dismissed view waits for Show or Focus and can still expire. If attachment
    /// throws, the next presentation retries within the original retention period.
    /// The replacement starts a new document. Use bounded retries and close on persistent failure.
    /// </summary>
    public void Retry()
    {
        _ = Handle;
        if (LastFailure == null) throw new InvalidOperationException("Only a failed window can be retried.");
        if (IsRetained) { retryOnPresent = true; return; }
        ReplaceFailedView();
    }

    private void ReplaceFailedView()
    {
        var previous = Handle;
        var failure = LastFailure;
        // Attach before retiring the old view so a foreground loop never sees zero windows.
        var replacement = app.Provider.Create(options);
        var deferred = retryOnPresent;
        retryOnPresent = false;
        Unsubscribe();
        native = replacement;
        LastFailure = null;
        ++navigation;
        app.DocumentChanged();
        // A backend can signal Closed while unwinding a failed Show. The old
        // view still owns this window and its bindings until Show succeeds.
        bool closed = false;
        void ClosedDuringShow()
        {
            closed = true;
            if (ReferenceEquals(native, replacement)) applying = default;
        }
        Subscribe(ClosedDuringShow);
        try { Start(); }
        catch
        {
            if (!IsClosed && ReferenceEquals(native, replacement))
            {
                Unsubscribe();
                // Show can load a document and start commands before a later
                // setup request throws. Retire that document before rollback.
                DiscardDocument();
                native = previous;
                LastFailure = failure;
                retryOnPresent = deferred;
                Subscribe();
            }
            else previous.Close();
            throw;
        }
        finally { replacement.Closed -= ClosedDuringShow; }
        try
        {
            if (IsClosed || !ReferenceEquals(native, replacement)) return;
            if (closed) { Detach(); return; }
            replacement.Closed += Detach;
            if (deferred) CancelExpiry();
        }
        finally { previous.Close(); }
    }
}
