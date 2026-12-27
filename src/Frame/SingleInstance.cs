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
    /// If it throws, the launching client receives an IOException and the owner can accept
    /// subsequent activations. Cancellation and timeout apply to acquisition only.
    /// </summary>
    public static SingleInstance? Acquire(string id, Action activate, TimeSpan? timeout = null,
        CancellationToken cancellationToken = default) =>
        AcquireCore(id, activate, timeout, cancellationToken, true);

    /// <summary>Like Acquire, but a duplicate background launch never opens a window.</summary>
    public static SingleInstance? AcquireQuietly(string id, Action activate) =>
        AcquireCore(id, activate, null, default, false);

    private static SingleInstance? AcquireCore(string id, Action activate, TimeSpan? timeout,
        CancellationToken cancellationToken, bool signal)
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
        if (!signal) return null;
        using var client = new NamedPipeClientStream(".", name, PipeDirection.InOut, Options);
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(wait);
        try
        {
            client.ConnectAsync(deadline.Token).GetAwaiter().GetResult();
            // On Windows, CurrentUserOnly checks the remote ACL during ConnectAsync.
            // The server must not disconnect before the client completes that check.
            client.WriteAsync(new byte[] { 1 }, deadline.Token).AsTask().GetAwaiter().GetResult();
            var ack = new byte[1];
            client.ReadExactlyAsync(ack, deadline.Token).AsTask().GetAwaiter().GetResult();
            if (ack[0] == 0) throw new IOException("The running instance could not complete activation.");
            if (ack[0] != 1) throw new InvalidDataException("Unexpected activation acknowledgment.");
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
        var pipe = new NamedPipeServerStream(name, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, Options);
        listener = Task.Run(async () =>
        {
            using (pipe)
            {
                while (!stopping.IsCancellationRequested)
                {
                    try { await pipe.WaitForConnectionAsync(stopping.Token).ConfigureAwait(false); }
                    catch (OperationCanceledException) when (stopping.IsCancellationRequested) { break; }
                    catch (UnauthorizedAccessException) { continue; }

                    // One fixed signal and acknowledgment, no paths, URLs or command strings.
                    using var deadline = CancellationTokenSource.CreateLinkedTokenSource(stopping.Token);
                    deadline.CancelAfter(TimeSpan.FromSeconds(3));
                    try
                    {
                        var signal = new byte[1];
                        await pipe.ReadExactlyAsync(signal, deadline.Token).ConfigureAwait(false);
                        if (signal[0] != 1 || stopping.IsCancellationRequested) continue;
                        // An application fault belongs to this activation. Keep the listener
                        // alive with the lease and never send exception details to the caller.
                        try { activate(); }
                        catch (Exception error)
                        {
                            signal[0] = 0;
                            LifetimeErrors.Report("FRAME activation failed ({0}).", error);
                        }
                        await pipe.WriteAsync(signal, deadline.Token).ConfigureAwait(false);
                        // Disconnect discards unread bytes on Windows. Wait for the client to close.
                        await pipe.ReadAsync(signal, deadline.Token).ConfigureAwait(false);
                    }
                    catch (IOException) { } // The peer may exit during the exchange.
                    catch (OperationCanceledException) when (deadline.IsCancellationRequested) { }
                    finally { pipe.Disconnect(); }
                }
            }
        });
    }

    /// <summary>Release the activation endpoint and wait for the listener to stop. Call outside the activation handler.</summary>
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
