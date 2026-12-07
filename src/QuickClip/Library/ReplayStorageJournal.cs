using System.Text.Json;
using QuickClip.Gallery;
using QuickClip.Media;
using static QuickClip.Library.LibraryDatabase;

namespace QuickClip.Library;

/// <summary>One durable rename intent per library, serialized by the SQLite writer.
/// The catalog commit is the decision point. If it didn't commit, replay the inverse
/// moves in reverse order. Neither recovery nor retention expires media.</summary>
internal sealed class ReplayStorageJournal(LibraryDatabase database, Recording.ReplaySegmentCatalog? folderMoveCatalog = null)
{
    internal const string Folder = ".muninn-retained";
    internal sealed record Move(string Root, MediaSource Source, string Destination, string? Sha256 = null);
    internal sealed record RemuxDecision(Guid OperationId, ClipDetails Details, bool Restore = false);
    internal sealed record FolderMoveDecision(Guid ClipId, ClipDetails Details, Guid? ReplaySourceId, RemuxFolderBinding? Remux = null, MediaSource? LegacyProof = null);
    internal sealed record Intent(Guid ResultId, bool ActiveAfter, Move[] Moves, RemuxDecision? Remux = null,
        FolderMoveDecision[]? FolderMoves = null);
    private string PathName => database.PathName + ".replay-storage.json";
    // In-memory authority belongs only to the instance that published this
    // exact receipt. Restarted and unrelated operations must re-admit it.
    private MediaSource? ownedReceipt;
    private byte[]? ownedReceiptHash;
    internal bool Pending => LibraryFiles.InspectPath(PathName, false) != ClipAvailability.Missing;
    // One app process owns the profile. Fence scans that observed temporary
    // filesystem state even when the attempted SQLite transaction rolled back.
    // Use the exact database path rather than a hash stripe: unrelated libraries
    // must not invalidate each other's scans. An active journal keeps its state
    // alive, including across an Apply/Recover on another index instance.
    private sealed class ScanFenceState { internal long Version; }
    private static readonly object ScanFenceGate = new();
    private static readonly Dictionary<string, WeakReference<ScanFenceState>> ScanFences =
        new(SavedRecordingFolders.Paths);
    private readonly ScanFenceState _scanFence = GetScanFence(database.PathName);
    private static ScanFenceState GetScanFence(string path)
    {
        lock (ScanFenceGate)
        {
            if (ScanFences.TryGetValue(path, out var existing) && existing.TryGetTarget(out var live))
                return live;
            // Reclaim expired path entries when new libraries are opened. No
            // process-lifetime strong references to retired fixture/profile DBs.
            foreach (string key in ScanFences.Where(p => !p.Value.TryGetTarget(out _)).Select(p => p.Key).ToArray())
                ScanFences.Remove(key);
            var state = new ScanFenceState();
            ScanFences[path] = new(state);
            return state;
        }
    }
    private ref long ScanFence => ref _scanFence.Version;
    internal long ScanVersion => Interlocked.Read(ref ScanFence);

    internal static string PrepareDirectory(string root)
    {
        using var pinned = LibraryFiles.OpenSafeDirectory(root);
        string stable = LibraryFiles.StablePath(pinned);
        string directory = Path.Combine(root, Folder);
        if (LibraryFiles.InspectPath(directory, true) == ClipAvailability.Missing)
            Directory.CreateDirectory(Path.Combine(stable, Folder));
        using var storage = LibraryFiles.OpenSafeDirectory(directory);
        if (!SavedRecordingFolders.Paths.Equals(LibraryFiles.StablePath(storage), Path.Combine(stable, Folder)))
            throw new IOException("Replay retention storage moved.");
        return directory;
    }

    internal static string Allocate(string root, string original) =>
        Path.Combine(PrepareDirectory(root), Guid.NewGuid().ToString("N") + Path.GetExtension(original));

