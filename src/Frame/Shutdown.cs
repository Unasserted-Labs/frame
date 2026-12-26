using System.Collections.Concurrent;
using System.Diagnostics;

namespace Frame;

public sealed partial class FrameApp
{
    private TimeSpan shutdownTimeout = TimeSpan.FromSeconds(5);
    private CommandLifetime? commands;
    private List<Func<CancellationToken, ValueTask>>? shutdownHandlers;

    /// <summary>
    /// Shared deadline for cancelled bridge commands and shutdown callbacks after the loop
    /// ends. Defaults to five seconds. Configure before Run.
    /// </summary>
    public TimeSpan ShutdownTimeout
    {
        get => shutdownTimeout;
        set
        {
            if (Volatile.Read(ref entered) != 0)
                throw new InvalidOperationException("Configure shutdown before Run.");
            if (value.TotalMilliseconds is < 1 or > int.MaxValue)
                throw new ArgumentOutOfRangeException(nameof(value));
            shutdownTimeout = value;
        }
    }

    /// <summary>True if Run stopped waiting for cleanup, including when it also reports callback errors.</summary>
    public bool ShutdownTimedOut { get; private set; }

    /// <summary>
    /// Register on the dispatcher. After all bridge handlers finish, callbacks run in registration
    /// order on a worker before the host stops. The dispatcher is no longer available. Observe
    /// the supplied deadline token. A timeout can prevent later callbacks from starting.
    /// Run throws an AggregateException for failures recorded before completion or timeout.
    /// </summary>
    public void OnShutdown(Func<CancellationToken, ValueTask> cleanup)
    {
        ArgumentNullException.ThrowIfNull(cleanup);
        VerifyAccess();
        ObjectDisposedException.ThrowIf(stopping, this);
        (shutdownHandlers ??= []).Add(cleanup);
    }

    internal CommandLifetime Commands => commands ??= new();

    // Run is synchronous by contract. Only wait after the native dispatcher has unwound.
    // A command may outlive a navigation or an already destroyed window.
    private void FinishShutdown()
    {
        var pending = commands?.Drain() ?? Task.CompletedTask;
        var handlers = shutdownHandlers;
        shutdownHandlers = null;
        if (handlers == null && pending.IsCompletedSuccessfully) return;

        // Keep failures outside the worker so that a later hung callback cannot hide them.
        var errors = new ConcurrentQueue<Exception>();
        var deadline = new CancellationTokenSource();
        var cleanup = handlers == null ? pending : Task.Run(async () =>
        {
            await pending.WaitAsync(deadline.Token).ConfigureAwait(false);
            foreach (var handler in handlers)
            {
                deadline.Token.ThrowIfCancellationRequested();
                try { await handler(deadline.Token).ConfigureAwait(false); }
                catch (Exception ex) when (!deadline.IsCancellationRequested) { errors.Enqueue(ex); }
            }
        });

        try { cleanup.WaitAsync(shutdownTimeout).GetAwaiter().GetResult(); }
        catch (TimeoutException)
        {
            ShutdownTimedOut = true;
            Trace.TraceWarning("FRAME shutdown exceeded the configured deadline.");
            // Neither a blocking cancellation callback nor an uncooperative handler may
            // hold the process open. Observe late errors and release the source afterwards.
            _ = CancelLateCleanupAsync(deadline, cleanup);
        }
        finally { if (!ShutdownTimedOut) deadline.Dispose(); }
        if (!errors.IsEmpty) throw new AggregateException("FRAME shutdown callbacks failed.", errors);
    }

    private static async Task CancelLateCleanupAsync(CancellationTokenSource deadline, Task cleanup)
    {
        using (deadline)
        {
            try { await Task.WhenAll(deadline.CancelAsync(), cleanup).ConfigureAwait(false); }
            catch (Exception ex) { Trace.TraceWarning("Late cleanup ended with {0}.", ex.GetType().Name); }
        }
    }
}

// Admission is dispatcher-owned. Completion must work on any worker even after Post stops.
internal sealed class CommandLifetime
{
    private readonly Lock gate = new();
    private int count;
    private TaskCompletionSource? drained;

    public void Begin() { lock (gate) count++; }

    public void End()
    {
        lock (gate)
            if (--count == 0) drained?.TrySetResult();
    }

    public Task Drain()
    {
        lock (gate)
        {
            if (count == 0) return Task.CompletedTask;
            drained = new(TaskCreationOptions.RunContinuationsAsynchronously);
            return drained.Task;
        }
    }
}
