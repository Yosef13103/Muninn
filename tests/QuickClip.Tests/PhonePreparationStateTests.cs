using QuickClip.NativeUi;

namespace QuickClip.Tests;

public sealed class PhonePreparationStateTests
{
    [Fact]
    public async Task Failed_preparation_enables_retry_without_reopening_and_admits_once()
    {
        var state = new PhonePreparationState(default);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int calls = 0, admits = 0;
        async Task AttemptAsync()
        {
            if (!state.TryStart(true, true)) return;
            bool success = false;
            try
            {
                if (++calls == 1)
                {
                    await release.Task;
                    return; // Synthetic error before admission.
                }
                admits++;
                success = true;
            }
            finally { state.Finish(success); }
        }

        Task first = AttemptAsync();
        Assert.True(state.Preparing);
        Assert.False(state.CanConfigure);
        await AttemptAsync();
        Assert.Equal(1, calls);
        release.SetResult();
        await first;
        Assert.True(state.CanConfigure);
        Assert.False(state.CanStart(true, false));
        Assert.False(state.CanStart(false, true));
        await AttemptAsync();
        await AttemptAsync();
        Assert.Equal(2, calls);
        Assert.Equal(1, admits);
        Assert.False(state.CanConfigure);
    }

    [Fact]
    public void Immediate_failure_can_retry_but_close_never_rearms()
    {
        using var close = new CancellationTokenSource();
        var state = new PhonePreparationState(close.Token);
        Assert.True(state.TryStart(true, true));
        state.Finish(false);
        Assert.True(state.TryStart(true, true));
        close.Cancel();
        state.Finish(false);
        Assert.False(state.CanConfigure);
        Assert.False(state.TryStart(true, true));
    }
}
