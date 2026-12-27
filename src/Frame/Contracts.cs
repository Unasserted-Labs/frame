namespace Frame;

/// <summary>Capabilities advertised by a desktop provider for this app.</summary>
[Flags]
public enum Features
{
    /// <summary>No optional capabilities.</summary>
    None = 0,
    /// <summary>The provider can open a window.</summary>
    Windows = 1,
    /// <summary>Native file and folder pickers.</summary>
    Dialogs = 2,
    /// <summary>System notifications from the app dispatcher.</summary>
    Notifications = 4,
    /// <summary>More than one live window in the same loop.</summary>
    MultipleWindows = 8,
    /// <summary>Two-way messages between the local page and its host.</summary>
    DocumentMessages = 16,
    /// <summary>Native panels without a browser instance.</summary>
    StatusPanels = 32,
    /// <summary>Transient web content positioned at the notification icon.</summary>
    WebFlyouts = 64,
    /// <summary>Native Save As picker with overwrite confirmation.</summary>
    SaveFile = 128
}

/// <summary>Native selection dialog requested by <see cref="FrameWindow.Choose"/>.</summary>
public enum Picker
{
    /// <summary>Choose a directory.</summary>
    Folder,
    /// <summary>Choose one file.</summary>
    File
}

/// <summary>
/// Platform loop for a <see cref="FrameApp"/>. Only <see cref="Post"/> may be called from other threads.
/// </summary>
public interface IDesktopBackend
{
    /// <summary>Operations available on this provider.</summary>
    Features Features { get; }

    /// <summary>Ask the host before a native application quit. Stop the loop only when approved.</summary>
    event Func<bool>? QuitRequested { add { } remove { } }

    /// <summary>Run the dispatcher synchronously. A background loop outlives its last window.</summary>
    int Run(Action started, bool background);

    /// <summary>
    /// Queue work for a later dispatcher turn without waiting for execution.
    /// Return false only if the action was rejected and will never execute.
    /// </summary>
    bool Post(Action action);

    /// <summary>Stop accepting work and request shutdown of the loop and all its windows.</summary>
    void Stop();

    /// <summary>Prepare a window. Defer navigation until Show so the host can install its handlers.</summary>
    INativeWindow Create(WindowOptions options);

    /// <summary>Submit public text to the system notification service when supported.</summary>
    void Notify(string title, string message) => throw new NotSupportedException();
}

/// <summary>Provider window contract. Deliver all events on the dispatcher and suppress native popups.</summary>
public interface INativeWindow
{
    /// <summary>Ask the host before allowing a top-level navigation.</summary>
    event Func<Uri, bool>? Navigating;
    /// <summary>
    /// The latest approved navigation stopped before commit. Report the surviving document URI.
    /// Ignore cancellations for superseded loads, even when they target the same URL.
    /// </summary>
    event Action<Uri>? NavigationCancelled { add { } remove { } }
    /// <summary>A top-level navigation committed and replaced the previous document.</summary>
    event Action<Uri>? Loading;
    /// <summary>Navigation finished. A cancelled redirect can finish without committing.</summary>
    event Action<Uri>? Loaded;
    /// <summary>Report a suppressed popup for optional handoff to the system browser.</summary>
    event Action<Uri>? Popup;
    /// <summary>Deliver a message with its source URI outside the native WebView callback.</summary>
    event Action<Uri, string>? Message;
    /// <summary>Report a failed document or renderer on the dispatcher, outside native callbacks.</summary>
    event Action<WindowFailure>? Failed { add { } remove { } }
    /// <summary>Notify the host that the underlying window was destroyed.</summary>
    event Action? Closed;
    /// <summary>Ask whether to destroy the window on user close. False means the host handled it.</summary>
    event Func<bool>? CloseRequested { add { } remove { } }
    /// <summary>Request reduced resource usage for a hidden view, if supported.</summary>
    void Suspend() { }
    /// <summary>Resume a suspended view before showing it.</summary>
    void Resume() { }
    /// <summary>Attach the initial document on first show, or reveal a hidden window.</summary>
    void Show();
    /// <summary>Remove the window from view without destroying its document.</summary>
    void Hide();
    /// <summary>Minimize the window using the platform convention.</summary>
    void Minimize();
    /// <summary>Restore visibility and request foreground activation.</summary>
    void Focus();
    /// <summary>Request a new window size in the same units as the initial bounds.</summary>
    void Resize(int width, int height);
    /// <summary>Destroy the window without consulting the user-close policy.</summary>
    void Close();
    /// <summary>Send a string to the current top-level page.</summary>
    void Send(string message);
    /// <summary>Set the WebView zoom percentage.</summary>
    void SetZoom(int percent) => throw new NotSupportedException();
    /// <summary>Enter or leave full screen.</summary>
    void FullScreen(bool enabled) => throw new NotSupportedException();
    /// <summary>Show a native picker and return the selected path or null on cancellation.</summary>
    string? Choose(Picker type) => throw new NotSupportedException();
    /// <summary>Choose a file destination without writing it. Confirm replacement of existing files.</summary>
    string? ChooseSaveFile(string? suggestedName) => throw new NotSupportedException();
}

/// <summary>Capability checks for custom and built-in desktop providers.</summary>
public static class Capabilities
{
    /// <summary>Throw <see cref="NotSupportedException"/> when any required feature is missing.</summary>
    public static void Require(this IDesktopBackend backend, Features features)
    {
        var missing = features & ~backend.Features;
        if (missing != Features.None)
            throw new NotSupportedException($"Desktop provider does not support {missing}.");
    }
}
