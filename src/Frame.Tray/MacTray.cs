using System.Diagnostics;

namespace Frame;

// AppKit runs on the main thread of a dedicated helper. Application strings are
// arguments, never interpolated JavaScript. Only a ready marker and integer IDs return.
internal sealed class MacTray(string title, TrayMenuItem[] items, string label) : FrameTray(title, items)
{
    const string Script = """
        ObjC.import('AppKit')
        function run(args) {
          const app = $.NSApplication.sharedApplication
          const item = $.NSStatusBar.systemStatusBar.statusItemWithLength(-1)
          item.button.title = args[0]
          function send(value) {
            $.NSFileHandle.fileHandleWithStandardOutput.writeData($(String(value)+'\n').dataUsingEncoding($.NSUTF8StringEncoding))
          }
          ObjC.registerSubclass({name:'FrameMenuActions',methods:{
            'chosen:': {types:['void',['id']],implementation:function(sender){send(sender.tag)}}
          }})
          const target = $.FrameMenuActions.alloc.init
          const menu = $.NSMenu.alloc.initWithTitle(args[0])
          args.slice(1).forEach((name, i) => {
            const command = $.NSMenuItem.alloc.initWithTitleActionKeyEquivalent(name,'chosen:','')
            command.target = target
            command.tag = i
            menu.addItem(command)
          })
          item.menu = menu
          send('ready')
          app.run
        }
        """;

    private Process? process;
    private volatile bool visible;
    public override bool IsVisible => !Disposed && visible;

    private protected override void Start()
    {
        var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var info = new ProcessStartInfo("/usr/bin/osascript")
        {
            UseShellExecute = false, RedirectStandardOutput = true,
            ArgumentList = { "-l", "JavaScript", "-e", Script, "--", label }
        };
        foreach (var item in Items) info.ArgumentList.Add(item.Label);
        var helper = Process.Start(info)!;
        process = helper;
        helper.OutputDataReceived += (_, e) =>
        {
            if (e.Data == "ready") { visible = true; ready.TrySetResult(); }
            else if (e.Data == null)
            {
                visible = false;
                ready.TrySetException(new PlatformNotSupportedException("Unable to create a macOS status item."));
            }
            else if (int.TryParse(e.Data, out var index)) Invoke(index);
        };
        helper.BeginOutputReadLine();
        ready.Task.WaitAsync(TimeSpan.FromSeconds(10)).GetAwaiter().GetResult();
    }

    private protected override bool Notify(string message) => RunUtility("/usr/bin/osascript",
        "-l", "JavaScript", "-e", """
        function run(args) {
          const app = Application.currentApplication()
          app.includeStandardAdditions = true
          app.displayNotification(args[1], {withTitle: args[0]})
        }
        """, "--", Title, message);

    private protected override void Stop()
    {
        if (process == null) return;
        try
        {
            if (!process.HasExited) process.Kill();
            process.WaitForExit(3000);
        }
        catch (InvalidOperationException) { }
        finally { process.Dispose(); }
    }
}
