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

        var desktop = new FrameApp(new SystemWebView("FrameReact"));
        var code = web.RunDesktop(desktop, ui =>
        {
            var options = new WindowOptions("Folder picker", web.DesktopOrigin(), 680, 460)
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
        }, deadline.Token);
        return smoke && !verified ? 1 : code;
    }
}
