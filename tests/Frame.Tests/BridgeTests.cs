using System.Collections.Concurrent;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Frame.Tests;

[JsonSerializable(typeof(int))]
[JsonSerializable(typeof(int[]))]
[JsonSerializable(typeof(double))]
[JsonSerializable(typeof(string))]
internal partial class BridgeJson : JsonSerializerContext;

public class BridgeTests
{
    private static readonly Uri Page = new("http://127.0.0.1:8080/");

    // Keep async completions on the synchronous test loop just as the native providers do.
    private sealed class Dispatcher(int reject = 0) : IDesktopBackend
    {
        private readonly BlockingCollection<Action> queue = new();
        private int firstReply;
        public Guid Channel { get; private set; }
        public Native View { get; } = new();
        public Features Features => Features.Windows | Features.DocumentMessages;
        public bool Post(Action action)
        {
            if (Interlocked.Decrement(ref reject) >= 0) return false;
            queue.Add(action);
            return true;
        }
        public INativeWindow Create(WindowOptions options) => View;
        public void Stop() { }
        public int Run(Action started, bool background) { started(); return 0; }

        public void DrainUntil(Func<bool> condition)
        {
            while (!condition())
            {
                Assert.True(queue.TryTake(out var next, TimeSpan.FromSeconds(5)), "No dispatcher callback");
                next();
            }
        }

        public string Load()
        {
            View.Load(Page);
            firstReply = View.Sent.Count;
            var challenge = JsonSerializer.Deserialize<JsonElement>(View.Sent.Last());
            Channel = challenge.GetProperty("channel").GetGuid();
            return challenge.GetProperty("token").GetString()!;
        }

        public JsonElement Reply(int id)
        {
            JsonElement? result = null;
            DrainUntil(() =>
            {
                foreach (var json in View.Sent.Skip(firstReply))
                {
                    var item = JsonSerializer.Deserialize<JsonElement>(json);
                    if (item.TryGetProperty("id", out var key) && key.GetInt32() == id)
                    {
                        Assert.Equal(Channel, item.GetProperty("channel").GetGuid());
                        Assert.False(item.TryGetProperty("token", out _));
                        result = item;
                        return true;
                    }
                }
                return false;
            });
            return result!.Value;
        }

        public void Send(string token, int id, object? payload, string command = "read", int timeoutMs = 5000) =>
            View.Receive(Page, JsonSerializer.Serialize(new { v = 2, token, id, command, payload, timeoutMs }));
    }

    [Fact]
    public void ReloadScopesReusedIdsToANewChannelWhileResumePreservesIt()
    {
        var backend = new Dispatcher();
        new FrameApp(backend, true).Run(ui =>
        {
            var window = ui.Open("main", new("Test", Page) { OnClose = CloseBehavior.Hide }, w =>
            {
                w.Bind("large", () => new string('猫', 32_768));
                w.BindAsync("read", BridgeJson.Default.Int32, BridgeJson.Default.Int32,
                    (index, _) => ValueTask.FromResult(index));
            });
            Guid previous = Guid.Empty;
            for (var page = 1; page <= 2; page++)
            {
                var token = backend.Load();
                Assert.NotEqual(previous, backend.Channel);
                previous = backend.Channel;
                backend.Send(token, 1, page);
                Assert.Equal(page, backend.Reply(1).GetProperty("value").GetInt32());
                backend.Send(token, 2, false);
                Assert.Equal("invalid_payload", backend.Reply(2).GetProperty("error").GetString());
                backend.View.Receive(Page, JsonSerializer.Serialize(new { v = 1, token, id = 3, command = "large" }));
                Assert.Equal(JsonValueKind.Null, backend.Reply(3).GetProperty("value").ValueKind);

                window.Dismiss();
                window.Show();
                var resume = JsonSerializer.Deserialize<JsonElement>(backend.View.Sent.Last());
                Assert.True(resume.GetProperty("resumed").GetBoolean());
                Assert.Equal(backend.Channel, resume.GetProperty("channel").GetGuid());
                Assert.False(resume.TryGetProperty("token", out _));
            }
        });
    }

