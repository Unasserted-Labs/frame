# FRAME

A .NET 10 application loop, native windows and optional background tray for local web interfaces. The first provider uses the system WebView through PhotinoX 5.7.0. You can run a local file with no server, bring an existing Generic Host or use Kestrel on loopback.

## Run a sample

Install .NET 10 SDK. Windows x64 needs the [Evergreen WebView2 Runtime](https://learn.microsoft.com/microsoft-edge/webview2/concepts/distribution). On Ubuntu install `libwebkit2gtk-4.1-0 libgtk-3-0t64 libnotify4` and use a graphical session. For tray notifications add `libnotify-bin`. macOS needs WKWebView, an interactive desktop and osascript for the optional status menu. macOS GUI support is provisional.

```sh
dotnet test -c Release
dotnet run -c Release --project samples/Minimal
dotnet run -c Release --project samples/Multiple
dotnet run -c Release --project samples/Tray
```

[React](samples/React) adds a folder picker with TypeScript, Tailwind and a loopback server. [Background](samples/Background) accepts open, close and exit on stdin so the [benchmark harness](benchmarks) can drive repeated window lifetimes.

```csharp
using Frame;

var page = new Uri(Path.Combine(AppContext.BaseDirectory, "index.html"));
var app = FrameDesktop.Create("Reader");
return app.Run(ui => ui.Open("main", new("Reader", page, 1200, 800)));
```

Copy index.html to the output. Call Run on the process main thread. The last window closes the foreground application. Pass background: true to keep the dispatcher running and use Post to request work or exit. The default provider checks the native dependency and WebView2 availability. FRAME does not silently install a browser. A Linux loader error can also mean a missing system dependency, check the native .so with ldd.

## Development feed

Run `python eng/pack.py` at the pinned source revision. This creates five local NuGet packages in artifacts/feed at version `0.1.0-dev.6`. Add that directory as a package source for the project. Use the [standalone test project](tests/PackageConsumer) for exact package references. Reference only `UnassertedLabs.Frame.Desktop` for the desktop runtime. Add `UnassertedLabs.Frame.AspNetCore` for Kestrel helpers. [Runtime design and compatibility](DESIGN.md) explains how to change the default backend.

Run `python eng/verify-package.py` from a desktop session to check the local feed using a temporary clean project and empty NuGet cache. On a headless Linux runner use xvfb-run -a. No publishing or global source registration is required. This review build has no adopted project license. PhotinoX and PhotinoX.Native are Apache-2.0 dependencies by ivanvoyager and TryPhotino, distributed via NuGet. Respect their license and that of the bundled WebView2 loader when redistributing applications.

Read the [architecture and security model](docs/architecture.md), [upstream audit](docs/baseline.md) and [measurements](benchmarks/README.md) before exposing any native command.

## Evaluate a change

Read the [lifetime and document model](docs/architecture.md), [provider audit](docs/baseline.md) and [reproduction guide](benchmarks/README.md). The [ATLAS migration](https://github.com/Unasserted-Labs/atlas/pull/35) exercises one in-process server with a foreground window. The [DISPATCH migration](https://github.com/Unasserted-Labs/dispatch/pull/9) exercises tray ownership with short-lived window processes. Neither app is a build dependency of FRAME.

For the TypeScript example run `npm --prefix samples/React ci`, `npm --prefix samples/React run build` and `dotnet run -c Release --project samples/React`. The CI workflow also builds a separate program against the four packages on Windows and Linux. Its Linux job uploads the development feed and raw benchmark data. No stable packages have been published.

### Compact tray launch
Set DesktopSession.CompactLaunch before Start to supply a private launch URL for a primary tray click on Windows or Linux. The menu and normal startup retain the main URL. Both share the main renderer slot. TrayPlacement.NearPointer offers work-area clamping on Windows and returns null for centered fallback elsewhere. WindowOptions.Borderless is optional. A positioned PhotinoX window centers when resized.
