using System.Collections.Concurrent;
using Muninn.Media;
using Muninn.Gallery;
using Muninn.Library;
using Muninn.Recording;
using Muninn.Shell;
using Xunit.Abstractions;

namespace Muninn.Tests;

/// <summary>One save gives the user one success, when the clip is durable, and none for the later Gallery transfer.</summary>
[Collection("media")]
public sealed class SaveFeedbackLifecycleTests(MediaFixture media, ITestOutputHelper output)
{
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(30);

    [Fact]
    public async Task Refused_and_cancelled_requests_never_report_acceptance_progress_or_success()
    {
        var recorder = Recorder.Instance;
        int accepted = 0, progress = 0, published = 0, saved = 0, clips = 0, failed = 0;
        Action<int> onAccepted = _ => accepted++, onProgress = _ => progress++;
        Action<ReplaySaveReceipt> onPublished = _ => published++, onSaved = _ => saved++;
        Action<SavedClip> onClip = _ => clips++;
        Action<ReplaySaveFailure> onFailed = _ => failed++;
        recorder.SaveAccepted += onAccepted;
        recorder.SaveProgress += onProgress;
        recorder.ReplayPublished += onPublished;
        recorder.ReplaySaved += onSaved;
        recorder.ClipSaved += onClip;
        recorder.SaveFailed += onFailed;
        try
        {
            using var cancelled = new CancellationTokenSource();
            cancelled.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => recorder.SaveReplayAsync(15, cancelled.Token));
            Assert.Equal(0, failed);

            Assert.Null(await recorder.SaveReplayAsync(15));
            Assert.Equal(1, failed);
            Assert.Equal((0, 0, 0, 0, 0), (accepted, progress, published, saved, clips));
        }
        finally
        {
            recorder.SaveAccepted -= onAccepted;
            recorder.SaveProgress -= onProgress;
            recorder.ReplayPublished -= onPublished;
            recorder.ReplaySaved -= onSaved;
            recorder.ClipSaved -= onClip;
            recorder.SaveFailed -= onFailed;
        }
    }

    [Fact]
    public void Pending_feedback_names_the_transfer_and_not_the_private_staging_file()
    {
        var (store, _, _, _) = Archive("title");
        var job = Stage(store, "title");
        var pending = job.Receipt with { ArchivePending = true };
        string privateName = Path.GetFileNameWithoutExtension(pending.Path);

        Assert.Equal("Gallery transfer pending", AppHost.SavedClipTitle(pending));
        Assert.DoesNotContain(privateName, AppHost.SavedClipTitle(pending), StringComparison.OrdinalIgnoreCase);

        var placed = store.Archive(job, default);
        Assert.False(placed.ArchivePending);
        Assert.Equal("Game", AppHost.SavedClipTitle(placed));
    }

    [Fact]
    public async Task Archive_retry_reconciles_completed_job_and_retains_concurrent_pending_job()
    {
        var (store, _, _, _) = Archive("activity");
        var first = Stage(store, "activity", "First");
        var other = Stage(store, "activity", "Second");
        var history = new NativeUi.ShellActivityHistory();
        var pendingFirst = first.Receipt with { ArchivePending = true, ArchiveJobId = first.Id };
        long firstRow = history.RecordSaved(pendingFirst);
        long otherRow = history.RecordSaved(other.Receipt with { ArchivePending = true, ArchiveJobId = other.Id });
        var worker = new ReplayStagingRuntime(store, receipt => history.RecordSaved(receipt),
            (message, jobs) => history.RecordArchiveNotice(message, jobs))
            { RetryUnit = TimeSpan.FromMilliseconds(5) };
        try
        {
            using var otherHeld = File.OpenRead(other.Original.Path);
            using (File.OpenRead(first.Original.Path))
            {
                worker.Wake();
                await worker.WhenIdle().WaitAsync(Limit);
                Assert.Equal(ArchiveRetryState.Retryable, worker.RetryState);
                Assert.Equal(2, history.Snapshot().Count(row => row.ArchiveRetry));
            }
            Assert.Equal(ArchiveRetryOutcome.Started, worker.RetryNow());
            await worker.WhenIdle().WaitAsync(Limit);
            Assert.Equal(other.Id, Assert.Single(store.Load(out _)).Id);
            Assert.Equal(ArchiveRetryState.Retryable, worker.RetryState);
            var rows = history.Snapshot();
            Assert.Equal(first.Id, Assert.Single(rows, row => row.Id == firstRow && row.Title == "Saved First.mkv" && !row.ArchivePending).JobId);
            Assert.Equal(otherRow, Assert.Single(rows, row => row.ArchivePending).Id);
            var warning = Assert.Single(rows, row => row.ArchiveRetry);
            Assert.Equal(other.Id, warning.JobId);
            Assert.Equal(ReplayStagingRuntime.RetryUnfinishedNotice, warning.Detail);
            Assert.Equal(firstRow, history.RecordSaved(pendingFirst)); // Late delivery cannot resurrect a placed job.
            Assert.False(history.Snapshot().Single(row => row.Id == firstRow).ArchivePending);
            otherHeld.Dispose();
            Assert.Equal(ArchiveRetryOutcome.Started, worker.RetryNow());
            await worker.WhenIdle().WaitAsync(Limit);
            Assert.Equal(ArchiveRetryState.None, worker.RetryState);
            Assert.All(history.Snapshot(), row => { Assert.False(row.ArchiveRetry); Assert.False(row.ArchivePending); });
            Assert.Equal(2, history.Snapshot().Length);
        }
        finally { await worker.StopAsync(); }
    }

    [Fact]
    public async Task A_failed_transfer_warns_once_and_its_retry_completes_once()
    {
        var (store, _, directory, _) = Archive("retry");
        var job = Stage(store, "retry");
        var archived = new ConcurrentQueue<ReplaySaveReceipt>();
        var warnings = new ConcurrentQueue<string>();
        var warned = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var worker = new ReplayStagingRuntime(store, archived.Enqueue, message =>
        {
            warnings.Enqueue(message);
            warned.TrySetResult();
        });
        try
        {
            using (File.OpenRead(job.Original.Path))
            {
                worker.Wake();
                await warned.Task.WaitAsync(Limit);
                Assert.Empty(archived);
                Assert.Single(store.Load(out _));
                Assert.True(File.Exists(job.Original.Path));
            }
            worker.Wake();
            await worker.WhenIdle().WaitAsync(Limit);
        }
        finally { await worker.StopAsync(); }

        var receipt = Assert.Single(archived);
        Assert.Equal(Path.Combine(directory, "Game.mkv"), receipt.Path);
        Assert.True(AppHost.ReadyForAutomaticRemux(receipt));
        string warning = Assert.Single(warnings);
        Assert.DoesNotContain(store.MediaDirectory, warning, StringComparison.OrdinalIgnoreCase);
        Assert.Empty(store.Load(out _));
        Assert.Single(Directory.GetFiles(directory, "*.mkv"));
    }

    [Fact]
    public async Task Stopped_retries_are_reported_honestly_once_and_a_later_wake_still_completes_the_transfer()
    {
        var (store, _, directory, _) = Archive("stopped");
        var job = Stage(store, "stopped");
        var archived = new ConcurrentQueue<ReplaySaveReceipt>();
        var warnings = new ConcurrentQueue<string>();
        var stopped = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var worker = new ReplayStagingRuntime(store, archived.Enqueue, message =>
        {
            warnings.Enqueue(message);
            if (message == ReplayStagingRuntime.RetriesStoppedNotice) stopped.TrySetResult();
        }) { RetryUnit = TimeSpan.FromMilliseconds(5) };
        try
        {
            using (File.OpenRead(job.Original.Path))
            {
                worker.Wake();
                await stopped.Task.WaitAsync(Limit);
                await worker.WhenIdle().WaitAsync(Limit);
                Assert.Empty(archived);
                Assert.Single(store.Load(out _));
            }
            // Retries stopped, but the durable receipt resumes on the next save, start or wake.
            worker.Wake();
            await worker.WhenIdle().WaitAsync(Limit);
        }
        finally { await worker.StopAsync(); }

        Assert.Equal(new[] { ReplayStagingRuntime.TransferPendingNotice, ReplayStagingRuntime.RetriesStoppedNotice }, warnings);
        Assert.Contains("restart", ReplayStagingRuntime.RetriesStoppedNotice, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("next clip", ReplayStagingRuntime.RetriesStoppedNotice, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(Path.Combine(directory, "Game.mkv"), Assert.Single(archived).Path);
        Assert.Empty(store.Load(out _));
    }

    private static async Task Until(Func<bool> condition)
    {
        var deadline = DateTime.UtcNow + Limit;
        while (!condition())
        {
            Assert.True(DateTime.UtcNow < deadline, "condition not reached in time");
            await Task.Delay(5);
        }
    }

    [Fact]
    public async Task Retry_now_is_unavailable_and_starts_nothing_when_no_recoverable_transfer_is_pending()
    {
        var (store, _, _, _) = Archive("retry-none");
        var archived = new ConcurrentQueue<ReplaySaveReceipt>();
        var warnings = new ConcurrentQueue<string>();
        var worker = new ReplayStagingRuntime(store, archived.Enqueue, warnings.Enqueue);
        try
        {
            Assert.Equal(ArchiveRetryState.None, worker.RetryState);
            for (int i = 0; i < 3; i++) Assert.Equal(ArchiveRetryOutcome.NothingPending, worker.RetryNow());
            Assert.True(worker.WhenIdle().IsCompletedSuccessfully); // no worker was started
            Assert.Empty(archived);
            Assert.Empty(warnings);
        }
        finally { await worker.StopAsync(); }
        Assert.Equal(ArchiveRetryOutcome.NothingPending, worker.RetryNow());
    }

    [Fact]
    public async Task Retry_now_after_retries_stopped_makes_one_honest_attempt_and_then_completes_once_without_duplicates()
    {
        var (store, _, directory, _) = Archive("retry-now");
        var job = Stage(store, "retry-now");
        var archived = new ConcurrentQueue<ReplaySaveReceipt>();
        var warnings = new ConcurrentQueue<string>();
        var stopped = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var worker = new ReplayStagingRuntime(store, archived.Enqueue, message =>
        {
            warnings.Enqueue(message);
            if (message == ReplayStagingRuntime.RetriesStoppedNotice) stopped.TrySetResult();
        }) { RetryUnit = TimeSpan.FromMilliseconds(5) };
        try
        {
            using (File.OpenRead(job.Original.Path))
            {
                worker.Wake();
                await stopped.Task.WaitAsync(Limit);
                await worker.WhenIdle().WaitAsync(Limit);
                Assert.Equal(ArchiveRetryState.Retryable, worker.RetryState);

                // Still blocked: one attempt, reported once as unfinished, no new 75 s schedule, no repeated "pending".
                Assert.Equal(ArchiveRetryOutcome.Started, worker.RetryNow());
                await worker.WhenIdle().WaitAsync(Limit);
                Assert.Empty(archived);
                Assert.Equal(ArchiveRetryState.Retryable, worker.RetryState);
                Assert.Single(store.Load(out _));
                Assert.True(File.Exists(job.Original.Path));
            }
            Assert.Equal(new[] { ReplayStagingRuntime.TransferPendingNotice, ReplayStagingRuntime.RetriesStoppedNotice,
                ReplayStagingRuntime.RetryUnfinishedNotice }, warnings);

            // Unblocked: the same control completes the transfer exactly once, silently, and then disappears.
            Assert.Equal(ArchiveRetryOutcome.Started, worker.RetryNow());
            await worker.WhenIdle().WaitAsync(Limit);
            Assert.Equal(ArchiveRetryState.None, worker.RetryState);
            Assert.Equal(ArchiveRetryOutcome.NothingPending, worker.RetryNow());
            await worker.WhenIdle().WaitAsync(Limit);
        }
        finally { await worker.StopAsync(); }

        Assert.Equal(Path.Combine(directory, "Game.mkv"), Assert.Single(archived).Path);
        Assert.Single(Directory.GetFiles(directory, "*.mkv"));
        Assert.Empty(store.Load(out _));
        Assert.Equal(3, warnings.Count);
    }

    [Fact]
    public async Task Concurrent_retry_requests_during_a_delay_share_one_worker_and_complete_the_transfer_once()
    {
        var (store, _, directory, _) = Archive("retry-race");
        var job = Stage(store, "retry-race");
        var archived = new ConcurrentQueue<ReplaySaveReceipt>();
        var warnings = new ConcurrentQueue<string>();
        // A long delay: only Retry now (not the schedule) can resume the transfer during this test.
        var worker = new ReplayStagingRuntime(store, archived.Enqueue, warnings.Enqueue) { RetryUnit = TimeSpan.FromMinutes(5) };
        try
        {
            ArchiveRetryOutcome[] outcomes;
            using (File.OpenRead(job.Original.Path))
            {
                worker.Wake();
                await Until(() => worker.RetryState == ArchiveRetryState.Retryable);
                Assert.Equal(new[] { ReplayStagingRuntime.TransferPendingNotice }, warnings);
            }
            outcomes = new ArchiveRetryOutcome[8];
            Parallel.For(0, outcomes.Length, i => outcomes[i] = worker.RetryNow());
            await Until(() => worker.RetryState == ArchiveRetryState.None);
            await worker.WhenIdle().WaitAsync(Limit);

            Assert.Contains(ArchiveRetryOutcome.Started, outcomes);
            Assert.All(outcomes, o => Assert.True(o is ArchiveRetryOutcome.Started or ArchiveRetryOutcome.AlreadyRunning or ArchiveRetryOutcome.NothingPending));
        }
        finally { await worker.StopAsync(); }

        Assert.Equal(Path.Combine(directory, "Game.mkv"), Assert.Single(archived).Path);
        Assert.Single(Directory.GetFiles(directory, "*.mkv"));
        Assert.Equal(new[] { ReplayStagingRuntime.TransferPendingNotice }, warnings); // success adds no notice
        Assert.Equal(ArchiveRetryState.None, worker.RetryState);
    }

    [Fact]
    public async Task A_permanently_unreadable_receipt_never_offers_retry_now()
    {
        var (store, _, directory, _) = Archive("retry-corrupt");
        string bad = Path.Combine(store.Root, "jobs", Guid.NewGuid().ToString("N") + ".json");
        byte[] badBytes = "{ this is not a receipt"u8.ToArray();
        File.WriteAllBytes(bad, badBytes);
        var warnings = new ConcurrentQueue<string>();
        var worker = new ReplayStagingRuntime(store, _ => { }, warnings.Enqueue) { RetryUnit = TimeSpan.FromMilliseconds(5) };
        try
        {
            worker.Wake();
            await worker.WhenIdle().WaitAsync(Limit);
            Assert.Equal(ArchiveRetryState.None, worker.RetryState);
            Assert.Equal(ArchiveRetryOutcome.NothingPending, worker.RetryNow());
            await worker.WhenIdle().WaitAsync(Limit);
        }
        finally { await worker.StopAsync(); }

        Assert.Equal(new[] { ReplayStagingRuntime.UnreadableReceiptNotice }, warnings);
        Assert.False(ReplayStagingRuntime.OffersRetry(ReplayStagingRuntime.UnreadableReceiptNotice));
        Assert.True(ReplayStagingRuntime.OffersRetry(ReplayStagingRuntime.TransferPendingNotice));
        Assert.True(ReplayStagingRuntime.OffersRetry(ReplayStagingRuntime.RetriesStoppedNotice));
        Assert.True(ReplayStagingRuntime.OffersRetry(ReplayStagingRuntime.RetryUnfinishedNotice));
        Assert.Equal(badBytes, File.ReadAllBytes(bad));
        Assert.Empty(Directory.GetFiles(directory));
    }

    [Fact]
    public void The_production_retry_schedule_is_five_ten_twenty_and_forty_seconds()
    {
        // The other retry tests shorten RetryUnit; this pins what a real user waits (about 75 s in all).
        Assert.Equal(TimeSpan.FromSeconds(5), ReplayStagingRuntime.DefaultRetryUnit);
        var (store, _, _, _) = Archive("schedule");
        var worker = new ReplayStagingRuntime(store, _ => { }, _ => { });
        Assert.Equal(ReplayStagingRuntime.DefaultRetryUnit, worker.RetryUnit);
        Assert.Equal(4, ReplayStagingRuntime.MaxRetries);
        var delays = Enumerable.Range(0, ReplayStagingRuntime.MaxRetries)
            .Select(retry => ReplayStagingRuntime.RetryDelay(worker.RetryUnit, retry)).ToArray();
        Assert.Equal(new[] { 5, 10, 20, 40 }, delays.Select(d => (int)d.TotalSeconds));
        Assert.Equal(TimeSpan.FromSeconds(75), delays.Aggregate(TimeSpan.Zero, (sum, d) => sum + d));
    }

    [Fact]
    public async Task A_permanently_unreadable_receipt_is_reported_once_kept_and_never_starts_a_retry_cycle()
    {
        var (store, _, directory, _) = Archive("corrupt");
        var job = Stage(store, "corrupt");
        string bad = Path.Combine(store.Root, "jobs", Guid.NewGuid().ToString("N") + ".json");
        byte[] badBytes = "{ this is not a receipt"u8.ToArray();
        File.WriteAllBytes(bad, badBytes);
        var archived = new ConcurrentQueue<ReplaySaveReceipt>();
        var warnings = new ConcurrentQueue<string>();
        var worker = new ReplayStagingRuntime(store, archived.Enqueue, warnings.Enqueue) { RetryUnit = TimeSpan.FromMilliseconds(5) };
        try
        {
            worker.Wake();
            await worker.WhenIdle().WaitAsync(Limit);
            // A later save wakes the queue again: the same unreadable receipt must not be announced a second time.
            worker.Wake();
            await worker.WhenIdle().WaitAsync(Limit);
        }
        finally { await worker.StopAsync(); }

        // Readable receipts still transfer; the corrupt one is neither retried, nor announced as "pending", nor discarded.
        Assert.Equal(Path.Combine(directory, "Game.mkv"), Assert.Single(archived).Path);
        Assert.Equal(new[] { ReplayStagingRuntime.UnreadableReceiptNotice }, warnings);
        Assert.Equal(badBytes, File.ReadAllBytes(bad));
        Assert.Empty(store.Load(out int transient, out int unreadable));
        Assert.Equal((0, 1), (transient, unreadable));
    }

    [Fact]
    public void A_successful_on_screen_save_adds_no_second_activity_row_but_a_missing_receipt_still_explains_itself()
    {
        var clip = new SavedClip(@"C:\Clips\Game.mkv", @"C:\Clips", 30);
        // AppHost records the durable "Saved ..." row (also while the Gallery transfer is pending).
        Assert.Null(NativeUi.NativeWindow.OnScreenSaveNotice(clip));
        Assert.Null(NativeUi.NativeWindow.OnScreenSaveNotice(clip with { ArchivePending = true }));
        Assert.Contains("not saved", NativeUi.NativeWindow.OnScreenSaveNotice(null), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task A_restart_completes_a_pending_transfer_once()
    {
        var (store, _, directory, _) = Archive("restart");
        Stage(store, "restart");
        var archived = new ConcurrentQueue<ReplaySaveReceipt>();

        for (int start = 0; start < 2; start++)
        {
            var worker = new ReplayStagingRuntime(store, archived.Enqueue, message => Assert.Fail(message));
            worker.Wake();
            await worker.WhenIdle().WaitAsync(Limit);
            await worker.StopAsync();
        }

        Assert.Equal(Path.Combine(directory, "Game.mkv"), Assert.Single(archived).Path);
        Assert.Single(Directory.GetFiles(directory, "*.mkv"));
    }

    [Fact]
    public void Transfers_complete_once_each_in_capture_order()
    {
        var (store, _, directory, _) = Archive("order");
        var first = Stage(store, "order", "first");
        var second = Stage(store, "order", "second");
        Assert.Equal([first.Id, second.Id], store.Load(out _).OrderBy(job => job.Original.Stamp.Created).Select(job => job.Id));

        // A later clip may be placed first. Neither placement may take the other's identity or file.
        var late = store.Archive(second, default);
        var early = store.Archive(first, default);
        Assert.Equal(second.Receipt.SessionId, late.SessionId);
        Assert.Equal(first.Receipt.SessionId, early.SessionId);
        Assert.Equal(Path.Combine(directory, "second.mkv"), late.Path);
        Assert.Equal(Path.Combine(directory, "first.mkv"), early.Path);
        Assert.Empty(store.Load(out _));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public void Only_an_unpublished_copy_can_be_recreated_after_deletion(int stopAt)
    {
        string name = $"copy-deleted-{stopAt}";
        var (store, _, directory, _) = Archive(name);
        var job = Stage(store, name);
        int step = 0;
        Assert.Throws<OperationCanceledException>(() => store.Archive(job, default, _ =>
        {
            if (++step == stopAt) throw new OperationCanceledException();
        }));
        var saved = Assert.Single(store.Load(out _));
        string removed = stopAt == 1 ? Path.Combine(directory, $".muninn-{saved.CopyId:N}.partial") : saved.Destination!;
        Assert.True(File.Exists(removed));
        File.Delete(removed);
        if (stopAt == 1)
        {
            var result = store.Archive(saved, default);
            Assert.Equal(new byte[] { 1, 2, 3, 4 }, File.ReadAllBytes(result.Path));
            Assert.Single(Directory.GetFiles(directory, "*.mkv"));
            Assert.Empty(store.Load(out _));
        }
        else
        {
            Assert.Throws<IOException>(() => store.Archive(saved, default));
            Assert.False(File.Exists(removed));
            Assert.True(File.Exists(saved.Original.Path));
            Assert.Single(store.Load(out _));
        }
    }

    [Fact]
    public void Restart_after_original_retirement_finishes_the_receipt_without_a_second_publication()
    {
        const string name = "retired";
        var (store, _, directory, _) = Archive(name);
        var job = Stage(store, name);
        Assert.Throws<OperationCanceledException>(() => store.Archive(job, default, progress =>
        {
            if (progress.Committed) throw new OperationCanceledException();
        }));
        var committed = Assert.Single(store.Load(out _));
        File.Delete(job.Original.Path);
        var result = store.Archive(committed, default);
        Assert.Equal(committed.Destination, result.Path);
        Assert.Single(Directory.GetFiles(directory, "*.mkv"));
        Assert.Empty(store.Load(out _));
    }

    [Fact]
    public void A_journaled_shortcut_is_published_after_restart_before_the_copy_is_placed()
    {
        const string name = "pending-intent";
        var (store, _, _, _) = Archive(name);
        var job = Stage(store, name);
        var entry = Assert.IsType<ReplayPendingLink>(ReplayPendingLink.Prepare(job, shortcutOnly: true));
        string manifest = Assert.Single(Directory.GetFiles(Path.Combine(store.Root, "jobs")));
        File.WriteAllBytes(manifest, System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(job with { Pending = entry }));
        var recovered = Assert.Single(store.Load(out _));
        Assert.Throws<OperationCanceledException>(() => store.Archive(recovered, default, _ => throw new OperationCanceledException()));
        Assert.False(File.Exists(ReplayPendingLink.Temporary(job)));
        string visible = entry.PathFor(job);
        Assert.Equal(job.Original.Path, ReplayPendingLink.ReadShortcut(File.ReadAllBytes(visible)));
        store.Archive(Assert.Single(store.Load(out _)), default);
        Assert.False(File.Exists(visible));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Explorer_pending_access_survives_interruption_without_admitting_temporary_media(bool shortcutOnly)
    {
        string name = shortcutOnly ? "shortcut" : "pending";
        var (store, _, directory, settings) = Archive(name);
        var job = Stage(store, name);
        store.PreferShortcut = shortcutOnly;
        Assert.Throws<OperationCanceledException>(() => store.Archive(job, default, _ => throw new OperationCanceledException()));
        var reopened = new ReplayArchiveStore(store.Root, new ReplaySegmentCatalog(media.Out($"feedback-{name}.sqlite3")),
            () => settings, _ => false);
        var pending = Assert.Single(reopened.Load(out _));
        var link = Assert.IsType<ReplayPendingLink>(pending.Pending);
        string access = link.PathFor(pending);
        output.WriteLine($"Forced shortcut {shortcutOnly}, published {(link.ShortcutHash == null ? "file symlink" : "shell shortcut")}");
        Assert.Equal(directory, Path.GetDirectoryName(access));
        Assert.Contains("pending", access, StringComparison.OrdinalIgnoreCase);
        Assert.False(LibraryFiles.EligibleFile(access));
        Assert.False(File.Exists(Path.Combine(directory, "Game.mkv")));
        if (shortcutOnly) Assert.NotNull(link.ShortcutHash);
        if (link.ShortcutHash == null)
        {
            Assert.Equal(job.Original.Path, new FileInfo(access).LinkTarget);
            Assert.Equal(File.ReadAllBytes(job.Original.Path), File.ReadAllBytes(access));
        }
        else
        {
            Assert.Equal(".lnk", Path.GetExtension(access));
            Assert.Equal(job.Original.Path, ReplayPendingLink.ReadShortcut(File.ReadAllBytes(access)));
        }
        var result = reopened.Archive(pending, default);
        Assert.False(File.Exists(access));
        Assert.Equal(new byte[] { 1, 2, 3, 4 }, File.ReadAllBytes(result.Path));
        Assert.Empty(reopened.Load(out _));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Pending_shortcut_deletion_or_replacement_never_grants_ownership_of_the_new_occupant(bool replace)
    {
        string name = replace ? "foreign-link" : "deleted-link";
        var (store, _, directory, _) = Archive(name);
        store.PreferShortcut = true;
        var job = Stage(store, name);
        Assert.Throws<OperationCanceledException>(() => store.Archive(job, default, _ => throw new OperationCanceledException()));
        var pending = Assert.Single(store.Load(out _));
        string link = pending.Pending!.PathFor(pending);
        File.Delete(link);
        if (replace)
        {
            File.WriteAllText(link, "foreign");
            var placement = store.ArchiveWithCleanup(pending, default);
            Assert.True(placement.CleanupPending);
            Assert.Equal(Path.Combine(directory, "Game.mkv"), placement.Receipt.Path);
            Assert.Equal(placement.Receipt.PublishedMedia, Recorder.VerifyAdmission(placement.Receipt.Path, job.Receipt.SessionId));
            Assert.Equal("foreign", File.ReadAllText(link));
            Assert.True(File.Exists(job.Original.Path));
            File.Delete(link);
            pending = Assert.Single(store.Load(out _));
            Assert.True(pending.Committed && pending.CleanupOnly);
        }
        var result = store.Archive(pending, default);
        Assert.Equal(Path.Combine(directory, "Game.mkv"), result.Path);
        Assert.Single(Directory.GetFiles(directory, "*.mkv"));
        Assert.Empty(store.Load(out _));
    }

    [Fact]
    public async Task Legacy_receipt_and_preexisting_link_collision_allow_verified_placement_without_foreign_deletion()
    {
        const string name = "legacy-link";
        var (store, _, directory, _) = Archive(name);
        var job = Stage(store, name);
        // Freeze the field order of the receipt before Explorer links and rename intent were added.
        var legacy = new
        {
            job.Id, job.Root, job.Directory, job.PhysicalDirectory, job.Stem, job.Original, job.Proof,
            job.Receipt, job.Details, job.Destination, job.VerifiedCopy, job.Hash, job.Committed, job.CopyId, job.Writing
        };
        var manifest = Assert.Single(Directory.GetFiles(Path.Combine(store.Root, "jobs")));
        var bytes = System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(legacy);
        Assert.Equal(bytes, File.ReadAllBytes(manifest));
        File.WriteAllBytes(manifest, bytes);
        store.PreferShortcut = true;
        var foreign = Path.Combine(directory, $"Game (pending on SSD {job.Id.ToString("N")[..16]}).lnk");
        File.WriteAllText(foreign, "occupied");
        var placed = store.ArchiveWithCleanup(Assert.Single(store.Load(out _)), default);
        Assert.True(placed.CleanupPending);
        Assert.Equal("occupied", File.ReadAllText(foreign));
        Assert.Equal(File.ReadAllBytes(job.Original.Path), File.ReadAllBytes(placed.Receipt.Path));
        Assert.True(Assert.Single(store.Load(out _)).CleanupOnly);
        File.Delete(foreign);
        // A restarted worker must not hand a replacement occupant to automatic remux, even with identical bytes.
        string path = placed.Receipt.Path;
        File.Move(path, path + ".held");
        File.Copy(path + ".held", path);
        var saved = new ConcurrentQueue<ReplaySaveReceipt>();
        var retired = new ConcurrentQueue<ReplaySaveReceipt>();
        var worker = new ReplayStagingRuntime(store, saved.Enqueue, (_, _) => { }, retired.Enqueue)
            { RetryUnit = TimeSpan.FromMilliseconds(5) };
        try
        {
            worker.Wake();
            await worker.WhenIdle().WaitAsync(Limit);
            Assert.Empty(retired);
            Assert.True(Assert.Single(store.Load(out _)).CleanupOnly);
            job.Original.Verify();
            File.Move(path, path + ".replacement");
            File.Move(path + ".held", path);
            Assert.Equal(ArchiveRetryOutcome.Started, worker.RetryNow());
            await worker.WhenIdle().WaitAsync(Limit);
            Assert.Empty(saved);
            Assert.Equal(placed.Receipt.PublishedMedia, Assert.Single(retired).PublishedMedia);
        }
        finally { await worker.StopAsync(); }
        Assert.Empty(store.Load(out _));
        Assert.Single(Directory.GetFiles(directory, "*.mkv"));
    }

    [Fact]
    public void Upgrade_accepts_exact_legacy_archive_policy_without_relaxing_byte_checks()
    {
        const string name = "legacy-policy";
        var (store, root, _, _) = Archive(name);
        var job = Stage(store, name);
        var policy = new ReplayPolicy(Guid.NewGuid(), root, 600, false, 101, Guid.NewGuid());
        var legacy = new { policy.SaveId, policy.Root, policy.Limit, policy.Desktop, policy.FirstUs, policy.Process };
        var manifest = Assert.Single(Directory.GetFiles(Path.Combine(store.Root, "jobs")));
        var pending = job with { Receipt = job.Receipt with { FollowUp = policy } };
        var bytes = System.Text.Json.JsonSerializer.Serialize(pending);
        var encoded = System.Text.Json.JsonSerializer.Serialize(policy);
        Assert.Contains("\"FollowUp\":" + encoded, bytes);
        var original = bytes.Replace(encoded, System.Text.Json.JsonSerializer.Serialize(legacy));
        File.WriteAllText(manifest, original);
        var loaded = Assert.Single(store.Load(out int skipped));
        Assert.Equal(0, skipped);
        Assert.Equal(policy, loaded.Receipt.FollowUp);
        File.WriteAllText(manifest, original + " ");
        Assert.Throws<IOException>(() => store.Archive(loaded, default));
        File.WriteAllText(manifest, original);
        var placed = store.Archive(loaded, default);
        Assert.Equal(new byte[] { 1, 2, 3, 4 }, File.ReadAllBytes(placed.Path));
    }

    [Fact]
    public async Task Busy_shortcut_does_not_block_placement_or_repeat_admission_on_cleanup()
    {
        const string name = "busy-shortcut";
        var (store, root, directory, settings) = Archive(name);
        string temp = ClipNaming.ReserveStagingPath(store.MediaDirectory, ".mkv");
        await MediaFixture.WriteRemuxMkvAsync(temp);
        var original = File.ReadAllBytes(temp);
        var job = Stage(store, name, temp: temp);
        var entry = Assert.IsType<ReplayPendingLink>(ReplayPendingLink.Prepare(job, shortcutOnly: true));
        var policy = new ReplayPolicy(Guid.NewGuid(), root, 600, false);
        var pending = job with { Pending = entry, Receipt = job.Receipt with { FollowUp = policy } };
        var catalog = new ReplaySegmentCatalog(media.Out($"feedback-{name}.sqlite3"), store.Root);
        string manifest = Assert.Single(Directory.GetFiles(Path.Combine(store.Root, "jobs")));
        File.WriteAllBytes(manifest, System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(pending));
        Assert.True(LibraryFiles.TryUpdatePendingEntry(pending, retire: false));
        var saved = new ConcurrentQueue<ReplaySaveReceipt>();
        var notices = new ConcurrentQueue<string?>();
        var scheduler = new AutomaticRemuxScheduler();
        var retiredAtEnqueue = new ConcurrentQueue<bool>();
        void Offer(ReplaySaveReceipt receipt)
        {
            if (!AppHost.ReadyForAutomaticRemux(receipt)) return;
            retiredAtEnqueue.Enqueue(!File.Exists(manifest) && !File.Exists(job.Original.Path) && !File.Exists(entry.PathFor(job)));
            scheduler.TryEnqueue(receipt, 1);
        }
        var worker = new ReplayStagingRuntime(store, receipt =>
        {
            saved.Enqueue(receipt);
            Offer(receipt);
        }, (message, _) => notices.Enqueue(message), Offer);
        try
        {
            var placement = worker.TrackPlacement(job.Id, () => { });
            using (File.OpenRead(entry.PathFor(job)))
            {
                worker.Wake();
                await worker.WhenIdle().WaitAsync(Limit);
                Assert.Equal(Path.Combine(directory, "Game.mkv"), (await placement.WaitAsync(Limit))!.Path);
                Assert.Equal(ReplayStagingRuntime.CleanupNotice, Assert.Single(notices));
                Assert.True(Assert.Single(store.Load(out _)).CleanupOnly);
                Assert.True(File.Exists(job.Original.Path));
                var placed = Assert.Single(saved);
                Assert.Equal(job.Id, placed.ArchiveJobId);
                Assert.True(placed.ArchiveCleanupPending);
                Assert.Equal(policy, Assert.Single(catalog.PendingReplays()).Policy);
                Assert.True(catalog.ArchivePending(placed.PublishedMedia!));
                Assert.Null(scheduler.TryStart((1, 1), out _));
                await using var early = scheduler.TryStart((1, 1), out _);
                Assert.Null(early);
                Assert.Equal(0, scheduler.Count);
            }
            Assert.Equal(ArchiveRetryOutcome.Started, worker.RetryNow());
            await worker.WhenIdle().WaitAsync(Limit);
            Assert.Single(saved);
            Assert.Empty(store.Load(out _));
            Assert.Equal([ReplayStagingRuntime.CleanupNotice, null], notices);
            Assert.Single(Directory.GetFiles(directory, "*.mkv"));
            Assert.Equal(ArchiveRetryOutcome.NothingPending, worker.RetryNow());
            Assert.True(Assert.Single(retiredAtEnqueue));
            Assert.Null(scheduler.TryStart((2, 2), out _));
            await using var idle = Assert.IsType<AutomaticRemuxAttempt>(scheduler.TryStart((2, 2), out var work));
            var ready = work.Receipt;
            Assert.Equal(job.Id, ready.ArchiveJobId);
            Assert.Equal(await placement, ready.PublishedMedia);
            Assert.False(catalog.ArchivePending(ready.PublishedMedia!));
            var index = new LibraryIndex(media.Out(name + "-index.sqlite3"), Path.Combine(AppProfile.LocalDirectory, "clip-details"));
            var jobs = new MediaJobs(MediaOwnership.Current, () => 1);
            try
            {
                var result = await index.RemuxFreshRecordingAsync(ready.PublishedMedia!, ready.PublishedDetails!,
                    catalog, () => settings, jobs,
                    idle.Token, beginAutomaticCommit: () => idle.RequireAdmission(idle.TryBeginCommit()));
                Assert.NotNull(result);
                Assert.True(result.Status == LibraryIndex.RemuxStatus.Completed, result.Error);
                Assert.Equal(Path.ChangeExtension(ready.Path, ".mp4"), result.Output);
                Assert.True(File.Exists(result.Output));
                Assert.False(File.Exists(ready.Path));
                Assert.Empty(catalog.PendingReplays());
                Assert.Null(await index.RemuxFreshRecordingAsync(ready.PublishedMedia!, ready.PublishedDetails!,
                    catalog, () => settings, jobs, default));
                Assert.Single(Directory.GetFiles(directory, "*.mp4"));
                string storage = Path.Combine(root, ManagedLibraryArea.PreferredName, ReplayStorageJournal.Folder);
                Assert.Equal(original, File.ReadAllBytes(Assert.Single(Directory.GetFiles(storage, "*.mkv"))));
            }
            finally { await jobs.StopAsync(); }
            scheduler.Finish(false);
            Assert.Equal(0, scheduler.Count);
        }
        finally { await worker.StopAsync(); }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Committed_archive_waits_for_playback_and_queued_reads_before_retiring_the_original(bool playback)
    {
        string name = playback ? "lease-play" : "lease-read";
        var (store, _, directory, _) = Archive(name);
        var job = Stage(store, name);
        using (var lease = playback ? MediaOwnership.Current.TryAcquirePlayback(job.Original, job.Id)
                                    : MediaOwnership.Current.TryAcquire([job.Original], []))
        {
            Assert.NotNull(lease);
            Assert.Throws<IOException>(() => store.Archive(job, default));
            Assert.True(File.Exists(job.Original.Path));
            Assert.True(Assert.Single(store.Load(out _)).Committed);
        }
        var saved = store.Archive(Assert.Single(store.Load(out _)), default);
        Assert.Equal(Path.Combine(directory, "Game.mkv"), saved.Path);
        Assert.Single(Directory.GetFiles(directory, "*.mkv"));
        Assert.False(File.Exists(job.Original.Path));
        Assert.Empty(store.Load(out _));
    }

    [Fact]
    public void Hard_drive_progress_never_waits_for_an_unknown_or_missing_destination()
    {
        var (store, root, _, _) = Archive("probe");
        var worker = new ReplayStagingRuntime(store, _ => { }, _ => { });
        string missing = Path.Combine(root, "missing");
        Assert.False(worker.IsHdd(missing));
        Assert.False(worker.IsHdd(missing));
    }

    [Fact]
    public void Publication_is_reported_once_after_the_durable_commit_on_both_paths()
    {
        string source = Source("Recording", "Recorder.cs");
        const string published = "ReplayPublished?.Invoke(";
        Assert.Equal(2, Count(source, published));
        Assert.Equal(1, Count(source, "SaveAccepted?.Invoke("));
        Assert.Equal(1, Count(source, "SaveProgress?.Invoke("));

        // Staged: the SSD receipt is durable, the user is told, and only then may the transfer start.
        string staged = Between(source, "if (store != null)", "return durable;");
        InOrder(staged, "store.Stage(", "ArchivePending = true", "durable = (pending, receipt);", published, "archive!.Wake();");
        Assert.DoesNotContain("ClipSaved?.Invoke(", staged);
        Assert.DoesNotContain("ReplaySaved?.Invoke(", staged);

        // Direct, for an SSD or an HDD destination: the same single event follows the final publication.
        string direct = source[(source.IndexOf("return durable;", StringComparison.Ordinal))..];
        InOrder(direct, "ClipNaming.Publish(", "durable = (clip, receipt);", published, "ClipSaved?.Invoke(clip)", "ReplaySaved?.Invoke(receipt)");

        // Transfer completion only raises the Gallery events.
        string completion = Between(source, "void NotifySaved(", "\n    }");
        Assert.Contains("ReplaySaved?.Invoke(", completion);
        Assert.DoesNotContain(published, completion);

        // Progress is a hard-drive fallback and can never accompany an SSD-staged save.
        int progress = source.IndexOf("SaveProgress?.Invoke(", StringComparison.Ordinal);
        Assert.Contains("store == null && archive?.IsHdd(", source[Math.Max(0, progress - 300)..progress]);
    }

    [Fact]
    public void Only_publication_shows_the_saved_celebration()
    {
        string source = Source("Shell", "AppHost.cs");
        Assert.Equal(1, Count(source, "ShowClipFeedback(ClipEvent.Saved,"));
        Assert.Equal(1, Count(Between(source, "void OnReplayPublished(", "private async Task IngestNativeRecordedPublicationAsync("),
            "ShowClipFeedback("));
        Assert.DoesNotContain("ShowClipFeedback(", Between(source, "void OnReplaySaved(", "void OnReplayPublished("));
        Assert.DoesNotContain("ShowClipFeedback(", Between(source, "void OnSaveAccepted(", "void OnReplaySaved("));
        Assert.DoesNotContain("ShowClipFeedback(ClipEvent.SaveAccepted,", source);
    }

    [Fact]
    public async Task A_staged_save_that_nothing_can_join_closes_on_its_archived_file()
    {
        var (store, _, directory, settings) = Archive("separate");
        var queue = new ReplayAutoConsolidation(() => throw new InvalidOperationException(), () => settings);
        var order = new ReplayAdmissionOrder(queue);
        var worker = new ReplayStagingRuntime(store, _ => { }, (_, _) => { }, _ => { });
        try
        {
            string temp = ClipNaming.ReserveStagingPath(store.MediaDirectory, ".mkv");
            File.WriteAllBytes(temp, [1, 2, 3, 4]);
            var receipt = new ReplaySaveReceipt(temp, "Game", Guid.NewGuid(), 1, TimeSpan.FromSeconds(1),
                TimeSpan.FromSeconds(1), TimeSpan.Zero, TimeSpan.FromSeconds(1), 1, 1, DateTimeOffset.UnixEpoch, []);
            var boundary = new ReplayAdmissionOrder.Boundary(receipt.SessionId, 1, ReplayOverlapMode.Separate,
                120, settings.ClipsFolder, queue.Version, true);
            Assert.True(boundary.TracksPlacement(proof: false));
            Assert.False((boundary with { Mode = ReplayOverlapMode.CombineAfterRecording }).TracksPlacement(proof: false));
            Task<MediaSource?>? placement = null;
            var details = new ClipDetails(DateTimeOffset.UnixEpoch, "Game") { RecordingSessionId = receipt.SessionId };
            var job = store.Stage(receipt, details, settings.ClipsFolder, directory, "Game", null,
                (id, publish) => placement = worker.FollowPlacement(id, publish));
            // The arguments the recorder's staged path supplies.
            order.Saved(boundary, true, placement == null ? null : job.Original, details, placement);
            worker.Wake();
            await worker.WhenIdle().WaitAsync(Limit);
            var final = await placement!.WaitAsync(Limit);
            Assert.Equal(Path.Combine(directory, "Game.mkv"), final!.Path);
            var clock = System.Diagnostics.Stopwatch.StartNew();
            while (!queue.IsClosedClip(final) && clock.Elapsed < Limit) await Task.Delay(10);
            Assert.True(queue.IsClosedClip(final));
            Assert.False(queue.IsClosedClip(job.Original));
        }
        finally { await worker.StopAsync(); }
    }

    private (ReplayArchiveStore Store, string Root, string Directory, AppSettings Settings) Archive(string name)
    {
        string root = Directory.CreateDirectory(media.Out($"feedback-{name}")).FullName;
        string directory = Directory.CreateDirectory(Path.Combine(root, "Game")).FullName;
        var settings = new AppSettings { ClipsFolder = root };
        var store = new ReplayArchiveStore(media.Out($"feedback-{name}-staging"),
            new ReplaySegmentCatalog(media.Out($"feedback-{name}.sqlite3")), () => settings, _ => false);
        store.EnsureDirectories();
        return (store, root, directory, settings);
    }

    private ReplayArchiveJob Stage(ReplayArchiveStore store, string name, string stem = "Game", string? temp = null)
    {
        string root = media.Out($"feedback-{name}");
        if (temp == null)
        {
            temp = ClipNaming.ReserveStagingPath(store.MediaDirectory, ".mkv");
            File.WriteAllBytes(temp, [1, 2, 3, 4]);
        }
        var receipt = new ReplaySaveReceipt(temp, "Game", Guid.NewGuid(), 1, TimeSpan.FromSeconds(1),
            TimeSpan.FromSeconds(1), TimeSpan.Zero, TimeSpan.FromSeconds(1), 1, 1, DateTimeOffset.UnixEpoch, []);
        return store.Stage(receipt, new ClipDetails(DateTimeOffset.UnixEpoch, "Game") { RecordingSessionId = receipt.SessionId },
            root, Path.Combine(root, "Game"), stem, null, (_, publish) => publish());
    }

    private static int Count(string source, string value) => source.Split(value).Length - 1;

    private static string Between(string source, string start, string end)
    {
        int from = source.IndexOf(start, StringComparison.Ordinal);
        Assert.True(from >= 0, $"Missing: {start}");
        int to = source.IndexOf(end, from + start.Length, StringComparison.Ordinal);
        Assert.True(to > from, $"Missing after {start}: {end}");
        return source[from..to];
    }

    private static void InOrder(string source, params string[] values)
    {
        int at = 0;
        foreach (string value in values)
        {
            int next = source.IndexOf(value, at, StringComparison.Ordinal);
            Assert.True(next >= 0, $"Missing or out of order: {value}");
            at = next + value.Length;
        }
    }

    private static string Source(params string[] parts)
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "Muninn.slnx"))) dir = dir.Parent;
        Assert.NotNull(dir);
        return File.ReadAllText(Path.Combine([dir.FullName, "src", "Muninn", .. parts])).Replace("\r\n", "\n");
    }
}
