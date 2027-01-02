using System.Security.Cryptography;
using Muninn.Gallery;
using Muninn.Library;
using Muninn.Media;
using Muninn.Recording;

namespace Muninn.Tests;

[Collection("media")]
public sealed class LibraryRemuxTests(MediaFixture media)
{
    [Fact]
    public async Task Fresh_remux_waits_for_transient_source_lock_before_planning()
    {
        var f = await Fixture();
        var source = MediaSource.Capture(f.Source);
        var details = ClipDetailsStore.Read(new FileInfo(f.Source), "", null);
        var jobs = new MediaJobs(MediaOwnership.Current, () => 1);
        try
        {
            using var blocker = File.Open(f.Source, FileMode.Open, FileAccess.Read, FileShare.None);
            var remux = f.Index.RemuxFreshRecordingAsync(source, details, f.Catalog, () => f.Settings, jobs, default);
            await Task.Delay(350);
            blocker.Dispose();
            Assert.Equal(LibraryIndex.RemuxStatus.Completed, (await remux)?.Status);
            Assert.Single(await f.Index.RemuxInventoryAsync(f.Settings, default));
        }
        finally { await jobs.StopAsync(); }
    }

    private async Task<(string Root, string Source, string Db, LibraryIndex Index, Guid RootId,
        ReplaySegmentCatalog Catalog, AppSettings Settings)> Fixture()
    {
        string name = Guid.NewGuid().ToString("N")[..8];
        string root = Directory.CreateDirectory(media.Out("remux-" + name)).FullName;
        string source = Path.Combine(root, "original.mkv");
        await MediaFixture.WriteRemuxMkvAsync(source);
        string db = media.Out(name + ".sqlite3");
        ClipDetailsStore.Write(source, new(DateTimeOffset.UnixEpoch.AddDays(7), "Fixture", "Original")
        {
            GameId = "steam:220", RecordingSessionId = Guid.NewGuid(),
            InitialAudioMix = [new(0, "Mic", 75), new(1, "Desktop", 110)],
            RecordedDurationSeconds = 1
        });
        var index = new LibraryIndex(db, Path.Combine(AppProfile.LocalDirectory, "clip-details"));
        var rootId = await index.RegisterRootAsync(root);
        await index.ReconcileAsync(rootId);
        return (root, source, db, index, rootId, new(media.Out(name + "-proof.sqlite3")), new() { ClipsFolder = root });
    }

    [Fact]
    public async Task Badge_reads_only_authorized_index_candidates_even_when_the_MKV_is_locked()
    {
        var f = await Fixture();
        var row = Assert.Single(await f.Index.ReadGalleryAsync(f.RootId, null));
        Task<int> Count(Guid[]? ids) => f.Index.CountRemuxCandidatesAsync(() => f.Settings, ids, default);
        using var exclusive = File.Open(f.Source, FileMode.Open, FileAccess.Read, FileShare.None);
        Assert.Equal(1, await Count(null));
        Assert.Equal(1, await Count([row.Details.IndexId!.Value]));
        Assert.Equal(0, await Count([]));
        Assert.Equal(0, await Count([Guid.NewGuid()]));
        f.Settings.ClipsFolder = media.Out("other-" + Guid.NewGuid().ToString("N"));
        Assert.Equal(0, await Count(null));
    }

