using System.Collections.Concurrent;
using System.Text.Json;

namespace Frame.Tests;

public class WindowSetupTests
{
    private static readonly WindowOptions Page = new("Preview", new("http://127.0.0.1:8080/"));

    private static void Configure(FrameWindow window)
    {
        window.FullScreen(true);
        window.SetZoom(300);
        window.Resize(800, 600);
    }

    [Fact]
    public void OnlyFinalRequestsRunAfterAttachmentAndBeforeOpenReturns()
    {
        var calls = new List<string>();
        var backend = new Backend { OnPresentation = (_, call) => calls.Add(call) };
        new FrameApp(backend).Run(ui =>
        {
            var window = ui.Open("main", Page, w =>
            {
                w.Resize(640, 480);
                w.SetZoom(100);
                w.FullScreen(false);
                w.Show();
                Configure(w);
                Assert.Empty(calls);
            });
            Assert.Equal(["show", "size 800x600", "zoom 200", "full True"], calls);

            calls.Clear();
            window.FullScreen(false);
            window.SetZoom(10);
            window.Resize(900, 700);
            window.Show();
            Assert.Equal(["full False", "zoom 50", "size 900x700", "show"], calls);

            calls.Clear();
            window.Failed += _ => window.Retry();
            backend.Windows[0].Fail(new(WindowFailureKind.RendererExited));
            Assert.Equal(["show", "size 900x700", "zoom 50", "full False"], calls);
        });
    }

    [Fact]
    public void SynchronousReadyCanSupersedeSetup()
    {
        var calls = new List<string>();
        var backend = new Backend
        {
            OnPresentation = (native, call) =>
            {
                calls.Add(call);
                if (call == "show") native.Load(Page.Source);
            }
        };
        new FrameApp(backend).Run(ui =>
        {
            ui.Open("main", Page, window =>
            {
                Configure(window);
                window.Ready += () => window.SetZoom(125);
            });
            Assert.Equal(["show", "zoom 125", "size 800x600", "full True"], calls);
        });
    }

