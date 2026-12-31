---
{
  "schema": 1,
  "id": "windows-profile",
  "kind": "fact",
  "scope": "Web storage",
  "title": "Early Windows apps could rely on a persistent browser profile by default",
  "evidence": "Native Windows provider in 9b41917, native/windows.cpp before ee95bed. README.md at 05ca105, upgrading from dev.8.",
  "origin": "history",
  "specialists": [
    "desktop",
    "bridge"
  ],
  "key": "windows-storage-default",
  "choice": "Persistent"
}
---

Before dev.9, a Windows app could inherit profile persistence without requesting
it. This explains older applications that expected browser data to survive restart
even though the window options contained no storage choice. See ephemeral-storage
for the changed default.
