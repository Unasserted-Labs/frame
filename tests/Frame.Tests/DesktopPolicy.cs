namespace Frame.Tests;

public class DesktopPolicy
{
    [Fact]
    public void LogIsBoundedAndDoesNotAcceptPaths()
    {
        Assert.Throws<ArgumentException>(() => DesktopLog.Write("../x", DesktopEvent.Started));
        var directory = Directory.CreateTempSubdirectory();
        var file = Path.Combine(directory.FullName, "desktop.log");
        File.WriteAllBytes(file, new byte[256 * 1024]);
        DesktopLog.Append(directory.FullName, DesktopEvent.Started);
        Assert.EndsWith(" Started\n", File.ReadAllText(file));
        Assert.Equal(256 * 1024, new FileInfo(file + ".1").Length);
        directory.Delete(true);
    }

    [Fact]
    public void StartupQuotesOnlyTheDesktopPath()
    {
        var path = Path.GetFullPath("My Program/Desktop.exe");
        Assert.Equal($"\"{path}\" --background", WindowsStartup.Command(path));
        Assert.Throws<ArgumentException>(() => WindowsStartup.Command(path + "\" --other"));
        Assert.Throws<ArgumentException>(() => WindowsStartup.Command("Desktop.exe"));
    }

    [Fact]
    public void RendererHasPrivateInputAndNoShell()
    {
        var info = DesktopSession.Renderer();
        Assert.False(info.UseShellExecute);
        Assert.True(info.CreateNoWindow);
        Assert.True(info.RedirectStandardInput);
        Assert.Equal("--window", info.ArgumentList.Last());
        Assert.Empty(info.Arguments);
    }
}
