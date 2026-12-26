using System.Text.Json;
using System.Text.Json.Serialization;

namespace Frame.Tests;

[JsonSerializable(typeof(EventPayload))]
internal partial class EventJson : JsonSerializerContext;

internal sealed class EventPayload
{
    [JsonIgnore] public Action? OnRead { get; init; }
    public int Count { get { OnRead?.Invoke(); return 7; } }
}

public class DocumentEventTests
{
    private static readonly Uri Page = new("http://127.0.0.1:8080/");
    private static JsonElement Read(string text) => JsonSerializer.Deserialize<JsonElement>(text);

    [Fact]
    public void EventOnlyWindowRotatesDeliveryChannelAndNeverResendsItsCommandToken()
    {
        var backend = new Backend();
        new FrameApp(backend).Run(ui =>
        {
            var window = ui.Open("main", new("Test", Page) { EnableEvents = true });
            var view = Assert.Single(backend.Windows);
            bool Send() => window.TryEmit("progress", new EventPayload(), EventJson.Default.EventPayload);
            Assert.False(Send());
            view.Load(Page);
            var challenge = Read(Assert.Single(view.Sent));
            Assert.True(Send());
            var message = Read(view.Sent.Last());
            Assert.Equal(4, message.GetPropertyCount());
            Assert.Equal(2, message.GetProperty("v").GetInt32());
            Assert.Equal("progress", message.GetProperty("event").GetString());
            Assert.Equal(7, message.GetProperty("value").GetProperty("Count").GetInt32());
            Assert.Equal(challenge.GetProperty("channel").GetGuid(), message.GetProperty("channel").GetGuid());
            Assert.DoesNotContain(challenge.GetProperty("token").GetString()!, view.Sent.Last());

            Assert.True(view.Navigate(Page));
            Assert.False(Send());
            view.Commit(Page);
            Assert.False(Send());
            Assert.Equal(2, view.Sent.Count);
            view.Finish(Page);
            Assert.True(Send());
            Assert.NotEqual(message.GetProperty("channel").GetGuid(), Read(view.Sent.Last()).GetProperty("channel").GetGuid());
            window.Failed += _ => { };
            view.Fail(new(WindowFailureKind.RendererExited));
            Assert.False(Send());
            window.Close();
            Assert.False(Send());
            Assert.Equal(4, view.Sent.Count);
        });
    }

    [Fact]
    public void EventsRespectWindowScopeNamesAndEncodedSize()
    {
        var backend = new Backend();
        new FrameApp(backend).Run(ui =>
        {
            var first = ui.Open("first", new("Test", Page), w => w.Bind("refresh", () => null));
            var second = ui.Open("second", new("Test", Page));
            var view = backend.Windows[0];
            view.Load(Page);
            backend.Windows[1].Load(Page);
            Assert.False(second.TryEmit("progress", 42, BridgeJson.Default.Int32));
            Assert.Empty(backend.Windows[1].Sent);
            foreach (var bad in new[] { "", "event name", "猫", new string('a', 65) })
                Assert.Throws<ArgumentException>(() => first.TryEmit(bad, 1, BridgeJson.Default.Int32));
            Assert.False(first.TryEmit("progress", new string('猫', 32_768), BridgeJson.Default.String));
            Assert.Single(view.Sent);
            const string value = "</script>\n'猫'";
            Assert.True(first.TryEmit(new string('A', 64), value, BridgeJson.Default.String));
            Assert.Equal(value, Read(view.Sent.Last()).GetProperty("value").GetString());
            Assert.Empty(backend.Windows[1].Sent);
        });
    }

    [Fact]
    public void ReentrantSerializationCannotSendToAReplacementDocument()
    {
        var backend = new Backend();
        new FrameApp(backend).Run(ui =>
        {
            var window = ui.Open("main", new("Test", Page) { EnableEvents = true });
            var view = Assert.Single(backend.Windows);
            view.Load(Page);
            var payload = new EventPayload { OnRead = () => view.Load(Page) };
            Assert.False(window.TryEmit("progress", payload, EventJson.Default.EventPayload));
            Assert.Equal(2, view.Sent.Count);
            Assert.All(view.Sent, data => Assert.True(Read(data).TryGetProperty("token", out _)));
        });
    }

    [Fact]
    public void EventOnlyWindowsRequireDocumentMessaging()
    {
        var backend = new Backend { Features = Features.Windows };
        new FrameApp(backend).Run(ui =>
        {
            Assert.Throws<NotSupportedException>(() => ui.Open("main", new("Test", Page) { EnableEvents = true }));
            var panel = WindowOptions.ForPanel("Test", new("Hello", "Close", () => { })) with { EnableEvents = true };
            Assert.Throws<ArgumentException>(panel.Validate);
            Assert.Empty(backend.Windows);
        });
    }
}
