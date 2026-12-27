namespace Frame.Tests;

public class ClosingTests
{
    private static readonly WindowOptions Page = new("Notes", new("http://127.0.0.1:5123/"));

    [Theory]
    [InlineData("close")]
    [InlineData("dismiss")]
    [InlineData("quit")]
    public void AReplacementDocumentRequiresFreshConsent(string operation)
    {
        var backend = new Backend();
        new FrameApp(backend, background: true).Run(ui =>
        {
            var w = ui.Open("active", Page with { OnClose = CloseBehavior.Hide });
            var native = Assert.Single(backend.Windows);
            native.Load(Page.Source);
            int checks = 0;
            w.Closing += (_, _) =>
            {
                if (++checks == 1) native.Load(Page.Source);
            };
            Action request = operation switch { "close" => w.Close, "dismiss" => w.Dismiss, _ => ui.Exit };
            request();
            Assert.False(w.IsClosed || w.IsRetained);
            Assert.Equal(0, backend.Stops);
            request();
            Assert.Equal(2, checks);
            Assert.True(w.IsClosed || w.IsRetained || backend.Stops == 1);
        });
    }

    [Fact]
    public void ChangingDocumentBetweenRendererVotesWithdrawsPreviousApproval()
    {
        var backend = new Backend();
        new FrameApp(backend).Run(ui =>
        {
            var renderer = new RendererQuit(ui);
            ui.Open("notes", Page);
            var view = Assert.Single(backend.Windows);
            view.Load(Page.Source);
            Assert.Equal(1L, renderer.Receive(1));
            view.Load(Page.Source);
            Assert.Equal(-2L, renderer.Receive(-2));
            Assert.Equal(SessionQuitState.Running, ui.QuitState);
            Assert.Equal(3L, renderer.Receive(3));
            Assert.Equal(4L, renderer.Receive(-4));
            renderer.Receive(RendererQuit.Abort);
        });
    }

    [Fact]
    public void StateChangeDuringQuitRequiresAnotherDecision()
    {
        var backend = new Backend();
        new FrameApp(backend).Run(ui =>
        {
            int checks = 0;
            var window = ui.Open("task", Page);
            window.Closing += (_, _) =>
            {
                if (++checks == 1) ui.InvalidateQuit();
            };
            ui.Exit();
            Assert.Equal(0, backend.Stops);
            backend.UserQuit();
            Assert.Equal(1, backend.Stops);
        });
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void LastForegroundCloseRechecksConsentAfterQuitting(bool titleBar)
    {
        var backend = new Backend();
        new FrameApp(backend).Run(ui =>
        {
            var view = ui.Open("notes", Page);
            var native = Assert.Single(backend.Windows);
            int checks = 0;
            bool dirty = false;
            view.Closing += (_, request) => request.Cancel = dirty;
            ui.Quitting += (_, _) =>
            {
                if (++checks != 1) return;
                ui.InvalidateQuit();
                dirty = true;
            };
            Action close = titleBar ? native.UserClose : view.Close;
            close();
            Assert.False(view.IsClosed);
            Assert.True(native.Visible);
            dirty = false;
            close();
            Assert.True(view.IsClosed);
            Assert.Equal(2, checks);
        });
    }

    [Theory]
    [InlineData(CloseBehavior.Destroy)]
    [InlineData(CloseBehavior.Hide)]
    [InlineData(CloseBehavior.Adaptive)]
    [InlineData(CloseBehavior.Suspend)]
    public void VetoKeepsTheDocumentUsableAndAllowsAnotherAttempt(CloseBehavior policy)
    {
        var backend = new Backend();
        new FrameApp(backend).Run(ui =>
        {
            var view = ui.Open("notes", Page with { OnClose = policy });
            var native = Assert.Single(backend.Windows);
            var dirty = true;
            var reasons = new List<WindowCloseReason>();
            view.Closing += (sender, request) =>
            {
                Assert.Same(view, sender);
                reasons.Add(request.Reason);
                request.Cancel = dirty;
            };
            native.UserClose();
            Assert.True(native.Visible);
            Assert.False(native.Suspended || view.IsRetained || view.IsClosed);
            view.Focus();
            Assert.True(native.Focused);
            dirty = false;
            view.Dismiss();
            var destroy = policy == CloseBehavior.Destroy;
            var reason = destroy ? WindowCloseReason.Close : WindowCloseReason.Dismiss;
            Assert.Equal([reason, reason], reasons);
            Assert.Equal(destroy, view.IsClosed);
            Assert.Equal(!destroy, view.IsRetained);
        });
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void QuitIsAtomicAcrossActiveAndRetainedWindows(bool nativeRequest)
    {
        var backend = new Backend();
        new FrameApp(backend, background: true).Run(ui =>
        {
            var current = ui.Open("notes", Page);
            var hidden = ui.Open("draft", Page with { OnClose = CloseBehavior.Hide });
            hidden.Dismiss();
            int quits = 0, consulted = 0;
            var dirty = true;
            ui.Quitting += (_, request) => request.Cancel = ++quits == 1;
            current.Closing += (_, request) =>
            {
                Assert.Equal(WindowCloseReason.Quit, request.Reason);
                consulted++;
            };
            hidden.Closing += (_, request) => request.Cancel = dirty;
            void Quit() { if (nativeRequest) backend.UserQuit(); else ui.Exit(); }
            Quit();
            Assert.Equal(0, consulted);
            Quit();
            Assert.Equal(1, consulted);
            Assert.Equal(0, backend.Stops);
            Assert.True(hidden.IsRetained && !current.IsClosed && !hidden.IsClosed);
            Assert.True(ui.Post(current.Focus));
            dirty = false;
            Quit();
            Assert.Equal(3, quits);
            Assert.Equal(2, consulted);
            Assert.Equal(1, backend.Stops);
            Assert.False(ui.Post(current.Focus));
        });
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void LastCloseConsultsAppOnlyWhenItWouldEndTheLoop(bool background)
    {
        var backend = new Backend();
        new FrameApp(backend, background).Run(ui =>
        {
            var view = ui.Open("notes", Page);
            ui.Quitting += (_, request) => request.Cancel = true;
            view.Close();
            Assert.Equal(background, view.IsClosed);
        });
    }

    [Fact]
    public void NestedRequestsAndThrowingHandlersCannotDestroyTheView()
    {
        var backend = new Backend();
        using var lifetime = new CancellationTokenSource();
        new FrameApp(backend).Run(ui =>
        {
            var view = ui.Open("notes", Page);
            var requests = 0;
            view.Closing += (_, _) =>
            {
                ++requests;
                ui.Exit();
                view.Close();
                backend.Windows[0].UserClose();
                throw new InvalidOperationException();
            };
            view.Close();
            Assert.Equal(1, requests);
            Assert.False(view.IsClosed);
            Assert.Equal(0, backend.Stops);
            lifetime.Cancel();
            Assert.Equal(1, backend.Stops);
            Assert.Equal(1, requests);
        }, lifetime.Token);
    }

    [Fact]
    public void QuitDoesNotDiscardANewlyOpenedDocument()
    {
        var backend = new Backend();
        new FrameApp(backend).Run(ui =>
        {
            var view = ui.Open("one", Page);
            view.Closing += (_, _) => ui.Open("two", Page);
            ui.Exit();
            Assert.Equal(2, ui.WindowCount);
            Assert.Equal(0, backend.Stops);
            ui.Exit();
            Assert.Equal(1, backend.Stops);
        });
    }
}
