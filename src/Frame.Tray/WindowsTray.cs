using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace Frame;

internal enum TrayGesture { None, Select, KeyboardSelect, Menu, Notification }

internal static class TrayCallback
{
    internal const uint StopMessage = 0x8002;
    internal delegate bool Send(nint window, uint message, nint w, nint l);

    // A full posted-message queue rejects PostMessage. Sent notifications
    // wake the owner independently and never wait on a different thread.
    internal static bool TryStop(nint window, Send post, Send notify) =>
        window == 0 || post(window, StopMessage, 0, 0) || notify(window, StopMessage, 0, 0);

    // NOTIFYICON_VERSION_4 packs the icon ID into HIWORD(lParam). Explorer
    // can send both the mouse message and NIN_SELECT for one physical click.
    internal static TrayGesture Decode(nint l) => (((int)l >> 16) & 0xffff, (int)l & 0xffff) switch
    {
        (0, 0x202) or (1, 0x400) => TrayGesture.Select, // WM_LBUTTONUP / NIN_SELECT
        (1, 0x401) => TrayGesture.KeyboardSelect,       // NIN_KEYSELECT
        (0, 0x205) or (1, 0x7b) => TrayGesture.Menu,   // WM_RBUTTONUP / WM_CONTEXTMENU
        (0 or 1, 0x405) => TrayGesture.Notification,    // NIN_BALLOONUSERCLICK
        _ => TrayGesture.None
    };
}

