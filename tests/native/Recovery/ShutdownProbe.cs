using System.Collections.Concurrent;
using System.Net;
using Frame;

internal static class ShutdownProbe
{
    internal static int CheckSibling()
    {
        var cleanup = new IOException("Panel cleanup");
        bool vetoed = false, saved = false;
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var app = FrameDesktop.Create("FrameCloseFailure");
        try
        {
            app.Run(ui =>
            {
                var options = WindowOptions.ForPanel("Notes", new("Draft", "OK", () => { }));
                // A sign-in window can close while its successor is still being configured.
                var login = ui.Open("login", options);
                var draft = ui.Open("draft", options, _ => login.Close());
                draft.Closing += (_, e) => e.Cancel = !saved;
                var tool = ui.Open("tool", options);
                tool.Closed += () => throw cleanup;
                tool.Closed += () => ui.Post(() =>
                {
                    ui.Exit();
                    vetoed = !draft.IsClosed && ui.WindowCount == 1;
                    saved = true;
                    draft.Close();
                });
                ui.Post(tool.Close);
            }, deadline.Token);
        }
        catch (IOException error) when (ReferenceEquals(error, cleanup))
        {
            Console.WriteLine($"Sibling vetoed quit after cleanup failure: {vetoed}, saved: {saved}");
            return vetoed && saved && !deadline.IsCancellationRequested ? 0 : 1;
        }
        return 1;
    }

    // Native callbacks can destroy both windows before managed teardown gets control.
    internal static int CheckFailures()
    {
        var startup = new ApplicationException("Startup");
        var first = new IOException("First panel");
        var second = new IOException("Second panel");
        var flush = new IOException("Flush");
        var app = FrameDesktop.Create("FrameShutdownErrors");
        try
        {
            app.Run(ui =>
            {
                foreach (var failure in new[] { first, second })
                {
                    var panel = WindowOptions.ForPanel(failure.Message, new("Ready", "OK", () => { }));
                    ui.Open(failure.Message, panel).Closed += () => throw failure;
                }
                ui.OnShutdown(_ => throw flush);
                throw startup;
            });
        }
        catch (AggregateException error)
        {
            var failures = error.Flatten().InnerExceptions;
            Console.WriteLine($"Shutdown errors: {string.Join(", ", failures.Select(e => e.Message))}");
            if (failures.Count == 4 && failures.Contains(startup) && failures.Contains(first)
                && failures.Contains(second) && failures.Contains(flush)) return 0;
            throw;
        }
        return 1;
    }

    internal static int Run()
    {
        var directory = Directory.CreateTempSubdirectory();
        try { return Run(Path.Combine(directory.FullName, "checkpoint.txt")); }
        finally { directory.Delete(true); }
    }

    private static int Run(string checkpoint)
    {
        var events = new ConcurrentQueue<string>();
        var store = new MonitorStore(checkpoint, events);
        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.ConfigureKestrel(k => k.Listen(IPAddress.Loopback, 0));
        builder.Services.AddHostedService(_ => store);
        var web = builder.Build();
        web.Lifetime.ApplicationStopping.Register(() => events.Enqueue("host stopping"));
        web.MapFrameScript();
        web.MapGet("/", () => Results.Content("""
            <!doctype html><script src="/frame.js"></script>
            <script>
              addEventListener('frame-ready', () => {
                window.frameDesktop.invoke('monitor', '42', { timeoutMs: 120000 });
              }, { once: true });
            </script>
            """, "text/html"));

        var app = FrameDesktop.Create("FrameShutdown");
        app.ShutdownTimeout = TimeSpan.FromSeconds(5);
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(45));
        int result = web.RunDesktopParallel(app, ui =>
        {
            ui.OnShutdown(async token =>
            {
                var offset = await File.ReadAllTextAsync(checkpoint, token);
                events.Enqueue("read offset " + offset);
            });
            ui.Open("monitor", new("FRAME log monitor", web.DesktopOrigin()), window =>
            {
                window.Closing += (_, _) => events.Enqueue("closing");
                window.BindAsync("monitor", RecoveryJson.Default.String, RecoveryJson.Default.String, async (offset, ct) =>
                {
                    // Close the last window only once the worker is running.
                    ui.Post(window.Close);
                    try { await Task.Delay(Timeout.Infinite, ct); }
                    catch (OperationCanceledException) when (ct.IsCancellationRequested)
                    {
                        events.Enqueue("cancelled");
                        await store.CheckpointAsync(offset);
                        throw;
                    }
                    return offset;
                });
            });
        }, deadline.Token);

        events.Enqueue("returned");
        Console.WriteLine($"Shutdown order: {string.Join(", ", events)}");
        string[] expected = ["closing", "cancelled", "saved", "read offset 42", "host stopping", "stopped", "disposed", "returned"];
        return result == 0 && !deadline.IsCancellationRequested && events.SequenceEqual(expected) ? 0 : 1;
    }

    private sealed class MonitorStore(string checkpoint, ConcurrentQueue<string> events) : IHostedService, IDisposable
    {
        public Task StartAsync(CancellationToken token) => Task.CompletedTask;

        public async Task CheckpointAsync(string offset)
        {
            await Task.Delay(750);
            await File.WriteAllTextAsync(checkpoint, offset);
            events.Enqueue("saved");
        }

        public Task StopAsync(CancellationToken token)
        {
            events.Enqueue("stopped");
            return Task.CompletedTask;
        }

        public void Dispose() => events.Enqueue("disposed");
    }
}
