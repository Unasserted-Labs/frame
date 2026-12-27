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
    internal static string Format(JsonTypeInfo type, bool input)
    {
        var properties = new Dictionary<JsonNode, JsonPropertyInfo>();
        var schema = type.GetJsonSchemaAsNode(new JsonSchemaExporterOptions
        {
            TransformSchemaNode = (context, node) =>
            {
                if (context.PropertyInfo is { } property) properties[node] = property;
                return node;
            }
        });

        var completed = new Dictionary<string, string>();
        var result = Visit(schema, "#");
        return input && result == "unknown" ? "NonNullable<unknown>" : result;

        string Visit(JsonNode? node, string path)
        {
            if (node is not JsonObject obj) return "unknown";
            // The exporter uses local JSON pointers for shared types and cycles. A back
            // edge to a type still being rendered has no finite inline expansion.
            if (obj["$ref"] is { } reference)
                return completed.GetValueOrDefault(reference.GetValue<string>(), "unknown");
            if (obj["anyOf"] != null) return "unknown";

            IEnumerable<string> parts = obj["enum"] is JsonArray values
                ? values.Select(value => value?.ToJsonString() ?? "null")
                : obj["type"] is JsonArray types
                    ? types.Select(Primitive)
                    : [Primitive(obj["type"])];
            if (input && path == "#") parts = parts.Where(t => t != "null");
            var union = string.Join(" | ", parts.Distinct());
            return completed[path] = union.Length == 0 ? "unknown" : union;

            string Primitive(JsonNode? kind) => kind?.GetValue<string>() switch
            {
                "string" => "string",
                "boolean" => "boolean",
                "integer" or "number" => "number",
                "null" => "null",
                "array" => $"Array<{Visit(obj["items"], path + "/items")}>",
                "object" => ObjectType(obj, path),
                _ => "unknown"
            };
        }

        string ObjectType(JsonObject obj, string path)
        {
            if (obj["properties"] is not JsonObject fields || fields.Count == 0)
                return $"Record<string, {Visit(obj["additionalProperties"], path + "/additionalProperties")}>";

            var required = (obj["required"] as JsonArray)?.Select(p => p!.GetValue<string>()).ToHashSet();
            var members = new List<string>();
            foreach (var (name, field) in fields)
            {
                var pointer = name.Replace("~", "~0").Replace("/", "~1");
                var value = Visit(field, path + "/properties/" + pointer);
                var optional = required?.Contains(name) != true;
                if (field != null && properties.TryGetValue(field, out var property))
                {
                    if (input && property.Set == null && property.AssociatedParameter == null) continue;
                    if (!input && property.Get == null) continue;
                    if (!input && CanOmit(property)) optional = true;
                }
                members.Add($"\"{JsonEncodedText.Encode(name)}\"{(optional ? "?" : "")}: {value}");
            }
            return members.Count == 0 ? "Record<string, unknown>" : "{ " + string.Join("; ", members) + " }";
        }
    }

    // A conditional writer can omit even a required constructor parameter in a response or event.
    private static bool CanOmit(JsonPropertyInfo property) =>
        property.ShouldSerialize != null ||
        property.Options.DefaultIgnoreCondition == JsonIgnoreCondition.WhenWritingDefault ||
        property.Options.DefaultIgnoreCondition == JsonIgnoreCondition.WhenWritingNull && property.IsGetNullable;
}
