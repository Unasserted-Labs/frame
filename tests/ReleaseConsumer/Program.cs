using System.Reflection;
using Frame;

var profile = args.Single();
var history = File.ReadAllText(profile);
var version = typeof(FrameDesktop).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()!
    .InformationalVersion.Split('+')[0];
var page = new Uri(Path.Combine(AppContext.BaseDirectory, "index.html"));
var verified = false;
using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(25));
var app = FrameDesktop.Create("FrameReleaseCheck");
var result = app.Run(ui => ui.Open("main", new("Release check", page), window =>
{
    window.Bind("version", () => version);
    window.Bind("verified", () =>
    {
        verified = true;
        ui.Post(window.Close);
        return null;
    });
}), timeout.Token);
if (result != 0 || !verified) return 1;

// Only a working page and a matching packaged runtime may update the user's history.
File.WriteAllText(profile, history + version + "\n");
return 0;
