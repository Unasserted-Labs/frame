using System.Net;
using Frame;

// A protocol-level probe using a real WebView. The ordinary samples exercise
// Frame.js. Here we need to deliberately replay IDs and a previous challenge.
var builder = WebApplication.CreateSlimBuilder();
builder.Logging.ClearProviders();
builder.WebHost.ConfigureKestrel(k => k.Listen(IPAddress.Loopback, 0));
var web = builder.Build();
var forbidden = 0;
web.Use(async (context, next) =>
{
    context.Response.Headers.ContentSecurityPolicy =
        "default-src 'none'; script-src 'self'; frame-src 'none'; frame-ancestors 'none'; base-uri 'none'";
    context.Response.Headers.CacheControl = "no-store";
    await next();
});
foreach (var path in new[] { "/", "/next" })
    web.MapGet(path, () => Results.Text("<!doctype html><script src='/probe.js'></script>", "text/html"));
foreach (var path in new[] { "/denied", "/popup" })
    web.MapGet(path, () => { Console.WriteLine($"Blocked resource requested: {path}"); Interlocked.Increment(ref forbidden); return Results.Text("Forbidden"); });

web.MapGet("/probe.js", () => Results.Text("""
    const edge = window.chrome?.webview;
    const channel = edge || window.webkit.messageHandlers.frame;
    let token, retry;
    function send(id, command, proof = token) {
      channel.postMessage(JSON.stringify({v: 1, id, command, token: proof}));
    }
    function receive(raw) {
      const reply = JSON.parse(raw);
      if (reply.token) {
        token = reply.token;
        if (location.pathname === "/next") {
          const old = sessionStorage.getItem("previous");
          sessionStorage.removeItem("previous");
          if (!old || old === token) return;
          send(3, "forbidden", old);
          send(1, "fresh");
        } else {
          sessionStorage.setItem("previous", token);
          window.open("/popup", "_blank");
          addEventListener("hashchange", () => send(1, "anchor"), { once: true });
          location.hash = "section";
        }
      } else if (reply.value === "anchor") {
        location.assign("/denied");
        // There is no JS event for a vetoed navigation. Retry the same
        // sequence number until the original document proves it is live.
        retry = setInterval(() => send(2, "survived"), 100);
      } else if (reply.value === "survived") {
        clearInterval(retry);
        location.assign("/next");
      } else if (reply.value === "fresh") {
        send(1, "forbidden"); // A valid token with a replayed id.
        send(2, "done");
      }
    }
    if (edge) edge.addEventListener("message", e => receive(e.data));
    else window.__frameReceive = receive;
    """, "application/javascript"));

using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(30));
var calls = new List<string>();
int ready = 0, closed = 0;
var result = web.RunDesktop(FrameDesktop.Create("FramePolicy"), ui =>
{
    ui.Open("probe", new("FRAME policy", web.DesktopOrigin())
    {
        AdditionalPaths = ["/next"],
        ExternalLink = _ => { Console.WriteLine("Unexpected handoff"); Interlocked.Increment(ref forbidden); }
    }, window =>
    {
        window.Ready += () => ready++;
        window.Closed += () => closed++;
        foreach (var command in new[] { "anchor", "survived", "fresh", "forbidden", "done" })
            window.Bind(command, () =>
            {
                calls.Add(command);
                if (command == "done") ui.Post(window.Close);
                return command;
            });
    });
}, deadline.Token);
Console.WriteLine($"Ready {ready}, closed {closed}, forbidden requests {forbidden}, commands [{string.Join(", ", calls)}]");
return result == 0 && !deadline.IsCancellationRequested && ready == 2 && closed == 1 && forbidden == 0 &&
    calls.SequenceEqual(["anchor", "survived", "fresh", "done"]) ? 0 : 1;
