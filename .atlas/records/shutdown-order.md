---
{
  "schema": 1,
  "id": "shutdown-order",
  "kind": "experience",
  "scope": "Desktop lifetime",
  "title": "Drain command handlers before tearing down their services",
  "evidence": "9327a98, d4de411 and 6b34d42. docs/closing.md and tests/Frame.Tests/ShutdownTests.cs at 05ca105.",
  "origin": "test",
  "specialists": [
    "desktop",
    "bridge",
    "integration"
  ]
}
---

On ordinary window-driven exit, a cancelled bridge handler can still be using a
service. Allow handlers to finish, run OnShutdown callbacks in order, then stop
and dispose the host. The dispatcher is already closed during callbacks.

One time budget covers the drain and callbacks. If a later callback times out,
surface earlier failures as well. External host shutdown can start earlier, so
critical writes need their own recovery plan.
