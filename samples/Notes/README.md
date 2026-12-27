# Notes

Run `dotnet run -c Release --project samples/Notes` from the repository root. This single-window editor uses plain JavaScript. It stores one UTF-8 draft under the current user's local application data directory in `FrameNotes/draft.txt`. Run one copy at a time.

- **Close while typing.** The host vetoes close even if it has yet to hear about the latest edit. The page freezes input, waits for queued saves, writes the final snapshot and checks it is still current. A failed save leaves the editor open. Each save replaces the draft from a temporary file in the same directory.
- **Read multilingual text.** The editor caps drafts at 24,000 UTF-16 code units. A [bridge reply](../../docs/bridge.md#typed-commands) can exceed 65,536 bytes after JSON escaping. Reads use pages of at most 8,192 units, leaving room for six bytes per unit plus the envelope and keeping surrogate pairs intact.
- **Recover after a renderer exit.** The host retries once. Cancelled workers may still occupy the available slots. The new page retries a busy read after 100, 200 and 400 milliseconds. Writes are never retried automatically on a bridge error. The page acknowledges [frontend readiness](../../docs/frontend.md) after restoring the draft and registering its close handler.

These are application choices. A forced exit or renderer crash can lose edits since the last completed save. Use a journal if your application needs stronger recovery guarantees.

Run `node tests/notes.mjs` to exercise late edits, write failures and busy reads. Add `-- --smoke` to the desktop command to read and save a multilingual draft in a disposable directory and verify the result.
