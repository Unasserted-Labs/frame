using System.Text.Json;

namespace Frame;

/// <summary>Operation that failed while handling an authenticated bridge command.</summary>
public enum BridgeErrorStage
{
    /// <summary>Command lookup, admission or deadline enforcement.</summary>
    Dispatch,
    /// <summary>Reading the typed request, before calling the handler.</summary>
    Deserialize,
    /// <summary>Running the registered handler.</summary>
    Handler,
    /// <summary>Encoding the response, including the envelope size check.</summary>
    Serialize
}

/// <summary>
/// Host-only failure details. Exceptions and JSON paths may contain sensitive information.
/// No request body, reply value or document token is attached by FRAME.
/// </summary>
public sealed class BridgeError
{
    internal BridgeError(string windowId, string command, string code, BridgeErrorStage stage, Exception? exception)
    {
        WindowId = windowId;
        Command = command;
        Code = code;
        Stage = stage;
        Exception = exception;
    }

    /// <summary>ID supplied when opening the window.</summary>
    public string WindowId { get; }
    /// <summary>Requested command name, including names with no matching binding.</summary>
    public string Command { get; }
    /// <summary>Bridge error code. Legacy calls still receive null on failure.</summary>
    public string Code { get; }
    /// <summary>Operation that failed.</summary>
    public BridgeErrorStage Stage { get; }
    /// <summary>Path reported by the JSON serializer, when available.</summary>
    public string? JsonPath => (Exception as JsonException)?.Path;
    /// <summary>Original host exception, or null for failures such as an unknown command or size limit.</summary>
    public Exception? Exception { get; }
}

public sealed partial class FrameApp
{
    private bool reportingBridgeError;

    /// <summary>
    /// Optional diagnostics after sending a failure reply. Dispatch rejections and Bind failures
    /// run on the dispatcher. BindAsync completions use workers and can overlap. Keep callbacks
    /// short and use Post for UI work. Observer exceptions are ignored. Cancelled requests and
    /// rejected envelopes are excluded. Shutdown can suppress pending notifications.
    /// </summary>
    public event Action<BridgeError>? BridgeError;

    internal BridgeError? DescribeBridgeError(string windowId, string command, string code,
        BridgeErrorStage stage, Exception? exception) =>
        BridgeError == null ? null : new(windowId, command, code, stage, exception);

    internal void ReportBridgeError(BridgeError error, bool worker)
    {
        if (worker)
        {
            // A slow observer must not block the dispatcher or turn a failed command into a timeout.
            ThreadPool.UnsafeQueueUserWorkItem(NotifyBridgeError, error, preferLocal: false);
            return;
        }

        // A dispatcher observer can pump another command through a nested event loop.
        if (reportingBridgeError) return;
        reportingBridgeError = true;
        try { NotifyBridgeError(error); }
        finally { reportingBridgeError = false; }
    }

    private void NotifyBridgeError(BridgeError error)
    {
        if (BridgeError is not { } observers) return;
        foreach (var observer in Delegate.EnumerateInvocationList(observers))
        {
            if (stopping) return;
            try { observer(error); }
            catch (Exception) { /* A diagnostic sink must not disrupt the bridge or other sinks. */ }
        }
    }
}
