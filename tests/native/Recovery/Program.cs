using System.Net;
using System.Text.Json.Serialization;
using Frame;

if (args.Contains("--shutdown"))
    return ShutdownProbe.Run();

if (args.Contains("--shutdown-errors"))
    return ShutdownProbe.CheckFailures();

if (args.Contains("--sibling-close"))
    return ShutdownProbe.CheckSibling();

if (args.Contains("--session") || args.Contains("--window"))
    return SessionProbe.Run(args);

if (args.Contains("--blocked-profile"))
    return UnavailableProfile.Check();

// A real failed navigation followed by a successful one at exactly the same URL.
// The replacement must deliver both concurrent calls to freshly authorized JS.
var builder = WebApplication.CreateSlimBuilder();
builder.Logging.ClearProviders();
builder.WebHost.ConfigureKestrel(k => k.Listen(IPAddress.Loopback, 0));
var web = builder.Build();
var visits = 0;
web.MapFrameScript();
web.MapGet("/", (HttpContext context) =>
{
    context.Response.Headers.CacheControl = "no-store";
    context.Response.Headers.ContentSecurityPolicy =
        "default-src 'none'; script-src 'self'; frame-src 'none'; frame-ancestors 'none'; base-uri 'none'";
    if (Interlocked.Increment(ref visits) == 1)
        return Results.Content("Unavailable", "text/html", statusCode: 503);
    return Results.Content("<!doctype html><script src='/frame.js'></script><script src='/test.js'></script>", "text/html");
});
web.MapGet("/test.js", () => Results.Text("""
    addEventListener('frame-ready', async () => {
      const api = window.frameDesktop;
      const large = 'x'.repeat(4096);
      try {
        const status = new Promise(resolve => {
          const off = api.on('syncStatus', value => { off(); resolve(value); });
        });
        const [missing, first, second, legacy, sent, received] = await Promise.all([
          api.invoke('missing', 1).catch(e => e.code),
          api.invoke('echo', large),
          api.invoke('echo', 'second'),
          api.call('oldMissing'),
          api.call('requestStatus'), status
        ]);
        if (missing === 'unknown_command' && first === large && second === 'second' &&
            legacy === null && sent === 'sent' && received === 'queued')
          await api.call('passed');
      } catch { await api.call('failed'); }
    }, { once: true });
    """, "application/javascript"));

var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
int failures = 0, ready = 0, echoes = 0, closed = 0;
bool passed = false;
bool interrupt = args.Contains("--interrupt");
using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(45));
var result = web.RunDesktop(FrameDesktop.Create("FrameRecovery"), ui =>
{
    ui.Open("recovery", new("FRAME recovery", web.DesktopOrigin())
    {
        EnableDeveloperTools = args.Contains("--developer-tools"),
        OnClose = CloseBehavior.Adaptive,
        Storage = args.Contains("--persistent") ? WebStorage.Persistent : WebStorage.Ephemeral
    }, window =>
    {
        window.Failed += error =>
        {
            Console.WriteLine($"Failure {error.Kind} HTTP {error.HttpStatusCode} reason {error.TerminationReason}");
            ++failures;
            if ((failures == 1 && error is { Kind: WindowFailureKind.Navigation, HttpStatusCode: 503, TerminationReason: null }) ||
                (interrupt && failures == 2 && error is { Kind: WindowFailureKind.RendererExited, HttpStatusCode: null } &&
                    (!OperatingSystem.IsLinux() || error.TerminationReason == RendererTerminationReason.Crashed)))
            {
                if (failures == 1 && args.Contains("--persistent"))
                {
                    window.Dismiss();
                    window.Retry();
                    if (!window.IsRetained) throw new InvalidOperationException("Retry reopened a dismissed view.");
                    ui.Post(window.Focus);
                }
                else window.Retry();
            }
            else window.Close();
        };
        window.Ready += () => ++ready;
        window.Closed += () => ++closed;
        window.BindAsync("echo", RecoveryJson.Default.String, RecoveryJson.Default.String, async (input, ct) =>
        {
            if (Interlocked.Increment(ref echoes) == 2) gate.TrySetResult();
            await gate.Task.WaitAsync(ct);
            return input;
        });
        window.Bind("requestStatus", () =>
            window.TryEmit("syncStatus", "queued", RecoveryJson.Default.String) ? "sent" : null);
        window.Bind("passed", () =>
        {
            if (interrupt && failures == 1)
                Console.WriteLine("Renderer ready for test");
            else
            {
                passed = true;
                ui.Post(window.Close);
            }
            return null;
        });
        window.Bind("failed", () => { ui.Post(window.Close); return null; });
    });
}, deadline.Token);
Console.WriteLine($"HTTP requests {visits}, failures {failures}, ready {ready}, replies {echoes}, closed {closed}");
int expected = interrupt ? 2 : 1;
return result == 0 && passed && !deadline.IsCancellationRequested &&
    visits == expected + 1 && failures == expected && ready == expected && echoes == 2 * expected && closed == 1 ? 0 : 1;

[JsonSerializable(typeof(string))]
internal partial class RecoveryJson : JsonSerializerContext;
