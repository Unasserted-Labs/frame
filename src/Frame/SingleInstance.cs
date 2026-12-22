using System.IO.Pipes;
using System.Security.Cryptography;
using System.Text;

namespace Frame;

/// <summary>Owns one desktop instance for the current user until disposed.</summary>
public sealed class SingleInstance : IDisposable
{
    const PipeOptions Options = PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly;
    readonly CancellationTokenSource stopping = new();
    readonly Mutex gate;
    readonly Task listener;
    int disposed;

    /// <summary>
    /// Returns the primary lease or signals the running instance and returns null.
    /// The callback runs on a worker and should post to the UI without waiting.
    /// Cancellation and timeout apply to acquisition only.
    /// </summary>
    public static SingleInstance? Acquire(string id, Action activate, TimeSpan? timeout = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        ArgumentNullException.ThrowIfNull(activate);
        var wait = timeout ?? TimeSpan.FromSeconds(3);
        if (wait <= TimeSpan.Zero || wait.TotalMilliseconds > int.MaxValue)
            throw new ArgumentOutOfRangeException(nameof(timeout));
        cancellationToken.ThrowIfCancellationRequested();

        // Keep Unix socket paths short. The name is for routing, the OS enforces access.
        var key = Encoding.UTF8.GetBytes($"{Environment.UserDomainName}\0{Environment.UserName}\0{id}");
        var name = "frame-" + Convert.ToHexString(SHA256.HashData(key).AsSpan(0, 16));

        // Use kernel object lifetime for election, avoiding thread-affine mutex ownership.
        var scope = new NamedWaitHandleOptions { CurrentUserOnly = true, CurrentSessionOnly = false };
        var gate = new Mutex(false, name, scope, out var primary);
        if (primary)
        {
            try { return new SingleInstance(gate, name, activate); }
            catch { gate.Dispose(); throw; }
        }

        gate.Dispose();
        using var client = new NamedPipeClientStream(".", name, PipeDirection.In, Options);
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(wait);
        try
        {
            client.ConnectAsync(deadline.Token).GetAwaiter().GetResult();
            // Keep the client alive until the server has accepted and dispatched the signal.
            // A client that closes before ConnectNamedPipe starts can lose the activation.
            if (client.ReadAsync(new byte[1], deadline.Token).AsTask().GetAwaiter().GetResult() != 0)
                throw new InvalidDataException("Unexpected activation data.");
            return null;
        }
        catch (OperationCanceledException ex) when (!cancellationToken.IsCancellationRequested)
        {
            throw new TimeoutException("The running instance did not respond in time.", ex);
        }
    }

    private SingleInstance(Mutex gate, string name, Action activate)
    {
        this.gate = gate;
        var pipe = new NamedPipeServerStream(name, PipeDirection.Out, 1, PipeTransmissionMode.Byte, Options);
        listener = Task.Run(async () =>
        {
            using (pipe)
            {
                while (!stopping.IsCancellationRequested)
                {
                    try { await pipe.WaitForConnectionAsync(stopping.Token).ConfigureAwait(false); }
                    catch (OperationCanceledException) when (stopping.IsCancellationRequested) { break; }
                    catch (UnauthorizedAccessException) { continue; }

                    // A connection is the entire signal. No paths, URLs or commands are exchanged.
                    if (!stopping.IsCancellationRequested) activate();
                    pipe.Disconnect();
                }
            }
        });
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref disposed, 1) != 0) return;
        stopping.Cancel();
        try { listener.GetAwaiter().GetResult(); }
        finally
        {
            stopping.Dispose();
            gate.Dispose();
        }
    }
}
