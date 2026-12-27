using System.Diagnostics;

namespace Frame;

/// <summary>One resident owner and at most one disposable renderer per window role.</summary>
public sealed partial class DesktopSession : IDisposable
{
    /// <summary>Exit code a renderer can return to request shutdown of the entire session.</summary>
    public const int QuitRequested = 42;
    /// <summary>Optional Windows or macOS primary-click content. Return a cached snapshot without blocking the tray thread.</summary>
    public Func<TrayFlyout?>? Flyout { get; set; }
    /// <summary>Ask the tray thread to refresh a visible flyout without opening a new one.</summary>
    public void RefreshFlyout() => tray?.RefreshFlyout();

    /// <summary>Optional private launch line factory for a compact view on primary tray activation.</summary>
    public Func<string>? CompactLaunch { get; set; }
    /// <summary>Keep compact views separate when they outlive a dismissal.</summary>
    public bool SeparateCompactWindow { get; set; }
    private int rendererExitMilliseconds = 8000;

    /// <summary>
    /// Shared grace period after signalling all children to exit. Allow enough time for their
    /// FrameApp.ShutdownTimeout and process teardown. Defaults to eight seconds.
    /// </summary>
    public TimeSpan RendererExitTimeout
    {
        get => TimeSpan.FromMilliseconds(rendererExitMilliseconds);
        set
        {
            if (value.TotalMilliseconds is < 1 or > int.MaxValue)
                throw new ArgumentOutOfRangeException(nameof(value));
            rendererExitMilliseconds = (int)Math.Ceiling(value.TotalMilliseconds);
        }
    }

    private Process? prepared;
    private readonly string id;
    private readonly Dictionary<string, Process> windows = [];
    private readonly Dictionary<Process, (Task<bool> Launch, Task? Focus)> writes = [];
    private SingleInstance? lease;
    private volatile FrameTray? tray;
    private Action? quit;
    private Action? openMain;
    private bool foregroundRequested, disposed, ready;
    private readonly Dictionary<string, Func<string>> deferred = [];

