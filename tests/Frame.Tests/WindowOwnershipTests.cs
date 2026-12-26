namespace Frame.Tests;

public class WindowOwnershipTests
{
    private static readonly WindowOptions Page = new("Reader", new("http://127.0.0.1:8080/"));

    [Fact]
    public void NavigationPolicyBelongsToTheLiveWindow()
    {
        var backend = new Backend();
        new FrameApp(backend).Run(ui =>
        {
            var paths = new List<string> { "/library" };
            ui.Open("reader", Page with { AdditionalPaths = paths });
            paths[0] = "/admin";

            var window = Assert.Single(backend.Windows);
            Assert.True(window.Navigate(new Uri(Page.Source, "/library")));
            Assert.False(window.Navigate(new Uri(Page.Source, "/admin")));
        });
    }

    [Fact]
    public void RetainedFlyoutComparesPathsByValueAndRebuildsOnChange()
    {
        var backend = new Backend();
        backend.Features |= Features.WebFlyouts;
        new FrameApp(backend, background: true).Run(ui =>
        {
            var paths = new List<string> { "/library" };
            var flyout = Page with
            {
                AdditionalPaths = paths,
                FlyoutAnchor = (50, 40, 70, 60),
                OnClose = CloseBehavior.Hide
            };
            ui.ToggleFlyout("tray", flyout);
            var original = Assert.Single(backend.Windows);
            original.UserClose();
            ui.ToggleFlyout("tray", flyout with { AdditionalPaths = ["/library"] });
            Assert.Same(original, Assert.Single(backend.Windows));
            Assert.True(original.Visible);

            original.UserClose();
            paths.Clear();
            ui.ToggleFlyout("tray", flyout);
            Assert.NotSame(original, backend.Windows[^1]);
            Assert.False(backend.Windows[^1].Navigate(new Uri(Page.Source, "/library")));
        });
    }

    [Fact]
    public void FailedCloseHandlerCannotStrandAnotherWindowOrDispatcherAccess()
    {
        var app = new FrameApp(new Backend());
        FrameWindow? retained = null;
        var error = Assert.Throws<AggregateException>(() => app.Run(ui =>
        {
            ui.Open("first", Page).Closed += () => throw new ApplicationException("Test handler");
            retained = ui.Open("second", Page with { OnClose = CloseBehavior.Adaptive });
            retained.Dismiss();
        }));
        Assert.IsType<ApplicationException>(Assert.Single(error.InnerExceptions));
        Assert.False(app.CheckAccess);
        Assert.NotNull(retained);
        Assert.True(retained.IsClosed);
        Assert.False(retained.IsRetained);
    }
}
