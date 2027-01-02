using System.Text.Json;
using Microsoft.Data.Sqlite;
using Muninn.Gallery;
using Muninn.Media;
using Muninn.NativeUi;
using Muninn.Recording;
using static Muninn.Library.LibraryDatabase;

namespace Muninn.Library;

internal sealed partial class LibraryIndex
{
    internal sealed record RemuxCandidate(Guid ClipId, long Revision, MediaRemux.Candidate Media, string SourceSha256)
    {
        internal RemuxProofAdmission? Proof { get; init; }
        internal FileStamp? CanonicalCollision { get; init; }
    }
    internal sealed record RemuxProofAdmission(ReplaySegmentCatalog.PacketSource Packets, long LastFrameUs);
    internal sealed record RemuxPlan(RemuxCandidate[] Eligible, MediaRemux.Rejected[] Rejected);
    internal enum RemuxStatus { Completed, Failed, Blocked, Cancelled, NotStarted, Rejected, OutputUnavailable }
    internal sealed record RemuxResult(Guid ClipId, string Source, string? Output, string? Error)
    {
        internal RemuxStatus Status { get; init; } = RemuxStatus.Failed;
        internal (MediaSource Original, MediaSource Output)? VerifiedReplacement { get; init; }
        internal string? Warning { get; init; }
        internal string Destination { get; init; } = Path.ChangeExtension(Source, ".mp4");
        internal bool RecoveryPending { get; init; }
        internal bool Deferred { get; init; }
        // A durable replacement can complete even when its output cannot be
        // verified afterwards. Refresh the index without advertising success.
        internal bool IndexChanged => Status is RemuxStatus.Completed or RemuxStatus.OutputUnavailable || RecoveryPending;
    }

    internal static RemuxResult RemuxJobResult(RemuxCandidate item, MediaJobView job)
    {
        bool completed = job.State == MediaJobState.Completed;
        bool verified = completed && job.VerifiedOutput is { Stamp.Identity: not null } output &&
            SavedRecordingFolders.Paths.Equals(output.Path, item.Media.Destination) &&
            SavedRecordingFolders.Paths.Equals(job.Output, output.Path);
        return new(item.ClipId, item.Media.Source.Path, verified ? job.VerifiedOutput!.Path : null,
            verified ? null : job.Message ?? (completed ? "The committed MP4 is unavailable for verification. Refresh Gallery and check storage recovery before another conversion." :
                job.State == MediaJobState.Cancelled ? "Conversion cancelled." : "Remux did not complete."))
        {
            Destination = item.Media.Destination,
            VerifiedReplacement = verified ? (item.Media.Source, job.VerifiedOutput!) : null,
            Warning = verified ? job.Message : null,
            Deferred = job.Deferred,
            Status = verified ? RemuxStatus.Completed : completed ? RemuxStatus.OutputUnavailable :
                job.State == MediaJobState.Cancelled ? RemuxStatus.Cancelled : RemuxStatus.Failed
        };
    }
    internal bool RemuxRecoveryPending => NewReplayJournal().Pending;

