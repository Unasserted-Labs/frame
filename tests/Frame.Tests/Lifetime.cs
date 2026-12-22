namespace Frame.Tests;

public class Lifetime
{
    private static readonly WindowOptions Page = new("Sample", new("http://127.0.0.1:8888/"));

    [Fact]
    public void LastWindowCanBeReopenedUntilCancellation()
    {
        var backend = new Backend();
        var app = new FrameApp(backend, true);
        using var token = new CancellationTokenSource();
        app.Run(ui =>
        {
            var a = ui.Open("a", Page);
            var b = ui.Open("b", Page);
            a.Minimize();
            Assert.Same(a, ui.Open("a", Page));
            Assert.True(backend.Windows[0].Focused);
            a.Close();
            b.Close();
            Assert.Equal(0, ui.WindowCount);
            Assert.Throws<ObjectDisposedException>(a.Show);
            Assert.NotSame(a, ui.Open("a", Page));
            Assert.Equal(0, backend.Stops);
            token.Cancel();
            ui.Exit();
            Assert.Equal(1, backend.Stops);
        }, token.Token);
        Assert.False(app.Post(() => { }));
        Assert.Throws<InvalidOperationException>(() => app.Run(_ => { }));
    }

    [Fact]
    public void PreCancelledNeverStarts()
    {
        var app = new FrameApp(new Backend());
        Assert.Throws<OperationCanceledException>(() => app.Run(_ => Assert.Fail(), new(true)));
    }

    [Fact]
    public void AccessRequiresTheLoopAndMultipleWindowsRequireSupport()
    {
        var app = new FrameApp(new Backend { Features = Features.Windows });
        Assert.Throws<InvalidOperationException>(() => app.Open("first", Page));
        app.Run(ui =>
        {
            ui.Open("first", Page);
            Assert.Throws<NotSupportedException>(() => ui.Open("second", Page));
        });
    }
}
