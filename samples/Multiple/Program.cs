using Frame;

var page = new Uri(Path.Combine(AppContext.BaseDirectory, "index.html"));
var app = new FrameApp(new SystemWebView("FrameMultiple"), background: true);
var loaded = 0;
using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(30));
var exit = app.Run(ui =>
{
    void Configure(FrameWindow w) => w.Ready += () =>
    {
        if (++loaded == 2) ui.Post(() =>
        {
            var first = ui.Open("one", new("First", page));
            first.Hide();
            first.Focus();
            first.Close();
            ui.Open("two", new("Second", page)).Close();
        });
        if (loaded == 3) ui.Post(w.Close);
    };
    void OnClosed()
    {
        if (ui.WindowCount != 0) return;
        if (loaded == 3) { ui.Post(ui.Exit); return; }
        ui.Post(() => ui.Open("one", new("Reopened", page), Attach));
    }
    void Attach(FrameWindow w) { Configure(w); w.Closed += OnClosed; }
    ui.Open("one", new("First", page), Attach);
    ui.Open("two", new("Second", page), Attach);
}, deadline.Token);
Console.WriteLine($"Loaded {loaded} windows");
return loaded == 3 && !deadline.IsCancellationRequested ? exit : 1;
