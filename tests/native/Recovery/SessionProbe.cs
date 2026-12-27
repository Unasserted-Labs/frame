using System.Diagnostics;
using Frame;

// Exercise public APIs across three real processes. The owner never shares an
// application event loop with the children. A hidden tool vetoes the first quit.
internal static class SessionProbe
{
    private sealed class StopFailure : Exception { }

    private sealed class QuitTrace : TraceListener
    {
        public volatile bool Reported;
        public override void Write(string? message) { }
        public override void WriteLine(string? message)
        {
            if (message?.Contains(nameof(StopFailure)) == true) Reported = true;
        }
    }

    internal static int Run(string[] args)
    {
        if (args.Contains("--window")) return Render(Console.ReadLine()!);
        var directory = Directory.CreateTempSubdirectory();
        var main = Path.Combine(directory.FullName, "main");
        var tool = Path.Combine(directory.FullName, "tool");
        try
        {
            var stops = 0;
            using var session = DesktopSession.Acquire("FrameSession" + Environment.ProcessId, false)!;
            session.PrepareMain();
            var draining = Path.Combine(directory.FullName, "draining");
            session.Start("FRAME session", () => draining, () => Interlocked.Increment(ref stops));
            Wait(() => File.Exists(draining));
            if (session.RequestQuitAsync().GetAwaiter().GetResult() || !File.Exists(draining + ".connected"))
                throw new InvalidOperationException("Expected a connected renderer before testing activation.");
            // The first activation reaches a retained view. The second happens
            // after its dispatcher stopped, but before the process has exited.
            int handled = 0, replacements = 0;
            session.Open("main", () => { Interlocked.Increment(ref handled); return main; });
            Wait(() => File.Exists(draining + ".draining"));
            string Reopen() { Interlocked.Increment(ref replacements); return main; }
            session.Open("main", Reopen);
            session.Open("main", Reopen);
            File.WriteAllText(draining + ".release", "");
            Wait(() => File.Exists(main) || Volatile.Read(ref stops) > 0);
            if (stops != 0 || Volatile.Read(ref handled) != 0 || Volatile.Read(ref replacements) != 1 ||
                !File.Exists(draining + ".closed"))
                throw new InvalidOperationException("Expected one replacement after normal renderer shutdown.");
            Console.WriteLine("Activation during renderer shutdown reopened one window.");
            session.Open("tool", () => tool);
            Wait(() => File.Exists(main) && File.Exists(tool));
            if (session.RequestQuitAsync().GetAwaiter().GetResult() || stops != 0 ||
                !File.Exists(main + ".1") || !File.Exists(tool + ".1"))
                throw new InvalidOperationException("A veto must preserve both renderers.");
            Console.WriteLine("Retained renderer vetoed owner quit.");

            if (session.RequestQuitAsync().GetAwaiter().GetResult() || stops != 0 ||
                !File.Exists(main + ".changed") || !File.Exists(tool + ".2"))
                throw new InvalidOperationException("Withdrawn approval must invalidate the entire round.");
            Console.WriteLine("Changed state invalidated an earlier approval.");

            if (session.RequestQuitAsync().GetAwaiter().GetResult() || stops != 0 ||
                !File.Exists(main + ".paused") || !File.Exists(tool + ".veto"))
                throw new InvalidOperationException("A prepared renderer admitted work before a peer's veto.");
            Wait(() => File.Exists(main + ".resumed3"));
            Console.WriteLine("Prepared renderer blocked edits until peer veto.");

            if (session.RequestQuitAsync().GetAwaiter().GetResult() || stops != 0)
                throw new InvalidOperationException("An unanswered prepare must time out.");
            File.WriteAllText(tool + ".release", "");
            Wait(() => File.Exists(main + ".resumed4") && File.Exists(tool + ".resumed4"));
            Console.WriteLine("Timed out quit released both renderers.");

            File.WriteAllText(main + ".request", "");
            Wait(() => Volatile.Read(ref stops) > 0);
            if (stops != 1 || !File.Exists(main + ".6") || !File.Exists(tool + ".6") ||
                File.Exists(main + ".closed") || File.Exists(tool + ".closed"))
                throw new InvalidOperationException("Expected two approvals before teardown.");
            // Dispose as soon as the stop callback fires, without waiting for renderer notifications.
            session.Dispose();
            if (!File.Exists(main + ".committed") || !File.Exists(tool + ".committed"))
                throw new InvalidOperationException("Owner shutdown overtook the commit notification.");
            if (!File.Exists(main + ".flushed") || !File.Exists(tool + ".flushed"))
                throw new InvalidOperationException("Renderer was terminated during cleanup.");
            if (!File.Exists(main + ".closed") || !File.Exists(tool + ".closed"))
                throw new InvalidOperationException("Owner shutdown did not release both renderers.");
            Console.WriteLine("Renderer requested session quit. Both approved and exited.");

            // No owner awaits RequestQuitAsync or calls Dispose until the renderer
            // exits. A failed built-in quit must still release a committed child.
            var path = Path.Combine(directory.FullName, "failed-stop");
            using var failing = DesktopSession.Acquire("FrameFailure" + Environment.ProcessId, false)!;
            int attempts = 0;
            using var trace = new QuitTrace();
            Trace.Listeners.Add(trace);
            try
            {
                failing.Start("FRAME session", () => path, () =>
                {
                    Interlocked.Increment(ref attempts);
                    throw new StopFailure();
                });
                // The owner traces the error after reaping the renderer and disposing its lease.
                Wait(() => trace.Reported);
            }
            finally { Trace.Listeners.Remove(trace); }
            if (Volatile.Read(ref attempts) != 1 || !File.Exists(path + ".closed") ||
                !File.Exists(path + ".committed") || !File.Exists(path + ".flushed"))
                throw new InvalidOperationException("Failed stop did not preserve renderer cleanup.");
            Console.WriteLine("Failed owner stop released a committed renderer.");
            return 0;
        }
        finally { directory.Delete(true); }
    }

