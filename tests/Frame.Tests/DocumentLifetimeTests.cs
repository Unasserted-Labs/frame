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
    public void StoppingAProvisionalNavigationPreservesTheOriginalPageAndReplayCounter()
    {
        var backend = new Backend();
        new FrameApp(backend).Run(ui =>
        {
            int ready = 0, calls = 0;
            var window = ui.Open("main", new("Test", Page) { AdditionalPaths = ["/slow"] },
                w => w.Bind("read", () => (++calls).ToString()));
            window.Ready += () => ready++;
            var view = Assert.Single(backend.Windows);
            bool Send() => window.TryEmit("active", 1, BridgeJson.Default.Int32);
            var original = new Uri(Page, "#first");
            var slow = new Uri(Page, "/slow");
            view.Load(original);
            var proof = Assert.Single(view.Sent);
            view.Receive(original, Request(proof));
            Assert.True(view.Navigate(slow));
            Assert.False(view.Navigate(new(Page, "/denied")));
            view.CancelNavigation(slow); // The destination isn't the surviving page.
            view.CancelNavigation(new(Page, "#other"));
            view.CancelNavigation(new("http://127.0.0.1:9000/"));
            Assert.Equal(4, view.Sent.Count);
            Assert.All(view.Sent.Skip(2), item =>
            {
                using var envelope = JsonDocument.Parse(item);
                Assert.Equal(3, envelope.RootElement.GetPropertyCount());
                Assert.NotEqual(Guid.Empty, envelope.RootElement.GetProperty("confirm").GetGuid());
                Assert.False(envelope.RootElement.TryGetProperty("token", out _));
            });
            Assert.False(Send());
            view.Receive(original, Request(proof, 2));
            view.Receive(slow, Request(proof, 2)); // GTK can report the provisional URI after a redirect.
            Assert.Equal(1, calls);

            view.CancelNavigation(original);
            view.Receive(original, Request(proof)); // Replayed id.
            Assert.Equal(1, calls);
            Assert.Equal(1, ready);
            Assert.Equal(5, view.Sent.Count);
            AssertCancellation(view.Sent.First(), view.Sent.Last());
            Assert.True(Send());
            using var challenge = JsonDocument.Parse(proof);
            using var message = JsonDocument.Parse(view.Sent.Last());
            Assert.Equal(challenge.RootElement.GetProperty("channel").GetGuid(),
                message.RootElement.GetProperty("channel").GetGuid());
            view.Receive(original, Request(proof, 2));
            Assert.Equal(2, calls);
        });
    }

    [Fact]
    public void HistoryRouteThenFragmentRequiresAuthenticatedTransitionAtTheAllowedDestination()
    {
        var backend = new Backend();
        new FrameApp(backend).Run(ui =>
        {
            int calls = 0;
            var window = ui.Open("main", new("Test", Page) { AdditionalPaths = ["/jobs"] },
                w => w.Bind("read", () => (++calls).ToString()));
            var view = Assert.Single(backend.Windows);
            view.Load(Page);
            var initial = Assert.Single(view.Sent);
            var token = JsonSerializer.Deserialize<JsonElement>(initial).GetProperty("token").GetString();
            var target = new Uri(Page, "/jobs#details");
            string Changed(string? proof) => JsonSerializer.Serialize(new { v = 1, id = 1, token = proof, hashChanged = true });
            Assert.True(view.Navigate(target));
            view.Receive(target, Request(initial));
            view.Receive(Page, Changed(token));
            view.Receive(target, Changed("invalid"));
            Assert.False(window.TryEmit("active", 1, BridgeJson.Default.Int32));
            view.Receive(target, Changed(token));
            Assert.True(window.TryEmit("active", 1, BridgeJson.Default.Int32));
            view.Receive(target, Request(initial));
            Assert.Equal(0, calls);
            view.Receive(target, Request(initial, 2));
            Assert.Equal(1, calls);
        });
    }

    [Fact]
    public void UnannouncedHistoryRouteNeedsLiveProofAfterTheLatestCancellation()
    {
        var backend = new Backend();
        new FrameApp(backend).Run(ui =>
        {
            int calls = 0;
            var window = ui.Open("main", new("Test", Page) { AdditionalPaths = ["/jobs", "/slow"] },
                w => w.Bind("read", () => (++calls).ToString()));
            var view = Assert.Single(backend.Windows);
            var route = new Uri(Page, "/jobs");
            var slow = new Uri(Page, "/slow");
            view.Load(Page);
            var initial = Assert.Single(view.Sent);
            using var challenge = JsonDocument.Parse(initial);
            var token = challenge.RootElement.GetProperty("token").GetString();
            string Proof(string? key, Guid confirm) => JsonSerializer.Serialize(new { v = 1, id = 2, token = key, confirm });
            bool Send() => window.TryEmit("active", 1, BridgeJson.Default.Int32);
            view.Receive(Page, Request(initial));
            Assert.True(view.Navigate(slow));
            view.CancelNavigation(route);
            var stale = JsonSerializer.Deserialize<JsonElement>(view.Sent.Last()).GetProperty("confirm").GetGuid();
            Assert.True(view.Navigate(slow));
            view.Receive(route, Proof(token, stale));
            Assert.False(Send());
            view.CancelNavigation(route);
            var current = JsonSerializer.Deserialize<JsonElement>(view.Sent.Last()).GetProperty("confirm").GetGuid();
            Assert.NotEqual(stale, current);
            view.Receive(route, Proof(token, stale));
            view.Receive(route, Proof("invalid", current));
            view.Receive(new(Page, "/denied"), Proof(token, current));
            view.Receive(route, Request(initial, 2));
            Assert.Equal(1, calls);
            Assert.False(Send());
            view.Receive(route, Proof(token, current));
            AssertCancellation(initial, view.Sent.Last());
            Assert.True(Send());
            view.Receive(route, Request(initial, 2));
            Assert.Equal(1, calls);
            view.Receive(route, Request(initial, 3));
            Assert.Equal(2, calls);
        });
    }

    [Fact]
    public void LateCancellationCannotAuthorizeACommittedOrFailedDocument()
    {
        var backend = new Backend();
        new FrameApp(backend).Run(ui =>
        {
            int calls = 0;
            var window = ui.Open("main", new("Test", Page), w => w.Bind("read", () => (++calls).ToString()));
            window.Failed += _ => { };
            var view = Assert.Single(backend.Windows);
            view.Load(Page);
            var proof = Assert.Single(view.Sent);
            Assert.True(view.Navigate(Page));
            view.Commit(Page);
            view.CancelNavigation(Page);
            view.Receive(Page, Request(proof));
            Assert.False(window.TryEmit("active", 1, BridgeJson.Default.Int32));
            Assert.Single(view.Sent);
            view.Finish(Page);
            view.Receive(Page, Request(proof));
            var replacement = view.Sent.Last();
            Assert.True(view.Navigate(Page));
            view.Fail(new(WindowFailureKind.Navigation));
            view.CancelNavigation(Page);
            view.Receive(Page, Request(replacement));
            Assert.False(window.TryEmit("active", 1, BridgeJson.Default.Int32));
            Assert.Equal(0, calls);
            Assert.Equal(2, view.Sent.Count);
        });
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
            Assert.Equal(3, view.Sent.Count);
            AssertCancellation(proof, view.Sent.Last());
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
            Assert.Equal(2, view.Sent.Count);
            AssertCancellation(view.Sent.First(), view.Sent.Last());
        });
    }

    private static void AssertCancellation(string challenge, string message)
    {
        using var before = JsonDocument.Parse(challenge);
        using var after = JsonDocument.Parse(message);
        var data = after.RootElement;
        Assert.Equal(3, data.GetPropertyCount());
        Assert.Equal(1, data.GetProperty("v").GetInt32());
        Assert.Equal(before.RootElement.GetProperty("channel").GetGuid(), data.GetProperty("channel").GetGuid());
        Assert.Equal(1, data.GetProperty("cancelThrough").GetInt32());
    }
}
