---
{
  "schema": 1,
  "id": "matched-measurements",
  "kind": "measurement",
  "scope": "Desktop benchmarks",
  "title": "Compare the same user action and count the whole process tree",
  "evidence": "17374cd, 227ab53 and 0f957fb. benchmarks/README.md and benchmarks/Endurance/README.md at 05ca105.",
  "origin": "history",
  "specialists": [
    "distribution",
    "desktop",
    "integration-dev6"
  ]
}
---

Pair builds on the same idle machine with matching publish flags and the same
interaction. A compact tray popup and a full workspace reopen answer different
questions. Separate initial launch, first usable interaction, reopen and settled
idle memory. Include browser helpers.

Report whether package sizes include .NET and the browser engine. For endurance,
check sustained activity in every view. Stable memory after a page silently stops
working is poor evidence of efficiency.
