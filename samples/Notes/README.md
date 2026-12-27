# Notes

Run `dotnet run -c Release --project samples/Notes` from the repository root. This single-window editor uses plain JavaScript. It stores one UTF-8 draft under the current user's local application data directory in `FrameNotes/draft.txt`. Run one copy at a time.

## Review an interrupted save

Run `dotnet run -c Release --project samples/Notes -- --interrupted` to open a sample draft with unsaved edits. This demo starts with a simulated interruption in a disposable directory. It leaves your real draft alone.

The editor opens read-only. Try closing the window. Notes asks for a decision and leaves the file untouched.

- **Resume editing** enables input. The next edit schedules a save. Closing also saves the current text.
- **Discard edits and close** exits without replacing the saved draft.

The .NET host keeps one snapshot in memory after a save starts under the file lock. It clears the snapshot once it replaces the draft from a temporary file in the same directory. If writing fails or is cancelled before replacement, a fresh page can read the snapshot. A forced app exit loses that memory. A renderer crash can lose keystrokes that have yet to reach the save handler. Use a journal if your application needs stronger guarantees.

## What to check

- **Close while typing.** The host vetoes close even if it has yet to hear about the latest edit. The page freezes input, waits for queued saves, writes the final snapshot and checks it is still current. A failed save leaves the editor open.
- **Read multilingual text.** The editor caps drafts at 24,000 UTF-16 code units. A [bridge reply](../../docs/bridge.md#typed-commands) can exceed 65,536 bytes after JSON escaping. Reads use pages of at most 8,192 units, leaving room for six bytes per unit plus the envelope and keeping surrogate pairs intact.
- **Recover after a renderer exit.** Notes retries the window once. Cancelled workers may still occupy the available slots. The new page retries a busy read after 100, 200 and 400 milliseconds. Writes are never retried automatically on a bridge error. The page acknowledges [frontend readiness](../../docs/frontend.md) after restoring the draft and registering its close handler.

Run `node tests/notes.mjs` to exercise interrupted saves, late edits, write failures and busy reads. Add `-- --smoke` to the ordinary desktop command to read and save a multilingual draft in a disposable directory and verify the result.
