using System.Buffers;
using System.Text;
using System.Security.Cryptography;
using System.Text.Json;

namespace Frame;

public static class FrameScript
{
    public static string Source { get; } = Read();

    private static string Read()
    {
        using var reader = new StreamReader(typeof(FrameScript).Assembly.GetManifestResourceStream("Frame.js")!);
        return reader.ReadToEnd();
    }
}

public sealed partial class FrameWindow
{
    private readonly Dictionary<string, Func<string?>> commands = new(StringComparer.Ordinal);
    private string? token;
    private long lastRequest;
    private bool busy;
    private Uri? document, pending;
    private long navigation;
    private bool committed;

    /// <summary>Register a zero-argument command during window configuration. Only strings or null cross back.</summary>
    public void Bind(string command, Func<string?> handler)
    {
        app.VerifyAccess();
        ObjectDisposedException.ThrowIf(IsClosed, this);
        ArgumentNullException.ThrowIfNull(handler);
        ArgumentException.ThrowIfNullOrWhiteSpace(command);
        if (options.Panel != null || !app.Features.HasFlag(Features.DocumentMessages)) throw new NotSupportedException();
        if (command.Length > 64 || !command.All(char.IsAsciiLetterOrDigit))
            throw new ArgumentException("Use short alphanumeric command names.", nameof(command));
        commands.Add(command, handler);
    }

    private bool Allowed(Uri target)
    {
        var page = options.Source;
        if (IsClosed || target is not { IsAbsoluteUri: true } || target.UserInfo.Length != 0) return false;
        if (page.IsFile) return target.IsFile && target == page;
        return target.Scheme == page.Scheme && target.Host == page.Host && target.Port == page.Port &&
            (target.AbsolutePath == page.AbsolutePath || options.AdditionalPaths.Contains(target.AbsolutePath));
    }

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
        if (commands.Count != 0)
        {
            // Linux identifies the top page, even when an iframe posts. Issue the challenge
            // only to the top-level JS context. Never allow frames in a privileged document.
            lastRequest = 0;
            token = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
            native.Send(Encode(token, 0, null));
        }
        Ready?.Invoke();
    }

    // Keep the bridge trim-safe and avoid runtime metadata for anonymous types.
    private static string Encode(string? challenge, long id, string? value)
    {
        var data = new ArrayBufferWriter<byte>(128);
        using (var writer = new Utf8JsonWriter(data))
        {
            writer.WriteStartObject();
            writer.WriteNumber("v", 1);
            if (challenge != null) writer.WriteString("token", challenge);
            else
            {
                writer.WriteNumber("id", id);
                writer.WriteString("value", value);
            }
            writer.WriteEndObject();
        }
        return Encoding.UTF8.GetString(data.WrittenSpan);
    }

    private void Receive(Uri source, string message)
    {
        if (token is not { } current || busy || !Allowed(source) || message is not { Length: > 0 and <= 512 }) return;
        // A history update before a hash change can also change the query without
        // committing. Require the reported destination and proof from the existing page.
        if (pending != null && (source.AbsoluteUri != pending.AbsoluteUri || document?.Fragment == source.Fragment)) return;
        long id;
        Func<string?>? handler;
        try
        {
            using var data = JsonDocument.Parse(message, new JsonDocumentOptions { MaxDepth = 2 });
            var request = data.RootElement;
            if (request.ValueKind != JsonValueKind.Object || request.EnumerateObject().Count() != 4 ||
                !request.TryGetProperty("v", out var version) || version.ValueKind != JsonValueKind.Number ||
                !version.TryGetInt32(out var v) || v != 1 ||
                !request.TryGetProperty("id", out var number) || number.ValueKind != JsonValueKind.Number ||
                !number.TryGetInt64(out id) || id <= lastRequest ||
                !request.TryGetProperty("token", out var proof) || proof.ValueKind != JsonValueKind.String ||
                !proof.ValueEquals(current) ||
                !request.TryGetProperty("command", out var name) || name.ValueKind != JsonValueKind.String ||
                !commands.TryGetValue(name.GetString()!, out handler)) return;
        }
        catch (Exception error) when (error is JsonException or InvalidOperationException or ArgumentException) { return; }

        document = source;
        pending = null;
        var started = navigation;
        lastRequest = id;
        busy = true;
        try
        {
            string? value;
            try { value = handler(); }
            catch (Exception) { value = null; } // Native exception text can contain local paths.
            // A modal picker can pump a nested event loop. Re-check document lifetime after it returns.
            if (!IsClosed && token == current && started == navigation)
                native.Send(Encode(null, id, value));
        }
        finally { busy = false; }
    }
}
