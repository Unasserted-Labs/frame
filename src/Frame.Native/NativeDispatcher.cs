namespace Frame;

/// <summary>
/// Coalesces worker posts into native wakeups. Only Post may run off the UI thread.
/// The platform wake must schedule a later callback and never dispatch inline.
/// </summary>
internal sealed class NativeDispatcher(Func<bool> wake)
{
    private readonly Queue<Action> pending = [];
    private bool accepting, wakePending;
    private long submitted, dispatched;

    public void Start()
    {
        lock (pending) accepting = true;
    }

    public void Stop()
    {
        lock (pending)
        {
            accepting = false;
            pending.Clear();
        }
    }

    public bool Post(Action action)
    {
        ArgumentNullException.ThrowIfNull(action);
        lock (pending)
        {
            if (!accepting || (!wakePending && !wake())) return false;
            wakePending = true;
            pending.Enqueue(action);
            ++submitted;
            return true;
        }
    }

    public void Dispatch()
    {
        // Remember where this turn ends. A modal picker can pump another turn,
        // which must take older messages first to preserve document request order.
        long boundary;
        lock (pending)
        {
            wakePending = false;
            boundary = submitted;
        }

        while (true)
        {
            Action next;
            lock (pending)
            {
                if (!accepting || dispatched >= boundary) return;
                next = pending.Dequeue();
                ++dispatched;
            }
            next();
        }
    }
}
