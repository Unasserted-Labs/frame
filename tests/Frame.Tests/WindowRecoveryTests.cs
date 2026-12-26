namespace Frame.Tests;

public class WindowRecoveryTests
{
    private static readonly WindowOptions Page = new("Desktop", new("http://127.0.0.1:5123/"));

    [Theory]
    [InlineData(WindowFailureKind.RendererExited)]
    [InlineData(WindowFailureKind.Navigation)]
    public void FailedViewIsReplacedWithoutLosingBindingsOrOtherWindows(WindowFailureKind kind)
    {
        var backend = new Backend();
        var code = new FrameApp(backend).Run(app =>
        {
            var sibling = app.Open("other", Page);
            var window = app.Open("main", Page, w => w.Bind("read", () => "ok"));
            var original = backend.Windows.Last();
            int failed = 0, closed = 0, ready = 0;
            window.Failed += failure => { Assert.Equal(kind, failure.Kind); failed++; };
            window.Closed += () => closed++;
            window.Ready += () => ready++;
            Assert.Throws<InvalidOperationException>(window.Retry);
            original.Fail(new(kind));
            original.Fail(new(kind));
            original.Load(Page.Source);
            Assert.Empty(original.Sent);
            Assert.Equal(1, failed);
            Assert.Equal(0, ready);
            window.Retry();
            var current = backend.Windows.Last();
            original.Load(Page.Source);
            Assert.False(original.Visible);
            Assert.Equal(0, closed);
            Assert.Null(window.LastFailure);
            Assert.Same(window, app.Open("main", Page));
            current.Load(Page.Source);
            Assert.Single(current.Sent);
            Assert.Equal(1, ready);
            window.Close();
            Assert.Equal(1, closed);
            Assert.False(sibling.IsClosed);
            Assert.Equal(1, app.WindowCount);
        });
        Assert.Equal(0, code);
    }

    [Fact]
    public void UnhandledFailureClosesOnlyItsWindowAndSignalsExitCode()
    {
        var backend = new Backend();
        var code = new FrameApp(backend).Run(ui =>
        {
            var first = ui.Open("one", Page);
            var second = ui.Open("two", Page);
            backend.Windows[0].Fail(new(WindowFailureKind.Navigation, 503));
            Assert.True(first.IsClosed);
            Assert.Equal(503, first.LastFailure?.HttpStatusCode);
            Assert.False(second.IsClosed);
            Assert.Equal(0, backend.Stops);
        });
        Assert.Equal(1, code);
    }

    [Fact]
    public void RejectInvalidOptionsWithoutOpeningAView()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => (Page with { Storage = (WebStorage)5 }).Validate());
        Assert.Throws<ArgumentOutOfRangeException>(() => (Page with { StartupTimeout = TimeSpan.Zero }).Validate());
        Assert.Equal(WebStorage.Ephemeral, Page.Storage);
    }
}
