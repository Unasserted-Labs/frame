using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace Frame;

internal sealed class NativeBackend(string name, bool notifications) : IDesktopBackend
{
    private static int active;
    private readonly Dictionary<ulong, NativeWindow> windows = [];
    private readonly NativeDispatcher dispatcher = new(() => Host.Wake() != 0);
    private ulong nextId;
    private Action? startup;
    private readonly LifetimeErrors errors = new();
    private bool background, stopping;
    private bool userQuit;
    internal int QuitExitCode { get; set; }
    public event Func<bool>? QuitRequested;

    public Features Features => Features.Windows | Features.MultipleWindows | Features.Dialogs | Features.SaveFile |
        Features.DocumentMessages | Features.StatusPanels |
        (OperatingSystem.IsWindows() || OperatingSystem.IsMacOS() ? Features.WebFlyouts : Features.None) |
        (notifications && (!OperatingSystem.IsMacOS() || Host.MacCanNotify() != 0)
            ? Features.Notifications : Features.None);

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
                var thread = new Thread(() => errors.Attempt(Pump)) { Name = "FRAME UI" };
                thread.SetApartmentState(ApartmentState.STA);
                thread.Start();
                thread.Join();
            }
            else errors.Attempt(Pump);
            errors.ThrowIfAny();
            return userQuit ? QuitExitCode : 0;
        }
        finally { Volatile.Write(ref active, 0); }
    }

    private unsafe void Pump()
    {
        var handle = GCHandle.Alloc(this);
        try
        {
            if (Host.Run(GCHandle.ToIntPtr(handle), &Callback, name, notifications ? 1 : 0) == 0)
                errors.Record(new PlatformNotSupportedException(
                    "FRAME could not start the desktop loop. Check the installed runtime and graphical session."));
        }
        catch (DllNotFoundException error)
        {
            throw new PlatformNotSupportedException("Missing FRAME platform library or system dependencies. Check the installed RID.", error);
        }
        finally
        {
            dispatcher.Stop();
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

    public bool Post(Action action) => dispatcher.Post(action);
    internal bool PreparePicker() => dispatcher.PreparePicker();

    public void Stop()
    {
        if (stopping) return;
        stopping = true;
        dispatcher.Stop();
        Host.Stop();
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static int Callback(nint context, ulong id, HostEvent kind, nint uri, nint data)
    {
        var self = (NativeBackend)GCHandle.FromIntPtr(context).Target!;
        try { return self.OnEvent(id, kind, uri, data); }
        catch (Exception error)
        {
            // Stop can synchronously produce more Closed callbacks. Keep their errors
            // on the UI thread and rethrow only once the native loop has returned.
            self.errors.Record(error);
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
                dispatcher.Start();
                startup!();
                break;
            case HostEvent.Dispatch:
                dispatcher.Dispatch();
                break;
            case HostEvent.Quit:
                if (QuitRequested?.Invoke() == false) return 0;
                userQuit = true;
                break;
            case HostEvent.Failed when id == 0:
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
