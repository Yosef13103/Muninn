using QuickClip.Library;
using QuickClip.Media;
using QuickClip.NativeUi;

namespace QuickClip.Tests;

public sealed class RemuxResultTests
{
    private static LibraryIndex.RemuxCandidate Candidate(string name = "recording")
    {
        string source = @"C:\scratch\" + name + ".mkv";
        var media = new MediaRemux.Candidate(new(source, new(1, 2, 100, "source-identity")),
            Path.ChangeExtension(source, ".mp4"), new MediaInfo { Path = source });
        return new(Guid.NewGuid(), 1, media, "fixture-hash");
    }

    private static MediaJobView Job(LibraryIndex.RemuxCandidate item, MediaJobState state, string? message,
        bool verified = true) => new(Guid.NewGuid(), "Remux recording", false, state, null,
            TimeSpan.Zero, null, item.Media.Destination, message, false)
        {
            VerifiedOutput = verified ? new(item.Media.Destination, new(3, 4, 80, "output-identity")) : null,
            CanReveal = verified && state == MediaJobState.Completed
        };

    [Theory]
    [InlineData(null)]
    [InlineData("Publication completed with a recovery warning.")]
    public void Verified_completion_keeps_publication_warning_out_of_failures(string? warning)
    {
        var item = Candidate();
        var result = LibraryIndex.RemuxJobResult(item, Job(item, MediaJobState.Completed, warning));
        var outcome = NativeLibrarySession.RemuxOutcome.Create(new([item], []), [result], false, false);
        Assert.Equal(LibraryIndex.RemuxStatus.Completed, result.Status);
        Assert.Equal(item.Media.Destination, result.Output);
        Assert.Null(result.Error);
        Assert.Equal(warning, result.Warning);
        Assert.Equal(1, outcome.Published);
        Assert.Equal(warning == null ? 0 : 1, outcome.Warnings);
        Assert.Equal(0, outcome.Count(LibraryIndex.RemuxStatus.Failed));
        Assert.True(outcome.IndexChanged);
        Assert.Contains("Source: " + item.Media.Source.Path, outcome.Details);
        Assert.Contains("Output: " + item.Media.Destination, outcome.Details);
        if (warning != null) Assert.Contains("Warning: " + warning, outcome.Details);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Completed_job_without_verified_output_is_never_success(bool hasOutputPath)
    {
        var item = Candidate();
        var job = Job(item, MediaJobState.Completed, "Output unavailable for verification.", verified: false)
            with { Output = hasOutputPath ? item.Media.Destination : null };
        var result = LibraryIndex.RemuxJobResult(item, job);
        var outcome = NativeLibrarySession.RemuxOutcome.Create(new([item], []), [result], false, false);
        Assert.Equal(LibraryIndex.RemuxStatus.OutputUnavailable, result.Status);
        Assert.Null(result.Output);
        Assert.NotNull(result.Error);
        Assert.Null(result.Warning);
        Assert.True(result.IndexChanged);
        Assert.True(outcome.IndexChanged);
        Assert.Equal(0, outcome.Published);
        Assert.Contains("Destination (not verified): " + item.Media.Destination, outcome.Details);
    }

    [Fact]
    public void Completion_identity_must_match_both_the_actual_output_and_planned_destination()
    {
        var item = Candidate();
        var job = Job(item, MediaJobState.Completed, null);
        foreach (var invalid in new[]
        {
            job with { Output = @"C:\scratch\another.mp4" },
            job with { VerifiedOutput = job.VerifiedOutput! with { Path = @"C:\scratch\another.mp4" } },
            job with { VerifiedOutput = job.VerifiedOutput! with { Stamp = default } }
        })
        {
            var result = LibraryIndex.RemuxJobResult(item, invalid);
            Assert.Equal(LibraryIndex.RemuxStatus.OutputUnavailable, result.Status);
            Assert.Null(result.Output);
            Assert.NotNull(result.Error);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Failed_and_cancelled_jobs_remain_distinct(bool cancelled)
    {
        var state = cancelled ? MediaJobState.Cancelled : MediaJobState.Failed;
        var expected = cancelled ? LibraryIndex.RemuxStatus.Cancelled : LibraryIndex.RemuxStatus.Failed;
        var item = Candidate();
        var result = LibraryIndex.RemuxJobResult(item, Job(item, state, "Actual terminal reason.", verified: false));
        var outcome = NativeLibrarySession.RemuxOutcome.Create(new([item], []), [result], false, false);
        Assert.Equal(expected, result.Status);
        Assert.Equal("Actual terminal reason.", result.Error);
        Assert.Null(result.Output);
        Assert.Null(result.Warning);
        Assert.False(result.IndexChanged);
        Assert.Equal(0, outcome.Published);
        Assert.Equal(state == MediaJobState.Cancelled, outcome.Cancelled);
    }

    [Fact]
    public void All_preflight_rejections_keep_each_source_destination_and_reason()
    {
        MediaRemux.Rejected[] rejected = [new(@"C:\scratch\first.mkv", "MP4 name is reserved."),
            new(@"C:\scratch\second.mkv", "Registered replay proof is unavailable.")];
        var outcome = NativeLibrarySession.RemuxOutcome.Create(new([], rejected), [], false, false);
        Assert.Equal(2, outcome.Count(LibraryIndex.RemuxStatus.Rejected));
        Assert.Equal(0, outcome.Published);
        Assert.False(outcome.IndexChanged);
        foreach (var item in rejected)
        {
            Assert.Contains("Source: " + item.Path, outcome.Details);
            Assert.Contains("Destination (not verified): " + Path.ChangeExtension(item.Path, ".mp4"), outcome.Details);
            Assert.Contains("Reason: " + item.Reason, outcome.Details);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Unstarted_candidates_are_not_failures_when_cancelled_or_recovery_blocks_admission(bool recovery)
    {
        var first = Candidate("first"); var next = Candidate("next");
        var result = LibraryIndex.RemuxJobResult(first, Job(first, MediaJobState.Completed, "Publication warning."))
            with { RecoveryPending = recovery };
        var outcome = NativeLibrarySession.RemuxOutcome.Create(new([first, next], []), [result], !recovery, recovery);
        Assert.Equal(1, outcome.Published);
        Assert.Equal(1, outcome.Warnings);
        Assert.Equal(0, outcome.Count(LibraryIndex.RemuxStatus.Failed));
        var unstarted = Assert.Single(outcome.Results, item => item.Status == LibraryIndex.RemuxStatus.NotStarted);
        Assert.Equal(next.Media.Source.Path, unstarted.Source);
        Assert.Equal(next.Media.Destination, unstarted.Destination);
        Assert.Contains(recovery ? "recovery" : "cancelled", unstarted.Error!);
        Assert.Equal(recovery, outcome.RecoveryPending);
        Assert.Equal(!recovery, outcome.Cancelled);
    }

    [Fact]
    public async Task Precancelled_batch_reports_every_candidate_unstarted_without_jobs_or_database_access()
    {
        var first = Candidate("first"); var next = Candidate("next");
        var index = new LibraryIndex(@"C:\scratch\never-opened.sqlite3");
        var jobs = new MediaJobs(new MediaOwnership(), () => 1);
        using var cancellation = new CancellationTokenSource(); cancellation.Cancel();
        var results = new List<LibraryIndex.RemuxResult>();
        // These services must not be touched when no candidate was admitted.
        await foreach (var result in index.RemuxBatchAsync(new([first, next], []), null!,
            () => throw new InvalidOperationException("Settings must not be read."), jobs, cancellation.Token))
            results.Add(result);
        Assert.Equal(2, results.Count);
        Assert.All(results, item => Assert.Equal(LibraryIndex.RemuxStatus.NotStarted, item.Status));
        Assert.Empty(jobs.Snapshot());
        await jobs.StopAsync();
    }

    [Fact]
    public async Task Pending_recovery_blocks_first_candidate_and_leaves_remaining_candidates_unstarted()
    {
        var temp = Directory.CreateTempSubdirectory("remux-pending-");
        var jobs = new MediaJobs(new MediaOwnership(), () => 1);
        try
        {
            string database = Path.Combine(temp.FullName, "unused.sqlite3");
            // An existing intent must block admission without parsing or changing it.
            string journal = database + ".replay-storage.json";
            File.WriteAllText(journal, "fixture pending intent");
            var index = new LibraryIndex(database);
            var first = Candidate("first"); var next = Candidate("next");
            var plan = new LibraryIndex.RemuxPlan([first, next], []);
            var results = new List<LibraryIndex.RemuxResult>();
            await foreach (var result in index.RemuxBatchAsync(plan, null!,
                () => throw new InvalidOperationException("Settings must not be read."), jobs, default))
                results.Add(result);
            Assert.Equal(2, results.Count);
            Assert.Equal(LibraryIndex.RemuxStatus.Blocked, results[0].Status);
            Assert.True(results[0].RecoveryPending);
            Assert.Null(results[0].Output);
            Assert.Equal(LibraryIndex.RemuxStatus.NotStarted, results[1].Status);
            Assert.Contains("recovery", results[1].Error!);
            var outcome = NativeLibrarySession.RemuxOutcome.Create(plan, results, false, false);
            Assert.True(outcome.RecoveryPending);
            Assert.True(outcome.IndexChanged);
            Assert.Equal(0, outcome.Published);
            Assert.Equal(0, outcome.Count(LibraryIndex.RemuxStatus.Failed));
            Assert.Empty(jobs.Snapshot());
            Assert.False(File.Exists(database));
            Assert.Equal("fixture pending intent", File.ReadAllText(journal));
        }
        finally { await jobs.StopAsync(); temp.Delete(true); }
    }
}