    [Fact]
    public void CancelledOrFailedConfigurationCannotPresentOrAffectTheNextWindow()
    {
        var calls = new List<string>();
        var backend = new Backend { OnPresentation = (_, call) => calls.Add(call) };
        new FrameApp(backend, background: true).Run(ui =>
        {
            ui.Open("main", Page, window => { Configure(window); window.Close(); });
            Assert.Throws<IOException>(() => ui.Open("main", Page, window =>
            {
                Configure(window);
                throw new IOException();
            }));
            Assert.Empty(calls);
            ui.Open("main", Page);
            Assert.Equal(["show"], calls);
        });
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void NativeCloseStopsRemainingSetup(bool retry)
    {
        var calls = new List<string>();
        var backend = new Backend();
        new FrameApp(backend).Run(ui =>
        {
            var original = retry ? ui.Open("main", Page, Configure) : null;
            backend.OnPresentation = (native, call) =>
            {
                calls.Add(call);
                if (call == "size 800x600") native.Close();
            };
            if (original != null)
            {
                original.Failed += _ => original.Retry();
                backend.Windows[0].Fail(new(WindowFailureKind.RendererExited));
            }
            else ui.Open("main", Page, Configure);
            Assert.Equal(["show", "size 800x600"], calls);
            Assert.Equal(0, ui.WindowCount);
        });
    }

    [Fact]
    public void FailureDuringShowLeavesSetupForTheReplacement()
    {
        var calls = new List<string>();
        var backend = new Backend
        {
            OnPresentation = (native, call) =>
            {
                calls.Add(call);
                if (calls.Count == 1) native.Fail(new(WindowFailureKind.WebView));
            }
        };
        new FrameApp(backend).Run(ui =>
        {
            var window = ui.Open("main", Page, w =>
            {
                Configure(w);
                w.Failed += _ => { };
            });
            Assert.Equal(["show"], calls);
            window.Retry();
            Assert.Equal(["show", "show", "size 800x600", "zoom 200", "full True"], calls);
        });
    }

    [Fact]
    public void RejectedSetupClosesOnlyTheNewViewAndAllowsAnotherAttempt()
    {
        var backend = new Backend();
        new FrameApp(backend).Run(ui =>
        {
            var window = ui.Open("main", Page, Configure);
            var failure = new WindowFailure(WindowFailureKind.Navigation);
            window.Failed += _ => { };
            backend.Windows[0].Fail(failure);
            backend.OnPresentation = (_, call) =>
            {
                if (call == "zoom 200") throw new NotSupportedException();
            };
            Assert.Throws<NotSupportedException>(() => ui.Open("other", Page, Configure));
            Assert.Throws<NotSupportedException>(window.Retry);
            Assert.Same(failure, window.LastFailure);
            Assert.Equal(1, ui.WindowCount);
            Assert.True(backend.Windows[0].Visible);
            Assert.False(backend.Windows[1].Visible);
            Assert.False(backend.Windows[2].Visible);

            backend.OnPresentation = null;
            window.Retry();
            Assert.Null(window.LastFailure);
            Assert.False(backend.Windows[0].Visible);
            Assert.True(backend.Windows[3].Visible);
        });
    }

    [Fact]
    public void RejectedSetupRetiresTheLoadedDocumentAndKeepsTheNextStartupDeadline()
    {
        using var queue = new BlockingCollection<Action>();
        using var started = new ManualResetEventSlim();
        using var cancelled = new ManualResetEventSlim();
        var backend = new Backend { Dispatch = queue.Add };
        var wait = TimeSpan.FromSeconds(5);
        new FrameApp(backend).Run(ui =>
        {
            var options = Page with { StartupTimeout = TimeSpan.FromMilliseconds(1) };
            var window = ui.Open("main", options, w =>
            {
                w.SetZoom(125);
                w.Failed += _ => { };
                w.BindAsync("wait", BridgeJson.Default.Int32, BridgeJson.Default.Int32, async (value, ct) =>
                {
                    started.Set();
                    try { await Task.Delay(Timeout.Infinite, ct); }
                    finally { cancelled.Set(); }
                    return value;
                });
            });
            backend.Windows[0].Fail(new(WindowFailureKind.Navigation));
            backend.OnPresentation = (view, call) =>
            {
                if (call == "zoom 125") throw new NotSupportedException();
                if (call != "show") return;
                view.Load(Page.Source);
                var token = JsonElement.Parse(Assert.Single(view.Sent)).GetProperty("token");
                view.Receive(Page.Source, JsonSerializer.Serialize(new
                {
                    v = 2, token, id = 1, command = "wait", payload = 1, timeoutMs = 30000
                }));
                Assert.True(started.Wait(wait));
            };
            Assert.Throws<NotSupportedException>(window.Retry);
            Assert.True(cancelled.Wait(wait));

            backend.OnPresentation = null;
            window.Retry();
            Assert.False(window.TryEmit("stale", 1, BridgeJson.Default.Int32));
            backend.Windows[^1].Commit(Page.Source);
            // Drain cancelled command callbacks and stale timers as well.
            while (window.LastFailure == null)
            {
                Assert.True(queue.TryTake(out var next, wait));
                next();
            }
            Assert.Equal(WindowFailureKind.StartupTimeout, window.LastFailure.Kind);
        });
    }

    [Fact]
    public void DeferralStillRequiresDispatcherAccessAndAnOpenWindow()
    {
        var calls = new List<string>();
        var backend = new Backend { OnPresentation = (_, call) => calls.Add(call) };
        new FrameApp(backend).Run(ui =>
        {
            var window = ui.Open("main", Page, w =>
            {
                var errors = new List<Exception?>();
                var worker = new Thread(() =>
                {
                    errors.Add(Record.Exception(() => w.Resize(800, 600)));
                    errors.Add(Record.Exception(() => w.SetZoom(125)));
                    errors.Add(Record.Exception(() => w.FullScreen(true)));
                });
                worker.Start();
                worker.Join();
                Assert.All(errors, error => Assert.IsType<InvalidOperationException>(error));
            });
            window.Close();
            Assert.Throws<ObjectDisposedException>(() => window.Resize(800, 600));
            Assert.Throws<ObjectDisposedException>(() => window.SetZoom(125));
            Assert.Throws<ObjectDisposedException>(() => window.FullScreen(true));
            Assert.Equal(["show"], calls);
        });
    }
}
