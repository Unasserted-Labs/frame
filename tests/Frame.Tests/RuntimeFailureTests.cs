namespace Frame.Tests;

public class RuntimeFailureTests
{
    [Theory]
    [InlineData("webview2-missing", WindowFailureKind.RuntimeMissing)]
    [InlineData("webview2-incompatible", WindowFailureKind.RuntimeIncompatible)]
    [InlineData("503", WindowFailureKind.WebView)]
    [InlineData(null, WindowFailureKind.WebView)]
    public void RecognizesOnlyKnownRuntimeFailures(string? detail, WindowFailureKind kind)
    {
        Assert.Equal(new WindowFailure(kind), NativeWindow.DescribeFailure(HostEvent.Failed, detail));
    }

    [Fact]
    public void NativeDiagnosticsNeverBecomePublicFailureMessages()
    {
        const string detail = "webview2-missing: could not read C:\\Users\\PrivateAccount\\Profile";
        var failure = NativeWindow.DescribeFailure(HostEvent.Failed, detail);
        Assert.Equal(new WindowFailure(WindowFailureKind.WebView), failure);
        Assert.DoesNotContain("PrivateAccount", failure.ToString());
    }

    [Fact]
    public void RuntimeCodesCannotChangeTheMeaningOfOtherEvents()
    {
        Assert.Equal(new WindowFailure(WindowFailureKind.Navigation),
            NativeWindow.DescribeFailure(HostEvent.LoadFailed, "webview2-incompatible"));
        Assert.Equal(new WindowFailure(WindowFailureKind.Navigation, 503),
            NativeWindow.DescribeFailure(HostEvent.LoadFailed, "503"));
        Assert.Equal(new WindowFailure(WindowFailureKind.RendererExited),
            NativeWindow.DescribeFailure(HostEvent.RendererExited, "webview2-missing"));
    }
}
