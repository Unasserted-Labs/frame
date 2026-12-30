namespace Frame;

/// <summary>Policy for website data such as cookies and local storage.</summary>
public enum WebStorage
{
    /// <summary>Use private browsing. Windows may share session data within a process.</summary>
    Ephemeral,
    /// <summary>Use the engine's persistent profile. Use a stable app identity and document origin.</summary>
    Persistent
}

/// <summary>Policy for user close and <see cref="FrameWindow.Dismiss"/> after Closing approves the request.</summary>
public enum CloseBehavior
{
    /// <summary>Release the window and its document immediately. This is the default.</summary>
    Destroy,
    /// <summary>Keep the hidden document running until explicitly closed.</summary>
    Hide,
    /// <summary>Hide and request suspension. The platform can keep executing scripts.</summary>
    Suspend,
    /// <summary>Request suspension, then close after the retention interval unless reopened.</summary>
    Adaptive
}

/// <summary>Native text and one button. The action runs on the dispatcher.</summary>
public sealed record StatusPanel(string Text, string Button, Action Invoke);

/// <summary>Initial appearance, navigation policy and lifetime for one window.</summary>
/// <param name="Title">Public window title.</param>
/// <param name="Source">Local file or HTTP URL on 127.0.0.1. For a native panel use <see cref="ForPanel"/>.</param>
/// <param name="Width">Initial window width.</param>
/// <param name="Height">Initial window height.</param>
public sealed record WindowOptions(string Title, Uri Source, int Width = 1000, int Height = 720)
{
    /// <summary>Create a native text panel with a single action and no WebView.</summary>
    public static WindowOptions ForPanel(string title, StatusPanel panel) =>
        new(title, new Uri("about:blank")) { Panel = panel ?? throw new ArgumentNullException(nameof(panel)) };

    /// <summary>The native panel, or null for a web document.</summary>
    public StatusPanel? Panel { get; private init; }
    /// <summary>How long Adaptive keeps a dismissed window. Defaults to five seconds, up to one day.</summary>
    public TimeSpan Retention { get; init; } = TimeSpan.FromSeconds(5);
    /// <summary>Deadline for the first document, including browser initialization. Does not time frontend mounting.</summary>
    public TimeSpan StartupTimeout { get; init; } = TimeSpan.FromSeconds(60);
    /// <summary>
    /// Optional time after each document loads to call <see cref="FrameWindow.MarkFrontendReady"/>.
    /// Disabled by default. Use a positive interval up to one day.
    /// </summary>
    public TimeSpan? FrontendTimeout { get; init; }
    /// <summary>Minimum width when resizing.</summary>
    public int MinWidth { get; init; } = 320;
    /// <summary>Minimum height when resizing.</summary>
    public int MinHeight { get; init; } = 240;
    /// <summary>Optional initial screen coordinates. Leave unset to use platform placement.</summary>
    public (int X, int Y)? Position { get; init; }
    /// <summary>Website data is ephemeral by default. This is separate from window retention.</summary>
    public WebStorage Storage { get; init; }
    /// <summary>Notification icon bounds from the tray callback, in platform coordinates. The popup uses logical Width and Height.</summary>
    public (int Left, int Top, int Right, int Bottom)? FlyoutAnchor { get; init; }
    /// <summary>Request a window without a system frame.</summary>
    public bool Borderless { get; init; }
    internal nint OverlayOwner { get; init; }
    /// <summary>Optional native icon path on supported platforms.</summary>
    public string? Icon { get; init; }
    /// <summary>Override the WebView user agent when supported.</summary>
    public string? UserAgent { get; init; }
    /// <summary>
    /// Allow local inspection of this web window during development. Defaults to false.
    /// Press F12 on Windows or Linux, or use Safari's Develop menu on macOS 13.3 or later.
    /// </summary>
    public bool EnableDeveloperTools { get; init; }
    /// <summary>Choose how dismissal affects the document and its resources.</summary>
    public CloseBehavior OnClose { get; init; }
    /// <summary>Enable host events for a web window with no bound commands. Commands enable events automatically.</summary>
    public bool EnableEvents { get; init; }
    /// <summary>Additional exact HTTP paths at the same origin. Copied when the window opens.</summary>
    public IReadOnlyList<string> AdditionalPaths { get; init; } = [];
    /// <summary>Handle a suppressed HTTP(S) popup. Check the destination before handing it off.</summary>
    public Action<Uri>? ExternalLink { get; init; }

