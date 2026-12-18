using QuickClip.Library;

namespace QuickClip.Tests;

public sealed class ReplayDiskAdmissionTests
{
    [Fact]
    public async Task Background_waits_for_all_active_saves_on_its_volume_only()
    {
        static string? Volume(string path) => path switch
        {
            "destination" or "retained" => "same volume",
            "other" => "other volume",
            _ => null,
        };
        var admission = new ReplayDiskAdmission(Volume, TimeSpan.FromSeconds(30));
        using var first = admission.BeginSave("destination");
        using var second = admission.BeginSave("retained");
        Assert.NotNull(first);
        Assert.NotNull(second);
        var waiter = admission.WaitForBackgroundAsync("retained", "fixture", default);
        Assert.False(waiter.IsCompleted);
        Assert.True(admission.WaitForBackgroundAsync("other", "fixture", default).IsCompletedSuccessfully);
        Assert.True(admission.WaitForBackgroundAsync("unknown", "fixture", default).IsCompletedSuccessfully);
        first.Dispose();
        Assert.False(waiter.IsCompleted);
        second.Dispose();
        await waiter.WaitAsync(TimeSpan.FromSeconds(5));
    }

    [Fact]
    public async Task Background_cancellation_and_wait_cap_do_not_require_the_save_to_finish()
    {
        var admission = new ReplayDiskAdmission(path => path, TimeSpan.FromSeconds(30));
        using var save = admission.BeginSave("volume");
        using var cancellation = new CancellationTokenSource();
        var waiter = admission.WaitForBackgroundAsync("volume", "fixture", cancellation.Token);
        cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => waiter);

        var shortAdmission = new ReplayDiskAdmission(path => path, TimeSpan.FromMilliseconds(1));
        using var longSave = shortAdmission.BeginSave("volume");
        await shortAdmission.WaitForBackgroundAsync("volume", "fixture", default).WaitAsync(TimeSpan.FromSeconds(5));
    }

    [Fact]
    public async Task Optional_preview_does_not_enter_after_fairness_cap_and_cancellation_releases_wait()
    {
        var admission = new ReplayDiskAdmission(path => path, TimeSpan.FromMilliseconds(10));
        using var save = admission.BeginSave("volume");
        using var cancellation = new CancellationTokenSource();
        var optional = admission.WaitForBackgroundAsync("volume", "preview", cancellation.Token, deferUntilIdle: true);
        await admission.WaitForBackgroundAsync("volume", "explicit work", default).WaitAsync(TimeSpan.FromSeconds(5));
        Assert.False(optional.IsCompleted);
        cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => optional);
        var next = admission.WaitForBackgroundAsync("volume", "preview", default, deferUntilIdle: true);
        Assert.False(next.IsCompleted);
        save.Dispose();
        await next.WaitAsync(TimeSpan.FromSeconds(5));
    }

    [Fact]
    public async Task Optional_collection_lookup_can_timeout_without_queuing_another_lookup()
    {
        var lookup = new RecordingCollectionLookup(TimeSpan.FromMilliseconds(50));
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var unblock = new TaskCompletionSource<Guid?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var first = lookup.ResolveAsync(_ =>
        {
            started.SetResult();
            return unblock.Task;
        });
        try
        {
            await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Null(await first.WaitAsync(TimeSpan.FromSeconds(5)));
            int duplicateCalls = 0;
            Assert.Null(await lookup.ResolveAsync(_ =>
            {
                Interlocked.Increment(ref duplicateCalls);
                return Task.FromResult<Guid?>(Guid.NewGuid());
            }));
            Assert.Equal(0, duplicateCalls);
        }
        finally { unblock.TrySetResult(null); }
    }

    [Fact]
    public void Only_nonempty_all_HDD_backing_qualifies_for_the_warning()
    {
        Assert.Equal(RecordingDestinationMedia.BackingMedia.Ssd, RecordingDestinationMedia.Classify([4, 4]));
        Assert.Equal(RecordingDestinationMedia.BackingMedia.Unknown, RecordingDestinationMedia.Classify([4, null]));
        Assert.Equal(RecordingDestinationMedia.BackingMedia.Unknown, RecordingDestinationMedia.Classify([4, 3]));
        Assert.Equal(RecordingDestinationMedia.BackingMedia.Unknown, RecordingDestinationMedia.Classify([]));
        Assert.True(RecordingDestinationMedia.AllBackingMediaAreHdd([3]));
        Assert.True(RecordingDestinationMedia.AllBackingMediaAreHdd([3, 3]));
        Assert.False(RecordingDestinationMedia.AllBackingMediaAreHdd([]));
        Assert.False(RecordingDestinationMedia.AllBackingMediaAreHdd([4]));
        Assert.False(RecordingDestinationMedia.AllBackingMediaAreHdd([3, 4]));
        Assert.False(RecordingDestinationMedia.AllBackingMediaAreHdd([3, 0]));
        Assert.False(RecordingDestinationMedia.AllBackingMediaAreHdd([3, null]));
    }
}
