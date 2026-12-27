using System.Security.Cryptography;

namespace Frame;

public sealed partial class FrameWindow
{
    private readonly record struct Command(Func<string?>? Sync = null, AsyncCommand? Async = null);
    private readonly record struct CommandReply(string Message, BridgeError? Error = null);

    private readonly Dictionary<string, Command> commands = new(StringComparer.Ordinal);
    private string? token;
    // Scope replies, events and resume messages without exposing the request token again.
    private Guid documentChannel;
    private Guid confirmation;
    private long lastRequest;
    private BridgeRequest? dispatcherRequest;
    private Uri? document, pending;
    private long navigation;
    private bool committed;

    /// <summary>Register a zero-argument command during window configuration. Only strings or null cross back.</summary>
    public void Bind(string command, Func<string?> handler)
    {
        ArgumentNullException.ThrowIfNull(handler);
        Register(command, new(Sync: handler));
    }

    private void Register(string command, Command handler)
    {
        app.VerifyAccess();
        ObjectDisposedException.ThrowIf(IsClosed, this);
        ArgumentException.ThrowIfNullOrWhiteSpace(command);
        if (options.Panel != null || !app.Features.HasFlag(Features.DocumentMessages)) throw new NotSupportedException();
        if (!BridgeProtocol.ValidName(command))
            throw new ArgumentException("Use short alphanumeric command names.", nameof(command));
        commands.Add(command, handler);
    }

    private bool Allowed(Uri target) => !IsClosed && options.AllowsDocument(target);

    private void Popup(Uri target)
    {
        // The native popup stays suppressed. The application may hand off a separate approved URL.
        if (document != null && pending == null && !IsClosed && target is { IsAbsoluteUri: true, Scheme: "https" or "http", UserInfo.Length: 0 }
            && !target.IsLoopback && options.ExternalLink is { } open)
        {
            var active = navigation;
            app.PostRequired(() => { if (!IsClosed && document != null && active == navigation) open(target); });
        }
    }

    private bool Navigate(Uri target)
    {
        // A denied attempt doesn't tell us whether an earlier approved load stopped.
        if (!Allowed(target)) return false;
        navigation++;
        confirmation = default;
        bool interrupted = dispatcherRequest != null || requests is { Count: > 0 };
        CancelRequests();
        // Uri equality ignores the fragment. This is the same document even when several
        // anchors are followed between messages.
        if (document != null && document == target && document.Fragment != target.Fragment)
        {
            document = target;
            pending = null;
            // Rapid A -> B -> A can finish before either hashchange handler runs.
            if (interrupted && token != null)
            {
                var channel = documentChannel;
                var cutoff = lastRequest;
                app.PostRequired(() =>
                {
                    if (!IsClosed && token != null && channel == documentChannel)
                        native.Send(BridgeProtocol.CancelThrough(channel, cutoff));
                });
            }
        }
        else pending = target;
        return true;
    }

    private void OnNavigationCancelled(Uri surviving)
    {
        // Preserve the challenge, replay counter and event channel. Requests cancelled
        // by Navigate stay cancelled, including a picker in a nested dispatcher loop.
        if (committed || pending == null || document == null || !Allowed(surviving)) return;
        if (document.AbsoluteUri != surviving.AbsoluteUri)
        {
            // History state can change without a bridge call. Require a fresh proof
            // from the original page before restoring commands or sending any data.
            if (token != null)
            {
                confirmation = Guid.NewGuid();
                native.Send(BridgeProtocol.Confirm(documentChannel, confirmation));
            }
            return;
        }
        ResumeDocument();
    }

    private void ResumeDocument()
    {
        confirmation = default;
        pending = null;
        // Without pagehide, the adapter still holds promises for work we cancelled.
        // Limit the release to ids already admitted so delayed delivery spares newer calls.
        if (token != null && lastRequest > 0)
            native.Send(BridgeProtocol.CancelThrough(documentChannel, lastRequest));
    }

    private void Loading(Uri target)
    {
        app.DocumentChanged();
        navigation++;
        CancelRequests();
        // The old document has gone, even if the replacement fails to finish.
        document = pending = null;
        confirmation = default;
        token = null;
        committed = true;
    }

    private void Loaded(Uri target)
    {
        // Some providers report completion of the original page after a vetoed redirect.
        if (!committed) { OnNavigationCancelled(target); return; }
        pending = null;
        committed = false;
        if (!Allowed(target)) return;
        document = target;
        if (commands.Count != 0 || options.EnableEvents)
        {
            // Linux identifies the top page, even when an iframe posts. Issue the challenge
            // only to the top-level JS context. Never allow frames in a privileged document.
            lastRequest = 0;
            token = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
            documentChannel = Guid.NewGuid();
            native.Send(BridgeProtocol.Challenge(token, documentChannel));
        }
        Ready?.Invoke();
    }

    private CommandReply Failure(in BridgeRequest request, string code,
        BridgeErrorStage stage = BridgeErrorStage.Dispatch, Exception? exception = null) =>
        new(BridgeProtocol.Error(request, code), app.DescribeBridgeError(windowId, request.Command, code, stage, exception));

    private void SendReply(CommandReply reply, bool worker = false)
    {
        native.Send(reply.Message);
        if (reply.Error is { } error) app.ReportBridgeError(error, worker);
    }

    private void Receive(Uri source, string message)
    {
        if (token is not { } current || !Allowed(source)) return;
        if (!BridgeProtocol.TryReadRequest(message, current, documentChannel, lastRequest, out var request)) return;
        if (request.Confirmation != Guid.Empty)
        {
            if (pending == null || confirmation != request.Confirmation) return;
            document = source;
            ResumeDocument();
            lastRequest = request.Id;
            return;
        }
        // History routers can change paths without a commit. A provisional URL
        // alone cannot establish that the page completed a hash transition.
        if (pending != null && (confirmation != Guid.Empty || source.AbsoluteUri != pending.AbsoluteUri ||
            (!request.HashChanged && (document?.AbsolutePath != source.AbsolutePath || document.Fragment == source.Fragment)))) return;

        document = source;
        pending = null;
        lastRequest = request.Id;
        if (request.HashChanged) return;
        if (request.CancelId != 0)
        {
            CancelRequest(request.CancelId);
            return;
        }
        if (app.QuitState != SessionQuitState.Running)
        {
            SendReply(Failure(request, "busy"));
            return;
        }
        commands.TryGetValue(request.Command, out var command);
        if (request.Typed)
        {
            DispatchAsyncCommand(request, command.Async);
            return;
        }
        if (dispatcherRequest != null || command.Sync is not { } handler)
        {
            // A missing command or nested modal picker must not strand an authenticated caller.
            SendReply(Failure(request, dispatcherRequest != null ? "busy" : "unknown_command"));
            return;
        }
        var started = navigation;
        dispatcherRequest = request;
        try
        {
            string? value = null;
            Exception? failure = null;
            try { value = handler(); }
            catch (OperationCanceledException error) { failure = error; }
            catch (Exception error) { failure = error; }
            // A modal picker can pump a nested event loop. Re-check document lifetime after it returns.
            if (IsClosed || token != current || started != navigation) return;
            if (failure is OperationCanceledException) native.Send(BridgeProtocol.Error(request, "cancelled"));
            else if (failure != null) SendReply(Failure(request, "handler_failed", BridgeErrorStage.Handler, failure));
            else if (BridgeProtocol.Reply(request, value) is { } reply) native.Send(reply);
            else SendReply(Failure(request, "response_too_large", BridgeErrorStage.Serialize));
        }
        finally { dispatcherRequest = null; }
    }
}