    /// <summary>
    /// A vacant name for a new replay original inside the root's owned Muninn folder, on
    /// that root's volume. The leaf keeps the historical name because playback proofs and
    /// destructive-path guards recognize retained media by that component. Paths
    /// already recorded are never reallocated or relocated.
    /// </summary>
    internal static string PrepareManagedDirectory(string root) =>
        ManagedLibraryArea.Ensure(root).PrepareDirectory(Folder);

    internal static string AllocateManaged(string root, string original) =>
        Path.Combine(PrepareManagedDirectory(root),
            Guid.NewGuid().ToString("N") + Path.GetExtension(original));

    internal static Move[] PlacementMoves(Intent intent) =>
        intent.FolderMoves == null ? intent.Moves :
        intent.Moves.SelectMany((m, i) => intent.FolderMoves[i].LegacyProof is { } proof
            ? new[] { m, new Move(m.Root, proof, Recording.SharedReplayStore.ProofPath(m.Destination)) }
            : new[] { m }).ToArray();

    internal void Apply(Intent intent, CancellationToken token, Action<string>? describeStage = null,
        GalleryReadScope? scope = null)
    {
        describeStage?.Invoke("validating the journal intent");
        if (!Valid(intent) || Pending) throw new IOException("Replay storage has an unresolved transaction.");
        RequireRecoveryScope(scope, intent);
        // New media enters a managed folder only while its marker proves ownership. Returning
        // media to its recorded original path does not depend on the marker.
        var placements = PlacementMoves(intent);
        foreach (var move in placements)
        {
            RequireManagedDestination(move.Root, move.Destination);
            RequireManagedDestination(move.Root, move.Source.Path);
        }
        describeStage?.Invoke("flushing and publishing the journal intent");
        string staging = PathName + "." + Guid.NewGuid().ToString("N") + ".tmp";
        byte[] receiptBytes = JsonSerializer.SerializeToUtf8Bytes(intent);
        if (receiptBytes.Length > 1024 * 1024) throw new IOException("Replay storage intent exceeds the recovery size limit.");
        using (var file = new FileStream(staging, FileMode.CreateNew, FileAccess.Write, FileShare.None))
        {
            file.Write(receiptBytes);
            file.Flush(flushToDisk: true);
        }
        Interlocked.Increment(ref ScanFence);
        var stagedReceipt = MediaSource.Capture(staging);
        File.Move(staging, PathName);
        ownedReceipt = stagedReceipt with { Path = PathName };
        ownedReceiptHash = System.Security.Cryptography.SHA256.HashData(receiptBytes);
        for (int index = 0; index < placements.Length; index++)
        {
            var move = placements[index];
            describeStage?.Invoke($"placing media {index + 1}/{placements.Length}");
            token.ThrowIfCancellationRequested();
            // Forward placement requires both the exact source and a vacant destination.
            RequireManagedDestination(move.Root, move.Destination);
            RequireManagedDestination(move.Root, move.Source.Path);
            move.Source.Verify();
            if (LibraryFiles.InspectPath(move.Destination, false) != ClipAvailability.Missing ||
                !LibraryFiles.TryPlaceReplayMedia(move.Source.Path, move.Destination, move.Source.Stamp, sha256: move.Sha256, token: token,
                    folderMoveRoot: intent.FolderMoves == null || !LibraryFiles.EligibleFile(move.Source.Path) ? null : move.Root))
                throw new IOException("A replay media file is locked, shared, or its destination is occupied.");
        }
    }

    internal void RecoverIfPending(GalleryReadScope? readScope = null)
    {
        if (!Pending) return;
        using var db = database.Open();
        using var transaction = db.BeginTransaction(deferred: false);
        Recover(db, transaction, readScope);
    }

    internal void RecoverOwnedIfPending()
    {
        if (ownedReceipt == null || !Pending) return;
        using var db = database.Open();
        using var transaction = db.BeginTransaction(deferred: false);
        RecoverCore(db, transaction, null, ownedOnly: true);
    }

