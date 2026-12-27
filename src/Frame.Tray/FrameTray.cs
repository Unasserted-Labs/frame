using System.ComponentModel;
using System.Diagnostics;

namespace Frame;

/// <summary>One public menu label and a synchronous command. Post any UI work to its dispatcher.</summary>
public sealed record TrayMenuItem(string Label, Action Invoke)
{
    /// <summary>Optional first-item activation override when no flyout handles the gesture.</summary>
    public Action? OnPrimaryClick { get; init; }
    /// <summary>Read the current check state before showing a Windows or macOS context menu.</summary>
    public Func<bool>? IsChecked { get; init; }

    /// <summary>
    /// On the first item, supply a native Windows or macOS flyout from cached state.
    /// Called on the tray thread. Return null to use the usual primary click.
    /// </summary>
    public Func<TrayFlyout?>? Flyout { get; init; }

    /// <summary>
    /// On the first item, handle Windows or macOS primary activation with a custom popup.
    /// Applies when Flyout is unset. Post UI work to the renderer thread.
    /// </summary>
    public Action<TrayAnchor>? OnFlyoutClick { get; init; }
}

/// <summary>Icon bounds in top-left screen coordinates, in Windows pixels or macOS points.</summary>
public readonly record struct TrayAnchor(int Left, int Top, int Right, int Bottom)
{
    /// <summary>Pass these coordinates directly to WindowOptions.FlyoutAnchor for web content.</summary>
    public (int Left, int Top, int Right, int Bottom) Bounds => (Left, Top, Right, Bottom);
}

/// <summary>
/// A Windows or macOS status flyout with one to three buttons. Each button uses only Label and Invoke.
/// Keep text short and suitable for public display. The tray copies the actions when shown.
/// </summary>
public sealed record TrayFlyout(string Heading, string Detail, params TrayMenuItem[] Actions)
{
    internal TrayFlyout Snapshot()
    {
        FrameTray.CheckLabel(Heading);
        ArgumentNullException.ThrowIfNull(Detail);
        if (Detail.Length > 255 || Detail.Any(char.IsControl))
            throw new ArgumentException("Use a single-line detail of at most 255 characters.", nameof(Detail));
        ArgumentNullException.ThrowIfNull(Actions);
        if (Actions.Length is < 1 or > 3)
            throw new ArgumentException("A flyout needs one to three actions.", nameof(Actions));
        var copy = Actions.ToArray();
        foreach (var button in copy) FrameTray.CheckItem(button);
        return this with { Actions = copy };
    }
}

/// <summary>
/// A menu for a background process. Keep callbacks short and post window work to its UI thread.
/// On Linux this owns the GTK main loop. Run GTK WebViews in a separate process.
/// </summary>
public abstract class FrameTray : IDisposable
{
    private protected FrameTray(string title, TrayMenuItem[] items)
    {
        Title = title;
        Items = items;
    }

    private protected readonly string Title;
    private protected readonly TrayMenuItem[] Items;
    private int disposed;
    private protected bool Disposed => Volatile.Read(ref disposed) != 0;
    private volatile bool visible;
    internal volatile Action? LostVisibility;
    private protected bool Visible
    {
        get => visible;
        set
        {
            bool lost = visible && !value;
            visible = value;
            if (lost && !Disposed) LostVisibility?.Invoke();
        }
    }

    /// <summary>
    /// The first action is the default click. The Windows notification click can select another item.
    /// Title, labels and notification text are public OS UI. Never include secrets.
    /// </summary>
    public static FrameTray Create(string title, IReadOnlyList<TrayMenuItem> items,
        byte[]? windowsIcon = null, int notificationItem = 0,
        string linuxIcon = "application-x-executable", string? macLabel = null)
    {
        ArgumentNullException.ThrowIfNull(items);
        var menu = items.ToArray();
        ArgumentOutOfRangeException.ThrowIfNegative(notificationItem);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(notificationItem, menu.Length);
        CheckLabel(title);
        CheckLabel(linuxIcon);
        if (macLabel != null) CheckLabel(macLabel);
        foreach (var item in menu) CheckItem(item);

        FrameTray tray = OperatingSystem.IsWindows() && Environment.Is64BitProcess
            ? new WindowsTray(title, menu, windowsIcon, notificationItem)
            : OperatingSystem.IsLinux() ? new LinuxTray(title, menu, linuxIcon)
            : OperatingSystem.IsMacOS() ? new MacTray(title, menu, macLabel ?? title)
            : throw new PlatformNotSupportedException("Requires 64-bit Windows, Linux with GTK 3 or macOS.");
        return StartTray(tray);
    }

    internal static FrameTray StartTray(FrameTray tray)
    {
        try { tray.Start(); return tray; }
        catch (Exception ex)
        {
            tray.Dispose();
            if (ex is PlatformNotSupportedException) throw;
            throw new PlatformNotSupportedException("Cannot start the native tray in this session.", ex);
        }
    }

