using Muninn.Gallery;
using Muninn.Library;
using Muninn.Media;
using Muninn.Recording;

namespace Muninn.Tests;

public sealed class ReplayAdmissionOrderTests
{
    private sealed class FakeQueue : IReplayAdmissionQueue
    {
        internal List<string> Calls { get; } = [];
        public long Version { get; set; } = 7;
        public void SavedStandard(Guid session, MediaSource media, ClipDetails details, ReplayOverlapMode mode,
            int limit, string root, long version, CancellationToken cancellation, bool desktop, Guid diagnosticId,
            Task<MediaSource?>? placement, bool discord) =>
            Calls.Add($"save:{session}:{Path.GetFileName(media.Path)}:{mode}:{limit}:{version}:{cancellation.CanBeCanceled}");
        public void Break(Guid session, long version) => Calls.Add($"break:{session}:{version}");
        public void End(Guid session) => Calls.Add($"end:{session}");
        public void Abort(Guid session) => Calls.Add($"abort:{session}");
        public void Advance(ReplayFrontier frontier) => Calls.Add($"frontier:{frontier.RetainedStartUs}");
        public List<string> ClosedClips { get; } = [];
        public void Closed(Guid session, MediaSource media, Task<MediaSource?>? placement) => ClosedClips.Add(media.Path);
    }

    private static ReplayAdmissionOrder.Boundary Boundary(Guid session, long generation = 1,
        ReplayOverlapMode mode = ReplayOverlapMode.CombineAfterRecording, bool indexed = true, long version = 7) =>
        new(session, generation, mode, 120, @"C:\clips", version, indexed);

    private static MediaSource Media(string name) => new(@"C:\clips\" + name, default!);
    private static ClipDetails Details(Guid session) => new(DateTimeOffset.UnixEpoch, "Game") { RecordingSessionId = session };

    [Theory]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public void A_published_clip_that_nothing_can_join_closes_with_what_the_recorder_verified(
        bool combining, bool indexed)
    {
        var mode = combining ? ReplayOverlapMode.CombineAfterRecording : ReplayOverlapMode.Separate;
        var session = Guid.NewGuid();
        var folder = Directory.CreateTempSubdirectory("muninn-closed-");
        try
        {
            string path = Path.Combine(folder.FullName, "clip.mkv");
            File.WriteAllBytes(path, [1, 2, 3, 4]);
            ClipDetailsStore.Write(path, Details(session));
            // The recorder hands over exactly this, whatever the mode.
            var verified = Recorder.VerifyAdmission(path, session);
            Assert.NotNull(verified);
            var queue = new ReplayAutoConsolidation(() => throw new InvalidOperationException(), () => new AppSettings());
            var order = new ReplayAdmissionOrder(queue);
            Assert.False(order.Saved(Boundary(session, mode: mode, indexed: indexed, version: queue.Version),
                true, verified, Details(session)));
            Assert.True(queue.IsClosedClip(verified));
        }
        finally { folder.Delete(true); }
    }

    [Theory]
    [InlineData(false, true, false, false)]
    [InlineData(true, true, false, true)]
    [InlineData(true, false, false, false)]
    [InlineData(false, false, true, true)]
    public void Desktop_publication_does_not_require_another_fresh_frame(bool published, bool desktop, bool fresh, bool expected)
    {
        int calls = 0;
        Assert.Equal(expected, Recorder.DesktopReplayEpochAdmissible(published, desktop, () => { calls++; return fresh; }));
        Assert.Equal(published && desktop ? 0 : 1, calls);
    }

    [Fact]
    public void Ordered_saves_break_and_end_are_enqueued_once_in_session_order()
    {
        var queue = new FakeQueue();
        var order = new ReplayAdmissionOrder(queue);
        var session = Guid.NewGuid();
        Assert.True(order.Saved(Boundary(session), true, Media("a.mkv"), Details(session)));
        order.Refused(Boundary(session), true);
        Assert.True(order.Saved(Boundary(session), true, Media("b.mkv"), Details(session)));
        order.Ended(session, stopped: true);
        order.Ended(session, stopped: true);
        Assert.Equal(new[] {
            $"save:{session}:a.mkv:CombineAfterRecording:120:7:False",
            $"break:{session}:7",
            $"save:{session}:b.mkv:CombineAfterRecording:120:7:False",
            $"end:{session}" }, queue.Calls);
    }

    [Fact]
    public void Discord_frontier_follows_save_admission_and_rejects_stale_samples()
    {
        var queue = new FakeQueue();
        var order = new ReplayAdmissionOrder(queue);
        var session = Guid.NewGuid();
        var request = Boundary(session) with { Discord = true };
        var frontier = new ReplayFrontier(session, 17, 100);
        Assert.False(order.Advance(frontier));
        Assert.True(order.Saved(request, true, Media("a.mkv"), Details(session)));
        order.RegisterPending(request);
        Assert.False(order.Advance(frontier));
        order.SettlePending(request);
        Assert.True(order.Advance(frontier));
        Assert.False(order.Advance(frontier with { RetainedStartUs = 99 }));
        Assert.False(order.Advance(frontier with { Epoch = 16, RetainedStartUs = 101 }));
        order.Ended(session, stopped: true);
        Assert.False(order.Advance(frontier with { RetainedStartUs = 101 }));
        Assert.Equal("frontier:100", queue.Calls[1]);
        Assert.Equal($"end:{session}", queue.Calls[2]);
    }

    [Fact]
    public void Separate_default_and_unindexed_sessions_never_touch_the_queue()
    {
        var queue = new FakeQueue();
        var order = new ReplayAdmissionOrder(queue);
        var session = Guid.NewGuid();
        Assert.False(order.Saved(Boundary(session, mode: ReplayOverlapMode.Separate), true, null, Details(session)));
        Assert.False(order.Saved(Boundary(session, indexed: false), true, Media("a.mkv"), Details(session)));
        Assert.False(order.Saved(Boundary(session, mode: ReplayOverlapMode.CombineAfterRecording, indexed: false), true, Media("b.mkv"), Details(session)));
        order.Refused(Boundary(session), true);
        order.Ended(session, stopped: true);
        Assert.Empty(queue.Calls);
    }

    [Fact]
    public void Captured_mode_change_mid_session_breaks_instead_of_reinterpreting()
    {
        var queue = new FakeQueue();
        var order = new ReplayAdmissionOrder(queue);
        var session = Guid.NewGuid();
        order.Saved(Boundary(session), true, Media("a.mkv"), Details(session));
        Assert.False(order.Saved(Boundary(session, mode: ReplayOverlapMode.Separate, version: 9), true, Media("b.mkv"), Details(session)));
        Assert.Equal($"break:{session}:9", queue.Calls[^1]);
    }

    [Fact]
    public void Stale_generation_or_save_racing_stop_stays_durable_and_independent()
    {
        var queue = new FakeQueue();
        var order = new ReplayAdmissionOrder(queue);
        var session = Guid.NewGuid();
        order.Saved(Boundary(session), true, Media("a.mkv"), Details(session));
        // The stop moved the generation under the gate; the racing save sees itself inactive.
        order.Ended(session, stopped: true);
        Assert.False(order.Saved(Boundary(session), false, Media("b.mkv"), Details(session)));
        // Even a caller mistake cannot enqueue after End for the ended session.
        Assert.False(order.Saved(Boundary(session), true, Media("c.mkv"), Details(session)));
        order.Refused(Boundary(session), true);
        Assert.Equal(new[] { $"save:{session}:a.mkv:CombineAfterRecording:120:7:False", $"end:{session}" }, queue.Calls);
    }

    [Theory]
    [InlineData("metadata")]
    [InlineData("identity")]
    [InlineData("foreign session")]
    public void Failed_metadata_or_admission_breaks_the_live_session_without_failing_the_save(string failure)
    {
        var queue = new FakeQueue();
        var order = new ReplayAdmissionOrder(queue);
        var session = Guid.NewGuid();
        order.Saved(Boundary(session), true, Media("a.mkv"), Details(session));
        Assert.False(failure switch
        {
            "metadata" => order.Saved(Boundary(session), true, Media("b.mkv"), null),
            "identity" => order.Saved(Boundary(session), true, null, Details(session)),
            _ => order.Saved(Boundary(session), true, Media("b.mkv"), Details(Guid.NewGuid())),
        });
        Assert.Equal($"break:{session}:7", queue.Calls[^1]);
        Assert.Equal(2, queue.Calls.Count);
    }

    [Fact]
    public void Failed_native_stop_aborts_instead_of_ending()
    {
        var queue = new FakeQueue();
        var order = new ReplayAdmissionOrder(queue);
        var session = Guid.NewGuid();
        order.Saved(Boundary(session), true, Media("a.mkv"), Details(session));
        order.Ended(session, stopped: false);
        order.Ended(session, stopped: true);
        Assert.Equal($"abort:{session}", queue.Calls[^1]);
        Assert.DoesNotContain(queue.Calls, call => call.StartsWith("end:", StringComparison.Ordinal));
    }

    [Fact]
    public void Two_sessions_never_receive_each_others_break_or_end()
    {
        var queue = new FakeQueue();
        var order = new ReplayAdmissionOrder(queue);
        Guid first = Guid.NewGuid(), second = Guid.NewGuid();
        order.Saved(Boundary(first), true, Media("a.mkv"), Details(first));
        order.Ended(first, stopped: true);
        // A late failure of the first session's save must not break the second.
        order.Saved(Boundary(second, generation: 2), true, Media("b.mkv"), Details(second));
        order.Refused(Boundary(first), true);
        order.Ended(first, stopped: false);
        order.Ended(second, stopped: true);
        Assert.Equal(new[] {
            $"save:{first}:a.mkv:CombineAfterRecording:120:7:False",
            $"end:{first}",
            $"save:{second}:b.mkv:CombineAfterRecording:120:7:False",
            $"end:{second}" }, queue.Calls);
    }

    [Fact]
    public void Ordinary_stop_drains_only_registered_exact_snapshot_ids_before_end()
    {
        var queue = new FakeQueue();
        var order = new ReplayAdmissionOrder(queue);
        var session = Guid.NewGuid();
        var first = Boundary(session);
        var pending = Boundary(session);
        var refused = Boundary(session);
        Assert.True(order.Saved(first, true, Media("a.mkv"), Details(session)));
        order.RegisterPending(pending);
        order.RegisterPending(refused);
        order.Ended(session, stopped: true, drainPending: true);
        Assert.Single(queue.Calls);
        Assert.False(order.Saved(Boundary(session), true, Media("foreign.mkv"), Details(session)));
        Assert.True(order.Saved(pending, true, Media("b.mkv"), Details(session)));
        order.SettlePending(pending);
        Assert.Equal(2, queue.Calls.Count);
        order.Refused(refused, true);
        order.SettlePending(refused);
        Assert.Equal(new[] {
            $"save:{session}:a.mkv:CombineAfterRecording:120:7:False",
            $"save:{session}:b.mkv:CombineAfterRecording:120:7:False",
            $"break:{session}:7", $"end:{session}" }, queue.Calls);
        Assert.False(order.Saved(pending, true, Media("late.mkv"), Details(session)));
    }

    [Fact]
    public void Failed_stop_never_drains_pending_snapshots_into_automatic_combination()
    {
        var queue = new FakeQueue();
        var order = new ReplayAdmissionOrder(queue);
        var session = Guid.NewGuid();
        var pending = Boundary(session);
        Assert.True(order.Saved(Boundary(session), true, Media("a.mkv"), Details(session)));
        order.RegisterPending(pending);
        order.Ended(session, stopped: false, drainPending: true);
        Assert.False(order.Saved(pending, true, Media("b.mkv"), Details(session)));
        order.SettlePending(pending);
        Assert.Equal($"abort:{session}", queue.Calls[^1]);
        Assert.Equal(2, queue.Calls.Count);
    }

    [Fact]
    public async Task Shutdown_auto_join_deadline_does_not_abandon_pending_core_save()
    {
        var queue = new ReplayAutoConsolidation(
            () => throw new InvalidOperationException("service"), () => throw new InvalidOperationException("settings"));
        var save = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var finish = queue.FinishAsync(save.Task);
        try
        {
            await Task.Delay(3200);
            Assert.False(finish.IsCompleted);
        }
        finally { save.TrySetResult(); }
        await finish.WaitAsync(TimeSpan.FromSeconds(5));
    }

    [Fact]
    public async Task Queue_abort_and_end_for_idle_sessions_never_touch_service_or_settings()
    {
        var queue = new ReplayAutoConsolidation(
            () => throw new InvalidOperationException("service"), () => throw new InvalidOperationException("settings"));
        var session = Guid.NewGuid();
        queue.Break(session, queue.Version);
        queue.Abort(session);
        queue.End(session);
        queue.Abort(Guid.Empty);
        await queue.WhenIdle();
    }
}

// The diagnostics export changes process-wide logging, shared with WebThumbnailTests and LogTests.
[Collection("media")]
public sealed class ReplayAutoConsolidationTests(WaveBContinuityFixture fixture, Xunit.Abstractions.ITestOutputHelper evidence) : IClassFixture<WaveBContinuityFixture>
{
    private static int _runId;