    internal void Recover(Microsoft.Data.Sqlite.SqliteConnection db, Microsoft.Data.Sqlite.SqliteTransaction transaction,
        GalleryReadScope? readScope = null) => RecoverCore(db, transaction, readScope, ownedOnly: false);

    private void RecoverCore(Microsoft.Data.Sqlite.SqliteConnection db, Microsoft.Data.Sqlite.SqliteTransaction transaction,
        GalleryReadScope? readScope, bool ownedOnly)
    {
        if (!Pending) return;
        var receipt = MediaSource.Capture(PathName);
        if (ownedOnly && (ownedReceipt == null || !ownedReceipt.Stamp.MatchesPublishedRename(receipt.Stamp)))
            throw new LibraryConflictException("Replay storage receipt changed; recovery requires fresh admission.");
        Intent? intent;
        using (var stream = new FileStream(receipt.OpenVerified(), FileAccess.Read))
        {
            if (stream.Length > 1024 * 1024) throw new IOException("Replay storage receipt exceeds its size limit.");
            if (ownedOnly)
            {
                byte[] actual = System.Security.Cryptography.SHA256.HashData(stream);
                if (ownedReceiptHash == null || !actual.AsSpan().SequenceEqual(ownedReceiptHash))
                    throw new LibraryConflictException("Replay storage receipt content changed; recovery requires fresh admission.");
                stream.Position = 0;
            }
            intent = JsonSerializer.Deserialize<Intent>(stream);
        }
        if (intent == null || !Valid(intent)) throw new IOException("Replay storage receipt is invalid.");
        RequireRecoveryScope(readScope, intent);
        bool committed;
        if (intent.FolderMoves is { } folderMoves)
        {
            int placed = 0;
            for (int i = 0; i < folderMoves.Length; i++)
            {
                var move = intent.Moves[i];
                var entry = folderMoves[i];
                var stamp = move.Source.Stamp;
                string? path = Scalar(db, transaction, """
                    SELECT c.path FROM clips c JOIN roots r ON r.id=c.root_id
                    WHERE c.id=$id AND r.path=$root AND c.file_id=$identity
                    AND c.created_ticks=$created AND c.modified_ticks=$modified AND c.bytes=$bytes;
                    """, ("$id", entry.ClipId.ToString("N")), ("$root", move.Root), ("$identity", stamp.Identity),
                    ("$created", stamp.Created), ("$modified", stamp.Modified), ("$bytes", stamp.Bytes)) as string;
                if (SavedRecordingFolders.Paths.Equals(path, move.Destination)) placed++;
                else if (!SavedRecordingFolders.Paths.Equals(path, move.Source.Path))
                    throw new LibraryConflictException("Folder move catalog decision could not be verified.");
            }
            if (placed != 0 && placed != folderMoves.Length)
                throw new LibraryConflictException("Folder move catalog decision is inconsistent.");
            committed = placed == folderMoves.Length;
            if (committed)
            {
                using var verified = MediaSource.HoldVerifiedReads(PlacementMoves(intent).Select(m => m.Source with { Path = m.Destination }));
                var rebind = new List<(Guid? Id, MediaSource Source, string Destination, string? Physical, MediaSource? LegacyProof)>();
                for (int i = 0; i < folderMoves.Length; i++)
                {
                    var move = intent.Moves[i]; var entry = folderMoves[i];
                    rebind.Add((entry.ReplaySourceId, move.Source, move.Destination, null, entry.LegacyProof));
                    if (entry.Remux is { } remux)
                    {
                        if (Scalar(db, transaction, """
                            SELECT 1 FROM remux_retained_media m WHERE m.operation_id=$op AND m.clip_id=$id
                            AND m.original_path=$original AND m.output_path=$output AND m.retained_path=$retained
                            AND m.original_stamp=$stamp AND m.original_sha256=$hash AND m.output_sha256=$outputHash
                            AND NOT EXISTS(SELECT 1 FROM remux_restores s WHERE s.operation_id=m.operation_id);
                            """, ("$op",remux.Operation.ToString("N")),("$id",entry.ClipId.ToString("N")),
                            ("$original",remux.Destination),("$output",move.Destination),("$retained",remux.Retained.Path),
                            ("$stamp",JsonSerializer.Serialize(remux.Original.Stamp)),("$hash",remux.OriginalHash),
                            ("$outputHash",remux.OutputHash)) == null)
                            throw new LibraryConflictException("Committed remux folder binding changed.");
                        rebind.Add((remux.ReplaySourceId, remux.Original, remux.Destination, remux.Retained.Path, null));
                    }
                }
                (folderMoveCatalog ?? Recording.ReplaySegmentCatalog.Current).FinishFolderMoves(rebind);
                for (int i = 0; i < folderMoves.Length; i++)
                    ClipDetailsStore.Write(intent.Moves[i].Destination, folderMoves[i].Details);
            }
        }
        else if (intent.Remux is { Restore: true } restore)
        {
            var mp4=intent.Moves[0]; var mkv=intent.Moves[1];
            committed = Scalar(db,transaction,"SELECT 1 FROM remux_restores WHERE operation_id=$op;",
                ("$op",restore.OperationId.ToString("N"))) != null;
            if (committed)
            {
                if (Scalar(db,transaction,"""
                    SELECT 1 FROM remux_restores s JOIN remux_retained_media m ON m.operation_id=s.operation_id
                    JOIN clips c ON c.id=m.clip_id
                    WHERE s.operation_id=$op AND m.clip_id=$id AND s.output_retained_path=$keep
                        AND m.original_path=$mkv AND m.retained_path=$source AND m.original_stamp=$before
                        AND m.original_sha256=$mkvHash AND m.output_path=$mp4 AND m.output_stamp=$after AND m.output_sha256=$mp4Hash
                        AND c.path_key=$path AND c.file_id=$identity AND c.created_ticks=$created
                        AND c.modified_ticks=$modified AND c.bytes=$bytes;
                    """,("$op",restore.OperationId.ToString("N")),("$id",intent.ResultId.ToString("N")),
                    ("$keep",mp4.Destination),("$mkv",mkv.Destination),("$source",mkv.Source.Path),
                    ("$before",JsonSerializer.Serialize(mkv.Source.Stamp)),("$mkvHash",mkv.Sha256),
                    ("$mp4",mp4.Source.Path),("$after",JsonSerializer.Serialize(mp4.Source.Stamp)),("$mp4Hash",mp4.Sha256),
                    ("$path",LibraryFiles.PathKey(mkv.Destination)),("$identity",mkv.Source.Stamp.Identity),
                    ("$created",mkv.Source.Stamp.Created),("$modified",mkv.Source.Stamp.Modified),("$bytes",mkv.Source.Stamp.Bytes))==null)
                    throw new LibraryConflictException("Committed remux restore receipt changed; review is required.");
                using var kept=(mp4.Source with {Path=mp4.Destination}).OpenVerified();
                using var published=(mkv.Source with {Path=mkv.Destination}).OpenVerified();
                if(LibraryFiles.HashMedia(kept,default)!=mp4.Sha256 || LibraryFiles.HashMedia(published,default)!=mkv.Sha256)
                    throw new LibraryConflictException("Restored media changed; recovery requires review.");
                ClipDetailsStore.Write(mkv.Destination,restore.Details);
            }
        }
        else if (intent.Remux is { } remux)
        {
            var output = intent.Moves[1];
            var stamp = output.Source.Stamp;
            committed = Scalar(db, transaction, "SELECT 1 FROM remux_retained_media WHERE operation_id=$operation AND clip_id=$id;",
                ("$operation", remux.OperationId.ToString("N")), ("$id", intent.ResultId.ToString("N"))) != null;
            if (committed)
            {
                var originalMove = intent.Moves[0];
                if (Scalar(db, transaction, """
                    SELECT 1 FROM remux_retained_media WHERE operation_id=$operation AND clip_id=$id
                        AND original_path=$original AND retained_path=$retained AND original_stamp=$before
                        AND original_sha256=$hash AND output_path=$output AND output_stamp=$after AND output_sha256=$outputHash;
                    """, ("$operation", remux.OperationId.ToString("N")), ("$id", intent.ResultId.ToString("N")),
                    ("$original", originalMove.Source.Path), ("$retained", originalMove.Destination),
                    ("$before", JsonSerializer.Serialize(originalMove.Source.Stamp)), ("$hash", originalMove.Sha256),
                    ("$output", output.Destination), ("$after", JsonSerializer.Serialize(stamp)), ("$outputHash", output.Sha256)) == null)
                    throw new LibraryConflictException("Committed remux retention receipt changed; review is required.");
                if (Scalar(db, transaction, """
                    SELECT 1 FROM clips WHERE id=$id AND path_key=$path AND file_id=$identity
                        AND created_ticks=$created AND modified_ticks=$modified AND bytes=$bytes;
                    """, ("$id", intent.ResultId.ToString("N")), ("$path", LibraryFiles.PathKey(output.Destination)),
                    ("$identity", stamp.Identity), ("$created", stamp.Created), ("$modified", stamp.Modified), ("$bytes", stamp.Bytes)) == null)
                    throw new LibraryConflictException("Committed remux index binding changed; retained media requires review.");
                var original = intent.Moves[0];
                using var kept = (original.Source with { Path = original.Destination }).OpenVerified();
                using var published = (output.Source with { Path = output.Destination }).OpenVerified();
                if (LibraryFiles.HashMedia(kept, default) != original.Sha256 ||
                    LibraryFiles.HashMedia(published, default) != output.Sha256)
                    throw new LibraryConflictException("Committed remux media changed; retained media requires review.");
                ClipDetailsStore.Write(output.Destination, remux.Details);
            }
        }
        else
        {
            var state = Scalar(db, transaction, "SELECT active FROM replay_unions WHERE clip_id=$id;",
                ("$id", intent.ResultId.ToString("N")));
            committed = state is long active && (active != 0) == intent.ActiveAfter;
        }
        // Only the last, internally reserved publication scratch is disposable.
        // Keep the receipt until cleanup succeeds, including across a crash between
        // deleting that scratch and retiring the receipt.
        Move? abandoned = !committed && intent.ActiveAfter &&
            intent.Moves.LastOrDefault() is { } publish &&
            IsPublicationScratch(publish.Root, publish.Source.Path)
            ? publish : null;
        if (!committed)
        {
            Interlocked.Increment(ref ScanFence);
            if (intent.FolderMoves is { } rollbackEntries)
                foreach (var entry in rollbackEntries)
                    if (entry.LegacyProof is { } proof)
                        (folderMoveCatalog ?? Recording.ReplaySegmentCatalog.Current).VerifyUncommittedFolderProof(entry.ReplaySourceId!.Value, proof);
            foreach (var move in PlacementMoves(intent).Reverse())
            {
                string original = move.Source.Path;
                var expected = move.Source.Stamp;
                // Check the original first. An untouched move can have a locked source or
                // foreign destination, and neither should obstruct rollback of earlier moves.
                var originalState = LibraryFiles.InspectPath(original, false);
                if (originalState == ClipAvailability.Available && MediaSource.Capture(original).Stamp == expected)
                    continue;
                if (ReferenceEquals(move, abandoned) && originalState == ClipAvailability.Missing)
                {
                    var destinationState = LibraryFiles.InspectPath(move.Destination, false);
                    // A prior recovery may already have removed its scratch.
                    // Never move or delete a foreign destination occupant.
                    if (destinationState == ClipAvailability.Missing ||
                        destinationState == ClipAvailability.Available &&
                        !expected.MatchesPublishedRename(MediaSource.Capture(move.Destination).Stamp))
                        continue;
                }
                // An interrupted Undo must not write back into a folder that has lost
                // its managed ownership. Leave the verified media and receipt for recovery.
                RequireManagedDestination(move.Root, original);
                string from = originalState == ClipAvailability.Missing ? move.Destination : original;
                if (!LibraryFiles.TryPlaceReplayMedia(from, original, expected, recovering: true, sha256: move.Sha256,
                    folderMoveRoot: intent.FolderMoves == null || !LibraryFiles.EligibleFile(move.Source.Path) ? null : move.Root))
                    throw new LibraryConflictException("Replay storage recovery needs the original file paths to be available. Media is retained.");
            }
        }
        if (abandoned != null && LibraryFiles.InspectPath(abandoned.Source.Path, false) != ClipAvailability.Missing)
        {
            RequireManagedDestination(abandoned.Root, abandoned.Source.Path);
            if (!LibraryFiles.TryDeleteVerified(abandoned.Source.Path, abandoned.Source.Stamp, requireSingleLink: true))
                throw new IOException("Could not remove the abandoned replay staging file; recovery remains pending.");
        }
        if (!LibraryFiles.TryDeleteVerified(receipt.Path, receipt.Stamp, requireSingleLink: true))
            throw new IOException("Could not retire the replay storage receipt.");
        ownedReceipt = null;
        ownedReceiptHash = null;
    }

