using System.Diagnostics;
using System.IO.Pipes;

namespace Frame;

// One private connection per child. The existing stdin protocol stays available for
// launch, focus and owner loss. No parsing or redirection of application logs.
internal sealed class QuitChannel : IDisposable
{
    private const string Variable = "FRAME_QUIT_PIPE";
    private const PipeOptions Options = PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly;
    private readonly NamedPipeServerStream server;
    private readonly TaskCompletionSource<bool> connected = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource commitReceived = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly Lock gate = new();
    private TaskCompletionSource<bool>? answer;
    private long round;
    private volatile bool disconnected;

    internal QuitChannel(ProcessStartInfo info, Action requestQuit)
    {
        var name = "frame-" + Guid.NewGuid().ToString("N");
        info.Environment[Variable] = name;
        server = new(name, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, Options);
        _ = ListenAsync(requestQuit);
    }

    internal bool Connected => !disconnected && server.IsConnected;

    // Fixed-size messages. Zero requests a session quit. A positive round approves
    // and its negative vetoes. A late answer can never approve a later attempt.
    private async Task ListenAsync(Action requestQuit)
    {
        try
        {
            await server.WaitForConnectionAsync().ConfigureAwait(false);
            connected.TrySetResult(true);
            var bytes = new byte[sizeof(long)];
            while (true)
            {
                await server.ReadExactlyAsync(bytes).ConfigureAwait(false);
                var vote = BitConverter.ToInt64(bytes);
                if (vote == RendererQuit.Commit) { commitReceived.TrySetResult(); continue; }
                if (vote == 0) { requestQuit(); continue; }
                lock (gate)
                    if (vote == round || vote == -round) answer?.TrySetResult(vote > 0);
            }
        }
        catch (Exception error) when (Disconnected(error)) { }
        finally
        {
            disconnected = true;
            connected.TrySetResult(false);
            commitReceived.TrySetResult();
            lock (gate) answer?.TrySetResult(false);
        }
    }

    internal async Task<bool> AskAsync(bool prepare, CancellationToken cancellation)
    {
        try
        {
            if (!await connected.Task.WaitAsync(cancellation) || !Connected) return false;
            var reply = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            long ticket;
            lock (gate)
            {
                answer = reply;
                ticket = ++round;
            }
            await server.WriteAsync(BitConverter.GetBytes(prepare ? -ticket : ticket), cancellation);
            return await reply.Task.WaitAsync(cancellation);
        }
        catch (Exception error) when (Disconnected(error)) { return false; }
    }

    internal async Task FinishAsync(bool committed, CancellationToken cancellation)
    {
        var outcome = committed ? RendererQuit.Commit : RendererQuit.Abort;
        try
        {
            await server.WriteAsync(BitConverter.GetBytes(outcome), cancellation);
            // The owner's stop callback may close stdin immediately. Give the dispatcher
            // a bounded chance to deliver Committed before that independent EOF wins.
            if (committed) await commitReceived.Task.WaitAsync(cancellation);
        }
        catch (Exception error) when (Disconnected(error))
        {
            // Break the read on the renderer if we couldn't deliver a release.
            Dispose();
        }
    }

    internal static void Attach(FrameApp app)
    {
        var name = Environment.GetEnvironmentVariable(Variable);
        if (name == null) return;
        Environment.SetEnvironmentVariable(Variable, null);
        if (!name.StartsWith("frame-", StringComparison.Ordinal) || !Guid.TryParseExact(name.AsSpan(6), "N", out _))
            throw new InvalidDataException("Invalid desktop session channel.");

        var client = new NamedPipeClientStream(".", name, PipeDirection.InOut, Options);
        var ready = client.ConnectAsync(5000);
        var writing = new SemaphoreSlim(1, 1);
        async Task SendAsync(long vote)
        {
            try
            {
                await ready.ConfigureAwait(false);
                await writing.WaitAsync().ConfigureAwait(false);
                try { await client.WriteAsync(BitConverter.GetBytes(vote)).ConfigureAwait(false); }
                finally { writing.Release(); }
            }
            catch (Exception error) when (Disconnected(error)) { client.Dispose(); }
        }

        var renderer = new RendererQuit(app);
        app.SessionQuit = () => _ = SendAsync(0);
        _ = Task.Run(async () =>
        {
            using (client)
            {
                try
                {
                    await ready;
                    var bytes = new byte[sizeof(long)];
                    while (true)
                    {
                        await client.ReadExactlyAsync(bytes);
                        var ticket = BitConverter.ToInt64(bytes);
                        if (!app.PostRequired(() =>
                        {
                            if (renderer.Receive(ticket) is long vote) _ = SendAsync(vote);
                        })) return;
                    }
                }
                catch (Exception error) when (Disconnected(error)) { }
                finally { app.PostRequired(renderer.Disconnect); }
            }
        });
    }

    private static bool Disconnected(Exception error) =>
        error is IOException or InvalidOperationException or OperationCanceledException or TimeoutException or UnauthorizedAccessException;

    public void Dispose() => server.Dispose();
}

// Owner messages are ordered on the same pipe, including abort before a retry.
// Only the renderer dispatcher touches the local vote and application state.
internal sealed class RendererQuit(FrameApp app)
{
    internal const long Abort = 0, Commit = long.MinValue;
    private long? approved;

    internal long? Receive(long ticket)
    {
        if (ticket is Abort or Commit)
        {
            approved = null;
            app.FinishQuit(ticket == Commit);
            return ticket == Commit ? Commit : null;
        }
        if (ticket > 0)
        {
            approved = app.CanQuit() ? app.QuitRevision : null;
            return approved.HasValue ? ticket : -ticket;
        }
        var revision = approved;
        approved = null;
        return app.PrepareQuit(revision) ? -ticket : ticket;
    }

    internal void Disconnect()
    {
        // A lost control connection with a live stdin restores local quit checks.
        // A committed renderer stays paused until owner shutdown.
        app.SessionQuit = null;
        Receive(Abort);
    }
}
