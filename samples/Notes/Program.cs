using Frame;
using System.Text.Json.Serialization;

var smoke = args.Contains("--smoke");
var demo = args.Contains("--interrupted") && !smoke;
var folder = smoke || demo ? Directory.CreateTempSubdirectory("notes-").FullName :
    Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "FrameNotes");
Directory.CreateDirectory(folder);
var path = Path.Combine(folder, "draft.txt");
// This fixture cannot fit in one default JSON reply and straddles a surrogate pair.
var fixture = smoke ? new string('日', 8191) + "🚲" + new string('日', 2809) : "";
if (smoke) File.WriteAllText(path, fixture);
// Demonstrate the review screen without touching a real draft.
if (demo) File.WriteAllText(path, "The saved draft.");
string? interrupted = demo ? "The saved draft.\nThese edits did not reach disk." : null;
var file = new object();
var saved = false;
var failed = false;
var app = FrameDesktop.Create("FrameNotes");
var page = new Uri(Path.Combine(AppContext.BaseDirectory, "index.html"));
using var stop = new CancellationTokenSource();
if (smoke) stop.CancelAfter(TimeSpan.FromSeconds(25));
var code = app.Run(ui => ui.Open("main", new WindowOptions("Notes", page, 760, 540)
{
    FrontendTimeout = TimeSpan.FromSeconds(10)
}, window =>
{
    var mounted = false;
    var reviewing = false;
    var approved = false;
    var retried = false;
    WindowCloseReason? pending = null;
    window.Ready += () => { mounted = false; pending = null; };
    window.Failed += failure =>
    {
        mounted = false;
        if (!retried && failure.Kind == WindowFailureKind.RendererExited)
        {
            retried = true;
            window.Retry();
            return;
        }
        failed = true;
        window.Close();
    };

    window.BindAsync("read", NotesJson.Default.Int32, NotesJson.Default.Page, (offset, ct) =>
    {
        lock (file)
        {
            ct.ThrowIfCancellationRequested();
            var text = interrupted ?? (File.Exists(path) ? File.ReadAllText(path) : "");
            if (text.Length > 24_000 || offset < 0 || offset > text.Length) throw new InvalidDataException();
            // Each UTF-16 unit needs at most six bytes when escaped, leaving room for the envelope.
            var end = Math.Min(text.Length, offset + 8192);
            if (end < text.Length && char.IsHighSurrogate(text[end - 1])) --end;
            return ValueTask.FromResult(new Page(text[offset..end], end == text.Length, interrupted != null));
        }
    });
    window.BindAsync("save", NotesJson.Default.String, NotesJson.Default.Boolean, (text, ct) =>
    {
        if (text.Length > 24_000) throw new InvalidDataException();
        lock (file)
        {
            ct.ThrowIfCancellationRequested();
            // A cancelled or failed write leaves one snapshot for the next document.
            interrupted = text;
            var temp = Path.Combine(folder, Path.GetRandomFileName());
            try
            {
                File.WriteAllText(temp, text);
                ct.ThrowIfCancellationRequested();
                File.Move(temp, path, overwrite: true);
                interrupted = null;
                saved = true;
            }
            finally { File.Delete(temp); }
        }
        return ValueTask.FromResult(true);
    });

    window.Bind("mounted", () =>
    {
        if (mounted) return "ok";
        window.MarkFrontendReady();
        mounted = true;
        reviewing = Volatile.Read(ref interrupted) != null;
        if (smoke) ui.Post(window.Close);
        return "ok";
    });
    window.Bind("resume", () =>
    {
        if (!mounted) return null;
        reviewing = false;
        return "ok";
    });
    window.Closing += (_, request) =>
    {
        if (!mounted || approved) return;
        request.Cancel = true;
        pending = reviewing ? null : request.Reason;
        window.TryEmit("flush", true, NotesJson.Default.Boolean);
    };
    window.Bind("finishClose", () =>
        pending is { } reason && Volatile.Read(ref interrupted) == null ? Finish(reason) : null);
    window.Bind("discardAndClose", () => mounted && reviewing ? Finish(WindowCloseReason.Close) : null);

    string Finish(WindowCloseReason reason)
    {
        pending = null;
        approved = true;
        try
        {
            if (reason == WindowCloseReason.Quit) ui.Exit();
            else window.Close();
        }
        finally { approved = false; }
        return "ok";
    }
}), stop.Token);
if (smoke && (!saved || File.ReadAllText(path) != fixture || stop.IsCancellationRequested)) code = 1;
if (smoke || demo) Directory.Delete(folder, recursive: true);
return failed ? 1 : code;

record Page(string Text, bool Last, bool Interrupted);

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(Page))]
[JsonSerializable(typeof(int))]
[JsonSerializable(typeof(bool))]
[JsonSerializable(typeof(string))]
internal partial class NotesJson : JsonSerializerContext;