    private static void RequireRecoveryScope(GalleryReadScope? scope, Intent intent)
    {
        scope?.RequireCurrent();
        if (scope != null && !scope.AllowsRecovery(intent))
            throw new LibraryConflictException("Storage recovery needs a library source that is no longer included. Re-add the source to recover.");
    }

    private static bool Valid(Intent intent) => intent.FolderMoves != null ? ValidFolderMoves(intent) :
        intent.ResultId != Guid.Empty && intent.Moves is { Length: > 0 and <= ReplayOverlapLimit } &&
        intent.Moves.Select((move, index) => (move, index)).All(item => item.move?.Source?.Stamp.Identity != null &&
            ValidPath(item.move.Root, item.move.Source.Path) && ValidPath(item.move.Root, item.move.Destination) &&
            IsInternal(item.move.Root, item.move.Source.Path) != IsInternal(item.move.Root, item.move.Destination) &&
            // Only the final publication move may consume an exact managed scratch.
            // Managed retained originals may be moved out only by Undo/restore.
            ManagedScratchAreaName(item.move.Root, item.move.Destination) == null &&
            (ManagedScratchAreaName(item.move.Root, item.move.Source.Path) == null ||
                intent.ActiveAfter && item.index == intent.Moves.Length - 1) &&
            (!intent.ActiveAfter || ManagedAreaName(item.move.Root, item.move.Source.Path) == null)) &&
        (intent.Remux == null || ValidRemux(intent));

