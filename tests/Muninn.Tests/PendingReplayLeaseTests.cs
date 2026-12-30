using Muninn.Gallery;
using Muninn.Library;
using Muninn.Media;
using Muninn.Recording;
using Muninn.NativeUi;
using Muninn.Web;
using Muninn.Shell;

namespace Muninn.Tests;

[Collection("media")]
public sealed class PendingReplayLeaseTests(MediaFixture media)
{
    private (ReplayArchiveStore Store, AppSettings Settings, ReplayArchiveJob Job) Stage(
        string name, PendingReplays pending, string? title = null)
    {
        string root = Directory.CreateDirectory(media.Out($"lease-{name}")).FullName;
        string directory = Directory.CreateDirectory(Path.Combine(root, "Game")).FullName;
        var settings = new AppSettings { ClipsFolder = root };
        var store = new ReplayArchiveStore(media.Out($"lease-{name}-private"),
            new ReplaySegmentCatalog(media.Out($"lease-{name}.sqlite3")), () => settings, _ => false)
            { Pending = pending };
        store.EnsureDirectories();
        string temp = ClipNaming.ReserveStagingPath(store.MediaDirectory, ".mkv");
        File.Copy(media.ThreeTracks, temp, true);
        var receipt = new ReplaySaveReceipt(temp, "Game", Guid.NewGuid(), 6, TimeSpan.FromSeconds(6),
            TimeSpan.FromSeconds(6), TimeSpan.Zero, TimeSpan.FromSeconds(6), 1, 1, DateTimeOffset.UnixEpoch, []);
        var job = store.Stage(receipt, new ClipDetails(DateTimeOffset.UnixEpoch, "Game", title)
            { RecordingSessionId = receipt.SessionId }, root, directory, "Game", null, (_, install) => install());
        return (store, settings, job);
    }

    [Fact]
    public async Task Export_and_share_use_the_open_SSD_clip_before_and_after_verified_placement()
    {
        Assert.False(AppProfile.UsesDefaultDataRoot);
        var registry = new PendingReplays();
        var (store, _, job) = Stage("outputs", registry);
        using var view = Assert.IsType<PendingReplayLease>(registry.TryAcquire(job.Id));
        var current = NativeLibrarySession.OpenPendingMedia(view);
        var id = current.Clip.Id;
        var editor = current.Editor;
        var info = await editor.InspectAsync(id, default);
        var selection = new EditSelection([new(.5, 2)], null, [new(info.Tracks.First().Index, .8)], "mp4", "high", null);
        var profile = new SharingProfile(Guid.NewGuid(), "Test share", 10);
        async Task<string> Complete(WebExportJob submitted)
        {
            var task = MediaJobs.Current.CompletionFor(Guid.ParseExact(submitted.Id,"N"));
            Assert.NotNull(task);
            var result = await task.WaitAsync(TimeSpan.FromSeconds(60));
            Assert.True(result.State == MediaJobState.Completed, result.Message ?? result.State.ToString());
            Assert.NotNull(result.Output);
            Assert.False(LibraryFiles.Within(result.Output, store.Root));
            var probe = await MediaInfo.ProbeAsync(result.Output, localOnly: true);
            Assert.InRange(probe.Duration, 1.35, 1.7);
            return result.Output;
        }

        await Assert.ThrowsAsync<ExportException>(() => editor.SubmitAsync(id, selection, default,
            exportDestination: Path.Combine(store.MediaDirectory, "private.mp4")));
        var exported = await Complete(await editor.SubmitAsync(id, selection, default));
        Assert.Equal(job.Directory, Path.GetDirectoryName(exported));
        Assert.False(view.Placement.IsCompleted);
        var shared = await Complete(await editor.SubmitAsync(id, selection, default, share: true, shareProfile: profile));
        Assert.Contains(job.Stem, Path.GetFileName(shared));
        Assert.False(view.Placement.IsCompleted);
        var worker = new ReplayStagingRuntime(store, _ => {}, _ => {});
        try
        {
            worker.Wake();
            var final = await view.Placement.WaitAsync(TimeSpan.FromSeconds(15));
            Assert.NotNull(final);
            var another = await editor.SubmitAsync(id, selection, default);
            var original = await editor.QueueSavedShareAsync(id, profile, default);
            view.Dispose();
            Assert.NotEqual(exported, await Complete(another));
            var full = await original.Completion.WaitAsync(TimeSpan.FromSeconds(60));
            Assert.True(full.State == MediaJobState.Completed, full.Message ?? full.State.ToString());
            await worker.WhenIdle().WaitAsync(TimeSpan.FromSeconds(15));
            Assert.True(File.Exists(final.Path));
            Assert.False(File.Exists(job.Original.Path));
            Assert.Empty(store.Load(out _));
        }
        finally { await worker.StopAsync(); }
    }

