using System.Diagnostics;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Text;

namespace Frame.Tests;

public class TrayFlyoutTests
{
    [Fact]
    public void SnapshotChecksTextAndCommandCountAndCopiesButtons()
    {
        var ok = new TrayMenuItem("Open", () => { });
        var user = new TrayFlyout("Ready", "", ok);
        var snapshot = user.Snapshot();
        user.Actions[0] = new("Replaced", () => { });
        Assert.Same(ok, Assert.Single(snapshot.Actions));
        Assert.Throws<ArgumentException>(() => new TrayFlyout("Ready", "").Snapshot());
        Assert.Throws<ArgumentException>(() => new TrayFlyout("Ready", "", ok, ok, ok, ok).Snapshot());
        Assert.Throws<ArgumentException>(() => new TrayFlyout(" ", "", ok).Snapshot());
        Assert.Throws<ArgumentException>(() => new TrayFlyout("Ready", "Bad\0data", ok).Snapshot());
        Assert.Throws<ArgumentException>(() => new TrayFlyout("Ready", "", ok with { Label = "A\nB" }).Snapshot());
        Assert.Throws<ArgumentNullException>(() => new TrayFlyout("Ready", "", ok with { Invoke = null! }).Snapshot());
    }

    [Theory]
    [InlineData(96, 352, 264)]
    [InlineData(120, 440, 330)]
    [InlineData(144, 528, 396)]
    [InlineData(192, 704, 528)]
    public void FlyoutClampsToNegativeMonitorWorkAreaAtEachScale(int dpi, int width, int height)
    {
        var layout = new WindowsFlyoutLayout(new(-1920, -1080, 0, -40), dpi, detail: true, actions: 3);
        Assert.Equal(new Size(width, height), layout.Size);
        Assert.Equal(new Point(-1920, -1080), layout.Clamp(new(-2300, -1300)));
        Assert.Equal(new Point(-width, -40 - height), layout.Clamp(new(100, 100)));
        Assert.Equal(new Point(-1200, -900), layout.Clamp(new(-1200, -900)));
    }

    [Fact]
    public void HighDpiOnAShortDisplayKeepsTheLastActionInsideTheFlyout()
    {
        var layout = new WindowsFlyoutLayout(new(1920, 0, 3200, 680), 288, detail: true, actions: 3);
        int buttonBottom = layout.Px(layout.FirstActionTop + 2 * 46) + layout.Px(40);
        Assert.InRange(buttonBottom, 1, layout.Size.Height);
        Assert.True(layout.Size.Height <= 680);
        Assert.Equal(1920, layout.Clamp(new(0, 0)).X);
    }

    [Fact]
    public void VersionFourSelectionDoesNotRepeatTheMouseUp()
    {
        Assert.Equal(TrayGesture.None, TrayCallback.Decode(0x10202));
        Assert.Equal(TrayGesture.None, TrayCallback.Decode(0x10205));
        Assert.Equal(TrayGesture.Select, TrayCallback.Decode(0x10400));
        Assert.Equal(TrayGesture.KeyboardSelect, TrayCallback.Decode(0x10401));
        Assert.Equal(TrayGesture.Menu, TrayCallback.Decode(0x1007b));
        Assert.Equal(TrayGesture.Notification, TrayCallback.Decode(0x10405));
        Assert.Equal(TrayGesture.None, TrayCallback.Decode(0x20400)); // another icon
        Assert.Equal(TrayGesture.Select, TrayCallback.Decode(0x202));
        Assert.Equal(TrayGesture.Menu, TrayCallback.Decode(0x205));
        Assert.Equal(TrayGesture.Notification, TrayCallback.Decode(0x405));
    }
}

[CollectionDefinition("Tray messages", DisableParallelization = true)]
public class TrayMessages;

[Collection("Tray messages")]
public partial class WindowsPopupTests
{
    sealed class WindowsFactAttribute : FactAttribute
    {
        public WindowsFactAttribute(bool explorer = false)
        {
            if (!OperatingSystem.IsWindows() || !Environment.Is64BitProcess)
                Skip = "The native tray popup requires 64-bit Windows.";
            else if (explorer && FindWindowW("Shell_TrayWnd", null) == 0)
                Skip = "No Explorer taskbar on this desktop.";
        }
    }

    [DllImport("user32", CharSet = CharSet.Unicode)] static extern nint FindWindowW(string name, string? title);
    [DllImport("user32", CharSet = CharSet.Unicode)] static extern int GetWindowTextW(nint hwnd, StringBuilder text, int size);
    [DllImport("user32")] static extern int GetWindowLongW(nint hwnd, int index);
    [DllImport("user32")] static extern nint GetDlgItem(nint hwnd, int id);
    [DllImport("user32")] static extern bool IsWindowVisible(nint hwnd);
    [DllImport("user32")] static extern bool PostMessageW(nint hwnd, uint message, nint w, nint l);

