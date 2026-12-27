using System.Runtime.CompilerServices;

namespace Frame.Tests;

public class SessionTrayTests
{
    private sealed class Panel() : FrameTray("Status", [])
    {
        public override bool IsVisible => !Disposed && Visible;
        public void SetVisible(bool value) => Visible = value;
        private protected override void Start() => Visible = true;
        private protected override bool Notify(string message) => false;
        private protected override void Stop() => Visible = false;
    }

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "tray")]
    private static extern ref FrameTray? SessionTray(DesktopSession session);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "quit")]
    private static extern ref Action? StopCallback(DesktopSession session);

    [Fact]
    public async Task IdleOwnerSurvivesReembeddingButQuitsOnPersistentTrayLoss()
    {
        using var session = new DesktopSession("Frame.Tests", background: true);
        var stopped = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        StopCallback(session) = () => stopped.SetResult();
        var panel = new Panel();
        SessionTray(session) = FrameTray.StartTray(panel);
        session.WatchPanel(TimeSpan.FromMilliseconds(100));

        panel.SetVisible(false);
        // The last renderer can go away during a shell restart.
        Assert.False(session.QuitAfterRendererExit(0));
        panel.SetVisible(true);
        await Task.Delay(300);
        Assert.False(stopped.Task.IsCompleted);
        panel.SetVisible(false);
        await stopped.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.True(await session.RequestQuitAsync());
    }
}
