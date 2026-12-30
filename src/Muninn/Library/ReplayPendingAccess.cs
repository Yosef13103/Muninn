using Muninn.Gallery;
using Muninn.Media;
using Muninn.Recording;

namespace Muninn.Library;

// Private session capability. The SSD path is never a gallery index row.
internal sealed record PendingReplay(Guid Id, MediaSource Source, ClipDetails Details, string Stem,
    string Root, string Directory, ReplaySaveReceipt Receipt);

internal sealed class PendingReplayLease(PendingReplay item, Task<MediaSource?> placement,
    IDisposable handle, Action release) : IDisposable
{
    private IDisposable? _handle = handle;
    private int _references = 1;
    private int _closed;

    private sealed class Admission(PendingReplayLease lease) : IDisposable
    {
        private PendingReplayLease? _owner = lease;
        public void Dispose() => Interlocked.Exchange(ref _owner, null)?.ReleaseReference();
    }

    internal IDisposable Retain()
    {
        int count;
        do
        {
            count = Volatile.Read(ref _references);
            ObjectDisposedException.ThrowIf(count == 0 || Volatile.Read(ref _closed) != 0, this);
        } while (Interlocked.CompareExchange(ref _references, count + 1, count) != count);
        return new Admission(this);
    }

    internal bool IsActive => Volatile.Read(ref _handle) != null;
    internal PendingReplay Item => item;
    internal Task<MediaSource?> Placement => placement;
    internal PendingReplayOutput? Output { get; init; }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _closed, 1) == 0) ReleaseReference();
    }

    private void ReleaseReference()
    {
        if (Interlocked.Decrement(ref _references) != 0) return;
        var held = Interlocked.Exchange(ref _handle, null)!;
        try { held.Dispose(); }
        finally { release(); }
    }
}

// Issued only after the archive journal and SSD file have both been verified.
// Each admitted job is an independent reader, even if the editor closes.
internal sealed class PendingReplayOutput(PendingReplays registry, ReplayArchiveStore store, ReplayArchiveJob job)
{
    internal MediaSource Source => job.Original;
    internal bool Available => registry.Contains(job) && store.CanViewPending(job);
    internal bool CanRetry => registry.Contains(job, retry: true) && store.CanViewPending(job);
    internal string Directory => job.Directory;
    internal string Name => job.Stem;
    internal bool Allows(MediaSource source) => source == job.Original && store.CanViewPending(job);
    internal void CheckDestination(string path)
    {
        var staging = Path.GetDirectoryName(Path.GetDirectoryName(job.Original.Path)!)!;
        if (LibraryFiles.Within(path, store.Root) || LibraryFiles.Within(path, staging))
            throw new ExportException("Choose an output folder outside replay staging.");
    }

    internal IDisposable Acquire()
    {
        var reader = registry.TryAcquire(job.Id);
        if (reader != null && reader.Item.Source == job.Original && reader.Item.Directory == job.Directory)
            return reader;
        reader?.Dispose();
        throw new ExportException("The transfer source is no longer available.");
    }

    internal IDisposable PinDirectory()
    {
        if (!store.CanViewPending(job)) throw new ExportException("The clip folder changed.");
        using var root = LibraryFiles.OpenSafeDirectory(job.Root);
        return ReplayArchiveStore.OpenDestination(job, LibraryFiles.StablePath(root));
    }
}

internal sealed class PendingPlacement(Guid id, Guid sessionId)
{
    internal Guid Id => id;
    internal Guid SessionId => sessionId;
    internal MediaSource? Destination;
    internal volatile bool Migrated;
}

internal sealed class PendingReplays
{
    private sealed class Entry(ReplayArchiveStore store, ReplayArchiveJob job)
    {
        internal readonly ReplayArchiveStore Store = store;
        internal readonly ReplayArchiveJob Job = job;
        internal readonly PendingReplay Item = new(job.Id, job.Original, job.Details, job.Stem, job.Root,
            job.Directory, job.Receipt with { ArchivePending = true, ArchiveJobId = job.Id });
        internal readonly TaskCompletionSource<MediaSource?> Placement = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal int Readers;
        internal readonly PendingPlacement Handoff = new(job.Id, job.Receipt.SessionId);
        internal TaskCompletionSource? Migration;
        internal Action? Resume;
        internal IDisposable? DestinationRead;
        internal IDisposable? DestinationReservation;

