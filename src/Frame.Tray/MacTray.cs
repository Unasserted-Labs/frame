using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading.Channels;

namespace Frame;

// A background service may have no AppKit loop. The native companion owns
// one on its own main thread. Only its output reader calls application code.
internal sealed class MacTray(string title, TrayMenuItem[] items, string label) : FrameTray(title, items)
{
    private readonly Channel<string[]> commands = Channel.CreateBounded<string[]>(new BoundedChannelOptions(64)
    {
        SingleReader = true
    });
    private readonly TaskCompletionSource ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private Process? process;
    private volatile bool visible, canNotify;
    private TrayFlyout? current;
    private long revision;

    public override bool IsVisible => !Disposed && visible;

    private protected override void Start()
    {
        var path = Path.Combine(AppContext.BaseDirectory, "frame_tray");
        var helper = Process.Start(new ProcessStartInfo(path)
        {
            UseShellExecute = false,
            RedirectStandardInput = true,
            RedirectStandardOutput = true
        }) ?? throw new PlatformNotSupportedException("Cannot start the macOS status item.");
        process = helper;
        var first = Items[0];
        var primary = first.OnPrimaryClick != null || first.Flyout != null || first.OnFlyoutClick != null;
        commands.Writer.TryWrite(["start", Title, label, primary ? "1" : "0", .. Items.Select(item => item.Label)]);
        _ = WriteCommands(helper.StandardInput);
        _ = ReadEvents(helper.StandardOutput);
        ready.Task.WaitAsync(TimeSpan.FromSeconds(10)).GetAwaiter().GetResult();
    }

    private async Task WriteCommands(StreamWriter input)
    {
        try
        {
            using (input)
            {
                await foreach (var args in commands.Reader.ReadAllAsync().ConfigureAwait(false))
                {
                    var message = JsonSerializer.Serialize(args, MacTrayJson.Default.StringArray);
                    await input.WriteLineAsync(message).ConfigureAwait(false);
                }
            }
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException)
        {
            ready.TrySetException(ex);
        }
    }

    private async Task ReadEvents(StreamReader output)
    {
        try
        {
            while (await output.ReadLineAsync().ConfigureAwait(false) is { } line && !Disposed)
            {
                try { Receive(line.Split(' ')); }
                catch (Exception ex)
                {
                    current = null;
                    commands.Writer.TryWrite(["dismiss"]);
                    Trace.TraceError("Status item callback failed ({0}).", ex.GetType().Name);
                }
            }
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException)
        {
            ready.TrySetException(ex);
        }
        finally
        {
            visible = false;
            commands.Writer.TryComplete();
            ready.TrySetException(new PlatformNotSupportedException("The macOS status item stopped before registration."));
        }
    }

    // Process helper events serially, including snapshot changes and callbacks.
    internal void Receive(string[] fields)
    {
        if (Disposed) return;
        switch (fields)
        {
            case ["ready", var supported]:
                canNotify = supported == "1";
                visible = true;
                ready.TrySetResult();
                break;
            case ["menu"]:
                commands.Writer.TryWrite(["menu", string.Concat(Items.Select(CheckState))]);
                break;
            case ["invoke", var index] when int.TryParse(index, out var selected):
                Invoke(selected);
                break;
            case ["activate", var l, var t, var r, var b]:
                if (Items[0].Flyout != null)
                {
                    if (!Present(refresh: false)) Invoke(0, primary: true);
                }
                else if (Items[0].OnFlyoutClick is { } open)
                    open(new(Coordinate(l), Coordinate(t), Coordinate(r), Coordinate(b)));
                else Invoke(0, primary: true);
                break;
            case ["refresh", var id] when long.TryParse(id, out var active) && active == revision && current != null:
                if (!Present(refresh: true)) commands.Writer.TryWrite(["dismiss"]);
                break;
            case ["closed", var id] when long.TryParse(id, out var closed) && closed == revision:
                current = null;
                break;
            case ["action", var id, var button] when long.TryParse(id, out var clicked) && clicked == revision &&
                    current != null && int.TryParse(button, out var item) && (uint)item < current.Actions.Length:
                var action = current.Actions[item];
                current = null;
                action.Invoke();
                break;
        }
    }

    private static int Coordinate(string field) => int.Parse(field, CultureInfo.InvariantCulture);

    // Tie every button to an immutable snapshot. A delayed event for a
    // replaced card must never trigger an unrelated command at the same index.
    private bool Present(bool refresh)
    {
        var next = Items[0].Flyout?.Invoke()?.Snapshot();
        if (next == null) { current = null; return false; }
        var id = (revision + 1).ToString(CultureInfo.InvariantCulture);
        if (!commands.Writer.TryWrite([refresh ? "update" : "show", id, next.Heading, next.Detail,
            .. next.Actions.Select(item => item.Label)]))
        {
            current = null;
            throw new InvalidOperationException("The macOS status item is unavailable or busy.");
        }
        revision++;
        current = next;
        return true;
    }

    private static char CheckState(TrayMenuItem item)
    {
        try { return item.IsChecked?.Invoke() == true ? '1' : '0'; }
        catch { return '0'; }
    }

    private protected override void RequestRefresh()
    {
        if (Items[0].Flyout != null) commands.Writer.TryWrite(["refresh"]);
    }

    private protected override bool Notify(string message) =>
        IsVisible && canNotify && commands.Writer.TryWrite(["notify", message]);

    private protected override void Stop()
    {
        commands.Writer.TryComplete(); // Writer closes stdin, which removes the icon and quits.
        if (process == null) return;
        try
        {
            if (!process.WaitForExit(3000)) { process.Kill(); process.WaitForExit(3000); }
        }
        catch (InvalidOperationException) { }
        finally { process.Dispose(); }
    }
}

[JsonSerializable(typeof(string[]))]
internal partial class MacTrayJson : JsonSerializerContext;
