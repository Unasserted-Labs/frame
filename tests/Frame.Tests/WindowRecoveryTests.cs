namespace Frame.Tests;

public class WindowRecoveryTests
{
    private static readonly WindowOptions Page = new("Desktop", new("http://127.0.0.1:5123/"));

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ReplacementClosedDuringAttachmentOnlyClosesTheWindowIfShowSucceeds(bool failed)
    {
        var backend = new Backend();
        new FrameApp(backend).Run(ui =>
        {
            int closed = 0;
            var window = ui.Open("test", Page with { OnClose = CloseBehavior.Hide }, w => w.Bind("alive", () => "yes"));
            window.Closed += () => closed++;
            var failure = new WindowFailure(WindowFailureKind.RendererExited);
            window.Failed += _ => window.Retry();
            window.Dismiss();
            backend.Windows[0].Fail(failure);
            backend.CloseOnShow = true;
            if (failed)
            {
                backend.ShowFailure = new IOException("Attachment rolled back");
                Assert.Throws<IOException>(window.Show);
                Assert.False(window.IsClosed);
                Assert.True(window.IsRetained);
                Assert.Same(failure, window.LastFailure);
                Assert.Equal(0, closed);
                backend.ShowFailure = null;
                backend.CloseOnShow = false;
                window.Show();
                backend.Windows[^1].Load(Page.Source);
                Assert.Single(backend.Windows[^1].Sent);
                window.Close();
            }
            else window.Show();
            Assert.True(window.IsClosed);
            Assert.Equal(1, closed);
            Assert.Equal(0, ui.WindowCount);
        });
    }

    [Theory]
    [InlineData("close")]
    [InlineData("dismiss")]
    [InlineData("quit")]
    public void RetryDuringConfirmationDoesNotApplyApprovalToTheReplacement(string action)
    {
        var backend = new Backend();
        new FrameApp(backend, background: true).Run(ui =>
        {
            var window = ui.Open("test", Page with { OnClose = CloseBehavior.Hide });
            window.Failed += _ => { };
            backend.Windows[0].Fail(new(WindowFailureKind.RendererExited));
            int closes = 0;
            backend.Windows[0].Closed += () => closes++;
            window.Closing += (_, _) => window.Retry();
            if (action == "close") window.Close();
            else if (action == "dismiss") window.Dismiss();
            else ui.Exit();
            Assert.Equal(1, closes);
            Assert.Equal(0, backend.Stops);
            Assert.False(window.IsClosed || window.IsRetained);
            Assert.True(backend.Windows[^1].Visible);
        });
    }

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

    [Theory]
    [InlineData(CloseBehavior.Adaptive, true)]
    [InlineData(CloseBehavior.Suspend, false)]
    [InlineData(CloseBehavior.Hide, true)]
    public void RetryingDismissedWindowWaitsForPresentation(CloseBehavior policy, bool focus)
    {
        var backend = new Backend();
        new FrameApp(backend).Run(ui =>
        {
            var view = ui.Open("status", Page with { OnClose = policy });
            var original = Assert.Single(backend.Windows);
            view.Failed += _ => view.Retry();
            view.Dismiss();
            original.Fail(new(WindowFailureKind.RendererExited));
            view.Retry();
            Assert.True(view.IsRetained);
            Assert.False(original.Visible);
            Assert.Single(backend.Windows);
            if (focus) view.Focus(); else view.Show();
            Assert.False(view.IsRetained);
            Assert.Null(view.LastFailure);
            Assert.Equal(2, backend.Windows.Count);
            Assert.True(backend.Windows[1].Visible);
            Assert.Equal(focus, backend.Windows[1].Focused);
            ui.ReleaseRetainedWindows();
            Assert.False(view.IsClosed);
        });
    }

    [Theory]
    [InlineData(CloseBehavior.Adaptive, true)]
    [InlineData(CloseBehavior.Suspend, false)]
    [InlineData(CloseBehavior.Hide, true)]
    public void FailedAttachmentPreservesDismissalAndPendingRetry(CloseBehavior policy, bool focus)
    {
        var backend = new Backend();
        new FrameApp(backend).Run(ui =>
        {
            var view = ui.Open("status", Page with { OnClose = policy });
            var original = Assert.Single(backend.Windows);
            var failure = new WindowFailure(WindowFailureKind.RendererExited);
            view.Failed += _ => view.Retry();
            view.Dismiss();
            original.Fail(failure);
            backend.ShowFailure = new InvalidOperationException("attach failed");
            Assert.Same(backend.ShowFailure, Assert.Throws<InvalidOperationException>(view.Show));
            Assert.Same(failure, view.LastFailure);
            Assert.True(view.IsRetained);
            Assert.False(original.Visible);
            Assert.False(view.IsClosed);
            // A notification from the failed replacement must no longer affect this window.
            backend.Windows[1].Close();
            Assert.False(view.IsClosed);
            if (!focus)
            {
                ui.ReleaseRetainedWindows();
                Assert.True(view.IsClosed);
                return;
            }
            backend.ShowFailure = null;
            view.Focus();
            Assert.Equal(3, backend.Windows.Count);
            Assert.True(backend.Windows[2].Focused);
            Assert.False(view.IsRetained);
            Assert.Null(view.LastFailure);
        });
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void QueuedExpirySurvivesFailedAttachmentOnly(bool fail)
    {
        using var queue = new System.Collections.Concurrent.BlockingCollection<Action>();
        var backend = new Backend { Dispatch = queue.Add };
        new FrameApp(backend).Run(ui =>
        {
            var view = ui.Open("status", Page with
            {
                OnClose = CloseBehavior.Adaptive, Retention = TimeSpan.FromMilliseconds(1)
            });
            view.Failed += _ => view.Retry();
            view.Dismiss();
            Assert.Single(backend.Windows).Fail(new(WindowFailureKind.RendererExited));
            Assert.True(queue.TryTake(out var expire, TimeSpan.FromSeconds(5)));
            if (fail)
            {
                backend.ShowFailure = new InvalidOperationException("attach failed");
                Assert.Throws<InvalidOperationException>(view.Focus);
            }
            else view.Focus();
            expire();
            Assert.Equal(fail, view.IsClosed);
            Assert.Equal(fail ? 0 : 1, ui.WindowCount);
        });
    }

    [Fact]
    public void RetriedViewCanStillBeEvictedBeforePresentation()
    {
        var backend = new Backend();
        new FrameApp(backend).Run(ui =>
        {
            var view = ui.Open("status", Page with { OnClose = CloseBehavior.Adaptive });
            view.Failed += _ => view.Retry();
            view.Dismiss();
            Assert.Single(backend.Windows).Fail(new(WindowFailureKind.RendererExited));
            ui.ReleaseRetainedWindows();
            Assert.True(view.IsClosed);
            Assert.False(Assert.Single(backend.Windows).Visible);
        });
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
