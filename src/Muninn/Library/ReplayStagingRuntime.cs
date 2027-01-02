using System.Diagnostics;
using Muninn.Discovery;
using Muninn.Gallery;
using Muninn.Recording;
using Muninn.Media;

namespace Muninn.Library;

internal enum ArchiveRetryState { None, Retryable, Running }
internal enum ArchiveRetryOutcome { NothingPending, Started, AlreadyRunning }

// One writer per profile. The durable receipts, not worker tasks, own pending
// transfers. A blocked drive never holds the recorder or native snapshot gate.
internal sealed class ReplayStagingRuntime(ReplayArchiveStore store, Action<ReplaySaveReceipt> archived,
    Action<string?, IReadOnlyList<Guid?>> report, Action<ReplaySaveReceipt>? cleanupCompleted = null)
{
    // A null message clears a retry warning. A null job ID identifies a queue read with no verified job identity.
    internal ReplayStagingRuntime(ReplayArchiveStore store, Action<ReplaySaveReceipt> archived, Action<string> attention)
        : this(store, archived, (message, _) => { if (message != null) attention(message); }) { }
    internal const string OptInVariable = "MUNINN_SSD_REPLAY_STAGING";
    internal const string CleanupNotice =
        "Clip saved to Gallery. The pending link could not be verified or removed. The SSD copy was kept. Check the recording folder before retrying.";
    internal const string TransferPendingNotice =
        "Saved on SSD. Gallery transfer pending; Muninn is retrying. Check the recording folder, available space and file access.";
    internal const string RetriesStoppedNotice =
        "Gallery transfer still pending. Automatic retries stopped; the clip is safe on the SSD. " +
        "It transfers after your next clip is saved or when Muninn restarts.";
    internal const string UnreadableReceiptNotice =
        "A saved clip's transfer record can't be read, so that clip stays on the SSD and will not transfer automatically. " +
        "Nothing was deleted: the record and its media remain in the ReplayStaging folder of the Muninn data folder.";
    internal const string RetryUnfinishedNotice =
        "Retry did not finish. The clip is still safe on the SSD. Check the recording folder, available space and file access, then try again.";
    // Only a transfer that can still complete offers "Retry now"; an unreadable record never does.
    internal static bool OffersRetry(string notice) => notice != UnreadableReceiptNotice;
    private const long CapBytes = 8L << 30;
    // Backoff step: 5 s, 10 s, 20 s, 40 s (about 75 s in all). Tests shorten it.
    internal const int MaxRetries = 4;
    internal static readonly TimeSpan DefaultRetryUnit = TimeSpan.FromSeconds(5);
    internal static TimeSpan RetryDelay(TimeSpan unit, int retry) => unit * (1 << retry);
    internal TimeSpan RetryUnit { get; init; } = DefaultRetryUnit;
    // Narrow seams so Plan's route and pressure rules are testable without a real HDD, the native ring or the
    // process-wide opt-in variable. Production defaults read exactly what Plan used to read inline.
    internal Func<bool> OptedIn { get; init; } = () => Environment.GetEnvironmentVariable(OptInVariable) == "1";
    // The owner-selected SSD folder (Settings, track B UI). When set it replaces the legacy
    // environment opt-in and is verified as SSD on its own volume before any save uses it.
    internal Func<string?> SelectedFolder { get; init; } = () => AppSettings.Current.ReplayStagingFolder;
    internal Func<IEnumerable<string>> LibraryRoots { get; init; } = () =>
        [AppSettings.Current.ClipsFolder, .. AppSettings.Current.AdditionalClipSources ?? []];
    // Tests and direct constructors do not automatically stage; production Create wires this policy.
    internal Func<bool> AutomaticStagingAllowed { get; init; } = static () => false;
    internal Func<bool> StagingDisabled { get; init; } = static () => false;
    private enum StagingMode { Off, Custom, Automatic, LegacyOptIn }
    private StagingMode SelectMode(string? folder) => StagingDisabled() ? StagingMode.Off :
        folder != null ? StagingMode.Custom : AutomaticStagingAllowed() ? StagingMode.Automatic :
        OptedIn() ? StagingMode.LegacyOptIn : StagingMode.Off;
    internal Func<long> BufferBytes { get; init; } = () => CaptureEngine.GetStats().BufferBytes;
    internal Func<string, long> FreeBytes { get; init; } = root => new DriveInfo(Path.GetPathRoot(root)!).AvailableFreeSpace;
    private readonly object _gate = new();
    private readonly CancellationTokenSource _shutdown = new();
    private Task? _worker;
    private readonly Dictionary<Guid, TaskCompletionSource<MediaSource?>> _placements = [];
    private bool _again;
    private bool _restore;
    private bool _finishing;
    private TaskCompletionSource? _retryWake;
    private readonly object _probeGate = new();
    private Task<bool> _probe = Task.FromResult(false);
    private string? _probeRoot;
    private string? _probeStagingFolder;
    private StagingMode _probeStagingMode;
    internal Func<string, CancellationToken, Task<RecordingDestinationMedia.BackingMedia>> Classify { get; init; } =
        RecordingDestinationMedia.ClassifyAsync;
    private int _unreadableSeen;
    private bool _queueWasUnavailable;
    private bool _recoverable; // guarded by _gate: the last attempt left a retryable transfer
    private bool _manual;      // guarded by _gate: a user asked for the next attempt
    private sealed record Route(string Root, string PhysicalRoot, string StagingVolume, string? StagingRoot = null);
    private volatile Route? _route;
    private sealed record Destination(string Root, bool Hdd, long CheckedAt);
    private volatile Destination? _destination;

    internal static ReplayStagingRuntime Create(Action<ReplaySaveReceipt> archived, Action<string?, IReadOnlyList<Guid?>> attention,
        Action<ReplaySaveReceipt> cleanupCompleted) =>
        new(new(Path.Combine(AppProfile.LocalDirectory, "ReplayStaging"), ReplaySegmentCatalog.Current,
            () => AppSettings.Current, path => PersonalLibrary.Current.IsReplayPathReserved(path))
            { Pending = PendingReplays.Current }, archived, attention, cleanupCompleted)
        {
            AutomaticStagingAllowed = static () => AppProfile.IsPersonal && AppProfile.UsesDefaultDataRoot &&
                System.Windows.Application.Current is App { NativeProduction: true },
            StagingDisabled = static () => AppSettings.Current.ReplayStagingDisabled
        };

    internal void Start()
    {
        if (!AppProfile.IsPersonal) return;
        _ = WarmUpAsync(AppSettings.Current.ClipsFolder);
        // Opting out affects new saves only. Never discard an existing receipt.
        // Direct saves can have outstanding work even without a staging directory.
        _restore = true;
        Wake();

    }

    // Never waits: an unknown destination reports false and is probed for the next save.
    internal bool IsHdd(string root)
    {
        if (_destination is { } known && SavedRecordingFolders.Paths.Equals(known.Root, root)) return known.Hdd;
        _ = WarmUpAsync(root);
        return false;
    }

    // Test seam: the route a real HDD probe would have published.
    internal void AssumeRoute(string root, string physicalRoot, string stagingVolume, string? stagingRoot = null) =>
        _route = new(root, physicalRoot, stagingVolume, stagingRoot);

    // A selected staging area must never be library content: no root may contain it or sit inside it.
    internal static bool OutsideLibraries(string area, IEnumerable<string> roots) =>
        roots.Where(r => !string.IsNullOrWhiteSpace(r)).All(r =>
            !LibraryFiles.Within(area, r) && !LibraryFiles.Within(r, area) && !SavedRecordingFolders.Paths.Equals(r, area));

    private bool CurrentProbe(string root, string? selected, StagingMode mode)
    {
        lock (_probeGate)
            return !_shutdown.IsCancellationRequested && _probeStagingMode == mode &&
                SavedRecordingFolders.Paths.Equals(_probeRoot, root) &&
                SavedRecordingFolders.Paths.Equals(_probeStagingFolder, selected);
    }

    // The storage provider only admits one probe at a time. Share the settings probe and
    // serialize a changed root behind it, without making a save wait for either disk.
    internal Task<bool> WarmUpAsync(string root)
    {
        lock (_probeGate)
        {
            if (_shutdown.IsCancellationRequested) return Task.FromResult(false);
            var selected = SelectedFolder();
            var mode = SelectMode(selected);
            if (!_probe.IsCompleted && CurrentProbe(root, selected, mode)) return _probe;
            _probeRoot = root;
            _probeStagingFolder = selected;
            _probeStagingMode = mode;
            var previous = _probe;
            return _probe = Task.Run(async () =>
            {
                await previous.ConfigureAwait(false);
                if (!CurrentProbe(root, selected, mode)) return false;
                return await ProbeAsync(root, selected, mode).ConfigureAwait(false);
            });
        }
    }

    private async Task<bool> ProbeAsync(string root, string? selected, StagingMode mode)
    {
        // The Windows disk provider returns Unknown while another probe owns it.
        // Recover here, without waiting for a hotkey to trigger the next attempt.
        async Task<RecordingDestinationMedia.BackingMedia> IdentifyAsync(string directory)
        {
            var token = _shutdown.Token;
            var result = await Classify(directory, token).ConfigureAwait(false);
            for (int retry = 0; retry < 2 && mode != StagingMode.Off &&
                result == RecordingDestinationMedia.BackingMedia.Unknown; retry++)
            {
                await Task.Delay(retry == 0 ? 350 : 1500, token).ConfigureAwait(false);
                if (!CurrentProbe(root, selected, mode)) break;
                result = await Classify(directory, token).ConfigureAwait(false);
            }
            return result;
        }

        long started = Environment.TickCount64;
        bool hdd = false;
        var previous = _route;
        try
        {
            string? targetVolume = LibraryFiles.RootVolume(root);
            if (targetVolume == null) return false;
            var media = await IdentifyAsync(root).ConfigureAwait(false);
            if (!CurrentProbe(root, selected, mode) || media == RecordingDestinationMedia.BackingMedia.Unknown ||
                targetVolume != LibraryFiles.RootVolume(root)) return false;
            hdd = media == RecordingDestinationMedia.BackingMedia.Hdd;
            _destination = new(root, hdd, Environment.TickCount64);
            if (!hdd) return hdd;

            // Custom never silently falls through to another directory. Automatic uses only
            // the app's own private store; portable opt-in uses its original private profile volume.
            string? stagingRoot = mode == StagingMode.Custom ? ReplayArchiveStore.SelectedStagingRoot(selected) : null;
            string? local = mode switch
            {
                StagingMode.Custom when stagingRoot != null => CatalogPaths.LocalPath(selected),
                StagingMode.Automatic => AppProfile.LocalDirectory,
                StagingMode.LegacyOptIn when !AppProfile.UsesDefaultDataRoot => AppProfile.LocalDirectory,
                _ => null
            };
            if (mode == StagingMode.Automatic && local != null && !Directory.Exists(local))
                local = Path.GetDirectoryName(local); // LocalAppData before the app-owned subdirectory exists.
            string? area = stagingRoot ?? (mode == StagingMode.Automatic ? store.Root : null);
            if (local == null || area != null && !OutsideLibraries(area, LibraryRoots()))
            {
                if (selected != null)
                    Log.Structured(DiagnosticCategory.Library, "archive", new { stage = "staging-folder-refused", reason = local == null ? "path" : "library" });
                return hdd;
            }
            if (mode == StagingMode.Automatic &&
                (CatalogPaths.LocalPath(local) == null || new DriveInfo(Path.GetPathRoot(local)!).DriveType != DriveType.Fixed ||
                 LibraryFiles.InspectPath(local, directory: true) != ClipAvailability.Available)) return hdd;
            string? sourceVolume = LibraryFiles.RootVolume(local);
            var stagingMedia = sourceVolume == null ? RecordingDestinationMedia.BackingMedia.Unknown :
                await IdentifyAsync(local).ConfigureAwait(false);
            if (sourceVolume != null && sourceVolume != targetVolume &&
                stagingMedia == RecordingDestinationMedia.BackingMedia.Ssd &&
                sourceVolume == LibraryFiles.RootVolume(local) && targetVolume == LibraryFiles.RootVolume(root) &&
                CurrentProbe(root, selected, mode) && SavedRecordingFolders.Paths.Equals(SelectedFolder(), selected) &&
                SelectMode(selected) == mode)
            {
                var bound = stagingRoot == null ? store : store.For(stagingRoot);
                bound.EnsureDirectories();
                if (sourceVolume != LibraryFiles.RootVolume(bound.MediaDirectory)) return hdd;
                _route = new(root, ReplayArchiveStore.Physical(root), sourceVolume, stagingRoot);
                Log.Structured(DiagnosticCategory.Library, "archive", new { stage = "route-verified",
                    selected = stagingRoot != null, elapsedMs = Environment.TickCount64 - started });
            }
            else if (selected != null)
                Log.Structured(DiagnosticCategory.Library, "archive", new { stage = "staging-folder-refused",
                    reason = sourceVolume == null ? "unavailable" : sourceVolume == targetVolume ? "same-volume" : $"media-{stagingMedia}" });
        }
        catch (OperationCanceledException) when (_shutdown.IsCancellationRequested) { }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Log.Structured(DiagnosticCategory.Library, "archive", new { stage = "probe-failed", code = ex.HResult });
        }
        finally
        {
            // A failed recheck must not leave an earlier admission active.
            if (previous != null && SavedRecordingFolders.Paths.Equals(previous.Root, root))
                Interlocked.CompareExchange(ref _route, null, previous);
        }
        return hdd;
    }

    internal ReplayArchiveStore? Plan(ReplayAdmissionOrder.Boundary boundary, out string? physicalRoot)
    {
        physicalRoot = null;
        string? folder = SelectedFolder();
        var mode = SelectMode(folder);
        if ((!boundary.Combines && boundary.Mode != ReplayOverlapMode.Separate) || _shutdown.IsCancellationRequested ||
            mode == StagingMode.Off) return null;
        try
        {
            if (mode == StagingMode.Automatic && !OutsideLibraries(store.Root, LibraryRoots())) return null;
            var route = _route;
            string? selectedRoot = ReplayArchiveStore.SelectedStagingRoot(folder);
            if (mode == StagingMode.Custom && (selectedRoot == null || !OutsideLibraries(selectedRoot, LibraryRoots())))
                return null;
            // A confirmed SSD is intentionally direct. Don't run WMI for every
            // consecutive save. Explicit settings changes still probe immediately.
            if (_destination is { Hdd: false } destination && SavedRecordingFolders.Paths.Equals(destination.Root, boundary.Root) &&
                Environment.TickCount64 - destination.CheckedAt < 30_000) return null;
            var bound = route?.StagingRoot is { } stagingRoot ? store.For(stagingRoot) : store;
            if (route == null || !SavedRecordingFolders.Paths.Equals(route.Root, boundary.Root) ||
                !SavedRecordingFolders.Paths.Equals(route.StagingRoot, selectedRoot) ||
                route.StagingVolume != LibraryFiles.RootVolume(bound.MediaDirectory))
            {
                bool probePending = CurrentProbe(boundary.Root, folder, mode) && !_probe.IsCompleted;
                _ = WarmUpAsync(boundary.Root);
                Log.Structured(DiagnosticCategory.Library, "archive", new { stage = "direct-route",
                    reason = probePending ? "probe-pending" : "unverified" });
                return null;
            }
            using var pin = LibraryFiles.OpenSafeDirectory(bound.MediaDirectory);
            var pending = new DirectoryInfo(bound.MediaDirectory).EnumerateFiles().Take(ReplayOverlap.MaxClips).ToArray();
            // Account for interrupted files too. Two snapshot slots share this
            // soft budget with the direct path. Never evict a durable original.
            long encodedBytes = BufferBytes();
            long bytes = pending.Sum(file => file.Length);
            long free = FreeBytes(bound.MediaDirectory);
            if (pending.Length < ReplayOverlap.MaxClips && encodedBytes > 0 &&
                encodedBytes <= CapBytes - bytes && free - encodedBytes >= CapBytes)
            {
                // The worker must re-pin this exact volume before touching the
                // destination. No HDD access belongs on the snapshot path.
                physicalRoot = route.PhysicalRoot;
                return bound;
            }
            Log.Structured(DiagnosticCategory.Library, "archive", new { stage = "direct-pressure", pending.Length, bytes, free });
        }
        catch (Exception ex) when (LibraryFiles.IsAccessError(ex) || ex is ArgumentException)
        {
            Log.Structured(DiagnosticCategory.Library, "archive", new { stage = "direct-unavailable", code = ex.HResult });
        }
        return null;
    }

    // Reserve the ordered auto-join slot before making the receipt visible.
    // A transfer may complete out of sequence. Only its final, verified media
    // may replace that slot. The queue never indexes a staging path.
    internal Task<MediaSource?> TrackPlacement(Guid id, Action install)
    {
        lock (_gate)
        {
            if (_shutdown.IsCancellationRequested) throw new OperationCanceledException();
            var pending = new TaskCompletionSource<MediaSource?>(TaskCreationOptions.RunContinuationsAsynchronously);
            _placements.Add(id, pending);
            try { install(); }
            catch { _placements.Remove(id); throw; }
            _again = true;
            return pending.Task;
        }
    }

    // For a clip that only needs its final file reported: shutdown never fails the save for that.
    internal Task<MediaSource?>? FollowPlacement(Guid id, Action install)
    {
        lock (_gate)
        {
            if (!_shutdown.IsCancellationRequested) return TrackPlacement(id, install);
            install();
            return null;
        }
    }

    internal void Wake()
    {
        lock (_gate)
        {
            if (_shutdown.IsCancellationRequested) return;
            _again = true;
            _retryWake?.TrySetResult();
            _worker ??= Task.Run(DrainAsync);
        }
    }

    internal long PendingBytes(string root)
    {
        var jobs = store.Load(out int skipped);
        if (skipped != 0) throw new IOException("Cannot verify pending transfers against the storage limit. Check Jobs.");
        long pending = 0;
        foreach (var job in jobs)
        {
            if (job.Committed || !SavedRecordingFolders.Paths.Equals(job.Root, root)) continue;
            // An unrelated file can occupy the proposed name. Only the verified placement
            // will already be accounted for by the public folder inventory.
            if (!job.Unpublished && job.Destination is string path && job.VerifiedCopy is { } copy &&
                LibraryFiles.InspectPath(path, false) == ClipAvailability.Available)
            {
                using var handle = LibraryFiles.OpenMedia(path);
                if (copy.MatchesPublishedRename(LibraryFiles.ReadStamp(handle))) continue;
            }
            pending = checked(pending + job.Original.Stamp.Bytes);
        }
        return pending;
    }

    // What a "Retry now" control may honestly offer. None: nothing recoverable is waiting. Running: an attempt is
    // in progress. Retryable: waiting out a delay, or retries have stopped.
    internal ArchiveRetryState RetryState
    {
        get
        {
            lock (_gate)
            {
                if (_shutdown.IsCancellationRequested || !_recoverable) return ArchiveRetryState.None;
                return _worker != null && _retryWake == null ? ArchiveRetryState.Running : ArchiveRetryState.Retryable;
            }
        }
    }

    // One attempt now, through the same single worker. Idempotent: it never starts a second worker, never
    // runs while an attempt is already in progress, and does nothing when nothing recoverable is pending.
    internal ArchiveRetryOutcome RetryNow()
    {
        lock (_gate)
        {
            if (_shutdown.IsCancellationRequested || !_recoverable) return ArchiveRetryOutcome.NothingPending;
            if (_worker != null && _retryWake == null) return ArchiveRetryOutcome.AlreadyRunning;
            _manual = true;
            _again = true;
            if (_worker == null) _worker = Task.Run(DrainAsync);
            else _retryWake!.TrySetResult();
            return ArchiveRetryOutcome.Started;
        }
    }

    // Exit must not sit through the full retry schedule for a blocked drive.
    // One more attempt runs, then the durable receipts wait for the next start.
    internal void FinishRetries()
    {
        lock (_gate)
        {
            _finishing = true;
            _retryWake?.TrySetResult();
        }
    }

    internal async Task StopAsync()
    {
        Task worker;
        lock (_gate)
        {
            _shutdown.Cancel();
            worker = _worker ?? Task.CompletedTask;
        }
        try { await worker.ConfigureAwait(false); }
        finally { store.Pending?.Detach(store.Root); }
    }

    internal Task WhenIdle()
    {
        lock (_gate) return _worker ?? Task.CompletedTask;
    }

    private async Task DrainAsync()
    {
        var token = _shutdown.Token;
        bool warned = false, stoppedReported = false;
        int retry = 0;
        bool first = true;
        while (true)
        {
            bool manual;
            lock (_gate)
            {
                if (!_again || token.IsCancellationRequested)
                {
                    // Permanent refusal or exhausted retries leave independent
                    // durable clips. Never hold later sessions behind a dead slot.
                    foreach (var pending in _placements.Values) pending.TrySetResult(null);
                    _placements.Clear();
                    _worker = null;
                    return;
                }
                _again = false;
                manual = _manual;
                _manual = false;
            }
            // A user retry from a stopped state is one attempt, not a new 75 s schedule or a repeat of the old notices.
            if (manual && first) { retry = MaxRetries; warned = stoppedReported = true; }
            first = false;
            bool cleanupPending = false;
            try
            {
                List<ReplayArchiveJob> jobs;
                int skipped, unreadable;
                try { jobs = store.Load(out skipped, out unreadable); }
                catch (Exception ex) when (LibraryFiles.IsAccessError(ex))
                {
                    // A temporarily inaccessible jobs directory is not an empty queue.
                    Log.Structured(DiagnosticCategory.Library, "archive", new { stage = "queue-unavailable", code = ex.HResult });
                    jobs = [];
                    skipped = 1;
                    unreadable = _unreadableSeen;
                }
                List<Guid?> failures = [];
                store.Pending?.Recover(store, jobs);
                if (skipped != 0) failures.Add(null);
                else if (_queueWasUnavailable) report(null, [null]);
                _queueWasUnavailable = skipped != 0;
                // A corrupt receipt never recovers by retrying: say so once (again only if more appear), keep it, and do
                // not turn every later save into a "pending, retrying" cycle.
                if (unreadable > _unreadableSeen) report(UnreadableReceiptNotice, [null]);
                _unreadableSeen = unreadable;
                if (_restore && skipped == 0 && cleanupCompleted != null)
                {
                    _restore = false;
                    try
                    {
                        await PersonalLibrary.Current.ReplayOverlaps.ResumeAsync(ReplayAutoConsolidation.Current,
                            AppSettings.Current, jobs, id => TrackPlacement(id, () => { }), cleanupCompleted, token)
                            .ConfigureAwait(false);
                    }
                    catch (Exception ex) when (ex is not OperationCanceledException and not OutOfMemoryException)
                    { Log.Failure(DiagnosticCategory.Library, "Automatic replay recovery deferred", ex); }
                }
                foreach (var job in jobs.OrderBy(j => j.Original.Stamp.Created))
                {
                    token.ThrowIfCancellationRequested();
                    if (store.Pending?.WaitingForReaders(job.Id) == true) continue;
                    var clock = Stopwatch.StartNew();
                    try
                    {
                        await ReplayDiskAdmission.Current.WaitForBackgroundAsync(Path.GetDirectoryName(job.Original.Path)!,
                            "replay archive", token, deferUntilIdle: true).ConfigureAwait(false);
                        await ReplayDiskAdmission.Current.WaitForBackgroundAsync(job.Directory,
                            "replay archive", token, deferUntilIdle: true).ConfigureAwait(false);
                        double admissionMs = clock.Elapsed.TotalMilliseconds;
                        bool deferred = false;
                        var (result, retained) = store.ArchiveWithCleanup(job, token, deferRetirement:
                            (committed, final) => deferred = store.Pending?.DeferRetirement(committed, final, Wake) == true);
                        lock (_gate)
                            if (_placements.Remove(job.Id, out var pending)) pending.TrySetResult(result.PublishedMedia);
                        if (deferred) continue; // Last lease release schedules cleanup. No sleep or retry budget consumed.
                        cleanupPending |= retained;
                        Log.Structured(DiagnosticCategory.Library, "archive", new { stage = "archived",
                            job.Id, job.Original.Stamp.Bytes, admissionMs, elapsedMs = clock.Elapsed.TotalMilliseconds });
                        if (!job.CleanupOnly)
                        {
                            archived(result with { ArchiveJobId = job.Id, ArchiveCleanupPending = retained });
                            // A viewer can release before the archive journal is removed.
                            // Wake any automatic join that already saw the verified copy but
                            // deferred while that journal still protected the source.
                            if (job.Committed && !retained && ReferenceEquals(store.Pending, PendingReplays.Current))
                                ReplayAutoConsolidation.Current.NotifyViewerReleased();
                        }
                        else if (!retained)
                        {
                            report(null, [job.Id]);
                            cleanupCompleted?.Invoke(result with { ArchiveJobId = job.Id });
                        }
                        if (retained && (!job.CleanupOnly || manual)) report(CleanupNotice, [job.Id]);
                    }
                    catch (Exception ex) when (ex is not OperationCanceledException and not OutOfMemoryException)
                    {
                        failures.Add(job.Id);
                        Log.Structured(DiagnosticCategory.Library, "archive", new { stage = "retained", job.Id,
                            code = ex.HResult, elapsedMs = clock.Elapsed.TotalMilliseconds });
                    }
                }
                lock (_gate) _recoverable = failures.Count != 0 || cleanupPending;
                if (failures.Count != 0)
                {
                    if (manual) report(RetryUnfinishedNotice, failures);
                    if (!warned) report(TransferPendingNotice, failures);
                    warned = true;
                    if (retry >= MaxRetries && !stoppedReported)
                    {
                        stoppedReported = true;
                        report(RetriesStoppedNotice, failures);
                    }
                    // Retry the batch, never sleep between healthy jobs or hold a lock during delay.
                    if (retry < MaxRetries)
                    {
                        Task wake;
                        lock (_gate)
                        {
                            if (_again || (_finishing && retry > 0)) continue;
                            _retryWake = new(TaskCreationOptions.RunContinuationsAsynchronously);
                            wake = _retryWake.Task;
                        }
                        try { await wake.WaitAsync(RetryDelay(RetryUnit, retry++), token).ConfigureAwait(false); }
                        catch (TimeoutException) { }
                        finally { lock (_gate) { _retryWake = null; _again = true; } }
                    }
                }
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                if (!token.IsCancellationRequested)
                    Log.Essential(DiagnosticCategory.Library, "Pending replay archive could not be read", ex);
            }
        }
    }
}
