using System.Collections.Concurrent;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;

namespace Frame.Tests;

internal record SearchRequest(string Query, int Limit);

[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    RespectRequiredConstructorParameters = true,
    RespectNullableAnnotations = true,
    UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow)]
[JsonSerializable(typeof(SearchRequest))]
[JsonSerializable(typeof(bool))]
internal partial class StrictSearchJson : JsonSerializerContext;

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(SearchRequest))]
internal partial class SearchJson : JsonSerializerContext;

public class ValidationTests
{
    [Theory]
    [InlineData("""{"query":"books"}""")]
    [InlineData("""{"query":"books","limit":5,"limti":10}""")]
    [InlineData("""{"query":null,"limit":5}""")]
    [InlineData("""{"query":"books","limit":"5"}""")]
    public void StrictMetadataRejectsInvalidPayloadBeforeCallingHandler(string payload)
    {
        var (reply, received) = Invoke(StrictSearchJson.Default.SearchRequest, JsonElement.Parse(payload));
        Assert.Equal("invalid_payload", reply.GetProperty("error").GetString());
        Assert.Null(received);
    }

    [Theory]
    [InlineData(5, true)]
    [InlineData(0, false)]
    public void HandlerDecidesWhetherAnExplicitLimitIsInRange(int limit, bool accepted)
    {
        var (reply, received) = Invoke(StrictSearchJson.Default.SearchRequest, new { query = "books", limit });
        Assert.Equal(new SearchRequest("books", limit), received);
        Assert.Equal(accepted, reply.GetProperty("value").GetBoolean());
    }

    [Fact]
    public void OrdinaryMetadataStillIgnoresUnknownFieldsAndDefaultsMissingParameters()
    {
        var (reply, received) = Invoke(SearchJson.Default.SearchRequest, new { query = "books", limti = 5 });
        Assert.Equal(new SearchRequest("books", 0), received);
        Assert.False(reply.GetProperty("value").GetBoolean());
    }

    private static (JsonElement Reply, SearchRequest? Received) Invoke(JsonTypeInfo<SearchRequest> type, object payload)
    {
        var page = new Uri("http://127.0.0.1:8080/");
        using var queue = new BlockingCollection<Action>();
        var backend = new Backend { Dispatch = queue.Add };
        SearchRequest? received = null;
        new FrameApp(backend).Run(ui =>
        {
            ui.Open("main", new("Test", page), window =>
                window.BindAsync("canSearch", type, StrictSearchJson.Default.Boolean, (request, _) =>
                {
                    received = request;
                    return ValueTask.FromResult(
                        !string.IsNullOrWhiteSpace(request.Query) && request.Limit is >= 1 and <= 100);
                }));
            var view = Assert.Single(backend.Windows);
            view.Load(page);
            var token = JsonElement.Parse(Assert.Single(view.Sent)).GetProperty("token").GetString();
            view.Receive(page, JsonSerializer.Serialize(new
            {
                v = 2, token, id = 1, command = "canSearch", payload, timeoutMs = 5000
            }));
            while (view.Sent.Count == 1)
            {
                Assert.True(queue.TryTake(out var next, TimeSpan.FromSeconds(5)), "No dispatcher callback");
                next();
            }
        });
        var reply = Assert.Single(backend.Windows[0].Sent.Skip(1));
        return (JsonElement.Parse(reply), received);
    }
}
