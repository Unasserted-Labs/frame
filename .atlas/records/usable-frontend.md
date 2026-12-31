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
    "desktop",
    "bridge",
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
