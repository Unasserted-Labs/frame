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
    web.MapGet(path, () => Results.Text("<!doctype html><body><script src='/probe.js'></script>", "text/html"));
foreach (var path in new[] { "/denied", "/popup" })
    web.MapGet(path, () => { Console.WriteLine($"Blocked resource requested: {path}"); Interlocked.Increment(ref forbidden); return Results.Text("Forbidden"); });

web.MapGet("/probe.js", () => Results.Text("""
    const edge = window.chrome?.webview;
    const channel = edge || window.webkit.messageHandlers.frame;
    const link = document.createElement("a");
    link.href = "#section";
    let token, retry;
    function send(id, command, proof = token) {
      channel.postMessage(JSON.stringify({v: 1, id, command, token: proof}));
    }
    function receive(raw) {
      const reply = JSON.parse(raw);
      if (reply.token) {
        token = reply.token;
        const old = sessionStorage.getItem("previous");
        sessionStorage.setItem("previous", token);
        if (!old) {
          window.open("/popup", "_blank");
          document.body.append(link);
          addEventListener("hashchange", () => send(1, "anchor"), { once: true });
          link.click();
        } else if (old !== token) {
          send(7, "forbidden", old);
          send(1, location.pathname === "/next" ? "fresh" : "reloaded");
        }
      } else if (reply.value === "anchor") {
        // Repeating an anchor has no hashchange event. Give the engine a turn
        // to deliver its navigation policy callback before each request.
        link.click();
        setTimeout(() => send(2, "repeat"), 50);
      } else if (reply.value === "repeat") {
        location.href = "#section";
        setTimeout(() => send(3, "sameHref"), 50);
      } else if (reply.value === "sameHref") {
        location.hash = "section";
        setTimeout(() => send(4, "sameHash"), 50);
      } else if (reply.value === "sameHash") {
        location.reload();
      } else if (reply.value === "reloaded") {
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
string[] expected = ["anchor", "repeat", "sameHref", "sameHash", "reloaded", "survived", "fresh", "done"];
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
        foreach (var command in expected.Append("forbidden"))
            window.Bind(command, () =>
            {
                calls.Add(command);
                if (command == "done") ui.Post(window.Close);
                return command;
            });
    });
}, deadline.Token);
Console.WriteLine($"Ready {ready}, closed {closed}, forbidden requests {forbidden}, commands [{string.Join(", ", calls)}]");
return result == 0 && !deadline.IsCancellationRequested && ready == 3 && closed == 1 && forbidden == 0 &&
    calls.SequenceEqual(expected) ? 0 : 1;
