using System.Diagnostics;

namespace Frame;

// Native window callbacks and managed lifetime work share the same ordering.
internal interface IDispatcherOwner
{
    DispatcherPosts Posts { get; }
}

// Post(false) means the provider never took ownership. Only FRAME-owned work
// may opt into deferred delivery. Never run the callback on the retry worker.
internal sealed class DispatcherPosts(IDesktopBackend backend)
{
    private readonly Queue<Action> waiting = [];
    private bool stopped;

    internal bool Post(Action action, bool retry)
    {
        lock (waiting)
        {
            if (stopped) return false;
            if (waiting.Count == 0 && backend.Post(action)) return true;
            if (!retry) return false;

            // Don't let a newer vote, timeout or reply overtake a rejected post.
            waiting.Enqueue(action);
            if (waiting.Count == 1) _ = RetryAsync();
            return true;
        }
    }

    private async Task RetryAsync()
    {
        int delay = 1;
        bool reported = false;
        while (true)
        {
            await Task.Delay(delay).ConfigureAwait(false);
            lock (waiting)
            {
                while (!stopped && waiting.TryPeek(out var action))
                {
                    if (!backend.Post(action)) break;
                    if (!stopped) waiting.Dequeue();
                }
                if (stopped || waiting.Count == 0) return;
            }
            // A provider can stay unavailable. Keep one wake retry per loop,
            // with bounded frequency and no synchronous waits during teardown.
            if (delay == 250 && !reported)
            {
                reported = true;
                Trace.TraceWarning("FRAME dispatcher is rejecting work. Retrying until recovery or shutdown.");
            }
            delay = Math.Min(delay * 2, 250);
        }
    }

    internal void Stop()
    {
        lock (waiting)
        {
            stopped = true;
            waiting.Clear();
        }
    }
}
