using System.Collections.Concurrent;
using System.Text.Json;

namespace Frame.Tests;

public class FrontendTimeoutTests
{
    private static readonly WindowOptions Page = new("Desktop", new("http://127.0.0.1:5123/"))
    {
        FrontendTimeout = TimeSpan.FromMilliseconds(1)
    };

    // Hold a real timer callback until the dispatcher has processed the competing event.
    private static Action Next(BlockingCollection<Action> queue)
    {
        Assert.True(queue.TryTake(out var action, TimeSpan.FromSeconds(5)));
        return action;
    }

    private static string Mount(string challenge, int id = 1)
    {
        var token = JsonElement.Parse(challenge).GetProperty("token");
        return JsonSerializer.Serialize(new { v = 1, token, id, command = "usable" });
    }

    [Fact]
    public void DeadlineIsOptionalAndOnlyValidForWebDocuments()
    {
        Assert.Null(new WindowOptions("Default", Page.Source).FrontendTimeout);
        (Page with { FrontendTimeout = TimeSpan.FromDays(1) }).Validate();
        foreach (var invalid in new[] { TimeSpan.Zero, Timeout.InfiniteTimeSpan, TimeSpan.FromHours(25) })
            Assert.Throws<ArgumentOutOfRangeException>(() => (Page with { FrontendTimeout = invalid }).Validate());
        var panel = WindowOptions.ForPanel("Test", new("Ready", "Close", () => { }));
        Assert.Throws<ArgumentException>(() => (panel with { FrontendTimeout = Page.FrontendTimeout }).Validate());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void OnlyALoadedDocumentEndsBrowserStartup(bool loaded)
    {
        using var queue = new BlockingCollection<Action>();
        var backend = new Backend { Dispatch = queue.Add };
        new FrameApp(backend).Run(ui =>
        {
            var window = ui.Open("main", Page with { StartupTimeout = TimeSpan.FromMilliseconds(1) });
            var view = Assert.Single(backend.Windows);
            view.Commit(Page.Source);
            window.MarkFrontendReady();
            var startup = Next(queue);
            if (loaded) view.Finish(Page.Source);
            startup();
            if (loaded)
            {
                Assert.Null(window.LastFailure);
                Next(queue)();
            }
            Assert.Equal(loaded ? WindowFailureKind.FrontendTimeout : WindowFailureKind.StartupTimeout,
                window.LastFailure?.Kind);
        });
    }

    [Fact]
    public void ReloadRequiresAFreshAcknowledgment()
    {
        using var queue = new BlockingCollection<Action>();
        var backend = new Backend { Dispatch = queue.Add };
        var code = new FrameApp(backend).Run(ui =>
        {
            int ready = 0;
            var window = ui.Open("main", Page, w =>
            {
                w.Ready += () => ready++;
                w.Bind("usable", () => { w.MarkFrontendReady(); return "ok"; });
            });
            var view = Assert.Single(backend.Windows);
            view.Load(Page.Source);
            var first = Assert.Single(view.Sent);
            var expire = Next(queue);
            view.Receive(Page.Source, Mount(first));
            view.Receive(Page.Source, Mount(first, 2));
            expire();
            Assert.Null(window.LastFailure);
            Assert.Equal(1, ready);

            view.Load(Page.Source);
            Assert.Equal(2, ready);
            view.Receive(Page.Source, Mount(first, 3));
            Next(queue)();
            Assert.Equal(WindowFailureKind.FrontendTimeout, window.LastFailure?.Kind);
            Assert.True(window.IsClosed);
        });
        Assert.Equal(1, code);
    }

    [Fact]
    public void AHandlerResumingAfterANestedReloadCannotAcknowledgeTheNewPage()
    {
        using var queue = new BlockingCollection<Action>();
        var backend = new Backend { Dispatch = queue.Add };
        backend.Features |= Features.Dialogs;
        new FrameApp(backend).Run(ui =>
        {
            var window = ui.Open("main", Page, w =>
                w.Bind("usable", () =>
                {
                    w.Choose(Picker.File);
                    w.MarkFrontendReady();
                    return null;
                }));
            var view = Assert.Single(backend.Windows);
            view.Load(Page.Source);
            var first = Next(queue);
            view.OnChoose = _ => { view.Load(Page.Source); return null; };
            view.Receive(Page.Source, Mount(view.Sent[0]));
            first();
            Assert.Null(window.LastFailure);
            Next(queue)();
            Assert.Equal(WindowFailureKind.FrontendTimeout, window.LastFailure?.Kind);
        });
    }

    [Fact]
    public void ATimeoutDuringAPickerRevokesTheStillVisibleDocument()
    {
        using var queue = new BlockingCollection<Action>();
        var backend = new Backend { Dispatch = queue.Add };
        backend.Features |= Features.Dialogs;
        new FrameApp(backend).Run(ui =>
        {
            var window = ui.Open("main", Page, w =>
                w.Bind("usable", () => w.Choose(Picker.File)));
            window.Failed += _ => { }; // Defer retry or dismissal.
            var view = Assert.Single(backend.Windows);
            view.Load(Page.Source);
            var challenge = Assert.Single(view.Sent);
            var expire = Next(queue);
            view.OnChoose = _ => { expire(); return "private"; };
            view.Receive(Page.Source, Mount(challenge));
            Assert.False(window.IsClosed);
            Assert.Equal(WindowFailureKind.FrontendTimeout, window.LastFailure?.Kind);
            var revoked = JsonElement.Parse(view.Sent.Last());
            Assert.True(revoked.GetProperty("revoked").GetBoolean());
            Assert.Equal(JsonElement.Parse(challenge).GetProperty("channel").GetGuid(),
                revoked.GetProperty("channel").GetGuid());
            Assert.DoesNotContain(view.Sent, text => text.Contains("private"));
        });
    }

    [Fact]
    public void OnlyACommitRetiresThePreviousDeadline()
    {
        using var queue = new BlockingCollection<Action>();
        var backend = new Backend { Dispatch = queue.Add };
        new FrameApp(backend).Run(ui =>
        {
            var window = ui.Open("main", Page);
            var view = Assert.Single(backend.Windows);
            view.Load(Page.Source);
            var stale = Next(queue);
            view.Commit(Page.Source);
            stale();
            Assert.Null(window.LastFailure);
            view.Finish(Page.Source);
            var current = Next(queue);
            Assert.True(view.Navigate(Page.Source));
            window.MarkFrontendReady();
            view.CancelNavigation(Page.Source);
            Assert.True(view.Navigate(new(Page.Source, "#settings")));
            current();
            Assert.Equal(WindowFailureKind.FrontendTimeout, window.LastFailure?.Kind);
        });
    }

    [Fact]
    public void HiddenTimeoutDefersRetryAndCloseRevokesTheReplacementDeadline()
    {
        using var queue = new BlockingCollection<Action>();
        var backend = new Backend { Dispatch = queue.Add };
        new FrameApp(backend).Run(ui =>
        {
            var window = ui.Open("main", Page with { OnClose = CloseBehavior.Hide });
            window.Failed += failure =>
            {
                Assert.True(ui.CheckAccess);
                Assert.Equal(WindowFailureKind.FrontendTimeout, failure.Kind);
                window.Retry();
            };
            var view = Assert.Single(backend.Windows);
            view.Load(Page.Source);
            window.Dismiss();
            Next(queue)();
            Assert.True(window.IsRetained);
            Assert.Single(backend.Windows);
            window.Show();
            Assert.Null(window.LastFailure);
            Assert.Equal(2, backend.Windows.Count);
            backend.Windows[1].Load(Page.Source);
            var expire = Next(queue);
            window.Close();
            expire();
            Assert.Null(window.LastFailure);
        });
    }
}
