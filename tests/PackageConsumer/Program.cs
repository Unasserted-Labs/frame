using Frame;

var directory = AppContext.BaseDirectory;
var index = Path.Combine(directory, "index.html");
File.WriteAllText(Path.Combine(directory, "bridge.js"), FrameScript.Source);
File.WriteAllText(index, """
    <!doctype html><title>Independent package check</title>
    <script src="bridge.js"></script>
    <script>addEventListener("frame-ready", () => frameDesktop.call("mounted"))</script>
    """);
using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(25));
var received = false;
var app = new FrameApp(new SystemWebView("FramePackageCheck"));
var code = app.Run(ui => ui.Open("demo", new("Package check", new(index)), window =>
    window.Bind("mounted", () =>
    {
        received = true;
        ui.Post(window.Close);
        return null;
    })), timeout.Token);
Console.WriteLine($"Independent packaged window acknowledged: {received}");
return received ? code : 1;
