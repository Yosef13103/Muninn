using QuickClip.Media;

namespace QuickClip.Tests;

[Collection("media")]
public sealed class EncoderAvailabilityDispatcherTests
{
    // A closed WPF view or terminated test dispatcher must not own the
    // continuation which releases the process-wide encoder discovery gate.
    private sealed class NonPumpingContext : SynchronizationContext
    {
        public override void Post(SendOrPostCallback callback, object? state) { }
    }

    [Fact]
    public async Task Encoder_discovery_does_not_depend_on_the_first_callers_dispatcher()
    {
        var started = new TaskCompletionSource<Task<HashSet<string>>>(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            SynchronizationContext.SetSynchronizationContext(new NonPumpingContext());
            try { started.TrySetResult(VideoEncoders.GetAvailableAsync()); }
            catch (Exception ex) { started.TrySetException(ex); }
        }) { IsBackground = true };
        thread.Start();
        var discovery = await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.True(thread.Join(TimeSpan.FromSeconds(5)));
        var secondCaller = Task.Run(VideoEncoders.GetAvailableAsync);
        var available = await discovery.WaitAsync(TimeSpan.FromSeconds(30));
        Assert.Contains("libx264", available);
        Assert.Same(available, await secondCaller.WaitAsync(TimeSpan.FromSeconds(5)));
    }
}
