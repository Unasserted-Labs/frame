using Frame;

internal static class MissingRuntime
{
    // WebView2's documented fixed-runtime override points at an empty directory
    // for this test process. No installed runtime or user profile is modified.
    internal static int Check()
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException();
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        var empty = Directory.CreateTempSubdirectory();
        try
        {
            Environment.SetEnvironmentVariable("WEBVIEW2_BROWSER_EXECUTABLE_FOLDER", empty.FullName);
            bool recovered = false;
            int result = FrameDesktop.Create("FrameMissingRuntime").Run(app =>
            {
                var status = app.Open("status", WindowOptions.ForPanel("Test", new("Waiting", "Close", app.Exit)));
                app.Open("browser", new("Unavailable", new Uri("http://127.0.0.1:1/")), browser =>
                {
                    browser.Failed += failure =>
                    {
                        Console.WriteLine($"Unavailable runtime reported as {failure.Kind}");
                        browser.Close();
                        recovered = failure.Kind == WindowFailureKind.WebView && !status.IsClosed && app.WindowCount == 1;
                        status.Close();
                    };
                });
            }, deadline.Token);
            return result == 0 && recovered && !deadline.IsCancellationRequested ? 0 : 1;
        }
        finally { empty.Delete(recursive: true); }
    }
}
