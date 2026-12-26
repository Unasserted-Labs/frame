using System.Diagnostics;

namespace Frame;

/// <summary>One resident owner and at most one disposable renderer per window role.</summary>
public sealed class DesktopSession : IDisposable
{
    public const int QuitRequested = 42;
    /// <summary>Optional Windows primary-click content. Return a cached snapshot without blocking the tray thread.</summary>
    public Func<TrayFlyout?>? Flyout { get; set; }
    public void RefreshFlyout() => tray?.RefreshFlyout();

    public Func<string>? CompactLaunch { get; set; }
    /// <summary>Keep compact views separate when they outlive a dismissal.</summary>
    public bool SeparateCompactWindow { get; set; }
    private Process? prepared;
    private readonly string id;
    private readonly Dictionary<string, Process> windows = [];
    private readonly HashSet<Process> focusing = [];
    private SingleInstance? lease;
    private volatile FrameTray? tray;
    private Action? quit;
    private Action? open;
    private bool pending, disposed, ready;
    private readonly Dictionary<string, Func<string>> deferred = [];

    private DesktopSession(string id, bool background)
    {
        DesktopLog.Validate(id);
        this.id = id;
        pending = !background;
    }

    /// <summary>Acquire before touching application state. A secondary launch returns null.</summary>
    public static DesktopSession? Acquire(string id, bool background)
    {
        var owner = new DesktopSession(id, background);
        owner.lease = background ? SingleInstance.AcquireQuietly(id, owner.Activate)
                                 : SingleInstance.Acquire(id, owner.Activate);
        if (owner.lease == null) return null;
        DesktopLog.Write(id, DesktopEvent.Started);
        return owner;
    }

    private void Activate()
    {
        lock (windows)
        {
            if (disposed) return;
            if (open == null) pending = true;
            else open();
        }
    }

