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
    "bridge",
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
