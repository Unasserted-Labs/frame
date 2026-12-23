using Microsoft.Win32;
using System.Runtime.Versioning;

namespace Frame;

internal static class WindowsStartup
{
    internal static string Command(string executable)
    {
        if (!Path.IsPathFullyQualified(executable) || executable.Any(c => c == '"' || char.IsControl(c)))
            throw new ArgumentException("Expected an absolute desktop executable path.");
        return $"\"{executable}\" --background";
    }

    [SupportedOSPlatform("windows")]
    internal static TrayMenuItem Toggle(string id, string executable)
    {
        const string path = @"Software\Microsoft\Windows\CurrentVersion\Run";
        var command = Command(executable);
        bool Enabled()
        {
            using var key = Registry.CurrentUser.OpenSubKey(path);
            return string.Equals(key?.GetValue(id) as string, command, StringComparison.OrdinalIgnoreCase);
        }
        return new TrayMenuItem("Start with Windows", () =>
        {
            try
            {
                using var key = Registry.CurrentUser.CreateSubKey(path);
                if (Enabled()) key.DeleteValue(id, false);
                else key.SetValue(id, command, RegistryValueKind.String);
            }
            catch (Exception) { DesktopLog.Write(id, DesktopEvent.RegistrationFailed); }
        }) { IsChecked = Enabled };
    }
}
