---
{
  "schema": 1,
  "pin": {
    "alias": "frame",
    "revision": "db541671b9e5e570156b296756ecd10106f3503d",
    "specialistId": "integration-dev6",
    "digest": "27b6e5787ccf51cc6766ab0f439617d388a96579540beec192fa7d7b5a92c56e",
    "source": "https://github.com/Unasserted-Labs/frame",
    "target": "0.1.0-dev.6"
  },
  "specialists": [
    {
      "id": "integration-dev6",
      "name": "FRAME application integration for dev.6",
      "description": "Coordinate browser commands and compare tray and workspace performance in applications using FRAME dev.6.",
      "aliases": [],
      "paths": [
        "src/Frame/Frame.js",
        "src/Frame.Desktop/Factory.cs",
        "benchmarks/README.md"
      ],
      "source": "https://github.com/Unasserted-Labs/frame",
      "compatibleWith": [
        "0.1.0-dev.6"
      ]
    }
  ],
  "lengths": {
    "dev6-bridge": 1052,
    "matched-measurements": 858
  }
}
---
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
---
{
  "schema": 1,
  "id": "matched-measurements",
  "kind": "measurement",
  "scope": "Desktop benchmarks",
  "title": "Compare the same user action and count the whole process tree",
  "evidence": "17374cd, 227ab53 and 0f957fb. benchmarks/README.md and benchmarks/Endurance/README.md at 05ca105.",
  "origin": "history",
  "specialists": [
    "integration-dev6"
  ]
}
---

Pair builds on the same idle machine with matching publish flags and the same
interaction. A compact tray popup and a full workspace reopen answer different
questions. Separate initial launch, first usable interaction, reopen and settled
idle memory. Include browser helpers.

Report whether package sizes include .NET and the browser engine. For endurance,
check sustained activity in every view. Stable memory after a page silently stops
working is poor evidence of efficiency.
