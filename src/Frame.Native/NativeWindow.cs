using System.Runtime.InteropServices;

namespace Frame;

internal sealed class NativeWindow(NativeBackend backend, ulong id, WindowOptions options) : INativeWindow
{
    private bool opened, closed, failed;
    private long generation;
    public event Func<Uri, bool>? Navigating;
    public event Action<Uri>? NavigationCancelled;
    public event Action<Uri>? Loading;
    public event Action<Uri>? Loaded;
    public event Action<Uri>? Popup;
    public event Action<Uri, string>? Message;
    public event Action? Closed;
    public event Action<WindowFailure>? Failed;
    public event Func<bool>? CloseRequested;

    internal void Attach()
    {
        if (options.Panel is { } panel)
        {
            if (Host.Panel(id, options.Title, panel.Text, panel.Button) == 0)
                throw new InvalidOperationException("Could not show the native status panel.");
            return;
        }
        var pos = options.Position.GetValueOrDefault();
        HostOptions args = new()
        {
            Ephemeral = options.Storage == WebStorage.Ephemeral ? 1 : 0,
            Width = options.Width, Height = options.Height, MinWidth = options.MinWidth,
            MinHeight = options.MinHeight, X = pos.X, Y = pos.Y,
            Positioned = options.Position.HasValue ? 1 : 0, Borderless = options.Borderless ? 1 : 0
        };
        if (options.FlyoutAnchor is { } anchor)
        {
            args.Flyout = args.Borderless = args.Positioned = 1;
            (args.X, args.Y, args.AnchorRight, args.AnchorBottom) = anchor;
        }
        try
        {
            args.Title = Marshal.StringToCoTaskMemUTF8(options.Title);
            args.Source = Marshal.StringToCoTaskMemUTF8(options.Source.AbsoluteUri);
            args.Icon = Marshal.StringToCoTaskMemUTF8(options.Icon);
            args.UserAgent = Marshal.StringToCoTaskMemUTF8(options.UserAgent);
            var result = options.OverlayOwner != 0 ? Host.OpenOverlay(id, in args, options.OverlayOwner)
                : options.EnableDeveloperTools ? Host.OpenInspectable(id, in args) : Host.Open(id, in args);
            if (result == 0)
                throw new InvalidOperationException("Could not attach the system WebView.");
        }
        finally
        {
            Marshal.FreeCoTaskMem(args.Title);
            Marshal.FreeCoTaskMem(args.Source);
            Marshal.FreeCoTaskMem(args.Icon);
            Marshal.FreeCoTaskMem(args.UserAgent);
        }
    }

    internal void Destroyed()
    {
        closed = true;
        generation++;
        Closed?.Invoke();
    }

    internal int OnEvent(HostEvent kind, string? source, string? data)
    {
        if (closed) return 0;
        if (kind == HostEvent.CloseRequest) return CloseRequested?.Invoke() == false ? 0 : 1;
        if (kind == HostEvent.PanelAction && options.Panel is { } panel)
            return backend.PostRequired(() => { if (!closed) panel.Invoke(); }) ? 1 : 0;
        if (kind is HostEvent.Hidden or HostEvent.Shown) return 1;
        if (failed) return 0;
        if (kind is HostEvent.LoadFailed or HostEvent.RendererExited or HostEvent.Failed)
        {
            return Fail(DescribeFailure(kind, data));
        }
        if (options.Panel != null || !Uri.TryCreate(source, UriKind.Absolute, out var uri)) return 0;
        switch (kind)
        {
            case HostEvent.CheckDocument:
                return options.AllowsDocument(uri) ? 1 : 0;
            case HostEvent.Navigating:
                // A veto leaves the current page and its queued messages intact.
                // A nested transition during policy evaluation supersedes this one.
                var before = generation;
                try { if (Navigating?.Invoke(uri) != true || before != generation) return 0; }
                catch (Exception) { return 0; }
                generation++;
                return 1;
            case HostEvent.NavigationCancelled:
                // Drop any messages queued while the page was losing authority.
                generation++;
                NavigationCancelled?.Invoke(uri);
                break;
            case HostEvent.Loading:
                generation++;
                Loading?.Invoke(uri);
                break;
            case HostEvent.Loaded:
                Loaded?.Invoke(uri);
                break;
            case HostEvent.Popup:
                Popup?.Invoke(uri);
                break;
            case HostEvent.Message when data is { Length: > 0 and <= BridgeProtocol.MaxMessageLength }:
                // A command may show a modal picker. Leave WebView's callback first.
                var expected = generation;
                return backend.PostRequired(() =>
                {
                    if (!closed && generation == expected) Message?.Invoke(uri, data);
                }) ? 1 : 0;
            default: return 0;
        }
        return 1;
    }

