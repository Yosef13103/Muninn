using Microsoft.Data.Sqlite;
using QuickClip.Gallery;
using QuickClip.Media;
using QuickClip.NativeUi;
using QuickClip.Recording;
using static QuickClip.Library.LibraryDatabase;

namespace QuickClip.Library;

internal sealed record PhysicalFolderTagPlan(Guid ClipId, long Revision, string Root, MediaSource Source,
    string Destination, string BaseDirectory, string? Folder, string? PreviousFolder, bool Undo,
    Guid? ReplaySourceId, Guid? ManifestId, RemuxFolderBinding? Remux = null, MediaSource? LegacyProof = null);
internal sealed record RemuxFolderBinding(Guid Operation, MediaSource Original, MediaSource Retained,
    string Destination, Guid? ReplaySourceId, string OriginalHash, string OutputHash, string? ProofReceipt);

internal sealed partial class LibraryIndex
{
    internal Task<PhysicalFolderTagPlan[]> PlanPhysicalFolderTagsAsync(ClipAnnotationTarget[] targets,
        string? folder, AppSettings settings, CancellationToken token, bool undo = false) => Run(token, ct =>
    {
        var journal = NewReplayJournal();
        journal.RecoverIfPending(CaptureGalleryReadScope() ?? GalleryReadScope.ForSettings(settings, () => settings));
        using var db = _database.Open();
        using var tx = db.BeginTransaction(deferred: true);
        using var catalog = FolderMoveCatalog.ReserveRemuxAdmission();
        var plans = PlanFolderTags(db, tx, targets, folder, settings, ct, undo);
        CheckTrashDependencies(plans, settings, ct, applying: false);
        return plans;
    });

    private static void CheckTrashDependencies(PhysicalFolderTagPlan[] plans, AppSettings settings,
        CancellationToken ct, bool applying)
    {
        var trash = new NativeTrashJournal(Path.Combine(AppProfile.LocalDirectory, "native-trash"),
            p => SavedRecordingFolders.RootFor(settings, p));
        foreach (var plan in plans)
        {
            ct.ThrowIfCancellationRequested();
            if (trash.HasFolderMoveDependency(plan.ClipId, plan.Source.Path, plan.Destination,
                finishUnmovedFor: applying ? plan.Source.Stamp : null))
                throw new LibraryConflictException("This clip has unfinished trash recovery. Resolve it before moving.");
        }
    }

