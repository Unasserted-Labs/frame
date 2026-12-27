namespace Frame;

/// <summary>One dispatcher-owned window. Use FrameApp.Post to request changes from a worker.</summary>
public sealed partial class FrameWindow : IFrameBindings
{
    private readonly FrameApp app;
    private readonly string windowId;
    private INativeWindow native;
    private bool configurationComplete;
    private readonly Action remove;
    private readonly WindowOptions options;
    internal WindowOptions Options => options;

    // Remember only explicit requests. A replacement gets the latest values,
    // while showing an existing window leaves user adjustments alone.
    private struct ViewSettings
    {
        public (int Width, int Height)? Size;
        public int? Zoom;
        public bool? FullScreen;
    }
    private ViewSettings settings, applying;

    /// <summary>True after native destruction or application shutdown.</summary>
    public bool IsClosed { get; private set; }

    /// <summary>Raised once after the window ID has been released.</summary>
    public event Action? Closed;

    /// <summary>Raised when an allowed page finishes loading. The frontend may still be mounting.</summary>
    public event Action? Ready;

    internal FrameWindow(FrameApp app, string windowId, INativeWindow native, WindowOptions options, Action remove)
    {
        this.app = app;
        this.windowId = windowId;
        this.native = native;
        this.options = options;
        this.remove = remove;
        Subscribe();
    }

    private void Subscribe(Action? onClosed = null)
    {
        native.Failed += OnFailure;
        native.Closed += onClosed ?? Detach;
        native.CloseRequested += RequestClose;
        native.Navigating += Navigate;
        native.NavigationCancelled += OnNavigationCancelled;
        native.Loading += OnCommit;
        native.Loaded += OnLoaded;
        native.Popup += Popup;
        native.Message += Receive;
    }

    private void Unsubscribe()
    {
        native.Failed -= OnFailure;
        native.Closed -= Detach;
        native.CloseRequested -= RequestClose;
        native.Navigating -= Navigate;
        native.NavigationCancelled -= OnNavigationCancelled;
        native.Loading -= OnCommit;
        native.Loaded -= OnLoaded;
        native.Popup -= Popup;
        native.Message -= Receive;
    }

    internal void Detach()
    {
        if (IsClosed) return;
        IsClosed = true;
        CancelExpiry();
        StopDeadline();
        Unsubscribe();
        token = null;
        CancelRequests();
        commands.Clear();
        remove();
        if (Closed is not { } handlers) return;
        if (handlers.HasSingleTarget) { handlers(); return; }
        var errors = new LifetimeErrors();
        foreach (var handler in Delegate.EnumerateInvocationList(handlers))
            errors.Attempt(handler);
        errors.ThrowIfAny();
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

    /// <summary>Reveal the window and cancel any scheduled expiry.</summary>
    public void Show() => Present(false);

    /// <summary>Hide without applying the dismissal policy or scheduling eviction.</summary>
    public void Hide() => Handle.Hide();

    /// <summary>Minimize the window without dismissing the document.</summary>
    public void Minimize() => Handle.Minimize();

    /// <summary>Reveal the window, cancel expiry and request keyboard focus.</summary>
    public void Focus() => Present(true);

    /// <summary>Request a size subject to platform constraints. During configuration the last size wins.</summary>
    public void Resize(int width, int height)
    {
        var handle = Handle;
        if (configurationComplete) handle.Resize(width, height);
        settings.Size = (width, height);
        applying.Size = null;
    }

    private void AttachView()
    {
        var handle = Handle;
        // Show can synchronously run a Ready handler. A newer request made
        // there takes effect directly and clears its slot in this snapshot.
        applying = settings;
        handle.Show();
        bool Current() => !IsClosed && !app.IsStopping && ReferenceEquals(handle, native);
        try
        {
            // Set the windowed bounds before full screen saves them for restoration.
            if (applying.Size is { } size && Current()) handle.Resize(size.Width, size.Height);
            if (applying.Zoom is { } zoom && Current()) handle.SetZoom(zoom);
            if (applying.FullScreen is { } full && Current()) handle.FullScreen(full);
        }
        catch (Exception setupError)
        {
            // Show succeeded. Neither Open's detach nor Retry's rollback
            // destroys an already attached native window.
            if (Current())
            {
                try { handle.Close(); }
                catch (Exception closeError) { throw new AggregateException(setupError, closeError); }
            }
            throw;
        }
        finally { applying = default; }
    }

    /// <summary>Request destruction regardless of dismissal policy. Closing can cancel.</summary>
    public void Close()
    {
        var handle = Handle;
        if (!app.ApproveClose(this, WindowCloseReason.Close)) return;
        if (configurationComplete) handle.Close();
        else app.CloseBeforeAttachment(this);
    }

    internal void Destroy() => Handle.Close();
}
