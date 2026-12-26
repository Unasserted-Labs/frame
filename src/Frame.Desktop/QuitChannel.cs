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
    private readonly Lock gate = new();
    private TaskCompletionSource<bool>? answer;
    private long round;

    internal QuitChannel(ProcessStartInfo info, Action requestQuit)
    {
        var name = "frame-" + Guid.NewGuid().ToString("N");
        info.Environment[Variable] = name;
        server = new(name, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, Options);
        _ = ListenAsync(requestQuit);
    }

    internal bool Connected => server.IsConnected;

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
                if (vote == 0) { requestQuit(); continue; }
                lock (gate)
                    if (vote == round || vote == -round) answer?.TrySetResult(vote > 0);
            }
        }
        catch (Exception error) when (Disconnected(error)) { }
        finally
        {
            connected.TrySetResult(false);
            lock (gate) answer?.TrySetResult(false);
        }
    }

    internal async Task<bool> AskAsync(bool confirm, CancellationToken cancellation)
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
            await server.WriteAsync(BitConverter.GetBytes(confirm ? -ticket : ticket), cancellation);
            return await reply.Task.WaitAsync(cancellation);
        }
        catch (Exception error) when (Disconnected(error)) { return false; }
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
            catch (Exception error) when (Disconnected(error)) { }
        }

        long? approved = null;
        void Respond(long ticket)
        {
            if (ticket > 0)
            {
                approved = app.CanQuit() ? app.QuitRevision : null;
                _ = SendAsync(approved.HasValue ? ticket : -ticket);
            }
            else
            {
                _ = SendAsync(approved == app.QuitRevision ? -ticket : ticket);
                approved = null;
            }
        }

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
                        if (ticket == 0 || !app.Post(() => Respond(ticket))) return;
                    }
                }
                catch (Exception error) when (Disconnected(error))
                {
                    // If the control connection fails while stdin remains live, restore
                    // the local quit checks. The owner cannot assume this peer consented.
                    app.Post(() => app.SessionQuit = null);
                }
            }
        });
    }

    private static bool Disconnected(Exception error) =>
        error is IOException or InvalidOperationException or OperationCanceledException or TimeoutException or UnauthorizedAccessException;

    public void Dispose() => server.Dispose();
}
