using QuickClip.Gallery;
using QuickClip.Library;
using QuickClip.Media;
using QuickClip.Recording;

namespace QuickClip.Tests;

public sealed class ReplayAdmissionOrderTests
{
    private sealed class FakeQueue : IReplayAdmissionQueue
    {
        internal List<string> Calls { get; } = [];
        public long Version { get; set; } = 7;
        public void SavedStandard(Guid session, MediaSource media, ClipDetails details, ReplayOverlapMode mode,
            int limit, string root, long version, CancellationToken cancellation) =>
            Calls.Add($"save:{session}:{Path.GetFileName(media.Path)}:{mode}:{limit}:{version}:{cancellation.CanBeCanceled}");
        public void Break(Guid session, long version) => Calls.Add($"break:{session}:{version}");
        public void End(Guid session) => Calls.Add($"end:{session}");
        public void Abort(Guid session) => Calls.Add($"abort:{session}");
    }

    private static ReplayAdmissionOrder.Boundary Boundary(Guid session, long generation = 1,
        ReplayOverlapMode mode = ReplayOverlapMode.CombineAfterRecording, bool indexed = true, long version = 7) =>
        new(session, generation, mode, 120, @"C:\clips", version, indexed);

    private static MediaSource Media(string name) => new(@"C:\clips\" + name, default!);
    private static ClipDetails Details(Guid session) => new(DateTimeOffset.UnixEpoch, "Game") { RecordingSessionId = session };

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
    public void Separate_default_and_unindexed_sessions_never_touch_the_queue()
    {
        var queue = new FakeQueue();
        var order = new ReplayAdmissionOrder(queue);
        var session = Guid.NewGuid();
        Assert.False(order.Saved(Boundary(session, mode: ReplayOverlapMode.Separate), true, null, Details(session)));
        Assert.False(order.Saved(Boundary(session, indexed: false), true, Media("a.mkv"), Details(session)));
        Assert.False(order.Saved(Boundary(session, mode: ReplayOverlapMode.ExtendPrevious, indexed: false), true, Media("b.mkv"), Details(session)));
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

public sealed class ReplayAutoConsolidationTests(WaveBContinuityFixture fixture) : IClassFixture<WaveBContinuityFixture>
{
    private static int _runId;

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Rapid_saves_publish_one_verified_union_and_Undo_restores_originals(bool defer)
    {
        var run = await NewRunAsync(defer ? ReplayOverlapMode.CombineAfterRecording : ReplayOverlapMode.ExtendPrevious);
        var a = run.Save(0, 2);
        var b = run.Save(1, 3);
        var c = run.Save(2, 4);
        var draft = new ClipEditDraft(0, 1, 0.5, false, [], null);
        var playback = SharedReplayManifest.Read(a.Media.Path).OpenMpvEdl(a.Media.Path, run.Settings);
        using var originalLease = playback.Sources;
        IDisposable? priorLease = null;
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
            else
            {
                Assert.Contains(clips, clip => clip.Path == Assert.Single(results));
                releases.Add(ReleaseAsync(priorLease!));
            }
            return true;
        };
        run.Queue.Combined += path =>
        {
            results.Add(path);
            if (!defer && results.Count == 1)
                priorLease = SharedReplayManifest.Read(path).OpenMpvEdl(path, run.Settings).Sources;
        };
        try
        {
            run.Send(a);
            run.Send(b);
            run.Send(c);
            if (defer)
            {
                await run.Queue.WhenIdle();
                Assert.Equal(3, (await run.Index.ReadGalleryAsync(null, null)).Count);
                Assert.Empty(results);
                run.Queue.End(run.Session);
            }
            await run.Queue.WhenIdle();
            await Task.WhenAll(releases);
            Assert.Equal(defer ? 1 : 2, results.Count);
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
            if (!defer)
            {
                Assert.Equal(new[] { results[0], c.Media.Path }.Order(),
                    (await reopened.ReadGalleryAsync(null, null)).Select(row => row.Path).Order());
                Assert.True(await reopened.UndoReplayUnionAsync(run.Settings, default));
            }
            Assert.Equal(originalRows.Values.Select(row => row.Details.IndexId).Order(),
                (await reopened.ReadGalleryAsync(null, null)).Select(row => row.Details.IndexId).Order());
            Assert.Equal(draft.Serialize(), (await reopened.ReadEditDraftAsync(a.Media.Path, a.Media.Stamp))?.Payload);
            foreach (var original in new[] { a, b, c }) original.Media.Verify();
        }
        finally { priorLease?.Dispose(); }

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
        var run = await NewRunAsync(ReplayOverlapMode.ExtendPrevious, scenario == "low disk" ?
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
        queue.Saved(next with { Cancellation = cancellation.Token }, queue.Version);
        await queue.WhenIdle();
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
    public async Task Delete_during_viewer_flush_fences_publication_even_when_the_file_is_restored()
    {
        var run = await NewRunAsync(ReplayOverlapMode.ExtendPrevious);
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
        var run = await NewRunAsync(ReplayOverlapMode.ExtendPrevious);
        var a = run.Save(0, 2);
        var b = run.Save(1, 3);
        await run.IndexRecordedAsync(a with
        {
            Details = a.Details with { Tags = ["Removed"], Bookmarks = [new(1, "Removed")], IsFavorite = true }
        });
        run.Send(a);
        run.Send(b);
        await run.Queue.WhenIdle();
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
        run.Send(c with { Details = c.Details with { Bookmarks = [new(0.25, "Overlap"), new(1.25, "New coverage")] } });
        await run.Queue.WhenIdle();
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
        var run = await NewRunAsync(ReplayOverlapMode.ExtendPrevious);
        var a = run.Save(0, 2);
        var b = run.Save(1, 3);
        run.Send(a);
        run.Send(b);
        await run.Queue.WhenIdle();
        var older = Assert.Single(await run.Index.ReadGalleryAsync(null, null));
        var session = Guid.NewGuid();
        var c = run.Save(0, 2, alternateSession: session);
        var d = run.Save(1, 3, alternateSession: session);
        run.Send(c);
        run.Send(d);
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
        var run = await NewRunAsync(ReplayOverlapMode.ExtendPrevious);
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
        await run.Queue.WhenIdle();
        var rows = await run.Index.ReadGalleryAsync(null, null);
        if (release) Assert.True(SharedReplayManifest.IsCombinedPath(Assert.Single(rows).Path));
        else Assert.Equal(new[] { first.Media.Path, next.Media.Path }.Order(), rows.Select(row => row.Path).Order());
        alias.Verify();
    }

    [Fact]
    public async Task Extending_a_combined_clip_with_its_own_draft_keeps_both_visible()
    {
        var run = await NewRunAsync(ReplayOverlapMode.ExtendPrevious);
        run.Send(run.Save(0, 2));
        run.Send(run.Save(1, 3));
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
        Assert.Empty(Directory.EnumerateFiles(run.Settings.ClipsFolder, "*", SearchOption.AllDirectories)
            .Where(SharedReplayManifest.IsManifest));

        Assert.Null(run.Admit(media, run.Details(0), ReplayOverlapMode.Separate));
        Assert.NotNull(run.Admit(media, run.Details(0), ReplayOverlapMode.ExtendPrevious));
        Assert.Null(run.Admit(media, new ClipDetails(DateTimeOffset.UnixEpoch, "Fixture") { RecordingSessionId = Guid.NewGuid() }));
        Assert.Null(run.Admit(media, new ClipDetails(DateTimeOffset.UnixEpoch, "Fixture")));
        var (unregistered, refused) = run.Standard(1, 3, register: false);
        Assert.True(File.Exists(unregistered.Path));
        Assert.Null(refused);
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
    public async Task Deferred_saves_keep_captured_policy_when_switching_to_live_extension()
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
        run.Settings.OverlapMode = ReplayOverlapMode.ExtendPrevious;
        var c = run.Standard(0, 2, epoch: 18).Save!;
        var d = run.Standard(1, 4, epoch: 18).Save!;
        run.Send(c);
        run.Send(d);
        await run.Queue.WhenIdle();
        var live = Assert.Single(results);
        Assert.Equal(3, (await run.Index.ReadGalleryAsync(null, null)).Count);
        run.Queue.End(run.Session);
        await run.Queue.WhenIdle();
        Assert.Equal(2, results.Count);
        Assert.Equal(results.Order(), (await run.Index.ReadGalleryAsync(null, null)).Select(row => row.Path).Order());
        await fixture.AssertPackedContinuityAsync(live, run.Master, 3_960_000);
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
        run.Settings.OverlapMode = combines ? ReplayOverlapMode.ExtendPrevious : ReplayOverlapMode.Separate;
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
    public async Task Standard_rapid_saves_extend_before_End_and_Undo_restores_exact_predecessor()
    {
        var run = await NewRunAsync(ReplayOverlapMode.ExtendPrevious);
        var a = run.Standard(0, 2).Media;
        var b = run.Standard(1, 3).Media;
        var c = run.Standard(2, 4).Media;
        var results = new List<string>();
        run.Queue.Combined += results.Add;
        var order = new ReplayAdmissionOrder(run.Queue);
        foreach (var (source, first) in new[] { (a, 0), (b, 1), (c, 2) })
            Assert.True(order.Saved(order.Capture(run.Session, 1, run.Settings, personal: true), true, source, run.Details(first)));
        await run.Queue.WhenIdle();
        Assert.Equal(2, results.Count);
        var union = Assert.Single(await run.Index.ReadGalleryAsync(null, null));
        Assert.Equal(results[1], union.Path);
        Assert.Equal(3.96, union.Duration);
        Assert.Equal([union.Path], run.PublicMedia());
        foreach (var source in new[] { a, b, c }) run.AssertRetained(source);
        await fixture.AssertPackedContinuityAsync(union.Path, run.Master, 3_960_000);
        var reopened = new LibraryIndex(run.Database);
        Assert.True(await reopened.UndoReplayUnionAsync(run.Settings, default));
        Assert.Equal(new[] { results[0], c.Path }.Order(), (await reopened.ReadGalleryAsync(null, null)).Select(row => row.Path).Order());
        Assert.Equal(new[] { results[0], c.Path }.Order(), run.PublicMedia());
        Assert.True(await reopened.UndoReplayUnionAsync(run.Settings, default));
        Assert.Equal(new[] { a.Path, b.Path, c.Path }.Order(), (await reopened.ReadGalleryAsync(null, null)).Select(row => row.Path).Order());
        Assert.Equal(new[] { a.Path, b.Path, c.Path }.Order(), run.PublicMedia());
        order.Ended(run.Session, stopped: true);
        await run.Queue.WhenIdle();
        Assert.Equal(2, results.Count);
        foreach (var source in new[] { a, b, c }) source.Verify();
    }

    [Theory]
    [InlineData("delete at pack")]
    [InlineData("cancel at pack")]
    [InlineData("viewer retained")]
    [InlineData("viewer refused")]
    [InlineData("epoch changed")]
    [InlineData("restart")]
    [InlineData("unregistered")]
    public async Task Standard_live_union_refusal_keeps_durable_originals(string scenario)
    {
        Run? run = null;
        MediaSource? a = null;
        using var cancellation = new CancellationTokenSource();
        bool packAttempted = false;
        run = await NewRunAsync(ReplayOverlapMode.ExtendPrevious, (_, _) =>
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
        var run = await NewRunAsync(ReplayOverlapMode.ExtendPrevious);
        var a = run.Standard(0, 2).Save!;
        var b = run.Standard(1, 3).Save!;
        run.Send(a); run.Send(b);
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
    [InlineData(30, 16_000_000, true)]
    [InlineData(30, 25_600_000, false)]
    [InlineData(60, 16_000_000, false)]
    public void Live_media_preflight_at_realistic_target_bitrates(int seconds, long videoBitsPerSecond, bool expected)
    {
        // Two full saved clips, two 160-kbit audio tracks. Estimates, not actual encoder output.
        long bytes = seconds * (videoBitsPerSecond + 320_000) / 8;
        Assert.Equal(expected, ReplayOverlapService.WithinLiveStandardMediaBudget([bytes, bytes]));
        Assert.False(ReplayOverlapService.WithinLiveStandardMediaBudget([long.MaxValue, long.MaxValue]));
        Assert.False(ReplayOverlapService.WithinLiveStandardMediaBudget([0, 1]));
        Assert.False(ReplayOverlapService.WithinLiveStandardMediaBudget([ReplayOverlapService.MaxLiveStandardInputBytes - 1, 1]));
        Assert.False(ReplayOverlapService.WithinLiveStandardMediaBudget([1]));
    }

    [Fact]
    public async Task Real_thirty_second_encoded_saves_over_budget_remain_independent()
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
        var run = new Run(root, master, ReplayOverlapMode.ExtendPrevious, null);
        var a = run.Standard(0, 30, sourceEndUs: 35_960_000, width: 640, height: 360, fps: 30).Save!;
        var b = run.Standard(5, 35, sourceEndUs: 35_960_000, width: 640, height: 360, fps: 30).Save!;
        Assert.True(a.Media.Stamp.Bytes + b.Media.Stamp.Bytes > ReplayOverlapService.MaxLiveStandardInputBytes,
            $"Expected real oversize inputs: {a.Media.Stamp.Bytes} + {b.Media.Stamp.Bytes}");
        int releases = 0;
        run.Queue.ReleaseViewersAsync = (_, _) => { releases++; return Task.FromResult(true); };
        run.Send(a); run.Send(b);
        await run.Queue.WhenIdle();
        Assert.Equal(0, releases);
        Assert.Equal(new[] { a.Media.Path, b.Media.Path }.Order(),
            (await run.Index.ReadGalleryAsync(null, null)).Select(row => row.Path).Order());
        a.Media.Verify(); b.Media.Verify();
    }

    [Fact]
    public async Task Standard_live_budget_counts_covered_inputs_and_proofs()
    {
        var run = await NewRunAsync(ReplayOverlapMode.ExtendPrevious);
        var a = run.Standard(0, 3).Save!;
        var b = run.Standard(1, 2).Save!;
        Assert.True(await run.IndexRecordedAsync(a));
        Assert.True(await run.IndexRecordedAsync(b));
        var group = await run.ReadRecordedAsync([a, b]);
        Assert.Single(group.Covered);
        Assert.True(ReplayOverlapService.WithinLiveStandardBudget(group));
        var covered = group.Covered[0];
        var packet = Assert.Single(covered.PacketSources);
        var excessive = packet with { PacketCount = (int)ReplayOverlapService.MaxLiveStandardPackets };
        var tooMany = new ReplayOverlap.Group(group.Clips.Select(c => c == covered ? c with { PacketSources = [excessive] } : c).ToArray());
        Assert.False(ReplayOverlapService.WithinLiveStandardBudget(tooMany));
        var hugeProof = packet.Proof with { Stamp = packet.Proof.Stamp with { Bytes = ReplayOverlapService.MaxLiveStandardInputBytes } };
        var tooLarge = new ReplayOverlap.Group(group.Clips.Select(c => c == covered ? c with { PacketSources = [packet with { Proof = hugeProof }] } : c).ToArray());
        Assert.False(ReplayOverlapService.WithinLiveStandardBudget(tooLarge));
        Assert.False(ReplayOverlapService.WithinLiveStandardBudget(new(Enumerable.Repeat(group.Clips[0], ReplayOverlapService.MaxLiveStandardClips + 1).ToArray())));
    }

    [Fact]
    public async Task Standard_live_extension_preserves_the_visible_predecessor_metadata()
    {
        var run = await NewRunAsync(ReplayOverlapMode.ExtendPrevious);
        run.Send(run.Standard(0, 2).Save!);
        run.Send(run.Standard(1, 3).Save!);
        await run.Queue.WhenIdle();
        var prior = Assert.Single(await run.Index.ReadGalleryAsync(null, null));
        var priorMedia = MediaSource.Capture(prior.Path);
        await run.Index.SaveGalleryDetailsAsync(new(prior.Path, prior.Stamp, prior.Details) { Source = priorMedia.Stamp },
            prior.Details with { Title = "Edited union", IsFavorite = true, Tags = ["Retained"], Bookmarks = [new(.5, "Keep")] }, default);
        var next = run.Standard(2, 4).Save!;
        run.Send(next with { Details = next.Details with { Bookmarks = [new(1.25, "New")] } });
        await run.Queue.WhenIdle();
        var result = Assert.Single(await run.Index.ReadGalleryAsync(null, null));
        Assert.Equal("Edited union", result.Details.Title);
        Assert.True(result.Details.IsFavorite);
        Assert.Equal("Retained", Assert.Single(result.Details.Tags));
        Assert.Equal(new[] { (.5, "Keep"), (3.25, "New") }, result.Details.Bookmarks.Select(b => (b.Seconds, b.Label)));
        run.AssertRetained(priorMedia);
    }

    private async Task<Run> NewRunAsync(ReplayOverlapMode mode, Action<string, long>? checkFreeSpace = null)
    {
        var root = Directory.CreateDirectory(Path.Combine(fixture.DirectoryPath, $"r{Interlocked.Increment(ref _runId)}")).FullName;
        var master = Path.Combine(root, "master.mp4");
        await fixture.WriteWindowAsync(master, WaveBContinuityFixture.Union, aac: true);
        return new(root, master, mode, checkFreeSpace);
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

        internal Run(string root, string master, ReplayOverlapMode mode, Action<string, long>? checkFreeSpace)
        {
            Master = master;
            string clips = Directory.CreateDirectory(Path.Combine(root, "Clips")).FullName;
            Settings = new() { ClipsFolder = clips, EnableLibraryIndex = true, OverlapMode = mode };
            Database = Path.Combine(root, "index.sqlite3");
            Index = new(Database);
            var catalog = new ReplaySegmentCatalog(Path.Combine(root, "sources.sqlite3"));
            _catalog = catalog;
            _store = new(clips, catalog);
            _service = new(Index, catalog, checkFreeSpace);
            Queue = NewQueue();
        }

        internal ReplayAutoConsolidation NewQueue() => new(() => _service, () => Settings);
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
            bool register = true, long sourceEndUs = 3_960_000, int width = 96, int height = 64, int fps = 25)
        {
            long start = first * 1_000_000L, end = Math.Min(last * 1_000_000L, sourceEndUs);
            string directory = Directory.CreateDirectory(Path.Combine(Settings.ClipsFolder, "Fixture")).FullName;
            string staged = ClipNaming.ReserveStagingPath(directory, ".mkv");
            string proof = _catalog.ReserveProofPath();
            var span = ReplayOverlapMediaTests.Snapshot(Master, staged, start, end, epoch, proofPath: proof);
            CaptureEngine.ProofOwnership ownership;
            using (var handle = File.OpenHandle(proof, FileMode.Open, FileAccess.Read, FileShare.Read))
                Assert.True(StandardReplayPublication.TryDescribeCreatedProof(handle, out ownership));
            var receipt = new ReplaySaveReceipt(staged, "Fixture", Session, 2, null, TimeSpan.Zero,
                ReplayMarkers.Time(span.First), ReplayMarkers.Time(span.Last), epoch, epoch,
                DateTimeOffset.UnixEpoch.AddSeconds(first), []) { VideoOutput = register ? new(width, height, fps) : null };
            string visible = StandardReplayPublication.Publish(receipt, directory, $"Standard {first}", () => true,
                _gate, _catalog, ownership, proof);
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