    [Fact]
    public async Task Pending_copy_is_bound_to_clicked_save_even_when_a_newer_clip_exists()
    {
        var registry = new PendingReplays();
        var (_, _, job) = Stage("copy-first", registry);
        var (_, _, newer) = Stage("copy-second", registry);
        var copies = new PublishedClipCopies();
        var receipt = job.Receipt with { ArchivePending = true, ArchiveJobId = job.Id };
        copies.Publish(1, receipt, registry);
        var clicked = copies.LastPublication!;
        copies.Publish(2, newer.Receipt with { ArchivePending = true, ArchiveJobId = newer.Id }, registry);
        Assert.Equal(job.Original, clicked.CopySource);
        Assert.Equal(newer.Original, copies.LastPublication!.CopySource);
        Assert.Null(registry.OutputFor(receipt with { SessionId = Guid.NewGuid() }));
        Assert.Null(registry.OutputFor(receipt with { ArchiveJobId = newer.Id }));
        var profile = PublishedClipCopies.Profile(new AppSettings());
        Assert.Throws<ExportException>(() => PublishedClipCopies.Submit(newer.Original, profile, MediaJobs.Current, clicked.Pending));
        var submitted = PublishedClipCopies.Submit(clicked.CopySource!, profile, MediaJobs.Current, clicked.Pending);
        var result = await submitted.Completion.WaitAsync(TimeSpan.FromSeconds(60));
        Assert.True(result.State == MediaJobState.Completed, result.Message);
        Assert.NotEmpty((await MediaInfo.ProbeAsync(result.Output!, localOnly: true)).Audio);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Copy_admission_only_follows_the_matching_verified_remux(bool matching)
    {
        var registry = new PendingReplays();
        var (_, _, staged) = Stage($"copy-remux-race-{matching}", registry);
        var copies = new PublishedClipCopies();
        var original = staged.Original;
        var published = staged.Receipt with { Path = original.Path, PublishedMedia = original, ArchivePending = false };
        copies.Publish(1, published, registry);
        copies.Verify(published);
        var selected = copies.Find(1)!;
        Assert.Equal(original, selected.Source);
        var mp4 = media.Out($"copy-remux-verified-{matching}.mp4");
        await MediaFixture.Run(["-i", original.Path, "-map", "0", "-c", "copy", mp4]);
        var replacement = MediaSource.Capture(mp4);
        File.Move(original.Path, original.Path + ".retained");
        var jobs = new MediaJobs(new MediaOwnership(), () => 1);
        var requests = new ClipSharing.ClipboardRequests(() => 1);
        var writes = new List<string>();
        var conversion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var waiting = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        copies.AutomaticRemux = candidate =>
        {
            if (candidate != original) return null;
            waiting.TrySetResult();
            return conversion.Task;
        };
        try
        {
            var profile = PublishedClipCopies.Profile(new AppSettings { ShareSizeMB = 8 });
            var click = copies.CopySelectedAsync(selected, profile, jobs, requests.Begin,
                (path, current) => { if (current()) writes.Add(path); return Task.FromResult(true); },
                (_, _, _) => { });
            await waiting.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.False(click.IsCompleted);
            Assert.Empty(writes);
            copies.Remux(matching ? original : MediaSource.Capture(media.TwoTracks), replacement);
            conversion.SetResult();
            await click.WaitAsync(TimeSpan.FromSeconds(60));
            if (!matching)
            {
                Assert.Empty(writes);
                Assert.Empty(jobs.Snapshot());
                return;
            }
            var shared = Assert.Single(writes);
            Assert.StartsWith(Path.GetFileNameWithoutExtension(mp4), Path.GetFileName(shared));
            Assert.NotEmpty((await MediaInfo.ProbeAsync(shared, localOnly: true)).Audio);
        }
        finally { await jobs.StopAsync(); }
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public async Task Copy_click_claims_intent_before_migration_and_waits_for_the_matching_receipt(
        bool settledAtClick, bool externalCopy)
    {
        var registry = new PendingReplays();
        var (store, _, job) = Stage($"copy-handoff-{settledAtClick}-{externalCopy}", registry);
        var copies = new PublishedClipCopies();
        copies.Publish(1, job.Receipt with { ArchivePending = true, ArchiveJobId = job.Id }, registry);
        var selected = copies.LastPublication!;
        Assert.Equal(job.Original, selected.CopySource);
        using var viewer = Assert.IsType<PendingReplayLease>(registry.TryAcquire(job.Id));
        var (receipt, _) = store.ArchiveWithCleanup(job, default,
            deferRetirement: (j, m) => registry.DeferRetirement(j, m, () => { }));
        var placed = Assert.IsType<MediaSource>(receipt.PublishedMedia);
        viewer.Dispose();
        var final = receipt with { ArchiveJobId = job.Id, ArchivePending = false };
        var profile = PublishedClipCopies.Profile(new AppSettings { ShareSizeMB = 8 });
        var jobs = new MediaJobs(new MediaOwnership(), () => 1);
        uint sequence = 1;
        var requests = new ClipSharing.ClipboardRequests(() => sequence);
        var old = requests.Begin();
        var writes = new List<string>();
        var notices = new List<string>();
        Task<bool> Copy(string path, Func<bool> current)
        {
            if (!current()) return Task.FromResult(false);
            writes.Add(path);
            return Task.FromResult(true);
        }
        void Notify(string title, string message, bool warning) => notices.Add(title);
        try
        {
            using var reservation = registry.ReserveRetirement(job, placed);
            if (settledAtClick)
            {
                reservation.Dispose();
                registry.EndMigration(job.Id, settled: true);
            }
            Assert.Null(selected.CopySource);
            var click = copies.CopySelectedAsync(selected, profile, jobs, requests.Begin, Copy, Notify);
            Assert.False(old());
            Assert.False(click.IsCompleted);
            var late = new MediaJobView(Guid.NewGuid(), "old", true, MediaJobState.Completed,
                null, TimeSpan.Zero, null, "old.mp4", null, false) { CanReveal = true };
            await PublishedClipCopies.CompleteAsync(late.Id, Task.FromResult(late), old, Copy, Notify);
            Assert.Empty(writes);
            Assert.Empty(notices);
            if (externalCopy) sequence++;
            if (!settledAtClick)
            {
                reservation.Dispose();
                registry.EndMigration(job.Id, settled: true);
            }
            var newer = final with { ArchiveJobId = Guid.NewGuid(), Path = media.TwoTracks,
                PublishedMedia = MediaSource.Capture(media.TwoTracks) };
            copies.Publish(2, newer);
            copies.Verify(newer);
            Assert.Null(copies.Find(1)!.Source);
            copies.Verify(final);
            await click.WaitAsync(TimeSpan.FromSeconds(60));
            if (externalCopy)
            {
                Assert.Empty(writes);
                Assert.Empty(notices);
                Assert.Empty(jobs.Snapshot());
                return;
            }
            var output = Assert.Single(writes);
            Assert.StartsWith(Path.GetFileNameWithoutExtension(placed.Path), Path.GetFileName(output));
            Assert.NotEmpty((await MediaInfo.ProbeAsync(output, localOnly: true)).Audio);
            Assert.Equal(placed, copies.Find(1)!.Source);
            Assert.Equal(newer.PublishedMedia, copies.Latest);
        }
        finally { await jobs.StopAsync(); }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Pending_exports_reserve_unique_automatic_names_before_publication(bool separate)
    {
        Assert.False(AppProfile.UsesDefaultDataRoot);
        var registry = new PendingReplays();
        var (_, _, job) = Stage(separate ? "long-parts" : "repeat", registry,
            separate ? new string('a', 200) : "Repeat");
        using var viewer = Assert.IsType<PendingReplayLease>(registry.TryAcquire(job.Id));
        var current = NativeLibrarySession.OpenPendingMedia(viewer);
        var jobs = new MediaJobs(new MediaOwnership(), () => 1);
        var editor = new WebEditorService(current.Library, jobs) { PendingOutput = viewer.Output };
        var id = current.Clip.Id;
        var info = await editor.InspectAsync(id, default);
        var selection = new EditSelection([new(.5, 1.5)], null, [new(info.Tracks.First().Index, .8)], "mp4", "high", null);
        var blocker = jobs.Submit(new("Blocker", false, [], media.Out("reserved-blocker.mp4"), async (_, token) =>
        {
            await Task.Delay(Timeout.Infinite, token);
            throw new InvalidOperationException();
        }));
        try
        {
            var first = await editor.SubmitAsync(id, selection, default, partNumber: separate ? 1 : null);
            string path = Path.Combine(job.Directory, first.Name);
            Assert.False(File.Exists(path));
            await Assert.ThrowsAsync<ExportException>(() => editor.SubmitAsync(id, selection, default, exportDestination: path));
            var second = await editor.SubmitAsync(id, selection, default, partNumber: separate ? 2 : null);
            Assert.NotEqual(first.Name, second.Name);
            if (separate)
            {
                Assert.EndsWith(" (edited part 01).mp4", first.Name);
                Assert.EndsWith(" (edited part 02).mp4", second.Name);
            }
            else Assert.EndsWith(" (edited) (2).mp4", second.Name);
            jobs.Cancel(blocker.Id);
            foreach (var request in new[] { first, second })
            {
                var result = await jobs.CompletionFor(Guid.ParseExact(request.Id, "N"))!.WaitAsync(TimeSpan.FromSeconds(60));
                Assert.True(result.State == MediaJobState.Completed, result.Message);
                Assert.Equal(Path.Combine(job.Directory, request.Name), result.Output);
                Assert.True(File.Exists(result.Output));
            }
        }
        finally { await jobs.StopAsync(); }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Automatic_name_retry_does_not_hide_queue_rejections(bool closing)
    {
        var registry = new PendingReplays();
        var (_, _, job) = Stage("rejected", registry);
        using var viewer = Assert.IsType<PendingReplayLease>(registry.TryAcquire(job.Id));
        var current = NativeLibrarySession.OpenPendingMedia(viewer);
        var jobs = new MediaJobs(new MediaOwnership(), () => 1);
        var editor = new WebEditorService(current.Library, jobs) { PendingOutput = viewer.Output };
        var info = await editor.InspectAsync(current.Clip.Id, default);
        var selection = new EditSelection([new(.5, 1.5)], null, [new(info.Tracks.First().Index, .8)], "mp4", "high", null);
        try
        {
            if (closing) await jobs.StopAsync();
            else for (int i = 0; i < 32; i++)
                jobs.Submit(new("Blocker", false, [], media.Out($"queue-{i}.mp4"), async (_, token) =>
                {
                    await Task.Delay(Timeout.Infinite, token);
                    throw new InvalidOperationException();
                }));
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            var error = await Assert.ThrowsAsync<ExportException>(() =>
                editor.SubmitAsync(current.Clip.Id, selection, deadline.Token));
            Assert.Contains(closing ? "closing" : "queue is full", error.Message);
        }
        finally { await jobs.StopAsync(); }
    }

    [Fact]
    public async Task Navigation_during_admission_preserves_original_and_separate_part_submissions()
    {
        var registry = new PendingReplays();
        var (store, _, job) = Stage("navigation", registry);
        using var view = Assert.IsType<PendingReplayLease>(registry.TryAcquire(job.Id));
        var current = NativeLibrarySession.OpenPendingMedia(view);
        var id = current.Clip.Id;
        var worker = new ReplayStagingRuntime(store, _ => {}, _ => {});
        try
        {
            using var admission = view.Retain();
            worker.Wake();
            await view.Placement.WaitAsync(TimeSpan.FromSeconds(15));
            view.Dispose();
            view.Dispose();
            Assert.Throws<ObjectDisposedException>(() => view.Retain());
            var info = await current.Editor.InspectAsync(id, default);
            var profile = new SharingProfile(Guid.NewGuid(), "Original", 10);
            List<WebExportJob> submitted = [await current.Editor.SubmitSavedShareAsync(id, profile, default)];
            foreach (var start in new[] { .25, 1.5 })
            {
                var selection = new EditSelection([new(start, start + 1)], null, [new(info.Tracks.First().Index, .8)], "mp4", "high", null);
                submitted.Add(await current.Editor.SubmitAsync(id, selection, default, partNumber: submitted.Count));
            }
            admission.Dispose();
            admission.Dispose();
            Assert.False(view.IsActive);
            foreach (var request in submitted)
            {
                var result = await MediaJobs.Current.CompletionFor(Guid.ParseExact(request.Id,"N"))!.WaitAsync(TimeSpan.FromSeconds(60));
                Assert.True(result.State == MediaJobState.Completed, result.Message);
                Assert.True(File.Exists(result.Output));
            }
            await worker.WhenIdle().WaitAsync(TimeSpan.FromSeconds(15));
            Assert.False(File.Exists(job.Original.Path));
        }
        finally { await worker.StopAsync(); }
    }

    [Fact]
    public async Task Queued_job_keeps_the_SSD_copy_after_close_and_cancellation_releases_it()
    {
        var registry = new PendingReplays();
        var (store, _, job) = Stage("cancel-output", registry);
        using var view = Assert.IsType<PendingReplayLease>(registry.TryAcquire(job.Id));
        var jobs = new MediaJobs(MediaOwnership.Current, () => 1);
        var blocker = jobs.Submit(new("Blocker", false, [], media.Out("blocker.mp4"), async (_, token) =>
        {
            await Task.Delay(Timeout.Infinite, token);
            throw new InvalidOperationException();
        }));
        var worker = new ReplayStagingRuntime(store, _ => {}, _ => {});
        try
        {
            var pending = jobs.Submit(new("Pending export", false, [job.Original], media.Out("cancel.mp4"),
                (_, _) => throw new InvalidOperationException()) { PendingSource = view.Output });
            view.Dispose();
            worker.Wake();
            Assert.NotNull(await view.Placement.WaitAsync(TimeSpan.FromSeconds(15)));
            Assert.True(File.Exists(job.Original.Path));
            jobs.Cancel(pending.Id);
            var result = await pending.Completion;
            Assert.Equal(MediaJobState.Cancelled, result.State);
            Assert.False(result.CanRetry);
            Assert.Null(jobs.Retry(pending.Id));
            await worker.WhenIdle().WaitAsync(TimeSpan.FromSeconds(15));
            Assert.False(File.Exists(job.Original.Path));
            Assert.Empty(store.Load(out _));
        }
        finally
        {
            jobs.Cancel(blocker.Id);
            await blocker.Completion.WaitAsync(TimeSpan.FromSeconds(10));
            await worker.StopAsync();
        }
    }

    [Fact]
    public async Task Pending_exports_fail_closed_after_a_library_change()
    {
        var registry = new PendingReplays();
        var (store, settings, job) = Stage("revoked", registry);
        using var view = Assert.IsType<PendingReplayLease>(registry.TryAcquire(job.Id));
        var current = NativeLibrarySession.OpenPendingMedia(view);
        var copies = new PublishedClipCopies();
        copies.Publish(1, view.Item.Receipt, registry);
        Assert.Equal(job.Original, copies.LastPublication!.CopySource);
        settings.ClipsFolder = media.Out("other");
        Assert.Null(copies.LastPublication.CopySource);
        await Assert.ThrowsAsync<ExportException>(() => current.Editor.QueueSavedShareAsync(current.Clip.Id,
            new SharingProfile(Guid.NewGuid(), "Test share", 10), default));
        Assert.True(File.Exists(job.Original.Path));
    }

    [Fact]
    public async Task Archive_copies_while_viewing_and_last_release_retires_without_a_retry_warning()
    {
        var pending = new PendingReplays();
        var changed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        pending.Changed += () => changed.TrySetResult();
        var (store, _, job) = Stage("view", pending);
        await changed.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var item = Assert.Single(pending.Snapshot());
        Assert.Equal(job.Id, item.Id);
        Assert.Equal(job.Original, item.Source);
        Assert.True(item.Receipt.ArchivePending);
        using var first = Assert.IsType<PendingReplayLease>(pending.TryAcquire(job.Id));
        using var second = Assert.IsType<PendingReplayLease>(pending.TryAcquire(job.Id));
        List<ReplaySaveReceipt> archived = [];
        List<string> warnings = [];
        var runtime = new ReplayStagingRuntime(store, archived.Add, warnings.Add);
        try
        {
            runtime.Wake();
            var final = await first.Placement.WaitAsync(TimeSpan.FromSeconds(15));
            await runtime.WhenIdle().WaitAsync(TimeSpan.FromSeconds(10));
            Assert.NotNull(final);
            Assert.True(File.Exists(job.Original.Path));
            Assert.True(File.Exists(final.Path));
            Assert.True(Assert.Single(store.Load(out _)).Committed);
            Assert.Equal(job.Id, pending.FindPlacement(final)?.Id);
            // A reader still owns the pending draft. Neither side can move yet.
            using (var move = MediaOwnership.Current.TryReserveVisibility([final]))
                Assert.Null(move);
            Assert.Throws<IOException>(() => File.Move(final.Path, final.Path + ".moved"));
            Assert.Empty(archived);
            first.Dispose();
            first.Dispose();
            Assert.False(first.IsActive);
            Assert.True(second.IsActive);
            runtime.Wake();
            await runtime.WhenIdle().WaitAsync(TimeSpan.FromSeconds(10));
            Assert.Empty(archived);
            Assert.True(File.Exists(job.Original.Path));
            using (ReplayDiskAdmission.Current.BeginSave(Path.GetDirectoryName(job.Original.Path)!))
            {
                second.Dispose();
                using var reopened = Assert.IsType<PendingReplayLease>(pending.TryAcquire(job.Id));
                Assert.Equal(final, await reopened.Placement);
                using var blocked = MediaOwnership.Current.TryReserveVisibility([final]);
                Assert.Null(blocked);
            }
            await runtime.WhenIdle().WaitAsync(TimeSpan.FromSeconds(10));
            Assert.Equal(final, Assert.Single(archived).PublishedMedia);
            Assert.Null(pending.FindPlacement(final));
            using var allowed = MediaOwnership.Current.TryReserveVisibility([final]);
            Assert.NotNull(allowed);
            Assert.Empty(warnings);
            Assert.False(File.Exists(job.Original.Path));
            Assert.Empty(store.Load(out _));
            Assert.Empty(pending.Snapshot());
            Assert.Null(pending.TryAcquire(job.Id));
        }
        finally { await runtime.StopAsync(); }
    }

    [Theory]
    [InlineData("excluded")]
    [InlineData("changed-root")]
    [InlineData("replaced")]
    [InlineData("invalid-journal")]
    public void Recovery_and_open_require_a_current_authorized_durable_source(string fault)
    {
        var (store, settings, job) = Stage(fault, new PendingReplays());
        var recovered = new PendingReplays();
        var jobs = store.Load(out _);
        recovered.Recover(store, jobs);
        recovered.Recover(store, jobs);
        Assert.Single(recovered.Snapshot());
        using (var lease = recovered.TryAcquire(job.Id)) Assert.NotNull(lease);
        switch (fault)
        {
            case "excluded": settings.LibraryExclusions = ["Game"]; break;
            case "changed-root": settings.ClipsFolder = media.Out("other-root"); break;
            case "replaced":
                File.Move(job.Original.Path, job.Original.Path + ".held");
                File.Copy(media.ThreeTracks, job.Original.Path);
                break;
            case "invalid-journal":
                File.WriteAllText(Assert.Single(Directory.GetFiles(Path.Combine(store.Root, "jobs"))), "{");
                break;
        }
        Assert.Null(recovered.TryAcquire(job.Id));
        var restarted = new PendingReplays();
        restarted.Recover(store, jobs);
        Assert.Empty(restarted.Snapshot());
        Assert.True(File.Exists(job.Original.Path));
    }

    [Fact]
    public async Task Busy_destination_retains_the_pending_draft_until_retirement_can_start()
    {
        var pending = new PendingReplays();
        var (store, _, job) = Stage("busy-retirement", pending);
        using var first = Assert.IsType<PendingReplayLease>(pending.TryAcquire(job.Id));
        void Archive() => store.ArchiveWithCleanup(Assert.Single(store.Load(out _)), default,
            deferRetirement: (j, m) => pending.DeferRetirement(j, m, () => { }));
        Archive();
        var final = Assert.IsType<MediaSource>(await first.Placement.WaitAsync(TimeSpan.FromSeconds(5)));
        using (var other = MediaOwnership.Current.TryAcquire([final], []))
        {
            Assert.NotNull(other);
            first.Dispose();
            Assert.Throws<IOException>(Archive);
            Assert.Equal(job.Id, pending.FindPlacement(final)?.Id);
            using var reopened = Assert.IsType<PendingReplayLease>(pending.TryAcquire(job.Id));
            Assert.Equal(final, await reopened.Placement);
        }
        Archive();
        Assert.Null(pending.FindPlacement(final));
        Assert.Empty(store.Load(out _));
    }

    [Fact]
    public async Task Failed_migration_without_viewers_keeps_the_destination_stationary_until_retry()
    {
        var pending = new PendingReplays();
        var (store, _, job) = Stage("failed-migration", pending);
        IDisposable? other = null;
        MediaSource? destination = null;
        try
        {
            Assert.Throws<IOException>(() => store.ArchiveWithCleanup(job, default, deferRetirement: (j, m) =>
            {
                destination = m;
                other = MediaOwnership.Current.TryAcquire([m], []);
                return pending.DeferRetirement(j, m, () => { });
            }));
            Assert.NotNull(other);
        }
        finally { other?.Dispose(); }
        Assert.NotNull(destination);
        using (var move = MediaOwnership.Current.TryReserveVisibility([destination])) Assert.Null(move);
        var handoff = Assert.IsType<PendingPlacement>(pending.FindPlacement(destination));
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        Task<PendingReplayLease?> click;
        using (pending.ReserveRetirement(job, destination))
        {
            Assert.Null(pending.TryAcquire(job.Id));
            click = pending.AcquireForOpenAsync(job.Id, timeout.Token);
            Assert.False(click.IsCompleted);
            using var cancel = new CancellationTokenSource();
            var abandoned = pending.AcquireForOpenAsync(job.Id, cancel.Token);
            cancel.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => abandoned);
        }
        pending.EndMigration(job.Id, settled: false);
        using (var reopened = await click) Assert.NotNull(reopened);
        Assert.False(handoff.Migrated);
        store.ArchiveWithCleanup(Assert.Single(store.Load(out _)), default,
            deferRetirement: (j, m) => pending.DeferRetirement(j, m, () => { }));
        Assert.True(handoff.Migrated);
        Assert.Null(await pending.AcquireForOpenAsync(job.Id, timeout.Token));
        using var allowed = MediaOwnership.Current.TryReserveVisibility([destination]);
        Assert.NotNull(allowed);
    }

    [Fact]
    public async Task Transfer_and_activity_clicks_wait_for_migration_and_resolve_only_the_exact_indexed_file()
    {
        Assert.False(AppProfile.UsesDefaultDataRoot);
        var pending = new PendingReplays();
        var (store, _, job) = Stage("handoff-click", pending);
        using var viewer = Assert.IsType<PendingReplayLease>(pending.TryAcquire(job.Id));
        var (receipt, _) = store.ArchiveWithCleanup(job, default,
            deferRetirement: (j, m) => pending.DeferRetirement(j, m, () => { }));
        var destination = Assert.IsType<MediaSource>(receipt.PublishedMedia);
        viewer.Dispose();

        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        Task<PendingReplayLease?> click;
        PendingPlacement handoff;
        using (pending.ReserveRetirement(job, destination))
        {
            handoff = Assert.IsType<PendingPlacement>(pending.PlacementForOpen(job.Id));
            click = pending.AcquireForOpenAsync(job.Id, deadline.Token);
            Assert.False(click.IsCompleted);
            Assert.False(handoff.Migrated);
        }
        pending.EndMigration(job.Id, settled: true);
        Assert.Null(await click);
        Assert.Null(pending.PlacementForOpen(job.Id));
        Assert.Equal(destination, handoff.Destination);

        var item = new ClipItem(new FileInfo(destination.Path), job.Details, new ClipHeader(6, job.Details.CapturedAt));
        bool eligible = true;
        var library = new LibraryPageService(_ => Task.FromResult(new LibrarySnapshot([item], 1)), () => 1,
            _ => destination, new SessionMediaRegistry(), () => [job.Root], isEligible: _ => eligible);
        var clip = Assert.IsType<ClipDto>(await NativeWindow.ResolveMigratedClipAsync(handoff, library, deadline.Token));
        Assert.True(library.Registry.TryGetBinding(clip.Id, out _, out var bound));
        Assert.Equal(destination, Assert.IsType<MediaSource>(bound));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            NativeWindow.ResolveMigratedClipAsync(handoff, library, new CancellationToken(true)));
        eligible = false;
        Assert.Null(await NativeWindow.ResolveMigratedClipAsync(handoff, library, default));
        eligible = true;
        File.Move(destination.Path, destination.Path + ".original");
        File.Copy(media.ThreeTracks, destination.Path);
        Assert.Null(await NativeWindow.ResolveMigratedClipAsync(handoff, library, default));
    }

    [Fact]
    public void Changed_destination_binding_cannot_resolve_a_pending_viewer()
    {
        var pending = new PendingReplays();
        var (_, _, job) = Stage("redirect", pending);
        using var lease = Assert.IsType<PendingReplayLease>(pending.TryAcquire(job.Id));
        var other = MediaSource.Capture(media.ThreeTracks);
        Assert.Throws<IOException>(() => pending.DeferRetirement(job with { Stem = "Changed" }, other, () => { }));
        Assert.False(lease.Placement.IsCompleted);
        Assert.Single(pending.Snapshot());
    }
}
