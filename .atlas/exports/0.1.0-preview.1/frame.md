---
{
  "schema": 1,
  "pin": {
    "alias": "frame",
    "revision": "db541671b9e5e570156b296756ecd10106f3503d",
    "specialistId": "integration",
    "digest": "3396a6f9b9b2f7ad424b3cc6c64702a8a1951dda29b99784780785e744b0a79c",
    "source": "https://github.com/Unasserted-Labs/frame",
    "target": "0.1.0-preview.1"
  },
  "specialists": [
    {
      "id": "integration",
      "name": "FRAME application integration",
      "description": "Integrate the desktop host, browser bridge and tray into an application.",
      "aliases": [],
      "paths": [
        "docs/bridge.md",
        "docs/frontend.md",
        "docs/closing.md",
        "docs/distribution.md"
      ],
      "source": "https://github.com/Unasserted-Labs/frame",
      "compatibleWith": [
        "0.1.0-preview.1"
      ]
    }
  ],
  "lengths": {
    "document-authority": 858,
    "document-channels": 832,
    "picker-reentrancy": 823,
    "ship-bridge-together": 954,
    "shutdown-order": 794,
    "tray-and-workspace": 814,
    "usable-frontend": 810
  }
}
---
---
{
  "schema": 1,
  "id": "document-authority",
  "kind": "requirement",
  "scope": "Native bridge",
  "title": "Grant commands only to a trusted local document",
  "evidence": "e0f26dc, 8fc8639 and d40dda4. docs/architecture.md and tests/Frame.Tests/DocumentTests.cs at 05ca105.",
  "origin": "history",
  "specialists": [
    "integration"
  ]
}
---

Bind a narrow command list per window. Restrict navigation to the entry file or an
owned literal loopback endpoint with exact port and approved paths. Keep remote
and user-supplied pages outside that boundary. A denied redirect cannot authorize
an external browser handoff.

Linux can report the top URL for a child frame’s message. Block frames with a
restrictive content security policy as well as checking the per-load challenge.
Any compromised top-level script can exercise every exposed command.
---
{
  "schema": 1,
  "id": "document-channels",
  "kind": "failure",
  "scope": "Native bridge",
  "title": "A request ID only identifies a call inside one document",
  "evidence": "a8258b7, a0f87e4 and b944526. docs/bridge.md, docs/architecture.md and tests/Frame.Tests/DocumentLifetimeTests.cs at 05ca105.",
  "origin": "test",
  "specialists": [
    "integration"
  ]
}
---

After reload the new page can issue request 1 while the old reply to request 1 is
still queued. Check the document channel before matching a reply or delivering an
event.

An approved provisional navigation pauses delivery and cancels outstanding work.
If that load is interrupted and the old document survives, resume its channel,
challenge and replay counter. A fragment change also keeps the document. Rotate
credentials when a replacement commits.
---
{
  "schema": 1,
  "id": "picker-reentrancy",
  "kind": "failure",
  "scope": "Bridge commands",
  "title": "A picker can outlive the data and document that opened it",
  "evidence": "ee95bed and 206b8f8. docs/dialogs.md, docs/bridge.md and tests/Frame.Tests/DialogCommandTests.cs at 05ca105.",
  "origin": "history",
  "specialists": [
    "integration"
  ]
}
---

Use Bind and callDialog for native pickers on the dispatcher. Once the picker
opens, the user can take their time. Its nested event loop can navigate, close the
window or change data. Respect a null result and recheck the application revision
before writing.

Use BindAsync and invoke for worker commands that may finish out of order. A lost
reply or cancellation cannot tell the app whether an export already ran. Check
before repeating a side effect.
---
{
  "schema": 1,
  "id": "ship-bridge-together",
  "kind": "procedure",
  "scope": "Distribution",
  "title": "Ship the host, renderers and browser bridge together",
  "evidence": "a8258b7 and 12e084d. README.md and docs/distribution.md at 05ca105, the 0.1.0-preview.1 release.",
  "origin": "history",
  "specialists": [
    "integration"
  ]
}
---

A stale frame.js can lose replies when the host uses a newer per-document channel.
Keep FRAME package versions aligned. At 05ca105 the NuGet packages use
0.1.0-preview.1 across Windows x64, Linux x64 and macOS x64 and arm64.

For plain HTML let FrameCopyBridge supply the script. ASP.NET Core can serve MapFrameScript. Other hosts can serve
FrameScript.Source. Retire stale copied scripts and invalidate deployed caches.

Installing newer templates only changes future projects. Check an existing app’s
build and publish outputs from a clean restore, including its native files and
frontend assets.
---
{
  "schema": 1,
  "id": "shutdown-order",
  "kind": "experience",
  "scope": "Desktop lifetime",
  "title": "Drain command handlers before tearing down their services",
  "evidence": "9327a98, d4de411 and 6b34d42. docs/closing.md and tests/Frame.Tests/ShutdownTests.cs at 05ca105.",
  "origin": "test",
  "specialists": [
    "integration"
  ]
}
---

On ordinary window-driven exit, a cancelled bridge handler can still be using a
service. Allow handlers to finish, run OnShutdown callbacks in order, then stop
and dispose the host. The dispatcher is already closed during callbacks.

One time budget covers the drain and callbacks. If a later callback times out,
surface earlier failures as well. External host shutdown can start earlier, so
critical writes need their own recovery plan.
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
---
{
  "schema": 1,
  "id": "usable-frontend",
  "kind": "experience",
  "scope": "Startup and recovery",
  "title": "A successful page load can still leave a blank workspace",
  "evidence": "206b8f8 and c644b51. docs/frontend.md and tests/Frame.Tests/FrontendTimeoutTests.cs at 05ca105.",
  "origin": "test",
  "specialists": [
    "integration"
  ]
}
---

Ready tells the host that a document loaded. The bridge can also be ready while
the entry script is missing or broken. When the app needs a usable screen, enable
FrontendTimeout and call MarkFrontendReady through a command from the current page
after mounting.

Retry creates a new view from the original options. Recover drafts outside
JavaScript. If the launch URL needs fresh credentials, create a fresh window
instead of retrying the expired URL.
