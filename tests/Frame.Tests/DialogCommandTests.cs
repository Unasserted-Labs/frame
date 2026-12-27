using System.Text.Json;

namespace Frame.Tests;

public class DialogCommandTests
{
    private static readonly Uri Page = new("http://127.0.0.1:8080/");

    [Theory]
    [InlineData(1, false)]
    [InlineData(1, true)]
    [InlineData(3, false)]
    [InlineData(3, true)]
    public void OnlyAModalCallPausesItsDeadlineAndNestedCommandsStayBounded(int version, bool save)
    {
        var backend = new Backend();
        backend.Features |= Features.Dialogs | Features.SaveFile;
        new FrameApp(backend).Run(ui =>
        {
            ui.Open("main", new("Picker", Page), w =>
            {
                w.Bind("pick", () => save ? w.ChooseSaveFile("report.txt") : w.Choose(Picker.File));
                w.Bind("done", () => "ok");
            });
            var view = Assert.Single(backend.Windows);
            view.Load(Page);
            var hello = JsonElement.Parse(Assert.Single(view.Sent));
            var token = hello.GetProperty("token").GetString();
            var channel = hello.GetProperty("channel").GetGuid();
            void Call(int id, string command, int v = 3) =>
                view.Receive(Page, JsonSerializer.Serialize(new { v, token, id, command }));
            var picks = 0;
            string? Pick()
            {
                // Observe the control frame while the native provider is still waiting.
                var progress = JsonElement.Parse(view.Sent.Last());
                Assert.True(progress.GetProperty("dialog").GetBoolean());
                Assert.Equal(channel, progress.GetProperty("channel").GetGuid());
                Assert.Equal(version, progress.GetProperty("v").GetInt32());
                Assert.Equal(picks == 0 ? 1 : 3, progress.GetProperty("id").GetInt32());
                if (++picks > 1) return null;
                Call(2, "pick");
                return "selected";
            }

            view.OnChoose = _ => Pick();
            view.OnSaveFile = _ => Pick();
            Call(1, "pick", version);
            Call(3, "pick", version);
            Call(4, "done");
            var replies = view.Sent.Skip(1).Select(s => JsonElement.Parse(s)).ToArray();
            Assert.Equal(6, replies.Length);
            Assert.Equal("busy", replies[1].GetProperty("error").GetString());
            Assert.Equal(2, replies[1].GetProperty("id").GetInt32());
            Assert.Equal("selected", replies[2].GetProperty("value").GetString());
            Assert.Equal(version, replies[2].GetProperty("v").GetInt32());
            Assert.Equal(JsonValueKind.Null, replies[4].GetProperty("value").ValueKind);
            Assert.Equal("ok", replies[5].GetProperty("value").GetString());
            Assert.Equal(2, picks);
        });
    }

    [Fact]
    public void DialogFailuresAreExplicitAndNeverLeakToAnotherDocument()
    {
        var backend = new Backend();
        backend.Features |= Features.SaveFile;
        new FrameApp(backend).Run(ui =>
        {
            ui.Open("main", new("Picker", Page), w =>
            {
                w.Bind("throw", () => throw new IOException("private"));
                w.Bind("pick", () => w.ChooseSaveFile());
                w.Bind("large", () => new string('a', 65_536));
                w.Bind("cancel", () => throw new OperationCanceledException());
            });
            var view = Assert.Single(backend.Windows);
            view.Load(Page);
            var token = JsonElement.Parse(view.Sent[0]).GetProperty("token").GetString();
            void Call(int id, string command) =>
                view.Receive(Page, JsonSerializer.Serialize(new { v = 3, token, id, command }));

            view.Receive(Page, JsonSerializer.Serialize(new { v = 3, token, id = 1, command = "pick", payload = 1 }));
            view.Receive(Page, JsonSerializer.Serialize(new { v = 3, token = "bad", id = 1, command = "pick" }));
            Assert.Single(view.Sent);
            Call(1, "unknown");
            Call(1, "throw");
            Call(2, "throw");
            Call(3, "large");
            Call(4, "cancel");
            var replies = view.Sent.Skip(1).Select(s => JsonElement.Parse(s)).ToArray();
            Assert.All(replies, reply => Assert.Equal(3, reply.GetProperty("v").GetInt32()));
            Assert.Equal(["unknown_command", "handler_failed", "response_too_large", "cancelled"],
                replies.Select(r => r.GetProperty("error").GetString()));
            view.OnSaveFile = _ => { view.Load(Page); return "private"; };
            Call(5, "pick");
            Assert.Equal(7, view.Sent.Count); // Original challenge, four failures, picker start and new challenge.
            Assert.True(JsonElement.Parse(view.Sent.Last()).TryGetProperty("token", out _));
            Assert.DoesNotContain(view.Sent, text => text.Contains("private"));
        });
    }
}
