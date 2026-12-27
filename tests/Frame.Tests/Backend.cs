namespace Frame.Tests;

internal sealed class Backend : IDesktopBackend
{
    public Features Features { get; set; } = Features.Windows | Features.MultipleWindows | Features.DocumentMessages;
    public List<Native> Windows { get; } = [];
    public int Stops;
    public bool Running;
    public Exception? ShowFailure;
    public bool CloseOnShow;
    public Action<Action>? Dispatch;
    public Action<Native, string>? OnPresentation;
    public event Func<bool>? QuitRequested;
    public void UserQuit() { if (QuitRequested?.Invoke() != false) Stop(); }
    public int Run(Action started, bool background)
    {
        Running = true;
        try { started(); return 0; }
        finally { Running = false; }
    }
    public void Stop() => Stops++;
    public bool Post(Action action)
    {
        if (Running)
        {
            if (Dispatch == null) action();
            else Dispatch(action);
        }
        return Running;
    }
    public INativeWindow Create(WindowOptions options)
    {
        options.Validate();
        var window = new Native { Panel = options.Panel, ShowFailure = ShowFailure, CloseOnShow = CloseOnShow };
        window.OnPresentation = OnPresentation;
        Windows.Add(window);
        return window;
    }
}

internal sealed class Native : INativeWindow
{
    public event Func<Uri, bool>? Navigating;
    public event Action<Uri>? NavigationCancelled;
    public event Action<Uri>? Loading;
    public event Action<Uri>? Loaded;
    public event Action<Uri>? Popup;
    public event Action<Uri, string>? Message;
    public event Action? Closed;
    public event Action<WindowFailure>? Failed;
    public void Fail(WindowFailure failure) => Failed?.Invoke(failure);
    public List<string> Sent { get; } = [];
    public event Func<bool>? CloseRequested;
    public StatusPanel? Panel;
    public Action<Native, string>? OnPresentation;
    public bool Visible, Focused, Suspended, CloseOnShow;
    public Exception? ShowFailure;
    public void Suspend() => Suspended = true;
    public void Resume() => Suspended = false;
    public void UserClose() { if (CloseRequested?.Invoke() != false) Close(); }
    public string? Choose(Picker type) => OnChoose?.Invoke(type);
    public Func<Picker, string?>? OnChoose;
    public Func<string?, string?>? OnSaveFile;
    public string? ChooseSaveFile(string? suggestedName) => OnSaveFile?.Invoke(suggestedName);
    public bool Navigate(Uri uri) => Navigating?.Invoke(uri) == true;
    public void CancelNavigation(Uri surviving) => NavigationCancelled?.Invoke(surviving);
    public void Commit(Uri uri) => Loading?.Invoke(uri);
    public void Finish(Uri uri) => Loaded?.Invoke(uri);
    public void Load(Uri uri) { Commit(uri); Finish(uri); }
    public void Open(Uri uri) => Popup?.Invoke(uri);
    public void Receive(Uri uri, string text) => Message?.Invoke(uri, text);
    public void Show()
    {
        if (CloseOnShow) Close();
        if (ShowFailure != null) throw ShowFailure;
        if (CloseOnShow) return;
        Visible = true;
        OnPresentation?.Invoke(this, "show");
    }
    public void Hide() => Visible = false;
    public void Minimize() => Hide();
    public void Focus() => Focused = Visible = true;
    public void Resize(int width, int height) => OnPresentation?.Invoke(this, $"size {width}x{height}");
    public void SetZoom(int percent) => OnPresentation?.Invoke(this, $"zoom {percent}");
    public void FullScreen(bool enabled) => OnPresentation?.Invoke(this, $"full {enabled}");
    public void Close() { Hide(); Closed?.Invoke(); }
    public void Send(string message) => Sent.Add(message);
}

public class ContractTests
{
    [Fact]
    public void UnsupportedFeaturesFailExplicitly()
    {
        IDesktopBackend backend = new Backend();
        backend.Require(Features.Windows);
        Assert.Throws<NotSupportedException>(() => backend.Require(Features.Dialogs));
        Assert.Throws<NotSupportedException>(() => backend.Notify("Alert", "Message"));
        var window = backend.Create(new("Demo", new("http://127.0.0.1:5000")));
        Assert.Null(window.Choose(Picker.Folder));
    }

    [Theory]
    [InlineData("https://example.org")]
    [InlineData("http://name@127.0.0.1")]
    [InlineData("file://remote/index.html")]
    [InlineData("javascript:alert(1)")]
    public void LocalDocumentsOnly(string source) =>
        Assert.Throws<ArgumentException>(() => new WindowOptions("Demo", new(source)).Validate());
}
