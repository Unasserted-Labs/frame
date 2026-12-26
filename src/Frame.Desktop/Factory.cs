namespace Frame;

/// <summary>Create desktop applications using FRAME's platform implementation.</summary>
public static class FrameDesktop
{
    /// <summary>
    /// Create an application loop with the given display name. Set <paramref name="background"/>
    /// to stay running after the last window closes. Opt into platform notifications
    /// with <paramref name="notifications"/>.
    /// </summary>
    public static FrameApp Create(string name, bool background = false, bool notifications = false)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
#if FRAME_PROBE
        IDesktopBackend provider = new Probe();
#else
        IDesktopBackend provider = new NativeBackend(name, notifications);
#endif
        return new FrameApp(provider, background);
    }
}
