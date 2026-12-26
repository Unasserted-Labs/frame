using System.Net;
using Frame;

internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        if (!File.Exists(Path.Combine(AppContext.BaseDirectory, "wwwroot", "index.html")))
        {
            Console.Error.WriteLine("Run npm ci and npm run build in samples/React, then rebuild the .NET project.");
            return 1;
        }

        var builder = WebApplication.CreateSlimBuilder(new WebApplicationOptions
        {
            ContentRootPath = AppContext.BaseDirectory,
            WebRootPath = "wwwroot"
        });
        builder.Logging.ClearProviders();
        builder.WebHost.ConfigureKestrel(server =>
        {
            server.Configure(new ConfigurationBuilder().Build(), reloadOnChange: false);
            server.Listen(IPAddress.Loopback, 0);
        });

        var web = builder.Build();
        web.Use(async (context, next) =>
        {
            context.Response.Headers.ContentSecurityPolicy =
                "default-src 'none'; script-src 'self'; style-src 'self'; frame-src 'none'; " +
                "frame-ancestors 'none'; base-uri 'none'; form-action 'none'";
            context.Response.Headers.XContentTypeOptions = "nosniff";
            await next();
        });
        web.UseDefaultFiles();
        web.UseStaticFiles();
        web.MapFrameScript();

        var smoke = args.Contains("--smoke");
        var verified = false;
        using var deadline = new CancellationTokenSource();
        if (smoke) deadline.CancelAfter(TimeSpan.FromSeconds(30));

        var trayMode = args.Contains("--tray");
        if (trayMode && !OperatingSystem.IsWindows() && !OperatingSystem.IsMacOS())
            throw new PlatformNotSupportedException("The web flyout sample requires Windows or macOS.");
        FrameTray? tray = null;
        var desktop = FrameDesktop.Create("FrameReact", background: trayMode);
        int code;
        try { code = web.RunDesktopParallel(desktop, Start, deadline.Token); }
        finally { tray?.Dispose(); }
        return smoke && !verified ? 1 : code;

        void Start(FrameApp ui)
        {
            var origin = web.DesktopOrigin();
            void OpenWorkspace()
            {
                var options = new WindowOptions("Folder picker", origin, 680, 460)
                {
                    MinWidth = 420, MinHeight = 380
                };
                ui.Open("main", options, window =>
                {
                    window.Bind("ping", () => "pong");
                    window.Bind("chooseFolder", () => window.Choose(Picker.Folder));
                    window.Bind("mounted", () =>
                    {
                        verified = true;
                        if (smoke) ui.Post(window.Close);
                        return null;
                    });
                });
            }
            if (!trayMode) { OpenWorkspace(); return; }

            void Toggle(TrayAnchor icon)
            {
                var options = new WindowOptions("FRAME shortcuts", new Uri(origin, "/flyout.html"), 360, 240)
                {
                    FlyoutAnchor = icon.Bounds
                };
                ui.ToggleFlyout("shortcuts", options, view =>
                {
                    // This document has no access to the workspace picker command.
                    view.Bind("mounted", () =>
                    {
                        verified = true;
                        if (smoke) ui.Post(ui.Exit);
                        return "ok";
                    });
                    view.Bind("openWorkspace", () =>
                    {
                        ui.Post(() => { if (!view.IsClosed) { view.Close(); OpenWorkspace(); } });
                        return "ok";
                    });
                    view.Bind("dismiss", () =>
                    {
                        ui.Post(() => { if (!view.IsClosed) view.Dismiss(); });
                        return "ok";
                    });
                });
            }
            // Exercise the WebView even on build agents without an interactive taskbar.
            if (smoke) { Toggle(new(500, 500, 520, 520)); return; }
            tray = FrameTray.Create("FRAME React", [
                new TrayMenuItem("Open workspace", () => ui.Post(OpenWorkspace))
                {
                    OnFlyoutClick = icon => ui.Post(() => Toggle(icon))
                },
                new TrayMenuItem("Quit", () => ui.Post(ui.Exit))
            ]);
        }
    }
}
