using System.Text.Json;
using System.Text.Json.Serialization;
using Frame.TypeScript;

namespace Frame.Tests;

internal record ScriptItem([property: JsonPropertyName("a\"b\n")] bool Enabled);
internal record ScriptEntry(
    ScriptItem Item,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Note,
    int? Count = null)
{
    [JsonIgnore] public string Internal => "hidden";
}

internal record ScriptGroups(
    [property: JsonPropertyName("a~/b")] ScriptItem[] First,
    Dictionary<string, ScriptItem> ByName);

internal record ScriptNode(string Label, ScriptNode? Next);

internal class ScriptFields
{
    public required int Id { get; init; }
    public int Input { set { } }
    public int Output => Id;
}

[JsonConverter(typeof(JsonStringEnumConverter<ScriptState>))]
internal enum ScriptState { Start, [JsonStringEnumMemberName("end\"")] End }

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(ScriptEntry))]
[JsonSerializable(typeof(ScriptGroups))]
[JsonSerializable(typeof(ScriptNode))]
[JsonSerializable(typeof(ScriptFields))]
[JsonSerializable(typeof(ScriptState?))]
[JsonSerializable(typeof(JsonElement))]
[JsonSerializable(typeof(DayOfWeek))]
internal partial class ScriptJson : JsonSerializerContext;

public class TypeScriptTypeTests
{
    [Fact]
    public void MapsWireNamesAndSeparatesOptionalFieldsFromNullableValues()
    {
        var type = ScriptJson.Default.ScriptEntry;
        Assert.Equal("""{ "item": { "a\u0022b\n": boolean }; "note": string | null; "count"?: number | null }""",
            TypeScriptType.Format(type, input: true));
        Assert.Equal("""{ "item": { "a\u0022b\n": boolean }; "note"?: string | null; "count"?: number | null } | null""",
            TypeScriptType.Format(type, input: false));
    }

    [Fact]
    public void RespectsRequiredMembersAndOneWayProperties()
    {
        var type = ScriptJson.Default.ScriptFields;
        Assert.Equal("""{ "id": number; "input"?: number }""", TypeScriptType.Format(type, input: true));
        Assert.Equal("""{ "id": number; "output"?: number } | null""", TypeScriptType.Format(type, input: false));
    }

    [Fact]
    public void ResolvesSharedArrayAndMapValuesWithEscapedJsonPointers()
    {
        Assert.Equal("""{ "a~/b": Array<{ "a\u0022b\n": boolean } | null>; "byName": Record<string, { "a\u0022b\n": boolean } | null> }""",
            TypeScriptType.Format(ScriptJson.Default.ScriptGroups, input: true));
    }

    [Fact]
    public void DistinguishesStringAndNumericEnumsAndDisallowsNullRequestRoots()
    {
        var state = ScriptJson.Default.NullableScriptState;
        Assert.Equal("\"Start\" | \"end\\u0022\"", TypeScriptType.Format(state, input: true));
        Assert.Equal("\"Start\" | \"end\\u0022\" | null", TypeScriptType.Format(state, input: false));
        Assert.Equal("number", TypeScriptType.Format(ScriptJson.Default.DayOfWeek, input: false));
        Assert.Equal("string", TypeScriptType.Format(ScriptJson.Default.String, input: true));
        Assert.Equal("string | null", TypeScriptType.Format(ScriptJson.Default.String, input: false));
    }

    [Fact]
    public void LeavesRecursiveEdgesAndUnconstrainedSchemasUnknown()
    {
        var node = TypeScriptType.Format(ScriptJson.Default.ScriptNode, input: true);
        Assert.Contains("\"label\": string", node);
        Assert.Contains("\"next\": unknown", node);
        Assert.Equal("unknown", TypeScriptType.Format(ScriptJson.Default.JsonElement, input: false));
        Assert.Equal("NonNullable<unknown>", TypeScriptType.Format(ScriptJson.Default.JsonElement, input: true));
    }
}