    internal static WindowFailure DescribeFailure(HostEvent kind, string? detail) => kind switch
    {
        HostEvent.LoadFailed => new(WindowFailureKind.Navigation,
            int.TryParse(detail, out var status) && status is >= 400 and <= 599 ? status : null),
        HostEvent.RendererExited => new(WindowFailureKind.RendererExited)
        {
            TerminationReason = detail switch
            {
                "crashed" => RendererTerminationReason.Crashed,
                "out-of-memory" => RendererTerminationReason.OutOfMemory,
                "terminated" => RendererTerminationReason.Terminated,
                "launch-failed" => RendererTerminationReason.LaunchFailed,
                _ => null
            }
        },
        HostEvent.Failed when detail == "webview2-missing" => new(WindowFailureKind.RuntimeMissing),
        HostEvent.Failed when detail == "webview2-incompatible" => new(WindowFailureKind.RuntimeIncompatible),
        _ => new(WindowFailureKind.WebView)
    };

    private int Fail(WindowFailure failure)
    {
        // Revoke queued messages immediately. Do not tear down a native control from its callback.
        failed = true;
        ++generation;
        return backend.PostRequired(() => { if (!closed) Failed?.Invoke(failure); }) ? 1 : 0;
    }

    private void Execute(Command command, int a = 0, int b = 0, string? data = null)
    {
        ObjectDisposedException.ThrowIf(closed, this);
        if (Host.Execute(id, command, a, b, data) == 0)
            throw new InvalidOperationException($"Platform could not perform {command}.");
    }

    public void Show()
    {
        if (opened) Execute(Command.Show);
        else { opened = true; backend.Open(id, this); }
    }

    public void Hide() => Execute(Command.Hide);
    public void Minimize() => Execute(Command.Minimize);
    public void Focus() => Execute(Command.Focus);
    public void Resize(int width, int height) => Execute(Command.Resize, width, height);
    public void Close() => Execute(Command.Close);
    public void Send(string message)
    {
        // A renderer can disappear between dispatching an async reply and receiving ProcessFailed.
        if (!closed && !failed && Host.Execute(id, Command.Send, 0, 0, message) == 0)
            Fail(new(WindowFailureKind.WebView));
    }
    public void SetZoom(int percent) => Execute(Command.Zoom, percent);
    public void FullScreen(bool enabled) => Execute(Command.FullScreen, enabled ? 1 : 0);
    public void Suspend() => Host.Execute(id, Command.Suspend, 0, 0, null);
    public void Resume() => Host.Execute(id, Command.Resume, 0, 0, null);

    public string? Choose(Picker type) =>
        !backend.PreparePicker() ? null : ReadPath(Host.Choose(id, type switch
        {
            Picker.Folder => 1, Picker.File => 0, _ => throw new ArgumentOutOfRangeException(nameof(type))
        }));

    public string? ChooseSaveFile(string? suggestedName) =>
        !backend.PreparePicker() ? null : ReadPath(Host.ChooseSaveFile(id, suggestedName));

    private static string? ReadPath(nint result)
    {
        if (result == 0) return null;
        try { return Marshal.PtrToStringUTF8(result); }
        finally { Host.Free(result); }
    }
}
