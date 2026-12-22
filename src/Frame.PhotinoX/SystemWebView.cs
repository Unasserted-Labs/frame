using Photino.NET;

namespace Frame;

public sealed class SystemWebView(string name, bool notifications = false) : IDesktopBackend
{
    private readonly PhotinoApplication app = PhotinoApplication.Current;

    private Exception? attachFailure;

    public Features Features => Features.Windows | Features.MultipleWindows | Features.DocumentMessages |
        Features.Dialogs | (notifications ? Features.Notifications : Features.None);

    public string RuntimeInfo()
    {
        if (OperatingSystem.IsWindows() && !PhotinoApplication.IsWebView2RuntimeAvailable())
            throw new PlatformNotSupportedException("Install the Microsoft Edge WebView2 Runtime.");
        try { return app.GetRuntimeInfo().ToString()!; }
        catch (DllNotFoundException error)
        {
            throw new PlatformNotSupportedException("Check native RID assets and GTK 3, WebKitGTK 4.1 and libnotify on Linux.", error);
        }
    }

    public int Run(Action started, bool background)
    {
        RuntimeInfo();
        app.Name = name;
        app.NotificationsEnabled = notifications;
        app.ShutdownMode = background ? PhotinoShutdownMode.OnExplicitShutdown : PhotinoShutdownMode.OnLastWindowClose;
        void Start(object? sender, EventArgs args) => started();
        app.Startup += Start;
        try
        {
            var result = app.Run();
            if (attachFailure != null) throw attachFailure;
            return result;
        }
        finally { app.Startup -= Start; }
    }

    public void Notify(string title, string message)
    {
        this.Require(Features.Notifications);
        if (app.ShowNotification(title, message) <= 0) throw new InvalidOperationException("Notification was rejected.");
    }

    public bool Post(Action action) => app.Dispatcher.BeginInvoke(action);
    public void Stop() => app.Shutdown(force: true);
    public INativeWindow Create(WindowOptions options) => new Window(options, name, AttachFailed);

    private void AttachFailed(Exception failure)
    {
        // A native callback may catch and trace handler exceptions. Leave the
        // callback first, then unwind the owning loop and its hosted services.
        if (Interlocked.CompareExchange(ref attachFailure, failure, null) == null && !Post(Stop))
            Stop();
    }

    private sealed class Window : INativeWindow
    {
        private readonly PhotinoWindow view;
        private bool closing;
        public event Func<Uri, bool>? Navigating;
        public event Action<Uri>? Loading;
        public event Action<Uri>? Loaded;
        public event Action<Uri>? Popup;
        public event Action<Uri, string>? Message;
        public event Action? Closed;

        internal Window(WindowOptions options, string name, Action<Exception> failed)
        {
            options.Validate();
            view = new PhotinoWindow().SetLogVerbosity(0)
                .SetChromeless(options.Borderless)
                .SetUseOsDefaultSize(false).SetSize(options.Width, options.Height)
                .SetMinSize(options.MinWidth, options.MinHeight).SetTitle(options.Title)
                .SetGrantBrowserPermissions(false).SetFileSystemAccessEnabled(false)
                .SetJavascriptClipboardAccessEnabled(false).SetWebSecurityEnabled(true)
                .SetMediaStreamEnabled(false).SetMediaAutoplayEnabled(false)
                .SetContextMenuEnabled(false).SetDevToolsEnabled(false)
                .SetBrowserAcceleratorKeysEnabled(false).SetGeneralAutofillEnabled(false)
                .SetPasswordAutosaveEnabled(false).SetIgnoreCertificateErrorsEnabled(false);
            if (OperatingSystem.IsLinux())
                view.SetBrowserControlInitParameters("""
                    {"allow-universal-access-from-file-urls":false,"allow-top-navigation-to-data-urls":false,
                     "javascript-can-open-windows-automatically":false,"enable-webrtc":false}
                    """);
            if (OperatingSystem.IsWindows())
                view.SetUserDataFolder(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    name, "WebView2"));
            reposition = options.Position != null;
            if (options.Position is { } p)
                view.SetUseOsDefaultLocation(false).SetLocation(new(p.X, p.Y));
            else view.Center();
            if (options.Icon is { } icon) view.SetIconFile(icon);
            if (options.UserAgent is { } agent) view.SetUserAgent(agent);
            // The upstream binding allows navigation when a managed callback throws.
            // Contain exceptions here so an application policy failure always denies it.
            view.NavigationStarting += (_, e) =>
            {
                e.Cancel = true;
                try { e.Cancel = Navigating?.Invoke(e.Uri) != true; }
                catch (Exception) { e.Cancel = true; }
            };
            view.NewWindowRequested += (_, e) => Popup?.Invoke(e.Uri);
            view.ContentLoading += (_, e) => Loading?.Invoke(e.Uri);
            view.ContentLoaded += (_, e) => Loaded?.Invoke(e.Uri);
            view.WebMessageReceived += (_, e) => Message?.Invoke(e.Uri, e.Message);
            view.WebViewAttachFailed += (_, e) => failed(new InvalidOperationException($"WebView attach failed ({e.ErrorCode})."));
            view.Closing += (_, e) =>
            {
                if (!closing && options.OnClose == CloseBehavior.Hide)
                {
                    e.Cancel = true;
                    view.Hide();
                }
            };
            view.Closed += (_, _) => Closed?.Invoke();
            view.Load(options.Source);
        }

        public void Show() => view.Show();
        public void Hide() => view.Hide();
        public void Minimize() => view.Minimize();
        public void Focus() => view.BringToFront();
        private readonly bool reposition;
        public void Resize(int width, int height)
        {
            view.SetSize(width, height);
            if (reposition) view.Center();
        }
        public void Close() { closing = true; view.Close(); }
        public void Send(string message) => view.SendWebMessage(message);
        public void SetZoom(int percent) => view.SetZoom(percent);
        public void FullScreen(bool enabled) => view.SetFullScreen(enabled);
        public string? Choose(Picker type) => type switch
        {
            Picker.Folder => view.ShowOpenFolder().FirstOrDefault(),
            Picker.File => view.ShowOpenFile().FirstOrDefault(),
            _ => throw new ArgumentOutOfRangeException(nameof(type))
        };
    }
}