    private PhysicalFolderTagPlan[] PlanFolderTags(SqliteConnection db, SqliteTransaction tx,
        ClipAnnotationTarget[] targets, string? requested, AppSettings settings, CancellationToken ct, bool undo)
    {
        string? requestedFolder = undo ? null : RecordingCollections.NormalizeSaveSubfolder(requested);
        if (targets.Length is < 1 or > 64 || targets.Any(t => t.Details.IndexId == null || t.Details.IndexId == Guid.Empty) ||
            targets.Select(t => t.Details.IndexId).Distinct().Count() != targets.Length)
            throw new ArgumentException("Select 1 to 64 distinct indexed clips.");
        if (!settings.EnableLibraryIndex) throw new LibraryConflictException("The library index is disabled.");
        var roots = ReadRoots(db, tx);
        var plans = new List<PhysicalFolderTagPlan>();
        foreach (var target in targets)
        {
            ct.ThrowIfCancellationRequested();
            Guid id = target.Details.IndexId!.Value;
            var source = new MediaSource(target.Path, target.Source ?? throw new LibraryConflictException("Unverified clip."));
            if (source.Stamp.Identity == null || !LibraryFiles.EligibleFile(source.Path))
                throw new LibraryConflictException("Unverified clip.");
            var rootId = Scalar(db, tx, """
                SELECT c.root_id FROM clips c JOIN roots r ON r.id=c.root_id
                WHERE c.id=$id AND c.revision=$rev AND c.path_key=$path AND c.availability=0 AND r.availability=0
                AND c.hidden=0 AND c.file_id=$identity AND c.created_ticks=$created AND c.modified_ticks=$modified AND c.bytes=$bytes
                AND NOT EXISTS(SELECT 1 FROM replay_unions u WHERE u.clip_id=c.id AND
                    (u.active=0 OR u.cleanup_started<>0 OR u.result_path<>c.path OR u.result_identity<>c.file_id
                     OR u.result_created<>c.created_ticks OR u.result_modified<>c.modified_ticks OR u.result_bytes<>c.bytes))
                AND NOT EXISTS(SELECT 1 FROM replay_union_members m JOIN replay_unions u ON u.clip_id=m.union_id
                    WHERE m.clip_id=c.id AND u.active=1)
                AND NOT EXISTS(SELECT 1 FROM replay_retained_media m WHERE m.clip_id=c.id);
                """, ("$id", Id(id)), ("$rev", target.Details.IndexRevision), ("$path", LibraryFiles.PathKey(source.Path)),
                ("$identity", source.Stamp.Identity), ("$created", source.Stamp.Created), ("$modified", source.Stamp.Modified),
                ("$bytes", source.Stamp.Bytes)) as string;
            if (rootId == null) throw new LibraryConflictException("Clip changed, is retained, or belongs to an active combination. Refresh Gallery or undo the combination first.");
            var root = roots.Single(r => Id(r.Id) == rootId);
            string baseDirectory = Path.GetDirectoryName(source.Path)!;
            string? currentFolder = null, previousFolder = null;
            bool canUndo = false;
            using (var query = Command(db, tx, "SELECT base_directory,folder_relative,current_path,undo_folder,can_undo FROM physical_folder_tags WHERE clip_id=$id;", ("$id", Id(id))))
            using (var row = query.ExecuteReader())
                if (row.Read())
                {
                    baseDirectory = row.GetString(0); currentFolder = ReadText(row, 1);
                    previousFolder = ReadText(row, 3); canUndo = row.GetBoolean(4);
                    if (!SavedRecordingFolders.Paths.Equals(row.GetString(2), source.Path))
                        throw new LibraryConflictException("The folder-tagged clip was moved externally. Review the original location first.");
                }
            if (undo && !canUndo) throw new LibraryConflictException("A selected clip has no folder move to undo.");
            string? folder = undo ? RecordingCollections.NormalizeSaveSubfolder(previousFolder) : requestedFolder;
            if (folder == null && currentFolder == null) continue;
            string destination = Path.Combine(folder == null ? baseDirectory : Path.Combine(baseDirectory, folder), Path.GetFileName(source.Path));
            if (SavedRecordingFolders.Paths.Equals(destination, source.Path)) continue;
            if (!LibraryFiles.Within(baseDirectory, root.Directory) || !LibraryFiles.Within(destination, root.Directory) ||
                !LibraryFiles.Within(source.Path, root.Directory) || LibraryFiles.IsExcluded(root.Directory, source.Path, root.ExcludedDirectories) ||
                LibraryFiles.IsExcluded(root.Directory, destination, root.ExcludedDirectories) ||
                !SavedRecordingFolders.ContainsMedia(settings, source.Path) || !SavedRecordingFolders.ContainsMedia(settings, destination) ||
                !NativePreviewGate.PermitsPath(source.Path, false) || !NativePreviewGate.PermitsPath(destination, false, true))
                throw new LibraryConflictException("Both locations must be inside the same approved, non-excluded library root.");
            SharedReplaySourceProtection.RequireStableDestructivePath(source.Path);
            SharedReplaySourceProtection.RequireStableDestructivePath(destination);
            if (LibraryFiles.InspectPath(destination, false) != ClipAvailability.Missing ||
                Scalar(db, tx, "SELECT 1 FROM clips WHERE root_id=$root AND path_key=$path LIMIT 1;",
                    ("$root", rootId), ("$path", LibraryFiles.PathKey(destination))) != null)
                throw new LibraryConflictException("The destination filename is occupied or reserved. No files moved.");
            if (LibraryFiles.InspectPath(SharedReplayStore.ProofPath(destination), false) != ClipAvailability.Missing)
                throw new LibraryConflictException("The destination has a conflicting replay proof.");
            using (var handle = source.OpenVerified())
                if (!SharedReplaySourceProtection.CanRelocateProjectLinks(handle,root.Directory))
                    throw new LibraryConflictException("The clip has a link outside its verified project folders.");
            if (new EditorReplacement(Path.Combine(AppProfile.LocalDirectory, "editor-replacements")).HasFolderMoveDependency(source.Path, destination))
                throw new LibraryConflictException("This clip has an editor replacement recovery record. Restore or resolve it first.");
            Guid? manifestId = null;
            if (SharedReplayManifest.IsManifest(source.Path))
            {
                var manifest = SharedReplayManifest.Read(source.Path);
                var before = manifest.ResolveSources(source.Path, settings);
                var after = manifest.ResolveSources(destination, settings);
                if (!before.SequenceEqual(after)) throw new LibraryConflictException("The destination changes the shared replay source pool.");
                manifestId = manifest.Id;
            }
            ValidateFolderUnion(db, tx, id, source, CaptureGalleryReadScope() ?? GalleryReadScope.ForSettings(settings,()=>settings));
            var remux = PlanRemuxFolderBinding(db, tx, id, source, destination, root, settings, ct);
            Guid? replaySource = FolderMoveCatalog.PlanFolderMove(source, destination, out var legacyProof);
            if (legacyProof == null)
            {
                if (LibraryFiles.InspectPath(SharedReplayStore.ProofPath(source.Path), false) != ClipAvailability.Missing)
                    throw new LibraryConflictException("An unregistered sibling replay proof cannot be safely relocated.");
            }
            else
            {
                if (remux != null || manifestId != null) throw new LibraryConflictException("Conflicting replay proof.");
                SharedReplaySourceProtection.RequireStableDestructivePath(legacyProof.Path);
                string nextProof = SharedReplayStore.ProofPath(destination);
                SharedReplaySourceProtection.RequireStableDestructivePath(nextProof);
                if (!NativePreviewGate.PermitsPath(legacyProof.Path,false) ||
                    !NativePreviewGate.PermitsPath(nextProof,false,true))
                    throw new LibraryConflictException("The legacy proof is outside the approved preview scope.");
            }
            plans.Add(new(id, target.Details.IndexRevision, root.Directory, source, destination, baseDirectory, folder, currentFolder, undo, replaySource, manifestId, remux, legacyProof));
        }
        var destinations = plans.SelectMany(p => p.Remux == null ? new[] { p.Destination } : new[] { p.Destination, p.Remux.Destination }).ToArray();
        if (destinations.Distinct(SavedRecordingFolders.Paths).Count() != destinations.Length)
            throw new LibraryConflictException("Selected clips have colliding destination names.");
        return plans.ToArray();
    }