    [Fact]
    public void UnknownLegacyCommandSettlesAndConsumesItsSequenceNumber()
    {
        var backend = new Dispatcher();
        new FrameApp(backend).Run(ui =>
        {
            ui.Open("main", new("Test", Page), w => w.Bind("read", () => "known"));
            var token = backend.Load();
            void Call(int id, string command) => backend.View.Receive(Page, JsonSerializer.Serialize(new { v = 1, token, id, command }));
            Call(1, "typo");
            Assert.Equal(JsonValueKind.Null, backend.Reply(1).GetProperty("value").ValueKind);
            Call(1, "read");
            Call(2, "read");
            Assert.Equal("known", backend.Reply(2).GetProperty("value").GetString());
            Assert.Equal(3, backend.View.Sent.Count);
        });
    }

    [Fact]
    public void TypedCommandsCompleteOutOfOrderAndRejectReplaysAndForeignDocuments()
    {
        var backend = new Dispatcher();
        var first = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int calls = 0;
        new FrameApp(backend).Run(ui =>
        {
            ui.Open("main", new("Test", Page), w => w.BindAsync("read", BridgeJson.Default.Int32,
                BridgeJson.Default.String, async (index, ct) =>
                {
                    Interlocked.Increment(ref calls);
                    if (index == 1) await first.Task.WaitAsync(ct);
                    return ui.CheckAccess ? "wrong-thread" : index.ToString();
                }));
            var token = backend.Load();
            var tooLong = new string('x', 65536);
            backend.Send(token, 1, tooLong);
            backend.Send("invalid", 1, 4);
            backend.View.Receive(new("http://127.0.0.1:8081/"), JsonSerializer.Serialize(new { v = 2, token, id = 1, command = "read", payload = 4, timeoutMs = 5000 }));
            backend.Send(token, 1, 1);
            backend.Send(token, 1, 4);
            backend.Send(token, 2, 2);
            Assert.Equal("2", backend.Reply(2).GetProperty("value").GetString());
            Assert.Equal(2, backend.View.Sent.Count);
            first.SetResult();
            Assert.Equal("1", backend.Reply(1).GetProperty("value").GetString());
            Assert.Equal(2, calls);
        });
    }

    [Fact]
    public void ErrorsAreBoundedAndNeverIncludeExceptionDetails()
    {
        var backend = new Dispatcher();
        using var errors = new BlockingCollection<BridgeError>();
        new FrameApp(backend).Run(ui =>
        {
            ui.BridgeError += errors.Add;
            ui.Open("main", new("Test", Page), w => w.BindAsync("read", BridgeJson.Default.Int32,
                BridgeJson.Default.String, async (value, ct) =>
                {
                    if (value == 0) throw new InvalidOperationException("private");
                    if (value == 1) await Task.Delay(Timeout.Infinite, ct);
                    return new string('a', 65537);
                }));
            var token = backend.Load();
            backend.Send(token, 1, 0, command: "missing");
            backend.Send(token, 2, "bad");
            backend.Send(token, 3, 0);
            backend.Send(token, 4, 1, timeoutMs: 50);
            backend.Send(token, 5, 2);
            Assert.Equal("unknown_command", backend.Reply(1).GetProperty("error").GetString());
            Assert.Equal("invalid_payload", backend.Reply(2).GetProperty("error").GetString());
            Assert.Equal("handler_failed", backend.Reply(3).GetProperty("error").GetString());
            Assert.Equal("timeout", backend.Reply(4).GetProperty("error").GetString());
            Assert.Equal("response_too_large", backend.Reply(5).GetProperty("error").GetString());
            Assert.DoesNotContain(backend.View.Sent, s => s.Contains("private"));
            var observed = new Dictionary<string, BridgeError>();
            for (var i = 0; i < 5; i++)
            {
                Assert.True(errors.TryTake(out var error, TimeSpan.FromSeconds(5)));
                observed.Add(error.Code, error);
            }
            Assert.Equal(BridgeErrorStage.Dispatch, observed["timeout"].Stage);
            Assert.IsType<TimeoutException>(observed["timeout"].Exception);
            Assert.Equal(BridgeErrorStage.Serialize, observed["response_too_large"].Stage);
            Assert.Null(observed["response_too_large"].Exception);
        });
    }

