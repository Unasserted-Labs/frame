namespace Frame.Tests;

public class NativeDispatcherTests
{
    [Fact]
    public void WorkerBurstNeedsOneWakeAndRunsOnTheDispatcher()
    {
        var wakes = 0;
        var dispatcher = new NativeDispatcher(() => Interlocked.Increment(ref wakes) > 0);
        dispatcher.Start();
        var calls = new int[128];
        var owner = Environment.CurrentManagedThreadId;
        Parallel.For(0, calls.Length, i =>
        {
            Assert.True(dispatcher.Post(() =>
            {
                Assert.Equal(owner, Environment.CurrentManagedThreadId);
                calls[i]++;
            }));
        });
        Assert.Equal(1, wakes);
        dispatcher.Dispatch();
        Assert.All(calls, count => Assert.Equal(1, count));
    }

    [Fact]
    public void FailedWakeDoesNotStrandOrReplayAnAction()
    {
        var wakes = 0;
        var dispatcher = new NativeDispatcher(() => ++wakes > 1);
        void Unexpected() => Assert.Fail("Rejected work ran.");
        Assert.False(dispatcher.Post(Unexpected));
        dispatcher.Start();
        Assert.False(dispatcher.Post(Unexpected));
        var calls = 0;
        Assert.True(dispatcher.Post(() => calls++));
        Assert.Equal(0, calls);
        dispatcher.Dispatch();
        dispatcher.Dispatch();
        Assert.Equal(1, calls);
        Assert.Equal(2, wakes);
    }

    [Fact]
    public async Task RejectedNativeWakePreservesOrderAndThreadAcrossRecovery()
    {
        var accepted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var ready = false;
        var backend = new NativeBackend("Test", false, () =>
        {
            if (!Volatile.Read(ref ready)) return false;
            accepted.TrySetResult();
            return true;
        });
        backend.Dispatcher.Start();
        List<(int Value, int Thread)> calls = [];
        void Record(int value) => calls.Add((value, Environment.CurrentManagedThreadId));
        Assert.True(backend.PostRequired(() => Record(1)));
        Assert.True(backend.PostRequired(() => Record(2)));
        Volatile.Write(ref ready, true);
        await accepted.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Empty(calls);
        int owner = Environment.CurrentManagedThreadId;
        // Synchronize with the retry loop before draining its queued work.
        Assert.True(backend.PostRequired(() => Record(3)));
        backend.Dispatcher.Dispatch();
        backend.Dispatcher.Dispatch();
        Assert.Equal([(1, owner), (2, owner), (3, owner)], calls);
        backend.StopDispatcher();
    }

    [Fact]
    public async Task StoppingDuringAWakeFailureEndsRetriesAndDiscardsPendingWork()
    {
        int attempts = 0;
        var retry = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var backend = new NativeBackend("Test", false, () =>
        {
            if (Interlocked.Increment(ref attempts) == 2) retry.TrySetResult();
            return false;
        });
        backend.Dispatcher.Start();
        void Unexpected() => Assert.Fail("Work ran after shutdown.");
        Assert.True(backend.PostRequired(Unexpected));
        await retry.Task.WaitAsync(TimeSpan.FromSeconds(5));
        backend.StopDispatcher();
        int stoppedAt = Volatile.Read(ref attempts);
        Assert.False(backend.PostRequired(Unexpected));
        backend.Dispatcher.Dispatch();
        Assert.Equal(stoppedAt, Volatile.Read(ref attempts));
    }

    [Fact]
    public void APostDuringDispatchWaitsForAnotherTurn()
    {
        var wakes = 0;
        var dispatcher = new NativeDispatcher(() =>
        {
            wakes++;
            return true;
        });
        dispatcher.Start();
        List<int> calls = [];
        dispatcher.Post(() =>
        {
            calls.Add(1);
            dispatcher.Post(() => calls.Add(3));
        });
        dispatcher.Post(() => calls.Add(2));
        Assert.Equal(1, wakes);
        dispatcher.Dispatch();
        Assert.Equal([1, 2], calls);
        Assert.Equal(2, wakes);
        dispatcher.Dispatch();
        Assert.Equal([1, 2, 3], calls);
    }

    [Fact]
    public void StopQueuedBehindPickerGetsANestedWakeWithoutAnotherPost()
    {
        int wakes = 0;
        bool stopped = false;
        var dispatcher = new NativeDispatcher(() => ++wakes > 0);
        dispatcher.Start();
        dispatcher.Post(() =>
        {
            Assert.True(dispatcher.PreparePicker());
            Assert.Equal(2, wakes);
            dispatcher.Dispatch();
            Assert.True(stopped);
        });
        dispatcher.Post(() => { stopped = true; dispatcher.Stop(); });
        Assert.Equal(1, wakes);
        dispatcher.Dispatch();
        Assert.False(dispatcher.PreparePicker());
    }

    [Fact]
    public void ModalPickerDoesNotReorderAuthenticatedMessages()
    {
        var dispatcher = new NativeDispatcher(() => true);
        dispatcher.Start();
        List<int> received = [];
        dispatcher.Post(() =>
        {
            received.Add(1);
            dispatcher.Post(() => received.Add(3));
            dispatcher.Dispatch();
            Assert.Equal([1, 2, 3], received);
            dispatcher.Post(() => received.Add(4));
        });
        dispatcher.Post(() => received.Add(2));
        dispatcher.Dispatch();
        Assert.Equal([1, 2, 3], received);
        dispatcher.Dispatch();
        Assert.Equal([1, 2, 3, 4], received);
    }

    [Fact]
    public void StoppingDuringANestedPickerDiscardsBothTurns()
    {
        var dispatcher = new NativeDispatcher(() => true);
        dispatcher.Start();
        void Unexpected() => Assert.Fail("Work ran after shutdown.");
        dispatcher.Post(() =>
        {
            dispatcher.Post(Unexpected);
            dispatcher.Dispatch();
        });
        dispatcher.Post(dispatcher.Stop);
        dispatcher.Post(Unexpected);
        dispatcher.Dispatch();
        Assert.False(dispatcher.Post(Unexpected));
    }
}
