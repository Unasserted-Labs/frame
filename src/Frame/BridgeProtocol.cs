using System.Buffers;
using System.Text;
using System.Text.Json;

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

// Keep JSON transport independent of the window and of any application command handlers.
internal static class BridgeProtocol
{
    internal const int MaxMessageLength = 512;
    internal const int MaxCommandLength = 64;

    internal static bool TryReadRequest(string message, string token, long lastRequest, out long id, out string command)
    {
        id = 0;
        command = string.Empty;
        if (message is not { Length: > 0 and <= MaxMessageLength }) return false;

        try
        {
            using var data = JsonDocument.Parse(message, new JsonDocumentOptions { MaxDepth = 2 });
            var request = data.RootElement;
            if (request.ValueKind != JsonValueKind.Object || request.EnumerateObject().Count() != 4)
                return false;
            if (!request.TryGetProperty("v", out var version) || version.ValueKind != JsonValueKind.Number ||
                !version.TryGetInt32(out var v) || v != 1)
                return false;
            if (!request.TryGetProperty("id", out var number) || number.ValueKind != JsonValueKind.Number ||
                !number.TryGetInt64(out id) || id <= lastRequest)
                return false;
            if (!request.TryGetProperty("token", out var proof) || proof.ValueKind != JsonValueKind.String ||
                !proof.ValueEquals(token))
                return false;
            if (!request.TryGetProperty("command", out var name) || name.ValueKind != JsonValueKind.String)
                return false;

            command = name.GetString()!;
            return command.Length is > 0 and <= MaxCommandLength;
        }
        catch (Exception error) when (error is JsonException or InvalidOperationException or ArgumentException)
        {
            // Invalid JSON and malformed Unicode must never unwind into a native callback.
            return false;
        }
    }

    // Keep the bridge trim-safe and avoid runtime metadata for anonymous types.
    internal static string Challenge(string token) => Encode(token, 0, null);
    internal static string Reply(long id, string? value) => Encode(null, id, value);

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
}
