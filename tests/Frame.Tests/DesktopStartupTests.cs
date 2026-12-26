using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace Frame.Tests;

public sealed class DesktopStartupTests
{
    [Fact]
    public void InvalidTrayRegistrationDoesNotCommitStartup()
    {
        using var session = new DesktopSession("Frame.Tests", background: true);
        void Start() => session.StartTray("", () => throw new InvalidOperationException(), () => { });

        // Invalid input fails before any platform-specific UI is created. A retry
        // should still validate its arguments rather than find a started session.
        Assert.Throws<ArgumentException>(Start);
        Assert.Throws<InvalidOperationException>(session.Ready);
        Assert.Throws<InvalidOperationException>(() => session.Open("main", () => "line"));
        Assert.False(session.PrepareMain());
        Assert.Throws<ArgumentException>(Start);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void MissingLifetimeStillDisposesOwnedHost(bool parallel)
    {
        var host = new IncompleteHost();
        var app = new FrameApp(new Backend());
        if (parallel)
            Assert.Throws<InvalidOperationException>(() => host.RunDesktopParallel(app, _ => Assert.Fail()));
        else
            Assert.Throws<InvalidOperationException>(() => host.RunDesktop(app, _ => Assert.Fail()));
        Assert.Equal(1, host.Disposals);
    }

    private sealed class IncompleteHost : IHost, IAsyncDisposable
    {
        public int Disposals { get; private set; }
        public IServiceProvider Services { get; } = new ServiceCollection().BuildServiceProvider();
        public Task StartAsync(CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task StopAsync(CancellationToken cancellationToken) => throw new NotSupportedException();
        public void Dispose() => Assert.Fail("Prefer asynchronous disposal when available.");
        public ValueTask DisposeAsync()
        {
            Disposals++;
            return ((IAsyncDisposable)Services).DisposeAsync();
        }
    }
}
