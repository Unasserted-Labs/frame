namespace Frame.Tests;

public sealed class ShutdownTests
{
    [Fact]
    public void ShutdownRunsOnlyAfterExitIsAcceptedAndInRegistrationOrder()
    {
        var backend = new Backend();
        var app = new FrameApp(backend);
        List<int> order = [];
        var result = app.Run(ui =>
        {
            var veto = true;
            ui.Quitting += (_, args) => args.Cancel = veto;
            ui.OnShutdown(async ct =>
            {
                Assert.False(ui.CheckAccess);
                await Task.Delay(10, ct);
                order.Add(1);
            });
            ui.OnShutdown(_ => { order.Add(2); return ValueTask.CompletedTask; });
            ui.Exit();
            Assert.Empty(order);
            Assert.Equal(0, backend.Stops);
            veto = false;
            backend.UserQuit();
        });
        Assert.Equal(0, result);
        Assert.Equal([1, 2], order);
        Assert.Equal(1, backend.Stops);
    }

    [Fact]
    public async Task DeadlineCancelsCleanupAndReportsIncompleteShutdown()
    {
        var app = new FrameApp(new Backend()) { ShutdownTimeout = TimeSpan.FromSeconds(1) };
        var cancelled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var result = app.Run(ui =>
        {
            ui.OnShutdown(async token =>
            {
                try { await Task.Delay(TimeSpan.FromSeconds(10), token); }
                catch (OperationCanceledException) { cancelled.TrySetResult(); }
            });
            ui.Exit();
        });

        Assert.Equal(1, result);
        Assert.True(app.ShutdownTimedOut);
        await cancelled.Task.WaitAsync(TimeSpan.FromSeconds(5));
    }

    [Fact]
    public void CallbackFailureIsReportedAfterRemainingCleanup()
    {
        var app = new FrameApp(new Backend());
        bool finished = false;
        var error = Assert.Throws<AggregateException>(() => app.Run(ui =>
        {
            ui.OnShutdown(_ => throw new TimeoutException("Application failure"));
            ui.OnShutdown(_ => { finished = true; return ValueTask.CompletedTask; });
            ui.Exit();
        }));
        Assert.IsType<TimeoutException>(Assert.Single(error.InnerExceptions));
        Assert.True(finished);
        Assert.False(app.ShutdownTimedOut);
    }

    [Fact]
    public void FailedWindowConfigurationRetainsBothTheCauseAndCleanupFailure()
    {
        var app = new FrameApp(new Backend());
        var configure = new InvalidOperationException("Configure");
        var closed = new IOException("Closed");
        var error = Assert.Throws<AggregateException>(() => app.Run(ui =>
        {
            ui.Open("main", new("Monitor", new("http://127.0.0.1:5001/")), window =>
            {
                window.Closed += () => throw closed;
                throw configure;
            });
        }));
        Assert.Equal(new Exception[] { configure, closed }, error.InnerExceptions);
    }

    [Fact]
    public void StartupAndWindowFailuresSurviveFailedShutdown()
    {
        var startup = new ApplicationException("Startup");
        var closed = new InvalidOperationException("Closed");
        var export = new IOException("Export");
        var app = new FrameApp(new Backend());
        var error = Assert.Throws<AggregateException>(() => app.Run(ui =>
        {
            ui.Open("main", new("Monitor", new("http://127.0.0.1:5001/"))).Closed += () => throw closed;
            ui.OnShutdown(_ => throw export);
            throw startup;
        }));
        var failures = error.Flatten().InnerExceptions;
        Assert.Equal(3, failures.Count);
        Assert.Contains(startup, failures);
        Assert.Contains(closed, failures);
        Assert.Contains(export, failures);
    }

    [Fact]
    public void LaterDeadlinePreservesEarlierCallbackFailure()
    {
        var app = new FrameApp(new Backend()) { ShutdownTimeout = TimeSpan.FromSeconds(1) };
        var failure = new IOException("Flush failed");
        var error = Assert.Throws<AggregateException>(() => app.Run(ui =>
        {
            ui.OnShutdown(_ => throw failure);
            ui.OnShutdown(async token => await Task.Delay(TimeSpan.FromSeconds(10), token));
            ui.Exit();
        }));
        Assert.Same(failure, Assert.Single(error.InnerExceptions));
        Assert.True(app.ShutdownTimedOut);
    }

    [Fact]
    public void ShutdownRequiresABoundedBudgetAndRegistrationOnTheDispatcher()
    {
        var app = new FrameApp(new Backend());
        Assert.Throws<InvalidOperationException>(() => app.OnShutdown(_ => ValueTask.CompletedTask));
        Assert.Throws<ArgumentOutOfRangeException>(() => app.ShutdownTimeout = TimeSpan.Zero);
        Assert.Throws<ArgumentOutOfRangeException>(() => app.ShutdownTimeout = Timeout.InfiniteTimeSpan);
        app.Run(ui =>
        {
            Assert.Throws<InvalidOperationException>(() => ui.ShutdownTimeout = TimeSpan.FromSeconds(10));
            Assert.Throws<ArgumentNullException>(() => ui.OnShutdown(null!));
            ui.Exit();
            Assert.Throws<ObjectDisposedException>(() => ui.OnShutdown(_ => ValueTask.CompletedTask));
        });
        using var session = new DesktopSession("Frame.Tests", true);
        Assert.True(session.RendererExitTimeout > app.ShutdownTimeout);
        Assert.Throws<ArgumentOutOfRangeException>(() => session.RendererExitTimeout = TimeSpan.Zero);
    }
}

// Trace listeners are process-wide. Run these checks apart from other trace tests.
[Collection("Tray messages")]
public class LifetimeDiagnosticsTests
{
    private sealed class BrokenListener : System.Diagnostics.TraceListener
    {
        public override void Write(string? message) => throw new IOException("Trace sink unavailable");
        public override void WriteLine(string? message) => Write(message);
    }

    [Fact]
    public void ThrowingTraceSinkCannotTurnARefusedCloseIntoAnExit()
    {
        using var listener = new BrokenListener();
        System.Diagnostics.Trace.Listeners.Add(listener);
        try
        {
            var backend = new Backend();
            new FrameApp(backend).Run(ui =>
            {
                var window = ui.Open("log", new("Log", new("http://127.0.0.1:5000/")));
                window.Closing += (_, _) => throw new ArgumentException();
                window.Close();
                ui.Exit();
                Assert.False(window.IsClosed);
                Assert.Equal(0, backend.Stops);
            });
        }
        finally { System.Diagnostics.Trace.Listeners.Remove(listener); }
    }
}
