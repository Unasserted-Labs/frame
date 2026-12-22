namespace Frame;

public static class FrameDesktop
{
    public static FrameApp Create(string name, bool background = false, bool notifications = false)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
#if FRAME_PROBE
        IDesktopBackend provider = new Probe();
#else
        IDesktopBackend provider = new SystemWebView(name, notifications);
#endif
        return new FrameApp(provider, background);
    }
}