    [Fact]
    public void TypedDiagnosticsIdentifyTheFailingStageWithoutChangingReplies()
    {
        var backend = new Dispatcher();
        using var errors = new BlockingCollection<(BridgeError Error, bool OnDispatcher)>();
        var failure = new JsonException("private handler detail");
        var calls = 0;
        new FrameApp(backend).Run(ui =>
        {
            ui.BridgeError += _ => throw new InvalidOperationException("broken sink");
            ui.BridgeError += error => errors.Add((error, ui.CheckAccess));
            ui.Open("reader", new("Test", Page), w => w.BindAsync("read", BridgeJson.Default.Int32Array,
                BridgeJson.Default.Double, async (values, ct) =>
                {
                    Interlocked.Increment(ref calls);
                    await Task.Yield();
                    if (values[0] == 1) throw failure;
                    if (values[0] == 2) return double.NaN;
                    if (values[0] == 3) throw new OperationCanceledException(ct);
                    return values[0];
                }));
            var token = backend.Load();
            BridgeError Check(int id, object? payload, string code, BridgeErrorStage stage)
            {
                backend.Send(token, id, payload);
                var reply = backend.Reply(id);
                Assert.Equal(code, reply.GetProperty("error").GetString());
                Assert.Equal(4, reply.GetPropertyCount());
                Assert.True(errors.TryTake(out var item, TimeSpan.FromSeconds(5)));
                Assert.False(item.OnDispatcher);
                Assert.Equal("reader", item.Error.WindowId);
                Assert.Equal("read", item.Error.Command);
                Assert.Equal(code, item.Error.Code);
                Assert.Equal(stage, item.Error.Stage);
                return item.Error;
            }

            var invalid = Check(1, new object[] { 1, "private input" }, "invalid_payload", BridgeErrorStage.Deserialize);
            Assert.IsType<JsonException>(invalid.Exception);
            Assert.Equal("$[1]", invalid.JsonPath);
            Assert.Null(Check(2, null, "invalid_payload", BridgeErrorStage.Deserialize).Exception);
            Assert.Equal(0, calls);
            var handler = Check(3, new[] { 1 }, "handler_failed", BridgeErrorStage.Handler);
            Assert.Same(failure, handler.Exception);
            Assert.Null(handler.JsonPath);
            var output = Check(4, new[] { 2 }, "handler_failed", BridgeErrorStage.Serialize);
            Assert.IsType<ArgumentException>(output.Exception);
            backend.Send(token, 5, new[] { 3 });
            Assert.Equal("cancelled", backend.Reply(5).GetProperty("error").GetString());
            backend.Send(token, 6, new[] { 6 });
            Assert.Equal(6, backend.Reply(6).GetProperty("value").GetInt32());
            Assert.DoesNotContain(backend.View.Sent, text => text.Contains("private"));
            Assert.Empty(errors);
        });
    }

