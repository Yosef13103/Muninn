using System.Text.Json;
using Microsoft.Data.Sqlite;
using QuickClip.Gallery;
using QuickClip.Media;
using QuickClip.NativeUi;
using QuickClip.Recording;
using static QuickClip.Library.LibraryDatabase;

namespace QuickClip.Library;

internal sealed partial class LibraryIndex
{
    internal sealed record RemuxCandidate(Guid ClipId, long Revision, MediaRemux.Candidate Media, string SourceSha256)
    {
        internal RemuxProofAdmission? Proof { get; init; }
    }
    internal sealed record RemuxProofAdmission(ReplaySegmentCatalog.PacketSource Packets, long LastFrameUs);
    internal sealed record RemuxPlan(RemuxCandidate[] Eligible, MediaRemux.Rejected[] Rejected);
    internal sealed record RemuxResult(Guid ClipId, string Source, string? Output, string? Error)
    {
        internal bool RecoveryPending { get; init; }
    }
    internal bool RemuxRecoveryPending => new ReplayStorageJournal(_database).Pending;

    internal async Task<RemuxPlan> PlanRemuxAsync(ReplaySegmentCatalog catalog, Func<AppSettings> settings,
        IReadOnlyCollection<Guid>? selection, CancellationToken token, MediaSource? exactSource = null, bool countOnly = false)
    {
        var rows = (await ReadGalleryAsync(null, exactSource?.Path, token).ConfigureAwait(false))
            .Where(r => !r.Details.IsHidden && r.Details.IndexId.HasValue &&
                (selection == null || selection.Contains(r.Details.IndexId.Value)) &&
                Path.GetExtension(r.Path).Equals(".mkv", StringComparison.OrdinalIgnoreCase)).ToArray();
        var eligible = new List<RemuxCandidate>();
        var rejected = new List<MediaRemux.Rejected>();
        foreach (var row in rows)
        {
            token.ThrowIfCancellationRequested();
            try
            {
                var source = new MediaSource(row.Path, new(row.Stamp.Created.Ticks, row.Stamp.Modified.Ticks,
                    row.Stamp.Length, row.Identity));
                if (exactSource != null && source != exactSource)
                    throw new LibraryConflictException("The published recording changed.");
                var proof = await Task.Run(() => ReadRemuxProofAdmission(catalog, source, token), token).ConfigureAwait(false);
                await Run(token, _ =>
                {
                    using var db = _database.Open();
                    using var tx = db.BeginTransaction(deferred: true);
                    return RequireRemuxRow(db, tx, row.Details.IndexId!.Value, row.Details.IndexRevision,
                        source, catalog, settings(), proof);
                }).ConfigureAwait(false);
                var plan = await MediaRemux.PlanAsync([source.Path], token).ConfigureAwait(false);
                rejected.AddRange(plan.Rejected);
                if (plan.Eligible.SingleOrDefault() is not { } media) continue;
                if (media.Source != source) throw new LibraryConflictException("The indexed source changed.");
                using var handle = source.OpenVerified();
                if (!LibraryFiles.HasSingleLink(handle)) throw new LibraryConflictException("The source has another hard link.");
                // A count is a preliminary eligibility estimate, not a replacement authorization.
                // The actual action always captures hashes and verifies its own fresh plan.
                string hash = countOnly ? "" : await Task.Run(() => LibraryFiles.HashMedia(handle, token), token).ConfigureAwait(false);
                eligible.Add(new(row.Details.IndexId!.Value, row.Details.IndexRevision, media, hash) { Proof = proof });
            }
            catch (Exception ex) when (RemuxFailure(ex))
            {
                rejected.Add(new(row.Path, ex.Message));
            }
        }
        return new(eligible.ToArray(), rejected.ToArray());
    }

    internal async IAsyncEnumerable<RemuxResult> RemuxBatchAsync(RemuxPlan plan, ReplaySegmentCatalog catalog,
        Func<AppSettings> settings, MediaJobs jobs, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken token)
    {
        foreach (var item in plan.Eligible)
        {
            token.ThrowIfCancellationRequested();
            RemuxResult result;
            try
            {
                await Run(token, _ =>
                {
                    using var db = _database.Open();
                    using var tx = db.BeginTransaction(deferred: true);
                    return RequireRemuxRow(db, tx, item.ClipId, item.Revision, item.Media.Source, catalog, settings(), item.Proof);
                }).ConfigureAwait(false);
                var completed=await MediaRemux.ReplaceOneAsync(item.Media,item.SourceSha256,jobs,
                    (stage,ct)=>CommitRemuxAsync(item,stage,catalog,settings,ct),token).ConfigureAwait(false);
                result=new(item.ClipId,item.Media.Source.Path,
                    completed.State==MediaJobState.Completed?completed.Output:null,
                    completed.State==MediaJobState.Completed?completed.Message:completed.Message??"Remux did not complete.");
            }
            catch (Exception ex) when (RemuxFailure(ex))
            {
                result = new(item.ClipId, item.Media.Source.Path, null, ex.Message);
            }
            result = result with { RecoveryPending = RemuxRecoveryPending };
            yield return result;
            if (result.RecoveryPending) yield break;
        }
    }