    private static async Task Until(Func<bool> complete, string message)
    {
        var start = Stopwatch.StartNew();
        while (!complete())
        {
            Assert.True(start.Elapsed < TimeSpan.FromSeconds(5), message);
            await Task.Delay(10);
        }
    }

    private static string Text(nint control)
    {
        var text = new StringBuilder(128);
        GetWindowTextW(control, text, text.Capacity);
        return text.ToString();
    }

    [DllImport("user32")]
    static extern nint SendMessageTimeoutW(nint hwnd, uint message, nint w, nint l, uint flags, uint timeout, out nuint result);

    [DllImport("user32")]
    static extern uint GetGuiResources(nint process, uint flags);

    [WindowsFact]
    public async Task ClosingTheOwnerStopsThePumpBeforeDisposal()
    {
        if (!OperatingSystem.IsWindows() || !Environment.Is64BitProcess) return;
        var title = "FRAME " + Guid.NewGuid();
        using var tray = FrameTray.StartTray(new WindowsTray(title, [new("Open", () => { })], null, 0, attachIcon: false));
        var owner = FindWindowW("Static", title);
        Assert.NotEqual(0, owner);
        Assert.True(PostMessageW(owner, 0x10, 0, 0)); // WM_CLOSE
        await Until(() => !tray.IsVisible && FindWindowW("Static", title) == 0, "Closing the owner should stop its tray.");
    }

    [WindowsFact]
    public void MeasureNativeActivationAndCleanup()
    {
        if (!OperatingSystem.IsWindows() || !Environment.Is64BitProcess) return;
        using var process = Process.GetCurrentProcess();
        var title = "FRAME " + Guid.NewGuid();
        var open = new TrayMenuItem("Open", () => { });
        var primary = open with
        {
            Flyout = () => new TrayFlyout("3 items", "Ready", open, new("Review", () => { }))
        };
        using var tray = FrameTray.StartTray(new WindowsTray(title, [primary], null, 0, attachIcon: false));
        var owner = FindWindowW("Static", title);
        Assert.NotEqual(0, owner);
        var output = Environment.GetEnvironmentVariable("FRAME_FLYOUT_RESULTS");
        var count = string.IsNullOrEmpty(output) ? 2 : 101;
        var samples = new List<object>(count);

        // Measure synchronous dispatch through RedrawWindow. Excludes Explorer
        // input routing and DWM presentation. No browser or real accounts.
        void Select() => Assert.NotEqual(0, SendMessageTimeoutW(owner, 0x8001, 0x100020, 0x10401, 2, 5000, out _));
        for (var index = 0; index < count; index++)
        {
            var start = Stopwatch.GetTimestamp();
            Select();
            var elapsed = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
            var popup = FindWindowW("FrameTrayFlyout", title);
            Assert.True(IsWindowVisible(popup));
            Select();
            Assert.Equal(0, FindWindowW("FrameTrayFlyout", title));
            process.Refresh();
            samples.Add(new
            {
                index, activation_ms = elapsed, private_bytes_after_close = process.PrivateMemorySize64,
                gdi = GetGuiResources(process.Handle, 0), user = GetGuiResources(process.Handle, 1)
            });
        }
        if (!string.IsNullOrEmpty(output))
            File.WriteAllLines(output, samples.Select(sample => System.Text.Json.JsonSerializer.Serialize(sample)));
    }

