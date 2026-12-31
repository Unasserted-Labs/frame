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
    "bridge",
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
