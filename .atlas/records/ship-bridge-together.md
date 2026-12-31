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
    "distribution",
    "bridge",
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
