using Frame.TypeScript;

namespace Frame.Tests;

public class TypeScriptBindingsTests
{
    [Fact]
    public void SharesWindowRegistrationsWithoutCallingHandlers()
    {
        var calls = 0;
        void Register(IFrameBindings target)
        {
            target.Bind("read", () => { calls++; return null; });
            target.BindAsync("add", BridgeJson.Default.Int32, BridgeJson.Default.Int32, (value, _) =>
            {
                calls++;
                return ValueTask.FromResult(value + 1);
            });
        }

        var api = new TypeScriptBindings();
        Register(api);
        api.Event("changed", BridgeJson.Default.Int32);
        var text = api.Generate();
        Assert.Contains("call(command: \"read\"): Promise<string | null>", text);
        Assert.Contains("callDialog(command: \"read\"): Promise<string | null>", text);
        Assert.DoesNotContain("callDialog(command: \"add\"", text);
        Assert.Contains("invoke(command: \"add\", payload: number, options?: FrameInvokeOptions): Promise<number>", text);
        Assert.Contains("on(name: \"changed\", listener: (value: number) => void): () => void", text);
        Assert.Contains("interface Window { frameDesktop?: FrameDesktop; }", text);
        Assert.DoesNotContain("declare global", api.Generate(declareWindow: false));
        Assert.Equal(text, api.Generate());

        var backend = new Backend();
        var app = new FrameApp(backend);
        app.Run(ui => ui.Open("main", new("Title", new Uri("http://127.0.0.1:8080/")), Register));
        Assert.Single(backend.Windows);
        Assert.Equal(0, calls);
    }

    [Fact]
    public void EachWindowHasAnIndependentStableCommandAndEventList()
    {
        var first = new TypeScriptBindings();
        var second = new TypeScriptBindings();
        first.Bind("save", () => null);
        first.Bind("Save", () => null);
        Assert.DoesNotContain("save", second.Generate());
        second.Bind("Save", () => null);
        second.Bind("save", () => null);
        Assert.Equal(first.Generate(), second.Generate());
        first.Event("save", BridgeJson.Default.String);
        Assert.DoesNotContain("on(name:", second.Generate());
        Assert.Throws<ArgumentException>(() => first.Event("save", BridgeJson.Default.String));
        Assert.Throws<ArgumentException>(() => first.BindAsync("save", BridgeJson.Default.Int32,
            BridgeJson.Default.Int32, (_, _) => throw new Exception()));
    }

    [Theory]
    [InlineData("")]
    [InlineData("bad\"name")]
    [InlineData("a.b")]
    [InlineData("é")]
    [InlineData("01234567890123456789012345678901234567890123456789012345678901234")]
    public void EnforcesRuntimeNameRules(string name)
    {
        var api = new TypeScriptBindings();
        Assert.Throws<ArgumentException>(() => api.Bind(name, () => null));
        Assert.Throws<ArgumentException>(() => api.Event(name, BridgeJson.Default.String));
        Assert.Throws<ArgumentException>(() => api.BindAsync(name, BridgeJson.Default.Int32,
            BridgeJson.Default.Int32, (_, _) => throw new Exception()));
    }
}