    internal DesktopSession(string id, bool background)
    {
        DesktopLog.Validate(id);
        this.id = id;
        foregroundRequested = !background;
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
            if (openMain == null) foregroundRequested = true;
            else openMain();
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
            if (!foregroundRequested || prepared != null) return false;
            prepared = StartRenderer();
            return true;
        }
    }

    private Process StartRenderer()
    {
        var info = Renderer();
        var channel = new QuitChannel(info, RendererRequestedQuit);
        try
        {
            var child = Process.Start(info) ?? throw new InvalidOperationException("Cannot start the renderer.");
            channels.Add(child, channel);
            return child;
        }
        catch { channel.Dispose(); throw; }
    }

    private Process? TakePreparedRenderer(string role)
    {
        if (role != "main" || prepared == null) return null;
        var child = prepared;
        prepared = null;
        if (!child.HasExited) return child;
        Close(child);
        return null;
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
            void OpenMain() => Open("main", launch);
            void Primary()
            {
                var compact = CompactLaunch;
                Open(SeparateCompactWindow && compact != null ? "compact" : "main", compact ?? launch);
            }
            List<TrayMenuItem> items = [new("Open " + title, OpenMain) { OnPrimaryClick = Primary, Flyout = Flyout }, .. commands ?? []];
            if (OperatingSystem.IsWindows() && windowsLauncher != null && File.Exists(windowsLauncher))
                items.Add(WindowsStartup.Toggle(id, windowsLauncher));
            items.Add(new("Quit " + title, RequestQuit));
            try
            {
                tray = FrameTray.Create(title, items, windowsIcon, notificationItem, linuxIcon, macLabel);
            }
            catch (PlatformNotSupportedException)
            {
                DesktopLog.Write(id, DesktopEvent.TrayUnavailable);
                if (!foregroundRequested) throw;
            }
            // Commit only after registration succeeds or a foreground launch can
            // proceed without a tray. A failed start must remain retryable.
            quit = stop;
            openMain = OpenMain;
            if (foregroundRequested) OpenMain();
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
        WatchPanel(TimeSpan.FromSeconds(10));
    }

    private int panelRevision, checkedPanelRevision;
    private bool WaitingForPanel => Volatile.Read(ref panelRevision) != checkedPanelRevision;

    internal void WatchPanel(TimeSpan grace)
    {
        if (tray is not { } panel) return;
        // GTK embedding and shell restarts can be transient. Only start a
        // timer on loss, and give each new interruption a full grace period.
        panel.LostVisibility = () => _ = CheckAsync(Interlocked.Increment(ref panelRevision));
        if (!panel.IsVisible) panel.LostVisibility();

        async Task CheckAsync(int expected)
        {
            await Task.Delay(grace).ConfigureAwait(false);
            lock (windows)
            {
                if (expected != Volatile.Read(ref panelRevision)) return;
                checkedPanelRevision = expected;
                if (disposed || quitAccepted || windows.Count != 0 || panel.IsVisible) return;
                DesktopLog.Write(id, DesktopEvent.TrayUnavailable);
                QuitIfEmpty();
            }
        }
    }

    /// <summary>Submit a public notification and return whether the tray accepted it.</summary>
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

    /// <summary>
    /// Open one renderer for <paramref name="role"/> or focus the existing one.
    /// The first request for each role is queued until <see cref="Ready"/>. Supply a fast
    /// factory returning a single private line of at most 2,048 characters without controls.
    /// </summary>
    public void Open(string role, Func<string> launch)
    {
        lock (windows)
        {
            if (disposed || quitAccepted) return;
            if (quit == null) throw new InvalidOperationException("Start the session first.");
            ArgumentException.ThrowIfNullOrWhiteSpace(role);
            ArgumentNullException.ThrowIfNull(launch);
            if (!ready) { deferred.TryAdd(role, launch); return; }
            if (windows.TryGetValue(role, out var existing))
            {
                if (!existing.HasExited)
                {
                    Focus(existing, launch);
                    return;
                }
                if (Finish(role, existing, launch)) return;
            }

            // Claim a prepared child before invoking application code so that a
            // failed launch factory cannot leave a renderer blocked on stdin.
            var child = TakePreparedRenderer(role);
            try
            {
                var line = launch();
                ObjectDisposedException.ThrowIf(disposed, this);
                if (line.Length > 2048 || line.Any(char.IsControl)) throw new InvalidDataException();
                child ??= StartRenderer();
                var input = child.StandardInput;
                windows.Add(role, child);
                // HasExited can raise Exited synchronously. Disposing the process
                // inside that getter resets it, making a dead child look live.
                var channel = channels.GetValueOrDefault(child);
                child.Exited += (_, _) => _ = Task.Run(async () =>
                {
                    if (channel != null) await channel.DrainAsync();
                    lock (windows) Finish(role, child);
                });
                child.EnableRaisingEvents = true;
                // A valid multibyte launch line can exceed the anonymous pipe's
                // capacity. Never wait for a reader while holding the session lock.
                writes.Add(child, (Task.Run(() => SendLaunch(role, child, input, line)), null));
            }
            catch (Exception)
            {
                if (child != null)
                {
                    if (windows.GetValueOrDefault(role) == child) windows.Remove(role);
                    Close(child);
                }
                if (disposed) return;
                DesktopLog.Write(id, DesktopEvent.RendererFailed);
                QuitIfEmpty();
            }
        }
    }

    private bool SendLaunch(string role, Process child, StreamWriter input, string line)
    {
        try
        {
            input.AutoFlush = true;
            input.WriteLine(line);
        }
        catch (Exception)
        {
            lock (windows)
            {
                if (windows.GetValueOrDefault(role) != child) return false;
                windows.Remove(role);
                writes.Remove(child); // The write ended. Do not wait for this task to close stdin.
                Close(child);
                DesktopLog.Write(id, DesktopEvent.RendererFailed);
                QuitIfEmpty();
            }
            return false;
        }
        DesktopLog.Write(id, DesktopEvent.RendererStarted);
        return true;
    }

    private void Focus(Process child, Func<string> activate)
    {
        var (launch, focus) = writes[child];
        if (focus is { IsCompleted: false }) return;
        if (channels.TryGetValue(child, out var channel) && !channel.Activation.Request(activate)) return;
        var input = child.StandardInput;
        writes[child] = (launch, Task.Run(async () =>
        {
            if (!await launch) return;
            try { input.WriteLine("focus"); }
            catch (Exception e) when (e is IOException or InvalidOperationException)
            {
                DesktopLog.Write(id, DesktopEvent.ActivationFailed);
            }
        }));
    }

    private bool Finish(string role, Process child, Func<string>? activate = null)
    {
        if (windows.GetValueOrDefault(role) != child) return false;
        windows.Remove(role);
        var code = child.ExitCode;
        var reopen = activate ?? channels.GetValueOrDefault(child)?.Activation.Reopen;
        Close(child);
        DesktopLog.Write(id, code is 0 or QuitRequested ? DesktopEvent.RendererClosed : DesktopEvent.RendererFailed);
        if (code == 0 && reopen != null && !quitAccepted)
        {
            // Removing this participant invalidates any uncommitted vote. A
            // replacement cannot inherit its consent or lose the activation.
            Open(role, reopen);
            return true;
        }
        return QuitAfterRendererExit(code);
    }

    /// <summary>
    /// Call once on the renderer dispatcher after reading the launch line. Exit and native quit
    /// request agreement from all renderers. Losing the owner still ends this process immediately.
    /// </summary>
    public static void WatchOwner(FrameApp app, FrameWindow main)
    {
        app.VerifyAccess();
#if !FRAME_PROBE
        // Older owners use the process exit code to recognize Command-Q.
        if (app.Provider is NativeBackend native) native.QuitExitCode = QuitRequested;
#endif
        var focused = QuitChannel.Attach(app, main);
        _ = Task.Run(() => ReadOwner(app, main, focused));
    }

    private static void ReadOwner(FrameApp app, FrameWindow main, Action? focused)
    {
        try
        {
            while (Console.ReadLine() == "focus")
                if (!app.PostRequired(() =>
                {
                    if (main.IsClosed) return;
                    // Focus can pump a nested close. Acknowledge dispatch first.
                    focused?.Invoke();
                    main.Focus();
                })) return;
        }
        catch (IOException) { }
        app.PostRequired(app.Stop);
    }

    private void SignalExit(Process child)
    {
        channels.Remove(child, out var channel);
        channel?.Dispose();
        writes.Remove(child, out var pending);
        _ = CloseInputAsync(child.StandardInput, pending.Focus ?? pending.Launch);
    }

    private static async Task CloseInputAsync(StreamWriter input, Task? pending)
    {
        // StreamWriter.Close flushes synchronously. Let the exit timer run even
        // when the child stopped reading during launch or a later focus request.
        try { if (pending != null) await pending.ConfigureAwait(false); }
        catch (Exception error) { LifetimeErrors.Report("FRAME renderer write failed ({0}).", error); }
        try { input.Close(); }
        catch (Exception error) when (error is IOException or InvalidOperationException) { }
    }

    private static void WaitForChild(Process child, int milliseconds)
    {
        try
        {
            if (!child.WaitForExit(milliseconds)) { child.Kill(); child.WaitForExit(3000); }
        }
        catch (InvalidOperationException) { }
        finally { child.Dispose(); }
    }

    private void Close(Process child)
    {
        SignalExit(child);
        WaitForChild(child, rendererExitMilliseconds);
    }

    /// <summary>Force shutdown without consulting renderers. For user-initiated quit call RequestQuitAsync first.</summary>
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
        var errors = new LifetimeErrors();
        if (tray != null) errors.Attempt(tray.Dispose);
        // Let all renderers drain concurrently, including retained tools. A stalled
        // renderer cannot multiply the grace period by the number of windows.
        foreach (var child in remaining) errors.Attempt(() => SignalExit(child));
        var deadline = Environment.TickCount64 + rendererExitMilliseconds;
        foreach (var child in remaining)
            errors.Attempt(() => WaitForChild(child, (int)Math.Max(0, deadline - Environment.TickCount64)));
        if (lease != null)
        {
            errors.Attempt(lease.Dispose);
            DesktopLog.Write(id, DesktopEvent.Stopped);
        }
        errors.ThrowIfAny();
    }
}
