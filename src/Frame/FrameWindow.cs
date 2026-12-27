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

    /// <summary>Request a new size subject to platform constraints.</summary>
    public void Resize(int width, int height) => Handle.Resize(width, height);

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
