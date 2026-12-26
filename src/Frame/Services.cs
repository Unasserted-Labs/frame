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
        return Handle.Choose(picker);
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
        var path = owner.ChooseSaveFile(suggestedName);
        return IsClosed || !ReferenceEquals(native, owner) ? null : path;
    }

    /// <summary>Set page zoom. Values are clamped to 50–200 percent.</summary>
    public void SetZoom(int percent) => Handle.SetZoom(Math.Clamp(percent, 50, 200));
    /// <summary>Request or exit full screen on supported providers.</summary>
    public void FullScreen(bool enabled) => Handle.FullScreen(enabled);
}
