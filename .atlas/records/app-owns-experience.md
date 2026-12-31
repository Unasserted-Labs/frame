---
{
  "schema": 1,
  "id": "app-owns-experience",
  "kind": "decision",
  "scope": "FRAME product",
  "title": "Keep React styling and engine-specific overlay choices in the app",
  "evidence": "Owner scope decisions, 2026-12-26 and 2026-12-30. README.md, samples/Minimal and samples/React at 05ca105. Separate overlay experiment in e54bd90 on feature/frame-overlay.",
  "origin": "conversation",
  "specialists": [
    "desktop",
    "bridge",
    "distribution"
  ]
}
---

React is the founder’s preference for building an interface. A styled React kit
belongs outside FRAME. Plain HTML and other frontends should have the same access
to hosting, placement, native pickers and commands. Apps choose styling, business
rules, persistence and when to ask for confirmation.

The same test applies to experiments. The owner wanted an optional overlay
independent of the consuming engine. The feature/frame-overlay branch explores
that idea. Neither main at 05ca105 nor the 0.1.0-preview.1 packages include it.
