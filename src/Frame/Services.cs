using System.Diagnostics;

namespace Frame;

public static class SystemBrowser
{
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
    public string? Choose(Picker picker)
    {
        if (!app.Features.HasFlag(Features.Dialogs)) throw new NotSupportedException();
        return Handle.Choose(picker);
    }
    public void SetZoom(int percent) => Handle.SetZoom(Math.Clamp(percent, 50, 200));
    public void FullScreen(bool enabled) => Handle.FullScreen(enabled);
}