    // The record is shallowly immutable. The native host and the dispatcher must
    // use the same stable set of paths for the entire lifetime of a document.
    internal WindowOptions Snapshot()
    {
        if (ReferenceEquals(AdditionalPaths, Array.Empty<string>())) return this;
        return this with { AdditionalPaths = Array.AsReadOnly(AdditionalPaths.ToArray()) };
    }

    internal bool CanReuseFlyout(WindowOptions next) =>
        // Uri equality ignores the fragment and record equality compares lists by reference.
        Source.AbsoluteUri == next.Source.AbsoluteUri &&
        AdditionalPaths.SequenceEqual(next.AdditionalPaths, StringComparer.Ordinal) &&
        (this with { AdditionalPaths = next.AdditionalPaths }) == next;

    internal bool AllowsDocument(Uri target)
    {
        var page = Source;
        if (Panel != null || target is not { IsAbsoluteUri: true } || target.UserInfo.Length != 0) return false;
        if (page.IsFile) return target.IsFile && target == page;
        return target.Scheme == page.Scheme && target.Host == page.Host && target.Port == page.Port &&
            (target.AbsolutePath == page.AbsolutePath || AdditionalPaths.Contains(target.AbsolutePath));
    }

    /// <summary>Check bounds, lifetime and local navigation rules before allocating native resources.</summary>
    public void Validate()
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(Title);
        ArgumentNullException.ThrowIfNull(Source);
        ArgumentNullException.ThrowIfNull(AdditionalPaths);
        ArgumentOutOfRangeException.ThrowIfLessThan(MinWidth, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(MinHeight, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(Width, MinWidth);
        ArgumentOutOfRangeException.ThrowIfLessThan(Height, MinHeight);
        if (StartupTimeout <= TimeSpan.Zero || StartupTimeout > TimeSpan.FromDays(1))
            throw new ArgumentOutOfRangeException(nameof(StartupTimeout));
        if (FrontendTimeout <= TimeSpan.Zero || FrontendTimeout > TimeSpan.FromDays(1))
            throw new ArgumentOutOfRangeException(nameof(FrontendTimeout));
        if (!Enum.IsDefined(Storage)) throw new ArgumentOutOfRangeException(nameof(Storage));
        if (!Enum.IsDefined(OnClose)) throw new ArgumentOutOfRangeException(nameof(OnClose));
        if (OnClose == CloseBehavior.Adaptive && (Retention <= TimeSpan.Zero || Retention > TimeSpan.FromDays(1)))
            throw new ArgumentOutOfRangeException(nameof(Retention));
        if (FlyoutAnchor is { } anchor &&
            (Panel != null || Position != null || anchor.Left >= anchor.Right || anchor.Top >= anchor.Bottom))
            throw new ArgumentException("A web flyout needs nonempty icon bounds and no explicit position.", nameof(FlyoutAnchor));
        if (Panel != null)
        {
            if (EnableDeveloperTools) throw new ArgumentException("Panels have no WebView to inspect.", nameof(EnableDeveloperTools));
            if (EnableEvents) throw new ArgumentException("Panels have no document for events.", nameof(EnableEvents));
            if (FrontendTimeout != null) throw new ArgumentException("Panels have no frontend to mount.", nameof(FrontendTimeout));
            ArgumentNullException.ThrowIfNull(Panel.Invoke);
            ArgumentException.ThrowIfNullOrWhiteSpace(Panel.Button);
            ArgumentNullException.ThrowIfNull(Panel.Text);
            if (!Source.IsAbsoluteUri || Source.AbsoluteUri != "about:blank") throw new ArgumentException("Panels have no document.");
            return;
        }
        if (!Source.IsAbsoluteUri || Source.UserInfo.Length != 0 ||
            !(Source.IsFile && Source.Host.Length == 0 ||
              Source.Scheme == Uri.UriSchemeHttp && Source.Host == "127.0.0.1"))
            throw new ArgumentException("Use a local file or an IPv4 loopback HTTP URL.");
    }
}
