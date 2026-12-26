using System.Text.Json;
using System.Text.Json.Serialization.Metadata;

namespace Frame;

public sealed partial class FrameWindow
{
    private delegate Task<string> AsyncCommand(BridgeRequest request, CancellationToken cancellation);

    // Only the dispatcher mutates these entries. An id can be reused in a new document,
    // so completing a request requires both its id and its original cancellation source.
    private Dictionary<long, CancellationTokenSource>? requests;
    private int runningCommands;

    /// <summary>
    /// Bind a typed command for frameDesktop.invoke using JSON metadata, including source-generated metadata.
    /// The handler runs on a worker thread. Use FrameApp.Post for UI work and observe cancellation.
    /// </summary>
    public void BindAsync<TRequest, TResponse>(string command, JsonTypeInfo<TRequest> requestType,
        JsonTypeInfo<TResponse> responseType, Func<TRequest, CancellationToken, ValueTask<TResponse>> handler)
    {
        ArgumentNullException.ThrowIfNull(requestType);
        ArgumentNullException.ThrowIfNull(responseType);
        ArgumentNullException.ThrowIfNull(handler);
        Register(command, new(Async: Invoke));

        async Task<string> Invoke(BridgeRequest request, CancellationToken cancellation)
        {
            try
            {
                cancellation.ThrowIfCancellationRequested();
                TRequest? input;
                try { input = request.Payload.Deserialize(requestType); }
                catch (JsonException) { return BridgeProtocol.Error(request.Id, "invalid_payload"); }
                if (input is null) return BridgeProtocol.Error(request.Id, "invalid_payload");

                var result = await handler(input, cancellation).ConfigureAwait(false);
                cancellation.ThrowIfCancellationRequested();
                return BridgeProtocol.Result(request.Id, result, responseType);
            }
            catch (OperationCanceledException) { return BridgeProtocol.Error(request.Id, "cancelled"); }
            catch (Exception) { return BridgeProtocol.Error(request.Id, "handler_failed"); }
        }
    }

    private void DispatchAsyncCommand(BridgeRequest request, AsyncCommand? command)
    {
        if (command == null || runningCommands >= BridgeProtocol.MaxConcurrent)
        {
            native.Send(BridgeProtocol.Error(request.Id, command == null ? "unknown_command" : "busy"));
            return;
        }

        var signal = new CancellationTokenSource();
        (requests ??= []).Add(request.Id, signal);
        runningCommands++;
        _ = ExecuteCommand(request, command, signal);
    }

    private async Task ExecuteCommand(BridgeRequest request, AsyncCommand command, CancellationTokenSource signal)
    {
        var lifetime = app.Commands;
        lifetime.Begin();
        try
        {
            // Never run application code (including its cancellation callbacks) on the UI thread.
            using var stop = new CancellationTokenSource();
            var work = Task.Run(() => command(request, stop.Token));
            string? reply;
            try { reply = await work.WaitAsync(TimeSpan.FromMilliseconds(request.TimeoutMs), signal.Token).ConfigureAwait(false); }
            catch (OperationCanceledException) { reply = null; }
            catch (TimeoutException) { reply = BridgeProtocol.Error(request.Id, "timeout"); }

            app.Post(() =>
            {
                if (requests?.GetValueOrDefault(request.Id) != signal) return;
                requests.Remove(request.Id);
                signal.Dispose();
                if (reply != null && !IsClosed) native.Send(reply);
            });

            // Even a handler ignoring its token occupies a slot until it actually returns.
            if (!work.IsCompleted)
            {
                try { await stop.CancelAsync().ConfigureAwait(false); }
                catch (Exception) { /* Cancellation callbacks belong to the application. */ }
                await work.ConfigureAwait(false);
            }
            app.Post(() => runningCommands--);
        }
        finally { lifetime.End(); }
    }

    private void CancelRequest(long id)
    {
        if (requests == null || !requests.Remove(id, out var signal)) return;
        signal.Cancel();
        signal.Dispose();
    }

    private void CancelRequests()
    {
        if (requests == null) return;
        foreach (var signal in requests.Values)
        {
            signal.Cancel();
            signal.Dispose();
        }
        requests.Clear();
    }
}
