using System.Drawing;
using System.Runtime.InteropServices;

namespace Frame;

// Keep the pixel grid shared by the popup and its children. Clipping only
// the parent would put buttons outside the keyboard-visible area at high DPI.
internal readonly struct WindowsFlyoutLayout
{
    private readonly TrayAnchor work;
    public int Dpi { get; }
    public int FirstActionTop { get; }
    public Size Size { get; }

    public WindowsFlyoutLayout(TrayAnchor work, int monitorDpi, bool detail, int actions)
    {
        this.work = work;
        FirstActionTop = detail ? 114 : 86;
        int height = FirstActionTop + 46 * actions + 12;
        int widthLimit = (work.Right - work.Left) * 96 / 352;
        int heightLimit = (work.Bottom - work.Top) * 96 / height;
        Dpi = Math.Clamp(monitorDpi, 1, Math.Max(1, Math.Min(widthLimit, heightLimit)));
        Size = new(Px(352), Px(height));
    }

    public int Px(int value) => (value * Dpi + 48) / 96;
    public Point Clamp(Point position) => new(
        Math.Clamp(position.X, work.Left, work.Right - Size.Width),
        Math.Clamp(position.Y, work.Top, work.Bottom - Size.Height));
}

internal sealed partial class WindowsTray
{
    const string FlyoutClass = "FrameTrayFlyout";
    const uint DeactivateMessage = 0x8004, LayoutMessage = 0x8005;
    const int FirstButton = 101;

    // Only the published HWND crosses threads, so delayed refreshes never reopen a flyout.
    private volatile nint popup;
    private readonly nint[] labels = new nint[3], buttons = new nint[3], fonts = new nint[3];
    private TrayFlyout? content;
    private TrayAnchor anchor;
    private long suppressUntil;
    private int fontDpi;

    // All instances share one window class. Only an individual popup is subclassed
    // with the managed callback, rooted until it is destroyed in Pump's finally.
    private static readonly Lazy<nint> Module = new(() =>
    {
        var wc = new WindowClass
        {
            Size = Marshal.SizeOf<WindowClass>(),
            Name = FlyoutClass,
            Instance = GetModuleHandleW(null),
            Procedure = NativeLibrary.GetExport(GetModuleHandleW("user32.dll"), "DefWindowProcW"),
            Background = 6, // COLOR_WINDOW + 1
            Cursor = LoadCursorW(0, 32512)
        };
        if (RegisterClassExW(in wc) == 0) throw new InvalidOperationException("Cannot register the flyout class.");
        return wc.Instance;
    });

    private static Point CallbackPoint(nint w, nint l)
    {
        if (((int)l >> 16) != 0 && (int)w != -1)
            return new((short)w, (short)(w >> 16));
        GetCursorPos(out var cursor);
        return cursor;
    }

    private bool TryIconBounds(out TrayAnchor rect)
    {
        if (!attachIcon) { rect = default; return false; }
        var id = new IconId { Size = Marshal.SizeOf<IconId>(), Window = handle, Id = 1 };
        return Shell_NotifyIconGetRect(in id, out rect) == 0 && rect.Right > rect.Left && rect.Bottom > rect.Top;
    }

    private void Activate(TrayGesture gesture, nint w, nint l, WindowProc proc)
    {
        if (popup != 0) { Dismiss(true); return; }
        if (gesture == TrayGesture.Select && Environment.TickCount64 < suppressUntil)
        {
            suppressUntil = 0;
            return;
        }
        var item = Items[0];
        var snapshot = item.Flyout?.Invoke()?.Snapshot();
        if (Disposed) return;
        if (snapshot == null && (item.Flyout != null || item.OnFlyoutClick == null))
        {
            Invoke(0, primary: true);
            return;
        }

        if (!TryIconBounds(out anchor))
        {
            var point = CallbackPoint(w, l);
            anchor = new(point.X, point.Y, point.X + 1, point.Y + 1);
        }
        if (snapshot == null) { item.OnFlyoutClick!(anchor); return; }

        // Owned WS_POPUP | WS_CLIPCHILDREN | WS_BORDER with WS_EX_TOOLWINDOW.
        popup = CreateWindowExW(0x80, FlyoutClass, Title, 0x82800000, anchor.Left, anchor.Top,
            1, 1, handle, 0, Module.Value, 0);
        if (popup == 0 || SetWindowLongPtrW(popup, -4, proc) == 0)
            throw new InvalidOperationException("Cannot create the flyout.");

        for (int i = 0; i < labels.Length; i++)
            labels[i] = Control("STATIC", 10 + i, 0x4080); // SS_ENDELLIPSIS | SS_NOPREFIX
        Present(snapshot, true);
    }

    private nint Control(string name, int id, uint style)
    {
        var child = CreateWindowExW(0, name, "", 0x50000000 | style, 0, 0, 1, 1, popup, id, Module.Value, 0);
        return child != 0 ? child : throw new InvalidOperationException("Cannot create a flyout control.");
    }

    private void Refresh()
    {
        var next = Items[0].Flyout?.Invoke()?.Snapshot();
        if (next == null || Disposed) Dismiss();
        else Present(next, false);
    }

