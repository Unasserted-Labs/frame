using System.Text.Json;

namespace Frame.Tests;

public class DocumentLifetimeTests
{
    static readonly Uri Page = new("http://127.0.0.1:8080/");

    static string Request(string challenge, int id = 1)
    {
        using var data = JsonDocument.Parse(challenge);
        return JsonSerializer.Serialize(new { v = 1, id, token = data.RootElement.GetProperty("token"), command = "read" });
    }

    [Fact]
    public void CancelledRedirectDoesNotReplayReadyOrResetRequestIds()
    {
        var backend = new Backend();
        new FrameApp(backend).Run(ui =>
        {
            int ready = 0, calls = 0;
            var window = ui.Open("main", new("Test", Page), w => w.Bind("read", () => (++calls).ToString()));
            window.Ready += () => ready++;
            var view = backend.Windows.Single();
            view.Load(Page);
            var proof = Assert.Single(view.Sent);
            view.Receive(Page, Request(proof));
            Assert.True(view.Navigate(new(Page, "?next")));
            view.Receive(Page, Request(proof, 2));
            Assert.False(view.Navigate(new("http://127.0.0.1:9000/")));
            view.Finish(Page); // WebKitGTK reports completion for the original page.
            Assert.Equal(1, ready);
            Assert.Equal(2, view.Sent.Count);
            view.Receive(Page, Request(proof));
            Assert.Equal(1, calls);
            view.Receive(Page, Request(proof, 2));
            Assert.Equal(2, calls);
        });
    }

    [Fact]
    public void HashNavigationPreservesThePageButCommitRevokesItsChallenge()
    {
        var backend = new Backend();
        new FrameApp(backend).Run(ui =>
        {
            int calls = 0;
            ui.Open("main", new("Test", Page), w => w.Bind("read", () => (++calls).ToString()));
            var view = backend.Windows.Single();
            view.Load(Page);
            var proof = Assert.Single(view.Sent);
            Assert.True(view.Navigate(new(Page, "#first")));
            Assert.True(view.Navigate(Page));
            view.Receive(Page, Request(proof));
            var anchor = new Uri(Page, "?tab=two#item");
            Assert.True(view.Navigate(anchor));
            view.Receive(anchor, Request(proof, 2));
            Assert.Equal(2, calls);
            view.Commit(Page);
            view.Receive(Page, Request(proof, 3));
            view.Finish(Page);
            view.Receive(Page, Request(proof, 3));
            Assert.Equal(2, calls);
            view.Receive(Page, Request(view.Sent.Last()));
            Assert.Equal(3, calls);
        });
    }

    [Fact]
    public void NestedNavigationCannotDeliverAStalePickerResultEvenIfRedirectIsCancelled()
    {
        var backend = new Backend();
        new FrameApp(backend).Run(ui =>
        {
            ui.Open("main", new("Test", Page), w => w.Bind("read", () =>
            {
                var view = backend.Windows.Single();
                view.Navigate(Page);
                view.Navigate(new(Page, "/denied"));
                view.Finish(Page);
                return "private";
            }));
            var view = backend.Windows.Single();
            view.Load(Page);
            view.Receive(Page, Request(Assert.Single(view.Sent)));
            Assert.Single(view.Sent);
        });
    }
}
