using System.Text.Json.Serialization;
using Frame;

var title = typeof(Program).Assembly.GetName().Name!;
var app = FrameDesktop.Create(title);
var path = Path.Combine(AppContext.BaseDirectory, "index.html");
// Give WKWebView read access to the actual asset directory inside the bundle.
var page = new Uri(OperatingSystem.IsMacOS() ? File.ResolveLinkTarget(path, true)?.FullName ?? path : path);
var smoke = args.Contains("--smoke");
var options = new WindowOptions(title, page, 760, 480)
{
#if FRAME_DEVTOOLS
    EnableDeveloperTools = args.Contains("--devtools"),
#endif
};
return app.Run(ui => ui.Open("main", options, view =>
{
    view.BindAsync("greet", AppJson.Default.String, AppJson.Default.String,
        (name, _) => ValueTask.FromResult($"Hello {name} from {title} on .NET {Environment.Version}"));
    view.Bind("mounted", () =>
    {
        if (smoke) ui.Post(view.Close);
        return null;
    });
}));

[JsonSerializable(typeof(string))]
internal partial class AppJson : JsonSerializerContext;
