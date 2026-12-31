---
{
  "schema": 1,
  "id": "dev6-bridge",
  "kind": "requirement",
  "scope": "FRAME dev.6 bridge",
  "title": "Serialize desktop commands on the dev.6 PhotinoX bridge",
  "evidence": "At 227ab53 see Directory.Build.props, src/Frame.Desktop/Frame.Desktop.csproj, src/Frame.Desktop/Factory.cs, src/Frame/Frame.js and tests/PackageConsumer/Program.cs.",
  "origin": "history",
  "specialists": [
    "integration-dev6"
  ],
  "when": {
    "frame.version": [
      "0.1.0-dev.6"
    ]
  }
}
---

In 0.1.0-dev.6, FrameDesktop.Create uses PhotinoX for ordinary builds.
Each document has one pending window.frameDesktop.call slot. Wait for
frame-ready if needed, then serialize calls. For example, if the application
binds a mounted command, await it before sending the next command.
An overlapping call resolves to null without ever reaching the host.

A timeout or a page change can also produce null after a command was sent.
Check the effect before retrying. Recheck this constraint when upgrading
because later bridges can support multiple requests.