    /// <summary>
    /// Start loading the foreground renderer process during owner startup.
    /// The child must wait on private stdin before navigating. A background
    /// session with no foreground request never starts a renderer here.
    /// </summary>
    public bool PrepareMain()
    {
        lock (windows)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            if (quit != null) throw new InvalidOperationException("Prepare before Start.");
            if (!pending || prepared != null) return false;
            prepared = Process.Start(Renderer()) ?? throw new InvalidOperationException("Cannot prepare the renderer.");
            return true;
        }
    }

    private Process StartRenderer(string role)
    {
        if (role == "main" && prepared != null)
        {
            var child = prepared;
            prepared = null;
            if (!child.HasExited) return child;
            child.Dispose();
        }
        return Process.Start(Renderer()) ?? throw new InvalidOperationException();
    }

    /// <summary>Call once when the application is ready. Stop requests must be nonblocking.</summary>
    public void Start(string title, Func<string> launch, Action stop, TrayMenuItem[]? commands = null,
        byte[]? windowsIcon = null, string linuxIcon = "application-x-executable", string? macLabel = null,
        int notificationItem = 0, string? windowsLauncher = null)
    {
        StartTray(title, launch, stop, commands, windowsIcon, linuxIcon, macLabel, notificationItem, windowsLauncher);
        Ready();
    }

    /// <summary>
    /// Register the tray while the owner initializes. Commands can call Open immediately.
    /// Renderer requests coalesce by role and no launch line is issued before Ready.
    /// </summary>
    public void StartTray(string title, Func<string> launch, Action stop, TrayMenuItem[]? commands = null,
        byte[]? windowsIcon = null, string linuxIcon = "application-x-executable", string? macLabel = null,
        int notificationItem = 0, string? windowsLauncher = null)
    {
        ArgumentNullException.ThrowIfNull(launch);
        ArgumentNullException.ThrowIfNull(stop);
        lock (windows)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            if (quit != null) throw new InvalidOperationException("Session already started.");
            quit = stop;
            open = () => Open("main", launch);
            void Primary()
            {
                var compact = CompactLaunch;
                Open(SeparateCompactWindow && compact != null ? "compact" : "main", compact ?? launch);
            }
            List<TrayMenuItem> items = [new("Open " + title, open) { OnPrimaryClick = Primary, Flyout = Flyout }, .. commands ?? []];
            if (OperatingSystem.IsWindows() && windowsLauncher != null && File.Exists(windowsLauncher))
                items.Add(WindowsStartup.Toggle(id, windowsLauncher));
            items.Add(new("Quit " + title, stop));
            try
            {
                tray = FrameTray.Create(title, items, windowsIcon, notificationItem, linuxIcon, macLabel);
            }
            catch (PlatformNotSupportedException)
            {
                DesktopLog.Write(id, DesktopEvent.TrayUnavailable);
                if (!pending) throw;
            }
            if (pending) open();
        }
    }

    /// <summary>Allow window requests once the local owner is ready to serve them.</summary>
    public void Ready()
    {
        lock (windows)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            if (quit == null) throw new InvalidOperationException("Start the tray first.");
            if (ready) return;
            ready = true;
            foreach (var (role, launch) in deferred) Open(role, launch);
            deferred.Clear();
        }
        RefreshFlyout();
        // GTK reports embedding asynchronously. Never leave a silent host without a way back.
        if (OperatingSystem.IsLinux() && tray != null && !pending)
            _ = CheckPanelAsync();
    }

    private async Task CheckPanelAsync()
    {
        await Task.Delay(TimeSpan.FromSeconds(10));
        lock (windows)
        {
            if (disposed || windows.Count != 0 || tray?.IsVisible == true) return;
            DesktopLog.Write(id, DesktopEvent.TrayUnavailable);
            quit?.Invoke();
        }
    }

    public bool TryNotify(string message) => tray?.TryNotify(message) == true;

    internal static ProcessStartInfo Renderer()
    {
        var info = new ProcessStartInfo(Environment.ProcessPath!)
        {
            UseShellExecute = false, RedirectStandardInput = true, CreateNoWindow = true
        };
        if (Path.GetFileNameWithoutExtension(info.FileName).Equals("dotnet", StringComparison.OrdinalIgnoreCase))
            info.ArgumentList.Add(Path.GetFullPath(Environment.GetCommandLineArgs()[0]));
        info.ArgumentList.Add("--window");
        return info;
    }

    /// <summary>Issue a fresh private launch line only when creating a renderer.</summary>
    public void Open(string role, Func<string> launch)
    {
        lock (windows)
        {
            if (disposed) return;
            if (quit == null) throw new InvalidOperationException("Start the session first.");
            if (!ready) { deferred.TryAdd(role, launch); return; }
            if (windows.TryGetValue(role, out var existing))
            {
                if (!existing.HasExited)
                {
                    if (focusing.Add(existing)) _ = Task.Run(() => Focus(existing));
                    return;
                }
                if (Finish(role, existing)) return;
            }

            Process? child = null;
            try
            {
                var line = launch();
                if (line.Length > 2048 || line.Any(char.IsControl)) throw new InvalidDataException();
                child = StartRenderer(role);
                child.StandardInput.AutoFlush = true;
                child.StandardInput.WriteLine(line);
                windows.Add(role, child);
                DesktopLog.Write(id, DesktopEvent.RendererStarted);
                child.Exited += (_, _) => { lock (windows) Finish(role, child); };
                child.EnableRaisingEvents = true;
            }
            catch (Exception)
            {
                windows.Remove(role);
                if (child != null) Close(child);
                DesktopLog.Write(id, DesktopEvent.RendererFailed);
                if (windows.Count == 0 && tray?.IsVisible != true) quit();
            }
        }
    }

    private void Focus(Process child)
    {
        try { child.StandardInput.WriteLine("focus"); }
        catch (Exception e) when (e is IOException or InvalidOperationException)
        {
            DesktopLog.Write(id, DesktopEvent.ActivationFailed);
        }
        finally { lock (windows) focusing.Remove(child); }
    }

    private bool Finish(string role, Process child)
    {
        if (windows.GetValueOrDefault(role) != child) return false;
        windows.Remove(role);
        var code = child.ExitCode;
        Close(child);
        DesktopLog.Write(id, code is 0 or QuitRequested ? DesktopEvent.RendererClosed : DesktopEvent.RendererFailed);
        if (code != QuitRequested && (windows.Count != 0 || tray?.IsVisible == true)) return false;
        quit!();
        return true;
    }

    /// <summary>After the initial launch line, only focus is valid. EOF ends the renderer.</summary>
    public static void WatchOwner(FrameApp app, FrameWindow main) => _ = Task.Run(() =>
    {
        try
        {
            while (Console.ReadLine() == "focus")
                if (!app.Post(() => { if (!main.IsClosed) main.Focus(); })) return;
        }
        catch (IOException) { }
        app.Post(app.Exit);
    });

    private static void Close(Process child)
    {
        try
        {
            try { child.StandardInput.Close(); }
            catch (IOException) { }
            if (!child.WaitForExit(3000)) { child.Kill(); child.WaitForExit(3000); }
        }
        catch (InvalidOperationException) { }
        finally { child.Dispose(); }
    }

    public void Dispose()
    {
        Process[] remaining;
        lock (windows)
        {
            if (disposed) return;
            disposed = true;
            remaining = prepared == null ? [.. windows.Values] : [.. windows.Values, prepared];
            prepared = null;
            windows.Clear();
            deferred.Clear();
        }
        tray?.Dispose();
        foreach (var child in remaining) Close(child);
        lease?.Dispose();
        DesktopLog.Write(id, DesktopEvent.Stopped);
    }
}