    [Fact]
    public async Task Rapid_saves_publish_one_verified_union_and_Undo_restores_originals()
    {
        var run = await NewRunAsync(ReplayOverlapMode.CombineAfterRecording);
        var a = run.Save(0, 2);
        var b = run.Save(1, 3);
        var c = run.Save(2, 4);
        var draft = new ClipEditDraft(0, 1, 0.5, false, [], null);
        var playback = SharedReplayManifest.Read(a.Media.Path).OpenMpvEdl(a.Media.Path, run.Settings);
        using var originalLease = playback.Sources;

        var results = new List<string>();
        var releases = new List<Task>();
        int flushes = 0;
        run.Queue.ReleaseViewersAsync = async (clips, token) =>
        {
            if (flushes++ == 0)
            {
                Assert.Contains(a.Media, clips);
                await run.Index.SaveEditDraftAsync(a.Media.Path, a.Media.Stamp, null, draft, token);
                releases.Add(ReleaseAsync(originalLease));
            }

            return true;
        };
        run.Queue.Combined += results.Add;
        run.Send(a);
        run.Send(b);
        run.Send(c);

        await run.Queue.WhenIdle();
        Assert.Equal(3, (await run.Index.ReadGalleryAsync(null, null)).Count);
        Assert.Empty(results);
        run.Queue.End(run.Session);

        await run.Queue.WhenIdle();
        await Task.WhenAll(releases);
        Assert.Single(results);
        Assert.Equal(results.Count, flushes);
        var union = Assert.Single(await run.Index.ReadGalleryAsync(null, null));
        Assert.Equal(results[^1], union.Path);
        Assert.Equal(3.96, union.Duration);
        var packed = SharedReplayManifest.Read(union.Path).ResolveSources(union.Path, run.Settings).Single();
        await fixture.AssertPackedContinuityAsync(packed.Path, run.Master, 3_960_000);

        var originalRows = await run.Index.ReadReplayRowsAsync([a.Media.Path, b.Media.Path, c.Media.Path], default);
        var reopened = new LibraryIndex(run.Database);
        Assert.Equal(union.Details.IndexId, Assert.Single(await reopened.ReadGalleryAsync(null, null)).Details.IndexId);
        Assert.True(await reopened.UndoReplayUnionAsync(run.Settings, default));

        Assert.Equal(originalRows.Values.Select(row => row.Details.IndexId).Order(),
            (await reopened.ReadGalleryAsync(null, null)).Select(row => row.Details.IndexId).Order());
        Assert.Equal(draft.Serialize(), (await reopened.ReadEditDraftAsync(a.Media.Path, a.Media.Stamp))?.Payload);
        foreach (var original in new[] { a, b, c }) original.Media.Verify();


        static async Task ReleaseAsync(IDisposable lease)
        {
            await Task.Delay(100);
            lease.Dispose();
        }
    }

    [Theory]
    [InlineData("viewer refused")]
    [InlineData("viewer retained lease")]
    [InlineData("external move")]
    [InlineData("external delete")]
    [InlineData("missing proof")]
    [InlineData("low disk")]
    [InlineData("internal delete")]
    [InlineData("save cancelled")]
    [InlineData("different epoch")]
    [InlineData("different session")]
    [InlineData("missing AAC history")]
    [InlineData("restart")]
    public async Task Unsafe_previous_clip_leaves_new_save_independent(string scenario)
    {
        bool diskChecked = false;
        var run = await NewRunAsync(ReplayOverlapMode.CombineAfterRecording, scenario == "low disk" ?
            (_, _) =>
            {
                diskChecked = true;
                throw new IOException("Synthetic insufficient disk space.");
            } : null);
        bool missingHistory = scenario == "missing AAC history";
        var a = missingHistory ? run.Save(1, 3, removeHistory: true) : run.Save(0, 2);
        var source = missingHistory ? MediaSource.Capture(a.Manifest.VerifiedPaths(run.Settings.ClipsFolder).Single()) : null;
        run.Send(a);
        await run.Queue.WhenIdle();
        using var lease = scenario == "viewer retained lease"
            ? SharedReplayManifest.Read(a.Media.Path).OpenMpvEdl(a.Media.Path, run.Settings).Sources : null;
        using var cancellation = new CancellationTokenSource();
        run.Queue.ReleaseViewersAsync = (_, _) =>
        {
            if (scenario == "save cancelled") cancellation.Cancel();
            return Task.FromResult(scenario != "viewer refused");
        };
        string? moved = null;
        if (scenario == "external move")
        {
            moved = a.Media.Path + ".moved";
            File.Move(a.Media.Path, moved);
        }
        if (scenario == "external delete") File.Delete(a.Media.Path);
        if (scenario == "missing proof")
            File.Delete(SharedReplayStore.ProofPath(a.Manifest.VerifiedPaths(run.Settings.ClipsFolder).Single()));
        if (scenario == "internal delete")
            run.Queue.Invalidate([a.Media.Path]); // File still exists, just as it can after Undo.
        var next = missingHistory ? run.Save(2, 4) :
            run.Save(1, 3, scenario == "different epoch" ? 18 : 17,
                scenario == "different session" ? Guid.NewGuid() : null);
        var nextSources = missingHistory ?
            next.Manifest.VerifiedPaths(run.Settings.ClipsFolder).Select(MediaSource.Capture).ToArray() : [];
        var queue = scenario == "restart" ? run.NewQueue() : run.Queue;
        int separated = 0;
        queue.LeftSeparate += () => separated++;
        queue.Saved(next with { Cancellation = cancellation.Token }, queue.Version);
        queue.End(run.Session);
        await queue.WhenIdle();
        // A real failure is announced once; a refused viewer or cancelled save is a deferral, not a failure.
        if (scenario == "low disk") Assert.Equal(1, separated);
        if (scenario is "viewer refused" or "save cancelled") Assert.Equal(0, separated);
        var rows = await run.Index.ReadGalleryAsync(null, null);
        Assert.Contains(rows, row => row.Path == next.Media.Path);
        Assert.DoesNotContain(rows, row => SharedReplayManifest.IsCombinedPath(row.Path));
        Assert.False(SharedReplayManifest.Read(next.Media.Path).IsCombined);
        if (missingHistory)
        {
            Assert.Contains(rows, row => row.Path == a.Media.Path);
            source!.Verify();
            foreach (var retained in nextSources) retained.Verify();
        }
        if (scenario == "low disk") Assert.True(diskChecked);
        if (moved != null)
        {
            Assert.False(File.Exists(a.Media.Path));
            Assert.True(File.Exists(moved));
        }
        else if (scenario == "external delete") Assert.False(File.Exists(a.Media.Path));
        else a.Media.Verify();
    }

    [Fact]
    public async Task A_failure_with_no_earlier_clip_to_join_is_not_announced_as_clips_left_separate()
    {
        var run = await NewRunAsync(ReplayOverlapMode.CombineAfterRecording);
        var lone = run.Save(0, 2);
        int attempts = 0, separated = 0;
        var queue = new ReplayAutoConsolidation(() => { attempts++; throw new IOException("Synthetic index failure."); }, () => run.Settings);
        queue.LeftSeparate += () => separated++;
        queue.Saved(lone, queue.Version);
        await queue.WhenIdle();
        Assert.True(attempts > 0);
        Assert.Equal(0, separated);
    }

    [Fact]
    public async Task A_failure_while_an_earlier_clip_waits_to_join_is_announced_once()
    {
        var run = await NewRunAsync(ReplayOverlapMode.CombineAfterRecording);
        var first = run.Save(0, 2);
        var second = run.Save(1, 3);
        bool fail = false;
        var queue = new ReplayAutoConsolidation(() => fail ? throw new IOException("Synthetic index failure.") : run.Service, () => run.Settings);
        int separated = 0;
        queue.LeftSeparate += () => separated++;
        queue.Saved(first, queue.Version);
        await queue.WhenIdle();
        fail = true;
        queue.Saved(second, queue.Version);
        await queue.WhenIdle();
        Assert.Equal(1, separated);
    }

    [Fact]
    public async Task Delete_during_viewer_flush_fences_publication_even_when_the_file_is_restored()
    {
        var run = await NewRunAsync(ReplayOverlapMode.CombineAfterRecording);
        var a = run.Save(0, 2);
        var b = run.Save(1, 3);
        var asked = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var continueAfterDelete = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        run.Queue.ReleaseViewersAsync = async (_, token) =>
        {
            asked.SetResult();
            await continueAfterDelete.Task.WaitAsync(token);
            return true;
        };
        run.Send(a);
        run.Send(b);
        run.Queue.End(run.Session);
        await asked.Task.WaitAsync(TimeSpan.FromSeconds(10));
        run.Queue.Invalidate([a.Media.Path]);
        continueAfterDelete.SetResult();
        await run.Queue.WhenIdle();
        Assert.Equal(2, (await run.Index.ReadGalleryAsync(null, null)).Count);
        a.Media.Verify();
        b.Media.Verify();
    }

    [Fact]
    public async Task Extension_keeps_the_current_union_metadata_and_Undo_restores_its_card()
    {
        var run = await NewRunAsync(ReplayOverlapMode.CombineAfterRecording);
        var a = run.Save(0, 2);
        var b = run.Save(1, 3);
        await run.IndexRecordedAsync(a with
        {
            Details = a.Details with { Tags = ["Removed"], Bookmarks = [new(1, "Removed")], IsFavorite = true }
        });
        var predecessor = await run.PublishHistoricalAsync([a, b]);
        var prior = Assert.Single(await run.Index.ReadGalleryAsync(null, null));
        Assert.Equal("Removed", Assert.Single(prior.Details.Tags));
        Assert.Equal("Removed", Assert.Single(prior.Details.Bookmarks).Label);
        Assert.True(prior.Details.IsFavorite);
        var folder = await run.Index.CreateCollectionAsync(new(Guid.NewGuid(), "Edited folder", null, null, null));
        await run.Index.AssignCollectionAsync(Target(prior), folder.Id);
        prior = Assert.Single(await run.Index.ReadGalleryAsync(null, null));
        await run.Index.SaveGalleryDetailsAsync(Target(prior), prior.Details with
        {
            Title = "Edited title", Game = "Edited game", Tags = ["Kept"], Bookmarks = [new(0.5, "Kept")],
            IsFavorite = false
        }, default);
        prior = Assert.Single(await run.Index.ReadGalleryAsync(null, null));

        var c = run.Save(2, 4);
        await run.PublishHistoricalAsync([a, b, c with { Details = c.Details with { Bookmarks = [new(0.25, "Overlap"), new(1.25, "New coverage")] } }], predecessor);
        var result = Assert.Single(await run.Index.ReadGalleryAsync(null, null));
        Assert.NotEqual(prior.Path, result.Path);
        CheckMetadata(result);
        Assert.Equal(new[] { (0.5, "Kept"), (3.25, "New coverage") },
            result.Details.Bookmarks.Select(mark => (mark.Seconds, mark.Label)));

        var reopened = new LibraryIndex(run.Database);
        Assert.True(await reopened.UndoReplayUnionAsync(run.Settings, default));
        var restored = Assert.Single(await reopened.ReadGalleryAsync(null, null), row => row.Path == prior.Path);
        CheckMetadata(restored);
        Assert.Equal(prior.Details.IndexId, restored.Details.IndexId);
        Assert.Equal(prior.Details.Bookmarks, restored.Details.Bookmarks);
        Assert.Contains(await reopened.ReadGalleryAsync(null, null), row => row.Path == c.Media.Path);
        Assert.True(await reopened.UndoReplayUnionAsync(run.Settings, default));
        Assert.Equal(new[] { a.Media.Path, b.Media.Path, c.Media.Path }.Order(),
            (await reopened.ReadGalleryAsync(null, null)).Select(row => row.Path).Order());

        static ClipAnnotationTarget Target(LibraryIndex.GalleryRow row) =>
            new(row.Path, row.Stamp, row.Details) { Source = MediaSource.Capture(row.Path).Stamp };

        void CheckMetadata(LibraryIndex.GalleryRow row)
        {
            Assert.Equal(folder.Id, row.Details.Collection?.Id);
            Assert.Equal("Edited title", row.Details.Title);
            Assert.Equal("Edited game", row.Details.Game);
            Assert.Equal("Kept", Assert.Single(row.Details.Tags));
            Assert.False(row.Details.IsFavorite);
        }
    }

