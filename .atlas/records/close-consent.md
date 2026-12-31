---
{
  "schema": 1,
  "id": "close-consent",
  "kind": "principle",
  "scope": "Window lifetime",
  "title": "Make close consent specific to the latest edit",
  "evidence": "Owner scope decision, 2026-12-26. 14c139e and d192202. docs/closing.md, samples/Notes and tests/Frame.Tests/ClosingTests.cs at 05ca105.",
  "origin": "conversation",
  "specialists": [
    "desktop"
  ]
}
---

FRAME offers a veto. The application knows what counts as unsaved work and owns
the confirmation UI. For asynchronous decisions, cancel the close synchronously,
save or confirm, then request close again. Recheck the latest revision, even after
a modal prompt or another window’s approval.

Call ui.InvalidateQuit() before applying an edit while Running. When entering
Prepared, pause edits or veto synchronously. Protect unsaved work at dismissal.
Retention expiry can reclaim a view without asking again. Keep recoverable
drafts outside the view in case of forced disposal or owner loss.