    private static string Hash(string path) => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path)));

    [Theory]
    [InlineData("cancel")]
    [InlineData("crash")]
    [InlineData("crash-owned")]
    [InlineData("crash-foreign")]
    public async Task An_interrupted_early_copy_leaves_nothing_but_what_it_cannot_prove_is_its_own(string interruption)
    {
        var f = await Fixture();
        string directory = Directory.CreateDirectory(Path.Combine(f.Root, "transfer", ReplayStorageJournal.Folder)).FullName;
        string owner = Path.Combine(directory, "storage-receipt.json");
        long bytes = new FileInfo(f.Source).Length;
        using var cancellation = new CancellationTokenSource();
        if (interruption == "cancel") cancellation.Cancel();
        var transfer = RemuxTransfer.Start(f.Source, bytes, directory, owner, background: false, cancellation.Token);
        if (interruption == "cancel")
        {
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => transfer.Completion);
            transfer.Dispose();
            Assert.Empty(Directory.GetFiles(directory));
            return;
        }

        // A crash never disposes: only the on-disk receipt is left to identify the copy.
        var (copy, hash) = await transfer.Completion;
        Assert.Equal(Hash(f.Source), hash);
        if (interruption == "crash-owned") File.WriteAllText(owner, "pending");
        if (interruption == "crash-foreign")
        {
            File.Delete(copy.Path);
            File.WriteAllText(copy.Path, "someone else's file");
        }
        MediaStaging.RecoverEntries();
        Assert.Equal(interruption != "crash", File.Exists(copy.Path));
        if (interruption != "crash-owned") return;
        File.Delete(owner);
        MediaStaging.RecoverEntries();
        Assert.False(File.Exists(copy.Path));
        Assert.True(File.Exists(f.Source));
    }

    [Fact]
    public async Task A_save_arriving_mid_conversion_keeps_the_work_and_the_commit_waits_for_it()
    {
        var f = await Fixture();
        var source = MediaSource.Capture(f.Source);
        var details = ClipDetailsStore.Read(new FileInfo(f.Source), "", null);
        var gate = new ReplaySaveGate();
        var saving = new TaskCompletionSource<int?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var reachedCommit = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var jobs = new MediaJobs(MediaOwnership.Current, () => 1);
        try
        {
            await using var attempt = new AutomaticRemuxAttempt((1, 1));
            var save = gate.RunAsync<int>(() => saving.Task, default);
            var conversion = f.Index.RemuxFreshRecordingAsync(source, details, f.Catalog, () => f.Settings,
                jobs, attempt.Token, beginAutomaticCommit: () => attempt.RequireAdmission(attempt.TryBeginCommit()),
                awaitSaves: cancel => { reachedCommit.TrySetResult(); return gate.WhenIdleAsync().WaitAsync(cancel); });
            await reachedCommit.Task.WaitAsync(TimeSpan.FromSeconds(60));
            await Task.Delay(250);
            Assert.False(conversion.IsCompleted);
            source.Verify();
            Assert.False(File.Exists(Path.ChangeExtension(f.Source, ".mp4")));

            saving.SetResult(1);
            await save;
            var completed = await conversion.WaitAsync(TimeSpan.FromSeconds(60));
            Assert.Equal(LibraryIndex.RemuxStatus.Completed, completed?.Status);
            Assert.True(File.Exists(completed!.Output));
            Assert.False(File.Exists(f.Source));
            Assert.True(Assert.Single(await f.Index.RemuxInventoryAsync(f.Settings, default)).CanUndo);
        }
        finally { saving.TrySetResult(1); await jobs.StopAsync(); }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Recorder_refusal_at_handoff_defers_quietly_then_commits_exactly_once(bool occupiedName)
    {
        var f = await Fixture();
        string canonical = Path.ChangeExtension(f.Source, ".mp4");
        string destination = occupiedName ? Path.Combine(f.Root, "original (2).mp4") : canonical;
        string? occupiedHash = null;
        if (occupiedName)
        {
            File.Copy(media.TwoTracks, canonical);
            occupiedHash = Hash(canonical);
            await f.Index.ReconcileAsync(f.RootId);
        }
        var source = MediaSource.Capture(f.Source);
        var details = ClipDetailsStore.Read(new FileInfo(f.Source), "", null);
        string hash = Hash(f.Source);
        var jobs = new MediaJobs(MediaOwnership.Current, () => 1);
        int notices = 0;
        jobs.Terminal += _ => notices++;
        try
        {
            await using var busy = new AutomaticRemuxAttempt((1, 1));
            var paused = await f.Index.RemuxFreshRecordingAsync(source, details, f.Catalog, () => f.Settings,
                jobs, busy.Token, beginAutomaticCommit: () => busy.RequireAdmission(false));
            Assert.True(busy.ShouldRetry(paused), paused?.Error);
            Assert.Empty(jobs.Snapshot());
            Assert.Equal(0, notices);
            source.Verify();
            Assert.Equal(hash, Hash(f.Source));
            Assert.False(File.Exists(destination));
            if (occupiedName) Assert.Equal(occupiedHash, Hash(canonical));
            Assert.Empty(await f.Index.RemuxInventoryAsync(f.Settings, default));

            await using var idle = new AutomaticRemuxAttempt((2, 2));
            var completed = await f.Index.RemuxFreshRecordingAsync(source, details, f.Catalog, () => f.Settings,
                jobs, idle.Token, beginAutomaticCommit: () => idle.RequireAdmission(idle.TryBeginCommit()));
            Assert.Equal(LibraryIndex.RemuxStatus.Completed, completed?.Status);
            Assert.Equal(destination, completed?.Output);
            if (occupiedName) Assert.Equal(occupiedHash, Hash(canonical));
            Assert.False(idle.ShouldRetry(completed));
            Assert.Equal(1, notices);
            Assert.True(Assert.Single(jobs.Snapshot()).CanReveal);
            Assert.True(Assert.Single(await f.Index.RemuxInventoryAsync(f.Settings, default)).CanUndo);
            Assert.False(f.Index.RemuxRecoveryPending);
        }
        finally { await jobs.StopAsync(); }
    }

    [Fact]
    public async Task Automatic_handoff_refusal_keeps_the_original_explicitly_eligible()
    {
        var f = await Fixture();
        var original = MediaSource.Capture(f.Source);
        string hash = Hash(f.Source);
        var before = Assert.Single(await f.Index.ReadGalleryAsync(f.RootId, null));
        var plan = await f.Index.PlanRemuxAsync(f.Catalog, () => f.Settings, null, default);
        Assert.Single(plan.Eligible);

        var jobs = new MediaJobs(MediaOwnership.Current, () => 1);
        var results = new List<LibraryIndex.RemuxResult>();
        const string refused = "Fixture recorder became busy before replacement.";
        int claims = 0;

        await foreach (var result in f.Index.RemuxBatchAsync(plan, f.Catalog, () => f.Settings,
            jobs, default, beginAutomaticCommit: () =>
            {
                Interlocked.Increment(ref claims);
                throw new LibraryConflictException(refused);
            }))
            results.Add(result);

        Assert.Equal(1, claims);
        var failure = Assert.Single(results);
        Assert.Contains(refused, failure.Error!);
        Assert.False(failure.IndexChanged);
        Assert.False(failure.RecoveryPending);
        Assert.False(File.Exists(Path.ChangeExtension(f.Source, ".mp4")));
        original.Verify();
        Assert.Equal(hash, Hash(f.Source));

        var reopened = new LibraryIndex(f.Db);
        var explicitPlan = await reopened.PlanRemuxAsync(f.Catalog, () => f.Settings, null, default);
        var eligible = Assert.Single(explicitPlan.Eligible);
        Assert.Equal(before.Details.IndexId, eligible.ClipId);
        Assert.Equal(original, eligible.Media.Source);
        Assert.Equal(hash, eligible.SourceSha256);
    }

    [Fact]
    public async Task Indexed_same_stem_mp4_leaves_original_eligible_for_remux_to_a_free_sibling()
    {
        var f = await Fixture();
        var original = MediaSource.Capture(f.Source);
        string originalHash = Hash(f.Source);
        var before = Assert.Single(await f.Index.ReadGalleryAsync(f.RootId, null));
        Guid clipId = before.Details.IndexId!.Value;
        string occupied = Path.ChangeExtension(f.Source, ".mp4");
        var control = await f.Index.PlanRemuxAsync(f.Catalog, () => f.Settings, [clipId], default);
        Assert.Empty(control.Rejected);
        Assert.Equal(occupied, Assert.Single(control.Eligible).Media.Destination);

        File.Copy(media.TwoTracks, occupied);
        var unrelated = MediaSource.Capture(occupied);
        string unrelatedHash = Hash(occupied);
        await f.Index.ReconcileAsync(f.RootId);
        var rows = await f.Index.ReadGalleryAsync(f.RootId, null);
        var sourceRow = Assert.Single(rows.Where(row => row.Path == f.Source));
        var unrelatedRow = Assert.Single(rows.Where(row => row.Path == occupied));
        Assert.Equal(clipId, sourceRow.Details.IndexId);
        Guid unrelatedId = unrelatedRow.Details.IndexId!.Value;
        Assert.NotEqual(clipId, unrelatedId);

        var plan = await f.Index.PlanRemuxAsync(f.Catalog, () => f.Settings, [clipId], default);
        original.Verify();
        unrelated.Verify();
        Assert.Equal(originalHash, Hash(f.Source));
        Assert.Equal(unrelatedHash, Hash(occupied));
        Assert.False(f.Index.RemuxRecoveryPending);

        Assert.True(plan.Rejected.Length == 0, string.Join(Environment.NewLine, plan.Rejected.Select(item => item.Reason)));
        var candidate = Assert.Single(plan.Eligible);
        Assert.Equal(clipId, candidate.ClipId);
        Assert.Equal(sourceRow.Details.IndexRevision, candidate.Revision);
        Assert.Equal(original, candidate.Media.Source);
        Assert.Equal(originalHash, candidate.SourceSha256);
        string destination = candidate.Media.Destination;
        Assert.True(SavedRecordingFolders.Paths.Equals(f.Root, Path.GetDirectoryName(destination)));
        Assert.Equal(".mp4", Path.GetExtension(destination));
        Assert.False(SavedRecordingFolders.Paths.Equals(occupied, destination));
        Assert.Equal(ClipAvailability.Missing, LibraryFiles.InspectPath(destination, directory: false));

        var jobs = new MediaJobs(MediaOwnership.Current, () => 1);
        try
        {
            var results = new List<LibraryIndex.RemuxResult>();
            await foreach (var result in f.Index.RemuxBatchAsync(plan, f.Catalog, () => f.Settings, jobs, default))
                results.Add(result);

            var completed = Assert.Single(results);
            unrelated.Verify();
            Assert.Equal(unrelatedHash, Hash(occupied));
            Assert.True(completed.Status == LibraryIndex.RemuxStatus.Completed, completed.Error);
            Assert.Equal(destination, completed.Output);
            Assert.False(File.Exists(f.Source));
            string journalStorage = Path.Combine(f.Root, ManagedLibraryArea.PreferredName, ReplayStorageJournal.Folder);
            string retained = Assert.Single(Directory.GetFiles(journalStorage, "*.mkv"));
            (original with { Path = retained }).Verify();
            Assert.Equal(originalHash, Hash(retained));

            var reopened = new LibraryIndex(f.Db);
            Assert.False(reopened.RemuxRecoveryPending);
            var after = await reopened.ReadGalleryAsync(f.RootId, null);
            Assert.Equal(2, after.Count);
            Assert.Equal(clipId, Assert.Single(after.Where(row => row.Path == destination)).Details.IndexId);
            Assert.Equal(unrelatedId, Assert.Single(after.Where(row => row.Path == occupied)).Details.IndexId);
        }
        finally { await jobs.StopAsync(); }
    }

    [Fact]
    public async Task Sibling_fallback_requires_a_readable_current_indexed_occupant()
    {
        var f = await Fixture();
        string canonical = Path.ChangeExtension(f.Source, ".mp4");
        var original = MediaSource.Capture(f.Source);
        async Task ExpectBlocked()
        {
            var plan = await f.Index.PlanRemuxAsync(f.Catalog, () => f.Settings, null, default);
            Assert.Empty(plan.Eligible);
            Assert.Equal(f.Source, Assert.Single(plan.Rejected).Path);
            original.Verify();
        }

        File.Copy(media.TwoTracks, canonical);
        await ExpectBlocked(); // No index identity.
        await f.Index.ReconcileAsync(f.RootId);
        using (File.Open(canonical, FileMode.Open, FileAccess.Read, FileShare.None))
            await ExpectBlocked();
        File.Move(canonical, media.Out(Guid.NewGuid().ToString("N") + ".mp4"));
        await ExpectBlocked(); // Vacant on disk, still claimed in SQLite.
        File.Copy(media.TwoTracks, canonical);
        await ExpectBlocked(); // Same bytes, different file identity.
    }

    [Fact]
    public async Task Claimed_planned_sibling_blocks_only_its_job_and_never_retargets()
    {
        var f = await Fixture();
        string canonical = Path.ChangeExtension(f.Source, ".mp4");
        string second = Path.Combine(f.Root, "original (2).mkv");
        string reserved = Path.Combine(f.Root, "original (3).mp4");
        File.Copy(media.TwoTracks, canonical);
        File.Copy(f.Source, second);
        File.Copy(media.TwoTracks, reserved);
        await f.Index.ReconcileAsync(f.RootId);
        File.Delete(reserved);
        var original = MediaSource.Capture(f.Source);
        var occupied = MediaSource.Capture(canonical);
        var plan = await f.Index.PlanRemuxAsync(f.Catalog, () => f.Settings, null, default);
        Assert.Empty(plan.Rejected);
        var firstJob = Assert.Single(plan.Eligible, x => x.Media.Source.Path == f.Source);
        var secondJob = Assert.Single(plan.Eligible, x => x.Media.Source.Path == second);
        Assert.Equal(Path.ChangeExtension(second, ".mp4"), secondJob.Media.Destination);
        Assert.Equal(Path.Combine(f.Root, "original (4).mp4"), firstJob.Media.Destination);

        var jobs = new MediaJobs(MediaOwnership.Current, () => 1);
        try
        {
            foreach (var path in new[] { Path.Combine(f.Root, "arbitrary.mp4"), Path.Combine(f.Root, "original (5).mp4"),
                Path.Combine(f.Root, "subfolder", "original (4).mp4") })
            {
                var forged = firstJob with { Media = firstJob.Media with { Destination = path } };
                await foreach (var result in f.Index.RemuxBatchAsync(new([forged], []), f.Catalog, () => f.Settings, jobs, default))
                    Assert.Equal(LibraryIndex.RemuxStatus.Blocked, result.Status);
            }
            Assert.Empty(jobs.Snapshot());
            File.Copy(media.TwoTracks, firstJob.Media.Destination);
            var claimed = MediaSource.Capture(firstJob.Media.Destination);
            var results = new List<LibraryIndex.RemuxResult>();
            await foreach (var result in f.Index.RemuxBatchAsync(new([firstJob, secondJob], []), f.Catalog, () => f.Settings, jobs, default))
                results.Add(result);
            Assert.Equal(2, results.Count);
            Assert.Equal(LibraryIndex.RemuxStatus.Blocked, results[0].Status);
            Assert.Equal(claimed.Path, results[0].Destination);
            Assert.Null(results[0].Output);
            Assert.Equal(secondJob.Media.Destination, results[1].Output);
            Assert.False(File.Exists(reserved));
            Assert.False(File.Exists(Path.Combine(f.Root, "original (5).mp4")));
            original.Verify();
            occupied.Verify();
            claimed.Verify();
            Assert.False(f.Index.RemuxRecoveryPending);
        }
        finally { await jobs.StopAsync(); }
    }

    [Fact]
    public async Task Sibling_rollback_reopen_and_undo_preserve_both_clip_identities()
    {
        var f = await Fixture();
        string canonical = Path.ChangeExtension(f.Source, ".mp4");
        File.Copy(media.TwoTracks, canonical);
        await f.Index.ReconcileAsync(f.RootId);
        var original = MediaSource.Capture(f.Source);
        var occupied = MediaSource.Capture(canonical);
        var otherId = Assert.Single(await f.Index.ReadGalleryAsync(f.RootId, canonical)).Details.IndexId;
        var plan = await f.Index.PlanRemuxAsync(f.Catalog, () => f.Settings, null, default);
        var item = Assert.Single(plan.Eligible);
        string destination = item.Media.Destination;
        var jobs = new MediaJobs(MediaOwnership.Current, () => 1);
        try
        {
            await foreach (var result in MediaRemux.StageBatchAsync(new([item.Media], []), jobs, default))
            {
                Assert.True(result.Stage != null, result.Message);
                using var stage = result.Stage!;
                // Claim the name after the last catalog check, before journal placement.
                MediaSource? late = null;
                await Assert.ThrowsAsync<IOException>(() => f.Index.CommitRemuxAsync(item, stage, f.Catalog,
                    () => f.Settings, default, beginAutomaticCommit: () =>
                    {
                        File.Copy(media.TwoTracks, destination);
                        late = MediaSource.Capture(destination);
                    }));
                Assert.NotNull(late);
                late.Verify();
                original.Verify();
                occupied.Verify();
                Assert.False(f.Index.RemuxRecoveryPending);
                File.Delete(destination);

                var failure = await Assert.ThrowsAsync<IOException>(() => f.Index.CommitRemuxAsync(item, stage,
                    f.Catalog, () => f.Settings, default, () => throw new IOException("Injected rollback")));
                Assert.Equal("Injected rollback", failure.Message);
                original.Verify();
                occupied.Verify();
                Assert.False(File.Exists(destination));
                Assert.False(f.Index.RemuxRecoveryPending);

                FileStream? receipt = null;
                try
                {
                    Assert.Equal(destination, await f.Index.CommitRemuxAsync(item, stage, f.Catalog, () => f.Settings,
                        default, () => receipt = File.Open(f.Db + ".replay-storage.json", FileMode.Open, FileAccess.Read, FileShare.Read)));
                    Assert.True(f.Index.RemuxRecoveryPending);
                }
                finally { receipt?.Dispose(); }
                var reopened = new LibraryIndex(f.Db);
                var entry = Assert.Single(await reopened.RemuxInventoryAsync(f.Settings, default));
                Assert.False(reopened.RemuxRecoveryPending);
                Assert.True(entry.CanUndo, entry.State);
                Assert.Equal(stage.Sha256, Hash(destination));
                Assert.True(await reopened.RestoreRemuxAsync(Guid.ParseExact(entry.Id, "N"), () => f.Settings, default));
                original.Verify();
                occupied.Verify();
                Assert.Equal(item.SourceSha256, Hash(f.Source));
                Assert.False(File.Exists(destination));
                var rows = await reopened.ReadGalleryAsync(f.RootId, null);
                Assert.Equal(item.ClipId, Assert.Single(rows, r => r.Path == f.Source).Details.IndexId);
                Assert.Equal(otherId, Assert.Single(rows, r => r.Path == canonical).Details.IndexId);
                Assert.False(reopened.RemuxRecoveryPending);
            }
        }
        finally { await jobs.StopAsync(); }
    }

    [Fact]
    public async Task Removed_root_is_not_an_eligibility_or_skipped_recording_and_readding_preserves_identity()
    {
        var f = await Fixture();
        var original = MediaSource.Capture(f.Source);
        string hash = Hash(f.Source);
        var before = Assert.Single(await f.Index.ReadGalleryAsync(f.RootId, null));
        string destination = Directory.CreateDirectory(media.Out(Guid.NewGuid().ToString("N"))).FullName;
        (f.Settings.ClipsFolder, f.Settings.AdditionalClipSources) =
            SavedRecordingFolders.PlanChange(f.Settings, destination, keepPrevious: false);
        // The old root remains indexed. It is not authorized for a badge or
        // a manual batch and its private filename must not appear as a refusal.
        using (var locked = new FileStream(f.Source, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            foreach (bool count in new[] { false, true })
            {
                var plan = await f.Index.PlanRemuxAsync(f.Catalog, () => f.Settings, null, default, countOnly: count);
                Assert.Empty(plan.Eligible);
                Assert.Empty(plan.Rejected);
            }
        }
        original.Verify();
        Assert.Equal(hash, Hash(f.Source));
        f.Settings.AdditionalClipSources = SavedRecordingFolders.PlanAdd(f.Settings, f.Root);
        var reopened = new LibraryIndex(f.Db);
        var admitted = Assert.Single((await reopened.PlanRemuxAsync(f.Catalog, () => f.Settings, null, default)).Eligible);
        Assert.Equal(before.Details.IndexId, admitted.ClipId);
        Assert.Equal(original, admitted.Media.Source);
        Assert.Equal(hash, admitted.SourceSha256);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Committed_remux_warning_is_not_failure_and_foreign_output_is_not_success(bool replaceAfterCommit)
    {
        var f = await Fixture();
        string originalHash = Hash(f.Source);
        var plan = await f.Index.PlanRemuxAsync(f.Catalog, () => f.Settings, null, default);
        var item = Assert.Single(plan.Eligible);
        var jobs = new MediaJobs(MediaOwnership.Current, () => 1);
        const string warning = "Published with a follow-up warning.";
        try
        {
            var completed = await MediaRemux.ReplaceOneAsync(item.Media, item.SourceSha256, jobs,
                async (stage, job, token) =>
                {
                    string path = await f.Index.CommitRemuxAsync(item, stage, f.Catalog, () => f.Settings, token, publication: job);
                    job.WarnAfterPublication(warning);
                    if (replaceAfterCommit)
                    {
                        // Only generated fixtures: substitute a foreign path occupant
                        // after the verified commit and before queue completion.
                        File.Move(path, media.Out(Guid.NewGuid().ToString("N") + ".mp4"));
                        File.Copy(media.TwoTracks, path);
                    }
                    return path;
                }, default);
            Assert.Equal(MediaJobState.Completed, completed.State);
            Assert.False(completed.CanRetry);
            Assert.Equal("Needs attention", Muninn.NativeUi.NativeWindow.PresentJobRow(completed, "", null, null).Phase);
            var result = LibraryIndex.RemuxJobResult(item, completed);
            var outcome = Muninn.NativeUi.NativeLibrarySession.RemuxOutcome.Create(plan, [result], false, false);
            Assert.True(result.IndexChanged);
            Assert.Equal(0, outcome.Count(LibraryIndex.RemuxStatus.Failed));
            if (replaceAfterCommit)
            {
                Assert.Null(completed.Output);
                Assert.Null(completed.VerifiedOutput);
                Assert.False(completed.CanReveal);
                Assert.Equal(LibraryIndex.RemuxStatus.OutputUnavailable, result.Status);
                Assert.Null(result.Output);
                Assert.Contains("verification", result.Error!);
                Assert.Equal(0, outcome.Published);
                Assert.False(jobs.TryRevealOutput(completed.Id, _ => Assert.Fail("A foreign output was revealed.")));
            }
            else
            {
                Assert.True(completed.CanReveal);
                Assert.Equal(warning, completed.Message);
                Assert.Equal(LibraryIndex.RemuxStatus.Completed, result.Status);
                Assert.Null(result.Error);
                Assert.Equal(warning, result.Warning);
                Assert.Equal(item.Media.Destination, result.Output);
                Assert.Equal(1, outcome.Published);
                Assert.Equal(1, outcome.Warnings);
            }
            Assert.False(File.Exists(f.Source));
            string retained = Assert.Single(Directory.GetFiles(Path.Combine(f.Root, ManagedLibraryArea.PreferredName,
                ReplayStorageJournal.Folder), "*.mkv"));
            Assert.Equal(originalHash, Hash(retained));
        }
        finally { await jobs.StopAsync(); }
    }

    [Fact]
    public async Task Verified_remux_replaces_same_row_and_rebinds_draft_after_restart()
    {
        var f = await Fixture();
        var row = Assert.Single(await f.Index.ReadGalleryAsync(f.RootId, null));
        var original = MediaSource.Capture(f.Source);
        var captured = row.Details.CapturedAt;
        var details = row.Details with { Title = "Edited title", IsFavorite = true, Tags = ["Fixture tag"],
            Bookmarks = [new(.3, "Mark")] };
        await f.Index.SaveGalleryDetailsAsync(new(row.Path, row.Stamp, row.Details), details, default);
        row = Assert.Single(await f.Index.ReadGalleryAsync(f.RootId, null));
        var collection = await f.Index.CreateCollectionAsync(new(Guid.NewGuid(), "Fixture collection", "steam:220", null, null));
        await f.Index.AssignCollectionAsync(new(row.Path, row.Stamp, row.Details) { Source = original.Stamp }, collection.Id);
        row = Assert.Single(await f.Index.ReadGalleryAsync(f.RootId, null));
        var reference = await f.Index.CreateReferenceCollectionAsync("Fixture reference");
        await f.Index.AssignCollectionsAsync([new(row.Path, row.Stamp, row.Details) { Source = original.Stamp }], null, null, referenceCollection: reference);
        row = Assert.Single(await f.Index.ReadGalleryAsync(f.RootId, null));
        var mark = Assert.Single(row.Details.Bookmarks);
        await f.Index.MarkNewSeenAsync([row.Details.IndexId!.Value], default);
        var draft = new ClipEditDraft(.1, .8, .4, true, [], null);
        await f.Index.SaveEditDraftAsync(f.Source, original.Stamp, null, draft);
        string sourceHash = Hash(f.Source);
        var plan = await f.Index.PlanRemuxAsync(f.Catalog, () => f.Settings, null, default);
        var item = Assert.Single(plan.Eligible);
        Assert.Empty(plan.Rejected);
        Assert.Equal(sourceHash, item.SourceSha256);
        var countPlan=await f.Index.PlanRemuxAsync(f.Catalog,()=>f.Settings,null,default,countOnly:true);
        Assert.Equal(item.ClipId,Assert.Single(countPlan.Eligible).ClipId);
        Assert.Empty(countPlan.Eligible[0].SourceSha256);
        var jobs = new MediaJobs(MediaOwnership.Current, () => 1);
        try
        {
            var results = new List<LibraryIndex.RemuxResult>();
            await foreach (var result in f.Index.RemuxBatchAsync(plan, f.Catalog, () => f.Settings, jobs, default))
                results.Add(result);
            var done = Assert.Single(results);
            Assert.True(done.Output != null, done.Error);
            string output = done.Output!;
            Assert.Equal(Path.ChangeExtension(f.Source, ".mp4"), output);
            var job=Assert.Single(jobs.Snapshot());
            Assert.Equal(MediaJobState.Completed,job.State);
            Assert.Equal(output,job.Output);
            Assert.True(job.CanReveal);
            Assert.False(File.Exists(f.Source));
            Assert.False(f.Index.RemuxRecoveryPending);
            var retained = Assert.Single(Directory.GetFiles(Path.Combine(f.Root, ManagedLibraryArea.PreferredName, ReplayStorageJournal.Folder), "*.mkv"));
            (original with { Path = retained }).Verify();
            Assert.Equal(sourceHash, Hash(retained));
            Assert.Equal([output], Directory.GetFiles(f.Root));
            Assert.False(Directory.Exists(Path.Combine(f.Root, ReplayStorageJournal.Folder)));
            var restarted = new LibraryIndex(f.Db);
            await restarted.ReconcileAsync(f.RootId);
            var after = Assert.Single(await restarted.ReadGalleryAsync(f.RootId, null));
            Assert.Equal(row.Details.IndexId, after.Details.IndexId);
            Assert.Equal(row.Details.Title, after.Details.Title);
            Assert.Equal(captured, after.Details.CapturedAt);
            Assert.Equal(row.Details.GameId, after.Details.GameId);
            Assert.Equal(row.Details.RecordingSessionId, after.Details.RecordingSessionId);
            Assert.NotNull(after.Details.RecordingSessionId);
            Assert.Equal(collection.Id, after.Details.Collection?.Id);
            Assert.Equal([reference.Id], after.ReferenceCollectionIds);
            Assert.True(after.Details.IsFavorite);
            Assert.True(after.NewSeen);
            Assert.Equal(row.Details.Tags, after.Details.Tags);
            Assert.Equal(mark, Assert.Single(after.Details.Bookmarks));
            var outputStamp = MediaSource.Capture(output).Stamp;
            Assert.Equal(draft.Serialize(), (await restarted.ReadEditDraftAsync(output, outputStamp))!.Payload);
            var outputDetails = ClipDetailsStore.Read(new FileInfo(output), "Fixture", null);
            Assert.Equal("Edited title", outputDetails.Title);
            Assert.NotNull(outputDetails.InitialAudioMix);
            Assert.Equal([new ClipAudioMixLevel(0, "Mic", 75), new ClipAudioMixLevel(1, "Desktop", 110)], outputDetails.InitialAudioMix!);
            Assert.Equal(["Mic", "Desktop"], (await MediaInfo.ProbeAsync(output)).Audio.Select(a => a.Title));
            Assert.Empty((await restarted.PlanRemuxAsync(f.Catalog, () => f.Settings, null, default)).Eligible);
            using var db = new LibraryDatabase(f.Db).Open();
            Assert.Equal(sourceHash, LibraryDatabase.Scalar(db, null, "SELECT original_sha256 FROM remux_retained_media;"));
            Assert.Equal(Hash(output), LibraryDatabase.Scalar(db, null, "SELECT output_sha256 FROM remux_retained_media;"));
            var restore=Assert.Single(await restarted.RemuxInventoryAsync(f.Settings,default));
            Assert.True(restore.CanUndo);
            var operation=Guid.ParseExact(restore.Id,"N");
            string mp4Hash=Hash(output);
            await Assert.ThrowsAsync<IOException>(()=>restarted.RestoreRemuxAsync(operation,()=>f.Settings,default,
                ()=>throw new IOException("Injected restore rollback")));
            Assert.Equal(mp4Hash,Hash(output));
            Assert.Equal(sourceHash,Hash(retained));
            Assert.False(File.Exists(f.Source));
            Assert.True(await restarted.RestoreRemuxAsync(operation,()=>f.Settings,default));
            var reopened=new LibraryIndex(f.Db);
            var restored=Assert.Single(await reopened.ReadGalleryAsync(f.RootId,null));
            Assert.Equal(item.ClipId,restored.Details.IndexId);
            Assert.Equal(f.Source,restored.Path);
            Assert.Equal(row.Details.Title,restored.Details.Title);
            Assert.Equal(row.Details.Tags,restored.Details.Tags);
            Assert.Equal(sourceHash,Hash(f.Source));
            Assert.False(File.Exists(output));
            Assert.Equal(mp4Hash,Hash(Assert.Single(Directory.GetFiles(Path.Combine(f.Root,ManagedLibraryArea.PreferredName,ReplayStorageJournal.Folder),"*.mp4"))));
            Assert.Equal(draft.Serialize(),(await reopened.ReadEditDraftAsync(f.Source,original.Stamp))!.Payload);
            Assert.False(Assert.Single(await reopened.RemuxInventoryAsync(f.Settings,default)).CanUndo);
        }
        finally { await jobs.StopAsync(); }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Restore_recovers_the_same_row_after_an_indexed_collision_is_removed(bool legacy)
    {
        var f = await Fixture();
        var original = MediaSource.Capture(f.Source);
        string originalHash = Hash(f.Source);
        var jobs = new MediaJobs(MediaOwnership.Current, () => 1);
        try
        {
            var plan = await f.Index.PlanRemuxAsync(f.Catalog, () => f.Settings, null, default);
            var candidate = Assert.Single(plan.Eligible);
            string? output = null;
            await foreach (var result in f.Index.RemuxBatchAsync(plan, f.Catalog, () => f.Settings, jobs, default))
            {
                Assert.True(result.Output != null, result.Error);
                output = result.Output;
            }
            Assert.NotNull(output);
            string outputHash = Hash(output);
            var operation = Guid.ParseExact(Assert.Single(await f.Index.RemuxInventoryAsync(f.Settings, default)).Id, "N");
            if (legacy)
            {
                // Reproduce a historical catalog/retained path using only disposable fixture data.
                string managed = Assert.Single(Directory.GetFiles(Path.Combine(f.Root,
                    ManagedLibraryArea.PreferredName, ReplayStorageJournal.Folder), "*.mkv"));
                string oldPath = ReplayStorageJournal.Allocate(f.Root, f.Source);
                File.Move(managed, oldPath);
                (original with { Path = oldPath }).Verify();
                using var oldDb = new LibraryDatabase(f.Db).Open();
                LibraryDatabase.Execute(oldDb, null, "UPDATE remux_retained_media SET retained_path=$path WHERE operation_id=$id;",
                    ("$path", oldPath), ("$id", operation.ToString("N")));
            }

            File.Copy(media.TwoTracks, f.Source);
            var foreign = MediaSource.Capture(f.Source);
            await f.Index.ReconcileAsync(f.RootId);
            var foreignRow = Assert.Single(await f.Index.ReadGalleryAsync(f.RootId, f.Source));
            Assert.NotEqual(candidate.ClipId, foreignRow.Details.IndexId);
            Assert.False(Assert.Single(await f.Index.RemuxInventoryAsync(f.Settings, default)).CanUndo);
            await Assert.ThrowsAsync<LibraryConflictException>(() => f.Index.RestoreRemuxAsync(operation, () => f.Settings, default));
            foreign.Verify();
            File.Delete(f.Source);

            var reopened = new LibraryIndex(f.Db);
            Assert.True(Assert.Single(await reopened.RemuxInventoryAsync(f.Settings, default)).CanUndo);
            Assert.True(await reopened.RestoreRemuxAsync(operation, () => f.Settings, default));
            await reopened.ReconcileAsync(f.RootId);
            var restored = Assert.Single(await reopened.ReadGalleryAsync(f.RootId, null));
            Assert.Equal(candidate.ClipId, restored.Details.IndexId);
            original.Verify();
            Assert.Equal(originalHash, Hash(f.Source));
            Assert.Equal([f.Source], Directory.GetFiles(f.Root));
            Assert.Equal([f.Source], ClipLibrary.Scan(f.Root).Select(clip => clip.Path));
            Assert.Equal(outputHash, Hash(Assert.Single(Directory.GetFiles(Path.Combine(f.Root, ManagedLibraryArea.PreferredName, ReplayStorageJournal.Folder)))));
            using var db = new LibraryDatabase(f.Db).Open();
            Assert.Equal(1L, LibraryDatabase.Scalar(db, null,
                "SELECT count(*) FROM clips WHERE id=$id AND path_key IS NULL AND availability=1;",
                ("$id", foreignRow.Details.IndexId!.Value.ToString("N"))));
        }
        finally { await jobs.StopAsync(); }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Fresh_recording_remux_targets_only_exact_receipt(bool changed)
    {
        var f = await Fixture();
        var source = MediaSource.Capture(f.Source);
        var details = ClipDetailsStore.Read(new FileInfo(f.Source), "", null);
        string other = Path.Combine(f.Root, "other.mkv");
        File.Copy(f.Source, other);
        string otherHash = Hash(other);
        // Reopen on a fresh index, as when the window is closed and a hotkey saves a clip.
        var db = media.Out(Guid.NewGuid().ToString("N") + ".sqlite3");
        var index = new LibraryIndex(db, Path.Combine(AppProfile.LocalDirectory, "clip-details"));
        if (changed)
        {
            File.Move(f.Source, f.Source + ".old");
            File.Copy(other, f.Source);
        }
        var jobs = new MediaJobs(MediaOwnership.Current, () => 1);
        try
        {
            if (changed)
            {
                var error = await Record.ExceptionAsync(() => index.RemuxFreshRecordingAsync(source, details,
                    f.Catalog, () => f.Settings, jobs, default));
                Assert.NotNull(error);
                Assert.Empty(jobs.Snapshot());
                Assert.True(File.Exists(f.Source));
                Assert.False(File.Exists(Path.ChangeExtension(f.Source, ".mp4")));
            }
            else
            {
                var result = await index.RemuxFreshRecordingAsync(source, details,
                    f.Catalog, () => f.Settings, jobs, default);
                Assert.NotNull(result);
                Assert.True(result!.Output != null, result.Error);
                Assert.False(File.Exists(f.Source));
                Assert.Equal(Path.ChangeExtension(f.Source, ".mp4"), result.Output);
                var row = Assert.Single(await index.ReadGalleryAsync(null, null));
                Assert.Equal(details.RecordingSessionId, row.Details.RecordingSessionId);
                Assert.Equal(details.CapturedAt, row.Details.CapturedAt);
                Assert.Equal(result.Output, row.Path);
                Assert.True(Assert.Single(jobs.Snapshot()).CanReveal);
            }
            Assert.Equal(otherHash, Hash(other));
            Assert.False(File.Exists(Path.ChangeExtension(other, ".mp4")));
        }
        finally { await jobs.StopAsync(); }
    }

    [Theory]
    [InlineData("collision")]
    [InlineData("reader")]
    [InlineData("lease")]
    [InlineData("cancel")]
    [InlineData("rollback")]
    [InlineData("restart")]
    [InlineData("hash")]
    [InlineData("proof")]
    [InlineData("catalog")]
    [InlineData("stageHash")]
    [InlineData("settings")]
    public async Task Verified_remux_refuses_or_recovers_without_losing_original(string failure)
    {
        var f = await Fixture();
        var original = MediaSource.Capture(f.Source);
        string hash = Hash(f.Source), destination = Path.ChangeExtension(f.Source, ".mp4");
        var plan = await f.Index.PlanRemuxAsync(f.Catalog, () => f.Settings, null, default);
        var item = Assert.Single(plan.Eligible);
        var jobs = new MediaJobs(MediaOwnership.Current, () => 1);
        try
        {
            await foreach (var result in MediaRemux.StageBatchAsync(new([item.Media], []), jobs, default))
            {
                Assert.True(result.Stage != null, result.Message);
                using var stage = result.Stage!;
                using var cancellation = new CancellationTokenSource();
                IDisposable? reader = null;
                MediaSource? foreign = null;
                try
                {
                    if (failure == "collision") { File.Copy(media.TwoTracks, destination); foreign = MediaSource.Capture(destination); }
                    if (failure == "reader") reader = original.OpenVerified();
                    if (failure == "lease") reader = MediaOwnership.Current.TryAcquirePlayback(original, item.ClipId) ?? throw new Exception("Fixture lease failed");
                    if (failure == "hash") item = item with { SourceSha256 = new string('0', 64) };
                    if (failure == "proof") File.WriteAllText(SharedReplayStore.ProofPath(f.Source), "fixture proof marker");
                    if (failure == "catalog") RegisterSource(f.Catalog, f.Source);
                    if (failure == "stageHash")
                    {
                        // Same-length, same-timestamp changed stage: identity alone
                        // is not sufficient to authorize the transferred bytes.
                        var bytes = File.ReadAllBytes(stage.Output.Path);
                        bytes[^1] ^= 1;
                        File.WriteAllBytes(stage.Output.Path, bytes);
                        File.SetLastWriteTimeUtc(stage.Output.Path, new DateTime(stage.Output.Stamp.Modified, DateTimeKind.Utc));
                        stage.Output.Verify();
                    }
                    Action? hook = failure switch
                    {
                        "cancel" => cancellation.Cancel,
                        "rollback" => () => throw new IOException("Injected precommit failure"),
                        "settings" => () => f.Settings.ClipsFolder = Path.Combine(f.Root, "removed-source"),
                        "restart" => () =>
                        {
                            File.Copy(media.TwoTracks, f.Source);
                            foreign = MediaSource.Capture(f.Source);
                            throw new IOException("Injected blocked recovery");
                        },
                        _ => null
                    };
                    var error = await Record.ExceptionAsync(() => f.Index.CommitRemuxAsync(item, stage, f.Catalog,
                        () => f.Settings, cancellation.Token, hook));
                    Assert.NotNull(error);
                    if (failure == "cancel") Assert.IsAssignableFrom<OperationCanceledException>(error);
                    if (failure == "restart")
                    {
                        Assert.True(f.Index.RemuxRecoveryPending);
                        foreign!.Verify();
                        Assert.False(File.Exists(destination));
                        File.Delete(foreign.Path);
                        foreign = null;
                    }
                }
                finally { reader?.Dispose(); }
                var restarted = new LibraryIndex(f.Db);
                var row = Assert.Single(await restarted.ReadGalleryAsync(f.RootId, null));
                Assert.Equal(item.ClipId, row.Details.IndexId);
                Assert.Equal(f.Source, row.Path);
                Assert.False(restarted.RemuxRecoveryPending);
                original.Verify();
                Assert.Equal(hash, Hash(f.Source));
                if (foreign != null) foreign.Verify();
                else Assert.False(File.Exists(destination));
                string retained = Path.Combine(f.Root, ManagedLibraryArea.PreferredName, ReplayStorageJournal.Folder);
                if (Directory.Exists(retained)) Assert.Empty(Directory.GetFiles(retained));
                using var db = new LibraryDatabase(f.Db).Open();
                Assert.Equal(0L, LibraryDatabase.Scalar(db, null, "SELECT count(*) FROM remux_retained_media;"));
            }
        }
        finally { await jobs.StopAsync(); }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Proof_linked_remux_survives_restart_pending_overlap_combine_and_undo(bool audio)
    {
        string root=Directory.CreateDirectory(media.Out("proof-remux-"+Guid.NewGuid().ToString("N")[..8])).FullName;
        string master=media.Out("proof-remux-master.mp4");
        await MediaFixture.Run(["-i",media.TwoTracks,"-map",audio?"0":"0:v:0","-c","copy",master]);
        string db=media.Out("proof-remux-"+Guid.NewGuid().ToString("N")[..8]+".sqlite3");
        string catalogPath=db+".sources.sqlite3";
        var catalog=new ReplaySegmentCatalog(catalogPath);
        var settings=new AppSettings { ClipsFolder=root, EnableLibraryIndex=true, OverlapMode=ReplayOverlapMode.CombineAfterRecording };
        var index=new LibraryIndex(db,Path.Combine(AppProfile.LocalDirectory,"clip-details"));
        Guid session=Guid.NewGuid();
        (MediaSource Media,string Proof) Make(string name,long first,long last)
        {
            string path=Path.Combine(root,name+".mkv");
            string proof=catalog.ReserveProofPath();
            var span=ReplayOverlapMediaTests.Snapshot(master,path,first,last,proofPath:proof);
            var source=MediaSource.Capture(path);
            var saved=new ReplaySaveReceipt(path,"Fixture",session,5,null,TimeSpan.Zero,
                TimeSpan.FromTicks(span.First*10),TimeSpan.FromTicks(span.Last*10),17,17,
                DateTimeOffset.UnixEpoch.AddTicks(span.First*10),[]) { VideoOutput=new(640,360,30) };
            Assert.NotNull(catalog.Register(saved,MediaSource.Capture(proof),source.Stamp,standard:true));
            ClipDetailsStore.Write(path,new(saved.CapturedAt!.Value,"Fixture") {RecordingSessionId=session});
            return (source,proof);
        }
        var a=Make("first",audio?0:1_000_000,3_000_000);
        var b=Make("second",audio?0:2_000_000,5_000_000);
        var service=new ReplayOverlapService(index,catalog);
        var rootId=await index.RegisterRootAsync(root);
        await index.ReconcileAsync(rootId);
        var before=await index.ReadGalleryAsync(rootId,null);
        var aRow=Assert.Single(before,row=>row.Path==a.Media.Path);
        Assert.Equal(session,aRow.Details.RecordingSessionId);
        Assert.True(catalog.ReadStandardUnionSources([a.Media.Path],default).ContainsKey(a.Media.Path));
        var pendingA=Assert.IsType<ReplayAutoConsolidation.Save>(service.AdmitStandard(a.Media,aRow.Details,settings.OverlapMode,60,root));
        var pendingB=Assert.IsType<ReplayAutoConsolidation.Save>(service.AdmitStandard(b.Media,Assert.Single(before,row=>row.Path==b.Media.Path).Details,settings.OverlapMode,60,root));
        var expected=Assert.Single(await service.FindAsync([a.Media.Path,b.Media.Path],default));
        string proofHash=Hash(a.Proof),originalHash=Hash(a.Media.Path);
        var plan=await index.PlanRemuxAsync(catalog,()=>settings,[aRow.Details.IndexId!.Value],default);
        Assert.Empty(plan.Rejected);
        var item=Assert.Single(plan.Eligible);
        Assert.NotNull(item.Proof);
        var jobs=new MediaJobs(MediaOwnership.Current,()=>1);
        string output=Path.ChangeExtension(a.Media.Path,".mp4");
        try
        {
            var results=new List<LibraryIndex.RemuxResult>();
            await foreach(var result in index.RemuxBatchAsync(plan,catalog,()=>settings,jobs,default))results.Add(result);
            var result2=Assert.Single(results);
            Assert.True(result2.Output==output,result2.Error);
        }
        finally { await jobs.StopAsync(); }
        Assert.False(File.Exists(a.Media.Path));
        Assert.Equal(proofHash,Hash(a.Proof));
        var restarted=new LibraryIndex(db);
        var reopenedCatalog=new ReplaySegmentCatalog(catalogPath);
        await restarted.ReconcileAsync(rootId);
        var binding=Assert.Single(await restarted.ReadRemuxProofBindingsAsync([output],null,default));
        Assert.Equal(a.Media,binding.Original);
        Assert.Equal(aRow.Details.IndexId,binding.ClipId);
        Assert.Equal(originalHash,Hash(binding.Retained.Path));
        var reopened=new ReplayOverlapService(restarted,reopenedCatalog);
        var actual=Assert.Single(await reopened.FindAsync([output,b.Media.Path],default));
        Assert.Equal(expected.FirstUs,actual.FirstUs);Assert.Equal(expected.LastUs,actual.LastUs);
        Assert.Equal(aRow.Details.IndexId,Assert.Single(actual.Clips,c=>c.Media.Path==output).Row.Details.IndexId);
        var pending=await reopened.ReadRecordedAsync([pendingA,pendingB],default);
        Assert.Contains(pending.Clips,c=>c.Media.Path==output);
        var late=await reopened.AdmitStandardAsync(pendingA.Media,pendingA.Details,pendingA.Mode,pendingA.Limit,root,default);
        Assert.NotNull(late);
        Assert.True(await reopened.IndexRecordedAsync(late,settings,default));
        // Exercise native proof packing, retention and undo with mixed MKV/MP4 public rows.
        var id=await reopened.CombineAsync(actual,settings,60,default);
        Assert.True(Assert.Single(await restarted.ReadGalleryAsync(rootId,null)).IsCombined);
        Assert.True(await restarted.UndoReplayUnionAsync(settings,default,id));
        Assert.Equal(2,(await restarted.ReadGalleryAsync(rootId,null)).Count);
        Assert.True(File.Exists(output));b.Media.Verify();
        Assert.Equal(originalHash,Hash(binding.Retained.Path));
        Assert.Single(await reopened.FindAsync([output,b.Media.Path],default));
        // Run actual queued combination after restart with original captured identities.
        var queue=new ReplayAutoConsolidation(()=>reopened,()=>settings);
        settings.MaximumCombinedReplaySeconds=60;
        queue.SavedStandard(session,pendingA.Media,pendingA.Details,pendingA.Mode,60,root,queue.Version);
        queue.SavedStandard(session,pendingB.Media,pendingB.Details,pendingB.Mode,60,root,queue.Version);
        queue.End(session);
        await queue.WhenIdle().WaitAsync(TimeSpan.FromSeconds(30));
        var automatic=Assert.Single(await restarted.ReadGalleryAsync(rootId,null));
        Assert.True(automatic.IsCombined);
        Assert.True(await restarted.UndoReplayUnionAsync(settings,default,automatic.Details.IndexId));
        // Same-stamp tampering is not accepted as proof of equivalence.
        var bytes=File.ReadAllBytes(output);bytes[^1]^=1;File.WriteAllBytes(output,bytes);
        File.SetLastWriteTimeUtc(output,new DateTime(binding.Output.Stamp.Modified,DateTimeKind.Utc));
        binding.Output.Verify();
        Assert.Empty(await reopened.FindAsync([output,b.Media.Path],default));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Proof_linked_stalled_recording_remux_preserves_original_and_restores_same_row(bool audio)
    {
        string name = "stall-remux-" + Guid.NewGuid().ToString("N")[..8];
        string root = Directory.CreateDirectory(media.Out(name)).FullName;
        string master = media.Out(name + "-master.mp4");
        var args = new List<string> { "-f", "lavfi", "-i", "testsrc2=size=96x64:rate=30:duration=3" };
        if (audio) args.AddRange(["-f", "lavfi", "-i", "sine=frequency=439:sample_rate=48000:duration=3"]);
        args.AddRange(["-map", "0:v", "-vf", "select=not(between(t\\,0.9\\,1.5))", "-fps_mode", "vfr",
            "-c:v", "libx264", "-g", "30", "-sc_threshold", "0", "-bf", "0", "-threads", "2", "-video_track_timescale", "30"]);
        if (audio) args.AddRange(["-map", "1:a", "-c:a", "aac", "-aac_pns", "0", "-metadata:s:a:0", "handler_name=Desktop"]);
        args.Add(master);
        await MediaFixture.Run(args.ToArray());

        string db = media.Out(name + ".sqlite3");
        string catalogPath = db + ".sources.sqlite3";
        var catalog = new ReplaySegmentCatalog(catalogPath);
        var settings = new AppSettings { ClipsFolder = root, EnableLibraryIndex = true };
        var index = new LibraryIndex(db, Path.Combine(AppProfile.LocalDirectory, "clip-details"));
        string originalPath = Path.Combine(root, "original.mkv");
        string proofPath = catalog.ReserveProofPath();
        var span = ReplayOverlapMediaTests.Snapshot(master, originalPath, 0, 2_966_667, proofPath: proofPath);
        var original = MediaSource.Capture(originalPath);
        Guid session = Guid.NewGuid();
        var saved = new ReplaySaveReceipt(originalPath, "Fixture", session, 5, null, TimeSpan.Zero,
            TimeSpan.FromTicks(span.First * 10), TimeSpan.FromTicks(span.Last * 10), 17, 17,
            DateTimeOffset.UnixEpoch.AddTicks(span.First * 10), []) { VideoOutput = new(96, 64, 30) };
        Assert.NotNull(catalog.Register(saved, MediaSource.Capture(proofPath), original.Stamp, standard: true));
        ClipDetailsStore.Write(originalPath, new(saved.CapturedAt!.Value, "Fixture", "Stalled capture")
            { RecordingSessionId = session });
        string originalHash = Hash(originalPath), proofHash = Hash(proofPath);
        var rootId = await index.RegisterRootAsync(root);
        await index.ReconcileAsync(rootId);
        var before = Assert.Single(await index.ReadGalleryAsync(rootId, null));
        var plan = await index.PlanRemuxAsync(catalog, () => settings, [before.Details.IndexId!.Value], default);
        Assert.Empty(plan.Rejected);
        Assert.NotNull(Assert.Single(plan.Eligible).Proof);
        string output = Path.ChangeExtension(originalPath, ".mp4");
        var jobs = new MediaJobs(MediaOwnership.Current, () => 1);
        try
        {
            var results = new List<LibraryIndex.RemuxResult>();
            await foreach (var result in index.RemuxBatchAsync(plan, catalog, () => settings, jobs, default))
                results.Add(result);
            var result2 = Assert.Single(results);
            Assert.True(result2.Output == output, result2.Error);
        }
        finally { await jobs.StopAsync(); }

        Assert.False(File.Exists(originalPath));
        Assert.Equal(proofHash, Hash(proofPath));
        var restarted = new LibraryIndex(db);
        await restarted.ReconcileAsync(rootId);
        var converted = Assert.Single(await restarted.ReadGalleryAsync(rootId, null));
        Assert.Equal(output, converted.Path);
        Assert.Equal(before.Details.IndexId, converted.Details.IndexId);
        Assert.Equal(before.Details.Title, converted.Details.Title);
        Assert.Equal(session, converted.Details.RecordingSessionId);
        var binding = Assert.Single(await restarted.ReadRemuxProofBindingsAsync([output], null, default));
        Assert.Equal(originalHash, Hash(binding.Retained.Path));
        Assert.Equal(original, binding.Original);
        Assert.Equal(proofHash, Hash(proofPath));
        var restore = Assert.Single(await restarted.RemuxInventoryAsync(settings, default));
        Assert.True(restore.CanUndo);
        Assert.True(await restarted.RestoreRemuxAsync(Guid.ParseExact(restore.Id, "N"), () => settings, default));
        var reopened = new LibraryIndex(db);
        var restored = Assert.Single(await reopened.ReadGalleryAsync(rootId, null));
        Assert.Equal(originalPath, restored.Path);
        Assert.Equal(before.Details.IndexId, restored.Details.IndexId);
        Assert.Equal(before.Details.Title, restored.Details.Title);
        Assert.Equal(session, restored.Details.RecordingSessionId);
        Assert.Equal(originalHash, Hash(originalPath));
        Assert.Equal(proofHash, Hash(proofPath));
        Assert.False(File.Exists(output));
    }

    private static void RegisterSource(ReplaySegmentCatalog catalog, string path)
    {
        Assert.NotNull(catalog.Register(new ReplaySaveReceipt(path, "Fixture", Guid.NewGuid(), 1,
            TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(1), TimeSpan.Zero, TimeSpan.FromSeconds(1),
            1, 1, DateTimeOffset.UtcNow, []) { VideoOutput = new(640, 360, 30) }));
    }

    // A save registering its replay waits for the catalog lock, so nothing may be hashed under it.
    [Fact]
    public async Task Commit_hashes_before_the_catalog_lock_and_keeps_writers_out()
    {
        var f = await Fixture();
        var plan = await f.Index.PlanRemuxAsync(f.Catalog, () => f.Settings, null, default);
        var item = Assert.Single(plan.Eligible);
        var jobs = new MediaJobs(MediaOwnership.Current, () => 1);
        try
        {
            await foreach (var staged in MediaRemux.StageBatchAsync(new([item.Media], []), jobs, default))
            {
                Assert.True(staged.Stage != null, staged.Message);
                using var stage = staged.Stage!;
                stage.Attach(RemuxTransfer.Start(stage.Output.Path, stage.Output.Stamp.Bytes,
                    ReplayStorageJournal.PrepareManagedDirectory(f.Root), f.Db + ".replay-storage.json", false, default));
                using var locked = new ManualResetEventSlim();
                using var unlock = new ManualResetEventSlim();
                var holder = new Thread(() =>
                {
                    using var admission = f.Catalog.ReserveRemuxAdmission();
                    locked.Set();
                    unlock.Wait(TimeSpan.FromMinutes(2));
                });
                holder.Start();
                locked.Wait();
                var hashed = new TaskCompletionSource<Exception?>(TaskCreationOptions.RunContinuationsAsynchronously);
                Task<string> commit;
                try
                {
                    commit = Task.Run(() => f.Index.CommitRemuxAsync(item, stage, f.Catalog, () => f.Settings, default,
                        hashed: () => hashed.TrySetResult(Record.Exception(() => File.OpenWrite(f.Source).Dispose()))));
                    Assert.IsType<IOException>(await hashed.Task.WaitAsync(TimeSpan.FromSeconds(60)));
                    Assert.False(commit.IsCompleted);
                }
                finally { unlock.Set(); holder.Join(); }
                string destination = await commit.WaitAsync(TimeSpan.FromSeconds(60));
                Assert.Equal(stage.Sha256, Hash(destination));
                Assert.False(File.Exists(f.Source));
            }
        }
        finally { await jobs.StopAsync(); }
    }

    [Fact]
    public async Task Committed_receipt_recovery_is_idempotent_after_reopen()
    {
        var f = await Fixture();
        string before = Hash(f.Source);
        var plan = await f.Index.PlanRemuxAsync(f.Catalog, () => f.Settings, null, default);
        var item = Assert.Single(plan.Eligible);
        var jobs = new MediaJobs(MediaOwnership.Current, () => 1);
        try
        {
            await foreach (var staged in MediaRemux.StageBatchAsync(new([item.Media], []), jobs, default))
            {
                Assert.True(staged.Stage != null, staged.Message);
                using var stage = staged.Stage!;
                FileStream? receiptRead = null;
                string destination;
                try
                {
                    destination = await f.Index.CommitRemuxAsync(item, stage, f.Catalog, () => f.Settings, default,
                        () => receiptRead = File.Open(f.Db + ".replay-storage.json", FileMode.Open, FileAccess.Read, FileShare.Read));
                    Assert.True(f.Index.RemuxRecoveryPending);
                    Assert.False(File.Exists(f.Source));
                    Assert.Equal(stage.Sha256, Hash(destination));
                }
                finally { receiptRead?.Dispose(); }
                var restarted = new LibraryIndex(f.Db);
                await restarted.ReconcileAsync(f.RootId);
                var row = Assert.Single(await restarted.ReadGalleryAsync(f.RootId, null));
                Assert.Equal(item.ClipId, row.Details.IndexId);
                Assert.Equal(destination, row.Path);
                Assert.False(restarted.RemuxRecoveryPending);
                Assert.Equal(before, Hash(Assert.Single(Directory.GetFiles(Path.Combine(f.Root, ManagedLibraryArea.PreferredName, ReplayStorageJournal.Folder), "*.mkv"))));
                Assert.Equal(stage.Sha256, Hash(destination));
                Assert.Equal([destination], Directory.GetFiles(f.Root));
            }
        }
        finally { await jobs.StopAsync(); }
    }

    [Fact]
    public async Task Eligible_count_excludes_proof_marker_and_unsupported_media()
    {
        var f = await Fixture();
        File.WriteAllText(SharedReplayStore.ProofPath(f.Source), "fixture proof marker");
        File.Copy(media.ThreeTracks, Path.Combine(f.Root, "unsupported.mkv"));
        string registered = Path.Combine(f.Root, "registered.mkv");
        File.Copy(f.Source, registered);
        RegisterSource(f.Catalog, registered);
        await f.Index.ReconcileAsync(f.RootId);
        var plan = await f.Index.PlanRemuxAsync(f.Catalog, () => f.Settings, null, default);
        Assert.Empty(plan.Eligible);
        Assert.Equal(3, plan.Rejected.Length);
        Assert.Contains(plan.Rejected, x => x.Path == f.Source && x.Reason.Contains("proof"));
    }
}
