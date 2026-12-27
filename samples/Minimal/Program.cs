using Frame;

var bundleCheck = args.Contains("--check-bundle");
var app = FrameDesktop.Create("FrameDemo", notifications: bundleCheck);
if (bundleCheck && !app.Features.HasFlag(Features.Notifications))
    throw new InvalidOperationException("The signed bundle does not expose its notification identity.");
var path = Path.Combine(AppContext.BaseDirectory, "index.html");
// Give WKWebView read access to the actual asset directory inside the bundle.
var page = new Uri(OperatingSystem.IsMacOS() ? File.ResolveLinkTarget(path, true)?.FullName ?? path : path);
var verified = false;
var smoke = args.Contains("--smoke");
using var deadline = new CancellationTokenSource();
if (smoke) deadline.CancelAfter(TimeSpan.FromSeconds(20));
var code = app.Run(ui => ui.Open("main", new("FRAME", page), window =>
{
    window.Bind("ping", () => "Pong");
    window.Bind("verified", () =>
    {
        if (args.Contains("--cancel-save") && window.ChooseSaveFile("Notes.txt") != null) return null;
        if (args.Contains("--picker"))
        {
            if (window.Choose(Picker.Folder) != null || window.ChooseSaveFile() != null) return null;
            const string suggestion = "Résumé 文書.txt";
            var destination = window.ChooseSaveFile(suggestion);
            if (Path.GetFileName(destination) != suggestion || File.Exists(destination)) return null;
        }
        verified = true;
        Console.WriteLine("Local asset and round trip verified");
        if (smoke) ui.Post(window.Close);
        return null;
    });
}), deadline.Token);
return smoke && !verified ? 1 : code;
