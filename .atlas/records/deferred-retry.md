---
{
  "schema": 1,
  "id": "deferred-retry",
  "kind": "failure",
  "scope": "Window lifetime",
  "title": "Keep the old expiry until a dismissed view reattaches successfully",
  "evidence": "61f5bd0 and a8258b7, src/Frame/Recovery.cs. tests/Frame.Tests/WindowRecoveryTests.cs, FailedAttachmentPreservesDismissalAndPendingRetry and QueuedExpirySurvivesFailedAttachmentOnly.",
  "origin": "test",
  "specialists": [
    "desktop"
  ]
}
---

A failed renderer can receive Retry while dismissed. Defer replacement until Show
or Focus so recovery cannot bring back a window the user put away.

If attachment fails, restore the dismissal and pending retry and let an already
queued expiry run. Cancelling expiry too early strands a hidden window. If
attachment succeeds, invalidate the old expiry so it cannot destroy the
replacement.
