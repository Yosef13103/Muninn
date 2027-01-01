using Muninn.Gallery;
using Muninn.Library;
using Muninn.Media;
using Muninn.Recording;
using Xunit.Abstractions;

namespace Muninn.Tests;

/// <summary>
/// Owner report: Media jobs showed "Replace" completed to Desktop__….mkv and a separate "Remux" of the same
/// MKV failed with the generic "Could not process this media…" text. These fixtures replay that sequence on
/// disposable media (never owner media) and record exactly what the remux job reports.
/// </summary>
[Collection("media")]
public sealed class RemuxAfterReplacementTests(MediaFixture media, ITestOutputHelper output)
{
    private const string Generic = "Could not process this media. Check the source and available disk space.";

    private async Task<(string Root, string Source, LibraryIndex Index, Guid RootId, ReplaySegmentCatalog Catalog, AppSettings Settings, string Journal)> Fixture()
    {
        string name = Guid.NewGuid().ToString("N")[..8];
        string root = Directory.CreateDirectory(media.Out("remux-replaced-" + name)).FullName;
        string folder = Directory.CreateDirectory(Path.Combine(root, "Desktop")).FullName;
        string source = Path.Combine(folder, "Desktop__2026-12-19-00-29-03.mkv");
        await MediaFixture.WriteRemuxMkvAsync(source);
        ClipDetailsStore.Write(source, new(DateTimeOffset.UnixEpoch.AddDays(7), "Desktop", "Original") { RecordingSessionId = Guid.NewGuid(), RecordedDurationSeconds = 1 });
        var index = new LibraryIndex(media.Out(name + ".sqlite3"), Path.Combine(AppProfile.LocalDirectory, "clip-details"));
        var rootId = await index.RegisterRootAsync(root);
        await index.ReconcileAsync(rootId);
        return (root, source, index, rootId, new(media.Out(name + "-proof.sqlite3")), new() { ClipsFolder = root }, media.Out(name + "-replacements"));
    }

    // A completed editor replacement of the same path, exactly as the job's Replace step performs it.
    private static async Task ReplaceAsync(string source, string journal, string? clipsFolder, LibraryIndex index, Guid rootId)
    {
        var replacement = clipsFolder == null ? new EditorReplacement(journal) : new EditorReplacement(journal, _ => EditorReplacement.PrepareStorage(clipsFolder));
        string directory = clipsFolder == null ? Path.GetDirectoryName(source)! : replacement.StagingDirectory(source);
        string stage = Path.Combine(directory, ".muninn-tmp-" + Guid.NewGuid().ToString("N") + ".mkv");
        await MediaFixture.WriteRemuxMkvAsync(stage);
        var details = new ClipDetails(DateTimeOffset.UnixEpoch.AddDays(7), "Desktop", "Original");
        replacement.Commit(MediaSource.Capture(source), source, stage, details, details with { Title = "Edited" }, default);
        await index.ReconcileAsync(rootId);
    }

