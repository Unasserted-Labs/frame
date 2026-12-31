---
{
  "schema": 1,
  "id": "native-webviews",
  "kind": "correction",
  "scope": "Desktop composition",
  "title": "FRAME now owns the native bindings behind FrameDesktop.Create",
  "evidence": "PR #2, 9b41917 changed src/Frame.Desktop/Factory.cs. DESIGN.md, README.md and tests/Frame.Tests/Isolation.cs at 05ca105.",
  "origin": "history",
  "specialists": [
    "desktop",
    "distribution"
  ],
  "key": "webview-provider",
  "choice": "FRAME native backends",
  "supersedes": "photinox-adapter"
}
---

FRAME replaced PhotinoX with Win32 and WebView2, GTK 3 and WebKitGTK, and AppKit
and WKWebView. The OS still supplies the browser. Keep provider details and
packaging behind FrameDesktop.Create so apps can share the same lifecycle and
document rules.

Apps already using the factory could keep that entry point. Direct Frame.PhotinoX
consumers must migrate. Tray handling, process supervision and ASP.NET Core
hosting are separate concerns.
