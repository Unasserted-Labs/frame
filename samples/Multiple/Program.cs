using Frame;

var page = new Uri(Path.Combine(AppContext.BaseDirectory, "index.html"));
var app = FrameDesktop.Create("FrameMultiple", background: true);
var loaded = 0;
using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(30));
var exit = app.Run(ui =>
{
    void Configure(FrameWindow w) => w.Ready += () =>
    {
        if (++loaded == 2) ui.Post(() =>
        {
            var first = ui.Open("one", new("First", page));
            var second = ui.Open("two", new("Second", page));
            var dirty = true;
            second.Closing += (_, request) => request.Cancel = dirty;
            second.Close();
            ui.Exit();
            if (ui.WindowCount != 2 || first.IsClosed || second.IsClosed)
                throw new InvalidOperationException("A cancelled close or quit discarded a document.");
            dirty = false;
            first.Hide();
            first.Focus();
            first.Close();
            second.Close();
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