    private static bool ValidFolderMoves(Intent intent) =>
        intent.ResultId != Guid.Empty && !intent.ActiveAfter && intent.Remux == null &&
        intent.Moves is { Length: > 0 and <= 64 } && intent.FolderMoves is { } entries &&
        entries.Length == intent.Moves.Length && entries.All(e => e != null && e.ClipId != Guid.Empty && e.Details != null) &&
        entries.Select(e => e.ClipId).Distinct().Count() == entries.Length &&
        entries.Select((e,i)=>(e,i)).All(x => x.e.Remux is not { } r ||
            (r.Operation != Guid.Empty && r.Original.Stamp == r.Retained.Stamp &&
             r.Original.Stamp.Identity != null && ValidPath(intent.Moves[x.i].Root,r.Original.Path) &&
             ValidPath(intent.Moves[x.i].Root,r.Destination) &&
             IsRecordedRetentionPath(intent.Moves[x.i].Root,r.Retained.Path) &&
             SavedRecordingFolders.Paths.Equals(Path.ChangeExtension(r.Original.Path,".mp4"),intent.Moves[x.i].Source.Path) &&
             SavedRecordingFolders.Paths.Equals(Path.ChangeExtension(r.Destination,".mp4"),intent.Moves[x.i].Destination) &&
             Path.GetExtension(r.Original.Path).Equals(".mkv",StringComparison.OrdinalIgnoreCase))) &&
        intent.Moves.All(m => m.Source.Stamp.Identity != null && ValidPath(m.Root, m.Source.Path) &&
            ValidPath(m.Root, m.Destination) && !IsInternal(m.Root, m.Source.Path) && !IsInternal(m.Root, m.Destination) &&
            SavedRecordingFolders.Paths.Equals(Path.GetFileName(m.Source.Path), Path.GetFileName(m.Destination))) &&
        entries.Select((e,i)=>(e,i)).All(x => x.e.LegacyProof is not { } proof ||
            (x.e.ReplaySourceId is Guid id && id != Guid.Empty && x.e.Remux == null &&
             proof.Stamp.Identity != null && proof.Stamp.Identity != intent.Moves[x.i].Source.Stamp.Identity &&
             Path.GetExtension(intent.Moves[x.i].Source.Path).Equals(".mkv", StringComparison.OrdinalIgnoreCase) &&
             SavedRecordingFolders.Paths.Equals(proof.Path, Recording.SharedReplayStore.ProofPath(intent.Moves[x.i].Source.Path)))) &&
        PlacementMoves(intent).SelectMany(m => new[] { m.Source.Path, m.Destination })
            .Distinct(SavedRecordingFolders.Paths).Count() == 2 * PlacementMoves(intent).Length &&
        PlacementMoves(intent).Select(m => m.Source.Stamp.Identity).Distinct().Count() == PlacementMoves(intent).Length;

