using System.Net;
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

var name = typeof(Program).Assembly.GetName().Name!;
var desktop = FrameDesktop.Create(name);
var smoke = args.Contains("--smoke");
return web.RunDesktopParallel(desktop, ui =>
{
    ui.Open("main", new(name, web.DesktopOrigin(), 680, 460), view =>
    {
        view.Bind("ping", () => "pong");
        view.Bind("chooseFolder", () => view.Choose(Picker.Folder));
        view.Bind("mounted", () =>
        {
            if (smoke) ui.Post(view.Close);
            return null;
        });
    });
});
