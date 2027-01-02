using Muninn.Gallery;
using Muninn.Library;
using Muninn.Media;
using Muninn.Recording;

namespace Muninn.Tests;

// A clip stays open and shareable while it converts. Only the swap at the end needs the original.
[Collection("media")]
public sealed class RemuxSwapTests(MediaFixture media)
{
    private async Task<(string Source, LibraryIndex Index, ReplaySegmentCatalog Catalog, AppSettings Settings, LibraryIndex.RemuxPlan Plan)> Fixture()
    {
        string name = Guid.NewGuid().ToString("N")[..8];
        string root = Directory.CreateDirectory(media.Out("remux-swap-" + name)).FullName;
        string folder = Directory.CreateDirectory(Path.Combine(root, "Desktop")).FullName;
        string source = Path.Combine(folder, "Desktop__2026-12-19-00-29-03.mkv");
        await MediaFixture.WriteRemuxMkvAsync(source);
        ClipDetailsStore.Write(source, new(DateTimeOffset.UnixEpoch.AddDays(7), "Desktop", "Original") { RecordingSessionId = Guid.NewGuid(), RecordedDurationSeconds = 1 });
        var index = new LibraryIndex(media.Out(name + ".sqlite3"), Path.Combine(AppProfile.LocalDirectory, "clip-details"));
        var rootId = await index.RegisterRootAsync(root);
        await index.ReconcileAsync(rootId);
        var catalog = new ReplaySegmentCatalog(media.Out(name + "-proof.sqlite3"));
        var settings = new AppSettings { ClipsFolder = root };
        var plan = await index.PlanRemuxAsync(catalog, () => settings, null, default);
        return (source, index, catalog, settings, plan);
    }

    [Fact]
    public async Task Favouriting_a_clip_while_it_converts_is_kept_on_the_mp4()
    {
        var f = await Fixture();
        var jobs = new MediaJobs(MediaOwnership.Current, () => 1);
        Func<string, CancellationToken, Task> release = async (path, token) =>
        {
            if (string.Equals(path, f.Source, StringComparison.OrdinalIgnoreCase))
                await f.Index.SetFavoriteAsync(f.Plan.Eligible.Single().ClipId, true, cancellationToken: token);
        };
        ClipProcessing.Releasing += release;
        try
        {
            var results = new List<LibraryIndex.RemuxResult>();
            await foreach (var result in f.Index.RemuxBatchAsync(f.Plan, f.Catalog, () => f.Settings, jobs, default)) results.Add(result);
            Assert.True(results.Single().Output != null, results.Single().Error);
            Assert.True((await f.Index.GetAnnotationsAsync(f.Plan.Eligible.Single().ClipId)).Favorite);
        }
        finally
        {
            ClipProcessing.Releasing -= release;
            await jobs.StopAsync();
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_clip_that_will_not_close_is_left_as_it_was(bool automatic)
    {
        var f = await Fixture();
        var jobs = new MediaJobs(MediaOwnership.Current, () => 1);
        int asked = 0, postponed = 0;
        Func<string, CancellationToken, Task> release = (path, _) =>
        {
            if (!string.Equals(path, f.Source, StringComparison.OrdinalIgnoreCase)) return Task.CompletedTask;
            asked++;
            throw new ClipProcessing.StillOpenException();
        };
        ClipProcessing.Releasing += release;
        try
        {
            var results = new List<LibraryIndex.RemuxResult>();
            await foreach (var result in f.Index.RemuxBatchAsync(f.Plan, f.Catalog, () => f.Settings, jobs, default,
                beginAutomaticCommit: automatic ? () => { } : null, clipStillOpen: () => postponed++)) results.Add(result);
            Assert.Equal(1, asked);
            Assert.Null(results.Single().Output);
            Assert.Equal(automatic ? 1 : 0, postponed);
            if (!automatic) Assert.Contains("still open", results.Single().Error);
            Assert.True(File.Exists(f.Source));
            Assert.False(File.Exists(Path.ChangeExtension(f.Source, ".mp4")));
            Assert.False(ClipProcessing.IsClaimed(f.Source));
        }
        finally
        {
            ClipProcessing.Releasing -= release;
            await jobs.StopAsync();
        }
    }

    [Theory]
    // Clicked while converting, and again at the moment viewers let go, on a one-slot and a two-slot queue.
    [InlineData(1, false)]
    [InlineData(2, false)]
    [InlineData(1, true)]
    [InlineData(2, true)]
    public async Task A_share_of_the_converting_clip_finishes_and_so_does_the_conversion(int slots, bool atSwap)
    {
        var f = await Fixture();
        string source = f.Source;
        var (index, catalog, settings, plan) = (f.Index, f.Catalog, f.Settings, f.Plan);
        var jobs = new MediaJobs(MediaOwnership.Current, () => slots);
        Task<MediaJobView>? share = null;
        string? replacement = null;
        bool convertedBeforeRelease = false;
        void Share() => share ??= ClipSharing.SubmitShare(source, new SharingProfile(Guid.NewGuid(), "swap", 10), null, jobs).Completion;
        Func<string, CancellationToken, Task> release = (path, _) =>
        {
            if (!string.Equals(path, source, StringComparison.OrdinalIgnoreCase)) return Task.CompletedTask;
            // Viewers are only asked to let go once the MP4 is already made.
            convertedBeforeRelease = jobs.Snapshot().Any(j => j.State == MediaJobState.Validating);
            if (atSwap) Share();
            return Task.CompletedTask;
        };
        void Settled(string path, string? output)
        {
            if (string.Equals(path, source, StringComparison.OrdinalIgnoreCase)) replacement = output;
        }
        ClipProcessing.Releasing += release;
        ClipProcessing.Settled += Settled;
        try
        {
            var running = Task.Run(async () =>
            {
                var results = new List<LibraryIndex.RemuxResult>();
                await foreach (var result in index.RemuxBatchAsync(plan, catalog, () => settings, jobs, default)) results.Add(result);
                return results.Single();
            });
            if (!atSwap)
            {
                while (jobs.Snapshot().Length == 0 && !running.IsCompleted) await Task.Delay(5);
                Share();
            }
            var converted = await running.WaitAsync(TimeSpan.FromMinutes(2));
            var shared = await share!.WaitAsync(TimeSpan.FromMinutes(2));

            Assert.True(converted.Output != null, converted.Error);
            Assert.True(shared.State == MediaJobState.Completed, shared.Message);
            Assert.True(convertedBeforeRelease);
            Assert.Equal(converted.Output, replacement);
            Assert.False(File.Exists(source));
        }
        finally
        {
            ClipProcessing.Releasing -= release;
            ClipProcessing.Settled -= Settled;
            await jobs.StopAsync();
        }
    }
}
