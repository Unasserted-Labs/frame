# FRAME for .NET 10

FRAME hosts your local frontend in WebView2 on Windows, WebKitGTK on Linux or WKWebView on macOS. Use plain HTML, React or another frontend. Native tray controls can run without a browser window.

Install both starters from NuGet and launch a local HTML app.

```sh
dotnet new install UnassertedLabs.Frame.Templates@0.1.0-preview.1
dotnet new frame-html -n MyApp
dotnet run --project MyApp
```

Choose `frame-react` for a React starter with Vite. It needs Node.js 22 and npm.

For an existing application, add `UnassertedLabs.Frame.Desktop`. It brings in the core, native provider and tray libraries. ASP.NET Core hosting and TypeScript declaration generation are optional.

[Platform requirements](https://github.com/Unasserted-Labs/frame#build) · [Getting started](https://github.com/Unasserted-Labs/frame/blob/main/docs/distribution.md) · [Bridge](https://github.com/Unasserted-Labs/frame/blob/main/docs/bridge.md) · [Examples](https://github.com/Unasserted-Labs/frame/tree/main/samples)
