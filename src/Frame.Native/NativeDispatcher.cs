namespace Frame;

/// <summary>
/// Coalesces worker posts into native wakeups. Only Post may run off the UI thread.
/// The platform wake must schedule a later callback and never dispatch inline.
/// </summary>
internal sealed class NativeDispatcher(Func<bool> wake)
{
    private readonly Queue<Action> pending = [];
    private bool accepting;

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
            if (!accepting || (pending.Count == 0 && !wake())) return false;
            pending.Enqueue(action);
            return true;
        }
    }

    public void Dispatch()
    {
        // Snapshot one turn before calling out. A picker can pump a nested turn,
        // and callbacks posted from a WebView event must leave that event first.
        Action? first;
        Action[]? rest = null;
        lock (pending)
        {
            if (!pending.TryDequeue(out first)) return;
            // Most bridge calls are the only pending action. Avoid allocating an
            // array on each round trip while keeping nested dispatch independent.
            if (pending.Count > 0)
            {
                rest = pending.ToArray();
                pending.Clear();
            }
        }
        first();
        if (rest == null) return;
        foreach (var action in rest)
        {
            if (!accepting) break;
            action();
        }
    }
}
