---
{
  "schema": 1,
  "id": "retention-policy",
  "kind": "decision",
  "scope": "Window lifetime",
  "title": "Make a warm reopen an explicit tradeoff",
  "evidence": "4ad51e2 and 61f5bd0. README.md, src/Frame/WindowOptions.cs and tests/Frame.Tests/Retention.cs at 05ca105.",
  "origin": "history",
  "specialists": [
    "desktop"
  ]
}
---

A hidden WebView can still hold memory and execute scripts. Keep Destroy as the
default, especially for sensitive content. Adaptive can speed up frequent reopens
by briefly retaining the same document. Suspension is best effort.

Dismiss follows the configured policy. Close requests destruction even with
retention enabled. Either can be vetoed. Reusing a live ID can bring back the same
document, so evict retained views on account changes before showing another user’s
data.
