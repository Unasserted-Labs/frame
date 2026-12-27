namespace Frame.Tests;

public class WebFlyouts
{
    static readonly WindowOptions Page = new("Status", new("http://127.0.0.1:5000/tray"), 360, 280)
    {
        FlyoutAnchor = (-200, 100, -180, 120)
    };

    [Fact]
    public void RejectsUnsupportedProvidersAndInvalidAnchors()
    {
        var app = new FrameApp(new Backend(), background: true);
        app.Run(ui => Assert.Throws<NotSupportedException>(() => ui.ToggleFlyout("tray", Page)));
        Assert.Throws<ArgumentException>(() => (Page with { FlyoutAnchor = (0, 0, 0, 2) }).Validate());
        Assert.Throws<ArgumentException>(() => (Page with { Position = (0, 0) }).Validate());
        Assert.Throws<ArgumentException>(() => (Page with { Source = new("https://example.org/") }).Validate());
        Assert.Throws<ArgumentException>(() => (WindowOptions.ForPanel("Status", new("ok", "Go", () => { }))
            with { FlyoutAnchor = Page.FlyoutAnchor }).Validate());
    }

    [Fact]
    public void TogglesIndependentlyAndEvictsMovedOrChangedDocuments()
    {
        var backend = new Backend();
        backend.Features |= Features.WebFlyouts;
        var app = new FrameApp(backend, background: true);
        app.Run(ui =>
        {
            var main = ui.Open("main", Page with { FlyoutAnchor = null });
            Assert.Throws<InvalidOperationException>(() => ui.ToggleFlyout("main", Page));
            ui.ToggleFlyout("tray", Page);
            Assert.Equal(2, ui.WindowCount);
            ui.ToggleFlyout("tray", Page);
            Assert.Equal(1, ui.WindowCount);
            var cached = Page with { OnClose = CloseBehavior.Suspend };
            ui.ToggleFlyout("tray", cached);
            var view = backend.Windows[^1];
            view.UserClose();
            Assert.True(view.Suspended);
            ui.ToggleFlyout("tray", cached);
            Assert.Same(view, backend.Windows[^1]);
            Assert.True(view.Visible);
            view.UserClose();
            var moved = cached with { FlyoutAnchor = (40, 40, 60, 60) };
            ui.ToggleFlyout("tray", moved);
            Assert.NotSame(view, backend.Windows[^1]);
            view = backend.Windows[^1];
            view.UserClose();
            ui.ToggleFlyout("tray", moved with { Source = new(Page.Source, "#different") });
            Assert.NotSame(view, backend.Windows[^1]);
            Assert.False(main.IsClosed);
        });
    }
}
