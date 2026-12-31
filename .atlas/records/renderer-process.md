---
{
  "schema": 1,
  "id": "renderer-process",
  "kind": "decision",
  "scope": "Desktop lifetime",
  "title": "Separate the resident owner from renderers when memory must return on close",
  "evidence": "17374cd, benchmarks/README.md, early Linux measurements. 34af220, DESIGN.md. GTK constraint in docs/architecture.md at 05ca105.",
  "origin": "history",
  "specialists": [
    "desktop"
  ]
}
---

In an early Linux run, the process tree used 54.7 MiB PSS before opening a window
and 71.9, 96.0 and 95.0 MiB after successive closes. This could include caching.
Three cycles cannot establish a leak.

DesktopSession can keep services and the tray alive while a renderer process exits
and releases its allocations. That costs another managed runtime while open and a
slower reopen. In-process hosting still fits simple apps. GTK tray and window
loops need separate processes.
