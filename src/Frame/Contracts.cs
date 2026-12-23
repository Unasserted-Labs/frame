namespace Frame;

[Flags]
public enum Features
{
    None = 0, Windows = 1, Dialogs = 2, Notifications = 4,
    MultipleWindows = 8, DocumentMessages = 16
}

public enum CloseBehavior { Destroy, Hide }
public enum Picker { Folder, File }

public sealed record WindowOptions(string Title, Uri Source, int Width = 1000, int Height = 720)
{
    public int MinWidth { get; init; } = 320;
    public int MinHeight { get; init; } = 240;
    public (int X, int Y)? Position { get; init; }
    public bool Borderless { get; init; }
    public string? Icon { get; init; }
    public string? UserAgent { get; init; }
    public CloseBehavior OnClose { get; init; }
    public IReadOnlyList<string> AdditionalPaths { get; init; } = [];
    public Action<Uri>? ExternalLink { get; init; }

    public void Validate()
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(Title);
        if (Width < MinWidth || Height < MinHeight || MinWidth < 1 || MinHeight < 1)
            throw new ArgumentOutOfRangeException(nameof(Width), "Invalid window bounds.");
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
