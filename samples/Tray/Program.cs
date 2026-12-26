using Frame;

using var exit = new ManualResetEventSlim();
using var tray = FrameTray.Create("FRAME", [
    new TrayMenuItem("Open", () => Console.WriteLine("Open"))
    {
        Flyout = () => new TrayFlyout("Workspace ready", "Choose an action below.",
            new TrayMenuItem("Open", () => Console.WriteLine("Open")),
            new TrayMenuItem("Details", () => Console.WriteLine("Details")))
    },
    new TrayMenuItem("Details", () => Console.WriteLine("Details")),
    new TrayMenuItem("Exit", exit.Set)
]);

if (args.Contains("--smoke"))
{
    if (tray.TryNotify("")) throw new InvalidOperationException("Invalid notification accepted.");
    tray.Dispose();
    if (tray.IsVisible || tray.TryNotify("Closed")) throw new InvalidOperationException("Tray still active.");
    Console.WriteLine("Tray cleanup passed");
    return;
}

Console.CancelKeyPress += (_, e) => { e.Cancel = true; exit.Set(); };
if (!tray.IsVisible) Console.WriteLine("No tray owner detected yet. Ctrl+C exits.");
exit.Wait();
