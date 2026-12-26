namespace Frame;

public sealed partial class FrameWindow
{
    private Timer? expiry;
    private long epoch;
    public bool IsRetained { get; private set; }

    private bool RequestClose()
    {
        if (options.OnClose == CloseBehavior.Destroy) return true;
        Dismiss();
        return false;
    }

    /// <summary>Apply the user-close policy. Close always destroys the window.</summary>
    public void Dismiss()
    {
        var handle = Handle;
        if (options.OnClose == CloseBehavior.Destroy) { handle.Close(); return; }
        if (IsRetained) return;
        handle.Hide();
        if (IsClosed) return;
        IsRetained = true;
        if (options.OnClose is CloseBehavior.Adaptive or CloseBehavior.Suspend)
            handle.Suspend();
        if (options.OnClose != CloseBehavior.Adaptive) return;
        long scheduled = ++epoch;
        expiry = new Timer(_ => app.Post(() =>
        {
            if (!IsClosed && IsRetained && scheduled == epoch) Close();
        }), null, options.Retention, Timeout.InfiniteTimeSpan);
    }

    private void CancelExpiry()
    {
        ++epoch;
        expiry?.Dispose();
        expiry = null;
        IsRetained = false;
    }

    private void Restore()
    {
        var handle = Handle;
        if (!IsRetained) return;
        CancelExpiry();
        if (options.OnClose is CloseBehavior.Adaptive or CloseBehavior.Suspend)
            handle.Resume();
    }
}