    [WindowsFact]
    public async Task RealPopupRefreshesDismissesAndInvokesTheLatestAction()
    {
        if (!OperatingSystem.IsWindows() || !Environment.Is64BitProcess) return;
        var title = "FRAME " + Guid.NewGuid();
        int invoked = 0, fallback = 0;
        TrayFlyout? snapshot = new("Starting", "", new TrayMenuItem("Wait", () => Interlocked.Add(ref invoked, 100)));
        var primary = new TrayMenuItem("Open", () => Interlocked.Increment(ref fallback))
        {
            Flyout = () => Volatile.Read(ref snapshot)
        };
        // Use real HWNDs, controls, thread and callbacks even on a CI desktop without Explorer.
        using var tray = FrameTray.StartTray(new WindowsTray(title, [primary], null, 0, attachIcon: false));
        var owner = FindWindowW("Static", title);
        Assert.NotEqual(0, owner);
        nint Popup() => FindWindowW("FrameTrayFlyout", title);
        void Click(int code) => Assert.True(PostMessageW(owner, 0x8001, 0x100020, code));

        Click(0x10202);
        Click(0x10400);
        await Until(() => IsWindowVisible(Popup()), "Select should show the popup once.");
        var popup = Popup();
        Assert.True((GetWindowLongW(popup, -16) & 0x80000000) != 0); // WS_POPUP
        Assert.NotEqual(0xc00000, GetWindowLongW(popup, -16) & 0xc00000); // no WS_CAPTION
        Assert.Equal(0x80, GetWindowLongW(popup, -20) & 0x40080); // tool window, no app window
        Assert.Equal("Starting", Text(GetDlgItem(popup, 11)));
        Assert.True(PostMessageW(popup, 0x100, 27, 0));
        await Until(() => Popup() == 0, "Escape should dismiss the popup.");

        Click(0x202);
        await Until(() => IsWindowVisible(Popup()), "Legacy selection should open the popup.");
        Click(0x10401);
        await Until(() => Popup() == 0, "Keyboard selection should toggle the popup.");
        Click(0x10401);
        await Until(() => IsWindowVisible(Popup()), "Keyboard selection should reopen the popup.");
        popup = Popup();
        Volatile.Write(ref snapshot, new TrayFlyout("Ready", "Two items", new TrayMenuItem("Review",
            () => Interlocked.Increment(ref invoked)), new TrayMenuItem("Settings", () => { })));
        tray.RefreshFlyout();
        await Until(() => Text(GetDlgItem(popup, 102)) == "Settings", "Refresh should update in place.");
        Assert.Equal("Ready", Text(GetDlgItem(popup, 11)));
        Assert.True(PostMessageW(GetDlgItem(popup, 101), 0x100, 13, 0));
        await Until(() => Popup() == 0 && Volatile.Read(ref invoked) == 1, "Enter should invoke the refreshed action once.");
        Assert.Equal(0, Volatile.Read(ref fallback));

        Click(0x10400);
        await Until(() => IsWindowVisible(Popup()), "Select should show the updated popup.");
        Volatile.Write(ref snapshot, null);
        tray.RefreshFlyout();
        await Until(() => Popup() == 0, "Null refresh should dismiss the popup.");
        tray.RefreshFlyout();
        Click(0x10400);
        await Until(() => Volatile.Read(ref fallback) == 1, "A null provider result should use the default action.");
        Assert.Equal(0, Popup());
        tray.Dispose();
        tray.RefreshFlyout();
        Assert.Equal(0, FindWindowW("Static", title));
    }

    [WindowsFact]
    public async Task CustomPopupReceivesSignedScreenCoordinatesWithoutOpeningANativePanel()
    {
        if (!OperatingSystem.IsWindows() || !Environment.Is64BitProcess) return;
        var title = "FRAME " + Guid.NewGuid();
        var clicked = new TaskCompletionSource<TrayAnchor>(TaskCreationOptions.RunContinuationsAsynchronously);
        var item = new TrayMenuItem("Open", () => clicked.TrySetCanceled()) { OnFlyoutClick = rect => clicked.TrySetResult(rect) };
        using var tray = FrameTray.StartTray(new WindowsTray(title, [item], null, 0, attachIcon: false));
        var owner = FindWindowW("Static", title);
        Assert.NotEqual(0, owner);
        Assert.True(PostMessageW(owner, 0x8001, 0x64ff83, 0x10400));
        Assert.Equal(new TrayAnchor(-125, 100, -124, 101), await clicked.Task.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.Equal(0, FindWindowW("FrameTrayFlyout", title));
    }

    [WindowsFact(explorer: true)]
    public async Task RegisteredExplorerIconOwnsTheCallbackAndDisposesItsWindow()
    {
        if (!OperatingSystem.IsWindows() || !Environment.Is64BitProcess) return;
        var title = "FRAME " + Guid.NewGuid();
        var clicked = new TaskCompletionSource<TrayAnchor>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var tray = FrameTray.Create(title, [new TrayMenuItem("Open", () => clicked.TrySetCanceled())
        {
            OnFlyoutClick = bounds => clicked.TrySetResult(bounds)
        }]);
        Assert.True(tray.IsVisible); // Registration is contingent on Explorer accepting NIM_ADD.
        var owner = FindWindowW("Static", title);
        Assert.NotEqual(0, owner);
        // Use the actual registered owner. Do not click or move the user's pointer.
        Assert.True(PostMessageW(owner, 0x8001, 0x100020, 0x10401));
        var bounds = await clicked.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.True(bounds.Right > bounds.Left && bounds.Bottom > bounds.Top);
        tray.Dispose();
        Assert.False(tray.IsVisible);
        Assert.Equal(0, FindWindowW("Static", title));
    }
}
