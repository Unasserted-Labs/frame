using Frame;
using System.Diagnostics;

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
