using System.Runtime.CompilerServices;
using System.Text.Json;

namespace Frame.Tests;

public class SessionQuitTests
{
    private static readonly Uri Page = new("http://127.0.0.1:5123/");
    private static readonly WindowOptions Options = new("Notes", Page);

    // Reproduce the ordering without starting a platform tray or racing a child process.
    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "pendingQuit")]
    private static extern ref Task<bool>? PendingQuit(DesktopSession session);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "quit")]
    private static extern ref Action? StopCallback(DesktopSession session);

    [Fact]
    public async Task LastRendererExitDuringVoteStillStopsTraylessOwner()
    {
        using var session = new DesktopSession("Frame.Tests", background: false);
        var active = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var stopped = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int stops = 0;
        StopCallback(session) = () => { Interlocked.Increment(ref stops); stopped.TrySetResult(); };
        PendingQuit(session) = active.Task;

        Assert.True(session.QuitAfterRendererExit(0));
        Assert.False(stopped.Task.IsCompleted);
        active.SetResult(false); // The removed renderer disconnected before voting.
        await stopped.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.True(await session.RequestQuitAsync());
        Assert.Equal(1, stops);
    }

    [Fact]
    public void PreparedVoteHoldsAdmissionUntilAbortAndRetry()
    {
        var backend = new Backend();
        new FrameApp(backend).Run(ui =>
        {
            var peer = new RendererQuit(ui);
            var states = new List<SessionQuitState>();
            ui.QuitStateChanged += states.Add;
            int checks = 0, edits = 0;
            var window = ui.Open("notes", Options, w => w.Bind("edit", () => (++edits).ToString()));
            window.Closing += (_, _) => checks++;
            var native = Assert.Single(backend.Windows);
            native.Load(Page);
            var token = JsonSerializer.Deserialize<JsonElement>(native.Sent.Single()).GetProperty("token").GetString();
            void Edit(int id) => native.Receive(Page, JsonSerializer.Serialize(new { v = 1, token, id, command = "edit" }));

            Assert.Equal(1L, peer.Receive(1));
            Assert.Equal(2L, peer.Receive(-2));
            Assert.Equal(SessionQuitState.Prepared, ui.QuitState);
            Assert.Throws<InvalidOperationException>(ui.InvalidateQuit);
            Assert.Throws<InvalidOperationException>(() => ui.Open("late", Options));
            Assert.Throws<InvalidOperationException>(() => ui.ToggleFlyout("late", Options));
            native.UserClose();
            ui.Exit();
            Assert.False(window.IsClosed);
            Assert.Equal(0, backend.Stops);
            Assert.Equal(1, checks);
            Edit(1);
            Assert.Equal(JsonValueKind.Null, JsonSerializer.Deserialize<JsonElement>(native.Sent.Last()).GetProperty("value").ValueKind);
            native.Receive(Page, JsonSerializer.Serialize(new { v = 2, token, id = 2, command = "edit", payload = 1, timeoutMs = 500 }));
            Assert.Equal("busy", JsonSerializer.Deserialize<JsonElement>(native.Sent.Last()).GetProperty("error").GetString());

            peer.Receive(RendererQuit.Abort);
            ui.InvalidateQuit();
            Edit(1);
            Assert.Equal(0, edits);
            Edit(3);
            Assert.Equal(1, edits);
            Assert.Equal(3L, peer.Receive(3));
            Assert.Equal(4L, peer.Receive(-4));
            Assert.Equal(RendererQuit.Commit, peer.Receive(RendererQuit.Commit));
            peer.Disconnect();
            Assert.Equal(SessionQuitState.Committed, ui.QuitState);
            Assert.Throws<InvalidOperationException>(ui.InvalidateQuit);
            Edit(4);
            Assert.Equal(1, edits);
            Assert.Equal(2, checks);
            Assert.Equal([SessionQuitState.Prepared, SessionQuitState.Running,
                SessionQuitState.Prepared, SessionQuitState.Committed], states);
        });
    }

    [Fact]
    public void AbortDuringNestedDispatcherTurnReleasesEverySubscriberInOrder()
    {
        new FrameApp(new Backend()).Run(ui =>
        {
            var peer = new RendererQuit(ui);
            var states = new List<SessionQuitState>();
            ui.QuitStateChanged += state =>
            {
                if (state == SessionQuitState.Prepared) peer.Receive(RendererQuit.Abort);
            };
            ui.QuitStateChanged += states.Add;
            Assert.Equal(1L, peer.Receive(1));
            Assert.Equal(-2L, peer.Receive(-2));
            Assert.Equal([SessionQuitState.Prepared, SessionQuitState.Running], states);
            Assert.Equal(SessionQuitState.Running, ui.QuitState);
        });
    }

    [Fact]
    public void ChangedRevisionOrFailedPreparationVetoesWithoutStrandingSubscribers()
    {
        new FrameApp(new Backend()).Run(ui =>
        {
            var peer = new RendererQuit(ui);
            var states = new List<SessionQuitState>();
            int attempts = 0;
            ui.QuitStateChanged += state =>
            {
                if (state == SessionQuitState.Prepared && ++attempts == 1) ui.InvalidateQuit();
                else if (attempts == 2) throw new InvalidOperationException();
            };
            ui.QuitStateChanged += states.Add;
            Assert.Equal(1L, peer.Receive(1));
            ui.Open("late", Options);
            Assert.Equal(-2L, peer.Receive(-2));
            Assert.Empty(states);
            Assert.Equal(3L, peer.Receive(3));
            Assert.Equal(-4L, peer.Receive(-4));
            peer.Receive(RendererQuit.Abort);
            Assert.Equal(5L, peer.Receive(5));
            Assert.Equal(-6L, peer.Receive(-6));
            Assert.Equal(7L, peer.Receive(7));
            Assert.Equal(8L, peer.Receive(-8));
            peer.Disconnect();
            Assert.Equal(SessionQuitState.Running, ui.QuitState);
            ui.Open("resumed", Options);
            Assert.Equal([SessionQuitState.Prepared, SessionQuitState.Running,
                SessionQuitState.Prepared, SessionQuitState.Running,
                SessionQuitState.Prepared, SessionQuitState.Running], states);
        });
    }
}
