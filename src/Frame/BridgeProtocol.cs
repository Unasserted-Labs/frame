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

// Capture the host's channel at authentication. Workers must never read a newer document's channel.
internal readonly record struct BridgeRequest(Guid Channel, long Id, string Command, JsonElement Payload = default,
    int TimeoutMs = 0, long CancelId = 0, Guid Confirmation = default, bool HashChanged = false, bool Dialog = false)
{
    public bool Typed => TimeoutMs != 0;
    public int Version => Dialog ? 3 : Typed ? 2 : 1;
}

// Keep JSON transport independent of the window and of any application command handlers.
internal static class BridgeProtocol
{
    internal const int MaxMessageLength = 65_536;
    internal const int MaxConcurrent = 32;

    internal static bool ValidName(string name) => name.Length is > 0 and <= 64 && name.All(char.IsAsciiLetterOrDigit);

    internal static bool TryReadRequest(string message, string token, Guid channel, long lastRequest, out BridgeRequest request)
    {
        request = default;
        if (message is not { Length: > 0 and <= MaxMessageLength }) return false;
        try
        {
            using var data = JsonDocument.Parse(message, new JsonDocumentOptions { MaxDepth = 32, AllowDuplicateProperties = false });
            var root = data.RootElement;
            if (root.ValueKind != JsonValueKind.Object ||
                !root.TryGetProperty("v", out var version) || !version.TryGetInt32(out var v) || v is not (1 or 2 or 3) ||
                !root.TryGetProperty("id", out var number) || !number.TryGetInt64(out var id) ||
                id <= lastRequest || id > 9_007_199_254_740_991L ||
                !root.TryGetProperty("token", out var proof) || !proof.ValueEquals(token)) return false;

            if (v == 1 && root.GetPropertyCount() == 4 && root.TryGetProperty("hashChanged", out var hash) &&
                hash.ValueKind == JsonValueKind.True)
            {
                request = new(channel, id, string.Empty, HashChanged: true);
                return true;
            }
            if (v == 1 && root.GetPropertyCount() == 4 && root.TryGetProperty("confirm", out var nonce) &&
                nonce.TryGetGuid(out var confirmation) && confirmation != Guid.Empty)
            {
                request = new(channel, id, string.Empty, Confirmation: confirmation);
                return true;
            }
            if (v == 2 && root.GetPropertyCount() == 4 && root.TryGetProperty("cancel", out var target) &&
                target.TryGetInt64(out var cancelId) && cancelId > 0 && cancelId < id)
            {
                request = new(channel, id, string.Empty, CancelId: cancelId);
                return true;
            }

            if (!root.TryGetProperty("command", out var name) || name.GetString() is not { } command ||
                !ValidName(command)) return false;
            if (v is 1 or 3)
            {
                if (message.Length > 512 || root.GetPropertyCount() != 4) return false;
                request = new(channel, id, command, Dialog: v == 3);
                return true;
            }
            if (root.GetPropertyCount() != 6 || !root.TryGetProperty("payload", out var payload) ||
                !root.TryGetProperty("timeoutMs", out var timeout) || !timeout.TryGetInt32(out var ms) ||
                ms is < 1 or > 120_000) return false;
            request = new(channel, id, command, payload.Clone(), ms);
            return true;
        }
        catch (Exception error) when (error is JsonException or InvalidOperationException or ArgumentException)
        {
            // Invalid JSON and malformed Unicode must never unwind into a native callback.
            return false;
        }
    }

    // Keep the bridge trim-safe and avoid runtime metadata for anonymous types.
    internal static string Challenge(string token, Guid channel) => Encode(channel, token, 0, null)!;
    internal static string Revoked(Guid channel) => $$"""{"v":1,"channel":"{{channel}}","revoked":true}""";
    internal static string Resumed(Guid channel) => $$"""{"v":1,"channel":"{{channel}}","resumed":true}""";
    internal static string CancelThrough(Guid channel, long id) =>
        $$"""{"v":1,"channel":"{{channel}}","cancelThrough":{{id}}}""";
    internal static string Confirm(Guid channel, Guid nonce) =>
        $$"""{"v":1,"channel":"{{channel}}","confirm":"{{nonce}}"}""";
    internal static string DialogOpened(in BridgeRequest request) =>
        $$"""{"v":{{request.Version}},"channel":"{{request.Channel}}","id":{{request.Id}},"dialog":true}""";
    // A null return means the envelope exceeded the limit. A valid null value still has an envelope.
    internal static string? Reply(in BridgeRequest request, string? value) =>
        value is { Length: > MaxMessageLength } ? null : Encode(request.Channel, null, request.Id, value, request.Version);
    internal static string Error(in BridgeRequest request, string error) =>
        request.Version != 1 ? $$"""{"v":{{request.Version}},"channel":"{{request.Channel}}","id":{{request.Id}},"error":"{{error}}"}"""
            : Encode(request.Channel, null, request.Id, null)!;

    internal static string? Result<T>(in BridgeRequest request, T value, JsonTypeInfo<T> type) =>
        EncodeTyped(request.Id, request.Channel, null, value, type);

    internal static string? Event<T>(Guid channel, string name, T value, JsonTypeInfo<T> type) =>
        EncodeTyped(0, channel, name, value, type);

    private static string? EncodeTyped<T>(long id, Guid channel, string? name, T value, JsonTypeInfo<T> type)
    {
        var data = new ArrayBufferWriter<byte>(256);
        using (var writer = new Utf8JsonWriter(data))
        {
            writer.WriteStartObject();
            writer.WriteNumber("v", 2);
            writer.WriteString("channel", channel);
            if (name == null) writer.WriteNumber("id", id);
            else writer.WriteString("event", name);
            writer.WritePropertyName("value");
            JsonSerializer.Serialize(writer, value, type);
            writer.WriteEndObject();
        }
        return data.WrittenCount <= MaxMessageLength ? Encoding.UTF8.GetString(data.WrittenSpan) : null;
    }

    private static string? Encode(Guid channel, string? challenge, long id, string? value, int version = 1)
    {
        var data = new ArrayBufferWriter<byte>(128);
        using (var writer = new Utf8JsonWriter(data))
        {
            writer.WriteStartObject();
            writer.WriteNumber("v", version);
            writer.WriteString("channel", channel);
            if (challenge != null) writer.WriteString("token", challenge);
            else
            {
                writer.WriteNumber("id", id);
                writer.WriteString("value", value);
            }
            writer.WriteEndObject();
        }
        return data.WrittenCount <= MaxMessageLength ? Encoding.UTF8.GetString(data.WrittenSpan) : null;
    }
}