    private static void Wait(Func<bool> condition)
    {
        if (!SpinWait.SpinUntil(condition, TimeSpan.FromSeconds(20)))
            throw new TimeoutException("Session probe timed out.");
    }

    private static int Render(string path)
    {
        var tool = Path.GetFileName(path) == "tool";
        var failedStop = Path.GetFileName(path) == "failed-stop";
        var result = FrameDesktop.Create("FrameSession").Run(ui =>
        {
            var options = WindowOptions.ForPanel("FRAME session", new("Connected", "OK", () => { }));
            var window = ui.Open("panel", options with { OnClose = CloseBehavior.Hide });
            if (Path.GetFileName(path) == "draining")
            {
                window.Dismiss();
                window.Closing += (_, request) =>
                {
                    if (request.Reason != WindowCloseReason.Quit) return;
                    request.Cancel = true;
                    File.WriteAllText(path + ".connected", "");
                };
                DesktopSession.WatchOwner(ui, window);
                ui.OnShutdown(async token =>
                {
                    File.WriteAllText(path + ".draining", "");
                    while (!File.Exists(path + ".release")) await Task.Delay(10, token);
                });
                void CloseAfterFocus()
                {
                    if (!window.IsRetained) window.Close();
                    else _ = Task.Run(async () => { await Task.Delay(10); ui.Post(CloseAfterFocus); });
                }
                File.WriteAllText(path, "");
                ui.Post(CloseAfterFocus);
                return;
            }
            if (tool) window.Dismiss();
            int votes = 0;
            window.Closing += (_, request) =>
            {
                if (request.Reason != WindowCloseReason.Quit || window.IsRetained != tool || !ui.CheckAccess)
                    throw new InvalidOperationException("Unexpected session decision.");
                File.WriteAllText(path + "." + ++votes, "");
                request.Cancel = tool && votes == 1;
                if (votes == 2)
                {
                    if (tool) Wait(() => File.Exists(Path.Combine(Path.GetDirectoryName(path)!, "main.changed")));
                    else ui.Post(() =>
                    {
                        ui.InvalidateQuit();
                        File.WriteAllText(path + ".changed", "");
                    });
                }
                if (votes == 5)
                {
                    // The retry must survive even if its first vote has not yet reached the owner.
                    if (tool) Thread.Sleep(250);
                    else { request.Cancel = true; ui.Post(ui.Exit); }
                }
            };
            ui.QuitStateChanged += state =>
            {
                if (state == SessionQuitState.Running)
                    File.WriteAllText(path + ".resumed" + votes, "");
                if (state == SessionQuitState.Committed)
                    File.WriteAllText(path + ".committed", "");
                if (state != SessionQuitState.Prepared) return;
                if (votes == 3)
                {
                    // Hold the tool's final vote until the main dispatcher has returned
                    // from its own prepare and processed an attempted edit.
                    if (tool)
                    {
                        Wait(() => File.Exists(Path.Combine(Path.GetDirectoryName(path)!, "main.paused")));
                        ui.InvalidateQuit();
                        File.WriteAllText(path + ".veto", "");
                    }
                    else ui.Post(() =>
                    {
                        if (ui.QuitState != SessionQuitState.Prepared) return;
                        try { ui.InvalidateQuit(); return; }
                        catch (InvalidOperationException) { }
                        try { ui.Open("late", options); return; }
                        catch (InvalidOperationException) { }
                        if (ui.WindowCount == 1) File.WriteAllText(path + ".paused", "");
                    });
                }
                if (votes == 4 && tool) Wait(() => File.Exists(path + ".release"));
            };
            // A session must give both renderers their normal cleanup budget.
            ui.OnShutdown(async token =>
            {
                if (!failedStop) await Task.Delay(3250, token);
                await File.WriteAllTextAsync(path + ".flushed", "ok", token);
            });
            DesktopSession.WatchOwner(ui, window);
            File.WriteAllText(path, "");
            if (failedStop) ui.Post(ui.Exit);
            else if (!tool) _ = Task.Run(() =>
            {
                Wait(() => File.Exists(path + ".request"));
                ui.Post(ui.Exit);
            });
        });
        File.WriteAllText(path + ".closed", "");
        return result;
    }
}
