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

    private async Task RetryAfterVetoAsync(Task<bool> active)
    {
        if (await active.ConfigureAwait(false)) return;
        lock (windows)
            if (pendingQuit == active) RequestQuit();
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
        // The second pass checks for newly opened windows and withdrawn consent
        // without showing prompts twice or blocking an approving dispatcher.
        async Task<bool> AgreedAsync(bool confirm) =>
            (await Task.WhenAll(peers.Select(peer => peer.AskAsync(confirm, deadline.Token)))).All(yes => yes);
        if (!await AgreedAsync(false) || !await AgreedAsync(true)) return false;

        lock (windows)
        {
            if (disposed || windows.Count != peers.Length ||
                peers.Any(peer => !peer.Connected) || !peers.All(channels.ContainsValue)) return false;
            quitAccepted = true;
        }
        quit!();
        return true;
    }
}
