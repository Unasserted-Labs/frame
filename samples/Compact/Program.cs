using Frame;
using System.Diagnostics;
using System.Text.Json;

if (args.Contains("--benchmark"))
{
    if (args is not ["--benchmark", var keep, var wait] ||
        !int.TryParse(keep, out var retention) || retention is < 0 or > 86400 ||
        !int.TryParse(wait, out var delay) || delay is < 1 or > 86400)
    {
        Console.Error.WriteLine("Usage: Compact --benchmark RETENTION_SECONDS REOPEN_SECONDS");
        return 2;
    }
    return Benchmark(retention, delay);
}

var smoke = args.Contains("--smoke");
var app = FrameDesktop.Create("FrameCompact");
var page = new Uri(Path.Combine(AppContext.BaseDirectory, "index.html"));
var elapsed = Stopwatch.StartNew();
using var deadline = new CancellationTokenSource();
if (smoke) deadline.CancelAfter(TimeSpan.FromSeconds(45));
int mounts = 0, resumes = 0;
bool expired = false;
var code = app.Run(ui =>
{
    FrameWindow? panel = null;
    void OpenWorkspace()
    {
        elapsed.Restart();
        var options = new WindowOptions("Workspace", page, 720, 480)
        {
            OnClose = CloseBehavior.Adaptive,
            Retention = TimeSpan.FromSeconds(smoke ? 2 : 5)
        };
        ui.Open("workspace", options, view =>
        {
            view.Bind("dismiss", () => { ui.Post(view.Dismiss); return "ok"; });
            view.Bind("mounted", () =>
            {
                Console.WriteLine($"First document response at {elapsed.Elapsed.TotalMilliseconds:F1} ms");
                mounts++;
                if (smoke) ui.Post(() =>
                {
                    view.Dismiss();
                    if (!view.IsRetained) throw new InvalidOperationException("Dismissal destroyed the WebView.");
                    _ = Task.Delay(150).ContinueWith(_ => ui.Post(OpenWorkspace), TaskScheduler.Default);
                });
                return "ok";
            });
            view.Bind("resumed", () =>
            {
                Console.WriteLine($"Reused document response at {elapsed.Elapsed.TotalMilliseconds:F1} ms");
                resumes++;
                if (smoke) ui.Post(view.Dismiss);
                return "ok";
            });
            view.Closed += () =>
            {
                if (!smoke) return;
                expired = resumes == 1 && !deadline.IsCancellationRequested;
                ui.Post(() => panel?.Close());
            };
        });
    }
    panel = ui.Open("panel", WindowOptions.ForPanel("FRAME", new(
        "Your workspace is available. The browser starts when you open it.", "Open workspace", OpenWorkspace)));
    Console.WriteLine($"Native panel created at {elapsed.Elapsed.TotalMilliseconds:F1} ms");
    if (smoke) ui.Post(OpenWorkspace);
}, deadline.Token);
return smoke && (mounts != 1 || resumes != 1 || !expired || deadline.IsCancellationRequested) ? 1 : code;

static int Benchmark(int retention, int delay)
{
    var page = new Uri(Path.Combine(AppContext.BaseDirectory, "index.html"));
    var options = new WindowOptions("Workspace", page, 720, 480)
    {
        OnClose = retention == 0 ? CloseBehavior.Destroy : CloseBehavior.Adaptive,
        Retention = TimeSpan.FromSeconds(retention)
    };
    var expectReuse = delay < retention;
    using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(delay + 60));
    var complete = false;
    var code = FrameDesktop.Create("FrameCompact").Run(ui =>
    {
        ui.Open("panel", WindowOptions.ForPanel("FRAME", new("Measuring workspace reopen", "Running", () => { })));
        var elapsed = new Stopwatch();
        var hidden = new Stopwatch();
        var closed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        double firstMs = 0, hiddenMs = 0;
        double? closedMs = null;
        bool reopening = false;

        async Task Reopen()
        {
            await Task.Delay(TimeSpan.FromSeconds(delay)).ConfigureAwait(false);
            // A tie belongs to expiry. Wait for the actual Closed callback, never
            // race the retention timer or include its scheduling lag in reopen_ms.
            if (!expectReuse) await closed.Task.ConfigureAwait(false);
            ui.Post(() =>
            {
                hiddenMs = hidden.Elapsed.TotalMilliseconds;
                reopening = true;
                Open();
            });
        }

        void Open()
        {
            elapsed.Restart();
            ui.Open("workspace", options, view =>
            {
                string Respond(bool resumed)
                {
                    var ms = elapsed.Elapsed.TotalMilliseconds;
                    ui.Post(() =>
                    {
                        if (!reopening)
                        {
                            firstMs = ms;
                            view.Closed += () => { closedMs = hidden.Elapsed.TotalMilliseconds; closed.TrySetResult(); };
                            hidden.Start();
                            view.Dismiss();
                            _ = Reopen();
                            return;
                        }
                        if (resumed != expectReuse || resumed != (closedMs is null))
                            throw new InvalidOperationException("Unexpected workspace lifetime.");
                        Console.WriteLine(JsonSerializer.Serialize(new
                        {
                            retention_s = retention, delay_s = delay, first_ms = firstMs, closed_ms = closedMs,
                            hidden_ms = hiddenMs, reused = resumed, reopen_ms = ms
                        }));
                        complete = true;
                        ui.Exit();
                    });
                    return "ok";
                }
                view.Bind("mounted", () => Respond(false));
                view.Bind("resumed", () => Respond(true));
            });
        }
        Open();
    }, deadline.Token);
    return complete && !deadline.IsCancellationRequested ? code : 1;
}
