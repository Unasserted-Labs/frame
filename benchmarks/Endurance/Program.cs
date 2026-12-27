using Frame;
using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Serialization;

if (args is not [var mode] || mode is not ("idle" or "active" or "dashboard" or "multi" or "lifecycle" or "renderer" or "pressure"))
{
    Console.Error.WriteLine("Usage: Endurance idle|active|dashboard|multi|lifecycle|renderer|pressure");
    return 2;
}

var app = FrameDesktop.Create("FrameEndurance", background: true);
var page = new Uri(Path.Combine(AppContext.BaseDirectory, "index.html"));
var count = mode switch { "idle" => 0, "multi" => 4, _ => 1 };
var views = new List<View>();
var latencies = new List<double>(64);
long messages = 0, dropped = 0;
string? failureMessage = null;
bool quitting = false, closing = false;
using var abort = new CancellationTokenSource();
var interval = mode == "idle" ? 1000 : 100;
var sample = Stopwatch.StartNew();
// Coalesce ticks so a blocked dispatcher cannot accumulate an unbounded queue.
int tickPending = 0;
using var timer = new Timer(_ =>
{
    if (Interlocked.Exchange(ref tickPending, 1) == 0) Post(Tick);
});
app.BridgeError += error => Fail($"{error.WindowId} {error.Command} failed: {error.Code} {error.Exception}");
var code = app.Run(ui =>
{
    for (int i = 0; i < count; ++i) Open(i);
    if (count == 0) Ready();
    timer.Change(interval, interval);
    new Thread(ReadCommands) { IsBackground = true }.Start();
}, abort.Token);

if (code != 0 || abort.IsCancellationRequested || !quitting || views.Count != 0)
{
    var message = failureMessage ?? $"Host stopped unexpectedly (code {code}, {views.Count} remaining views).";
    Emit(new { phase = "error", message, messages, dropped, latency_ms = latencies });
    return 1;
}
Emit(new { phase = "done", messages, dropped, latency_ms = latencies });
return 0;

static void Emit(object row)
{
    Console.WriteLine(JsonSerializer.Serialize(row));
    Console.Out.Flush();
}

void Fail(string reason)
{
    Interlocked.CompareExchange(ref failureMessage, reason, null);
    Console.Error.WriteLine(reason);
    abort.Cancel();
}

void Post(Action action)
{
    if (!app.Post(action) && !Volatile.Read(ref quitting)) Fail("Dispatcher rejected a post.");
}

void ReadCommands()
{
    try
    {
        while (true)
        {
            var command = Console.ReadLine();
            if (command is null or "quit")
            {
                Post(() =>
                {
                    Volatile.Write(ref quitting, true);
                    app.Exit();
                });
                return;
            }
            Post(() =>
            {
                if (mode == "lifecycle" && command == "open" && views.Count == 0) Open(0);
                else if (mode == "lifecycle" && command == "close" && !closing && views is [{ Ready: true } view])
                {
                    closing = true;
                    view.Window.Close();
                }
                else Fail($"Unexpected command: {command}");
            });
        }
    }
    catch (IOException error) { Fail(error.Message); }
}

long[] Sequences() => views.Select(view => view.Saved.Sequence).ToArray();
void Ready() => Emit(new { phase = "ready", windows = app.WindowCount, sequences = Sequences() });

void Open(int id)
{
    app.Open($"view{id}", new($"FRAME {mode} {id + 1}", page, 520, 360), window =>
    {
        var view = new View(window);
        views.Add(view);
        window.Closed += () =>
        {
            views.Remove(view);
            if (quitting || abort.IsCancellationRequested) return;
            if (!closing || app.WindowCount != 0) { Fail("Unexpected window close."); return; }
            closing = false;
            Emit(new { phase = "closed" });
        };
        window.Failed += failure =>
        {
            var kind = failure.Kind.ToString();
            var reason = failure.TerminationReason?.ToString();
            Emit(new { phase = "failed", kind, reason });
            if (mode != "renderer" || !view.Ready || failure.Kind != WindowFailureKind.RendererExited)
            {
                Fail($"Unexpected failure: {kind} {reason}");
                return;
            }
            // Only acknowledged edits survive. Ignore any unfinished work from the killed renderer.
            view.Ready = view.Mounted = false;
            view.Pending = null;
            view.Progress.Restart();
            window.Retry();
        };

        window.Bind("restore", () => JsonSerializer.Serialize(new { mode, view.Saved.Sequence, view.Saved.Text }));
        window.Bind("mounted", () => { view.Mounted = true; return "ok"; });
        window.Bind("error", () => { ++dropped; Fail("Frontend rejected an update."); return null; });
        window.BindAsync("save", Wire.Default.Snapshot, Wire.Default.Int64, (input, ct) =>
        {
            ct.ThrowIfCancellationRequested();
            return ValueTask.FromResult(input == view.Pending ? input.Sequence : -1L);
        });
        // The page confirms receipt of the typed reply. Count only completed round trips.
        window.Bind("confirmed", () =>
        {
            if (view.Pending is not { } saved) { ++dropped; Fail("Unexpected confirmation."); return null; }
            view.Saved = saved;
            view.Pending = null;
            view.Progress.Restart();
            ++messages;
            if (latencies.Count < 256) latencies.Add(Stopwatch.GetElapsedTime(view.Sent).TotalMilliseconds);
            else ++dropped;
            if (!view.Ready)
            {
                view.Ready = true;
                window.MarkFrontendReady();
                if (views.Count == count && views.All(v => v.Ready)) Ready();
            }
            return "ok";
        });
    });
}

void Tick()
{
    if (!closing)
        foreach (var view in views)
        {
            if (view.Progress.Elapsed >= TimeSpan.FromSeconds(15))
            {
                ++dropped;
                Fail($"View stalled after sequence {view.Saved.Sequence}.");
                return;
            }
            if (!view.Mounted || view.Pending != null) continue;
            var change = new Change(view.Saved.Sequence + 1, Random.Shared.Next(101));
            string text = mode == "dashboard" ? change.Value.ToString() :
                (view.Saved.Text.Length >= 1024 ? "" : view.Saved.Text) + (char)('a' + change.Value % 26);
            view.Pending = new Snapshot(change.Sequence, text);
            view.Sent = Stopwatch.GetTimestamp();
            if (!view.Window.TryEmit("update", change, Wire.Default.Change))
            {
                ++dropped;
                Fail($"Could not send update {change.Sequence}.");
                return;
            }
        }
    if (mode == "idle" || sample.ElapsedMilliseconds >= 1000)
    {
        Emit(new { phase = "sample", messages, dropped, latency_ms = latencies, sequences = Sequences() });
        latencies.Clear();
        sample.Restart();
    }
    Volatile.Write(ref tickPending, 0);
}

sealed class View(FrameWindow window)
{
    public FrameWindow Window { get; } = window;
    public Stopwatch Progress { get; } = Stopwatch.StartNew();
    public bool Ready, Mounted;
    public long Sent;
    public Snapshot Saved = new(0, "");
    public volatile Snapshot? Pending;
}

record Snapshot(long Sequence, string Text);
record Change(long Sequence, int Value);

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(Change))]
[JsonSerializable(typeof(Snapshot))]
[JsonSerializable(typeof(long))]
internal partial class Wire : JsonSerializerContext;