    [Fact]
    public void DispatcherDiagnosticsAreIsolatedFromNestedCallsAndDroppedReplies()
    {
        var backend = new Dispatcher();
        var failure = new InvalidOperationException("private path");
        var errors = new List<BridgeError>();
        new FrameApp(backend).Run(ui =>
        {
            ui.Open("picker", new("Test", Page), w =>
            {
                w.Bind("pick", () => throw failure);
                w.Bind("large", () => new string('猫', 32_768));
                w.Bind("empty", () => null);
                w.Bind("reload", () => { backend.Load(); throw failure; });
            });
            var token = backend.Load();
            void Call(int id, string command) =>
                backend.View.Receive(Page, JsonSerializer.Serialize(new { v = 1, token, id, command }));
            ui.BridgeError += error =>
            {
                if (error.Command == "pick") Call(2, "missing");
                throw new InvalidOperationException("broken sink");
            };
            ui.BridgeError += errors.Add;
            backend.Send("invalid", 1, 0, "missing");
            Call(1, "pick");
            Call(1, "pick");
            Call(3, "empty");
            Call(4, "large");
            for (var id = 1; id <= 4; id++)
                Assert.Equal(JsonValueKind.Null, backend.Reply(id).GetProperty("value").ValueKind);
            backend.Send(token, 5, 0, "missing");
            Assert.Equal("unknown_command", backend.Reply(5).GetProperty("error").GetString());
            Call(6, "reload");
            Assert.Equal(7, backend.View.Sent.Count); // Two challenges, five replies.
            Assert.DoesNotContain(backend.View.Sent, text => text.Contains("private"));
            Assert.Equal(["handler_failed", "response_too_large", "unknown_command"], errors.Select(e => e.Code));
            Assert.Equal("picker", errors[0].WindowId);
            Assert.Equal("pick", errors[0].Command);
            Assert.Same(failure, errors[0].Exception);
            Assert.Equal(BridgeErrorStage.Handler, errors[0].Stage);
            Assert.Equal(BridgeErrorStage.Serialize, errors[1].Stage);
            Assert.Null(errors[1].Exception);
            Assert.Equal(BridgeErrorStage.Dispatch, errors[2].Stage);
            Assert.Equal("missing", errors[2].Command);
        });
    }

    [Fact]
    public void RejectedCompletionIsDeliveredOnceAndAllHandlerSlotsRemainUsable()
    {
        var backend = new Dispatcher(reject: 3);
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        new FrameApp(backend).Run(ui =>
        {
            ui.Open("main", new("Test", Page), w => w.BindAsync("read", BridgeJson.Default.Int32,
                BridgeJson.Default.Int32, async (value, ct) =>
                {
                    if (value != 1) await gate.Task.WaitAsync(ct);
                    return value;
                }));
            var token = backend.Load();
            backend.Send(token, 1, 1);
            Assert.Equal(1, backend.Reply(1).GetProperty("value").GetInt32());
            for (int id = 2; id <= 33; id++) backend.Send(token, id, id);
            Assert.Equal(2, backend.View.Sent.Count);
            gate.SetResult();
            backend.DrainUntil(() => backend.View.Sent.Count == 34);
            var ids = backend.View.Sent.Skip(1).Select(s =>
                JsonSerializer.Deserialize<JsonElement>(s).GetProperty("value").GetInt32()).Order();
            Assert.Equal(Enumerable.Range(1, 33), ids);
        });
    }

    [Fact]
    public void DispatcherLimitsOutstandingHandlersEvenWhenTheClientSkipsItsOwnLimit()
    {
        var backend = new Dispatcher();
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        new FrameApp(backend).Run(ui =>
        {
            var errors = new List<BridgeError>();
            ui.BridgeError += errors.Add;
            ui.Open("main", new("Test", Page), w => w.BindAsync("read", BridgeJson.Default.Int32,
                BridgeJson.Default.String, async (value, ct) =>
                {
                    await gate.Task.WaitAsync(ct);
                    return "finished";
                }));
            var token = backend.Load();
            for (int id = 1; id <= 33; ++id) backend.Send(token, id, id);
            Assert.Equal("busy", backend.Reply(33).GetProperty("error").GetString());
            Assert.Equal("busy", Assert.Single(errors).Code);
            gate.SetResult();
            backend.DrainUntil(() => backend.View.Sent.Count == 34);
        });
    }

