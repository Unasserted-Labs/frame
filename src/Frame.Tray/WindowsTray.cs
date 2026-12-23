using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace Frame;

[SupportedOSPlatform("windows")]
internal sealed class WindowsTray(string title, TrayMenuItem[] items, byte[]? iconBytes, int notificationItem)
    : ThreadTray(title, items)
{
    const uint TrayMessage = 0x8001, StopMessage = 0x8002;
    delegate nint WindowProc(nint h, uint msg, nint w, nint l);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct IconData
    {
        public int Size;
        public nint Window;
        public uint Id, Flags, Message;
        public nint Icon;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Tip;
        public uint State, Mask;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string Info;
        public uint Timeout;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)] public string Title;
        public uint InfoFlags;
        public Guid Guid;
        public nint Balloon;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct Msg { public nint Window; public uint Id; public nint W, L; public uint Time; public int X, Y; public uint Private; }

    [DllImport("user32", CharSet = CharSet.Unicode)] static extern nint CreateWindowExW(int ex, string cls, string name, int style, int x, int y, int w, int h, nint parent, nint menu, nint instance, nint param);
    [DllImport("user32")] static extern nint SetWindowLongPtrW(nint h, int index, WindowProc proc);
    [DllImport("user32")] static extern nint CallWindowProcW(nint proc, nint h, uint msg, nint w, nint l);
    [DllImport("user32")] static extern int GetMessageW(out Msg msg, nint h, uint min, uint max);
    [DllImport("user32")] static extern nint DispatchMessageW(ref Msg msg);
    [DllImport("user32")] static extern bool PostMessageW(nint h, uint msg, nint w, nint l);
    [DllImport("user32")] static extern void PostQuitMessage(int exitCode);
    [DllImport("user32")] static extern nint CreatePopupMenu();
    [DllImport("user32", CharSet = CharSet.Unicode)] static extern bool AppendMenuW(nint menu, uint flags, nuint id, string label);
    [DllImport("user32", CharSet = CharSet.Unicode)] static extern uint RegisterWindowMessageW(string name);
    [DllImport("user32")] static extern bool GetCursorPos(out System.Drawing.Point pt);
    [DllImport("user32")] static extern bool SetForegroundWindow(nint window);
    [DllImport("user32")] static extern int TrackPopupMenu(nint menu, uint flags, int x, int y, int reserved, nint window, nint rect);
    [DllImport("user32")] static extern bool DestroyMenu(nint menu);
    [DllImport("user32")] static extern bool DestroyWindow(nint window);
    [DllImport("user32")] static extern bool DestroyIcon(nint image);
    [DllImport("user32")] static extern nint LoadIconW(nint module, nint name);
    [DllImport("user32", CharSet = CharSet.Unicode)] static extern nint LoadImageW(nint module, string path, uint type, int w, int h, uint flags);
    [DllImport("shell32", CharSet = CharSet.Unicode)] static extern bool Shell_NotifyIconW(uint command, ref IconData icon);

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

    private static bool Checked(TrayMenuItem item)
    {
        try { return item.IsChecked?.Invoke() == true; }
        catch { return false; } // Never unwind into the native message pump.
    }

    private void ShowMenu(nint window)
    {
        var menu = CreatePopupMenu();
        if (menu == 0) return;
        try
        {
            for (int i = 0; i < Items.Length; i++)
                if (!AppendMenuW(menu, Checked(Items[i]) ? 8u : 0u, (nuint)(i + 1), Items[i].Label.Replace("&", "&&"))) return;
            if (!GetCursorPos(out var pos)) return;
            SetForegroundWindow(window);
            var selected = TrackPopupMenu(menu, 0x102, pos.X, pos.Y, 0, window, 0);
            PostMessageW(window, 0, 0, 0);
            if (selected > 0) Invoke(selected - 1);
        }
        finally { DestroyMenu(menu); }
    }

    private IconData Data(nint window) => new()
    {
        Size = Marshal.SizeOf<IconData>(), Window = window, Id = 1, Tip = Title, Info = "", Title = ""
    };

    protected override void Pump(Action ready)
    {
        var image = LoadImage(iconBytes);
        if (image == 0) throw new InvalidOperationException("Cannot load tray icon.");
        var window = CreateWindowExW(0, "STATIC", Title, 0, 0, 0, 0, 0, 0, 0, 0, 0);
        var icon = Data(window);
        icon.Icon = image;
        icon.Message = TrayMessage;
        icon.Flags = 7;
        uint taskbarCreated = RegisterWindowMessageW("TaskbarCreated");
        nint original = 0;
        WindowProc proc = (h, msg, w, l) =>
        {
            if (msg == StopMessage) { PostQuitMessage(0); return 0; }
            if (msg == taskbarCreated && msg != 0) { Visible = Shell_NotifyIconW(0, ref icon); return 0; }
            if (msg != TrayMessage) return CallWindowProcW(original, h, msg, w, l);
            switch ((int)l & 0xffff)
            {
                case 0x405: Invoke(notificationItem); break; // NIN_BALLOONUSERCLICK
                case 0x202: Invoke(0, primary: true); break; // WM_LBUTTONUP
                case 0x205: ShowMenu(h); break; // WM_RBUTTONUP
            }
            return 0;
        };
        try
        {
            if (window == 0 || (original = SetWindowLongPtrW(window, -4, proc)) == 0 ||
                !Shell_NotifyIconW(0, ref icon))
                throw new PlatformNotSupportedException("The Windows notification area is unavailable.");
            handle = window;
            Visible = true;
            ready();
            while (GetMessageW(out var msg, 0, 0, 0) > 0) DispatchMessageW(ref msg);
        }
        finally
        {
            handle = 0;
            if (window != 0)
            {
                Shell_NotifyIconW(2, ref icon);
                DestroyWindow(window);
            }
            if (iconBytes != null) DestroyIcon(image);
            GC.KeepAlive(proc);
        }
    }

    private protected override bool Notify(string message)
    {
        var data = Data(handle);
        data.Flags = 16;
        data.Info = message;
        data.Title = Title[..Math.Min(Title.Length, 63)];
        data.InfoFlags = 1;
        return data.Window != 0 && Shell_NotifyIconW(1, ref data);
    }

    protected override void RequestStop()
    {
        var window = handle;
        if (window == 0) return;
        PostMessageW(window, 0x1f, 0, 0); // WM_CANCELMODE dismisses a pending popup.
        PostMessageW(window, StopMessage, 0, 0);
    }
}
