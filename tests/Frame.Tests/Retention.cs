namespace Frame.Tests;

public class Retention
{
    private static readonly WindowOptions Page = new("Window", new("http://127.0.0.1:5050/"));

    [Theory]
    [InlineData(CloseBehavior.Destroy, false, false)]
    [InlineData(CloseBehavior.Hide, true, false)]
    [InlineData(CloseBehavior.Suspend, true, true)]
    [InlineData(CloseBehavior.Adaptive, true, true)]
    public void UserCloseAndExplicitDestructionAreDistinct(CloseBehavior policy, bool retain, bool suspend)
    {
        var backend = new Backend();
        new FrameApp(backend, true).Run(ui =>
        {
            var view = ui.Open("a", Page with { OnClose = policy });
            var native = Assert.Single(backend.Windows);
            native.UserClose();
            Assert.Equal(retain, view.IsRetained);
            Assert.Equal(!retain, view.IsClosed);
            Assert.False(native.Visible);
            Assert.Equal(suspend, native.Suspended);
            if (!retain) return;
            Assert.Same(view, ui.Open("a", Page));
            Assert.True(native.Visible);
            Assert.False(view.IsRetained);
            Assert.False(native.Suspended);
            view.Close();
            Assert.True(view.IsClosed);
        });
    }

    [Fact]
    public void PurgeOnlyClosesDismissedViewsAndAllowsFreshIdentity()
    {
        var backend = new Backend();
        new FrameApp(backend, true).Run(ui =>
        {
            var retained = ui.Open("compact", Page with { OnClose = CloseBehavior.Adaptive });
            var active = ui.Open("main", Page);
            retained.Dismiss();
            retained.Dismiss();
            ui.ReleaseRetainedWindows();
            Assert.True(retained.IsClosed);
            Assert.False(retained.IsRetained);
            Assert.False(active.IsClosed);
            Assert.NotSame(retained, ui.Open("compact", Page));
        });
    }

    [Fact]
    public void PanelCannotBeUsedForBrowserCommands()
    {
        var panel = WindowOptions.ForPanel("Status", new("2 messages", "Open", () => { }));
        var backend = new Backend();
        new FrameApp(backend).Run(ui =>
        {
            Assert.Throws<NotSupportedException>(() => ui.Open("p", panel));
            backend.Features |= Features.StatusPanels;
            var window = ui.Open("p", panel);
            Assert.Throws<NotSupportedException>(() => window.Bind("get", () => "ok"));
            Assert.Throws<ArgumentException>(() => (panel with { Source = Page.Source }).Validate());
        });
    }

    [Fact]
    public void InvalidExpiryRejectedBeforeWindowCreation()
    {
        var options = Page with { OnClose = CloseBehavior.Adaptive, Retention = TimeSpan.Zero };
        Assert.Throws<ArgumentOutOfRangeException>(options.Validate);
    }
}
