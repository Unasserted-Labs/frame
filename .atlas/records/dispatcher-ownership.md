---
{
  "schema": 1,
  "id": "dispatcher-ownership",
  "kind": "requirement",
  "scope": "Desktop threading",
  "title": "Keep the original UI thread and handle rejected posts",
  "evidence": "9371149 and ed7c0a2. docs/architecture.md and tests/Frame.Tests/NativeDispatcherTests.cs at 05ca105.",
  "origin": "history",
  "specialists": [
    "desktop",
    "bridge"
  ]
}
---

Awaiting server startup in Main can resume on the wrong thread for GTK and AppKit.
Enter Run on the original process thread and marshal later work with Post.

An accepted post runs on a later turn, preserving order even when a picker starts
a nested loop. A false result leaves the caller responsible for the action. FRAME
retries its own pending callbacks. It will never replay a rejected application
post. Avoid synchronous waits between callbacks and their dispatcher.
