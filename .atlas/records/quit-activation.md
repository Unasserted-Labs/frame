---
{
  "schema": 1,
  "id": "quit-activation",
  "kind": "failure",
  "scope": "Desktop sessions",
  "title": "Preserve a pending open when a renderer exits during a quit vote",
  "evidence": "b7a56bd and 035fa66. tests/Frame.Tests/SessionQuitTests.cs, ExitedRendererDoesNotLoseActivationDuringAnInvalidatedVote and ClosingAfterDeliveredFocusDoesNotReopen.",
  "origin": "test",
  "specialists": [
    "desktop"
  ]
}
---

A renderer can exit as the owner collects quit votes and a new activation arrives.
If the vote becomes invalid, preserve the undelivered request so the next renderer
can open. Track what the old renderer actually acknowledged. Replaying an already
delivered focus would reopen a window the user just closed.
