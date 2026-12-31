---
{
  "schema": 1,
  "id": "photinox-adapter",
  "kind": "decision",
  "scope": "Desktop composition",
  "title": "The first desktop host isolated PhotinoX behind a factory",
  "evidence": "Owner direction, 2026-12-22. PR #1, 11ebe61 and 34af220. See docs/baseline.md and src/Frame.Desktop/Factory.cs at 0ac5e33.",
  "origin": "conversation",
  "specialists": [
    "desktop",
    "distribution"
  ],
  "key": "webview-provider",
  "choice": "PhotinoX adapter"
}
---

The first implementation let apps start using OS WebViews while FRAME developed
its own host. It pinned the managed and native PhotinoX packages together because
the upstream dependency permitted later native versions. FrameDesktop.Create kept
that dependency out of ordinary application code, making replacement practical. See
native-webviews for the replacement.
