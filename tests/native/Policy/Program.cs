using System.Net;
using System.Text.Json.Serialization;
using Frame;

// First exercise the protocol directly to replay IDs and a previous challenge,
// then use the shipping adapter to check the surviving page's pending promises.
var builder = WebApplication.CreateSlimBuilder();
builder.Logging.ClearProviders();
builder.WebHost.ConfigureKestrel(k => k.Listen(IPAddress.Loopback, 0));
var web = builder.Build();
int forbidden = 0, slow = 0;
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

// Hold the document before headers. Require the request to have reached
// Kestrel so an early stop before navigation starts cannot pass this probe.
web.MapGet("/redirect", () => Results.Redirect("/slow?second"));
web.MapGet("/slow", async (CancellationToken cancelled) =>
{
    Interlocked.Increment(ref slow);
    await Task.Delay(TimeSpan.FromSeconds(30), cancelled);
});

web.MapFrameScript();
web.MapGet("/adapter", () => Results.Text(
    "<!doctype html><script src='/frame.js'></script><script src='/adapter.js'></script>", "text/html"));
web.MapGet("/adapter.js", () => Results.Text("""
    addEventListener("frame-ready", async () => {
      const api = window.frameDesktop;
      history.pushState({}, "", "/next");
      await new Promise(done => {
        addEventListener("hashchange", done, { once: true });
        location.hash = "details";
      });
      if (await api.call("atHash") !== "atHash") return;
      api.on("started", () => {
        history.pushState({}, "", "/adapter");
        location.assign("/slow?adapter");
        setTimeout(() => window.stop(), 1000);
      });
      const result = await api.invoke("wait", 1, {timeoutMs: 10000}).catch(e => e.code);
      await api.call(result === "cancelled" ? "recovered" : "forbidden");
    }, { once: true });
    """, "application/javascript"));

web.MapGet("/probe.js", () => Results.Text("""
    const edge = window.chrome?.webview;
    const channel = edge || window.webkit.messageHandlers.frame;
    const link = document.createElement("a");
    link.href = "#section";
    let token, delivery, retry;
    function send(id, command, proof = token) {
      channel.postMessage(JSON.stringify({v: 1, id, command, token: proof}));
    }
    function receive(raw) {
      const reply = JSON.parse(raw);
      if (reply.token) {
        token = reply.token;
        delivery = reply.channel;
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
        // A veto must preserve the command just posted by the original page.
        // Send once so retrying cannot hide a dropped dispatcher callback.
        send(2, "queued");
        location.assign("/denied");
      } else if (reply.value === "queued") {
        setTimeout(() => send(3, "survived"), 100);
      } else if (reply.value === "survived") {
        // The first cancellation belongs to a superseded request. The page
        // must stay blocked until the second provisional load stops too.
        location.assign("/slow?first");
        setTimeout(() => location.assign("/redirect"), 750);
        setTimeout(() => send(4, "forbidden"), 1250);
        setTimeout(() => {
          window.stop();
          retry = setInterval(() => {
            send(3, "forbidden"); // Cancelling must not reset the replay counter.
            send(4, "continued");
          }, 100);
        }, 1750);
      } else if (reply.event === "active" && reply.channel === delivery && reply.value === 1) {
        clearInterval(retry);
        location.assign("/next");
      } else if (reply.value === "fresh") {
        send(1, "forbidden"); // A valid token with a replayed id.
        send(2, "done");
      } else if (reply.value === "done") {
        location.assign("/adapter");
      }
    }
    if (edge) edge.addEventListener("message", e => receive(e.data));
    else window.__frameReceive = receive;
    """, "application/javascript"));

using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(30));
var calls = new List<string>();
string[] expected = ["anchor", "repeat", "sameHref", "sameHash", "reloaded", "queued", "survived", "continued", "fresh", "done", "atHash", "recovered"];
int ready = 0, closed = 0;
var result = web.RunDesktop(FrameDesktop.Create("FramePolicy"), ui =>
{
    ui.Open("probe", new("FRAME policy", web.DesktopOrigin())
    {
        AdditionalPaths = ["/next", "/slow", "/redirect", "/adapter"],
        ExternalLink = _ => { Console.WriteLine("Unexpected handoff"); Interlocked.Increment(ref forbidden); }
    }, window =>
    {
        // Exercise all three before native attachment. Windows also creates
        // the WebView2 controller asynchronously after this callback returns.
        window.FullScreen(false);
        window.Resize(800, 600);
        window.SetZoom(125);
        window.Ready += () => ready++;
        window.Closed += () => closed++;
        window.Failed += error =>
        {
            Console.WriteLine($"Policy failure {error.Kind} HTTP {error.HttpStatusCode}");
            window.Close();
        };
        window.BindAsync("wait", PolicyJson.Default.Int32, PolicyJson.Default.Int32, async (value, token) =>
        {
            ui.Post(() => window.TryEmit("started", value, PolicyJson.Default.Int32));
            await Task.Delay(Timeout.Infinite, token);
            return value;
        });
        foreach (var command in expected.Append("forbidden"))
            window.Bind(command, () =>
            {
                calls.Add(command);
                if (command == "continued") window.TryEmit("active", 1, PolicyJson.Default.Int32);
                if (command == "recovered") ui.Post(window.Close);
                return command;
            });
    });
}, deadline.Token);
Console.WriteLine($"Ready {ready}, closed {closed}, slow requests {slow}, forbidden requests {forbidden}, commands [{string.Join(", ", calls)}]");
return result == 0 && !deadline.IsCancellationRequested && slow == 3 &&
    ready == 4 && closed == 1 && forbidden == 0 &&
    calls.SequenceEqual(expected) ? 0 : 1;

[JsonSerializable(typeof(int))]
internal partial class PolicyJson : JsonSerializerContext;
