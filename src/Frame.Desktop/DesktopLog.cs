namespace Frame;

/// <summary>Fixed desktop lifecycle events safe to record without document or account details.</summary>
public enum DesktopEvent
{
    /// <summary>The process acquired the desktop session.</summary>
    Started,
    /// <summary>The owner released its desktop session.</summary>
    Stopped,
    /// <summary>The desktop application could not start.</summary>
    StartupFailed,
    /// <summary>A renderer received its private launch instructions.</summary>
    RendererStarted,
    /// <summary>A renderer exited normally or requested application shutdown.</summary>
    RendererClosed,
    /// <summary>A renderer failed during startup or exited unexpectedly.</summary>
    RendererFailed,
    /// <summary>The desktop has no usable system tray.</summary>
    TrayUnavailable,
    /// <summary>The platform rejected a notification.</summary>
    NotificationFailed,
    /// <summary>The owner could not change the start-at-login setting.</summary>
    RegistrationFailed,
    /// <summary>The owner could not send a focus request to a renderer.</summary>
    ActivationFailed
}

/// <summary>Only fixed event names. No arguments, document data or exception text.</summary>
public static class DesktopLog
{
    private static readonly object Gate = new();

    internal static void Validate(string id)
    {
        if (string.IsNullOrEmpty(id) || id.Length > 100 || !char.IsAsciiLetterOrDigit(id[0]) ||
            id.Any(c => !char.IsAsciiLetterOrDigit(c) && c is not ('.' or '-' or '_')))
            throw new ArgumentException("Expected a short application identifier.", nameof(id));
    }

    /// <summary>Append an event to the bounded log under the current user's local application data.</summary>
    public static void Write(string appId, DesktopEvent entry)
    {
        Validate(appId);
        try
        {
            var root = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            if (root.Length == 0) return;
            Append(Path.Combine(root, appId, "logs"), entry);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    internal static void Append(string directory, DesktopEvent entry)
    {
        lock (Gate)
        {
            Directory.CreateDirectory(directory);
            var file = Path.Combine(directory, "desktop.log");
            if (File.Exists(file) && new FileInfo(file).Length >= 256 * 1024)
                File.Move(file, file + ".1", true);
            File.AppendAllText(file, $"{DateTimeOffset.UtcNow:O} {entry}\n");
        }
    }
}
