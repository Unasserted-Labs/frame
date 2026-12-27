using System.Text.Json;
using System.Text.Json.Serialization.Metadata;

namespace Frame;

public sealed partial class FrameWindow
{
    private delegate Task<CommandReply> AsyncCommand(BridgeRequest request, CancellationToken cancellation);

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

        async Task<CommandReply> Invoke(BridgeRequest request, CancellationToken cancellation)
        {
            var stage = BridgeErrorStage.Deserialize;
            try
            {
                cancellation.ThrowIfCancellationRequested();
                var input = request.Payload.Deserialize(requestType);
                if (input is null) return Failure(request, "invalid_payload", stage);

                stage = BridgeErrorStage.Handler;
                var result = await handler(input, cancellation).ConfigureAwait(false);
                cancellation.ThrowIfCancellationRequested();
                stage = BridgeErrorStage.Serialize;
                return BridgeProtocol.Result(request, result, responseType) is { } message
                    ? new(message) : Failure(request, "response_too_large", stage);
            }
            catch (OperationCanceledException) { return new(BridgeProtocol.Error(request, "cancelled")); }
            catch (Exception error)
            {
                // A JsonException from the handler or response writer still maps to handler_failed.
                var code = stage == BridgeErrorStage.Deserialize && error is JsonException
                    ? "invalid_payload" : "handler_failed";
                return Failure(request, code, stage, error);
            }
        }
    }

    private void DispatchAsyncCommand(BridgeRequest request, AsyncCommand? command)
    {
        if (command == null || runningCommands >= BridgeProtocol.MaxConcurrent)
        {
            SendReply(Failure(request, command == null ? "unknown_command" : "busy"));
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
            CommandReply? reply;
            try { reply = await work.WaitAsync(TimeSpan.FromMilliseconds(request.TimeoutMs), signal.Token).ConfigureAwait(false); }
            catch (OperationCanceledException) { reply = null; }
            catch (TimeoutException error) { reply = Failure(request, "timeout", exception: error); }

            // Return the slot in the same dispatcher turn as a completed result.
            // A timed-out worker that is still running must keep its slot.
            bool completed = work.IsCompleted;
            app.PostRequired(() =>
            {
                if (completed) runningCommands--;
                if (requests?.GetValueOrDefault(request.Id) != signal) return;
                requests.Remove(request.Id);
                signal.Dispose();
                if (reply is { } response && !IsClosed) SendReply(response, worker: true);
            });

            // Even a handler ignoring its token occupies a slot until it actually returns.
            if (!completed)
            {
                try { await stop.CancelAsync().ConfigureAwait(false); }
                catch (Exception) { /* Cancellation callbacks belong to the application. */ }
                await work.ConfigureAwait(false);
                app.PostRequired(() => runningCommands--);
            }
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
