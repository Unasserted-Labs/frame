using System.Diagnostics;
using System.IO.Pipes;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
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

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "prepared")]
    private static extern ref Process? Prepared(DesktopSession session);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "windows")]
    private static extern ref Dictionary<string, Process> Windows(DesktopSession session);

    [DllImport("libc", EntryPoint = "fcntl")]
    private static extern int GetPipeCapacity(int fd, int command);

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task LongLaunchPrecedesFocusAndCannotBlockDisposal(bool stalled)
    {
        if (!OperatingSystem.IsLinux()) return;
        using var session = new DesktopSession("Frame.Tests", background: false)
        {
            RendererExitTimeout = TimeSpan.FromMilliseconds(200)
        };
        StopCallback(session) = () => { };
        session.Ready();
        // Stand in for a prepared renderer with either an echo or a stalled reader.
        var start = stalled ? new ProcessStartInfo("/bin/sleep", "15") : new ProcessStartInfo("/bin/cat");
        start.RedirectStandardInput = start.RedirectStandardOutput = true;
        start.StandardInputEncoding = start.StandardOutputEncoding = new UTF8Encoding(false);
        var child = Process.Start(start)!;
        Prepared(session) = child;
        if (stalled)
        {
            // Leave just 4 KiB free for a valid 6 KiB launch line on any Linux page size.
            const int F_GETPIPE_SZ = 1032;
            var pipe = Assert.IsAssignableFrom<PipeStream>(child.StandardInput.BaseStream);
            int capacity = GetPipeCapacity((int)pipe.SafePipeHandle.DangerousGetHandle(), F_GETPIPE_SZ);
            Assert.True(capacity >= 4096);
            pipe.Write(new byte[capacity - 4096]);
        }
        var line = new string('臨', 2048);
        var run = Task.Run(async () =>
        {
            session.Open("main", () => line);
            session.Open("main", () => throw new InvalidOperationException("Duplicate renderer."));
            if (!stalled)
            {
                Assert.Equal(line, await child.StandardOutput.ReadLineAsync());
                Assert.Equal("focus", await child.StandardOutput.ReadLineAsync());
            }
            session.Dispose();
        });
        try { await run.WaitAsync(TimeSpan.FromSeconds(5)); }
        catch (TimeoutException)
        {
            child.Kill(); // Unblock a regressed writer before unwinding the test.
            throw;
        }
    }

    [Fact]
    public async Task ExitedRendererDoesNotLoseActivationDuringAnInvalidatedVote()
    {
        using var session = new DesktopSession("Frame.Tests", background: false);
        StopCallback(session) = () => { };
        session.Ready();
        var vote = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        PendingQuit(session) = vote.Task;
        var start = OperatingSystem.IsWindows()
            ? new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "cmd.exe"), "/d /c exit 0")
            : new ProcessStartInfo("/usr/bin/true");
        start.RedirectStandardInput = true;
        start.CreateNoWindow = true;
        using var original = Process.Start(start)!;
        await original.WaitForExitAsync();
        Assert.Equal(0, original.ExitCode);
        Windows(session).Add("main", original);
        int launches = 0;
        session.Open("main", () =>
        {
            launches++;
            throw new IOException("End the probe before launching another process.");
        });
        vote.SetResult(false);
        Assert.Equal(1, launches);
    }

    [Fact]
    public void ClosingAfterDeliveredFocusDoesNotReopen()
    {
        var activation = new RendererActivation();
        Assert.True(activation.Request(() => "handled"));
        activation.Focused();
        activation.Closed();
        Assert.Null(activation.Reopen);
    }

    [Fact]
    public void OnlyUnacknowledgedFocusCanReopenAClosedWindow()
    {
        var activation = new RendererActivation();
        Assert.True(activation.Request(() => "handled"));
        Assert.True(activation.Request(() => "during shutdown"));
        activation.Focused(); // A late acknowledgment belongs to the first request.
        Assert.Null(activation.Reopen); // Without a close signal, keep using stdin.
        activation.Closed();
        Assert.Equal("during shutdown", activation.Reopen!());
        Assert.False(activation.Request(() => "latest"));
        Assert.Equal("latest", activation.Reopen!());
    }

    [Fact]
    public async Task FailedStopReleasesSessionAndPreservesTheFailure()
    {
        using var session = new DesktopSession("Frame.Tests", background: false);
        var failure = new InvalidOperationException("stop failed");
        int stops = 0;
        StopCallback(session) = () => { Interlocked.Increment(ref stops); throw failure; };

        var decision = session.RequestQuitAsync();
        Assert.Same(failure, await Assert.ThrowsAsync<InvalidOperationException>(() => decision));
        Assert.Throws<ObjectDisposedException>(session.Ready);
        Assert.False(await session.RequestQuitAsync());
        Assert.Equal(1, stops);
    }

    private sealed class StopFailure() : Exception("private stop detail") { }

    private sealed class QuitTrace : TraceListener
    {
        public readonly TaskCompletionSource<string> Failure = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public override void Write(string? message) { }
        public override void WriteLine(string? message)
        {
            if (message?.Contains(nameof(StopFailure)) == true) Failure.TrySetResult(message);
        }
    }

    [Fact]
    public async Task RendererQuitReportsFailedStopWithoutExposingItsMessage()
    {
        using var session = new DesktopSession("Frame.Tests", background: false);
        StopCallback(session) = () => throw new StopFailure();
        using var trace = new QuitTrace();
        Trace.Listeners.Add(trace);
        try
        {
            Assert.True(session.QuitAfterRendererExit(DesktopSession.QuitRequested));
            var message = await trace.Failure.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.DoesNotContain("private stop detail", message);
            Assert.Throws<ObjectDisposedException>(session.Ready);
        }
        finally { Trace.Listeners.Remove(trace); }
    }

    [Fact]
    public async Task TraylessLaunchFailureAndQuitShareOneStop()
    {
        using var session = new DesktopSession("Frame.Tests", background: false);
        int stops = 0;
        StopCallback(session) = () => Interlocked.Increment(ref stops);
        session.Open("main", () => throw new InvalidOperationException());
        session.Open("tool", () => throw new InvalidOperationException());
        session.Ready();
        Assert.True(await session.RequestQuitAsync());
        Assert.Equal(1, stops);
    }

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
