using Frame;
using Frame.TypeScript;
using System.Text.Json.Serialization;

var types = new TypeScriptBindings();
Register(types);
types.Event("progress", AppJson.Default.Int32);
types.Event("updated", AppJson.Default.Ticket);
File.WriteAllText("frame.generated.d.ts", types.Generate());

static void Register(IFrameBindings api)
{
    api.Bind("refresh", () => throw new InvalidOperationException());
    api.BindAsync("search", AppJson.Default.Query, AppJson.Default.Result,
        (_, _) => throw new InvalidOperationException());
    api.BindAsync("ticket", AppJson.Default.Ticket, AppJson.Default.Ticket,
        (_, _) => throw new InvalidOperationException());
    api.BindAsync("echo", AppJson.Default.Identifier, AppJson.Default.Identifier,
        (_, _) => throw new InvalidOperationException());
}

record Query(string Term, int Limit);
record Result([property: JsonPropertyName("total")] int Count);
record Ticket([property: JsonNumberHandling(JsonNumberHandling.WriteAsString)] long Id);
record Identifier([property: JsonNumberHandling(JsonNumberHandling.WriteAsString |
    JsonNumberHandling.AllowReadingFromString)] long Id);

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(Query))]
[JsonSerializable(typeof(Result))]
[JsonSerializable(typeof(Ticket))]
[JsonSerializable(typeof(Identifier))]
internal partial class AppJson : JsonSerializerContext;
