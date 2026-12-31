---
{
  "schema": 1,
  "id": "configure-before-show",
  "kind": "failure",
  "scope": "Window setup",
  "title": "Preserve window requests made before the native view exists",
  "evidence": "PR #2 review discussion 5061270182. c644b51, src/Frame/FrameWindow.cs, src/Frame/Recovery.cs and tests/Frame.Tests/WindowSetupTests.cs.",
  "origin": "test",
  "specialists": [
    "desktop"
  ]
}
---

Moving native creation to Show left calls to Resize, SetZoom and FullScreen inside
Open’s configuration callback with no view to act on. Remember the final request
of each kind and apply it after attachment, including on replacement after
failure.

A synchronous Ready callback can issue a newer request. It must win. Stop applying
setup if the view closes, and discard configuration from a failed open before
reusing that ID.
