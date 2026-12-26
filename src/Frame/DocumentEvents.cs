using System.Text.Json.Serialization.Metadata;

namespace Frame;

public sealed partial class FrameWindow
{
    // The adapter can discard delayed events without putting the command token on the wire again.
    private Guid eventChannel;

    /// <summary>
    /// Send a named JSON event to the current document on the dispatcher. Bind a command or set
    /// <see cref="WindowOptions.EnableEvents"/> first. Returns false without an active document,
    /// during navigation or if the envelope exceeds 65,536 bytes. Delivery is not acknowledged.
    /// Invalid arguments and serialization errors throw.
    /// </summary>
    public bool TryEmit<T>(string name, T payload, JsonTypeInfo<T> type)
    {
        app.VerifyAccess();
        ArgumentNullException.ThrowIfNull(type);
        ArgumentNullException.ThrowIfNull(name);
        if (!BridgeProtocol.ValidName(name))
            throw new ArgumentException("Use short alphanumeric event names.", nameof(name));
        if (token is not { } current || document == null || pending != null || IsClosed || LastFailure != null)
            return false;

        var started = navigation;
        var message = BridgeProtocol.Event(eventChannel, name, payload, type);
        // User-defined getters and converters can reenter the dispatcher and replace the document.
        if (message == null || token != current || navigation != started || pending != null || IsClosed)
            return false;
        native.Send(message);
        return true;
    }
}
