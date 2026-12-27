# JSON numbers in generated TypeScript

The [optional declaration generator](bridge.md#generating-typescript-declarations) describes what .NET reads from an `invoke` request and what it writes to a reply or event. The same C# property can have different TypeScript types in each direction.

| Effective `JsonNumberHandling` | Request | Reply or event |
| --- | --- | --- |
| `Strict` | `number` | `number` |
| `AllowReadingFromString` | `string \| number` | `number` |
| `WriteAsString` | `number` | `string` |
| Both string flags | `string \| number` | `string` |

A property setting takes precedence over a containing type setting and the serializer options. This includes an explicit `Strict`. For a numeric array or dictionary, the setting applies to the elements or values. Nullable values also allow `null`, except at the root of a request. The serializer still checks the format and range of numeric strings.

For example, with `[property: JsonNumberHandling(JsonNumberHandling.WriteAsString)] long Id`, a request can send `42` and the reply contains `"42"`. Passing that reply back as a request fails. If the contract should accept the quoted value too, combine `WriteAsString` and `AllowReadingFromString` in the host's JSON metadata and regenerate the declarations.

## Keeping IDs exact

JavaScript can represent every integer from −9,007,199,254,740,991 through 9,007,199,254,740,991 exactly. Beyond that range, parsing the JSON number `9007199254740993` can yield `9007199254740992`. Converting the rounded result to a string cannot recover the lost digit.

Use a string in both directions for opaque IDs. For example, bind a command named `lookup` with this request type.

```csharp
using System.Text.Json.Serialization;

record Lookup([property: JsonPropertyName("id")] string Id);
```

```ts
async function lookup() {
  const api = window.frameDesktop;
  if (api?.ready) await api.invoke("lookup", { id: "9007199254740993" });
}
```

Validate or parse the ID in .NET. Keep it as text on the page. If the page performs arithmetic with `BigInt`, convert the result to a decimal string before sending it through JSON. For exact decimal amounts, agree on a string format or use minor units within the safe integer range.

When `long`, `ulong`, `Int128` or `UInt128` can cross the bridge as a JSON number, a JSDoc precision warning on the generated declaration identifies the direction and schema path, such as `request #/properties/id`. It leaves the TypeScript type and runtime behavior unchanged. An existing numeric contract can keep using `number` if the application enforces a safe range.
