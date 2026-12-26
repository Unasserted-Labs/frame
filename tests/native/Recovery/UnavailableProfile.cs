using Frame;

internal static class UnavailableProfile
{
    // Use a private app name and place a file where WebView2 needs a profile
    // directory. This triggers ERROR_FILE_EXISTS even on a fully provisioned PC.
    internal static int Check()
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException();
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        Environment.SetEnvironmentVariable("WEBVIEW2_USER_DATA_FOLDER", null);
        var name = "FrameRecovery-" + Guid.NewGuid().ToString("N");
        var root = Directory.CreateDirectory(Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), name));
        var blocker = Path.Combine(root.FullName, "WebView2");
        File.WriteAllText(blocker, "");
        try
        {
            bool recovered = false;
            int result = FrameDesktop.Create(name).Run(app =>
            {
                var status = app.Open("status", WindowOptions.ForPanel("Test", new("Waiting", "Close", app.Exit)));
                app.Open("browser", new("Unavailable", new Uri("http://127.0.0.1:1/")), browser =>
                {
                    browser.Failed += failure =>
                    {
                        Console.WriteLine($"Unavailable WebView2 profile reported as {failure.Kind}");
                        browser.Close();
                        recovered = failure.Kind == WindowFailureKind.WebView && !status.IsClosed && app.WindowCount == 1;
                        status.Close();
                    };
                });
            }, deadline.Token);
            return result == 0 && recovered && !deadline.IsCancellationRequested ? 0 : 1;
        }
        finally
        {
            File.Delete(blocker);
            root.Delete();
        }
    }
}