    internal Task<int> ApplyPhysicalFolderTagsAsync(ClipAnnotationTarget[] targets, string? folder,
        PhysicalFolderTagPlan[] confirmed, Func<AppSettings> settings, CancellationToken token,
        Action? beforeCommit = null, bool undo = false) => Run(token, ct =>
    {
        var journal = NewReplayJournal();
        try
        {
            using (var db = _database.Open())
            using (var tx = db.BeginTransaction(deferred: false))
            {
                var scope = CaptureGalleryReadScope() ?? GalleryReadScope.ForSettings(settings(), settings);
                journal.Recover(db, tx, scope);
                using var catalog = FolderMoveCatalog.ReserveRemuxAdmission();
                var planningSettings = settings();
                var plans = PlanFolderTags(db, tx, targets, folder, planningSettings, ct, undo);
                if (!plans.SequenceEqual(confirmed)) throw new LibraryConflictException("The preview changed. Review the destinations again.");
                if (plans.Length == 0) return 0;
                using var ownership = MediaOwnership.Current.TryReserveVisibility(
                    plans.SelectMany(p => p.Remux == null ? new[] { p.Source, new MediaSource(p.Destination, default) } :
                        new[] { p.Source, new MediaSource(p.Destination, default), p.Remux.Retained,
                            new MediaSource(p.Remux.Original.Path, default), new MediaSource(p.Remux.Destination, default) })
                        .Concat(plans.Where(p => p.LegacyProof != null).SelectMany(p =>
                            new[] { p.LegacyProof!, new MediaSource(SharedReplayStore.ProofPath(p.Destination), default) })),
                    plans.SelectMany(p => p.ManifestId is Guid replay ? new[] { p.ClipId, replay } : new[] { p.ClipId }))
                    ?? throw new LibraryConflictException("One or more clips are in use. Close playback and try again.");
                CheckTrashDependencies(plans, planningSettings, ct, applying: true);
                var moves = plans.Select(p => new ReplayStorageJournal.Move(p.Root, p.Source, p.Destination)).ToArray();
                var decisions = plans.Select(p => new ReplayStorageJournal.FolderMoveDecision(p.ClipId,
                    ReadRemuxDetails(db, tx, Id(p.ClipId), p.Source.Path), p.ReplaySourceId, p.Remux, p.LegacyProof)).ToArray();
                foreach (var p in plans) PrepareFolderTagDirectory(p.Root, Path.GetDirectoryName(p.Destination)!);
                var intent = new ReplayStorageJournal.Intent(Guid.NewGuid(), false, moves, FolderMoves: decisions);
                journal.Apply(intent, ct, scope: scope);
                foreach (var p in plans)
                {
                    Execute(db, tx, """
                        UPDATE clips SET path=$path,path_key=$key,revision=revision+1 WHERE id=$id;
                        UPDATE roots SET scan_revision=scan_revision+1 WHERE id=(SELECT root_id FROM clips WHERE id=$id);
                        DELETE FROM physical_folder_tags WHERE clip_id=$id;
                        """, ("$path", p.Destination), ("$key", LibraryFiles.PathKey(p.Destination)), ("$id", Id(p.ClipId)));
                    Execute(db, tx, """
                        UPDATE replay_unions SET result_path=$dest,
                            media_path=CASE WHEN media_path=$source THEN $dest ELSE media_path END
                        WHERE clip_id=$id AND active=1 AND result_path=$source;
                        """, ("$dest", p.Destination), ("$source", p.Source.Path), ("$id", Id(p.ClipId)));
                    if (p.Remux is { } remux)
                        UpdateRemuxFolderBinding(db, tx, p, remux);
                    Execute(db, tx, """
                        INSERT INTO physical_folder_tags(clip_id,base_directory,folder_relative,current_path,undo_folder,can_undo)
                        VALUES($id,$base,$folder,$path,$previous,$undo);
                        """, ("$id", Id(p.ClipId)), ("$base", p.BaseDirectory), ("$folder", p.Folder),
                        ("$path", p.Destination), ("$previous", p.Undo ? null : p.PreviousFolder), ("$undo", !p.Undo));
                }
                using var placement = HoldReplayPlacement(ReplayStorageJournal.PlacementMoves(intent), ct);
                using var retained = MediaSource.HoldVerifiedReads(plans.Where(p => p.Remux != null).Select(p => p.Remux!.Retained), ct);
                beforeCommit?.Invoke();
                ct.ThrowIfCancellationRequested();
                scope.RequireCurrent();
                var current = settings();
                if (!current.EnableLibraryIndex || plans.Any(p => !SavedRecordingFolders.ContainsMedia(current, p.Source.Path) ||
                    !SavedRecordingFolders.ContainsMedia(current, p.Destination) ||
                    (p.Remux is { } remux && (!SavedRecordingFolders.ContainsMedia(current, remux.Destination) ||
                        LibraryFiles.InspectPath(remux.Destination, false) != ClipAvailability.Missing ||
                        LibraryFiles.InspectPath(remux.Original.Path, false) != ClipAvailability.Missing))))
                    throw new LibraryConflictException("Library authorization changed. The move will roll back.");
                tx.Commit();
            }
            // Recover finalizes the other catalog and metadata only after the library commit.
            // An interrupted finalization leaves the same durable receipt for restart.
            journal.RecoverOwnedIfPending();
            return confirmed.Length;
        }
        finally { RecoverReplayStorageAfterMutation(journal); }
    });

    private static void PrepareFolderTagDirectory(string root, string directory)
    {
        if (!LibraryFiles.Within(directory, root)) throw new IOException("Destination escaped the library.");
        string current = root;
        foreach (string leaf in Path.GetRelativePath(root, directory).Split(Path.DirectorySeparatorChar))
        {
            if (leaf == ".") continue;
            using var parent = LibraryFiles.OpenSafeDirectory(current);
            string next = Path.Combine(current, leaf);
            var state = LibraryFiles.InspectPath(next, true);
            if (state == ClipAvailability.Unavailable) throw new IOException("Destination folder is unavailable or linked.");
            if (state == ClipAvailability.Missing)
                Directory.CreateDirectory(Path.Combine(LibraryFiles.StablePath(parent), leaf));
            using var child = LibraryFiles.OpenSafeDirectory(next);
            if (!SavedRecordingFolders.Paths.Equals(LibraryFiles.StablePath(child), Path.Combine(LibraryFiles.StablePath(parent), leaf)))
                throw new IOException("Destination directory changed.");
            current = next;
        }
    }
}