    private static bool ValidRemux(Intent intent) =>
        intent.Remux is { Restore: true } ? ValidRemuxRestore(intent) :
        intent.ActiveAfter && intent.Remux is { OperationId: var operation, Details: not null } &&
        operation != Guid.Empty && intent.Moves is [var original, var output] &&
        SavedRecordingFolders.Paths.Equals(original.Root, output.Root) &&
        !IsInternal(original.Root, original.Source.Path) && IsRecordedRetentionPath(original.Root, original.Destination) &&
        IsPublicationScratch(output.Root, output.Source.Path) && !IsInternal(output.Root, output.Destination) &&
        Path.GetExtension(original.Source.Path).Equals(".mkv", StringComparison.OrdinalIgnoreCase) &&
        SavedRecordingFolders.Paths.Equals(Path.ChangeExtension(original.Source.Path, ".mp4"), output.Destination) &&
        Path.GetFileName(output.Source.Path).StartsWith(".quickclip-tmp-", StringComparison.OrdinalIgnoreCase) &&
        intent.Moves.All(m => m.Sha256 is { Length: 64 } hash && hash.All(Uri.IsHexDigit));

    private static bool ValidRemuxRestore(Intent intent) =>
        !intent.ActiveAfter && intent.Remux is { OperationId: var operation, Details: not null } &&
        operation != Guid.Empty && intent.Moves is [var mp4,var mkv] &&
        SavedRecordingFolders.Paths.Equals(mp4.Root,mkv.Root) &&
        !IsInternal(mp4.Root,mp4.Source.Path) && IsRecordedRetentionPath(mp4.Root,mp4.Destination) &&
        IsRecordedRetentionPath(mkv.Root,mkv.Source.Path) && !IsInternal(mkv.Root,mkv.Destination) &&
        Path.GetExtension(mkv.Destination).Equals(".mkv",StringComparison.OrdinalIgnoreCase) &&
        SavedRecordingFolders.Paths.Equals(Path.ChangeExtension(mkv.Destination,".mp4"),mp4.Source.Path) &&
        Path.GetExtension(mp4.Destination).Equals(".mp4",StringComparison.OrdinalIgnoreCase) &&
        Path.GetExtension(mkv.Source.Path).Equals(".mkv",StringComparison.OrdinalIgnoreCase) &&
        !Path.GetFileName(mp4.Destination).StartsWith(".quickclip-tmp-",StringComparison.OrdinalIgnoreCase) &&
        intent.Moves.All(m=>m.Sha256 is {Length:64} hash && hash.All(Uri.IsHexDigit));

