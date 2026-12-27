using System.Diagnostics;

namespace Frame.Tests;

[Collection("Tray messages")]
public class TrayLifetimeTests
{
    private sealed class Worker(Action<Action> pump, Action stop) : ThreadTray("Test", [])
    {
        protected override void Pump(Action ready) => pump(ready);
        protected override void RequestStop() => stop();
        private protected override bool Notify(string message) => false;
    }

    private sealed class FailingListener : TraceListener
    {
        public int Writes { get; private set; }
        public override void Write(string? message) { Writes++; throw new IOException(); }
        public override void WriteLine(string? message) => Write(message);
    }

    private sealed class BlockedListener(ManualResetEventSlim release) : TraceListener
    {
        public override void Write(string? message) => release.Wait(TimeSpan.FromSeconds(12));
        public override void WriteLine(string? message) => Write(message);
    }

    [Fact]
    public void AThrowingCommandAndTraceListenerDoNotEscapeTheCallback()
    {
        int clicks = 0;
        using var tray = new MacTray("Test", [
            new("Bad command", () => throw new InvalidOperationException()),
            new("Open", () => clicks++)
        ], "T");
        using var listener = new FailingListener();
        Trace.Listeners.Add(listener);
        try
        {
            tray.Receive(["invoke", "0"]);
            tray.Receive(["invoke", "1"]);
        }
        finally { Trace.Listeners.Remove(listener); }
        Assert.True(listener.Writes > 0);
        Assert.Equal(1, clicks);
    }

    [Fact]
    public async Task ExitingBeforeRegistrationFailsStartup()
    {
        using var worker = new Worker(_ => { }, () => { });
        var startup = Task.Run(() => FrameTray.StartTray(worker));
        var error = await Assert.ThrowsAsync<PlatformNotSupportedException>(
            () => startup.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.IsType<InvalidOperationException>(error.InnerException);
    }

    [Fact]
    public void FailedWindowsStopPostFallsBackToASentMessage()
    {
        var calls = new List<(string, nint, uint)>();
        bool Post(nint window, uint id, nint w, nint l) { calls.Add(("post", window, id)); return false; }
        bool Notify(nint window, uint id, nint w, nint l) { calls.Add(("notify", window, id)); return true; }
        Assert.True(TrayCallback.TryStop(42, Post, Notify));
        Assert.Equal([("post", (nint)42, 0x8002u), ("notify", (nint)42, 0x8002u)], calls);
        Assert.False(TrayCallback.TryStop(42, Post, Post));
    }

    [Fact]
    public async Task LostStopWakeCannotBlockDisposalOrTransferCleanupToTheCaller()
    {
        using var release = new ManualResetEventSlim();
        using var sink = new BlockedListener(release);
        var exited = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        int owner = 0, wakes = 0;
        using var tray = FrameTray.StartTray(new Worker(ready =>
        {
            owner = Environment.CurrentManagedThreadId;
            ready();
            release.Wait();
            exited.SetResult(Environment.CurrentManagedThreadId);
        }, () => Interlocked.Increment(ref wakes))); // Simulate a rejected native post.
        Trace.Listeners.Add(sink);
        try
        {
            await Task.Run(tray.Dispose).WaitAsync(TimeSpan.FromSeconds(6));
            tray.Dispose();
            Assert.Equal(1, wakes);
            Assert.False(exited.Task.IsCompleted);
        }
        finally
        {
            release.Set();
            Trace.Listeners.Remove(sink);
        }
        Assert.Equal(owner, await exited.Task.WaitAsync(TimeSpan.FromSeconds(5)));
    }
}