[SupportedOSPlatform("windows")]
internal sealed partial class WindowsTray(string title, TrayMenuItem[] items, byte[]? iconBytes, int notificationItem,
    bool attachIcon = true)
    : ThreadTray(title, items)
{
    const uint TrayMessage = 0x8001, RefreshMessage = 0x8003;

    private volatile nint handle;

    private static nint LoadImage(byte[]? bytes)
    {
        if (bytes == null) return LoadIconW(0, 32512); // IDI_APPLICATION is a shared handle.
        var file = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName() + ".ico");
        var stream = new FileStream(file, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        try
        {
            using (stream) stream.Write(bytes);
            return LoadImageW(0, file, 1, 32, 32, 16);
        }
        finally { File.Delete(file); }
    }

    private void ShowMenu(nint window)
    {
        var menu = CreatePopupMenu();
        if (menu == 0) return;
        try
        {
            for (int i = 0; i < Items.Length; i++)
            {
                var check = Checked(Items[i]);
                if (Disposed || !AppendMenuW(menu, check ? 8u : 0u, (nuint)(i + 1), Items[i].Label.Replace("&", "&&"))) return;
            }
            // WM_CONTEXTMENU doesn't guarantee packed coordinates for version 4.
            // Prefer the icon rectangle so keyboard activations stay anchored too.
            System.Drawing.Point pos;
            if (TryIconBounds(out var rect)) pos = new(rect.Right, rect.Top);
            else if (!GetCursorPos(out pos)) return;
            SetForegroundWindow(window);
            var selected = TrackPopupMenu(menu, 0x102, pos.X, pos.Y, 0, window, 0);
            PostMessageW(window, 0, 0, 0);
            if (selected > 0) Invoke(selected - 1);
            else ReturnFocus();
        }
        finally { DestroyMenu(menu); }
    }

    private IconData Data(nint window) => new()
    {
        Size = Marshal.SizeOf<IconData>(), Window = window, Id = 1, Tip = Title, Info = "", Title = ""
    };

    private bool Register(ref IconData icon)
    {
        if (!attachIcon) return true; // Exercise the native message pump on a runner without Explorer.
        icon.Version = 0;
        if (!Shell_NotifyIconW(0, ref icon)) return false;
        // Must renegotiate after every NIM_ADD, including Explorer restarts.
        // If declined, Decode still recognizes the original mouse callbacks.
        icon.Version = 4;
        Shell_NotifyIconW(4, ref icon);
        return true;
    }

    private void ReturnFocus()
    {
        var data = Data(handle);
        if (attachIcon) Shell_NotifyIconW(3, ref data); // NIM_SETFOCUS
    }

    protected override void Pump(Action ready)
    {
        // This dedicated thread exits with the tray. Leave the app's DPI policy alone.
        if (OperatingSystem.IsWindowsVersionAtLeast(10, 0, 15063))
            SetThreadDpiAwarenessContext(-4); // PER_MONITOR_AWARE_V2
        var image = LoadImage(iconBytes);
        if (image == 0) throw new InvalidOperationException("Cannot load tray icon.");
        var window = CreateWindowExW(0, "STATIC", Title, 0, 0, 0, 0, 0, 0, 0, 0, 0);
        var icon = Data(window);
        icon.Icon = image;
        icon.Message = TrayMessage;
        icon.Flags = 7 | 128; // NIF_MESSAGE | NIF_ICON | NIF_TIP | NIF_SHOWTIP
        uint taskbarCreated = RegisterWindowMessageW("TaskbarCreated");
        nint original = 0;
        WindowProc popupProc = PopupMessage;
        WindowProc proc = (h, msg, w, l) =>
        {
            try
            {
                if (msg is TrayCallback.StopMessage or 0x10) // WM_CLOSE
                {
                    EndMenu(); // Also unwind a nested TrackPopupMenu loop.
                    PostQuitMessage(0);
                    return 0;
                }
                if (msg == taskbarCreated && msg != 0)
                {
                    Dismiss();
                    if (!Disposed) Visible = Register(ref icon);
                    return 0;
                }
                if (msg == RefreshMessage)
                {
                    if (!Disposed && popup != 0 && (w == 0 || popup == w)) Refresh();
                    return 0;
                }
                if (msg != TrayMessage) return CallWindowProcW(original, h, msg, w, l);
                if (Disposed) return 0;
                var gesture = TrayCallback.Decode(l);
                switch (gesture)
                {
                    case TrayGesture.Notification: Dismiss(); Invoke(notificationItem); break;
                    case TrayGesture.Select:
                    case TrayGesture.KeyboardSelect: Activate(gesture, w, l, popupProc); break;
                    case TrayGesture.Menu: Dismiss(); ShowMenu(h); break;
                }
            }
            catch (Exception ex) { FlyoutError(ex); }
            return 0;
        };
        try
        {
            if (window == 0 || (original = SetWindowLongPtrW(window, -4, proc)) == 0 ||
                !Register(ref icon))
                throw new PlatformNotSupportedException("The Windows notification area is unavailable.");
            handle = window;
            Visible = true;
            ready();
            while (!Disposed)
            {
                int result = GetMessageW(out var msg, 0, 0, 0);
                if (result < 0) throw new Win32Exception(Marshal.GetLastPInvokeError());
                if (result == 0 || Disposed) break;
                if (popup != 0 && ProcessKey(ref msg)) continue;
                TranslateMessage(in msg);
                DispatchMessageW(ref msg);
            }
        }
        finally
        {
            Dismiss();
            handle = 0;
            if (window != 0)
            {
                if (attachIcon) Shell_NotifyIconW(2, ref icon);
                DestroyWindow(window);
            }
            if (iconBytes != null) DestroyIcon(image);
            GC.KeepAlive(popupProc);
            GC.KeepAlive(proc);
        }
    }

    private void FlyoutError(Exception ex)
    {
        Dismiss();
        ReportFailure("Tray flyout failed", ex);
    }

    private protected override void RequestRefresh()
    {
        var window = handle;
        // A provider can still be reading its first snapshot before its HWND exists.
        if (window != 0 && Items[0].Flyout != null) PostMessageW(window, RefreshMessage, popup, 0);
    }

    private protected override bool Notify(string message)
    {
        var data = Data(handle);
        data.Flags = 16;
        data.Info = message;
        data.Title = Title[..Math.Min(Title.Length, 63)];
        data.InfoFlags = 1;
        return attachIcon && data.Window != 0 && Shell_NotifyIconW(1, ref data);
    }

    protected override void RequestStop()
    {
        if (!TrayCallback.TryStop(handle, PostMessageW, SendNotifyMessageW))
            ReportStopFailure("Cannot wake the Windows tray for shutdown");
    }
}
