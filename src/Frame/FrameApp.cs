namespace Frame;

// A native provider only sees a new window once Show attaches it. Keep its
// foreground loop alive while configuration can close the previous window.
internal interface IWindowSetup
{
    void BeginWindowSetup();
    void EndWindowSetup();
}

/// <summary>One application loop per process. Enter Run synchronously on the main thread.</summary>
public sealed partial class FrameApp(IDesktopBackend backend, bool background = false)
{
    private readonly IDesktopBackend backend = backend ?? throw new ArgumentNullException(nameof(backend));
    private readonly DispatcherPosts posts = (backend as IDispatcherOwner)?.Posts ?? new(backend);
    private readonly Dictionary<string, FrameWindow> windows = new(StringComparer.Ordinal);
    private int entered;
    private bool unhandledFailure;
    internal IDesktopBackend Provider => backend;
    internal void ReportUnhandledFailure() => unhandledFailure = true;
    private volatile int thread;
    private volatile bool stopping;
    internal bool IsStopping => stopping;

    /// <summary>Check which optional desktop features are available before using them.</summary>
    public Features Features => backend.Features;
    /// <summary>True only on the dispatcher thread while the loop is running.</summary>
    public bool CheckAccess => Environment.CurrentManagedThreadId == thread;
    /// <summary>Number of live windows, including hidden and retained views. Read on the dispatcher.</summary>
    public int WindowCount { get { VerifyAccess(); return windows.Count; } }

    /// <summary>Enter the loop once. Configure windows in the startup callback. Cancellation requests exit.</summary>
    public int Run(Action<FrameApp> start, CancellationToken cancellation = default)
    {
        ArgumentNullException.ThrowIfNull(start);
        if (Interlocked.Exchange(ref entered, 1) != 0)
            throw new InvalidOperationException("An application loop can only run once.");
        cancellation.ThrowIfCancellationRequested();
        CancellationTokenRegistration registration = default;
        var errors = new LifetimeErrors();
        int result = 0;
        try
        {
            backend.QuitRequested += ApproveQuit;
            result = backend.Run(() =>
            {
                thread = Environment.CurrentManagedThreadId;
                registration = cancellation.Register(() => PostRequired(Stop));
                if (!cancellation.IsCancellationRequested) start(this);
            }, background);
        }
        catch (Exception error) { errors.Record(error); }
        finally
        {
            BeginStopping();
            errors.Attempt(() => backend.QuitRequested -= ApproveQuit);
            errors.Attempt(registration.Dispose);
            errors.Attempt(DetachWindows);
            thread = 0;
            errors.Attempt(FinishShutdown);
        }
        errors.ThrowIfAny();
        return result == 0 && (unhandledFailure || ShutdownTimedOut) ? 1 : result;
    }

    private void DetachWindows()
    {
        // A failing Closed subscriber must not keep other documents and timers alive.
        List<Exception>? failures = null;
        foreach (var window in windows.Values.ToArray())
        {
            try { window.Detach(); }
            catch (Exception error) { (failures ??= []).Add(error); }
        }
        if (failures != null) throw new AggregateException("Window cleanup failed.", failures);
    }

    /// <summary>
    /// Queue work from any thread. Returns false before startup, during shutdown or when the
    /// dispatcher cannot accept the work. A rejected application callback is never replayed.
    /// </summary>
    public bool Post(Action action) => Post(action, retry: false);

    internal bool PostRequired(Action action) => Post(action, retry: true);

    private bool Post(Action action, bool retry)
    {
        ArgumentNullException.ThrowIfNull(action);
        return thread != 0 && !stopping && posts.Post(() => { if (!stopping) action(); }, retry);
    }

    /// <summary>
    /// Open a window on the dispatcher. Reusing an ID focuses the original window without reconfiguring it.
    /// Use a distinct ID for each document with different permissions.
    /// </summary>
    public FrameWindow Open(string id, WindowOptions options, Action<FrameWindow>? configure = null)
    {
        ValidateOpen(id, options);
        if (windows.TryGetValue(id, out var existing))
        {
            existing.Focus();
            return existing;
        }
        return CreateWindow(id, options, configure);
    }

