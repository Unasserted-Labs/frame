using System.Diagnostics;

namespace Frame;

public sealed partial class DesktopSession
{
    private readonly Dictionary<Process, QuitChannel> channels = [];
    private Task<bool>? pendingQuit, retryAfter;
    private bool quitAccepted;

    private void RequestQuit() => _ = RequestQuitAsync();

    private void RendererRequestedQuit()
    {
        // A cancelled renderer can finish saving and post Exit before a peer has
        // answered. Retain one retry for that decision without blocking the pipe.
        lock (windows)
        {
            if (pendingQuit is not { IsCompleted: false } active) { RequestQuit(); return; }
            if (retryAfter == active) return;
            retryAfter = active;
            _ = RetryAfterVetoAsync(active);
        }
    }

    // Called under the windows lock after removing the exited renderer.
    internal bool QuitAfterRendererExit(int code)
    {
        if (quitAccepted) return true;
        if (code == QuitRequested) { RendererRequestedQuit(); return true; }
        if (windows.Count != 0 || tray?.IsVisible == true) return false;

        // The departed renderer can invalidate the pending vote. Joining that vote
        // would strand a trayless owner. Recheck for a replacement before retrying.
        if (pendingQuit is { IsCompleted: false } active)
            _ = RetryAfterVetoAsync(active, onlyIfEmpty: true);
        else RequestQuit();
        return true;
    }

    private async Task RetryAfterVetoAsync(Task<bool> active, bool onlyIfEmpty = false)
    {
        if (await active.ConfigureAwait(false)) return;
        lock (windows)
            if (pendingQuit == active && (!onlyIfEmpty || (windows.Count == 0 && tray?.IsVisible != true)))
                RequestQuit();
    }

    /// <summary>
    /// Ask every active renderer to quit. Concurrent requests share a single decision. Calls the
    /// session's stop callback once on approval. A veto, missing reply or changed renderer set
    /// leaves the session running. Disposal always forces shutdown.
    /// </summary>
    public Task<bool> RequestQuitAsync()
    {
        lock (windows)
        {
            if (disposed) return Task.FromResult(false);
            if (quit == null) throw new InvalidOperationException("Start the session first.");
            if (quitAccepted || pendingQuit is { IsCompleted: false }) return pendingQuit!;
            var peers = windows.Values.Select(child => channels[child]).ToArray();
            return pendingQuit = Task.Run(() => ConsultAsync(peers));
        }
    }

    private async Task<bool> ConsultAsync(QuitChannel[] peers)
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        async Task<bool> AgreedAsync(bool prepare) =>
            (await Task.WhenAll(peers.Select(peer => peer.AskAsync(prepare, deadline.Token)))).All(yes => yes);
        if (!await AgreedAsync(false)) return false;

        // An affirmative second vote holds admission closed on that renderer.
        // Resolve every participant, even one whose reply missed the deadline.
        bool committed = false;
        try
        {
            if (!await AgreedAsync(true)) return false;
            lock (windows)
            {
                if (disposed || deadline.IsCancellationRequested || windows.Count != peers.Length ||
                    peers.Any(peer => !peer.Connected) || !peers.All(channels.ContainsValue)) return false;
                quitAccepted = committed = true;
            }
        }
        finally
        {
            // Never use an expired vote token for abort. Enqueue the outcome before
            // allowing a retry or invoking a stop callback that may dispose the pipes.
            using var delivery = new CancellationTokenSource(TimeSpan.FromSeconds(1));
            await Task.WhenAll(peers.Select(peer => peer.FinishAsync(committed, delivery.Token)));
        }
        quit!();
        return true;
    }
}