    internal static void CheckItem(TrayMenuItem item)
    {
        ArgumentNullException.ThrowIfNull(item);
        ArgumentNullException.ThrowIfNull(item.Invoke);
        CheckLabel(item.Label);
    }

    internal static void CheckLabel(string label)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(label);
        if (label.Length > 127 || label.Any(char.IsControl))
            throw new ArgumentException("Use a single-line label of at most 127 characters.");
    }

    private protected void Invoke(int index, bool primary = false)
    {
        if (Disposed || (uint)index >= Items.Length) return;
        // Exceptions may not cross native callback boundaries.
        try { if (primary && Items[index].OnPrimaryClick is { } click) click(); else Items[index].Invoke(); }
        catch (Exception ex) { ReportFailure("Tray command failed", ex); }
    }

    private protected bool Checked(TrayMenuItem item)
    {
        try { return !Disposed && item.IsChecked?.Invoke() == true; }
        catch (Exception ex) { ReportFailure("Tray check state failed", ex); return false; }
    }

    private protected static void ReportFailure(string message, Exception? error = null)
    {
        // Application-installed trace listeners must not unwind a native callback.
        try
        {
            if (error == null) Trace.TraceError("{0}.", message);
            else Trace.TraceError("{0} ({1}).", message, error.GetType().Name);
        }
        catch (Exception) { }
    }

    // The stalled worker may itself hold the process-wide Trace lock.
    private protected static void ReportStopFailure(string message) =>
        ThreadPool.UnsafeQueueUserWorkItem(static text => ReportFailure(text), message, preferLocal: false);

    /// <summary>Whether the OS has registered or embedded the tray item. Linux embedding is asynchronous.</summary>
    public abstract bool IsVisible { get; }

    /// <summary>
    /// Asynchronously refresh an open native Windows or macOS flyout. Returning null dismisses it.
    /// Does nothing while closed, after disposal or on other platforms.
    /// </summary>
    public void RefreshFlyout()
    {
        if (!Disposed) RequestRefresh();
    }

    private protected virtual void RequestRefresh() { }

    /// <summary>Returns whether the OS accepted the request. System settings can suppress delivery.</summary>
    public bool TryNotify(string message)
    {
        if (Disposed || string.IsNullOrWhiteSpace(message) || message.Length > 255 || message.Contains('\0'))
            return false;
        try { return Notify(message); }
        catch (Exception ex) when (ex is Win32Exception or IOException or InvalidOperationException) { return false; }
    }

    private protected static bool RunUtility(string path, params string[] arguments)
    {
        if (!File.Exists(path)) return false;
        var info = new ProcessStartInfo(path) { UseShellExecute = false, RedirectStandardError = true };
        foreach (var argument in arguments) info.ArgumentList.Add(argument);
        using var process = Process.Start(info)!;
        process.BeginErrorReadLine();
        if (process.WaitForExit(3000)) return process.ExitCode == 0;
        process.Kill();
        process.WaitForExit(3000);
        return false;
    }

    private protected abstract void Start();
    private protected abstract bool Notify(string message);
    private protected abstract void Stop();

    /// <summary>
    /// Request removal of the icon, dismissal of any flyout and shutdown of the tray loop.
    /// A blocked callback can finish on the tray thread after disposal returns.
    /// </summary>
    public void Dispose()
    {
        if (Interlocked.Exchange(ref disposed, 1) == 0) Stop();
    }
}

internal abstract class ThreadTray(string title, TrayMenuItem[] items) : FrameTray(title, items)
{
    private Thread? thread;
    public override bool IsVisible => !Disposed && Visible;
    protected abstract void Pump(Action ready);
    protected abstract void RequestStop();

    private protected override void Start()
    {
        var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var worker = new Thread(() =>
        {
            try
            {
                Pump(ready.SetResult);
                if (!ready.Task.IsCompleted)
                    ready.SetException(new InvalidOperationException("Tray stopped before registration."));
            }
            catch (Exception ex)
            {
                if (!ready.TrySetException(ex)) ReportFailure("Tray stopped", ex);
            }
            finally { Visible = false; }
        }) { IsBackground = true, Name = "FRAME tray" };
        if (OperatingSystem.IsWindows()) worker.SetApartmentState(ApartmentState.STA);
        worker.Start();
        thread = worker;
        ready.Task.WaitAsync(TimeSpan.FromSeconds(10)).GetAwaiter().GetResult();
    }

    private protected override void Stop()
    {
        if (thread is not { IsAlive: true }) return;
        RequestStop();
        // A stuck command or an unavailable native queue must not block host shutdown.
        // Only the worker may unwind its native resources when it resumes.
        if (thread != Thread.CurrentThread && !thread.Join(3000))
            ReportStopFailure("Tray thread did not exit within three seconds");
    }
}
