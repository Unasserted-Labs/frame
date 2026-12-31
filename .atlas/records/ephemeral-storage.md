---
{
  "schema": 1,
  "id": "ephemeral-storage",
  "kind": "correction",
  "scope": "Web storage",
  "title": "All platforms default to ephemeral web storage",
  "evidence": "ee95bed, native/windows.cpp and src/Frame/WindowOptions.cs. README.md and docs/architecture.md at 05ca105.",
  "origin": "history",
  "specialists": [
    "desktop",
    "bridge"
  ],
  "key": "windows-storage-default",
  "choice": "Ephemeral",
  "supersedes": "windows-profile"
}
---

For cross-launch browser state, explicitly choose WebStorage.Persistent with a
distinct app identity and a stable origin. A changing loopback port changes that
origin. Retaining a window only helps while its document survives.

Ephemeral profiles can write engine files to disk and share state within a
session. Keep durable account data and user isolation in the application backend.
