---
{
  "schema": 1,
  "id": "tray-and-workspace",
  "kind": "principle",
  "scope": "Tray interaction",
  "title": "A tray app should be useful with the workspace closed",
  "evidence": "Owner description, 2026-12-30. a7ea29c and ee95bed. README.md, samples/React and tests/Frame.Tests/WebFlyouts.cs at 05ca105.",
  "origin": "conversation",
  "specialists": [
    "desktop",
    "integration"
  ]
}
---

The experience that motivated background mode was closing the main window, then
clicking the system tray icon to use a small web interface anchored to it. Give
that flyout its own command list. A public status and a few actions can use a
native flyout on Windows or macOS and avoid launching a browser at all.

Keep an ordinary menu fallback. Tray support varies by desktop. A foreground app
can simply exit on last close.
