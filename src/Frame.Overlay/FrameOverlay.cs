namespace Frame.Overlay;

/// <summary>Hosts web panels over an application-owned native client area.</summary>
public static class FrameOverlay
{
    /// <summary>Create a native FRAME dispatcher. Call Run once and keep the owner alive until it returns.</summary>
    public static FrameApp Create(string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        if (name.Contains('\0') || (OperatingSystem.IsWindows() &&
            (name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || name[^1] is '.' or ' ')))
            throw new ArgumentException("Invalid native profile name.", nameof(name));
        return new FrameApp(new NativeBackend(name, notifications: false));
    }

    /// <summary>
    /// Attach an interactive transparent rectangle to a Win32 HWND or composited X11 XID.
    /// Position is relative to the owner's client origin. Pointer input outside the panel
    /// stays with the owner. Use the FRAME dispatcher to resize, hide or close the panel.
    /// </summary>
    public static FrameWindow Attach(this FrameApp app, string id, nint owner, Uri source,
        int width, int height, int x = 0, int y = 0, Action<FrameWindow>? configure = null)
    {
        ArgumentNullException.ThrowIfNull(app);
        ArgumentNullException.ThrowIfNull(source);
        ArgumentOutOfRangeException.ThrowIfZero(owner);
        ArgumentOutOfRangeException.ThrowIfNegative(x);
        ArgumentOutOfRangeException.ThrowIfNegative(y);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(width);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(height);
        if (!(OperatingSystem.IsWindows() || OperatingSystem.IsLinux()) || app.Provider is not NativeBackend)
            throw new PlatformNotSupportedException("Use a native Windows or X11 FRAME dispatcher.");
        return app.Open(id, new WindowOptions(id, source, width, height)
        {
            MinWidth = 1, MinHeight = 1, Position = (x, y), Borderless = true, OverlayOwner = owner
        }, configure);
    }
}
