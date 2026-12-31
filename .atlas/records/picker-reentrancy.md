---
{
  "schema": 1,
  "id": "picker-reentrancy",
  "kind": "failure",
  "scope": "Bridge commands",
  "title": "A picker can outlive the data and document that opened it",
  "evidence": "ee95bed and 206b8f8. docs/dialogs.md, docs/bridge.md and tests/Frame.Tests/DialogCommandTests.cs at 05ca105.",
  "origin": "history",
  "specialists": [
    "bridge",
    "desktop",
    "integration"
  ]
}
---

Use Bind and callDialog for native pickers on the dispatcher. Once the picker
opens, the user can take their time. Its nested event loop can navigate, close the
window or change data. Respect a null result and recheck the application revision
before writing.

Use BindAsync and invoke for worker commands that may finish out of order. A lost
reply or cancellation cannot tell the app whether an export already ran. Check
before repeating a side effect.