        internal void ReleaseDestination()
        {
            DestinationRead?.Dispose();
            DestinationReservation?.Dispose();
        }
    }

    private readonly object _gate = new();
    private readonly Dictionary<Guid, Entry> _entries = [];
    private readonly Dictionary<Guid, MediaSource> _placements = [];
    internal static PendingReplays Current { get; } = new();
    internal event Action? Changed;

    internal PendingReplay[] Snapshot()
    {
        Entry[] entries;
        lock (_gate) entries = [.. _entries.Values];
        return entries.Where(e => e.Store.CanViewPending(e.Job)).Select(e => e.Item)
            .OrderByDescending(item => item.Source.Stamp.Created).ToArray();
    }

    // Keep installation and registration ordered against an already-running
    // archive pass. The recorder's publication lock must never call into UI.
    internal void Install(ReplayArchiveStore store, ReplayArchiveJob job, Action install)
    {
        var entry = new Entry(store, job);
        lock (_gate)
        {
            _entries.Add(job.Id, entry);
            try { install(); }
            catch { _entries.Remove(job.Id); throw; }
        }
        Notify();
    }

    internal void Recover(ReplayArchiveStore store, IEnumerable<ReplayArchiveJob> jobs)
    {
        bool changed = false;
        foreach (var job in jobs)
        {
            if (job.Committed) continue;
            lock (_gate) if (_entries.ContainsKey(job.Id)) continue;
            using var verified = store.OpenPending(job);
            if (verified != null)
                lock (_gate) changed |= _entries.TryAdd(job.Id, new(store, job));
        }
        if (changed) Notify();
    }

    // Reserve before verification, so retirement cannot race the handle open.
    internal PendingReplayLease? TryAcquire(Guid id) => TryAcquire(id, out _);

    internal async Task<PendingReplayLease?> AcquireForOpenAsync(Guid id, CancellationToken token)
    {
        while (true)
        {
            token.ThrowIfCancellationRequested();
            var lease = TryAcquire(id, out var migration);
            if (migration == null) return lease;
            await migration.WaitAsync(token).ConfigureAwait(false);
        }
    }

    private PendingReplayLease? TryAcquire(Guid id, out Task? migration)
    {
        migration = null;
        Entry entry;
        lock (_gate)
        {
            if (!_entries.TryGetValue(id, out entry!)) return null;
            migration = entry.Migration?.Task;
            if (migration != null) return null;
            entry.Readers++;
        }
        IDisposable? handle = null;
        try
        {
            handle = entry.Store.OpenPending(entry.Job);
            return handle == null ? null : new(entry.Item, entry.Placement.Task, handle, () => Release(entry))
            {
                Output = new(this, entry.Store, entry.Job)
            };
        }
        finally { if (handle == null) Release(entry); }
    }

    private void Release(Entry entry)
    {
        Action? resume;
        lock (_gate)
        {
            if (--entry.Readers != 0 || entry.Resume == null) return;
            resume = entry.Resume;
        }
        // Keep both the mapping and the HDD pin through background admission
        // and revalidation. The user can reopen during a long disk wait.
        resume();
    }

    internal bool Contains(ReplayArchiveJob job, bool retry = false)
    {
        lock (_gate) return _entries.TryGetValue(job.Id, out var entry) && entry.Job.SamePendingSource(job) && entry.Migration == null
            && (!retry || entry.Resume == null || entry.Readers > 0);
    }

    internal void Detach(string root)
    {
        Entry[] removed;
        lock (_gate)
        {
            removed = _entries.Values.Where(e => SavedRecordingFolders.Paths.Equals(e.Store.Root, root)).ToArray();
            foreach (var entry in removed)
            {
                entry.Resume = null;
                entry.Migration?.TrySetResult();
                _entries.Remove(entry.Job.Id);
                _placements.Remove(entry.Job.Id);
            }
        }
        foreach (var entry in removed) entry.ReleaseDestination();
        if (removed.Length != 0) Notify();
    }

