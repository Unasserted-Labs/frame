using System.Runtime.CompilerServices;
using System.Runtime.ExceptionServices;
using System.Runtime.InteropServices;

namespace Frame;

internal sealed class NativeBackend(string name, bool notifications) : IDesktopBackend
{
    private static int active;
    private readonly Dictionary<ulong, NativeWindow> windows = [];
    private readonly Queue<Action> pending = [];
    private ulong nextId;
    private Action? startup;
    private ExceptionDispatchInfo? failure;
    private bool background, accepting, stopping;

    public Features Features => Features.Windows | Features.MultipleWindows | Features.Dialogs |
        Features.DocumentMessages | Features.StatusPanels |
        (OperatingSystem.IsWindows() ? Features.WebFlyouts : Features.None) | (notifications ? Features.Notifications : Features.None);

    public int Run(Action started, bool background)
    {
        if (Interlocked.Exchange(ref active, 1) != 0)
            throw new InvalidOperationException("A native FRAME loop is already active.");
        try
        {
            startup = started;
            this.background = background;
            if (OperatingSystem.IsWindows() && Thread.CurrentThread.GetApartmentState() != ApartmentState.STA)
            {
                var thread = new Thread(() =>
                {
                    try { Pump(); }
                    catch (Exception error) { failure ??= ExceptionDispatchInfo.Capture(error); }
                }) { Name = "FRAME UI" };
                thread.SetApartmentState(ApartmentState.STA);
                thread.Start();
                thread.Join();
            }
            else Pump();
            failure?.Throw();
            return 0;
        }
        finally { Volatile.Write(ref active, 0); }
    }

    private unsafe void Pump()
    {
        var handle = GCHandle.Alloc(this);
        try
        {
            if (Host.Run(GCHandle.ToIntPtr(handle), &Callback, name, notifications ? 1 : 0) == 0)
                failure ??= ExceptionDispatchInfo.Capture(new PlatformNotSupportedException(
                    "FRAME could not start the desktop loop. Check the installed runtime and graphical session."));
        }
        catch (DllNotFoundException error)
        {
            throw new PlatformNotSupportedException("Missing FRAME platform library or system dependencies. Check the installed RID.", error);
        }
        finally
        {
            lock (pending) { accepting = false; pending.Clear(); }
            handle.Free();
            startup = null;
            windows.Clear();
        }
    }

    public void Notify(string title, string message)
    {
        this.Require(Features.Notifications);
        if (Host.Notify(title, message) == 0) throw new InvalidOperationException("Notification was rejected.");
    }

    public INativeWindow Create(WindowOptions options) => new NativeWindow(this, ++nextId, options);

    internal void Open(ulong id, NativeWindow window)
    {
        windows.Add(id, window);
        try { window.Attach(); }
        catch { windows.Remove(id); throw; }
    }

    public bool Post(Action action)
    {
        // The native wake operation only schedules a dispatch. It must never call
        // back inline, particularly inside a WebView message handler.
        lock (pending)
        {
            if (!accepting || (pending.Count == 0 && Host.Wake() == 0)) return false;
            pending.Enqueue(action);
            return true;
        }
    }

    public void Stop()
    {
        if (stopping) return;
        stopping = true;
        lock (pending) { accepting = false; pending.Clear(); }
        Host.Stop();
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static int Callback(nint context, ulong id, HostEvent kind, nint uri, nint data)
    {
        var self = (NativeBackend)GCHandle.FromIntPtr(context).Target!;
        try { return self.OnEvent(id, kind, uri, data); }
        catch (Exception error)
        {
            self.failure ??= ExceptionDispatchInfo.Capture(error);
            self.Stop();
            return 0;
        }
    }

    private int OnEvent(ulong id, HostEvent kind, nint uri, nint data)
    {
        if (stopping && kind != HostEvent.Closed) return 0;
        switch (kind)
        {
            case HostEvent.Started:
                lock (pending) accepting = true;
                startup!();
                break;
            case HostEvent.Dispatch:
                // Drain one snapshot. A callback can post work for a later turn.
                Action[] work;
                lock (pending) { work = pending.ToArray(); pending.Clear(); }
                foreach (var action in work)
                {
                    if (stopping) break;
                    action();
                }
                break;
            case HostEvent.Failed:
                throw new InvalidOperationException(Marshal.PtrToStringUTF8(data) ?? "Platform WebView failed.");
            case HostEvent.Closed:
                if (windows.Remove(id, out var closed))
                {
                    closed.Destroyed();
                    if (!background && windows.Count == 0) Stop();
                }
                break;
            default:
                if (!windows.TryGetValue(id, out var window)) return 0;
                return window.OnEvent(kind, Marshal.PtrToStringUTF8(uri), Marshal.PtrToStringUTF8(data));
        }
        return 1;
    }
}
