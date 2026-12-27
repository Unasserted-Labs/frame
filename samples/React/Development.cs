#if FRAME_DEVELOPMENT
using System.Diagnostics;
using Frame;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Hosting;

// Only compiled by an explicit Debug development build. The trusted document
// and FRAME client stay on Kestrel. No proxy, user-supplied URL or extra route.
internal sealed class Development(WebApplication web) : IDisposable
{
    private const string Vite = "http://127.0.0.1:5173";
    private Process? server;

    public void MapPages()
    {
        web.Use(async (context, next) =>
        {
            context.Response.Headers.ContentSecurityPolicy =
                $"default-src 'none'; script-src 'self' {Vite}; style-src 'self' 'unsafe-inline'; " +
                $"connect-src {Vite} ws://127.0.0.1:5173; frame-src 'none'; frame-ancestors 'none'; " +
                "base-uri 'none'; form-action 'none'";
            context.Response.Headers.XContentTypeOptions = "nosniff";
            await next();
        });
        web.MapGet("/", () => Page("index.html"));
        if (File.Exists("flyout.html")) web.MapGet("/flyout.html", () => Page("flyout.html"));
    }

    private static IResult Page(string file) => Results.Content(
        File.ReadAllText(file).Replace("<script type=\"module\" src=\"/",
            $"<script type=\"module\" src=\"{Vite}/@vite/client\"></script>\n" +
            $"    <script type=\"module\" src=\"{Vite}/"), "text/html");

    public void Start()
    {
        // A failed bind must never fall back to another process on port 5173.
        var origin = web.DesktopOrigin().GetLeftPart(UriPartial.Authority);
        server = Process.Start(new ProcessStartInfo("node")
        {
            ArgumentList = { "dev.mjs", origin },
            UseShellExecute = false,
            RedirectStandardInput = true,
            RedirectStandardOutput = true
        }) ?? throw new InvalidOperationException("Could not start Node.");
        var ready = server.StandardOutput.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(20))
            .GetAwaiter().GetResult();
        if (ready != "FRAME_VITE_READY")
            throw new InvalidOperationException("Vite failed to start. Run npm ci and check port 5173.");
        server.Exited += ServerExited;
        server.EnableRaisingEvents = true;
    }

    private void ServerExited(object? sender, EventArgs args) => web.Lifetime.StopApplication();

    public void Dispose()
    {
        if (server is null) return;
        server.Exited -= ServerExited;
        server.StandardInput.Close();
        if (!server.WaitForExit(3000)) server.Kill(entireProcessTree: true);
        server.Dispose();
    }
}
#endif
