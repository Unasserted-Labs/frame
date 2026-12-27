namespace Frame.Tests;

public class RendererTerminationTests
{
    [Theory]
    [InlineData("crashed", RendererTerminationReason.Crashed)]
    [InlineData("out-of-memory", RendererTerminationReason.OutOfMemory)]
    [InlineData("terminated", RendererTerminationReason.Terminated)]
    [InlineData("launch-failed", RendererTerminationReason.LaunchFailed)]
    public void OnlyRendererExitsAcceptKnownReasons(string detail, RendererTerminationReason reason)
    {
        var failure = NativeWindow.DescribeFailure(HostEvent.RendererExited, detail);
        var (kind, status) = failure;
        Assert.Equal(WindowFailureKind.RendererExited, kind);
        Assert.Null(status);
        Assert.Equal(reason, failure.TerminationReason);
        Assert.Equal(new WindowFailure(WindowFailureKind.Navigation),
            NativeWindow.DescribeFailure(HostEvent.LoadFailed, detail));
        Assert.Equal(new WindowFailure(WindowFailureKind.WebView),
            NativeWindow.DescribeFailure(HostEvent.Failed, detail));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("503")]
    [InlineData("future-reason")]
    [InlineData("crashed: https://example.test/?token=private")]
    public void OpaqueExitDoesNotExposeNativeDetail(string? detail)
    {
        var failure = NativeWindow.DescribeFailure(HostEvent.RendererExited, detail);
        Assert.Equal(new WindowFailure(WindowFailureKind.RendererExited), failure);
        Assert.Null(failure.TerminationReason);
        Assert.DoesNotContain("private", failure.ToString());
    }

    [Fact]
    public void FirstExitRevokesQueuedMessagesAndReportsItsReasonOnceOnDispatch()
    {
        var backend = new NativeBackend("Test", false, () => true);
        backend.Dispatcher.Start();
        var page = new Uri("http://127.0.0.1:8080/");
        var native = new NativeWindow(backend, 1, new("Demo", page));
        List<WindowFailure> failures = [];
        native.Failed += failures.Add;
        native.Message += (_, _) => Assert.Fail("Delivered a message after the renderer exited.");

        Assert.Equal(1, native.OnEvent(HostEvent.Message, page.AbsoluteUri, "queued"));
        Assert.Equal(1, native.OnEvent(HostEvent.RendererExited, null, "out-of-memory"));
        Assert.Equal(0, native.OnEvent(HostEvent.RendererExited, null, "crashed"));
        Assert.Empty(failures);
        backend.Dispatcher.Dispatch();
        Assert.Equal(RendererTerminationReason.OutOfMemory, Assert.Single(failures).TerminationReason);
        backend.StopDispatcher();
    }
}
