using System.Text.Json;
using System.Text.Json.Serialization;
using Frame.TypeScript;
using static System.Text.Json.Serialization.JsonNumberHandling;

namespace Frame.Tests;

internal record ScriptTicket([property: JsonNumberHandling(WriteAsString)] long Id);

[JsonNumberHandling(WriteAsString)]
internal record ScriptNumbers(
    long? Id,
    [property: JsonNumberHandling(Strict)] int Count,
    [property: JsonNumberHandling(AllowReadingFromString)] decimal Price,
    [property: JsonNumberHandling(AllowReadingFromString | WriteAsString)] ulong? Code,
    List<int?> Values,
    [property: JsonNumberHandling(AllowReadingFromString)] Dictionary<string, double?> Ratios,
    int[][] Groups);

internal record ScriptWide([property: JsonPropertyName("unsafe\n*")] UInt128[] Values, Int128? Next);

internal record ScriptShared(Dictionary<string, ScriptTicket> ByName)
{
    [JsonPropertyOrder(-1)] public ScriptTicket[] Snapshot => [];
}

internal record ScriptOpaque([property: JsonConverter(typeof(ScriptIdConverter))] long Id = 0);
internal class ScriptIdConverter : JsonConverter<long>
{
    public override long Read(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options) =>
        throw new NotSupportedException();
    public override void Write(Utf8JsonWriter writer, long value, JsonSerializerOptions options) =>
        throw new NotSupportedException();
}

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(ScriptTicket))]
[JsonSerializable(typeof(ScriptNumbers))]
[JsonSerializable(typeof(ScriptWide))]
[JsonSerializable(typeof(ScriptShared))]
[JsonSerializable(typeof(ScriptOpaque))]
[JsonSerializable(typeof(double?))]
[JsonSerializable(typeof(long[]))]
[JsonSerializable(typeof(DayOfWeek))]
internal partial class ScriptNumberJson : JsonSerializerContext;

public class TypeScriptNumberTests
{
    [Fact]
    public void SharedReferencesUseTheVisiblePathAndCustomConvertersStayOpaque()
    {
        var paths = new List<string>();
        var request = TypeScriptType.Format(ScriptNumberJson.Default.ScriptShared, input: true, paths.Add);
        Assert.Equal("""{ "byName": Record<string, { "id": number } | null> }""", request);
        Assert.Equal("#/properties/byName/additionalProperties/properties/id", Assert.Single(paths));
        Assert.Equal("""{ "id"?: unknown }""",
            TypeScriptType.Format(ScriptNumberJson.Default.ScriptOpaque, input: true));
    }

    [Fact]
    public void WriteAsStringRepliesCannotBeReplayedAsRequests()
    {
        var type = ScriptNumberJson.Default.ScriptTicket;
        var value = new ScriptTicket(9007199254740993);
        var reply = JsonSerializer.Serialize(value, type);
        Assert.Equal("""{"id":"9007199254740993"}""", reply);
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize(reply, type));
        Assert.Equal(value, JsonSerializer.Deserialize("""{"id":9007199254740993}""", type));

        var bindings = new TypeScriptBindings();
        bindings.BindAsync("ticket", type, type, (_, _) => throw new InvalidOperationException());
        bindings.Event("changed", type);
        var text = bindings.Generate();
        Assert.Contains("""payload: { "id": number }, options?: FrameInvokeOptions): Promise<{ "id": string } | null>""", text);
        Assert.Contains("""listener: (value: { "id": string } | null)""", text);
        Assert.Contains("Precision warning (request #/properties/id)", text);
        Assert.DoesNotContain("reply #", text);
        Assert.DoesNotContain("event #", text);
    }

    [Fact]
    public void PropertyPolicyOverridesContainingTypeThenSerializerOptions()
    {
        var type = new ScriptNumberJson(new JsonSerializerOptions(JsonSerializerDefaults.Web)).ScriptNumbers;
        var value = new ScriptNumbers(1, 2, 3, 4, [5, null], new() { ["a"] = 6 }, [[7]]);
        Assert.Equal("""{"id":"1","count":2,"price":3,"code":"4","values":["5",null],"ratios":{"a":6},"groups":[[7]]}""",
            JsonSerializer.Serialize(value, type));
        Assert.Equal("""{ "id": number | null; "count": number; "price": string | number;""" +
            """ "code": string | number | null; "values": Array<number | null>;""" +
            """ "ratios": Record<string, string | number | null>; "groups": Array<Array<string | number> | null> }""",
            TypeScriptType.Format(type, input: true));
        Assert.Equal("""{ "id": string | null; "count": number; "price": number;""" +
            """ "code": string | null; "values": Array<string | null>;""" +
            """ "ratios": Record<string, number | null>; "groups": Array<Array<number> | null> } | null""",
            TypeScriptType.Format(type, input: false));
    }

    [Theory]
    [InlineData(Strict, "number", "number")]
    [InlineData(AllowReadingFromString, "string | number", "number")]
    [InlineData(WriteAsString, "number", "string")]
    [InlineData(AllowReadingFromString | WriteAsString, "string | number", "string")]
    public void GlobalPolicyAppliesToNumbersAndCollectionValuesButNotEnums(
        JsonNumberHandling policy, string request, string reply)
    {
        var json = new ScriptNumberJson(new JsonSerializerOptions { NumberHandling = policy });
        Assert.Equal(request, TypeScriptType.Format(json.NullableDouble, input: true));
        Assert.Equal(reply + " | null", TypeScriptType.Format(json.NullableDouble, input: false));
        Assert.Equal($"Array<{request}>", TypeScriptType.Format(json.Int64Array, input: true));
        Assert.Equal($"Array<{reply}> | null", TypeScriptType.Format(json.Int64Array, input: false));
        Assert.Equal("number", TypeScriptType.Format(json.DayOfWeek, input: true));
        Assert.Equal("number", TypeScriptType.Format(json.DayOfWeek, input: false));
    }

    [Fact]
    public void NamedFloatingPointLiteralsDoNotAllowArbitraryStrings()
    {
        var json = new ScriptNumberJson(new JsonSerializerOptions { NumberHandling = AllowNamedFloatingPointLiterals });
        const string expected = "number | \"NaN\" | \"Infinity\" | \"-Infinity\"";
        Assert.Equal(expected, TypeScriptType.Format(json.NullableDouble, input: true));
        Assert.Equal(expected + " | null", TypeScriptType.Format(json.NullableDouble, input: false));
        Assert.Equal("Array<number>", TypeScriptType.Format(json.Int64Array, input: true));
    }

    [Fact]
    public void PrecisionWarningsEscapeWireNamesAndPreserveTheWireType()
    {
        var bindings = new TypeScriptBindings();
        bindings.Event("wide", ScriptNumberJson.Default.ScriptWide);
        var text = bindings.Generate();
        Assert.Contains(@"event #/properties/unsafe\n*\/items, event #/properties/next", text);
        Assert.Contains("9007199254740991", text);
        Assert.Contains("string contract", text);
        Assert.Contains("Array<number>", text);
        Assert.Equal(text, bindings.Generate());
    }
}