    internal async Task<RemuxResult?> RemuxFreshRecordingAsync(MediaSource media, ClipDetails details,
        ReplaySegmentCatalog catalog, Func<AppSettings> settings, MediaJobs jobs, CancellationToken token)
    {
        var current = settings();
        if (!current.EnableLibraryIndex || !SavedRecordingFolders.ContainsMedia(current, media.Path) ||
            !LibraryFiles.Within(media.Path, current.ClipsFolder) ||
            !NativePreviewGate.PermitsPath(media.Path, false)) return null;
        var root = await RegisterRootAsync(current.ClipsFolder, exclusions: current.LibraryExclusions,
            cancellationToken: token).ConfigureAwait(false);
        if (!await IndexFreshRecordingForRemuxAsync(root, media, details, token).ConfigureAwait(false)) return null;
        var plan = await PlanRemuxAsync(catalog, settings, null, token, media).ConfigureAwait(false);
        if (plan.Eligible.Length == 0)
            return plan.Rejected.Length == 0 ? null : new(Guid.Empty, media.Path, null, plan.Rejected[0].Reason);
        await foreach (var result in RemuxBatchAsync(plan, catalog, settings, jobs, token).ConfigureAwait(false))
            return result;
        return null;
    }

    private static RemuxProofAdmission? ReadRemuxProofAdmission(ReplaySegmentCatalog catalog, MediaSource source, CancellationToken token)
    {
        if (!catalog.HasRemuxDependency(source)) return null;
        var entries = catalog.ReadStandardUnionSources([source.Path], token);
        if (!entries.TryGetValue(source.Path, out var entry) || entry.Packets.Source.Media != source ||
            !catalog.IsPrivateProof(entry.Packets.Proof.Path) || catalog.HasOtherRemuxSelections(entry.Packets.Source.Id))
            throw new LibraryConflictException("The registered replay proof is missing, changed, or not privately retained.");
        return new(entry.Packets, entry.LastFrameUs);
    }

    private static bool RemuxFailure(Exception ex) =>
        ex is ExportException or LibraryConflictException or SqliteException or InvalidDataException ||
        LibraryFiles.IsAccessError(ex);

    private static LibraryRoot RequireRemuxRow(SqliteConnection db, SqliteTransaction tx, Guid id, long revision,
        MediaSource source, ReplaySegmentCatalog catalog, AppSettings settings, RemuxProofAdmission? proof = null)
    {
        string destination = Path.ChangeExtension(source.Path, ".mp4");
        if (!settings.EnableLibraryIndex || source.Stamp.Identity == null || !Path.GetExtension(source.Path).Equals(".mkv", StringComparison.OrdinalIgnoreCase) ||
            !LibraryFiles.EligibleFile(source.Path) || !SavedRecordingFolders.ContainsMedia(settings, source.Path) ||
            !SavedRecordingFolders.ContainsMedia(settings, destination) ||
            !NativePreviewGate.PermitsPath(source.Path, false) || !NativePreviewGate.PermitsPath(destination, false, true))
            throw new LibraryConflictException("The clip is no longer in an authorized recording folder.");
        SharedReplaySourceProtection.RequireStableDestructivePath(source.Path);
        SharedReplaySourceProtection.RequireStableDestructivePath(destination);
        if (LibraryFiles.InspectPath(destination, false) != ClipAvailability.Missing)
            throw new LibraryConflictException("The sibling MP4 already exists or is unavailable.");
        var stamp = source.Stamp;
        string? root = Scalar(db, tx, """
            SELECT c.root_id FROM clips c JOIN roots r ON r.id=c.root_id
            WHERE c.id=$id AND c.revision=$revision AND c.path_key=$path AND c.file_id=$identity
                AND c.created_ticks=$created AND c.modified_ticks=$modified AND c.bytes=$bytes
                AND c.hidden=0 AND c.availability=0 AND r.availability=0
                AND NOT EXISTS(SELECT 1 FROM replay_unions u WHERE u.clip_id=c.id)
                AND NOT EXISTS(SELECT 1 FROM replay_union_members m WHERE m.clip_id=c.id)
                AND NOT EXISTS(SELECT 1 FROM replay_retained_media m WHERE m.clip_id=c.id)
                AND NOT EXISTS(SELECT 1 FROM clips other WHERE other.root_id=c.root_id AND other.path_key=$dest);
            """, ("$id", Id(id)), ("$revision", revision), ("$path", LibraryFiles.PathKey(source.Path)),
            ("$identity", stamp.Identity), ("$created", stamp.Created), ("$modified", stamp.Modified),
            ("$bytes", stamp.Bytes), ("$dest", LibraryFiles.PathKey(destination))) as string;
        if (root == null) throw new LibraryConflictException("The clip changed, has replay dependencies, or its MP4 name is reserved.");
        if (ReadRemuxProofAdmission(catalog, source, default) != proof ||
            LibraryFiles.InspectPath(SharedReplayStore.ProofPath(source.Path), false) != ClipAvailability.Missing)
            throw new LibraryConflictException("Replay proof changed or is not privately retained. Replan the remux.");
        var registered = ReadRoots(db, tx).Single(r => Id(r.Id) == root);
        if (!LibraryFiles.Within(source.Path, registered.Directory) ||
            LibraryFiles.IsExcluded(registered.Directory, source.Path, registered.ExcludedDirectories) ||
            LibraryFiles.IsExcluded(registered.Directory, destination, registered.ExcludedDirectories))
            throw new LibraryConflictException("The recording folder is excluded.");
        return registered;
    }
}
