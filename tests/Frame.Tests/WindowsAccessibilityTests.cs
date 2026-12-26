using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace Frame.Tests;

public partial class WindowsPopupTests
{
    // Only the first four IAccessible slots are needed. Query MSAA directly so a
    // passing test requires more than the expected text in an HWND caption.
    [ComImport, Guid("618736E0-3C3D-11CF-810C-00AA00389B71"), InterfaceType(ComInterfaceType.InterfaceIsDual)]
    private interface IAccessible
    {
        [return: MarshalAs(UnmanagedType.IDispatch)] object GetParent();
        int GetChildCount();
        [return: MarshalAs(UnmanagedType.IDispatch)] object GetChild([MarshalAs(UnmanagedType.Struct)] object child);
        [return: MarshalAs(UnmanagedType.BStr)] string GetName([MarshalAs(UnmanagedType.Struct)] object child);
    }

    [DllImport("oleacc")]
    private static extern int AccessibleObjectFromWindow(nint hwnd, uint objectId, in Guid iid,
        [MarshalAs(UnmanagedType.Interface)] out IAccessible accessible);

    [DllImport("ole32")] private static extern int CoInitializeEx(nint reserved, uint mode);
    [DllImport("ole32")] private static extern void CoUninitialize();
    [DllImport("user32")] private static extern nint GetFocus();
    [DllImport("user32")] private static extern nint GetNextDlgTabItem(nint popup, nint control, bool previous);

    [SupportedOSPlatform("windows")]
    private static string AccessibleName(nint control)
    {
        const uint client = 0xfffffffc; // OBJID_CLIENT
        int result = CoInitializeEx(0, 0);
        // An STA is already initialized when the runner supplies one.
        if (result != unchecked((int)0x80010106)) Marshal.ThrowExceptionForHR(result);
        try
        {
            var iid = typeof(IAccessible).GUID;
            Marshal.ThrowExceptionForHR(AccessibleObjectFromWindow(control, client, in iid, out var accessible));
            try { return accessible.GetName(0); } // CHILDID_SELF
            finally { Marshal.ReleaseComObject(accessible); }
        }
        finally { if (result >= 0) CoUninitialize(); }
    }

    [WindowsFact]
    public async Task NativeControlsExposeNamesAndTabMovesFocusBeforeActivation()
    {
        if (!OperatingSystem.IsWindows() || !Environment.Is64BitProcess) return;

        var title = "FRAME " + Guid.NewGuid();
        var selected = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        var focus = new TaskCompletionSource<nint>(TaskCreationOptions.RunContinuationsAsynchronously);
        var content = new TrayFlyout("Inbox", "Two messages",
            new("Read mail", () => selected.TrySetResult(1)), new("Manage accounts", () => selected.TrySetResult(2)));
        int reads = 0;
        var item = new TrayMenuItem("Open", () => selected.TrySetCanceled())
        {
            Flyout = () =>
            {
                // Read keyboard focus on the owning thread after the posted Tab.
                if (++reads == 2) focus.TrySetResult(GetFocus());
                return content;
            }
        };
        using var tray = FrameTray.StartTray(new WindowsTray(title, [item], null, 0, attachIcon: false));
        var owner = FindWindowW("Static", title);
        Assert.NotEqual(0, owner);
        Assert.NotEqual(0, SendMessageTimeoutW(owner, 0x8001, 0x100020, 0x10401, 2, 5000, out _));
        var popup = FindWindowW("FrameTrayFlyout", title);
        Assert.True(IsWindowVisible(popup));
        var first = GetDlgItem(popup, 101);
        var second = GetDlgItem(popup, 102);
        Assert.NotEqual(0, first);
        Assert.NotEqual(0, second);
        Assert.Equal("Inbox", AccessibleName(GetDlgItem(popup, 11)));
        Assert.Equal("Two messages", AccessibleName(GetDlgItem(popup, 12)));
        Assert.Equal("Read mail", AccessibleName(first));
        Assert.Equal("Manage accounts", AccessibleName(second));
        Assert.Equal(second, GetNextDlgTabItem(popup, first, false));
        Assert.Equal(first, GetNextDlgTabItem(popup, second, false));
        Assert.Equal(second, GetNextDlgTabItem(popup, first, true));

        Assert.True(PostMessageW(first, 0x100, 9, 1)); // WM_KEYDOWN, VK_TAB
        tray.RefreshFlyout();
        var focused = await focus.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(second, focused);
        Assert.True(PostMessageW(focused, 0x100, 13, 1)); // WM_KEYDOWN, VK_RETURN
        Assert.Equal(2, await selected.Task.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.Equal(0, FindWindowW("FrameTrayFlyout", title));
    }
}