    // The toolbar is an inventory hint. Only an explicit conversion needs to open
    // media, prove ownership, resolve destinations, probe tracks and hash bytes.
    internal Task<int> CountRemuxCandidatesAsync(Func<AppSettings> settings, Guid[]? selection, CancellationToken token) =>
        Run(token, cancellation =>
        {
            var scope = GalleryReadScope.ForSettings(settings(), settings);
            using var db = _database.Open();
            using var command = Command(db, null, """
                SELECT r.path,c.path FROM clips c JOIN roots r ON r.id=c.root_id
                WHERE r.availability=0 AND c.availability=0 AND c.hidden=0 AND c.path LIKE '%.mkv'
                  AND r.path_key IN (SELECT value FROM json_each($scope))
                  AND ($ids IS NULL OR c.id IN (SELECT value FROM json_each($ids)))
                  AND NOT EXISTS(SELECT 1 FROM replay_retained_media k WHERE k.clip_id=c.id)
                  AND NOT EXISTS(SELECT 1 FROM replay_union_members m JOIN replay_unions u ON u.clip_id=m.union_id
                      WHERE u.active=1 AND m.clip_id=c.id AND m.file_id=c.file_id AND m.created_ticks=c.created_ticks
                        AND m.modified_ticks=c.modified_ticks AND m.bytes=c.bytes);
                """, ("$scope", JsonSerializer.Serialize(scope.RootKeys)),
                ("$ids", selection == null ? null : JsonSerializer.Serialize(selection.Select(Id))));
            int count = 0;
            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                cancellation.ThrowIfCancellationRequested();
                if (scope.AllowsPublic(reader.GetString(0), reader.GetString(1))) count++;
            }
            scope.RequireCurrent();
            return count;
        });

    internal async Task<RemuxPlan> PlanRemuxAsync(ReplaySegmentCatalog catalog, Func<AppSettings> settings,
        IReadOnlyCollection<Guid>? selection, CancellationToken token, MediaSource? exactSource = null, bool countOnly = false, bool deferUntilIdle = false)
    {
        var scope = GalleryReadScope.ForSettings(settings(), settings);
        var rows = (await ReadGalleryAsync(null, exactSource?.Path, token, readScope: scope).ConfigureAwait(false))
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
                // A retained root can have been removed since the index was
                // populated. Do not open its packet proof or media just to
                // calculate an eligibility badge or a batch's skipped list.
                if (!SavedRecordingFolders.ContainsMedia(settings(), source.Path))
                    continue;
                await ReplayDiskAdmission.Current.WaitForBackgroundAsync(Path.GetDirectoryName(source.Path)!,
                    countOnly ? "remux eligibility count" : "remux planning", token,
                    deferUntilIdle: countOnly || deferUntilIdle).ConfigureAwait(false);
                if (!SavedRecordingFolders.ContainsMedia(settings(), source.Path))
                    continue;
                var proof = await Task.Run(() => ReadRemuxProofAdmission(catalog, source, token), token).ConfigureAwait(false);
                var target = await Run(token, _ =>
                {
                    using var db = _database.Open();
                    using var tx = db.BeginTransaction(deferred: true);
                    scope.RequireCurrent();
                    var root = RequireRemuxRow(db, tx, row.Details.IndexId!.Value, row.Details.IndexRevision,
                        source, catalog, scope, proof);
                    return SelectRemuxDestination(db, tx, root, source, scope);
                }).ConfigureAwait(false);
                var plan = await MediaRemux.PlanAsync([source.Path], token, target.Path).ConfigureAwait(false);
                rejected.AddRange(plan.Rejected);
                if (plan.Eligible.SingleOrDefault() is not { } media) continue;
                if (media.Source != source) throw new LibraryConflictException("The indexed source changed.");
                using var handle = source.OpenVerified(sequential: !countOnly);
                if (!LibraryFiles.HasSingleLink(handle)) throw new LibraryConflictException("The source has another hard link.");
                // A count is a preliminary eligibility estimate, not a replacement authorization.
                // The actual action always captures hashes and verifies its own fresh plan.
                string hash = countOnly ? "" : await Task.Run(() => LibraryFiles.HashMedia(handle, token), token).ConfigureAwait(false);
                eligible.Add(new(row.Details.IndexId!.Value, row.Details.IndexRevision, media, hash)
                    { Proof = proof, CanonicalCollision = target.Collision });
            }
            catch (Exception ex) when (RemuxFailure(ex))
            {
                rejected.Add(new(row.Path, ex.Message));
            }
        }
        return new(eligible.ToArray(), rejected.ToArray());
    }

    private Task<LibraryRoot> ReadRemuxRootAsync(RemuxCandidate item, ReplaySegmentCatalog catalog,
        Func<AppSettings> settings, CancellationToken token) => Run(token, _ =>
    {
        using var db = _database.Open();
        using var tx = db.BeginTransaction(deferred: true);
        return RequireRemuxPlan(db, tx, item, catalog, GalleryReadScope.ForSettings(settings(), settings));
    });

    private RemuxTransfer StartRemuxTransfer(LibraryRoot root, string stage, long bytes, bool background,
        CancellationToken token) => RemuxTransfer.Start(stage, bytes,
        ReplayStorageJournal.PrepareManagedDirectory(root.Directory), NewReplayJournal().PathName, background, token);

    internal async IAsyncEnumerable<RemuxResult> RemuxBatchAsync(RemuxPlan plan, ReplaySegmentCatalog catalog,
        Func<AppSettings> settings, MediaJobs jobs, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken token, Action? beginAutomaticCommit = null,
        Func<CancellationToken, Task>? awaitSaves = null, Action? clipStillOpen = null)
    {
        string? stopped = null;
        foreach (var item in plan.Eligible)
        {
            if (stopped != null || token.IsCancellationRequested)
            {
                yield return new(item.ClipId, item.Media.Source.Path, null, stopped ?? "Batch cancelled before this conversion started.")
                { Destination = item.Media.Destination, Status = RemuxStatus.NotStarted };
                continue;
            }
            RemuxResult result;
            bool jobStarted = false;
            try
            {
                if (RemuxRecoveryPending)
                    throw new LibraryConflictException("Storage recovery is pending; resolve it before remuxing.");
                var root = await ReadRemuxRootAsync(item, catalog, settings, token).ConfigureAwait(false);
                jobStarted = true;
                var completed=await MediaRemux.ReplaceOneAsync(item.Media,item.SourceSha256,jobs,
                    (stage,job,ct)=>CommitRemuxAsync(item,stage,catalog,settings,ct,publication:job,
                        beginAutomaticCommit:beginAutomaticCommit,awaitSaves:awaitSaves),token,
                    automatic:beginAutomaticCommit != null, dismissFailure:catalog.DismissAutomaticRemux,
                    clipStillOpen:clipStillOpen,
                    transfer:(stage,bytes,ct)=>StartRemuxTransfer(root,stage,bytes,beginAutomaticCommit != null,ct))
                    .ConfigureAwait(false);
                result = RemuxJobResult(item, completed);
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                result = new(item.ClipId, item.Media.Source.Path, null,
                    jobStarted ? "Conversion cancelled." : "Batch cancelled before this conversion started.")
                { Destination = item.Media.Destination, Status = jobStarted ? RemuxStatus.Cancelled : RemuxStatus.NotStarted };
            }
            catch (Exception ex) when (RemuxFailure(ex))
            {
                result = new(item.ClipId, item.Media.Source.Path, null, ex.Message)
                { Destination = item.Media.Destination, Status = ex is LibraryConflictException ? RemuxStatus.Blocked : RemuxStatus.Failed };
            }
            if (result.Status == RemuxStatus.Completed)
                catalog.CompleteAutomatic([item.Media.Source]);
            result = result with { RecoveryPending = RemuxRecoveryPending };
            yield return result;
            if (result.RecoveryPending) stopped = "Storage recovery is pending; this conversion was not started.";
            else if (result.Status == RemuxStatus.Cancelled) stopped = "Batch stopped after cancellation; this conversion was not started.";
            else if (result.Status == RemuxStatus.OutputUnavailable) stopped = "A committed output could not be verified; refresh Gallery and check storage recovery before continuing.";
        }
    }

    internal async Task<RemuxResult?> RemuxFreshRecordingAsync(MediaSource media, ClipDetails details,
        ReplaySegmentCatalog catalog, Func<AppSettings> settings, MediaJobs jobs,
        CancellationToken token, Action? beginAutomaticCommit = null, Func<CancellationToken, Task>? awaitSaves = null,
        Action? clipStillOpen = null)
    {
        var current = settings();
        if (!current.EnableLibraryIndex || !SavedRecordingFolders.ContainsMedia(current, media.Path) ||
            !LibraryFiles.Within(media.Path, current.ClipsFolder) ||
            !NativePreviewGate.PermitsPath(media.Path, false))
            return null;

        // A completed manual or automatic union already supplied its MP4. Resolve late
        // receipts before registering the root, opening the old path or planning work.
        if (await HasConsumedReplayAsync([media], token, includeRemux: true).ConfigureAwait(false))
        {
            catalog.CompleteAutomatic([media]);
            return null;
        }
        var root = await RegisterRootAsync(current.ClipsFolder, exclusions: current.LibraryExclusions,
            cancellationToken: token).ConfigureAwait(false);
        // The job retry loop starts after planning. Pin the exact receipt through
        // preflight, but release before the job can move the retained original.
        RemuxPlan plan;
        using (await MediaJobContext.WithFileRetryAsync(_ => Task.FromResult(media.OpenVerified()), token)
            .ConfigureAwait(false))
        {
            if (!await IndexFreshRecordingForRemuxAsync(root, media, details, token).ConfigureAwait(false))
                return null;
            plan = await PlanRemuxAsync(catalog, settings, null, token, media,
                deferUntilIdle: beginAutomaticCommit != null).ConfigureAwait(false);
        }
        if (plan.Eligible.Length == 0)
            return plan.Rejected.Length == 0 ? null : new(Guid.Empty, media.Path, null,
                string.Join(Environment.NewLine, plan.Rejected.Select(item => item.Reason)))
                { Status = RemuxStatus.Rejected };

        await foreach (var result in RemuxBatchAsync(plan, catalog, settings, jobs, token,
            beginAutomaticCommit, awaitSaves, clipStillOpen).ConfigureAwait(false))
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
        MediaSource source, ReplaySegmentCatalog catalog, GalleryReadScope scope, RemuxProofAdmission? proof)
    {
        if (source.Stamp.Identity == null || !Path.GetExtension(source.Path).Equals(".mkv", StringComparison.OrdinalIgnoreCase) ||
            !scope.AllowsPublic(source.Path) || !NativePreviewGate.PermitsPath(source.Path, false))
            throw new LibraryConflictException("The clip is no longer in an authorized recording folder.");
        if (catalog.ArchivePending(source))
            throw new LibraryConflictException("Wait for archive cleanup before converting this recording.");
        var stamp = source.Stamp;
        string? root = Scalar(db, tx, """
            SELECT c.root_id FROM clips c JOIN roots r ON r.id=c.root_id
            WHERE c.id=$id AND c.revision=$revision AND c.path_key=$path AND c.file_id=$identity
                AND c.created_ticks=$created AND c.modified_ticks=$modified AND c.bytes=$bytes
                AND c.hidden=0 AND c.availability=0 AND r.availability=0
                AND NOT EXISTS(SELECT 1 FROM replay_unions u WHERE u.clip_id=c.id)
                AND NOT EXISTS(SELECT 1 FROM replay_union_members m WHERE m.clip_id=c.id)
                AND NOT EXISTS(SELECT 1 FROM replay_retained_media m WHERE m.clip_id=c.id);
            """, ("$id", Id(id)), ("$revision", revision), ("$path", LibraryFiles.PathKey(source.Path)),
            ("$identity", stamp.Identity), ("$created", stamp.Created), ("$modified", stamp.Modified),
            ("$bytes", stamp.Bytes)) as string;
        if (root == null) throw new LibraryConflictException("The clip changed or has replay dependencies.");
        var registered = ReadRoots(db, tx).Single(r => Id(r.Id) == root);
        if (!scope.AllowsPublic(registered.Directory, source.Path) ||
            LibraryFiles.IsExcluded(registered.Directory, source.Path, registered.ExcludedDirectories))
            throw new LibraryConflictException("The recording folder is excluded.");
        SharedReplaySourceProtection.RequireStableDestructivePath(source.Path);
        if (ReadRemuxProofAdmission(catalog, source, default) != proof ||
            LibraryFiles.InspectPath(SharedReplayStore.ProofPath(source.Path), false) != ClipAvailability.Missing)
            throw new LibraryConflictException("Replay proof changed or is not privately retained. Replan the remux.");
        return registered;
    }

    private static LibraryRoot RequireRemuxPlan(SqliteConnection db, SqliteTransaction tx, RemuxCandidate item,
        ReplaySegmentCatalog catalog, GalleryReadScope scope)
    {
        scope.RequireCurrent();
        var source = item.Media.Source;
        if (item.Media.Info.Path != source.Path || !MediaRemux.IsSibling(source.Path, item.Media.Destination))
            throw new LibraryConflictException("The planned media paths do not match this MKV.");
        var root = RequireRemuxRow(db, tx, item.ClipId, item.Revision, source, catalog, scope, item.Proof);
        var target = SelectRemuxDestination(db, tx, root, source, scope, item.Media.Destination);
        if (target.Path != item.Media.Destination || target.Collision != item.CanonicalCollision)
            throw new LibraryConflictException("The planned MP4 or its sibling changed. Replan the remux.");
        return root;
    }

    private static (string Path, FileStamp? Collision) SelectRemuxDestination(SqliteConnection db, SqliteTransaction tx,
        LibraryRoot root, MediaSource source, GalleryReadScope scope, string? planned = null)
    {
        FileStamp? collision = null;
        foreach (string path in MediaRemux.SiblingPaths(source.Path))
        {
            scope.RequireCurrent();
            if (!scope.AllowsPublic(root.Directory, path) || LibraryFiles.IsExcluded(root.Directory, path, root.ExcludedDirectories) ||
                !NativePreviewGate.PermitsPath(path, false, true))
                throw new LibraryConflictException("The sibling MP4 is outside the authorized recording folder.");
            var state = LibraryFiles.InspectPath(path, false);
            string key = LibraryFiles.PathKey(path);
            if (state == ClipAvailability.Missing)
            {
                SharedReplaySourceProtection.RequireStableDestructivePath(path);
                // A missing file can still have an owner. Also leave every other
                // indexed MKV its canonical output, independent of batch order.
                if (Scalar(db, tx, """
                    SELECT 1 FROM clips WHERE root_id IN (SELECT id FROM roots)
                        AND path_key IN ($key, $sibling) LIMIT 1;
                    """, ("$key", key), ("$sibling", collision == null ? key :
                        LibraryFiles.PathKey(Path.ChangeExtension(path, ".mkv")))) == null)
                    return (path, collision);
                if (collision == null || path == planned)
                    throw new LibraryConflictException("The sibling MP4 name is reserved.");
                continue;
            }

            // Never advance past a planned output, even if a second job has
            // already indexed the new occupant. Only planning can choose a name.
            if (state != ClipAvailability.Available || path == planned)
                throw new LibraryConflictException("The sibling MP4 already exists or is unavailable.");
            using var handle = LibraryFiles.OpenMedia(path);
            var stamp = LibraryFiles.ReadStamp(handle);
            if (stamp.Identity == null || stamp.Identity == source.Stamp.Identity || !LibraryFiles.HasSingleLink(handle) ||
                LibraryFiles.ShouldSkip(File.GetAttributes(handle)) ||
                Scalar(db, tx, """
                    SELECT 1 FROM clips c WHERE c.root_id=$root AND c.path_key=$key AND c.hidden=0 AND c.availability=0
                        AND c.file_id=$identity AND c.created_ticks=$created AND c.modified_ticks=$modified AND c.bytes=$bytes
                        AND NOT EXISTS(SELECT 1 FROM replay_unions u WHERE u.clip_id=c.id)
                        AND NOT EXISTS(SELECT 1 FROM replay_union_members m WHERE m.clip_id=c.id)
                        AND NOT EXISTS(SELECT 1 FROM replay_retained_media m WHERE m.clip_id=c.id)
                        AND NOT EXISTS(SELECT 1 FROM clips other WHERE other.root_id IN (SELECT id FROM roots)
                            AND other.root_id<>$root AND other.path_key=$key);
                    """, ("$root", Id(root.Id)), ("$key", key), ("$identity", stamp.Identity),
                    ("$created", stamp.Created), ("$modified", stamp.Modified), ("$bytes", stamp.Bytes)) == null)
                throw new LibraryConflictException("The sibling MP4 is not a verified distinct library clip.");
            SharedReplaySourceProtection.RequireStableDestructivePath(path);
            collision ??= stamp;
        }
        throw new LibraryConflictException("No free sibling MP4 name is available.");
    }
}
