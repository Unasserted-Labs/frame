using System.Net.Sockets;

namespace Frame.Tests;

public class SingleInstanceTests
{
    [Fact]
    public void RejectsInvalidAcquisitionBeforeOpeningTransport()
    {
        Assert.Throws<ArgumentException>(() => SingleInstance.Acquire(" ", () => { }));
        Assert.Throws<ArgumentNullException>(() => SingleInstance.Acquire("test", null!));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            SingleInstance.Acquire("test", () => { }, TimeSpan.Zero));
        Assert.Throws<OperationCanceledException>(() =>
            SingleInstance.Acquire("test", () => { }, cancellationToken: new(true)));
    }

    [PipeFact]
    public async Task RepeatedActivationAndReacquisition()
    {
        var id = $"frame-test/{Guid.NewGuid()}";
        using var signals = new SemaphoreSlim(0);
        using var owner = SingleInstance.Acquire(id, () => signals.Release());
        Assert.NotNull(owner);
        Assert.Null(SingleInstance.AcquireQuietly(id, () => { }));
        Assert.Equal(0, signals.CurrentCount);
        using var other = SingleInstance.Acquire(id + "-other", () => { });
        Assert.NotNull(other);

        for (var i = 0; i < 2; i++)
        {
            using var secondary = SingleInstance.Acquire(id, () => { });
            Assert.Null(secondary);
            Assert.True(await signals.WaitAsync(TimeSpan.FromSeconds(5)));
        }

        owner.Dispose();
        using var replacement = SingleInstance.Acquire(id, () => { });
        Assert.NotNull(replacement);
    }

    [PipeFact]
    public void FailedActivationRejectsOnlyThatLaunchAndKeepsTheLeaseUsable()
    {
        string id = Guid.NewGuid().ToString();
        int calls = 0;
        using var owner = SingleInstance.Acquire(id, () =>
        {
            switch (Interlocked.Increment(ref calls))
            {
                case 1: throw new InvalidOperationException("Local app detail");
                case 2: throw new IOException("Failed to load workspace");
            }
        });
        Assert.NotNull(owner);
        for (int i = 0; i < 2; i++)
        {
            var error = Assert.Throws<IOException>(() => SingleInstance.Acquire(id, () => { }));
            Assert.Equal("The running instance could not complete activation.", error.Message);
            Assert.Null(SingleInstance.AcquireQuietly(id, () => { }));
        }
        Assert.Null(SingleInstance.Acquire(id, () => { }));
        Assert.Equal(3, Volatile.Read(ref calls));
        owner.Dispose();
        using var replacement = SingleInstance.Acquire(id, () => { });
        Assert.NotNull(replacement);
    }

    [PipeFact]
    public void AnUnresponsiveOwnerCannotBlockAnotherLaunchIndefinitely()
    {
        var id = Guid.NewGuid().ToString();
        using var release = new ManualResetEventSlim();
        using var owner = SingleInstance.Acquire(id, () => release.Wait(TimeSpan.FromSeconds(10)));
        try
        {
            Assert.Throws<TimeoutException>(() =>
                SingleInstance.Acquire(id, () => { }, TimeSpan.FromMilliseconds(250)));
        }
        finally { release.Set(); }
    }

    sealed class PipeFactAttribute : FactAttribute
    {
        public PipeFactAttribute()
        {
            if (OperatingSystem.IsWindows()) return;
            try { using var probe = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified); }
            catch (SocketException e) when (e.SocketErrorCode == SocketError.AccessDenied)
            {
                Skip = "Unix sockets are denied in this sandbox.";
            }
        }
    }
}
