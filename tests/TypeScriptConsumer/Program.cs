using Frame;
using Frame.TypeScript;
using System.Text.Json.Serialization;

var types = new TypeScriptBindings();
Register(types);
types.Event("progress", AppJson.Default.Int32);
File.WriteAllText("frame.generated.d.ts", types.Generate());

static void Register(IFrameBindings api)
{
    api.Bind("refresh", () => throw new InvalidOperationException());
    api.BindAsync("search", AppJson.Default.Query, AppJson.Default.Result,
        (_, _) => throw new InvalidOperationException());
}

record Query(string Term, int Limit);
record Result([property: JsonPropertyName("total")] int Count);

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(Query))]
[JsonSerializable(typeof(Result))]
internal partial class AppJson : JsonSerializerContext;