    [Theory]
    [InlineData("navigation")]
    [InlineData("hash")]
    [InlineData("abort")]
    [InlineData("close")]
    public void InvalidationCancelsTheWorkerAndSuppressesItsResponse(string action)
    {
        var backend = new Dispatcher();
        var started = false;
        var cancelled = false;
        new FrameApp(backend).Run(ui =>
        {
            var window = ui.Open("main", new("Test", Page), w => w.BindAsync("read", BridgeJson.Default.Int32,
                BridgeJson.Default.String, async (value, ct) =>
                {
                    if (value != 1) return "fresh";
                    ui.Post(() => started = true);
                    try { await Task.Delay(Timeout.Infinite, ct); }
                    finally { ui.Post(() => cancelled = true); }
                    return "private";
                }));
            var token = backend.Load();
            backend.Send(token, 1, 1);
            backend.DrainUntil(() => started);
            if (action == "navigation")
            {
                token = backend.Load();
                backend.Send(token, 1, 2);
                Assert.Equal("fresh", backend.Reply(1).GetProperty("value").GetString());
            }
            else if (action == "hash")
            {
                Assert.True(backend.View.Navigate(new Uri(Page, "#next")));
                Assert.True(backend.View.Navigate(Page));
                backend.DrainUntil(() => backend.View.Sent.Count > 1);
                var notice = JsonSerializer.Deserialize<JsonElement>(backend.View.Sent.Last());
                Assert.Equal(backend.Channel, notice.GetProperty("channel").GetGuid());
                Assert.Equal(1, notice.GetProperty("cancelThrough").GetInt32());
                Assert.False(notice.TryGetProperty("value", out _));
            }
            else if (action == "abort")
                backend.View.Receive(Page, JsonSerializer.Serialize(new { v = 2, token, id = 2, cancel = 1 }));
            else window.Close();

            backend.DrainUntil(() => cancelled);
            Assert.Equal(action switch { "navigation" => 3, "hash" => 2, _ => 1 }, backend.View.Sent.Count);
        });
    }

    [Theory]
    [InlineData("close")]
    [InlineData("exit")]
    [InlineData("reload")]
    [InlineData("timeout")]
    [InlineData("lifetime")]
    public void ShutdownWaitsForWorkersAfterTheirDocumentIsGone(string action)
    {
        var backend = new Dispatcher();
        using var lifetime = new CancellationTokenSource();
        bool started = false, saved = false, finished = false;
        var app = new FrameApp(backend);
        var code = app.Run(ui =>
        {
            var window = ui.Open("main", new("Test", Page), w => w.BindAsync("read", BridgeJson.Default.Int32,
                BridgeJson.Default.String, async (_, ct) =>
                {
                    ui.Post(() => started = true);
                    try { await Task.Delay(Timeout.Infinite, ct); }
                    finally
                    {
                        await Task.Delay(40);
                        saved = true;
                    }
                    return "ignored";
                }));
            ui.OnShutdown(_ =>
            {
                finished = saved && window.IsClosed && !ui.CheckAccess && !ui.Post(() => { });
                return ValueTask.CompletedTask;
            });
            backend.Send(backend.Load(), 1, 1, timeoutMs: action == "timeout" ? 250 : 5000);
            backend.DrainUntil(() => started);
            switch (action)
            {
                case "close": window.Close(); break;
                case "exit": ui.Exit(); break;
                case "reload": backend.Load(); break;
                case "timeout": Assert.Equal("timeout", backend.Reply(1).GetProperty("error").GetString()); break;
                case "lifetime": lifetime.Cancel(); break;
            }
        }, lifetime.Token);
        Assert.Equal(0, code);
        Assert.True(finished);
        Assert.False(app.ShutdownTimedOut);
    }

    [Fact]
    public void NonCooperativeCommandCannotBlockExitOrRaceTheNextCleanupStep()
    {
        var backend = new Dispatcher();
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var app = new FrameApp(backend) { ShutdownTimeout = TimeSpan.FromMilliseconds(100) };
        bool started = false, cleanup = false;
        try
        {
            var code = app.Run(ui =>
            {
                ui.OnShutdown(_ => { cleanup = true; return ValueTask.CompletedTask; });
                ui.Open("main", new("Test", Page), w => w.BindAsync("read", BridgeJson.Default.Int32,
                    BridgeJson.Default.String, async (_, _) =>
                    {
                        ui.Post(() => started = true);
                        await release.Task.WaitAsync(TimeSpan.FromSeconds(10));
                        return "late";
                    }));
                backend.Send(backend.Load(), 1, 1);
                backend.DrainUntil(() => started);
            });
            Assert.Equal(1, code);
            Assert.True(app.ShutdownTimedOut);
            Assert.False(cleanup);
            Assert.Single(backend.View.Sent);
        }
        finally { release.TrySetResult(); }
    }
}
