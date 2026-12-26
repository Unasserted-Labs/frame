namespace Frame;

[Flags]
public enum Features
{
    None = 0, Windows = 1, Dialogs = 2, Notifications = 4,
    MultipleWindows = 8, DocumentMessages = 16, StatusPanels = 32, WebFlyouts = 64
}

public enum CloseBehavior { Destroy, Hide, Suspend, Adaptive }
public enum Picker { Folder, File }

public sealed record StatusPanel(string Text, string Button, Action Invoke);

public sealed record WindowOptions(string Title, Uri Source, int Width = 1000, int Height = 720)
{
    /// <summary>A native text panel with a single action. No WebView is created.</summary>
    public static WindowOptions ForPanel(string title, StatusPanel panel) =>
        new(title, new Uri("about:blank")) { Panel = panel ?? throw new ArgumentNullException(nameof(panel)) };

    public StatusPanel? Panel { get; private init; }
    public TimeSpan Retention { get; init; } = TimeSpan.FromSeconds(5);
    public int MinWidth { get; init; } = 320;
    public int MinHeight { get; init; } = 240;
    public (int X, int Y)? Position { get; init; }
    /// <summary>Windows notification icon bounds in signed screen pixels. The popup uses logical Width and Height.</summary>
    public (int Left, int Top, int Right, int Bottom)? FlyoutAnchor { get; init; }
    public bool Borderless { get; init; }
    public string? Icon { get; init; }
    public string? UserAgent { get; init; }
    public CloseBehavior OnClose { get; init; }
    public IReadOnlyList<string> AdditionalPaths { get; init; } = [];
    public Action<Uri>? ExternalLink { get; init; }

    internal bool AllowsDocument(Uri target)
    {
        var page = Source;
        if (Panel != null || target is not { IsAbsoluteUri: true } || target.UserInfo.Length != 0) return false;
        if (page.IsFile) return target.IsFile && target == page;
        return target.Scheme == page.Scheme && target.Host == page.Host && target.Port == page.Port &&
            (target.AbsolutePath == page.AbsolutePath || AdditionalPaths.Contains(target.AbsolutePath));
    }

    public void Validate()
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(Title);
        if (Width < MinWidth || Height < MinHeight || MinWidth < 1 || MinHeight < 1)
            throw new ArgumentOutOfRangeException(nameof(Width), "Invalid window bounds.");
        if (!Enum.IsDefined(OnClose)) throw new ArgumentOutOfRangeException(nameof(OnClose));
        if (OnClose == CloseBehavior.Adaptive && (Retention <= TimeSpan.Zero || Retention > TimeSpan.FromDays(1)))
            throw new ArgumentOutOfRangeException(nameof(Retention));
        if (FlyoutAnchor is { } anchor &&
            (Panel != null || Position != null || anchor.Left >= anchor.Right || anchor.Top >= anchor.Bottom))
            throw new ArgumentException("A web flyout needs nonempty icon bounds and no explicit position.", nameof(FlyoutAnchor));
        if (Panel != null)
        {
            ArgumentNullException.ThrowIfNull(Panel.Invoke);
            ArgumentException.ThrowIfNullOrWhiteSpace(Panel.Button);
            ArgumentNullException.ThrowIfNull(Panel.Text);
            if (Source.AbsoluteUri != "about:blank") throw new ArgumentException("Panels have no document.");
            return;
        }
        if (!Source.IsAbsoluteUri || Source.UserInfo.Length != 0 ||
            !(Source.IsFile && Source.Host.Length == 0 ||
              Source.Scheme == Uri.UriSchemeHttp && Source.Host == "127.0.0.1"))
            throw new ArgumentException("Use a local file or an IPv4 loopback HTTP URL.");
    }
}

// All methods except Post run on the UI thread. Providers must suppress popups.
public interface IDesktopBackend
{
    Features Features { get; }
    int Run(Action started, bool background);
    bool Post(Action action);
    void Stop();
    INativeWindow Create(WindowOptions options);
    void Notify(string title, string message) => throw new NotSupportedException();
}

public interface INativeWindow
{
    event Func<Uri, bool>? Navigating;
    // A top-level document committed. A cancelled redirect can finish without a commit.
    event Action<Uri>? Loading;
    event Action<Uri>? Loaded;
    event Action<Uri>? Popup;
    event Action<Uri, string>? Message;
    event Action? Closed;
    event Func<bool>? CloseRequested { add { } remove { } }
    void Suspend() { }
    void Resume() { }
    void Show();
    void Hide();
    void Minimize();
    void Focus();
    void Resize(int width, int height);
    void Close();
    void Send(string message);
    void SetZoom(int percent) => throw new NotSupportedException();
    void FullScreen(bool enabled) => throw new NotSupportedException();
    string? Choose(Picker type) => throw new NotSupportedException();
}

public static class Capabilities
{
    public static void Require(this IDesktopBackend backend, Features features)
    {
        var missing = features & ~backend.Features;
        if (missing != Features.None)
            throw new NotSupportedException($"Desktop provider does not support {missing}.");
    }
}