    private async Task<(LibraryIndex.RemuxResult Result, MediaJobView? Job)> RemuxAsync(LibraryIndex.RemuxPlan plan, ReplaySegmentCatalog catalog, AppSettings settings, LibraryIndex index)
    {
        var jobs = new MediaJobs(MediaOwnership.Current, () => 1);
        try
        {
            var results = new List<LibraryIndex.RemuxResult>();
            await foreach (var result in index.RemuxBatchAsync(plan, catalog, () => settings, jobs, default)) results.Add(result);
            var job = jobs.Snapshot().SingleOrDefault();
            output.WriteLine($"remux: state={job?.State} message='{job?.Message}' error='{results.Single().Error}' output='{Path.GetFileName(results.Single().Output)}'");
            return (results.Single(), job);
        }
        finally { await jobs.StopAsync(); }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Remux_after_a_completed_replacement_of_the_same_mkv_succeeds_or_names_its_reason(bool managed)
    {
        var f = await Fixture();
        await ReplaceAsync(f.Source, f.Journal, managed ? f.Root : null, f.Index, f.RootId);
        var plan = await f.Index.PlanRemuxAsync(f.Catalog, () => f.Settings, null, default);
        output.WriteLine($"plan: eligible={plan.Eligible.Length} rejected={string.Join(" | ", plan.Rejected.Select(r => r.Reason))}");
        var item = Assert.Single(plan.Eligible);
        var (result, job) = await RemuxAsync(plan, f.Catalog, f.Settings, f.Index);
        Assert.NotEqual(Generic, job!.Message);
        Assert.True(result.Output != null, result.Error);
        Assert.Equal(Path.ChangeExtension(f.Source, ".mp4"), result.Output);
        _ = item;
    }

    // Owner report: a saved replay edited with "Replace original" could no longer be converted,
    // because the old file's proof was still registered for the path.
    [Fact]
    public async Task A_replay_replaced_by_an_edit_still_converts_to_mp4()
    {
        var f = await Fixture();
        string master = media.Out("replaced-replay-" + Guid.NewGuid().ToString("N")[..8] + ".mp4");
        await MediaFixture.Run(new[] { "-f", "lavfi", "-i", "testsrc2=size=96x64:rate=30:duration=3", "-c:v", "libx264",
            "-g", "30", "-sc_threshold", "0", "-bf", "0", "-threads", "2", "-video_track_timescale", "30", master });
        File.Delete(f.Source);
        string proof = f.Catalog.ReserveProofPath();
        var span = ReplayOverlapMediaTests.Snapshot(master, f.Source, 0, 2_966_667, proofPath: proof);
        var saved = new ReplaySaveReceipt(f.Source, "Desktop", Guid.NewGuid(), 5, null, TimeSpan.Zero,
            TimeSpan.FromTicks(span.First * 10), TimeSpan.FromTicks(span.Last * 10), 17, 17,
            DateTimeOffset.UnixEpoch.AddTicks(span.First * 10), []) { VideoOutput = new(96, 64, 30) };
        Assert.NotNull(f.Catalog.Register(saved, MediaSource.Capture(proof), MediaSource.Capture(f.Source).Stamp, standard: true));
        await f.Index.ReconcileAsync(f.RootId);

        await ReplaceAsync(f.Source, f.Journal, f.Root, f.Index, f.RootId);

        var plan = await f.Index.PlanRemuxAsync(f.Catalog, () => f.Settings, null, default);
        Assert.Empty(plan.Rejected);
        Assert.Null(Assert.Single(plan.Eligible).Proof);
        var (result, _) = await RemuxAsync(plan, f.Catalog, f.Settings, f.Index);
        Assert.True(result.Output != null, result.Error);
        Assert.True(File.Exists(proof));
    }

    [Fact]
    public async Task Remux_planned_before_a_replacement_of_the_same_mkv_fails_with_a_specific_reason_and_keeps_the_edit()
    {
        var f = await Fixture();
        var plan = await f.Index.PlanRemuxAsync(f.Catalog, () => f.Settings, null, default);
        Assert.Single(plan.Eligible);
        await ReplaceAsync(f.Source, f.Journal, f.Root, f.Index, f.RootId);
        string edited = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(f.Source)));
        var (result, job) = await RemuxAsync(plan, f.Catalog, f.Settings, f.Index);
        // Refused before queueing (no job) or failed as a job: either way with a specific reason.
        Assert.True(job == null || job.State == MediaJobState.Failed);
        Assert.NotEqual(Generic, job?.Message ?? result.Error);
        Assert.False(string.IsNullOrWhiteSpace(result.Error));
        Assert.Null(result.Output);
        Assert.Equal(edited, Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(f.Source))));
        Assert.False(File.Exists(Path.ChangeExtension(f.Source, ".mp4")));
    }
}
