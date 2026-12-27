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
    RuntimeIncompatible
}

/// <summary>Failure details without sensitive document URLs or native error text.</summary>
/// <param name="Kind">The failing operation.</param>
/// <param name="HttpStatusCode">HTTP error status when supplied by the engine.</param>
public sealed record WindowFailure(WindowFailureKind Kind, int? HttpStatusCode = null);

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

    internal void Start()
    {
        configurationComplete = true;
        if (options.Panel == null)
        {
            long expected = ++attempt;
            deadline = new Timer(_ => app.PostRequired(() =>
            {
                if (!IsClosed && expected == attempt)
                    OnFailure(new(WindowFailureKind.StartupTimeout));
            }), null, options.StartupTimeout, Timeout.InfiniteTimeSpan);
        }
        // Attach a new native view directly. Present would resume the failed view's
        // retention policy and cancel its eviction before this attachment succeeds.
        Handle.Show();
    }

    private void StopDeadline()
    {
        ++attempt;
        deadline?.Dispose();
        deadline = null;
    }

    private void OnCommit(Uri target)
    {
        if (LastFailure == null) Loading(target);
    }

    private void OnLoaded(Uri target)
    {
        if (LastFailure != null) return;
        if (committed && Allowed(target)) StopDeadline();
        Loaded(target);
    }

    private void OnFailure(WindowFailure failure)
    {
        if (IsClosed || LastFailure != null) return;
        StopDeadline();
        LastFailure = failure;
        app.DocumentChanged();
        ++navigation;
        committed = false;
        pending = document = null;
        token = null;
        CancelRequests();
        if (Failed is { } handler) handler(failure);
        else
        {
            app.ReportUnhandledFailure();
            Destroy();
        }
    }

    /// <summary>
    /// Recreate the failed view from its original options, preserving bindings and event subscriptions.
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
        void ClosedDuringShow() => closed = true;
        Subscribe(ClosedDuringShow);
        try { Start(); }
        catch
        {
            if (!IsClosed && ReferenceEquals(native, replacement))
            {
                StopDeadline();
                Unsubscribe();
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
