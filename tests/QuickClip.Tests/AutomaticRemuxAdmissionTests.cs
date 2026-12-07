using QuickClip.Recording;

namespace QuickClip.Tests;

public sealed class AutomaticRemuxAdmissionTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Both_save_entry_points_hold_admission_until_the_worker_finishes(bool retained)
    {
        var gate = new ReplaySaveGate();
        long before = -1;
        Assert.True(gate.TryWithRemuxIdleVersion(version =>
        {
            before = version;
            return true;
        }));

        var release = new TaskCompletionSource<int?>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var save = retained
            ? gate.RunRetainedAsync<int>(() => release.Task, default, () => { }, () => { })
            : gate.RunAsync<int>(() => release.Task, default);

        try
        {
            Assert.False(gate.TryWithRemuxIdleVersion(_ =>
                throw new InvalidOperationException("Admission ran during a save.")));
        }
        finally
        {
            release.TrySetResult(42);
        }

        Assert.Equal((int?)42, await save.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.True(gate.TryWithRemuxIdleVersion(version => version != before));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Interruption_and_the_commit_claim_are_mutually_exclusive(bool commitFirst)
    {
        await using var attempt = new AutomaticRemuxAttempt((1, 2));
        var token = attempt.Token;

        if (commitFirst)
        {
            Assert.True(attempt.TryBeginCommit());
            attempt.Interrupt();
            Assert.False(token.IsCancellationRequested);
            Assert.False(attempt.WasInterrupted);
        }
        else
        {
            attempt.Interrupt();
            Assert.True(token.IsCancellationRequested);
            Assert.True(attempt.WasInterrupted);
        }

        Assert.False(attempt.TryBeginCommit());
    }

    [Fact]
    public void Queue_is_bounded_and_requires_two_matching_idle_observations()
    {
        var queue = new AutomaticRemuxQueue<int>();
        Assert.True(queue.TryEnqueue(1,false));
        Assert.True(queue.TryEnqueue(2,false));
        Assert.True(queue.TryEnqueue(3,false));
        Assert.True(queue.TryEnqueue(4,false));
        Assert.False(queue.TryEnqueue(5,false));
        Assert.False(queue.TryTake(null,out _));
        Assert.False(queue.TryTake((1,1),out _));
        Assert.False(queue.TryTake((2,1),out _));
        Assert.False(queue.TryTake(null,out _));
        Assert.False(queue.TryTake((2,1),out _));
        Assert.True(queue.TryTake((2,1),out int first));
        Assert.Equal(1,first);
        Assert.False(queue.TryEnqueue(5,true));
        queue.Clear();
        Assert.Equal(0,queue.Count);
        Assert.False(queue.TryTake((2,1),out _));
    }

    [Fact]
    public async Task Interrupt_does_not_wait_for_callbacks_and_disposal_does()
    {
        var attempt = new AutomaticRemuxAttempt((1,1));
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var registration = attempt.Token.Register(() =>
        {
            entered.TrySetResult();
            release.Task.GetAwaiter().GetResult();
        });
        attempt.Interrupt();
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            var disposal = attempt.DisposeAsync().AsTask();
            Assert.False(disposal.IsCompleted);
            Assert.False(attempt.TryBeginCommit());
            release.TrySetResult();
            await disposal.WaitAsync(TimeSpan.FromSeconds(5));
        }
        finally { release.TrySetResult(); }
    }
}