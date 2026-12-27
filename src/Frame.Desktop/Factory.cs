namespace Frame;

/// <summary>Create desktop applications using FRAME's platform implementation.</summary>
public static class FrameDesktop
{
    /// <summary>
    /// Create an application loop with the given display name. On Windows the name
    /// also identifies a WebView2 profile directory and cannot contain reserved
    /// path characters or end in a dot or space. Set <paramref name="background"/>
    /// to stay running after the last window closes. Opt into platform notifications
    /// with <paramref name="notifications"/>.
    /// </summary>
    public static FrameApp Create(string name, bool background = false, bool notifications = false)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        if (name.Contains('\0'))
            throw new ArgumentException("The display name cannot contain a null character.", nameof(name));
        if (OperatingSystem.IsWindows() &&
            (name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || name[^1] is '.' or ' '))
            throw new ArgumentException("Use a Windows profile directory name without reserved characters or a trailing dot or space.", nameof(name));
#if FRAME_PROBE
        IDesktopBackend provider = new Probe();
#else
        IDesktopBackend provider = new NativeBackend(name, notifications);
#endif
        return new FrameApp(provider, background);
    }
}
