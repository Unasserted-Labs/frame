using System.ComponentModel;
using System.Diagnostics;

namespace Frame;

public sealed record TrayMenuItem(string Label, Action Invoke)
{
    public Action? OnPrimaryClick { get; init; }
    public Func<bool>? IsChecked { get; init; }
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
        foreach (var item in menu)
        {
            ArgumentNullException.ThrowIfNull(item);
            ArgumentNullException.ThrowIfNull(item.Invoke);
            CheckLabel(item.Label);
        }

        FrameTray tray = OperatingSystem.IsWindows() && Environment.Is64BitProcess
            ? new WindowsTray(title, menu, windowsIcon, notificationItem)
            : OperatingSystem.IsLinux() ? new LinuxTray(title, menu, linuxIcon)
            : OperatingSystem.IsMacOS() ? new MacTray(title, menu, macLabel ?? title)
            : throw new PlatformNotSupportedException("Requires 64-bit Windows, Linux with GTK 3 or macOS.");
        try { tray.Start(); return tray; }
        catch (Exception ex)
        {
            tray.Dispose();
            if (ex is PlatformNotSupportedException) throw;
            throw new PlatformNotSupportedException("Cannot start the native tray in this session.", ex);
        }
    }

    private static void CheckLabel(string label)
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
        catch (Exception ex) { Trace.TraceError("Tray command failed ({0}).", ex.GetType().Name); }
    }

    public abstract bool IsVisible { get; }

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
        process.WaitForExit();
        return false;
    }

    private protected abstract void Start();
    private protected abstract bool Notify(string message);
    private protected abstract void Stop();

    public void Dispose()
    {
        if (Interlocked.Exchange(ref disposed, 1) == 0) Stop();
    }
}

internal abstract class ThreadTray(string title, TrayMenuItem[] items) : FrameTray(title, items)
{
    private Thread? thread;
    protected volatile bool Visible;
    public override bool IsVisible => !Disposed && Visible;
    protected abstract void Pump(Action ready);
    protected abstract void RequestStop();

    private protected override void Start()
    {
        var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var worker = new Thread(() =>
        {
            try { Pump(ready.SetResult); }
            catch (Exception ex)
            {
                if (!ready.TrySetException(ex)) Trace.TraceError("Tray stopped ({0}).", ex.GetType().Name);
            }
            finally { Visible = false; }
        }) { IsBackground = true, Name = "FRAME tray" };
        if (OperatingSystem.IsWindows()) worker.SetApartmentState(ApartmentState.STA);
        worker.Start();
        thread = worker;
        ready.Task.GetAwaiter().GetResult();
    }

    private protected override void Stop()
    {
        if (thread is not { IsAlive: true }) return;
        RequestStop();
        if (thread != Thread.CurrentThread) thread.Join();
    }
}
