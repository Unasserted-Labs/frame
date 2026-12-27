using System.Drawing;
using System.Runtime.InteropServices;

namespace Frame;

// Shared Win32 declarations for the notification icon and its owned flyout.
// Keep the native layouts and callback signatures together. The message pump
// owns the subclass delegates until both HWNDs have been destroyed.
internal sealed partial class WindowsTray
{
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
        public uint Version;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)] public string Title;
        public uint InfoFlags;
        public Guid Guid;
        public nint Balloon;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct Msg { public nint Window; public uint Id; public nint W, L; public uint Time; public int X, Y; public uint Private; }

    [DllImport("user32", CharSet = CharSet.Unicode)] static extern nint CreateWindowExW(uint ex, string cls, string name, uint style, int x, int y, int w, int h, nint parent, nint menu, nint instance, nint param);
    [DllImport("user32")] static extern nint SetWindowLongPtrW(nint h, int index, WindowProc proc);
    [DllImport("user32")] static extern nint CallWindowProcW(nint proc, nint h, uint msg, nint w, nint l);
    [DllImport("user32", SetLastError = true)] static extern int GetMessageW(out Msg msg, nint h, uint min, uint max);
    [DllImport("user32")] static extern nint DispatchMessageW(ref Msg msg);
    [DllImport("user32")] static extern bool TranslateMessage(in Msg msg);
    [DllImport("user32")] static extern nint SetThreadDpiAwarenessContext(nint context);
    [DllImport("user32")] static extern bool PostMessageW(nint h, uint msg, nint w, nint l);
    [DllImport("user32")] static extern bool SendNotifyMessageW(nint h, uint msg, nint w, nint l);
    [DllImport("user32")] static extern void PostQuitMessage(int exitCode);
    [DllImport("user32")] static extern nint CreatePopupMenu();
    [DllImport("user32", CharSet = CharSet.Unicode)] static extern bool AppendMenuW(nint menu, uint flags, nuint id, string label);
    [DllImport("user32", CharSet = CharSet.Unicode)] static extern uint RegisterWindowMessageW(string name);
    [DllImport("user32")] static extern bool GetCursorPos(out Point pt);
    [DllImport("user32")] static extern bool SetForegroundWindow(nint window);
    [DllImport("user32")] static extern int TrackPopupMenu(nint menu, uint flags, int x, int y, int reserved, nint window, nint rect);
    [DllImport("user32")] static extern bool DestroyMenu(nint menu);
    [DllImport("user32")] static extern bool EndMenu();
    [DllImport("user32")] static extern bool DestroyWindow(nint window);
    [DllImport("user32")] static extern bool DestroyIcon(nint image);
    [DllImport("user32")] static extern nint LoadIconW(nint module, nint name);
    [DllImport("user32", CharSet = CharSet.Unicode)] static extern nint LoadImageW(nint module, string path, uint type, int w, int h, uint flags);
    [DllImport("shell32", CharSet = CharSet.Unicode)] static extern bool Shell_NotifyIconW(uint command, ref IconData icon);

    [StructLayout(LayoutKind.Sequential)]
    struct IconId { public int Size; public nint Window; public uint Id; public Guid Guid; }
    [StructLayout(LayoutKind.Sequential)]
    struct MonitorInfo { public int Size; public TrayAnchor Bounds, Work; public uint Flags; }
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct WindowClass
    {
        public int Size;
        public uint Style;
        public nint Procedure;
        public int ClassExtra, WindowExtra;
        public nint Instance, Image, Cursor, Background, Menu;
        public string Name;
        public nint SmallImage;
    }

    [DllImport("shell32")] static extern int Shell_NotifyIconGetRect(in IconId id, out TrayAnchor rect);
    [DllImport("kernel32", CharSet = CharSet.Unicode)] static extern nint GetModuleHandleW(string? module);
    [DllImport("user32", CharSet = CharSet.Unicode)] static extern ushort RegisterClassExW(in WindowClass wc);
    [DllImport("user32")] static extern nint LoadCursorW(nint module, nint name);
    [DllImport("user32")] static extern nint DefWindowProcW(nint hwnd, uint message, nint w, nint l);
    [DllImport("user32")] static extern bool CalculatePopupWindowPosition(in Point point, in Size size, uint flags, in TrayAnchor exclude, out TrayAnchor rect);
    [DllImport("user32")] static extern nint MonitorFromPoint(Point point, uint flags);
    [DllImport("user32")] static extern bool GetMonitorInfoW(nint monitor, ref MonitorInfo info);
    [DllImport("user32")] static extern uint GetDpiForWindow(nint hwnd);
    [DllImport("user32")] static extern bool SetWindowPos(nint hwnd, nint after, int x, int y, int width, int height, uint flags);
    [DllImport("user32")] static extern nint GetForegroundWindow();
    [DllImport("user32")] static extern nint GetFocus();
    [DllImport("user32")] static extern nint SetFocus(nint hwnd);
    [DllImport("user32")] static extern uint GetDoubleClickTime();
    [DllImport("user32")] static extern bool IsDialogMessageW(nint hwnd, ref Msg msg);
    [DllImport("user32")] static extern nint SendMessageW(nint hwnd, uint msg, nint w, nint l);
    [DllImport("user32", CharSet = CharSet.Unicode)] static extern bool SetWindowTextW(nint hwnd, string text);
    [DllImport("user32")] static extern bool RedrawWindow(nint hwnd, nint rect, nint region, uint flags);
    [DllImport("gdi32", CharSet = CharSet.Unicode)] static extern nint CreateFontW(int height, int width, int escapement, int orientation, int weight, uint italic, uint underline, uint strikeout, uint charset, uint outPrecision, uint clipPrecision, uint quality, uint pitch, string face);
    [DllImport("gdi32")] static extern bool DeleteObject(nint obj);
}