    private const int ReplayOverlapLimit = Recording.ReplayOverlap.MaxClips + 2;
    private static bool ValidPath(string root, string path) =>
        Path.IsPathFullyQualified(root) && Path.IsPathFullyQualified(path) &&
        SavedRecordingFolders.Paths.Equals(path, Path.GetFullPath(path)) &&
        LibraryFiles.Within(path, root) && !ClipLibrary.IsMomentsPath(path) &&
        !ClipLibrary.IsSourcePoolPath(path) && !ClipLibrary.IsSharedCopyPath(path) &&
        (IsInternal(root, path) || LibraryFiles.EligibleFile(path));

    // Both historical retained media and new managed receipts are supported. Do not
    // interpret a publication scratch file or an arbitrary managed child as retained media.
    internal static bool IsRecordedRetentionPath(string root, string path) =>
        Path.IsPathFullyQualified(path) && SavedRecordingFolders.Paths.Equals(path, Path.GetFullPath(path)) &&
        (IsLegacy(root, path) && LibraryFiles.EligibleFile(Path.GetFileName(path)) ||
            ManagedAreaName(root, path) != null);

    internal static void RequireManagedDestination(string root, string path)
    {
        if ((ManagedAreaName(root, path) ?? ManagedScratchAreaName(root, path)) is { } area && ManagedLibraryArea.Open(root, area) == null)
            throw new IOException("Managed library folder ownership changed.");
    }