    [Fact]
    public async Task Undo_skips_an_unavailable_newer_union_and_keeps_it_eligible_after_recovery()
    {
        var run = await NewRunAsync(ReplayOverlapMode.CombineAfterRecording);
        var a = run.Save(0, 2);
        var b = run.Save(1, 3);
        run.Send(a);
        run.Send(b);
        run.Queue.End(run.Session);
        await run.Queue.WhenIdle();
        var older = Assert.Single(await run.Index.ReadGalleryAsync(null, null));
        var session = Guid.NewGuid();
        var c = run.Save(0, 2, alternateSession: session);
        var d = run.Save(1, 3, alternateSession: session);
        run.Send(c);
        run.Send(d);
        run.Queue.End(session);
        await run.Queue.WhenIdle();
        var newer = Assert.Single(await run.Index.ReadGalleryAsync(null, null), row => row.Path != older.Path);

        string moved = c.Media.Path + ".parked";
        File.Move(c.Media.Path, moved);
        var reopened = new LibraryIndex(run.Database);
        Assert.True(await reopened.UndoReplayUnionAsync(run.Settings, default));
        Assert.Equal(new[] { a.Media.Path, b.Media.Path, newer.Path }.Order(),
            (await reopened.ReadGalleryAsync(null, null)).Select(row => row.Path).Order());
        await Assert.ThrowsAsync<LibraryConflictException>(() => reopened.UndoReplayUnionAsync(run.Settings, default));
        Assert.False(File.Exists(c.Media.Path));
        Assert.Equal(c.Media.Stamp, MediaSource.Capture(moved).Stamp);
        File.Move(moved, c.Media.Path);
        Assert.True(await reopened.UndoReplayUnionAsync(run.Settings, default));
        Assert.Equal(new[] { a.Media.Path, b.Media.Path, c.Media.Path, d.Media.Path }.Order(),
            (await reopened.ReadGalleryAsync(null, null)).Select(row => row.Path).Order());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Copied_Project_preview_releases_or_leaves_the_new_save_separate(bool release)
    {
        var run = await NewRunAsync(ReplayOverlapMode.CombineAfterRecording);
        var first = run.Save(0, 2);
        var next = run.Save(1, 3);
        var project = ProjectLibrary.Create(run.Settings.ClipsFolder, "Copy fixture");
        string copy = Path.Combine(project.Folder, Path.GetFileName(first.Media.Path));
        File.Copy(first.Media.Path, copy);
        copy = Assert.Single(ProjectLibrary.Load(project.Folder).Clips);
        var alias = MediaSource.Capture(copy);
        Assert.NotEqual(first.Media.Stamp.Identity, alias.Stamp.Identity);
        var manifest = SharedReplayManifest.Read(copy);
        using var preview = manifest.OpenMpvEdl(copy, run.Settings).Sources;
        run.Queue.ReleaseViewersAsync = (clips, token) =>
        {
            Assert.True(ReplayOverlapService.IsReplayAlias(alias, clips, token));
            if (release) preview.Dispose();
            return Task.FromResult(true);
        };
        run.Send(first);
        run.Send(next);
        run.Queue.End(run.Session);
        await run.Queue.WhenIdle();
        var rows = await run.Index.ReadGalleryAsync(null, null);
        if (release) Assert.True(SharedReplayManifest.IsCombinedPath(Assert.Single(rows).Path));
        else Assert.Equal(new[] { first.Media.Path, next.Media.Path }.Order(), rows.Select(row => row.Path).Order());
        alias.Verify();
    }

    [Fact]
    public async Task Extending_a_combined_clip_with_its_own_draft_keeps_both_visible()
    {
        var run = await NewRunAsync(ReplayOverlapMode.CombineAfterRecording);
        run.Send(run.Save(0, 2));
        run.Send(run.Save(1, 3));
        run.Queue.End(run.Session);
        await run.Queue.WhenIdle();
        var prior = Assert.Single(await run.Index.ReadGalleryAsync(null, null));
        Assert.True(SharedReplayManifest.IsCombinedPath(prior.Path));
        var source = MediaSource.Capture(prior.Path);
        var draft = new ClipEditDraft(0, 1, 0.5, false, [], null);
        await run.Index.SaveEditDraftAsync(source.Path, source.Stamp, null, draft);
        var next = run.Save(2, 4);
        run.Send(next);
        await run.Queue.WhenIdle();
        Assert.Equal(new[] { prior.Path, next.Media.Path }.Order(),
            (await run.Index.ReadGalleryAsync(null, null)).Select(row => row.Path).Order());
        Assert.Equal(draft.Serialize(), (await run.Index.ReadEditDraftAsync(source.Path, source.Stamp))?.Payload);
    }

    [Fact]
    public async Task Standard_mkv_admission_requires_matching_catalog_proof_session_and_explicit_mode()
    {
        var run = await NewRunAsync(ReplayOverlapMode.CombineAfterRecording);
        var (media, save) = run.Standard(0, 2);
        Assert.NotNull(save);
        Assert.True(save.IsStandard);
        Assert.Equal(run.Session, save.Manifest.Session);
        Assert.Equal(17, save.Manifest.Epoch);
        Assert.Empty(save.Manifest.Slices);
        // No manifest is invented beside the standard save.
        Assert.False(SharedReplayManifest.IsManifest(media.Path));
        Assert.DoesNotContain(Directory.EnumerateFiles(run.Settings.ClipsFolder, "*", SearchOption.AllDirectories),
            SharedReplayManifest.IsManifest);

        Assert.Null(run.Admit(media, run.Details(0), ReplayOverlapMode.Separate));
        Assert.NotNull(run.Admit(media, run.Details(0), ReplayOverlapMode.CombineAfterRecording));
        Assert.Null(run.Admit(media, new ClipDetails(DateTimeOffset.UnixEpoch, "Fixture") { RecordingSessionId = Guid.NewGuid() }));
        Assert.Null(run.Admit(media, new ClipDetails(DateTimeOffset.UnixEpoch, "Fixture")));
        var (unregistered, refused) = run.Standard(1, 3, register: false);
        Assert.True(File.Exists(unregistered.Path));
        Assert.Null(refused);
    }

    [Theory]
    [InlineData("combine")]

    [InlineData("missing")]
    [InlineData("abort")]
    [InlineData("exit")]
    public async Task Placement_completion_cannot_overtake_an_earlier_save_or_stop(string outcome)
    {
        var run = await NewRunAsync(ReplayOverlapMode.CombineAfterRecording);
        var order = new ReplayAdmissionOrder(run.Queue);
        var pending = new TaskCompletionSource<MediaSource?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var first = run.Standard(0, 2).Media;
        var second = run.Standard(1, 3).Media;
        Assert.True(order.Saved(order.Capture(run.Session, 1, run.Settings, true), true,
            first with { Path = "never-index-staging" }, run.Details(0), pending.Task));
        Assert.True(order.Saved(order.Capture(run.Session, 1, run.Settings, true), true, second, run.Details(1)));
        order.Ended(run.Session, stopped: outcome != "abort");
        var draining = run.Queue.FinishAsync(Task.CompletedTask);
        Assert.True(run.Queue.BlocksRemux);
        Assert.False(draining.IsCompleted);
        if (outcome == "exit") run.Queue.CancelForExplicitExit();
        else pending.SetResult(outcome == "missing" ? null : first);
        await draining.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.False(run.Queue.BlocksRemux);
        if (outcome is "combine")
        {
            Assert.Single(await run.Index.ReadGalleryAsync(null, null));
            run.AssertRetained(first);
            run.AssertRetained(second);
        }
        else
        {
            first.Verify();
            second.Verify();
            Assert.Equal(2, run.PublicMedia().Length);
        }
    }

    [Fact]
    public async Task Dismissing_a_failed_remux_survives_restart_without_dismissing_other_receipts()
    {
        var run = await NewRunAsync(ReplayOverlapMode.CombineAfterRecording);
        var saves = new[] { run.Standard(0, 2).Save!, run.Standard(1, 3).Save! };
        foreach (var save in saves)
        {
            ClipDetailsStore.Write(save.Media.Path, save.Details, default, durable: true);
            run.Catalog.Remember(new ReplaySaveReceipt(save.Media.Path, "Fixture", run.Session, 2, null,
                default, default, default, 17, 17, null, [])
            {
                FollowUp = new(Guid.NewGuid(), save.Root, save.Limit, false),
                PublishedMedia = save.Media, PublishedDetails = save.Details
            });
        }
        var jobs = new MediaJobs(new MediaOwnership(), () => 1);
        try
        {
            var job = jobs.Submit(new MediaJobRequest("Remux", false, [saves[0].Media],
                Path.ChangeExtension(saves[0].Media.Path, ".mp4"), (_, _) => throw new ExportException("Fixture failed"))
                { DismissFailure = run.Catalog.DismissAutomaticRemux });
            Assert.Equal(MediaJobState.Failed, (await job.Completion).State);
            Assert.True(await jobs.DismissTerminalAsync(job.Id));
            Assert.Empty(jobs.Snapshot());
        }
        finally { await jobs.StopAsync(); }

        var reopened = new ReplaySegmentCatalog(Path.Combine(Path.GetDirectoryName(run.Database)!, "sources.sqlite3"));
        Assert.Equal(2, reopened.PendingReplays().Count);
        var service = new ReplayOverlapService(new LibraryIndex(run.Database), reopened);
        var queue = new ReplayAutoConsolidation(() => service, () => run.Settings);
        List<ReplaySaveReceipt> offered = [];
        await service.ResumeAsync(queue, run.Settings, [], _ => throw new InvalidOperationException(), offered.Add, default);
        await queue.WhenIdle();
        Assert.Equal(saves[1].Media, Assert.Single(offered).PublishedMedia);
        Assert.True(Assert.Single(await run.Index.ReadGalleryAsync(null, null)).IsCombined);
    }

    [Theory]
    [InlineData(null)]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Restart_replays_only_exact_receipts_and_a_committed_union_is_terminal(bool? discord)
    {
        var run = await NewRunAsync(ReplayOverlapMode.CombineAfterRecording);
        run.Settings.CombinedOriginalRetentionDays = 0;
        var originals = new[] { run.Standard(0, 2).Save!, run.Standard(1, 3).Save! };
        foreach (var save in originals)
        {
            ClipDetailsStore.Write(save.Media.Path, save.Details, default, durable: true);
            var receipt = new ReplaySaveReceipt(save.Media.Path, "Fixture", run.Session, 2, null,
                default, default, default, 17, 17, null, [])
            {
                FollowUp = new(Guid.NewGuid(), save.Root, save.Limit, false) { Discord = discord },
                PublishedMedia = save.Media, PublishedDetails = save.Details
            };
            run.Catalog.Remember(receipt);
            run.Catalog.Remember(receipt);
        }
        var reopened = new ReplaySegmentCatalog(Path.Combine(Path.GetDirectoryName(run.Database)!, "sources.sqlite3"));
        Assert.Equal(2, reopened.PendingReplays().Count);
        var service = new ReplayOverlapService(new LibraryIndex(run.Database), reopened);
        var queue = new ReplayAutoConsolidation(() => service, () => run.Settings);
        List<ReplaySaveReceipt> offered = [];
        await service.ResumeAsync(queue, run.Settings, [], _ => throw new InvalidOperationException(), offered.Add, default);
        await queue.WhenIdle();
        Assert.Equal(2, offered.Count);
        Assert.Empty(reopened.PendingReplays());
        Assert.True(Assert.Single(await run.Index.ReadGalleryAsync(null, null)).IsCombined);
        foreach (var receipt in offered) reopened.Remember(receipt);
        await service.ResumeAsync(queue, run.Settings, [], _ => throw new InvalidOperationException(), offered.Add, default);
        await queue.WhenIdle();
        Assert.Equal(2, offered.Count);
        Assert.Empty(reopened.PendingReplays());
        await run.Index.CleanupDueReplayOriginalsAsync(run.Settings, DateTime.UtcNow.AddDays(40), default);
        Assert.Equal(discord == false, Assert.Single(await run.Index.ReadCombinedSummariesAsync(default)).CleanupComplete);
        if (discord != false)
            foreach (var save in originals) run.AssertRetained(save.Media);
    }

    [Fact]
    public async Task Slow_placement_in_a_different_session_does_not_hold_game_end()
    {
        var run = await NewRunAsync(ReplayOverlapMode.CombineAfterRecording);
        var other = Guid.NewGuid();
        var pending = new TaskCompletionSource<MediaSource?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var finished = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        run.Queue.Combined += _ => finished.TrySetResult();
        var a = run.Standard(0, 2).Save!;
        var b = run.Standard(1, 3).Save!;
        run.Queue.SavedStandard(other, a.Media, a.Details with { RecordingSessionId = other },
            a.Mode, a.Limit, a.Root, run.Queue.Version, placement: pending.Task);
        run.Send(a);
        run.Send(b);
        run.Queue.End(run.Session);
        await finished.Task.WaitAsync(TimeSpan.FromSeconds(15));
        Assert.True(run.Queue.BlocksSession(other));
        pending.SetResult(null);
        run.Queue.End(other);
        await run.Queue.WhenIdle();
        Assert.False(run.Queue.BlocksRemux);
        Assert.True(Assert.Single(await run.Index.ReadGalleryAsync(null, null)).IsCombined);
    }

    [Fact]
    public async Task Manual_union_consumes_viewer_deferred_inputs_before_automatic_retry_and_remux()
    {
        var run = await NewRunAsync(ReplayOverlapMode.CombineAfterRecording);
        var saves = new[] { run.Standard(0, 2).Save!, run.Standard(1, 3).Save!,
            run.Standard(2, 4).Save!, run.Standard(0, 4).Save! };
        int errors = 0;
        run.Queue.LeftSeparate += () => errors++;
        run.Queue.ReleaseViewersAsync = (_, _) => Task.FromResult(false);
        foreach (var save in saves) run.Send(save);
        run.Queue.End(run.Session);
        await run.Queue.WhenIdle();
        Assert.True(run.Queue.BlocksRemux);
        var group = await run.ReadRecordedAsync(saves);
        await run.Service.CombineAsync(group, run.Settings, 600, default);
        run.Queue.NotifyViewerReleased();
        await run.Queue.WhenIdle();
        Assert.Equal(0, errors);
        Assert.False(run.Queue.BlocksRemux);
        foreach (var save in saves)
        {
            run.AssertRetained(save.Media);
            // Reproduce the old unconditional OpenVerified failure, then exercise
            // both the late receipt and the index-level race guard on the same input.
            var stale = Assert.Throws<ExportException>(() => { using var handle = save.Media.OpenVerified(); });
            Assert.Equal(-2146233088, stale.HResult);
            Assert.Null(await run.Index.RemuxFreshRecordingAsync(save.Media, save.Details,
                run.Catalog, () => run.Settings, MediaJobs.Current, default));
            Assert.False(await run.Index.IndexFreshRecordingForRemuxAsync(Guid.Empty, save.Media, save.Details, default));
        }
        Assert.EndsWith(".mp4", Assert.Single(await run.Index.ReadGalleryAsync(null, null)).Path);
    }

    [Theory]
    [InlineData(true, true)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public async Task Overlap_groups_combine_and_release_once_the_buffer_leaves_them_behind(bool discord, bool enabled)
    {
        var run = await NewRunAsync(ReplayOverlapMode.CombineAfterRecording, simulateActiveSession: true);
        run.Settings.CombinedOriginalRetentionDays = 0;
        var a = run.Standard(0, 2).Save!;
        var b = run.Standard(1, 3).Save!;
        var results = new List<string>();
        run.Queue.Combined += results.Add;
        foreach (var save in new[] { a, b })
            run.Queue.SavedStandard(run.Session, save.Media, save.Details, save.Mode, save.Limit, save.Root,
                run.Queue.Version, discord: discord);
        var queue = (IReplayAdmissionQueue)run.Queue;
        var frontier = new ReplayFrontier(run.Session, b.Manifest.Epoch, b.Manifest.LastUs);
        queue.Advance(frontier with { Session = Guid.NewGuid(), RetainedStartUs = frontier.RetainedStartUs + 1 });
        queue.Advance(frontier);
        await run.Queue.WhenIdle();
        Assert.Equal(2, (await run.Index.ReadGalleryAsync(null, null)).Count);
        Assert.Empty(results);
        var selection = await run.ReadRecordedAsync([a, b]);
        await Assert.ThrowsAsync<LibraryConflictException>(() => run.Service.CombineAsync(selection, run.Settings, a.Limit, default));

        queue.Advance(frontier with { Epoch = frontier.Epoch - 1, RetainedStartUs = frontier.RetainedStartUs + 1 });
        await run.Queue.WhenIdle();
        Assert.Empty(results);
        Assert.False(run.Queue.IsClosedClip(a.Media));
        if (!enabled) run.Settings.OverlapMode = ReplayOverlapMode.Separate;
        queue.Advance(frontier with { RetainedStartUs = frontier.RetainedStartUs + 1 });
        await run.Queue.WhenIdle();
        if (!enabled)
        {
            Assert.False(run.Queue.IsClosedClip(a.Media));
            Assert.Empty(results);
            Assert.Equal(2, (await run.Index.ReadGalleryAsync(null, null)).Count);
            return;
        }

        string combined = Assert.Single(results);
        Assert.Equal(combined, Assert.Single(await run.Index.ReadGalleryAsync(null, null)).Path);
        var decode = await Proc.RunAsync(Deps.FFmpeg!,
            ["-v", "error", "-xerror", "-i", combined, "-map", "0:v:0", "-map", "0:a:0", "-f", "null", "-"]);
        Assert.Equal(0, decode.ExitCode);
        run.AssertRetained(a.Media);
        run.AssertRetained(b.Media);
        Assert.True(run.Queue.IsClosedClip(a.Media));
        Assert.True(run.Queue.IsClosedClip(b.Media));
        run.Queue.End(run.Session);
        await run.Queue.WhenIdle();
        Assert.Single(results);
        // Discord originals are kept; elsewhere immediate retention removes them only once the session ends.
        if (discord) { run.AssertRetained(a.Media); run.AssertRetained(b.Media); }
    }

    [Theory]
    [InlineData(-1, false)]
    [InlineData(1, true)]
    public async Task A_lone_clip_is_released_only_once_the_replay_buffer_has_passed_it(int beyondUs, bool closed)
    {
        var run = await NewRunAsync(ReplayOverlapMode.CombineAfterRecording, simulateActiveSession: true);
        var queue = (IReplayAdmissionQueue)run.Queue;
        var a = run.Standard(0, 2).Save!;
        run.Send(a);
        queue.Advance(new(run.Session, a.Manifest.Epoch, a.Manifest.LastUs + beyondUs, a.Manifest.LastUs));
        await run.Queue.WhenIdle();
        Assert.Equal(closed, run.Queue.IsClosedClip(a.Media));
        Assert.True(run.Queue.BlocksSession(run.Session));
    }

    [Theory]
    [InlineData(0, false)]
    [InlineData(1, true)]
    public async Task A_group_past_the_combine_limit_is_released_in_capture_time(int beyondUs, bool closed)
    {
        var run = await NewRunAsync(ReplayOverlapMode.CombineAfterRecording, simulateActiveSession: true);
        var queue = (IReplayAdmissionQueue)run.Queue;
        var a = run.Standard(0, 2).Save!;
        run.Send(a);
        long edge = a.Manifest.FirstUs + a.Limit * 1_000_000L + 2_000_000;
        queue.Advance(new(run.Session, a.Manifest.Epoch, 0, edge + beyondUs));
        await run.Queue.WhenIdle();
        Assert.Equal(closed, run.Queue.IsClosedClip(a.Media));
    }

    [Fact]
    public async Task A_newer_group_releases_and_combines_the_earlier_one_while_recording()
    {
        var run = await NewRunAsync(ReplayOverlapMode.CombineAfterRecording, simulateActiveSession: true);
        var a = run.Standard(0, 2).Save!;
        var b = run.Standard(1, 3).Save!;
        var c = run.Standard(0, 2, epoch: 18).Save!;
        var results = new List<string>();
        run.Queue.Combined += results.Add;
        run.Send(a);
        run.Send(b);
        await run.Queue.WhenIdle();
        Assert.False(run.Queue.IsClosedClip(a.Media));
        run.Send(c);
        await run.Queue.WhenIdle();
        Assert.Single(results);
        Assert.True(run.Queue.IsClosedClip(a.Media));
        Assert.True(run.Queue.IsClosedClip(b.Media));
        Assert.False(run.Queue.IsClosedClip(c.Media));
    }

    [Fact]
    public async Task Upgrade_quarantines_previously_eligible_unions_without_capture_provenance()
    {
        var run = await NewRunAsync(ReplayOverlapMode.CombineAfterRecording);
        run.Settings.CombinedOriginalRetentionDays = 1;
        var inputs = new[] { run.Standard(0, 2).Save!, run.Standard(1, 3).Save! };
        foreach (var input in inputs) run.Send(input);
        run.Queue.End(run.Session);
        await run.Queue.WhenIdle();
        using (var db = new Microsoft.Data.Sqlite.SqliteConnection(
            new Microsoft.Data.Sqlite.SqliteConnectionStringBuilder { DataSource = run.Database, Pooling = false }.ToString()))
        {
            db.Open();
            Assert.Equal(1L, LibraryDatabase.Scalar(db, null, "SELECT count(*) FROM replay_unions WHERE cleanup_eligible=1;"));
            LibraryDatabase.Execute(db, null, "PRAGMA user_version=17;");
        }
        var upgraded = new LibraryIndex(run.Database);
        await upgraded.CleanupDueReplayOriginalsAsync(run.Settings, DateTime.UtcNow.AddDays(40), default);
        Assert.True(Assert.Single(await upgraded.ReadCombinedSummariesAsync(default)).UndoAvailable);
        foreach (var input in inputs) run.AssertRetained(input.Media);
    }

    [Fact]
    public async Task Manual_combinations_without_capture_provenance_keep_originals()
    {
        var run = await NewRunAsync(ReplayOverlapMode.CombineAfterRecording);
        run.Settings.CombinedOriginalRetentionDays = 0;
        var inputs = new[] { run.Standard(0, 2).Save!, run.Standard(1, 3).Save! };
        foreach (var input in inputs) Assert.True(await run.IndexRecordedAsync(input));
        var group = await run.ReadRecordedAsync(inputs);
        await run.Service.CombineAsync(group, run.Settings, 600, default);
        Assert.True(Assert.Single(await run.Index.ReadCombinedSummariesAsync(default)).UndoAvailable);
        foreach (var input in inputs) run.AssertRetained(input.Media);
    }

    [Fact]
    public async Task Discord_session_end_without_a_frontier_protects_layout_originals()
    {
        var run = await NewRunAsync(ReplayOverlapMode.CombineAfterRecording);
        run.Settings.CombinedOriginalRetentionDays = 0;
        var inputs = new[] { run.Standard(0, 2).Save!, run.Standard(1, 3).Save! };
        foreach (var save in inputs)
            run.Queue.SavedStandard(run.Session, save.Media, save.Details, save.Mode, save.Limit,
                save.Root, run.Queue.Version, discord: true);
        run.Queue.End(run.Session);
        await run.Queue.WhenIdle();

        Assert.True(Assert.Single(await run.Index.ReadGalleryAsync(null, null)).IsCombined);
        await run.Index.CleanupDueReplayOriginalsAsync(run.Settings, DateTime.UtcNow.AddDays(40), default);
        foreach (var save in inputs) run.AssertRetained(save.Media);
    }

    [Fact]
    public async Task Standard_saves_stay_separate_until_verified_session_End()
    {
        var run = await NewRunAsync(ReplayOverlapMode.CombineAfterRecording);
        var a = run.Standard(0, 2).Save!;
        var b = run.Standard(1, 3).Save!;
        var results = new List<string>();
        run.Queue.Combined += results.Add;
        run.Send(a);
        run.Send(b);
        await run.Queue.WhenIdle();
        Assert.Empty(results);
        Assert.Equal(2, (await run.Index.ReadGalleryAsync(null, null)).Count);

        run.Queue.End(Guid.NewGuid());
        await run.Queue.WhenIdle();
        Assert.Empty(results);

        run.Queue.End(run.Session);
        await run.Queue.WhenIdle();
        Assert.Equal(Assert.Single(results), Assert.Single(await run.Index.ReadGalleryAsync(null, null)).Path);
        run.AssertRetained(a.Media);
        run.AssertRetained(b.Media);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Deleted_or_broken_standard_saves_are_never_combined_at_End(bool delete)
    {
        var run = await NewRunAsync(ReplayOverlapMode.CombineAfterRecording);
        var a = run.Standard(0, 2).Save!;
        var b = run.Standard(1, 3).Save!;
        var results = new List<string>();
        run.Queue.Combined += results.Add;
        run.Send(a);
        run.Send(b);
        await run.Queue.WhenIdle();
        if (delete) run.Queue.Invalidate([a.Media.Path]);
        else run.Queue.Break(run.Session, run.Queue.Version);
        run.Queue.End(run.Session);
        await run.Queue.WhenIdle();
        Assert.Empty(results);
        Assert.Equal(new[] { a.Media.Path, b.Media.Path }.Order(),
            (await run.Index.ReadGalleryAsync(null, null)).Select(row => row.Path).Order());
    }

    [Fact]
    public async Task Deferred_saves_partition_epochs_before_session_end()
    {
        var run = await NewRunAsync(ReplayOverlapMode.CombineAfterRecording);
        var a = run.Standard(0, 2).Save!;
        var b = run.Standard(1, 4).Save!;
        var results = new List<string>();
        run.Queue.Combined += results.Add;
        run.Send(a);
        run.Send(b);
        await run.Queue.WhenIdle();
        Assert.Empty(results);
        run.Settings.OverlapMode = ReplayOverlapMode.CombineAfterRecording;
        var c = run.Standard(0, 2, epoch: 18).Save!;
        var d = run.Standard(1, 4, epoch: 18).Save!;
        run.Send(c);
        run.Send(d);
        await run.Queue.WhenIdle();
        // The newer capture source closes the first group; the second can still grow.
        Assert.Single(results);
        Assert.Equal(3, (await run.Index.ReadGalleryAsync(null, null)).Count);
        run.Queue.End(run.Session);
        await run.Queue.WhenIdle();
        Assert.Equal(2, results.Count);
        Assert.Equal(results.Order(), (await run.Index.ReadGalleryAsync(null, null)).Select(row => row.Path).Order());
        await fixture.AssertPackedContinuityAsync(results[0], run.Master, 3_960_000);
        await fixture.AssertPackedContinuityAsync(results[1], run.Master, 3_960_000);
        foreach (var save in new[] { a, b, c, d }) run.AssertRetained(save.Media);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Queued_deferred_saves_use_captured_mode_but_respect_opt_out(bool combines)
    {
        var run = await NewRunAsync(ReplayOverlapMode.CombineAfterRecording);
        var a = run.Standard(0, 2).Save!;
        var b = run.Standard(1, 3).Save!;
        var results = new List<string>();
        run.Queue.Combined += results.Add;
        run.Settings.OverlapMode = combines ? ReplayOverlapMode.CombineAfterRecording : ReplayOverlapMode.Separate;
        run.Send(a);
        run.Send(b);
        await run.Queue.WhenIdle();
        Assert.Empty(results);
        run.Queue.End(run.Session);
        await run.Queue.WhenIdle();
        Assert.Equal(combines ? 1 : 0, results.Count);
        foreach (var save in new[] { a, b })
        {
            if (combines) run.AssertRetained(save.Media);
            else save.Media.Verify();
        }
    }


    [Fact]
    public async Task Writer_busy_beyond_first_timeout_retries_exact_admission_before_end()
    {
        var run = await NewRunAsync(ReplayOverlapMode.CombineAfterRecording);
        var first = run.Standard(0, 2).Save!;
        var second = run.Standard(1, 3).Save!;
        using var db = new LibraryDatabase(run.Database).Open();
        using (var blocker = db.BeginTransaction(deferred: false))
        {
            run.Send(first);
            run.Send(second);
            run.Queue.End(run.Session);
            await Task.Delay(TimeSpan.FromSeconds(6));
            blocker.Rollback();
        }
        await run.Queue.WhenIdle().WaitAsync(TimeSpan.FromSeconds(30));
        Assert.Single(await run.Index.ReadGalleryAsync(null, null));
        run.AssertRetained(first.Media);
        run.AssertRetained(second.Media);
        Assert.Equal("ok", LibraryDatabase.Scalar(db, null, "PRAGMA quick_check;"));
    }

    [Fact]
    public async Task Recorder_admission_is_ordered_before_immediate_session_End()
    {
        var run = await NewRunAsync(ReplayOverlapMode.CombineAfterRecording);
        var a = run.Standard(0, 2).Media;
        var b = run.Standard(1, 3).Media;
        var results = new List<string>();
        run.Queue.Combined += results.Add;
        run.Queue.SavedStandard(run.Session, a, run.Details(0), run.Settings.OverlapMode,
            run.Settings.MaximumCombinedReplaySeconds, run.Settings.ClipsFolder, run.Queue.Version);
        run.Queue.SavedStandard(run.Session, b, run.Details(1), run.Settings.OverlapMode,
            run.Settings.MaximumCombinedReplaySeconds, run.Settings.ClipsFolder, run.Queue.Version);
        run.Queue.End(run.Session);
        await run.Queue.WhenIdle();
        Assert.Equal(Assert.Single(results), Assert.Single(await run.Index.ReadGalleryAsync(null, null)).Path);
        run.AssertRetained(a);
        run.AssertRetained(b);
    }

    [Fact]
    public async Task Recorder_refused_admission_breaks_pending_group_before_End()
    {
        var run = await NewRunAsync(ReplayOverlapMode.CombineAfterRecording);
        var a = run.Standard(0, 2).Media;
        var b = run.Standard(1, 3).Media;
        var refused = run.Standard(2, 3, register: false).Media;
        var results = new List<string>();
        run.Queue.Combined += results.Add;
        foreach (var (media, first) in new[] { (a, 0), (b, 1), (refused, 2) })
            run.Queue.SavedStandard(run.Session, media, run.Details(first), run.Settings.OverlapMode,
                run.Settings.MaximumCombinedReplaySeconds, run.Settings.ClipsFolder, run.Queue.Version);
        run.Queue.End(run.Session);
        await run.Queue.WhenIdle();
        Assert.Empty(results);
        Assert.Equal(new[] { a.Path, b.Path }.Order(),
            (await run.Index.ReadGalleryAsync(null, null)).Select(row => row.Path).Order());
        a.Verify();
        b.Verify();
        refused.Verify();
    }

    [Fact]
    public async Task Standard_rapid_saves_wait_for_End_and_Undo_restores_exact_originals()
    {
        var run = await NewRunAsync(ReplayOverlapMode.CombineAfterRecording);
        var a = run.Standard(0, 2).Media;
        var b = run.Standard(1, 3).Media;
        var c = run.Standard(2, 4).Media;
        var results = new List<string>();
        run.Queue.Combined += results.Add;
        var order = new ReplayAdmissionOrder(run.Queue);
        foreach (var (source, first) in new[] { (a, 0), (b, 1), (c, 2) })
            Assert.True(order.Saved(order.Capture(run.Session, 1, run.Settings, personal: true), true, source, run.Details(first)));
        await run.Queue.WhenIdle();
        Assert.Empty(results);
        order.Ended(run.Session, stopped: true);
        await run.Queue.WhenIdle();
        Assert.Single(results);
        var union = Assert.Single(await run.Index.ReadGalleryAsync(null, null));
        Assert.Equal(results[0], union.Path);
        Assert.Equal(3.96, union.Duration);
        Assert.Equal([union.Path], run.PublicMedia());
        foreach (var source in new[] { a, b, c }) run.AssertRetained(source);
        await fixture.AssertPackedContinuityAsync(union.Path, run.Master, 3_960_000);
        var reopened = new LibraryIndex(run.Database);
        Assert.True(await reopened.UndoReplayUnionAsync(run.Settings, default));

        Assert.Equal(new[] { a.Path, b.Path, c.Path }.Order(), (await reopened.ReadGalleryAsync(null, null)).Select(row => row.Path).Order());
        Assert.Equal(new[] { a.Path, b.Path, c.Path }.Order(), run.PublicMedia());
        order.Ended(run.Session, stopped: true);
        await run.Queue.WhenIdle();
        Assert.Single(results);
        foreach (var source in new[] { a, b, c }) source.Verify();
    }

    [Fact]
    public async Task Startup_AfterSession_desktop_nested_same_start_partial_buffers_combine_into_one_union()
    {
        // Owner repro shape: two partial-buffer saves share the capture start, then overlapping full-buffer saves.
        var run = await NewRunAsync(ReplayOverlapMode.CombineAfterRecording);
        var saves = new[] { (run.Standard(0, 1).Media, 0), (run.Standard(0, 2).Media, 0), (run.Standard(1, 3).Media, 1), (run.Standard(2, 4).Media, 2) };
        var results = new List<string>();
        run.Queue.Combined += results.Add;
        var order = new ReplayAdmissionOrder(run.Queue);
        foreach (var (source, first) in saves)
        {
            Assert.True(order.Saved(order.Capture(run.Session, 1, run.Settings, personal: true) with { Desktop = true }, true, source, run.Details(first)));
            await run.Queue.WhenIdle();
        }
        Assert.Empty(results);
        order.Ended(run.Session, stopped: true);
        await run.Queue.WhenIdle();
        Assert.Single(results);
        var union = Assert.Single(await run.Index.ReadGalleryAsync(null, null));
        Assert.True(union.IsCombined);
        Assert.Equal(3.96, union.Duration);
        Assert.Equal([union.Path], run.PublicMedia());
        foreach (var (source, _) in saves) run.AssertRetained(source);
        await fixture.AssertPackedContinuityAsync(union.Path, run.Master, 3_960_000);
        order.Ended(run.Session, stopped: true);
        await run.Queue.WhenIdle();
        Assert.Equal([union.Path], run.PublicMedia());
        foreach (var (source, _) in saves) run.AssertRetained(source);
    }

    [Fact]
    public async Task Viewer_refusal_keeps_all_originals_playable_until_release()
    {
        int packAttempts = 0;
        var run = await NewRunAsync(ReplayOverlapMode.CombineAfterRecording, (_, _) => packAttempts++);
        var a = run.Standard(0, 2).Media;
        var b = run.Standard(1, 3).Media;
        var c = run.Standard(2, 4).Media;
        var order = new ReplayAdmissionOrder(run.Queue);
        void Save(MediaSource media, int first) => Assert.True(order.Saved(
            order.Capture(run.Session, 1, run.Settings, personal: true), true, media, run.Details(first)));

        Save(a, 0);
        Save(b, 1);
        await run.Queue.WhenIdle();
        Assert.Equal(2, (await run.Index.ReadGalleryAsync(null, null)).Count);
        var prior = a;
        int packedBeforeRefusal = packAttempts;
        int retries = 0;
        bool playing = true;
        var viewer = Assert.IsAssignableFrom<IDisposable>(MediaOwnership.Current.TryAcquirePlayback(prior, Guid.NewGuid()));
        using var playback = viewer;
        run.Queue.ReleaseViewersAsync = (clips, _) =>
        {
            Assert.Contains(prior, clips);
            retries++;
            return Task.FromResult(!playing);
        };
        Save(c, 2);
        await run.Queue.WhenIdle();
        Assert.Equal(0, retries);
        order.Ended(run.Session, stopped: true);
        await run.Queue.WhenIdle();
        Assert.Equal(1, retries);
        Assert.Equal(packedBeforeRefusal, packAttempts);
        prior.Verify();
        c.Verify();
        Assert.Equal(new[] { prior.Path, b.Path, c.Path }.Order(), run.PublicMedia());
        playing = false;
        viewer.Dispose();
        run.Queue.NotifyViewerReleased();
        await run.Queue.WhenIdle();
        Assert.Equal(2, retries);
        var result = Assert.Single(await run.Index.ReadGalleryAsync(null, null));
        Assert.NotEqual(prior.Path, result.Path);
        Assert.Equal(3.96, result.Duration);
        run.AssertRetained(b);
        Assert.True(await run.Index.UndoReplayUnionAsync(run.Settings, default));
        prior.Verify();
        c.Verify();
        b.Verify();
    }

    [Fact]
    public async Task Standard_combined_result_trash_restore_and_undo_are_independent()
    {
        var run = await NewRunAsync(ReplayOverlapMode.CombineAfterRecording);
        var a = run.Standard(0, 2).Media;
        var b = run.Standard(1, 3).Media;
        var order = new ReplayAdmissionOrder(run.Queue);
        foreach (var (source, first) in new[] { (a, 0), (b, 1) })
            Assert.True(order.Saved(order.Capture(run.Session, 1, run.Settings, personal: true), true, source, run.Details(first)));
        run.Queue.End(run.Session);
        await run.Queue.WhenIdle();
        var union = Assert.Single(await run.Index.ReadGalleryAsync(null, null));
        var journal = new NativeTrashJournal(Path.Combine(run.Settings.ClipsFolder, "trash-journal"), _ => run.Settings.ClipsFolder);
        var receipt = await journal.MoveAsync(Guid.NewGuid(), MediaSource.Capture(union.Path), union.Details, _ => true, run.Index.ValidateTrashAsync, default);
        Assert.False(File.Exists(union.Path));
        Assert.True(File.Exists(receipt.Retained));
        run.AssertRetained(a);
        run.AssertRetained(b);
        var reopened = new LibraryIndex(run.Database);
        Assert.Empty(await reopened.ReadGalleryAsync(null, null));
        await Assert.ThrowsAsync<LibraryConflictException>(() => reopened.UndoReplayUnionAsync(run.Settings, default));
        await journal.RestoreAsync(receipt.Id, _ => true, reopened.RebindTrashRestoreAsync, default);
        Assert.Equal(union.Details.IndexId, Assert.Single(await reopened.ReadGalleryAsync(null, null)).Details.IndexId);
        Assert.True(await reopened.UndoReplayUnionAsync(run.Settings, default));
        a.Verify(); b.Verify();
        Assert.Equal(new[] { a.Path, b.Path }.Order(), (await reopened.ReadGalleryAsync(null, null)).Select(row => row.Path).Order());
    }

    [Theory]
    [InlineData("delete at pack")]
    [InlineData("cancel at pack")]
    [InlineData("viewer retained")]
    [InlineData("viewer refused")]
    [InlineData("epoch changed")]
    [InlineData("restart")]
    [InlineData("unregistered")]
    public async Task Standard_union_refusal_keeps_durable_originals(string scenario)
    {
        Run? run = null;
        MediaSource? a = null;
        using var cancellation = new CancellationTokenSource();
        bool packAttempted = false;
        run = await NewRunAsync(ReplayOverlapMode.CombineAfterRecording, (_, _) =>
        {
            packAttempted = true;
            if (scenario == "delete at pack") run!.Queue.Invalidate([a!.Path]);
            if (scenario == "cancel at pack") cancellation.Cancel();
        });
        a = run.Standard(0, 2).Media;
        var b = run.Standard(1, 3, epoch: scenario == "epoch changed" ? 18 : 17, register: scenario != "unregistered").Media;
        var results = new List<string>();
        run.Queue.Combined += results.Add;
        run.Queue.SavedStandard(run.Session, a, run.Details(0), run.Settings.OverlapMode,
            run.Settings.MaximumCombinedReplaySeconds, run.Settings.ClipsFolder, run.Queue.Version);
        await run.Queue.WhenIdle();
        using var viewer = scenario == "viewer retained" ? MediaOwnership.Current.TryAcquirePlayback(a, Guid.NewGuid()) : null;
        run.Queue.ReleaseViewersAsync = (_, _) => Task.FromResult(scenario != "viewer refused");
        if (scenario == "restart")
        {
            run.Queue.End(run.Session);
            await run.Queue.WhenIdle();
        }
        run.Queue.SavedStandard(run.Session, b, run.Details(1), run.Settings.OverlapMode,
            run.Settings.MaximumCombinedReplaySeconds, run.Settings.ClipsFolder, run.Queue.Version, cancellation.Token);
        run.Queue.End(run.Session);
        await run.Queue.WhenIdle();
        Assert.Empty(results);
        Assert.Empty(Directory.EnumerateFiles(run.Settings.ClipsFolder, "*.mp4", SearchOption.AllDirectories));
        if (scenario is "delete at pack" or "cancel at pack") Assert.True(packAttempted);
        a.Verify();
        b.Verify();
        var rows = await run.Index.ReadGalleryAsync(null, null);
        Assert.Contains(rows, row => row.Path == a.Path);
        if (scenario != "unregistered") Assert.Contains(rows, row => row.Path == b.Path);
    }

    [Theory]
    [InlineData("draft")]
    [InlineData("Undo")]
    [InlineData("invalidate MP4")]
    public async Task Standard_extension_does_not_hide_a_changed_predecessor(string change)
    {
        var run = await NewRunAsync(ReplayOverlapMode.CombineAfterRecording);
        var a = run.Standard(0, 2).Save!;
        var b = run.Standard(1, 3).Save!;
        run.Send(a); run.Send(b);
        run.Queue.End(run.Session);
        await run.Queue.WhenIdle();
        var prior = Assert.Single(await run.Index.ReadGalleryAsync(null, null));
        var priorMedia = MediaSource.Capture(prior.Path);
        if (change == "draft")
            await run.Index.SaveEditDraftAsync(priorMedia.Path, priorMedia.Stamp, null, new ClipEditDraft(0, 1, .5, false, [], null));
        if (change == "Undo") Assert.True(await run.Index.UndoReplayUnionAsync(run.Settings, default));
        if (change == "invalidate MP4") run.Queue.Invalidate([prior.Path]);
        var c = run.Standard(2, 4).Save!;
        run.Send(c);
        await run.Queue.WhenIdle();
        var expected = change == "Undo" ? new[] { a.Media.Path, b.Media.Path, c.Media.Path } : new[] { prior.Path, c.Media.Path };
        Assert.Equal(expected.Order(), (await run.Index.ReadGalleryAsync(null, null)).Select(row => row.Path).Order());
        if (change == "Undo") run.AssertRetained(priorMedia);
        else priorMedia.Verify();
        c.Media.Verify();
    }



    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task Real_thirty_second_encoded_saves_combine_after_end_for_game_and_desktop(bool desktop, bool abort)
    {
        var root = Directory.CreateDirectory(Path.Combine(fixture.DirectoryPath, $"r{Interlocked.Increment(ref _runId)}")).FullName;
        var master = Path.Combine(root, "master.mp4");
        // Synthetic CBR padding exercises real encoded bytes without game capture or expensive noise encoding.
        await WaveBContinuityFixture.RunFfmpegAsync([
            "-f", "lavfi", "-i", "color=c=blue:s=640x360:r=30:d=36",
            "-f", "lavfi", "-i", "sine=frequency=431:sample_rate=48000:duration=36",
            "-c:v", "libx264", "-preset", "ultrafast", "-threads:v", "2", "-g", "30", "-bf", "0",
            "-b:v", "20M", "-minrate", "20M", "-maxrate", "20M", "-bufsize", "20M",
            "-x264-params", "nal-hrd=cbr:force-cfr=1", "-c:a", "aac", "-b:a", "160k", master]);
        var run = new Run(root, master, ReplayOverlapMode.CombineAfterRecording, null);
        var a = run.Standard(0, 30, sourceEndUs: 35_960_000, width: 640, height: 360, fps: 30).Save!;
        var b = run.Standard(5, 35, sourceEndUs: 35_960_000, width: 640, height: 360, fps: 30).Save!;
        Assert.True(a.Media.Stamp.Bytes + b.Media.Stamp.Bytes > 128L * 1024 * 1024,
            $"Expected real oversize inputs: {a.Media.Stamp.Bytes} + {b.Media.Stamp.Bytes}");
        int releases = 0;
        run.Queue.ReleaseViewersAsync = (_, _) => { releases++; return Task.FromResult(true); };
        run.Send(a with { Desktop = desktop }); run.Send(b with { Desktop = desktop });
        await run.Queue.WhenIdle();
        Assert.Equal(2, (await run.Index.ReadGalleryAsync(null, null)).Count);
        Assert.Equal(0, releases);
        if (abort) run.Queue.Abort(run.Session); else run.Queue.End(run.Session);
        await run.Queue.WhenIdle();
        if (abort) { a.Media.Verify(); b.Media.Verify(); Assert.Equal(0, releases); return; }
        Assert.Equal(1, releases);
        run.AssertRetained(a.Media); run.AssertRetained(b.Media);
        Assert.True(Assert.Single(await run.Index.ReadGalleryAsync(null, null)).IsCombined);
        Assert.True(await run.Index.UndoReplayUnionAsync(run.Settings, default));
        a.Media.Verify(); b.Media.Verify();
    }

    [Fact]
    public async Task Sixty_second_high_payload_measures_publication_and_after_session_union()
    {
        var root = Directory.CreateDirectory(Path.Combine(fixture.DirectoryPath, $"r{Interlocked.Increment(ref _runId)}")).FullName;
        var master = Path.Combine(root, "master.mp4");
        // Real encoded bytes at a representative bitrate; not a GPU capture benchmark.
        await WaveBContinuityFixture.RunFfmpegAsync([
            "-f", "lavfi", "-i", "color=c=blue:s=640x360:r=60:d=66",
            "-f", "lavfi", "-i", "sine=frequency=431:sample_rate=48000:duration=66",
            "-c:v", "libx264", "-preset", "ultrafast", "-threads:v", "2", "-g", "60", "-bf", "0",
            "-b:v", "24M", "-minrate", "24M", "-maxrate", "24M", "-bufsize", "24M",
            "-x264-params", "nal-hrd=cbr:force-cfr=1", "-c:a", "aac", "-b:a", "160k", master]);
        var run = new Run(root, master, ReplayOverlapMode.CombineAfterRecording, null);
        var timings = new List<string>();
        var a = run.Standard(0,60,sourceEndUs:65_980_000,width:640,height:360,fps:60,timings:timings).Save!;
        var b = run.Standard(5,65,sourceEndUs:65_980_000,width:640,height:360,fps:60,timings:timings).Save!;
        foreach (string timing in timings) evidence.WriteLine(timing);
        evidence.WriteLine($"Saved bytes: {a.Media.Stamp.Bytes} + {b.Media.Stamp.Bytes}");
        var elapsed=System.Diagnostics.Stopwatch.StartNew();
        run.Send(a); run.Send(b);
        await run.Queue.WhenIdle();
        evidence.WriteLine($"Live queue settlement: {elapsed.Elapsed.TotalMilliseconds:F0} ms");
        Assert.Equal(2, (await run.Index.ReadGalleryAsync(null, null)).Count);
        run.Queue.End(run.Session);
        await run.Queue.WhenIdle();
        Assert.True(Assert.Single(await run.Index.ReadGalleryAsync(null,null)).IsCombined);
        run.AssertRetained(a.Media); run.AssertRetained(b.Media);
        Assert.True(await run.Index.UndoReplayUnionAsync(run.Settings, default));
        a.Media.Verify(); b.Media.Verify();
        run.Queue.Abort(run.Session);
        await run.Queue.WhenIdle();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Slow_post_session_work_preserves_inputs_and_only_normal_end_retries(bool abort)
    {
        int attempts = 0;
        TimeSpan slow = TimeSpan.Zero;
        var run = await NewRunAsync(ReplayOverlapMode.CombineAfterRecording, (_, _) =>
        {
            if (Interlocked.Increment(ref attempts) == 1)
                Thread.Sleep(slow);
        });
        var a = run.Standard(0, 2).Save!;
        var b = run.Standard(1, 3).Save!;
        slow = TimeSpan.FromMilliseconds(200);
        run.Send(a); run.Send(b);
        await run.Queue.WhenIdle().WaitAsync(slow + TimeSpan.FromSeconds(20));
        Assert.Equal(0, attempts);
        Assert.Equal(2, (await run.Index.ReadGalleryAsync(null, null)).Count());
        a.Media.Verify(); b.Media.Verify();

        if (abort) run.Queue.Abort(run.Session);
        else run.Queue.End(run.Session);
        await run.Queue.WhenIdle().WaitAsync(TimeSpan.FromSeconds(30));
        var gallery = await run.Index.ReadGalleryAsync(null, null);
        if (abort)
        {
            Assert.Equal(0, attempts);
            Assert.Equal(2, gallery.Count());
            a.Media.Verify(); b.Media.Verify();
            return;
        }
        Assert.Equal(1, attempts);
        Assert.True(Assert.Single(gallery).IsCombined);
        Assert.True(await run.Index.UndoReplayUnionAsync(run.Settings, default));
        a.Media.Verify(); b.Media.Verify();
    }



    [Fact]
    public async Task Historical_extension_preserves_the_visible_predecessor_metadata()
    {
        var run = await NewRunAsync(ReplayOverlapMode.CombineAfterRecording);
        var a = run.Standard(0, 2).Save!;
        var b = run.Standard(1, 3).Save!;
        var predecessor = await run.PublishHistoricalAsync([a,b]);
        var prior = Assert.Single(await run.Index.ReadGalleryAsync(null, null));
        var priorMedia = MediaSource.Capture(prior.Path);
        await run.Index.SaveGalleryDetailsAsync(new(prior.Path, prior.Stamp, prior.Details) { Source = priorMedia.Stamp },
            prior.Details with { Title = "Edited union", IsFavorite = true, Tags = ["Retained"], Bookmarks = [new(.5, "Keep")] }, default);
        var next = run.Standard(2, 4).Save!;
        await run.PublishHistoricalAsync([a,b,next with { Details = next.Details with { Bookmarks = [new(1.25, "New")] } }], predecessor);
        var result = Assert.Single(await run.Index.ReadGalleryAsync(null, null));
        Assert.Equal("Edited union", result.Details.Title);
        Assert.True(result.Details.IsFavorite);
        Assert.Equal("Retained", Assert.Single(result.Details.Tags));
        Assert.Equal(new[] { (.5, "Keep"), (3.25, "New") }, result.Details.Bookmarks.Select(b => (b.Seconds, b.Label)));
        run.AssertRetained(priorMedia);
    }

    [System.Runtime.InteropServices.DllImport("kernel32.dll", CharSet=System.Runtime.InteropServices.CharSet.Unicode, SetLastError=true)]
    [return:System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.Bool)]
    private static extern bool CreateHardLinkW(string link, string existing, IntPtr security);

    [Fact]
    public async Task Original_cleanup_requires_confirmation_respects_links_and_survives_interruption()
    {
        var run = await NewRunAsync(ReplayOverlapMode.CombineAfterRecording);
        var a = run.Standard(0, 2).Save!;
        var b = run.Standard(1, 3).Save!;
        var predecessor = await run.PublishHistoricalAsync([a,b]);
        var first = Assert.Single(await run.Index.ReadCombinedSummariesAsync(default));
        await run.PublishHistoricalAsync([a,b,run.Standard(2, 4).Save!], predecessor);
        var combined = Assert.Single(await run.Index.ReadCombinedSummariesAsync(default));
        Assert.NotEqual(first.ResultId, combined.ResultId);
        var retained = await run.Index.ReadRetainedReplayInputsAsync(combined.ResultId, default);
        Assert.Equal(3, retained.Count);
        var output = MediaSource.Capture(Assert.Single(await run.Index.ReadGalleryAsync(null, null)).Path);
        var storage = Path.GetDirectoryName(retained.Values.First().Path)!;
        var before = Directory.GetFiles(storage).Select(MediaSource.Capture).ToArray();
        Assert.Equal(4, before.Length);
        var id = combined.ResultId;
        await Assert.ThrowsAsync<LibraryConflictException>(() => run.Index.PurgeCombinedOriginalsAsync(id, run.Settings, false, default));
        run.Settings.CombinedOriginalRetentionDays = 0;
        await run.Index.CleanupDueReplayOriginalsAsync(run.Settings, DateTime.UtcNow.AddDays(40), default);
        Assert.All(before, s => s.Verify()); // publication predated opt-in
        string alias = Path.Combine(run.Settings.ClipsFolder, "protected-link.mkv");
        Assert.True(CreateHardLinkW(alias, retained.Values.First().Path, IntPtr.Zero));
        try
        {
            await Assert.ThrowsAsync<LibraryConflictException>(() => run.Index.PurgeCombinedOriginalsAsync(id, run.Settings, true, default));
            Assert.True(Assert.Single(await run.Index.ReadCombinedSummariesAsync(default)).UndoAvailable);
        }
        finally { File.Delete(alias); }
        using (var cancelled = new CancellationTokenSource())
        {
            cancelled.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
                run.Index.PurgeCombinedOriginalsAsync(id, run.Settings, true, cancelled.Token));
        }
        Assert.All(before, s => s.Verify());
        await Assert.ThrowsAsync<IOException>(() => run.Index.PurgeCombinedOriginalsAsync(id, run.Settings, true, default,
            afterIntent: () => throw new IOException("simulated interruption after durable intent")));
        var reopened = new LibraryIndex(run.Database);
        Assert.False(Assert.Single(await reopened.ReadCombinedSummariesAsync(default)).UndoAvailable);
        Assert.False(await reopened.UndoReplayUnionAsync(run.Settings, default, id));
        var deleted = await reopened.PurgeCombinedOriginalsAsync(id, run.Settings, true, default);
        Assert.True(deleted.Complete);
        Assert.Equal(before.Length, deleted.Deleted);
        Assert.Equal(before.Sum(s => s.Stamp.Bytes), deleted.FileBytes);
        Assert.True(deleted.AllocatedBytes > 0);
        Assert.All(before, s => Assert.False(File.Exists(s.Path)));
        output.Verify();
        await fixture.AssertPackedContinuityAsync(output.Path, run.Master, 3_960_000);
        evidence.WriteLine($"Deleted {deleted.Deleted} verified files, {deleted.FileBytes} logical bytes, {deleted.AllocatedBytes} allocated bytes.");
        using (var media = File.OpenRead(output.Path))
            evidence.WriteLine($"Surviving combined MP4 SHA256: {Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(media))}");
        if (Environment.GetEnvironmentVariable("MUNINN_REPLAY_CLEANUP_EVIDENCE") is { Length: > 0 } directory)
        {
            File.Copy(output.Path, Path.Combine(directory, "combined-after-cleanup.mp4"), overwrite: false);
            File.Copy(run.Master, Path.Combine(directory, "continuous-source.mp4"), overwrite: false);
        }
        Assert.Single(await reopened.ReadGalleryAsync(null, null));
        Assert.True(Assert.Single(await reopened.ReadCombinedSummariesAsync(default)).CleanupComplete);
        Assert.Equal(0, (await reopened.PurgeCombinedOriginalsAsync(id, run.Settings, true, default)).AllocatedBytes);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(7)]
    [InlineData(30)]
    public async Task Retention_clock_starts_at_publication_and_never_pauses(int days)
    {
        var run = await NewRunAsync(ReplayOverlapMode.CombineAfterRecording);
        Assert.Equal(-1, run.Settings.CombinedOriginalRetentionDays);
        run.Settings.CombinedOriginalRetentionDays = days;
        run.Send(run.Standard(0, 2).Save!);
        run.Send(run.Standard(1, 3).Save!);
        run.Queue.End(run.Session);
        await run.Queue.WhenIdle();
        var combined = Assert.Single(await run.Index.ReadCombinedSummariesAsync(default));
        var retained = await run.Index.ReadRetainedReplayInputsAsync(combined.ResultId, default);
        var reopened = new LibraryIndex(run.Database);
        var due = combined.PublishedUtc.AddDays(days);
        await reopened.CleanupDueReplayOriginalsAsync(run.Settings, due.AddTicks(-1), default);
        Assert.All(retained.Values, s => s.Verify());
        run.Settings.CombinedOriginalRetentionDays = -1;
        await reopened.CleanupDueReplayOriginalsAsync(run.Settings, due, default);
        Assert.All(retained.Values, s => s.Verify());
        run.Settings.CombinedOriginalRetentionDays = days;
        await reopened.CleanupDueReplayOriginalsAsync(run.Settings, due, default);
        Assert.True(Assert.Single(await reopened.ReadCombinedSummariesAsync(default)).CleanupComplete);
        Assert.All(retained.Values, s => Assert.False(File.Exists(s.Path)));
    }

    [Fact]
    public async Task Immediate_retention_preserves_inputs_until_successful_stop()
    {
        var run = await NewRunAsync(ReplayOverlapMode.CombineAfterRecording);
        run.Settings.CombinedOriginalRetentionDays = 0;
        run.Send(run.Standard(0, 2).Save!);
        run.Send(run.Standard(1, 3).Save!);
        await run.Queue.WhenIdle();
        Assert.Empty(await run.Index.ReadCombinedSummariesAsync(default));
        Assert.Equal(2, run.PublicMedia().Length);
        run.Queue.End(run.Session);
        await run.Queue.WhenIdle();
        var result = Assert.Single(await run.Index.ReadCombinedSummariesAsync(default));
        Assert.True(result.CleanupComplete);
        Assert.False(result.UndoAvailable);
    }

    [Fact]
    public async Task Diagnostics_correlate_startup_AfterSession_desktop_proof_admission_union_timing_and_epoch_refusal()
    {
        bool prior = Log.Enabled;
        Log.SetEnabled(true);
        DiagnosticCursor cursor = default;
        await using var history = new DiagnosticSession(() => Task.FromResult<object>(new { status = "owned-generated-media-fixture" }),
            () => Log.ReadIncremental(ref cursor));
        try
        {
            var run = await NewRunAsync(ReplayOverlapMode.CombineAfterRecording);
            history.Start();
            Guid aId = Guid.NewGuid(), bId = Guid.NewGuid(), cId = Guid.NewGuid();
            var a = run.Standard(0, 2).Media;
            var b = run.Standard(1, 3).Media;
            var results = new List<string>(); run.Queue.Combined += results.Add;
            run.Queue.SavedStandard(run.Session, a, run.Details(0), run.Settings.OverlapMode,
                run.Settings.MaximumCombinedReplaySeconds, run.Settings.ClipsFolder, run.Queue.Version, desktop: true, diagnosticId: aId);
            await run.Queue.WhenIdle();
            run.Queue.SavedStandard(run.Session, b, run.Details(1), run.Settings.OverlapMode,
                run.Settings.MaximumCombinedReplaySeconds, run.Settings.ClipsFolder, run.Queue.Version, desktop: true, diagnosticId: bId);
            await run.Queue.WhenIdle(); Assert.Empty(results);
            var changedEpoch = run.Standard(0, 2, epoch: 19).Media;
            run.Queue.SavedStandard(run.Session, changedEpoch, run.Details(0), run.Settings.OverlapMode,
                run.Settings.MaximumCombinedReplaySeconds, run.Settings.ClipsFolder, run.Queue.Version, desktop: true, diagnosticId: cId);
            run.Queue.End(run.Session);
            await run.Queue.WhenIdle(); Assert.Single(results);
            await history.StopAsync();
            string bundle = Path.Combine(Path.GetDirectoryName(run.Master)!, "diagnostic-fixture.zip"); await history.ExportAsync(bundle);
            using var zip = System.IO.Compression.ZipFile.OpenRead(bundle);
            using var reader = new StreamReader(zip.GetEntry("overlap.jsonl")!.Open());
            string text = reader.ReadToEnd();
            var rows = text.Split('\n', StringSplitOptions.RemoveEmptyEntries)
                .Select(line => { using var row = System.Text.Json.JsonDocument.Parse(line); return row.RootElement.GetProperty("data").Clone(); })
                .Where(row => (row.TryGetProperty("session", out var session) || row.TryGetProperty("Session", out session)) && session.GetGuid() == run.Session).ToArray();
            Assert.Contains(rows, row => row.GetProperty("stage").GetString() == "queue" && row.GetProperty("reason").GetString() == "proof-admitted" && row.GetProperty("saveId").GetGuid() == aId);
            Assert.Contains(rows, row => row.TryGetProperty("reason", out var reason) && reason.GetString() == "group-eligible" && row.GetProperty("saveId").GetGuid() == bId);
            Assert.Contains(rows, row => row.TryGetProperty("reason", out var reason) && reason.GetString() == "source-epoch-mismatch" && row.GetProperty("saveId").GetGuid() == cId);
            var published = Assert.Single(rows, row => row.TryGetProperty("reason", out var reason) && reason.GetString() == "published");
            Assert.Contains(aId, published.GetProperty("saveIds").EnumerateArray().Select(id => id.GetGuid()));
            Assert.Contains(bId, published.GetProperty("saveIds").EnumerateArray().Select(id => id.GetGuid()));
            var timing = Assert.Single(rows, row => row.GetProperty("stage").GetString() == "union-timing");
            Assert.Equal(published.GetProperty("resultId").GetGuid(), timing.GetProperty("resultId").GetGuid());
            Assert.True(timing.GetProperty("stagingFlushMs").GetDouble() >= 0);
            Assert.True(timing.GetProperty("resultBytes").GetInt64() > 0);
            evidence.WriteLine(timing.GetRawText());
            if (Environment.GetEnvironmentVariable("MUNINN_DIAGNOSTIC_TEST_EVIDENCE") is { Length: > 0 } destination)
            {
                File.Copy(bundle, Path.Combine(destination, "owned-replay-union-bundle.zip"), overwrite: false);
                using var report = new StreamWriter(new FileStream(Path.Combine(destination, "owned-replay-union-timing.json"), FileMode.CreateNew));
                report.Write(timing.GetRawText());
            }
        }
        finally { await history.StopAsync(); Log.SetEnabled(prior); }
    }

    private async Task<Run> NewRunAsync(ReplayOverlapMode mode, Action<string, long>? checkFreeSpace = null,
        bool simulateActiveSession = false)
    {
        var root = Directory.CreateDirectory(Path.Combine(fixture.DirectoryPath, $"r{Interlocked.Increment(ref _runId)}")).FullName;
        var master = Path.Combine(root, "master.mp4");
        await fixture.WriteWindowAsync(master, WaveBContinuityFixture.Union, aac: true);
        return new(root, master, mode, checkFreeSpace, simulateActiveSession);
    }

    private sealed class Run
    {
        private readonly SharedReplayStore _store;
        private readonly ReplaySegmentCatalog _catalog;
        private readonly ReplayOverlapService _service;
        internal string Master { get; }
        private readonly object _gate = new();
        internal Guid Session { get; } = Guid.NewGuid();
        internal string Database { get; }
        internal LibraryIndex Index { get; }
        internal AppSettings Settings { get; }
        internal ReplayAutoConsolidation Queue { get; }

        internal Run(string root, string master, ReplayOverlapMode mode, Action<string, long>? checkFreeSpace, bool simulateActiveSession = false)
        {
            Master = master;
            string clips = Directory.CreateDirectory(Path.Combine(root, "Clips")).FullName;
            Settings = new() { ClipsFolder = clips, EnableLibraryIndex = true, OverlapMode = mode };
            Database = Path.Combine(root, "index.sqlite3");
            Index = new(Database);
            var catalog = new ReplaySegmentCatalog(Path.Combine(root, "sources.sqlite3"));
            _catalog = catalog;
            _store = new(clips, catalog);
            _service = new(Index, catalog, checkFreeSpace, simulateActiveSession ? session => session == Session : null);
            Queue = NewQueue();
        }

        internal ReplaySegmentCatalog Catalog => _catalog;
        internal ReplayOverlapService Service => _service;
        internal ReplayAutoConsolidation NewQueue() => new(() => _service, () => Settings);
        internal async Task<ReplayOverlapService.Published> PublishHistoricalAsync(
            ReplayAutoConsolidation.Save[] saves, ReplayOverlapService.Published? prior = null)
        {
            foreach (var save in prior == null ? saves : saves[^1..])
                Assert.True(await IndexRecordedAsync(save));
            var group = await Service.ReadRecordedAsync(saves, default, prior);
            return await Service.CombineRecordedAsync(group, prior, Settings, 600, publish => publish(), default);
        }

        internal void Send(ReplayAutoConsolidation.Save save) => Queue.Saved(save, Queue.Version);

        internal string[] PublicMedia() => Directory.EnumerateFiles(Settings.ClipsFolder, "*", SearchOption.AllDirectories)
            .Where(ClipLibrary.IsClipFile).Order().ToArray();

        internal void AssertRetained(MediaSource original)
        {
            Assert.False(File.Exists(original.Path));
            var area = Assert.IsType<ManagedLibraryArea>(ManagedLibraryArea.Find(Settings.ClipsFolder));
            string storage = Path.Combine(area.DirectoryPath, ReplayStorageJournal.Folder);
            Assert.Single(Directory.EnumerateFiles(storage).Select(MediaSource.Capture),
                candidate => candidate.Stamp == original.Stamp);
        }

        internal Task<ReplayOverlap.Group> ReadRecordedAsync(ReplayAutoConsolidation.Save[] saves) => _service.ReadRecordedAsync(saves, default);

        internal Task<bool> IndexRecordedAsync(ReplayAutoConsolidation.Save save) =>
            _service.IndexRecordedAsync(save, Settings, default);

        internal ClipDetails Details(int first) =>
            new(DateTimeOffset.UnixEpoch.AddSeconds(first), "Fixture") { RecordingSessionId = Session };

        internal ReplayAutoConsolidation.Save? Admit(MediaSource media, ClipDetails details, ReplayOverlapMode? mode = null) =>
            _service.AdmitStandard(media, details, mode ?? Settings.OverlapMode,
                Settings.MaximumCombinedReplaySeconds, Settings.ClipsFolder);

        /// <summary>Publishes a durable standard MKV with (or without) its private catalog packet proof.</summary>
        internal (MediaSource Media, ReplayAutoConsolidation.Save? Save) Standard(int first, int last, long epoch = 17,
            bool register = true, long sourceEndUs = 3_960_000, int width = 96, int height = 64, int fps = 25, List<string>? timings = null)
        {
            long start = first * 1_000_000L, end = Math.Min(last * 1_000_000L, sourceEndUs);
            string directory = Directory.CreateDirectory(Path.Combine(Settings.ClipsFolder, "Fixture")).FullName;
            string staged = ClipNaming.ReserveStagingPath(directory, ".mkv");
            string proof = _catalog.ReserveProofPath();
            var watch = timings!=null ? System.Diagnostics.Stopwatch.StartNew() : null;
            var span = ReplayOverlapMediaTests.Snapshot(Master, staged, start, end, epoch, proofPath: proof);
            double snapshotMs=watch?.Elapsed.TotalMilliseconds??0;
            CaptureEngine.ProofOwnership ownership;
            using (var handle = File.OpenHandle(proof, FileMode.Open, FileAccess.Read, FileShare.Read))
                Assert.True(StandardReplayPublication.TryDescribeCreatedProof(handle, out ownership));
            var receipt = new ReplaySaveReceipt(staged, "Fixture", Session, 2, null, TimeSpan.Zero,
                ReplayMarkers.Time(span.First), ReplayMarkers.Time(span.Last), epoch, epoch,
                DateTimeOffset.UnixEpoch.AddSeconds(first), []) { VideoOutput = register ? new(width, height, fps) : null };
            var timing=timings!=null ? new StandardReplayPublication.Timing() : null;
            string visible = StandardReplayPublication.Publish(receipt, directory, $"Standard {first}", () => true,
                _gate, _catalog, ownership, proof,timing);
            if(timing!=null)
                timings!.Add(FormattableString.Invariant($"Snapshot {snapshotMs:F0} ms, proof precheck {timing.ProofValidationMs:F0} ms, flush {timing.StagingFlushMs:F0} ms, rename {timing.RenameMs:F0} ms, proof registration/cleanup {timing.ProofRegistrationMs:F0} ms, elapsed {watch!.Elapsed.TotalMilliseconds:F0} ms"));
            var media = MediaSource.Capture(visible);
            return (media, Admit(media, Details(first)));
        }

        internal ReplayAutoConsolidation.Save Save(int first, int last, long epoch = 17, Guid? alternateSession = null,
            bool removeHistory = false)
        {
            var session = alternateSession ?? Session;
            long start = first * 1_000_000L, end = Math.Min(last * 1_000_000L, 3_960_000);
            var saved = _store.Save(session, epoch, start, end, Path.Combine(Settings.ClipsFolder, "Fixture"),
                $"Save {first}", DateTimeOffset.UnixEpoch.AddSeconds(first), "Fixture", (path, range) =>
                {
                    var span = ReplayOverlapMediaTests.Snapshot(Master, path, range.FirstUs, range.LastUs, epoch);
                    if (removeHistory)
                        ReplayOverlapMediaTests.RemoveHistory(SharedReplayStore.ProofPath(path));
                    return new(path, "Fixture", session, 2, null, TimeSpan.Zero, ReplayMarkers.Time(span.First),
                        ReplayMarkers.Time(span.Last), epoch, epoch, null, []) { VideoOutput = new(96, 64, 25) };
                }, () => true, _gate);
            var details = new ClipDetails(saved.Manifest.CapturedAt, "Fixture") { RecordingSessionId = session };
            return new(MediaSource.Capture(saved.Path), saved.Manifest, details,
                Settings.OverlapMode, Settings.MaximumCombinedReplaySeconds, Settings.ClipsFolder);
        }
    }
}
