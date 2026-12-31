---
{
  "schema": 1,
  "id": "optional-contracts",
  "kind": "decision",
  "scope": "Bridge commands",
  "title": "Derive optional TypeScript declarations from the actual JSON contract",
  "evidence": "Owner preference, 2026-12-27. 4d246f0 and 206b8f8. docs/typescript.md and tests/Frame.Tests/TypeScriptNumberTests.cs at 05ca105.",
  "origin": "conversation",
  "specialists": [
    "bridge"
  ]
}
---

Keep plain JavaScript usable without a generator. When a project wants
declarations, derive them from the C# binding metadata and serializer options.
Accepted input can differ from serialized output.

A TypeScript number can silently round a large integer ID. Use strings end to end
for opaque IDs or enforce a safe range. Generated types and diagnostics help
developers spot mistakes. The host still validates input and business rules.