    private FrameWindow CreateWindow(string id, WindowOptions options, Action<FrameWindow>? configure)
    {
        // Recheck after a flyout close, which can pump a nested dispatcher turn.
        RequireRunning();
        backend.Require(windows.Count == 0 ? Features.Windows : Features.Windows | Features.MultipleWindows);
        if (options.Panel != null) backend.Require(Features.StatusPanels);
        if (options.EnableEvents) backend.Require(Features.DocumentMessages);
        if (options.FlyoutAnchor != null) backend.Require(Features.WebFlyouts);
        options = options.Snapshot();
        var window = new FrameWindow(this, id, backend.Create(options), options, () => windows.Remove(id));
        windows.Add(id, window);
        ++QuitRevision;
        var setup = backend as IWindowSetup;
        setup?.BeginWindowSetup();
        try
        {
            configure?.Invoke(window);
            if (stopping) window.Detach();
            else if (!window.IsClosed) window.Start();
            return window;
        }
        catch (Exception openError)
        {
            try { window.Detach(); }
            catch (Exception closeError) { throw new AggregateException(openError, closeError); }
            throw;
        }
        finally { setup?.EndWindowSetup(); }
    }

    /// <summary>
    /// Toggle a transient web surface on the dispatcher. A retained page is reusable only
    /// at the same icon and with the same options. Use a distinct id for each security context.
    /// </summary>
    public void ToggleFlyout(string id, WindowOptions options, Action<FrameWindow>? configure = null)
    {
        ValidateOpen(id, options);
        if (options.FlyoutAnchor == null) throw new ArgumentException("Missing flyout anchor.", nameof(options));
        backend.Require(Features.WebFlyouts);
        if (windows.TryGetValue(id, out var existing))
        {
            if (existing.Options.FlyoutAnchor == null)
                throw new InvalidOperationException("This id belongs to a regular window.");
            if (!existing.IsRetained) { existing.Dismiss(); return; }
            if (existing.Options.CanReuseFlyout(options))
            {
                existing.Focus();
                return;
            }
            existing.Close();
            // A close handler may have stopped the dispatcher or reclaimed the ID.
            // Never focus that replacement as if it were this flyout.
            if (stopping || windows.ContainsKey(id)) return;
        }
        CreateWindow(id, options, configure);
    }

    private void ValidateOpen(string id, WindowOptions options)
    {
        VerifyAccess();
        ObjectDisposedException.ThrowIf(stopping, this);
        RequireRunning();
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        ArgumentNullException.ThrowIfNull(options);
        options.Validate();
    }

    /// <summary>Evict dismissed views on a security boundary or under memory pressure.</summary>
    public void ReleaseRetainedWindows()
    {
        VerifyAccess();
        foreach (var window in windows.Values.ToArray())
            if (!window.IsClosed && window.IsRetained) window.Destroy();
    }

    /// <summary>Request a system notification on the dispatcher. Use only text suitable for public display.</summary>
    public void Notify(string title, string message)
    {
        VerifyAccess();
        backend.Require(Features.Notifications);
        backend.Notify(title, message);
    }

    /// <summary>Request an orderly quit. Quitting or a window's Closing handler can cancel.</summary>
    public void Exit()
    {
        VerifyAccess();
        if (ApproveQuit()) backend.Stop();
    }

    // A revoked owner or cancelled lifetime token cannot keep the application running.
    internal void Stop()
    {
        VerifyAccess();
        if (stopping) return;
        BeginStopping();
        backend.Stop();
    }

    internal void CloseBeforeAttachment(FrameWindow window)
    {
        // No native Closed event can end this foreground loop. A Closed
        // subscriber may synchronously open a replacement under the same ID.
        try { window.Detach(); }
        finally { if (!background && windows.Count == 0) Stop(); }
    }

    private void BeginStopping()
    {
        stopping = true;
        posts.Stop();
    }

    internal void VerifyAccess()
    {
        if (!CheckAccess) throw new InvalidOperationException("Use FrameApp.Post from a worker thread.");
    }
}
