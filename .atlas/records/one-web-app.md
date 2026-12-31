---
{
  "schema": 1,
  "id": "one-web-app",
  "kind": "principle",
  "scope": "FRAME product",
  "title": "Keep one .NET web app usable in the browser and on the desktop",
  "evidence": "Owner explanation, 2026-12-30. Optional hosting in bd38028. README.md and docs/architecture.md at 05ca105.",
  "origin": "conversation",
  "specialists": [
    "desktop",
    "bridge",
    "distribution"
  ]
}
---

The original goal was to serve a C# application by URL from a Linux host and also
run that same app locally with a native desktop experience. Shipping Electron for
the second case felt too heavy. FRAME uses the installed WebView.

Keep the ordinary web path usable without window.frameDesktop. Add native
capabilities where available. Desktop can also load local HTML without starting a
server. Serving the app remotely does not give that site access to local commands.
