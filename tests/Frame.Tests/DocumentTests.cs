using System.Text.Json;

namespace Frame.Tests;

public class DocumentTests
{
    private static readonly Uri Page = new("http://127.0.0.1:8080/");

    [Fact]
    public void DeveloperToolsAreOptInForWebWindowsAndDoNotEnableMessaging()
    {
        var options = new WindowOptions("Demo", Page);
        Assert.False(options.EnableDeveloperTools);
        var panel = WindowOptions.ForPanel("Status", new("Ready", "OK", () => { })) with { EnableDeveloperTools = true };
        Assert.Throws<ArgumentException>(panel.Validate);

        var backend = new Backend();
        new FrameApp(backend).Run(ui =>
        {
            ui.Open("inspect", options with { EnableDeveloperTools = true });
            var view = Assert.Single(backend.Windows);
            view.Load(Page);
            Assert.Empty(view.Sent);
            Assert.False(view.Navigate(new(Page, "/other")));
        });
    }

    private static (NativeWindow, NativeDispatcher, List<string>) QueuedWindow()
    {
        var backend = new NativeBackend("Test", false, () => true);
        backend.Dispatcher.Start();
        var native = new NativeWindow(backend, 1, new("Demo", Page));
        List<string> delivered = [];
        native.Message += (_, message) => delivered.Add(message);
        return (native, backend.Dispatcher, delivered);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void NavigationVetoPreservesAQueuedCommandWithoutRetry(bool throws)
    {
        var (native, dispatcher, delivered) = QueuedWindow();
        native.Navigating += target => throws ? throw new InvalidOperationException() : target == Page;

        Assert.Equal(1, native.OnEvent(HostEvent.Message, Page.AbsoluteUri, "once"));
        Assert.Equal(0, native.OnEvent(HostEvent.Navigating, new Uri(Page, "/denied").AbsoluteUri, null));
        Assert.Empty(delivered);
        dispatcher.Dispatch();
        Assert.Equal(["once"], delivered);
    }

    [Fact]
    public void ApprovedNavigationAndCancellationEachInvalidateOlderQueuedMessages()
    {
        var (native, dispatcher, delivered) = QueuedWindow();
        native.Navigating += _ => true;
        void Queue(string message) => Assert.Equal(1, native.OnEvent(HostEvent.Message, Page.AbsoluteUri, message));

        Queue("before");
        Assert.Equal(1, native.OnEvent(HostEvent.Navigating, Page.AbsoluteUri, null));
        dispatcher.Dispatch();
        Assert.Empty(delivered);
        Queue("during");
        Assert.Equal(1, native.OnEvent(HostEvent.NavigationCancelled, Page.AbsoluteUri, null));
        Queue("after");
        dispatcher.Dispatch();
        Assert.Equal(["after"], delivered);
    }

    [Fact]
    public void NestedCommitSupersedesAnOutstandingNavigationDecision()
    {
        var (native, dispatcher, delivered) = QueuedWindow();
        native.Navigating += _ =>
        {
            native.OnEvent(HostEvent.Loading, Page.AbsoluteUri, null);
            native.OnEvent(HostEvent.Loaded, Page.AbsoluteUri, null);
            native.OnEvent(HostEvent.Message, Page.AbsoluteUri, "current");
            return true;
        };

        Assert.Equal(1, native.OnEvent(HostEvent.Message, Page.AbsoluteUri, "old"));
        Assert.Equal(0, native.OnEvent(HostEvent.Navigating, Page.AbsoluteUri, null));
        dispatcher.Dispatch();
        Assert.Equal(["current"], delivered);
    }

    [Fact]
    public void RepeatedAnchorCheckEnforcesPolicyWithoutStartingNavigation()
    {
        var native = new NativeWindow(new NativeBackend("Test", false), 1, new("Demo", Page));
        var navigations = 0;
        native.Navigating += _ => { navigations++; return true; };
        var anchor = new Uri(Page, "#section").AbsoluteUri;
        Assert.Equal(1, native.OnEvent(HostEvent.CheckDocument, anchor, null));
        Assert.Equal(0, native.OnEvent(HostEvent.CheckDocument, new Uri(Page, "/denied#section").AbsoluteUri, null));
        Assert.Equal(0, navigations);
        Assert.Equal(1, native.OnEvent(HostEvent.Navigating, anchor, null));
        Assert.Equal(1, navigations);
    }

    [Fact]
    public void ReloadOfTheSameAnchorBlocksMessagesAndReplacesTheChallenge()
    {
        var backend = new Backend();
        new FrameApp(backend).Run(ui =>
        {
            var calls = 0;
            ui.Open("test", new("Demo", Page), w => w.Bind("read", () => (++calls).ToString()));
            var native = Assert.Single(backend.Windows);
            var anchor = new Uri(Page, "#section");
            native.Load(anchor);
            var old = Request(native);
            Assert.True(native.Navigate(anchor));
            native.Receive(anchor, old);
            native.Commit(anchor);
            native.Receive(anchor, old);
            native.Finish(anchor);
            native.Receive(anchor, old);
            Assert.Equal(0, calls);
            native.Receive(anchor, Request(native));
            Assert.Equal(1, calls);
        });
    }

    [Theory]
    [InlineData("http://127.0.0.1:8888/")]
    [InlineData("http://127.0.0.1:8080/api/private")]
    [InlineData("https://127.0.0.1:8080/")]
    [InlineData("http://user@127.0.0.1:8080/")]
    [InlineData("file:///tmp/other")]
    [InlineData("javascript:alert(1)")]
    public void DenyForeignNavigationRedirectAndUntrustedSenders(string url)
    {
        var backend = new Backend();
        new FrameApp(backend).Run(ui =>
        {
            var calls = 0;
            var window = ui.Open("test", new("Demo", Page), w => w.Bind("read", () => { calls++; return "value"; }));
            var native = backend.Windows.Single();
            Assert.True(native.Navigate(Page));
            native.Load(Page);
            var request = Request(native);
            Assert.False(native.Navigate(new(url)));
            native.Receive(new(url), request);
            foreach (var bad in new[] { "null", "{", "[]", "expand", new string('x', 513),
                request.Replace("read", "e-xc"), request.Replace("token", "bad"), request.Replace("{", "{\"id\":1,") })
                native.Receive(Page, bad);
            Assert.Equal(0, calls);
            native.Receive(Page, request);
            native.Receive(Page, request);
            Assert.Equal(1, calls);
            Assert.Contains("value", native.Sent.Last());
            native.Load(Page);
            native.Receive(Page, request);
            window.Close();
            native.Receive(Page, Request(native));
            Assert.Equal(1, calls);
        });
    }

    [Fact]
    public void DialogResultCannotFollowNavigationAndPopupCannotCreateAWindow()
    {
        var backend = new Backend();
        new FrameApp(backend).Run(ui =>
        {
            var external = new List<Uri>();
            ui.Open("a", new("Demo", Page) { ExternalLink = external.Add }, w =>
                w.Bind("read", () => { backend.Windows.Single().Navigate(Page); return "private"; }));
            var native = backend.Windows.Single();
            native.Load(Page);
            native.Receive(Page, Request(native));
            Assert.Single(native.Sent);
            native.Load(Page);
            native.Open(new("javascript:alert(1)"));
            native.Open(new("https://example.org/"));
            Assert.Single(external);
            Assert.Single(backend.Windows);
        });
    }

    [Fact]
    public void RedirectsAndPopupsWithoutAnActiveDocumentNeverLaunchTheBrowser()
    {
        var backend = new Backend();
        new FrameApp(backend).Run(ui =>
        {
            var external = new List<Uri>();
            ui.Open("a", new("Demo", Page) { ExternalLink = external.Add });
            var native = Assert.Single(backend.Windows);
            var remote = new Uri("https://example.org/");
            native.Open(remote);
            native.Load(Page);
            Assert.False(native.Navigate(remote));
            Assert.True(native.Navigate(Page));
            native.Open(remote);
            native.Commit(Page);
            native.Open(remote);
            Assert.Empty(external);
            native.Finish(Page);
            native.Open(remote);
            Assert.Equal(remote, Assert.Single(external));
        });
    }

    private static string Request(Native native)
    {
        using var doc = JsonDocument.Parse(native.Sent.Last());
        return JsonSerializer.Serialize(new { v = 1, id = 1, token = doc.RootElement.GetProperty("token"), command = "read" });
    }
}
