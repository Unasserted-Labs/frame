namespace Frame.Tests;

public class MacTrayTests
{
    [Fact]
    public void FailedRefreshRevokesPreviousActionsAndLaterActivationsStillWork()
    {
        int snapshots = 0, clicks = 0;
        var item = new TrayMenuItem("Open", () => clicks++);
        using var tray = new MacTray("Test", [item with
        {
            Flyout = () => ++snapshots == 2 ? throw new InvalidOperationException() : new("Ready", "", item)
        }], "T");
        tray.Receive(["activate", "10", "0", "30", "24"]);
        tray.Receive(["refresh", "1"]);
        tray.Receive(["action", "1", "0"]);
        Assert.Equal(0, clicks);
        tray.Receive(["activate", "10", "0", "30", "24"]);
        tray.Receive(["action", "2", "0"]);
        Assert.Equal(1, clicks);
    }

    [Fact]
    public void DisposingFromCheckStateSkipsSubsequentCallbacks()
    {
        int checks = 0;
        MacTray? owner = null;
        var item = new TrayMenuItem("Open", () => { });
        using var tray = owner = new MacTray("Test", [
            item with { IsChecked = () => { owner!.Dispose(); return true; } },
            item with { IsChecked = () => ++checks > 0 }
        ], "T");
        tray.Receive(["menu"]);
        Assert.Equal(0, checks);
    }

    [Fact]
    public void ActionsBelongToOneSnapshotAndRunAtMostOnce()
    {
        int old = 0, updated = 0, fallback = 0;
        TrayFlyout? card = new("Starting", "", new TrayMenuItem("Wait", () => old++));
        var first = new TrayMenuItem("Main", () => fallback++) { Flyout = () => card };
        using var tray = new MacTray("Test", [first], "T");
        tray.Receive(["activate", "10", "0", "30", "24"]);
        card = new("Ready", "", new TrayMenuItem("Open", () => updated++));
        tray.Receive(["refresh", "1"]);
        card.Actions[0] = new("Replaced", () => old++);
        tray.Receive(["action", "1", "0"]);
        tray.Receive(["closed", "1"]);
        tray.Receive(["action", "2", "0"]);
        tray.Receive(["action", "2", "0"]);
        Assert.Equal(0, old);
        Assert.Equal(1, updated);
        card = null;
        tray.Receive(["activate", "10", "0", "30", "24"]);
        Assert.Equal(1, fallback);
    }

    [Fact]
    public void ClosingOrRefreshingToNullRevokesActions()
    {
        int invoked = 0;
        var item = new TrayMenuItem("Open", () => invoked++);
        TrayFlyout? card = new("Ready", "", item);
        using var tray = new MacTray("Test", [item with { Flyout = () => card }], "T");
        tray.Receive(["activate", "10", "0", "30", "24"]);
        tray.Receive(["closed", "1"]);
        tray.Receive(["action", "1", "0"]);
        tray.Receive(["activate", "10", "0", "30", "24"]);
        card = null;
        tray.Receive(["refresh", "2"]);
        tray.Receive(["action", "2", "0"]);
        Assert.Equal(0, invoked);
    }

    [Fact]
    public void MenuAndWebActivationAreDistinctAndStopOnDispose()
    {
        int opened = 0;
        var anchors = new List<TrayAnchor>();
        var item = new TrayMenuItem("Open", () => opened++) { OnFlyoutClick = anchors.Add };
        using var tray = new MacTray("Test", [item], "T");
        tray.Receive(["activate", "-200", "-100", "-150", "-78"]);
        tray.Receive(["invoke", "0"]);
        tray.Dispose();
        tray.Receive(["invoke", "0"]);
        tray.Receive(["activate", "0", "0", "22", "24"]);
        Assert.Equal(1, opened);
        Assert.Equal(new TrayAnchor(-200, -100, -150, -78), Assert.Single(anchors));
    }
}
