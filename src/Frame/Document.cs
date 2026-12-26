using System.Security.Cryptography;

namespace Frame;

public sealed partial class FrameWindow
{
    private readonly record struct Command(Func<string?>? Sync = null, AsyncCommand? Async = null);
    private readonly Dictionary<string, Command> commands = new(StringComparer.Ordinal);
    private string? token;
    private long lastRequest;
    private bool busy;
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
            app.Post(() => { if (!IsClosed && document != null && active == navigation) open(target); });
        }
    }

    private bool Navigate(Uri target)
    {
        if (!Allowed(target)) { pending = null; return false; }
        navigation++;
        CancelRequests();
        // Uri equality ignores the fragment. This is the same document even when several
        // anchors are followed between messages.
        if (document != null && document == target && document.Fragment != target.Fragment)
        {
            document = target;
            pending = null;
        }
        else pending = target;
        return true;
    }

    private void Loading(Uri target)
    {
        navigation++;
        CancelRequests();
        // The old document has gone, even if the replacement fails to finish.
        document = pending = null;
        token = null;
        committed = true;
    }

    private void Loaded(Uri target)
    {
        pending = null;
        // WebKit can report completion for the old page after a cancelled redirect.
        if (!committed) return;
        committed = false;
        if (!Allowed(target)) return;
        document = target;
        if (commands.Count != 0 || options.EnableEvents)
        {
            // Linux identifies the top page, even when an iframe posts. Issue the challenge
            // only to the top-level JS context. Never allow frames in a privileged document.
            lastRequest = 0;
            token = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
            eventChannel = Guid.NewGuid();
            native.Send(BridgeProtocol.Challenge(token, eventChannel));
        }
        Ready?.Invoke();
    }

    private void Receive(Uri source, string message)
    {
        if (token is not { } current || !Allowed(source)) return;
        // A history update before a hash change can also change the query without
        // committing. Require the reported destination and proof from the existing page.
        if (pending != null && (source.AbsoluteUri != pending.AbsoluteUri || document?.Fragment == source.Fragment)) return;
        if (!BridgeProtocol.TryReadRequest(message, current, lastRequest, out var request)) return;

        document = source;
        pending = null;
        lastRequest = request.Id;
        if (request.CancelId != 0)
        {
            CancelRequest(request.CancelId);
            return;
        }
        commands.TryGetValue(request.Command, out var command);
        if (request.Typed)
        {
            DispatchAsyncCommand(request, command.Async);
            return;
        }
        if (busy || command.Sync is not { } handler)
        {
            // A missing command or nested modal picker must not strand an authenticated caller.
            native.Send(BridgeProtocol.Reply(request.Id, null));
            return;
        }
        var started = navigation;
        busy = true;
        try
        {
            string? value;
            try { value = handler(); }
            catch (Exception) { value = null; } // Native exception text can contain local paths.
            // A modal picker can pump a nested event loop. Re-check document lifetime after it returns.
            if (!IsClosed && token == current && started == navigation)
                native.Send(BridgeProtocol.Reply(request.Id, value));
        }
        finally { busy = false; }
    }
}
