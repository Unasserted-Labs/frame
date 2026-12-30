# FRAME

FRAME hosts local web applications in the operating system’s browser engine from .NET 10. Bring plain HTML, React, Vue or another frontend. Native menus, tray flyouts and status panels are optional. The desktop package uses Win32 with WebView2, GTK 3 with WebKitGTK, or AppKit with WKWebView. A background service can own the tray and start its first WebView on demand.

```csharp
using Frame;

var page = new Uri(Path.Combine(AppContext.BaseDirectory, "index.html"));
var app = FrameDesktop.Create("Reader");
return app.Run(ui => ui.Open("main", new("Reader", page, 1200, 800)));
```

Copy index.html to the output and enter Run from the process main thread. A foreground loop exits on last close. Use background mode for a persistent loop and Post to marshal work from other threads. Read the [document security model](docs/architecture.md) before exposing native commands.

## Start a new application

Install the .NET 10 SDK and [platform runtime](#build). To use the preview from NuGet.org, run these commands in your workspace.

```sh
dotnet new install UnassertedLabs.Frame.Templates@0.1.0-preview.1
dotnet new frame-html -n MyApp
dotnet run --project MyApp
```

This starter needs only local HTML and .NET. It gets the matching `frame.js` from NuGet at build time. For an existing project, [add the Desktop package](docs/distribution.md#add-frame-to-an-existing-project) directly.

For React, use `dotnet new frame-react -n MyApp` with Node.js 22 and npm, then run `npm run dev` inside MyApp for live frontend updates. Both starters support `dotnet run -- --devtools` in Debug. [Development and inspection](docs/distribution.md#edit-and-inspect-a-running-application) covers browser preview, F12 on Windows and Linux, and Safari on macOS. See [Release an application](docs/release.md) for installation and signing.

## Choose your starting point

| Application | Package | Working example |
|---|---|---|
| One window with local files | `UnassertedLabs.Frame.Desktop` | [Minimal](samples/Minimal) |
| A local editor with autosave and close protection | `UnassertedLabs.Frame.Desktop` | [Notes](samples/Notes) |
| A frontend served by your .NET host | Desktop plus `UnassertedLabs.Frame.AspNetCore` | [React](samples/React) |
| A background process with a native menu or flyout | `UnassertedLabs.Frame.Tray` | [Tray](samples/Tray) |
| A native status panel that opens a web workspace | `UnassertedLabs.Frame.Desktop` | [Compact](samples/Compact) |
| Interactive web controls over a native viewport (experimental) | `UnassertedLabs.Frame.Overlay` (source build) | [Overlay cube](samples/OverlayCube) |

For a standalone .NET 10 project, restore the preview from NuGet.org. Local source builds use [a different version](#development-feed). Use the following project items with the opening example. Include an `index.html` in the project directory. The package includes XML documentation for editor completion.

```xml
<ItemGroup>
  <PackageReference Include="UnassertedLabs.Frame.Desktop" Version="[0.1.0-preview.1]" />
  <None Update="index.html" CopyToOutputDirectory="PreserveNewest" />
</ItemGroup>
```

Bind commands in the window configuration callback. Load `FrameScript.Source` before the frontend entry point, then check `window.frameDesktop?.ready` or listen for `frame-ready`. The [package consumer](tests/PackageConsumer/Program.cs) shows a complete round trip. Give each window its own command list. FRAME does not require an HTTP server or a specific bundler.

Use [BindAsync and frameDesktop.invoke](docs/bridge.md) for typed requests, cancellation, deadlines and concurrent calls. Keep native dialogs on `Bind`. With [frameDesktop.callDialog](docs/dialogs.md), the user can take as long as needed to choose a file and the page can distinguish a null selection from a command error. Upgrade the host and [bridge script](docs/distribution.md#keep-the-bridge-in-sync) together.

Use [host diagnostics](docs/bridge.md#diagnosing-a-failed-command) to see which command failed and why. You can opt into [strict JSON validation](docs/bridge.md#opting-in-to-strict-request-validation) per contract or [generate TypeScript declarations](docs/bridge.md#generating-typescript-declarations) from the same C# bindings. Neither requires a particular frontend.

**Upgrading from dev.15 or earlier** — Deploy the host, renderers and `FrameScript.Source` together. Refresh cached bridge scripts. Replies and resume messages now carry a per-document channel. Multi-process apps can use [QuitStateChanged](docs/closing.md#multiple-renderer-processes) to pause edits while other renderers decide whether to quit.

**Upgrading an existing React app from dev.9** — Installing the template package updates future projects. For an existing project, replace the old `FrontendSource`, `BuildFrontend` and `IncludeFrontend` definitions with the [current build target](templates/content/React/FrameStarter.csproj), keep `InstallFrontend` and update [desktop.ts](samples/React/desktop.ts). This lets Vite process added, edited and deleted assets on each build and publish. Only dependency installation stays incremental.

## Protecting unsaved work

Subscribe to [Closing and Quitting](docs/closing.md) on the dispatcher. Set `request.Cancel` before returning to keep the document open. For Save As, [ChooseSaveFile](docs/dialogs.md) returns a path selected through the operating system. Your application decides what to write and how to handle a failed save.

When the loop ends, FRAME waits for cancelled `BindAsync` handlers before stopping the host. Register optional asynchronous cleanup with `ui.OnShutdown`. The shared `ShutdownTimeout` defaults to five seconds. [Graceful shutdown](docs/closing.md#graceful-asynchronous-shutdown) explains timeouts and service lifetime.

## Recovery and storage

A failed load, an unexpected renderer exit or a startup timeout raises `window.Failed` on the dispatcher. Subscribe during configuration. Choose an explicit retry policy. The example retries one transient server failure and closes the affected window on any other failure.

```csharp
ui.Open("reader", new WindowOptions("Reader", origin), window =>
{
    var retried = false;
    window.Failed += failure =>
    {
        if (!retried && failure.HttpStatusCode == 503)
        {
            retried = true;
            window.Retry();
            return;
        }
        Console.Error.WriteLine($"Reader failed ({failure.Kind}, HTTP {failure.HttpStatusCode})");
        window.Close();
    };
});
```

Retry rebuilds the original window with fresh document authority and keeps its .NET bindings. Retrying a dismissed view waits for Show or Focus. Its existing eviction deadline still applies. An unhandled failure closes just that window and makes a normal loop exit return 1. An unavailable native host can still throw at startup. `StartupTimeout` defaults to one minute for the first document. To detect a page that loads but never becomes usable, set [FrontendTimeout](docs/frontend.md) and call `window.MarkFrontendReady()` from a bound command. Both starters enable this check. It is off by default in FRAME.

For a renderer exit, inspect `failure.TerminationReason` when available. A provider can report a crash, a memory limit or an explicit termination. The value stays null when the engine provides no specific reason. Keep retry decisions in the app. See [recovery and interrupted work](docs/frontend.md).

**Upgrading from dev.8** — Web storage defaults to `WebStorage.Ephemeral` on all platforms. Set `Storage = WebStorage.Persistent` for a window that needs the browser profile across launches, including apps that previously relied on Windows defaults. Use a unique app identity and stable origin. An ephemeral loopback port changes the origin. Private windows may share data in one session. Keep durable account data in your backend.

## Build

Install the .NET 10 SDK and Python 3.10 or later. Build on the target OS and architecture. MSBuild invokes [eng/native.py](eng/native.py) for source builds. Applications using the packaged native host only need the runtime dependencies.

| Desktop | Source build | Runtime |
|---|---|---|
| Windows x64 | Visual Studio Desktop development with C++ and a recent Windows SDK. Restore downloads the pinned WebView2 SDK. | [Evergreen WebView2 Runtime](https://learn.microsoft.com/microsoft-edge/webview2/concepts/distribution) 122.0.2365.46 or later. See [installation and recovery](docs/release.md). |
| Linux x64 | C11 compiler, pkg-config, libgtk-3-dev, libwebkit2gtk-4.1-dev (WebKit 2.40+), libnotify-dev | GTK 3, WebKitGTK 4.1 and libnotify. Optional tray notifications use libnotify-bin. |
| macOS | Xcode command line tools with a recent SDK. Check the target .NET runtime’s OS requirements. | AppKit and WKWebView. Include the [native menu bar companion](docs/macos.md) when using the tray. |

```sh
dotnet test -c Release
dotnet run -c Release --project samples/Minimal
dotnet run -c Release --project samples/Notes
dotnet run -c Release --project samples/Compact
dotnet run -c Release --project samples/Multiple
dotnet run -c Release --project samples/Tray
```

An interactive desktop is required for window samples. On Linux, xvfb-run works for window tests. Tray tests need an XEmbed panel. The [React sample](samples/React) uses TypeScript, Tailwind and a loopback server. Run `npm --prefix samples/React ci`, `npm --prefix samples/React run build` and `dotnet run -c Release --project samples/React`.

## Windows and macOS tray flyouts

Use a native flyout for actions that should work before the first web page opens. The first menu item supplies the primary activation behavior. Right-click still shows the ordinary menu. On other desktops the existing primary action remains available.

```csharp
using var tray = FrameTray.Create("Reader", [
    new TrayMenuItem("Open library", OpenLibrary)
    {
        Flyout = () => new TrayFlyout("Reader", currentStatus,
            new TrayMenuItem("Open library", OpenLibrary),
            new TrayMenuItem("Sync", RequestSync))
    },
    new TrayMenuItem("Quit", RequestExit)
]);
```

Use a thread-safe snapshot for `currentStatus`. The provider and commands run on the tray thread. Queue slow work elsewhere and call `tray.RefreshFlyout()` when the snapshot changes. Only public status belongs on this surface. Escape, a second activation or clicking away closes it. See the [standalone example](samples/Tray/Program.cs) and publish it with `dotnet publish samples/Tray -c Release -r win-x64 -p:PublishAot=true` for a browser-free Native AOT executable.

To render HTML in a tray popup, set `OnFlyoutClick` instead and post the icon bounds to the FRAME dispatcher. The [React sample](samples/React) has a separate entry page for that popup. Run it with `--tray` on Windows or macOS. It uses the same local navigation and bridge rules as the full workspace, with an independent command list. There is no frontend runtime dependency in FRAME.

```csharp
new TrayMenuItem("Open library", OpenLibrary)
{
    OnFlyoutClick = icon => app.Post(() =>
        app.ToggleFlyout("quick", new WindowOptions("Reader", localTrayUri, 360, 260)
        {
            FlyoutAnchor = icon.Bounds
        }))
}
```

Use a background app loop so closing a popup can leave the tray running. Each web flyout incurs browser startup on first use. By default it is destroyed on dismissal. If you opt into retention, reuse the same options and evict retained views when the account changes.

## Push updates to a web view

Use [window.TryEmit and frameDesktop.on](docs/bridge.md#sending-events-from-net) for typed, one-way notifications. Bind a command or enable events explicitly with `WindowOptions.EnableEvents`. Each new document has its own channel. The application decides which state to publish and how to recover missed events.

## Keep the desktop responsive

- [Compact](samples/Compact) starts with a native label and button. Opening the workspace creates its first browser view. Dismiss the workspace and reopen it within five seconds to reuse the same document.
- Set WindowOptions.OnClose to Destroy (default), Hide, Suspend or Adaptive. Dismiss follows that policy. Close requests destruction regardless of policy. Closing can veto either action. Adaptive uses WindowOptions.Retention and cancels pending expiry on focus. Treat suspension as best effort. Keep sensitive views disposable.
- RunDesktopParallel overlaps service startup with the native loop. It calls the UI opener after the listener has started. The original RunDesktop retains its sequential behavior.
- A DesktopSession owner may call PrepareMain after acquisition and before service initialization. The child must wait for its private launch line. Set CompactLaunch for a distinct primary-click URL. SeparateCompactWindow opts into a separate role when compact and full views have different retained state.
- For [session-wide quit](docs/closing.md#multiple-renderer-processes), call DesktopSession.WatchOwner in each renderer. Tray Quit, Command-Q and renderer Exit consult every participant. Use RequestQuitAsync for custom owner commands and Dispose for forced teardown.
- Set DesktopSession.Flyout before starting to override the primary action on Windows and macOS. During slow initialization call StartTray, then Ready once the listener can accept authenticated requests. Open requests coalesce by role until Ready. Disposing a failed startup drops pending requests and stops any prepared renderer. Existing Start combines both steps.
- On Linux, the GTK host resolves WebKitGTK and JavaScriptCore when the first web document is requested. The runtime libraries stay loaded until process exit. A disposable renderer is the reliable memory boundary.
- TrayPlacement.NearPointer clamps to a Windows work area and returns null for centered fallback elsewhere. WindowOptions.Borderless is optional.

## Development feed

Run `python eng/pack.py` to build the five runtime libraries, optional TypeScript generator and template package in `artifacts/feed`. Local versions include the runtime identifier, for example `0.1.0-preview.1-win-x64`. The combined CI feed uses `0.1.0-preview.1` for Windows x64, Linux x64 and both Mac architectures. [Build and verify the packages](docs/distribution.md) explains how to publish an app for each target from one feed. Only an explicit release publishes the combined packages to NuGet.org. See [publishing FRAME](docs/distribution.md#publish-frame-to-nugetorg).

To validate clean applications, run `python eng/verify-package.py --templates` in a desktop session with Node 22. CI also tests real document recovery, platform flyouts, keyboard interaction, native window lifetime, [API compatibility](DESIGN.md), [paired performance](benchmarks) and the short [endurance suite](benchmarks/Endurance/README.md). Direct Frame.PhotinoX users must migrate to FrameDesktop.Create.

## License

FRAME is licensed under [Apache-2.0](LICENSE). The Windows host links the Microsoft WebView2 loader. Keep the [SDK license and notices](licenses) with redistributed binaries and include notices for any additional dependencies you ship.
