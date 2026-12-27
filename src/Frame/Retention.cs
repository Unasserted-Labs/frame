namespace Frame;

public sealed partial class FrameWindow
{
    private Timer? expiry;
    private long epoch;

    /// <summary>True while dismissal has preserved the view for reuse or eviction.</summary>
    public bool IsRetained { get; private set; }

    private bool RequestClose()
    {
        if (options.OnClose == CloseBehavior.Destroy)
            return app.ApproveClose(this, WindowCloseReason.Close);
        Dismiss();
        return false;
    }

    /// <summary>Request dismissal under the user-close policy. Closing can cancel.</summary>
    public void Dismiss()
    {
        var handle = Handle;
        if (options.OnClose == CloseBehavior.Destroy) { Close(); return; }
        if (IsRetained || !app.ApproveClose(this, WindowCloseReason.Dismiss)) return;
        handle.Hide();
        if (IsClosed) return;
        IsRetained = true;
        if (options.OnClose is CloseBehavior.Adaptive or CloseBehavior.Suspend)
            handle.Suspend();
        if (options.OnClose != CloseBehavior.Adaptive) return;
        long scheduled = ++epoch;
        expiry = new Timer(_ => app.PostRequired(() =>
        {
            if (!IsClosed && IsRetained && scheduled == epoch) Destroy();
        }), null, options.Retention, Timeout.InfiniteTimeSpan);
    }

    private void CancelExpiry()
    {
        ++epoch;
        expiry?.Dispose();
        expiry = null;
        IsRetained = false;
    }

    private void Present(bool focus)
    {
        var handle = Handle;
        // Opening already schedules an initial show after successful configuration.
        // A reentrant Show or Focus must not attach a partially configured view.
        if (!configurationComplete) return;
        if (retryOnPresent)
        {
            ReplaceFailedView();
            if (focus && !IsClosed && !IsRetained && LastFailure == null) Handle.Focus();
            return;
        }
        var retained = IsRetained;
        var channel = documentChannel;
        if (retained)
        {
            CancelExpiry();
            if (options.OnClose is CloseBehavior.Adaptive or CloseBehavior.Suspend)
                handle.Resume();
        }
        if (focus) handle.Focus();
        else handle.Show();
        if (retained && token != null && !IsClosed && pending == null && channel == documentChannel)
            handle.Send(BridgeProtocol.Resumed(channel));
    }
}
