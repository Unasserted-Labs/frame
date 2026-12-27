using System.Text.Json.Serialization;
using Frame;

var title = typeof(Program).Assembly.GetName().Name!;
var app = FrameDesktop.Create(title);
var path = Path.Combine(AppContext.BaseDirectory, "index.html");
// Give WKWebView read access to the actual asset directory inside the bundle.
var page = new Uri(OperatingSystem.IsMacOS() ? File.ResolveLinkTarget(path, true)?.FullName ?? path : path);
var smoke = args.Contains("--smoke");
var verified = false;
var failed = false;
var options = new WindowOptions(title, page, 760, 480)
{
    FrontendTimeout = TimeSpan.FromSeconds(smoke ? 3 : 10),
#if FRAME_DEVTOOLS
    EnableDeveloperTools = args.Contains("--devtools"),
#endif
};
var code = app.Run(ui => ui.Open("main", options, view =>
{
    view.Failed += failure =>
    {
        failed = true;
        var message = $"Window failed ({failure.Kind}).";
        Console.Error.WriteLine(message);
        if (!smoke) ui.Open("error", WindowOptions.ForPanel(title, new(message, "Close", ui.Exit)));
        view.Close();
    };
    view.BindAsync("greet", AppJson.Default.String, AppJson.Default.String,
        (name, _) => ValueTask.FromResult($"Hello {name} from {title} on .NET {Environment.Version}"));
    view.Bind("mounted", () =>
    {
        view.MarkFrontendReady();
        verified = true;
        if (smoke) ui.Post(view.Close);
        return null;
    });
}));
return failed || smoke && !verified ? 1 : code;

[JsonSerializable(typeof(string))]
internal partial class AppJson : JsonSerializerContext;