    private void Present(TrayFlyout next, bool show)
    {
        SetWindowTextW(labels[0], Title);
        SetWindowTextW(labels[1], next.Heading);
        SetWindowTextW(labels[2], next.Detail);
        for (int i = 0; i < buttons.Length; i++)
        {
            if (i < next.Actions.Length)
            {
                if (buttons[i] == 0)
                    buttons[i] = Control("BUTTON", FirstButton + i, 0x12000); // WS_TABSTOP | BS_MULTILINE
                SetWindowTextW(buttons[i], next.Actions[i].Label.Replace("&", "&&"));
            }
            else if (buttons[i] != 0)
            {
                if (GetFocus() == buttons[i]) SetFocus(buttons[0]);
                DestroyWindow(buttons[i]);
                buttons[i] = 0;
            }
        }
        content = next;
        Layout(next, show);
        if (show)
        {
            SetForegroundWindow(popup);
            SetFocus(buttons[0]);
        }
        RedrawWindow(popup, 0, 0, 0x181); // invalidate children and paint immediately
    }

    private void Layout(TrayFlyout state, bool show)
    {
        int monitorDpi = OperatingSystem.IsWindowsVersionAtLeast(10, 0, 14393) ? (int)GetDpiForWindow(popup) : 96;
        var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
        if (!GetMonitorInfoW(MonitorFromPoint(new(anchor.Left, anchor.Top), 2), ref info))
            throw new InvalidOperationException("Cannot find the tray monitor.");

        // Clamp to the work area even if the notification appears in an overflow
        // panel on a monitor to the left or above the primary display.
        var layout = new WindowsFlyoutLayout(info.Work, monitorDpi, state.Detail.Length > 0, state.Actions.Length);
        var size = layout.Size;
        int Px(int value) => layout.Px(value);
        var origin = new Point(anchor.Right, anchor.Top);
        bool placed = CalculatePopupWindowPosition(origin, size, 0x10028, anchor, out var rect);
        var position = layout.Clamp(placed ? new Point(rect.Left, rect.Top) : origin - size);

        if (fontDpi != layout.Dpi)
        {
            nint Font(int height, int weight) =>
                CreateFontW(-Px(height), 0, 0, 0, weight, 0, 0, 0, 1, 0, 0, 5, 0, "Segoe UI");
            DeleteFonts();
            fonts[0] = Font(13, 600);
            fonts[1] = Font(21, 600);
            fonts[2] = Font(14, 400);
            fontDpi = layout.Dpi;
        }
        void Place(nint control, int font, int offset, int height)
        {
            SendMessageW(control, 0x30, fonts[font], 0); // WM_SETFONT
            SetWindowPos(control, 0, Px(18), Px(offset), size.Width - Px(38), Px(height), 0x14);
        }
        Place(labels[0], 0, 15, 20);
        Place(labels[1], 1, 42, 32);
        Place(labels[2], 2, 76, state.Detail.Length == 0 ? 0 : 24);
        for (int i = 0; i < state.Actions.Length; i++) Place(buttons[i], 2, layout.FirstActionTop + 46 * i, 40);
        if (!SetWindowPos(popup, 0, position.X, position.Y, size.Width, size.Height, show ? 0x40u : 0x14u))
            throw new InvalidOperationException("Cannot position the flyout.");
    }

    private void DeleteFonts()
    {
        foreach (var font in fonts) if (font != 0) DeleteObject(font);
        Array.Clear(fonts);
        fontDpi = 0;
    }

    private void Dismiss(bool returnFocus = false)
    {
        var closing = popup;
        if (closing == 0) return;
        popup = 0;
        content = null;
        DestroyWindow(closing);
        Array.Clear(labels);
        Array.Clear(buttons);
        DeleteFonts();
        if (returnFocus) ReturnFocus();
    }

    private bool ProcessKey(ref Msg msg)
    {
        if (msg.Window == 0 || (msg.Window != popup && !buttons.Contains(msg.Window))) return false;
        if (msg.Id == 0x100) // WM_KEYDOWN
        {
            if (msg.W == 27) { Dismiss(true); return true; }
            if (msg.W == 13 && msg.Window != popup)
            {
                SendMessageW(msg.Window, 0xf5, 0, 0); // BM_CLICK
                return true;
            }
        }
        return IsDialogMessageW(popup, ref msg);
    }

    private nint PopupMessage(nint hwnd, uint msg, nint w, nint l)
    {
        if (hwnd != popup) return DefWindowProcW(hwnd, msg, w, l);
        try
        {
            switch (msg)
            {
                case 0x06 when ((int)w & 0xffff) == 0: // WA_INACTIVE
                    PostMessageW(hwnd, DeactivateMessage, 0, 0);
                    break;
                case DeactivateMessage:
                    if (GetForegroundWindow() != hwnd)
                    {
                        // A click on the same icon can deactivate the popup before NIN_SELECT.
                        if (GetCursorPos(out var p) && p.X >= anchor.Left && p.X < anchor.Right &&
                            p.Y >= anchor.Top && p.Y < anchor.Bottom)
                            suppressUntil = Environment.TickCount64 + GetDoubleClickTime();
                        Dismiss();
                    }
                    return 0;
                case 0x10: Dismiss(true); return 0; // WM_CLOSE
                case 0x111 when ((int)w >> 16) == 0 && content is { } current: // BN_CLICKED
                    int i = ((int)w & 0xffff) - FirstButton;
                    if ((uint)i < current.Actions.Length && l == buttons[i])
                    {
                        Dismiss();
                        if (!Disposed) current.Actions[i].Invoke();
                    }
                    return 0;
                case 0x2e0: // WM_DPICHANGED
                case 0x7e: // WM_DISPLAYCHANGE
                case 0x1a: // WM_SETTINGCHANGE
                    PostMessageW(hwnd, LayoutMessage, 0, 0);
                    break;
                case LayoutMessage when content != null:
                    if (TryIconBounds(out var bounds)) anchor = bounds;
                    Layout(content, false);
                    return 0;
            }
        }
        catch (Exception ex) { FlyoutError(ex); return 0; }
        return DefWindowProcW(hwnd, msg, w, l);
    }
}
