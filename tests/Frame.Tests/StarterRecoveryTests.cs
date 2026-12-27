using System.Text.Json;

namespace Frame.Tests;

public class StarterRecoveryTests
{
    private static readonly WindowOptions Page = new("Starter", new("http://127.0.0.1:5123/"));

    [Fact]
    public void RetryRequiresANewMountAndIsOfferedOnlyOnce()
    {
        var backend = new Backend();
        backend.Features |= Features.StatusPanels;
        new FrameApp(backend).Run(ui =>
        {
            var recovery = new StarterRecovery(Page.Title, smoke: false);
            var view = ui.Open("main", Page, w => recovery.Configure(ui, w));
            var original = Assert.Single(backend.Windows);
            original.Fail(new(WindowFailureKind.FrontendTimeout));
            Assert.False(original.Visible);
            var prompt = backend.Windows[^1];
            Assert.Equal("Retry", prompt.Panel?.Button);
            prompt.Panel!.Invoke();
            Assert.False(prompt.Visible);
            Assert.True(recovery.Failed);
            Assert.Equal(1, ui.WindowCount);

            var reopened = backend.Windows[^1];
            reopened.Load(Page.Source);
            var token = JsonElement.Parse(Assert.Single(reopened.Sent)).GetProperty("token");
            reopened.Receive(Page.Source, JsonSerializer.Serialize(new { v = 1, token, id = 1, command = "mounted" }));
            Assert.False(recovery.Failed);
            reopened.Fail(new(WindowFailureKind.RendererExited));
            Assert.True(recovery.Failed);
            Assert.True(view.IsClosed);
            Assert.Equal("Exit", backend.Windows[^1].Panel?.Button);
            backend.Windows[^1].Panel!.Invoke();
            Assert.Equal(1, backend.Stops);
        });
    }

    [Theory]
    [InlineData(WindowFailureKind.Navigation, "Retry")]
    [InlineData(WindowFailureKind.RendererExited, "Retry")]
    [InlineData(WindowFailureKind.RuntimeMissing, "Exit")]
    [InlineData(WindowFailureKind.RuntimeIncompatible, "Exit")]
    public void ClosingThePromptLeavesNoHiddenWindow(WindowFailureKind kind, string action)
    {
        var backend = new Backend();
        backend.Features |= Features.StatusPanels;
        new FrameApp(backend).Run(ui =>
        {
            var recovery = new StarterRecovery(Page.Title, smoke: false);
            ui.Open("main", Page, w => recovery.Configure(ui, w));
            Assert.Single(backend.Windows).Fail(new(kind));
            var prompt = backend.Windows[^1];
            Assert.Equal(action, prompt.Panel?.Button);
            prompt.UserClose();
            if (action == "Retry") prompt.Panel!.Invoke(); // A queued click must not reopen the view.
            Assert.True(recovery.Failed);
            Assert.Equal(0, ui.WindowCount);
        });
    }

    [Fact]
    public void SmokeFailureNeverWaitsForInput()
    {
        var backend = new Backend();
        new FrameApp(backend).Run(ui =>
        {
            var recovery = new StarterRecovery(Page.Title, smoke: true);
            ui.Open("main", Page, w => recovery.Configure(ui, w));
            Assert.Single(backend.Windows).Fail(new(WindowFailureKind.FrontendTimeout));
            Assert.True(recovery.Failed);
            Assert.Single(backend.Windows);
            Assert.Equal(0, ui.WindowCount);
        });
    }
}
