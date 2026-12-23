using System.Runtime.InteropServices;

namespace Frame;

public static class TrayPlacement
{
    // Anchor to the activating pointer, keeping the panel inside its monitor's work area.
    public static (int X, int Y) Clamp(int x, int y, int left, int top, int right, int bottom, int width, int height)
        => (Math.Clamp(x - width, left, Math.Max(left, right - width)),
            Math.Clamp(y - height, top, Math.Max(top, bottom - height)));

    public static (int X, int Y)? NearPointer(int width, int height)
    {
        if (OperatingSystem.IsWindows() && GetCursorPos(out var p))
        {
            var info = new Monitor { Size = Marshal.SizeOf<Monitor>() };
            if (GetMonitorInfoW(MonitorFromPoint(p, 2), ref info))
                return Clamp(p.X, p.Y, info.Work.Left, info.Work.Top, info.Work.Right, info.Work.Bottom, width, height);
        }
        return null;
    }

    [StructLayout(LayoutKind.Sequential)] struct Point { public int X, Y; }
    [StructLayout(LayoutKind.Sequential)] struct Rect { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)] struct Monitor { public int Size; public Rect Bounds, Work; public int Flags; }
    [DllImport("user32")] static extern bool GetCursorPos(out Point p);
    [DllImport("user32")] static extern nint MonitorFromPoint(Point p, int flags);
    [DllImport("user32", ExactSpelling = true)] static extern bool GetMonitorInfoW(nint monitor, ref Monitor info);
}