    private static bool IsInternal(string root, string path) =>
        IsLegacy(root, path) || ManagedAreaName(root, path) != null || ManagedScratchAreaName(root, path) != null;

    private const string ScratchPrefix = ".quickclip-tmp-";

    private static bool IsPublicationScratch(string root, string path) =>
        ManagedScratchAreaName(root, path) != null ||
        IsLegacy(root, path) && Path.GetFileName(path).StartsWith(ScratchPrefix, StringComparison.OrdinalIgnoreCase);

    // Unlike a retained-media GUID name, this is a short-lived MP4 that may only
    // be consumed by the final publication move. It is never a retained original.
    private static string? ManagedScratchAreaName(string root, string path)
    {
        string? storage = Path.GetDirectoryName(path);
        string? name = Path.GetFileName(Path.GetDirectoryName(storage));
        string stem = Path.GetFileNameWithoutExtension(path);
        return ManagedLibraryArea.IsCandidateName(name) &&
            SavedRecordingFolders.Paths.Equals(storage, Path.Combine(root, name!, Folder)) &&
            Path.GetExtension(path).Equals(".mp4", StringComparison.OrdinalIgnoreCase) &&
            stem.StartsWith(ScratchPrefix, StringComparison.OrdinalIgnoreCase) &&
            Guid.TryParseExact(stem[ScratchPrefix.Length..], "N", out _) ? name : null;
    }

    private static bool IsLegacy(string root, string path) =>
        SavedRecordingFolders.Paths.Equals(Path.GetDirectoryName(path), Path.Combine(root, Folder));

    // The area name of exactly root\area\.muninn-retained\{id}.ext, the only managed shape
    // a receipt may name. Deleted, Thumbnails and nested folders are never replay storage.
    private static string? ManagedAreaName(string root, string path)
    {
        string? storage = Path.GetDirectoryName(path);
        string? area = Path.GetDirectoryName(storage);
        string? name = Path.GetFileName(area);
        return ManagedLibraryArea.IsCandidateName(name) &&
            SavedRecordingFolders.Paths.Equals(storage, Path.Combine(root, name!, Folder)) &&
            Guid.TryParseExact(Path.GetFileNameWithoutExtension(path), "N", out _) &&
            LibraryFiles.EligibleFile(Path.GetFileName(path)) ? name : null;
    }
}
