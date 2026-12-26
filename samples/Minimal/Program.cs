using Frame;

var bundleCheck = args.Contains("--check-bundle");
var app = FrameDesktop.Create("FrameDemo", notifications: bundleCheck);
if (bundleCheck && !app.Features.HasFlag(Features.Notifications))
    throw new InvalidOperationException("The signed bundle does not expose its notification identity.");
var page = new Uri(Path.Combine(AppContext.BaseDirectory, "index.html"));
var verified = false;
var smoke = args.Contains("--smoke");
using var deadline = new CancellationTokenSource();
if (smoke) deadline.CancelAfter(TimeSpan.FromSeconds(20));
var code = app.Run(ui => ui.Open("main", new("FRAME", page), window =>
{
    window.Bind("ping", () => "Pong");
    window.Bind("verified", () =>
    {
        if (args.Contains("--picker") && window.Choose(Picker.Folder) != null) return null;
        verified = true;
        Console.WriteLine("Local asset and round trip verified");
        if (smoke) ui.Post(window.Close);
        return null;
    });
}), deadline.Token);
return smoke && !verified ? 1 : code;
