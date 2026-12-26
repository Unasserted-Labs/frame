# FRAME

FRAME hosts local web applications and native status panels from .NET 10. The desktop package uses Win32 with WebView2, GTK 3 with WebKitGTK, or AppKit with WKWebView. A background service can own the tray and start its first WebView on demand.

```csharp
using Frame;

var page = new Uri(Path.Combine(AppContext.BaseDirectory, "index.html"));
var app = FrameDesktop.Create("Reader");
return app.Run(ui => ui.Open("main", new("Reader", page, 1200, 800)));
```

Copy index.html to the output and enter Run from the process main thread. A foreground loop exits on last close. Use background mode for a persistent loop and Post to marshal work from other threads. Read the [document security model](docs/architecture.md) before exposing native commands.

## Build

Install the .NET 10 SDK and Python 3.10 or later. Build on the target OS and architecture. MSBuild invokes [eng/native.py](eng/native.py) for source builds. Applications using the packaged native host only need the runtime dependencies.

| Desktop | Source build | Runtime |
|---|---|---|
| Windows x64 | Visual Studio Desktop development with C++ and a recent Windows SDK. Restore downloads the pinned WebView2 SDK. | [Evergreen WebView2 Runtime](https://learn.microsoft.com/microsoft-edge/webview2/concepts/distribution) |
| Linux x64 | C11 compiler, pkg-config, libgtk-3-dev, libwebkit2gtk-4.1-dev (WebKit 2.40+), libnotify-dev | GTK 3, WebKitGTK 4.1 and libnotify. Optional tray notifications use libnotify-bin. |
| macOS | Xcode command line tools with a recent SDK. Target macOS 12+. | AppKit and WKWebView. The optional tray uses osascript. |

```sh
dotnet test -c Release
dotnet run -c Release --project samples/Minimal
dotnet run -c Release --project samples/Compact
dotnet run -c Release --project samples/Multiple
dotnet run -c Release --project samples/Tray
```

An interactive desktop is required for window samples. On Linux, xvfb-run works for window tests. Tray tests need an XEmbed panel. The [React sample](samples/React) uses TypeScript, Tailwind and a loopback server. Run `npm --prefix samples/React ci`, `npm --prefix samples/React run build` and `dotnet run -c Release --project samples/React`.

## Keep the desktop responsive

- [Compact](samples/Compact) starts with a native label and button. Opening the workspace creates its first browser view. Dismiss the workspace and reopen it within five seconds to reuse the same document.
- Set WindowOptions.OnClose to Destroy (default), Hide, Suspend or Adaptive. Dismiss follows that policy. Close always destroys. Adaptive uses WindowOptions.Retention and cancels pending expiry on focus. Treat suspension as best effort. Keep sensitive views disposable.
- RunDesktopParallel overlaps service startup with the native loop. It calls the UI opener after the listener has started. The original RunDesktop retains its sequential behavior.
- A DesktopSession owner may call PrepareMain after acquisition and before service initialization. The child must wait for its private launch line. Set CompactLaunch for a distinct primary-click URL. SeparateCompactWindow opts into a separate role when compact and full views have different retained state.
- TrayPlacement.NearPointer clamps to a Windows work area and returns null for centered fallback elsewhere. WindowOptions.Borderless is optional.

## Development feed

Run `python eng/pack.py` to build the five local packages at version `0.1.0-dev.7` in artifacts/feed. Each build includes its own platform binary. Keep development feeds and NuGet caches separate across RIDs. Add the matching local directory as a package source, reference UnassertedLabs.Frame.Desktop, and optionally add UnassertedLabs.Frame.AspNetCore. Use [PackageConsumer](tests/PackageConsumer) for exact references. Consumers on dev.6 must update their feed revision and package pins and rebuild. Direct Frame.PhotinoX users must switch to FrameDesktop.Create.

Run `python eng/verify-package.py` in a desktop session to publish a clean consumer with an empty package cache. It checks restore graphs and single-file bundle inputs and validates a real document round trip in both publish modes. CI also checks the [bridge](tests/bridge.mjs), [navigation policy](tests/native/Policy), Linux Native AOT sample, [provider comparisons](benchmarks) and [public package APIs](DESIGN.md). No public packages are published by this workflow.

This review build has no adopted project license. The Windows build links Microsoft's static WebView2 loader. Review the applicable SDK and platform licenses before redistribution.
