using System.Text.Json;
using QuickClip.Gallery;
using QuickClip.Media;
using static QuickClip.Library.LibraryDatabase;

namespace QuickClip.Library;

/// <summary>One durable rename intent per library, serialized by the SQLite writer.
/// The catalog commit is the decision point. If it didn't commit, replay the inverse
/// moves in reverse order. Neither recovery nor retention expires media.</summary>
internal sealed class ReplayStorageJournal(LibraryDatabase database)
{
    internal const string Folder = ".muninn-retained";
    internal sealed record Move(string Root, MediaSource Source, string Destination, string? Sha256 = null);
    internal sealed record RemuxDecision(Guid OperationId, ClipDetails Details, bool Restore = false);
    internal sealed record Intent(Guid ResultId, bool ActiveAfter, Move[] Moves, RemuxDecision? Remux = null);
    private string PathName => database.PathName + ".replay-storage.json";
    internal bool Pending => LibraryFiles.InspectPath(PathName, false) != ClipAvailability.Missing;
    // One app process owns the profile. Fence scans that observed temporary
    // filesystem state even when the attempted SQLite transaction rolled back.
    private static readonly long[] ScanFences = new long[32];
    private ref long ScanFence => ref ScanFences[
        (SavedRecordingFolders.Paths.GetHashCode(database.PathName) & int.MaxValue) % ScanFences.Length];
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
    internal static string AllocateManaged(string root, string original) =>
        Path.Combine(ManagedLibraryArea.Ensure(root).PrepareDirectory(Folder),
            Guid.NewGuid().ToString("N") + Path.GetExtension(original));

    internal void Apply(Intent intent, CancellationToken token)
    {
        if (!Valid(intent) || Pending) throw new IOException("Replay storage has an unresolved transaction.");
        // New media enters a managed folder only while its marker proves ownership. Returning
        // media to its recorded original path does not depend on the marker.
        foreach (var move in intent.Moves)
            RequireManagedDestination(move.Root, move.Destination);
        string staging = PathName + "." + Guid.NewGuid().ToString("N") + ".tmp";
        using (var file = new FileStream(staging, FileMode.CreateNew, FileAccess.Write, FileShare.None))
        {
            JsonSerializer.Serialize(file, intent);
            file.Flush(flushToDisk: true);
        }
        Interlocked.Increment(ref ScanFence);
        File.Move(staging, PathName);
        foreach (var move in intent.Moves)
        {
            token.ThrowIfCancellationRequested();
            // Forward placement requires both the exact source and a vacant destination.
            RequireManagedDestination(move.Root, move.Destination);
            move.Source.Verify();
            if (LibraryFiles.InspectPath(move.Destination, false) != ClipAvailability.Missing ||
                !LibraryFiles.TryPlaceReplayMedia(move.Source.Path, move.Destination, move.Source.Stamp, sha256: move.Sha256, token: token))
                throw new IOException("A replay media file is locked, shared, or its destination is occupied.");
        }
    }

    internal void RecoverIfPending()
    {
        if (!Pending) return;
        using var db = database.Open();
        using var transaction = db.BeginTransaction(deferred: false);
        Recover(db, transaction);
    }

    internal void Recover(Microsoft.Data.Sqlite.SqliteConnection db, Microsoft.Data.Sqlite.SqliteTransaction transaction)
    {
        if (!Pending) return;
        var receipt = MediaSource.Capture(PathName);
        Intent? intent;
        using (var stream = new FileStream(receipt.OpenVerified(), FileAccess.Read))
        {
            if (stream.Length > 1024 * 1024) throw new IOException("Replay storage receipt exceeds its size limit.");
            intent = JsonSerializer.Deserialize<Intent>(stream);
        }
        if (intent == null || !Valid(intent)) throw new IOException("Replay storage receipt is invalid.");
        bool committed;
        if (intent.Remux is { Restore: true } restore)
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
            IsLegacy(publish.Root, publish.Source.Path) &&
            Path.GetFileName(publish.Source.Path).StartsWith(".quickclip-tmp-", StringComparison.OrdinalIgnoreCase)
            ? publish : null;
        if (!committed)
        {
            Interlocked.Increment(ref ScanFence);
            foreach (var move in intent.Moves.Reverse())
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
                if (!LibraryFiles.TryPlaceReplayMedia(from, original, expected, recovering: true, sha256: move.Sha256))
                    throw new LibraryConflictException("Replay storage recovery needs the original file paths to be available. Media is retained.");
            }
        }
        if (abandoned != null &&
            LibraryFiles.InspectPath(abandoned.Source.Path, false) != ClipAvailability.Missing &&
            !LibraryFiles.TryDeleteVerified(abandoned.Source.Path, abandoned.Source.Stamp, requireSingleLink: true))
            throw new IOException("Could not remove the abandoned replay staging file; recovery remains pending.");
        if (!LibraryFiles.TryDeleteVerified(receipt.Path, receipt.Stamp, requireSingleLink: true))
            throw new IOException("Could not retire the replay storage receipt.");
    }

    private static bool Valid(Intent intent) =>
        intent.ResultId != Guid.Empty && intent.Moves is { Length: > 0 and <= ReplayOverlapLimit } &&
        intent.Moves.All(move => move?.Source?.Stamp.Identity != null &&
            ValidPath(move.Root, move.Source.Path) && ValidPath(move.Root, move.Destination) &&
            IsInternal(move.Root, move.Source.Path) != IsInternal(move.Root, move.Destination) &&
            // Publication scratch never lives in managed storage; only Undo moves media out of it.
            (!intent.ActiveAfter || ManagedAreaName(move.Root, move.Source.Path) == null)) &&
        (intent.Remux == null || ValidRemux(intent));

    private static bool ValidRemux(Intent intent) =>
        intent.Remux is { Restore: true } ? ValidRemuxRestore(intent) :
        intent.ActiveAfter && intent.Remux is { OperationId: var operation, Details: not null } &&
        operation != Guid.Empty && intent.Moves is [var original, var output] &&
        SavedRecordingFolders.Paths.Equals(original.Root, output.Root) &&
        !IsInternal(original.Root, original.Source.Path) && IsRecordedRetentionPath(original.Root, original.Destination) &&
        IsLegacy(output.Root, output.Source.Path) && !IsInternal(output.Root, output.Destination) &&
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

    private static void RequireManagedDestination(string root, string path)
    {
        if (ManagedAreaName(root, path) is { } area && ManagedLibraryArea.Open(root, area) == null)
            throw new IOException("Managed library folder ownership changed.");
    }

    private static bool IsInternal(string root, string path) =>
        IsLegacy(root, path) || ManagedAreaName(root, path) != null;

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
