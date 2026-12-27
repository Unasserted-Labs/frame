using System.Diagnostics;

namespace Frame;

/// <summary>Hand an approved web address to the default system browser.</summary>
public static class SystemBrowser
{
    /// <summary>Open a credential-free HTTP(S) URL only when the supplied policy permits it.</summary>
    public static bool TryOpen(Uri target, Predicate<Uri> approve)
    {
        if (target is not { IsAbsoluteUri: true, Scheme: "https" or "http", UserInfo.Length: 0 } ||
            !approve(target)) return false;
        try
        {
            using var process = Process.Start(new ProcessStartInfo(target.AbsoluteUri) { UseShellExecute = true });
            return true;
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            return false;
        }
    }
}

public sealed partial class FrameWindow
{
    /// <summary>Show a modal picker. Returns null on cancellation and throws if dialogs are unsupported.</summary>
    public string? Choose(Picker picker)
    {
        if (!app.Features.HasFlag(Features.Dialogs)) throw new NotSupportedException();
        var owner = Handle;
        var started = navigation;
        if (!AnnouncePicker(owner, started)) return null;
        var path = owner.Choose(picker);
        return PickerResult(owner, started, path);
    }

    /// <summary>
    /// Show the native Save As dialog with an optional filename, without a directory.
    /// Returns the chosen path or null if cancelled. The caller writes the file.
    /// </summary>
    public string? ChooseSaveFile(string? suggestedName = null)
    {
        if (!app.Features.HasFlag(Features.SaveFile)) throw new NotSupportedException();
        if (suggestedName is not null &&
            (string.IsNullOrWhiteSpace(suggestedName) || suggestedName.EndsWith('.') || suggestedName.EndsWith(' ') ||
             suggestedName.Any(c => char.IsControl(c) || "<>:\"/\\|?*".Contains(c))))
            throw new ArgumentException("Suggest a filename without a directory or reserved characters.", nameof(suggestedName));

        // A modal picker pumps the dispatcher. Its owner may close or be replaced during retry.
        var owner = Handle;
        var started = navigation;
        if (!AnnouncePicker(owner, started)) return null;
        var path = owner.ChooseSaveFile(suggestedName);
        return PickerResult(owner, started, path);
    }

    // A human decision has no command deadline. Only the current document's own
    // synchronous call can pause its timer, never a concurrent typed request.
    private bool AnnouncePicker(INativeWindow owner, long started)
    {
        if (dispatcherRequest is not { } request) return true;
        if (token == null || request.Channel != documentChannel || pending != null) return false;
        owner.Send(BridgeProtocol.DialogOpened(request));
        return !IsClosed && ReferenceEquals(owner, native) && started == navigation && !app.IsStopping;
    }

    // The original window can survive while its document or application lifetime changes.
    private string? PickerResult(INativeWindow owner, long started, string? path) =>
        !IsClosed && ReferenceEquals(native, owner) && started == navigation &&
        !app.IsStopping && app.QuitState == SessionQuitState.Running ? path : null;

    /// <summary>Set page zoom, including during configuration. Values are clamped to 50–200 percent.</summary>
    public void SetZoom(int percent)
    {
        var handle = Handle;
        percent = Math.Clamp(percent, 50, 200);
        if (configurationComplete) handle.SetZoom(percent);
        settings.Zoom = percent;
        applying.Zoom = null;
    }

    /// <summary>Request or exit full screen. During configuration this takes effect after any resize.</summary>
    public void FullScreen(bool enabled)
    {
        var handle = Handle;
        if (configurationComplete) handle.FullScreen(enabled);
        settings.FullScreen = enabled;
        applying.FullScreen = null;
    }
}
