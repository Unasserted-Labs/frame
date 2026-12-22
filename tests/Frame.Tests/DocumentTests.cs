using System.Text.Json;

namespace Frame.Tests;

public class DocumentTests
{
    private static readonly Uri Page = new("http://127.0.0.1:8080/");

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
                request.Replace("read", "exec"), request.Replace("token", "bad"), request.Replace("{", "{\"id\":1,") })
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
