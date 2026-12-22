using Frame;

if (args is ["--signal", var name])
{
    using var secondary = SingleInstance.Acquire(name, () => { });
    return secondary is null ? 0 : 1;
}
if (OperatingSystem.IsWindows())
{
    var id = Guid.NewGuid().ToString();
    var count = 0;
    using var lease = SingleInstance.Acquire(id, () => Interlocked.Increment(ref count));
    for (int i = 0; i < 3; i++)
    {
        using var other = System.Diagnostics.Process.Start(Environment.ProcessPath!, ["--signal", id])!;
        if (!other.WaitForExit(10000) || other.ExitCode != 0 || count != i + 1) return 2;
    }
    Console.WriteLine("Three cross-process activations verified");
}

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
