using System.Buffers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;

namespace Frame;

/// <summary>JavaScript adapter for the WebView2 and WebKit message channels.</summary>
public static class FrameScript
{
    /// <summary>Serve this script before your frontend entry point to install window.frameDesktop.</summary>
    public static string Source { get; } = Read();

    private static string Read()
    {
        using var reader = new StreamReader(typeof(FrameScript).Assembly.GetManifestResourceStream("Frame.js")!);
        return reader.ReadToEnd();
    }
}

internal readonly record struct BridgeRequest(long Id, string Command, JsonElement Payload = default,
    int TimeoutMs = 0, long CancelId = 0)
{
    public bool Typed => TimeoutMs != 0;
}

// Keep JSON transport independent of the window and of any application command handlers.
internal static class BridgeProtocol
{
    internal const int MaxMessageLength = 65_536;
    internal const int MaxConcurrent = 32;

    internal static bool ValidName(string name) => name.Length is > 0 and <= 64 && name.All(char.IsAsciiLetterOrDigit);

    internal static bool TryReadRequest(string message, string token, long lastRequest, out BridgeRequest request)
    {
        request = default;
        if (message is not { Length: > 0 and <= MaxMessageLength }) return false;
        try
        {
            using var data = JsonDocument.Parse(message, new JsonDocumentOptions { MaxDepth = 32, AllowDuplicateProperties = false });
            var root = data.RootElement;
            if (root.ValueKind != JsonValueKind.Object ||
                !root.TryGetProperty("v", out var version) || !version.TryGetInt32(out var v) || v is not (1 or 2) ||
                !root.TryGetProperty("id", out var number) || !number.TryGetInt64(out var id) ||
                id <= lastRequest || id > 9_007_199_254_740_991L ||
                !root.TryGetProperty("token", out var proof) || !proof.ValueEquals(token)) return false;

            if (v == 2 && root.GetPropertyCount() == 4 && root.TryGetProperty("cancel", out var target) &&
                target.TryGetInt64(out var cancelId) && cancelId > 0 && cancelId < id)
            {
                request = new(id, string.Empty, CancelId: cancelId);
                return true;
            }

            if (!root.TryGetProperty("command", out var name) || name.GetString() is not { } command ||
                !ValidName(command)) return false;
            if (v == 1)
            {
                if (message.Length > 512 || root.GetPropertyCount() != 4) return false;
                request = new(id, command);
                return true;
            }
            if (root.GetPropertyCount() != 6 || !root.TryGetProperty("payload", out var payload) ||
                !root.TryGetProperty("timeoutMs", out var timeout) || !timeout.TryGetInt32(out var ms) ||
                ms is < 1 or > 120_000) return false;
            request = new(id, command, payload.Clone(), ms);
            return true;
        }
        catch (Exception error) when (error is JsonException or InvalidOperationException or ArgumentException)
        {
            // Invalid JSON and malformed Unicode must never unwind into a native callback.
            return false;
        }
    }

    // Keep the bridge trim-safe and avoid runtime metadata for anonymous types.
    internal static string Challenge(string token, Guid channel) => Encode(token, 0, null, channel);
    internal static string Reply(long id, string? value) => Encode(null, id, value is { Length: > MaxMessageLength } ? null : value);
    internal static string Error(long id, string error) => $$"""{"v":2,"id":{{id}},"error":"{{error}}"}""";

    internal static string Result<T>(long id, T value, JsonTypeInfo<T> type) =>
        EncodeTyped(id, default, null, value, type) ?? Error(id, "response_too_large");

    internal static string? Event<T>(Guid channel, string name, T value, JsonTypeInfo<T> type) =>
        EncodeTyped(0, channel, name, value, type);

    private static string? EncodeTyped<T>(long id, Guid channel, string? name, T value, JsonTypeInfo<T> type)
    {
        var data = new ArrayBufferWriter<byte>(256);
        using (var writer = new Utf8JsonWriter(data))
        {
            writer.WriteStartObject();
            writer.WriteNumber("v", 2);
            if (name == null) writer.WriteNumber("id", id);
            else
            {
                writer.WriteString("channel", channel);
                writer.WriteString("event", name);
            }
            writer.WritePropertyName("value");
            JsonSerializer.Serialize(writer, value, type);
            writer.WriteEndObject();
        }
        return data.WrittenCount <= MaxMessageLength ? Encoding.UTF8.GetString(data.WrittenSpan) : null;
    }

    private static string Encode(string? challenge, long id, string? value, Guid channel = default)
    {
        var data = new ArrayBufferWriter<byte>(128);
        using (var writer = new Utf8JsonWriter(data))
        {
            writer.WriteStartObject();
            writer.WriteNumber("v", 1);
            if (challenge != null)
            {
                writer.WriteString("token", challenge);
                writer.WriteString("channel", channel);
            }
            else
            {
                writer.WriteNumber("id", id);
                writer.WriteString("value", value);
            }
            writer.WriteEndObject();
        }
        return data.WrittenCount <= MaxMessageLength ? Encoding.UTF8.GetString(data.WrittenSpan) : Reply(id, null);
    }
}
