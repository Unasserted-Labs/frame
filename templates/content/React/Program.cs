using System.Net;
using System.Text.Json.Serialization;
using Frame;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Configuration;

var builder = WebApplication.CreateSlimBuilder(new WebApplicationOptions
{
    ContentRootPath = AppContext.BaseDirectory,
    WebRootPath = "wwwroot"
});
builder.WebHost.ConfigureKestrel(server =>
{
    server.Configure(new ConfigurationBuilder().Build(), reloadOnChange: false);
    server.Listen(IPAddress.Loopback, 0);
});
var web = builder.Build();
#if FRAME_DEVELOPMENT
if (!args.Contains("--dev")) throw new InvalidOperationException("Start this build with npm run dev.");
using var development = new Development(web);
development.MapPages();
#else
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
#endif
web.MapFrameScript();

var name = typeof(Program).Assembly.GetName().Name!;
var desktop = FrameDesktop.Create(name);
var smoke = args.Contains("--smoke");
var verified = false;
var failed = false;
using var deadline = new CancellationTokenSource();
if (smoke) deadline.CancelAfter(TimeSpan.FromSeconds(30));
var code = web.RunDesktopParallel(desktop, ui =>
{
#if FRAME_DEVELOPMENT
    development.Start();
#endif
    var options = new WindowOptions(name, web.DesktopOrigin(), 680, 460)
    {
        FrontendTimeout = TimeSpan.FromSeconds(smoke ? 3 : 10),
#if FRAME_DEVTOOLS
        EnableDeveloperTools = args.Contains("--devtools")
#endif
    };
    ui.Open("main", options, view =>
    {
        view.Failed += failure =>
        {
            failed = true;
            var message = $"Window failed ({failure.Kind}).";
            Console.Error.WriteLine(message);
            if (!smoke) ui.Open("error", WindowOptions.ForPanel(name, new(message, "Close", ui.Exit)));
            view.Close();
        };
        view.BindAsync("ping", AppJson.Default.Ping, AppJson.Default.Pong,
            (request, _) => ValueTask.FromResult(new Pong(request.Message)));
        view.Bind("chooseFolder", () => view.Choose(Picker.Folder));
        view.Bind("mounted", () =>
        {
            view.MarkFrontendReady();
            verified = true;
            if (smoke) ui.Post(view.Close);
            return "ok";
        });
    });
}, deadline.Token);
return failed || smoke && !verified ? 1 : code;

record Ping(string Message);
record Pong(string Echo);

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(Ping))]
[JsonSerializable(typeof(Pong))]
internal partial class AppJson : JsonSerializerContext;
