namespace Frame;

/// <summary>One application loop per process. Enter Run synchronously on the main thread.</summary>
public sealed class FrameApp(IDesktopBackend backend, bool background = false)
{
    private readonly Dictionary<string, FrameWindow> windows = new(StringComparer.Ordinal);
    private int entered;
    private volatile int thread;
    private volatile bool stopping;
    public Features Features => backend.Features;
    public bool CheckAccess => Environment.CurrentManagedThreadId == thread;
    public int WindowCount { get { VerifyAccess(); return windows.Count; } }

    public int Run(Action<FrameApp> start, CancellationToken cancellation = default)
    {
        ArgumentNullException.ThrowIfNull(start);
        if (Interlocked.Exchange(ref entered, 1) != 0)
            throw new InvalidOperationException("An application loop can only run once.");
        cancellation.ThrowIfCancellationRequested();
        CancellationTokenRegistration registration = default;
        try
        {
            return backend.Run(() =>
            {
                thread = Environment.CurrentManagedThreadId;
                registration = cancellation.Register(() => Post(Exit));
                if (!cancellation.IsCancellationRequested) start(this);
            }, background);
        }
        finally
        {
            stopping = true;
            registration.Dispose();
            foreach (var window in windows.Values.ToArray()) window.Detach();
            thread = 0;
        }
    }

    public bool Post(Action action)
    {
        ArgumentNullException.ThrowIfNull(action);
        return thread != 0 && !stopping && backend.Post(() => { if (!stopping) action(); });
    }

    public FrameWindow Open(string id, WindowOptions options, Action<FrameWindow>? configure = null)
    {
        VerifyAccess();
        ObjectDisposedException.ThrowIf(stopping, this);
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        options.Validate();
        if (windows.TryGetValue(id, out var existing))
        {
            existing.Focus();
            return existing;
        }
        backend.Require(windows.Count == 0 ? Features.Windows : Features.Windows | Features.MultipleWindows);
        if (options.Panel != null) backend.Require(Features.StatusPanels);
        if (options.FlyoutAnchor != null) backend.Require(Features.WebFlyouts);
        var window = new FrameWindow(this, backend.Create(options), options, () => windows.Remove(id));
        windows.Add(id, window);
        try
        {
            configure?.Invoke(window);
            window.Show();
            return window;
        }
        catch { window.Detach(); throw; }
    }

    /// <summary>
    /// Toggle a transient web surface on the dispatcher. A retained page is reusable only
    /// at the same icon and with the same options. Use a distinct id for each security context.
    /// </summary>
    public void ToggleFlyout(string id, WindowOptions options, Action<FrameWindow>? configure = null)
    {
        VerifyAccess();
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        options.Validate();
        if (options.FlyoutAnchor == null) throw new ArgumentException("Missing flyout anchor.", nameof(options));
        backend.Require(Features.WebFlyouts);
        if (windows.TryGetValue(id, out var existing))
        {
            if (existing.Options.FlyoutAnchor == null)
                throw new InvalidOperationException("This id belongs to a regular window.");
            if (!existing.IsRetained) { existing.Dismiss(); return; }
            if (existing.Options == options && existing.Options.Source.AbsoluteUri == options.Source.AbsoluteUri)
            {
                existing.Focus();
                return;
            }
            existing.Close();
        }
        Open(id, options, configure);
    }

    /// <summary>Evict dismissed views on a security boundary or under memory pressure.</summary>
    public void ReleaseRetainedWindows()
    {
        VerifyAccess();
        foreach (var window in windows.Values.ToArray())
            if (!window.IsClosed && window.IsRetained) window.Close();
    }

    public void Notify(string title, string message)
    {
        VerifyAccess();
        backend.Require(Features.Notifications);
        backend.Notify(title, message);
    }

    public void Exit()
    {
        VerifyAccess();
        if (stopping) return;
        stopping = true;
        backend.Stop();
    }

    internal void VerifyAccess()
    {
        if (!CheckAccess) throw new InvalidOperationException("Use FrameApp.Post from a worker thread.");
    }
}

public sealed partial class FrameWindow
{
    private readonly FrameApp app;
    private readonly INativeWindow native;
    private readonly Action remove;
    private readonly WindowOptions options;
    internal WindowOptions Options => options;
    public bool IsClosed { get; private set; }
    public event Action? Closed;
    public event Action? Ready;

    internal FrameWindow(FrameApp app, INativeWindow native, WindowOptions options, Action remove)
    {
        this.app = app;
        this.native = native;
        this.options = options;
        this.remove = remove;
        native.Closed += Detach;
        native.CloseRequested += RequestClose;
        native.Navigating += Navigate;
        native.Loading += Loading;
        native.Loaded += Loaded;
        native.Popup += Popup;
        native.Message += Receive;
    }


    internal void Detach()
    {
        if (IsClosed) return;
        IsClosed = true;
        CancelExpiry();
        native.Closed -= Detach;
        native.CloseRequested -= RequestClose;
        native.Navigating -= Navigate;
        native.Loading -= Loading;
        native.Loaded -= Loaded;
        native.Popup -= Popup;
        native.Message -= Receive;
        token = null;
        commands.Clear();
        remove();
        Closed?.Invoke();
    }

    private INativeWindow Handle
    {
        get
        {
            app.VerifyAccess();
            ObjectDisposedException.ThrowIf(IsClosed, this);
            return native;
        }
    }
    public void Show() => Present(false);
    public void Hide() => Handle.Hide();
    public void Minimize() => Handle.Minimize();
    public void Focus() => Present(true);
    public void Resize(int width, int height) => Handle.Resize(width, height);
    public void Close() => Handle.Close();
}
