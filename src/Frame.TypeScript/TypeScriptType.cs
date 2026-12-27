using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Schema;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;

namespace Frame.TypeScript;

internal static class TypeScriptType
{
    /// <summary>
    /// Infer JSON names, required fields and nullability from the serializer's contract.
    /// Only the bridge's top-level request must be non-null.
    /// </summary>
    internal static string Format(JsonTypeInfo type, bool input, Action<string>? wideInteger = null)
    {
        var contracts = new Dictionary<JsonNode, (JsonTypeInfo Type, JsonPropertyInfo? Property)>();
        var schema = type.GetJsonSchemaAsNode(new JsonSchemaExporterOptions
        {
            TransformSchemaNode = (context, node) =>
            {
                contracts[node] = (context.TypeInfo, context.PropertyInfo);
                return node;
            }
        });

        var active = new HashSet<JsonObject>();
        var result = Visit(schema, "#");
        return input && result == "unknown" ? "NonNullable<unknown>" : result;

        string Visit(JsonNode? node, string path, JsonNumberHandling? parentHandling = null)
        {
            // A shared definition can live under an omitted, one-way property. Render
            // it at the use site so warnings point to the field that actually crosses.
            if (node is JsonObject source && source["$ref"] is { } reference)
            {
                node = schema;
                foreach (var part in reference.GetValue<string>().Split('/').Skip(1))
                    node = (node as JsonObject)?[part.Replace("~1", "/").Replace("~0", "~")];
            }
            if (node is not JsonObject obj || !active.Add(obj)) return "unknown";
            var result = Render(obj, path, parentHandling);
            active.Remove(obj);
            return result;
        }

        string Render(JsonObject obj, string path, JsonNumberHandling? parentHandling)
        {
            // Custom converters can leave only a synthetic default with no type metadata.
            if (!contracts.TryGetValue(obj, out var contract)) return "unknown";

            // A single exported schema combines read and write policies. Resolve them
            // from metadata. Collection policies apply only to immediate values.
            var (info, property) = contract;
            if (property == null && info.Kind is JsonTypeInfoKind.Enumerable or JsonTypeInfoKind.Dictionary)
                parentHandling = null;
            var handling = property?.NumberHandling ?? parentHandling ??
                info.NumberHandling ?? info.Options.NumberHandling;

            var underlying = Nullable.GetUnderlyingType(info.Type);
            var valueType = underlying ?? info.Type;
            if (IsNumber(valueType) && (obj["type"] != null || obj["anyOf"] != null))
            {
                var number = NumberType(valueType, handling, input);
                if (number != "string" && (valueType == typeof(long) || valueType == typeof(ulong) ||
                    valueType == typeof(Int128) || valueType == typeof(UInt128)))
                    wideInteger?.Invoke(path);
                if (underlying != null && (!input || path != "#")) number += " | null";
                return number;
            }
            if (obj["anyOf"] != null) return "unknown";

            IEnumerable<string> parts = obj["enum"] is JsonArray values
                ? values.Select(value => value?.ToJsonString() ?? "null")
                : obj["type"] is JsonArray types
                    ? types.Select(Primitive)
                    : [Primitive(obj["type"])];
            if (input && path == "#") parts = parts.Where(t => t != "null");
            var union = string.Join(" | ", parts.Distinct());
            return union.Length == 0 ? "unknown" : union;

            string Primitive(JsonNode? kind) => kind?.GetValue<string>() switch
            {
                "string" => "string",
                "boolean" => "boolean",
                "integer" or "number" => "number",
                "null" => "null",
                "array" => $"Array<{Visit(obj["items"], path + "/items", handling)}>",
                "object" => ObjectType(obj, path, info.NumberHandling, handling),
                _ => "unknown"
            };
        }

        string ObjectType(JsonObject obj, string path, JsonNumberHandling? typeHandling, JsonNumberHandling handling)
        {
            if (obj["properties"] is not JsonObject fields || fields.Count == 0)
                return $"Record<string, {Visit(obj["additionalProperties"], path + "/additionalProperties", handling)}>";

            var required = (obj["required"] as JsonArray)?.Select(p => p!.GetValue<string>()).ToHashSet();
            var members = new List<string>();
            foreach (var (name, field) in fields)
            {
                var optional = required?.Contains(name) != true;
                if (field != null && contracts.GetValueOrDefault(field).Property is { } property)
                {
                    if (input && property.Set == null && property.AssociatedParameter == null) continue;
                    if (!input && property.Get == null) continue;
                    if (!input && CanOmit(property)) optional = true;
                }
                var pointer = name.Replace("~", "~0").Replace("/", "~1");
                var value = Visit(field, path + "/properties/" + pointer, typeHandling);
                members.Add($"\"{JsonEncodedText.Encode(name)}\"{(optional ? "?" : "")}: {value}");
            }
            return members.Count == 0 ? "Record<string, unknown>" : "{ " + string.Join("; ", members) + " }";
        }
    }

    private static bool IsNumber(Type type) =>
        !type.IsEnum && Type.GetTypeCode(type) is >= TypeCode.SByte and <= TypeCode.Decimal ||
        type == typeof(Int128) || type == typeof(UInt128) || type == typeof(Half);

    private static string NumberType(Type type, JsonNumberHandling handling, bool input)
    {
        if (!input && handling.HasFlag(JsonNumberHandling.WriteAsString)) return "string";
        if (input && handling.HasFlag(JsonNumberHandling.AllowReadingFromString)) return "string | number";
        if (handling.HasFlag(JsonNumberHandling.AllowNamedFloatingPointLiterals) &&
            (type == typeof(double) || type == typeof(float) || type == typeof(Half)))
            return "number | \"NaN\" | \"Infinity\" | \"-Infinity\"";
        return "number";
    }

    // A conditional writer can omit even a required constructor parameter in a response or event.
    private static bool CanOmit(JsonPropertyInfo property) =>
        property.ShouldSerialize != null ||
        property.Options.DefaultIgnoreCondition == JsonIgnoreCondition.WhenWritingDefault ||
        property.Options.DefaultIgnoreCondition == JsonIgnoreCondition.WhenWritingNull && property.IsGetNullable;
}
