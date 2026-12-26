using Frame;
using System.Diagnostics;
using System.Text.Json;

var app = FrameDesktop.Create("FrameBackground", background: true);
var page = new Uri(Path.Combine(AppContext.BaseDirectory, "index.html"));
using var deadline = new CancellationTokenSource(args.Contains("--soak") ? TimeSpan.FromHours(24) : TimeSpan.FromMinutes(3));
void Emit(object data) => Console.WriteLine(JsonSerializer.Serialize(data));
var code = app.Run(ui =>
{
    Emit(new { phase = "background" });
    void Open()
    {
        var before = Stopwatch.GetTimestamp();
        var ticks = new List<long>();
        ui.Open("sample", new("FRAME background", page), w =>
        {
            w.Closed += () => Emit(new { phase = "closed" });
            w.Bind("interactive", () =>
            {
                Emit(new { phase = "interactive", open_ms = Stopwatch.GetElapsedTime(before).TotalMilliseconds });
                return "start";
            });
            w.Bind("ping", () => { ticks.Add(Stopwatch.GetTimestamp()); return "pong"; });
            w.Bind("complete", () =>
            {
                var times = ticks.Zip(ticks.Skip(1), (a,b) => Stopwatch.GetElapsedTime(a,b).TotalMilliseconds).ToArray();
                Emit(new { phase = "complete", roundtrip_ms = times });
                return null;
            });
        });
    }
    _ = Task.Run(() =>
    {
        while (true)
        {
            switch (Console.ReadLine())
            {
                case "open": ui.Post(Open); break;
                case "close": ui.Post(() => ui.Open("sample", new("FRAME background", page)).Close()); break;
                default: ui.Post(ui.Exit); return;
            }
        }
    });
}, deadline.Token);
return deadline.IsCancellationRequested ? 1 : code;
