using Frame;

// Exercise public APIs across three real processes. The owner never shares an
// application event loop with the children. A hidden tool vetoes the first quit.
internal static class SessionProbe
{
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
            session.Start("FRAME session", () => main, () => Interlocked.Increment(ref stops));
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

            File.WriteAllText(main + ".request", "");
            Wait(() => Volatile.Read(ref stops) > 0);
            if (stops != 1 || !File.Exists(main + ".4") || !File.Exists(tool + ".4") ||
                File.Exists(main + ".closed") || File.Exists(tool + ".closed"))
                throw new InvalidOperationException("Expected two approvals before teardown.");
            session.Dispose();
            if (!File.Exists(main + ".flushed") || !File.Exists(tool + ".flushed"))
                throw new InvalidOperationException("Renderer was terminated during cleanup.");
            if (!File.Exists(main + ".closed") || !File.Exists(tool + ".closed"))
                throw new InvalidOperationException("Owner shutdown did not release both renderers.");
            Console.WriteLine("Renderer requested session quit. Both approved and exited.");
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
        var result = FrameDesktop.Create("FrameSession").Run(ui =>
        {
            var options = WindowOptions.ForPanel("FRAME session", new("Connected", "OK", () => { }));
            var window = ui.Open("panel", options with { OnClose = CloseBehavior.Hide });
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
                if (votes == 3)
                {
                    // The retry must survive even if its first vote has not yet reached the owner.
                    if (tool) Thread.Sleep(250);
                    else { request.Cancel = true; ui.Post(ui.Exit); }
                }
            };
            // A session must give both renderers their normal cleanup budget.
            ui.OnShutdown(async token =>
            {
                await Task.Delay(3250, token);
                await File.WriteAllTextAsync(path + ".flushed", "ok", token);
            });
            DesktopSession.WatchOwner(ui, window);
            File.WriteAllText(path, "");
            if (!tool) _ = Task.Run(() =>
            {
                Wait(() => File.Exists(path + ".request"));
                ui.Post(ui.Exit);
            });
        });
        File.WriteAllText(path + ".closed", "");
        return result;
    }
}
