namespace Frame;

public enum DesktopEvent
{
    Started, Stopped, StartupFailed, RendererStarted, RendererClosed, RendererFailed,
    TrayUnavailable, NotificationFailed, RegistrationFailed, ActivationFailed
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