    internal PendingReplayOutput? OutputFor(ReplaySaveReceipt receipt)
    {
        if (!receipt.ArchivePending || receipt.ArchiveJobId is not Guid id) return null;
        lock (_gate)
            return _entries.TryGetValue(id, out var entry) && entry.Job.Receipt.SessionId == receipt.SessionId &&
                entry.Job.Original.Path == receipt.Path ? new(this, entry.Store, entry.Job) : null;
    }

    // Keep routing the exact HDD identity to the staged draft from rename until
    // migration, including the interval between last release and worker wake.
    internal void TrackPlacement(Guid id, MediaSource destination)
    {
        lock (_gate) _placements[id] = destination;
    }

    internal IDisposable ReserveRetirement(ReplayArchiveJob job, MediaSource destination)
    {
        lock (_gate)
        {
            if (_entries.TryGetValue(job.Id, out var entry) &&
                (entry.Readers != 0 || entry.Migration != null || !entry.Job.SamePendingSource(job)))
                throw new IOException("The staged replay is busy or changed.");
            var reservation = MediaOwnership.Current.TryReserveRetirement(job.Original, destination,
                entry?.DestinationReservation) ?? throw new IOException("A replay reader or edit is still using the transfer.");
            if (entry != null) entry.Migration = new(TaskCreationOptions.RunContinuationsAsynchronously);
            return reservation;
        }
    }

    internal void EndMigration(Guid id, bool settled)
    {
        Entry? entry;
        lock (_gate)
        {
            if (settled) _placements.Remove(id);
            if (!_entries.TryGetValue(id, out entry)) return;
            entry.Handoff.Migrated = settled;
            entry.Migration?.TrySetResult();
            entry.Migration = null;
            if (!settled) return;
            _entries.Remove(id);
        }
        entry.ReleaseDestination();
        Notify();
    }

    // Capture only the clicked entry before dispatching an asynchronous open.
    // The registry retains no history once migration completes.
    internal PendingPlacement? PlacementForOpen(Guid id)
    {
        lock (_gate) return _entries.GetValueOrDefault(id)?.Handoff;
    }

    internal PendingPlacement? FindPlacement(MediaSource source)
    {
        lock (_gate)
            foreach (var (id, target) in _placements)
                if (_entries.TryGetValue(id, out var entry) && target.Path.Equals(source.Path, StringComparison.OrdinalIgnoreCase) &&
                    target.Stamp.MatchesPublishedRename(source.Stamp)) return entry.Handoff;
        return null;
    }

    internal bool WaitingForReaders(Guid id)
    {
        lock (_gate) return _entries.TryGetValue(id, out var entry) && entry.Resume != null && entry.Readers > 0;
    }

    // Called only after final content and admission are verified. A reader keeps
    // the durable journal (and therefore the remux/automatic-join guard) alive.
    internal bool DeferRetirement(ReplayArchiveJob job, MediaSource published, Action resume)
    {
        lock (_gate)
        {
            if (!_entries.TryGetValue(job.Id, out var entry)) return false;
            if (!entry.Job.SamePendingSource(job))
                throw new IOException("The pending replay identity changed.");
            if (entry.Resume != null) return entry.Readers != 0;
        }

        // Even with no SSD viewers, another job may block draft migration.
        // Pin outside the registry lock, then recheck the current reader count.
        IDisposable? pin = published.OpenVerified();
        IDisposable? reservation = null;
        try
        {
            reservation = MediaOwnership.Current.TryAcquire([published], [])
                ?? throw new IOException("The archive destination is in use.");
            lock (_gate)
            {
                if (!_entries.TryGetValue(job.Id, out var entry) || !entry.Job.SamePendingSource(job))
                    throw new IOException("The pending replay identity changed.");
                if (entry.Resume != null) return entry.Readers != 0;
                entry.Handoff.Destination = published;
                entry.Placement.TrySetResult(published);
                entry.DestinationRead = pin;
                entry.DestinationReservation = reservation;
                pin = reservation = null;
                entry.Resume = resume;
                return entry.Readers != 0;
            }
        }
        finally
        {
            pin?.Dispose();
            reservation?.Dispose();
        }
    }

    private void Notify()
    {
        if (Changed == null) return;
        ThreadPool.QueueUserWorkItem(_ =>
        {
            try { Changed?.Invoke(); }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            { Log.Failure(DiagnosticCategory.Library, "Pending replay refresh failed", ex); }
        });
    }
}
