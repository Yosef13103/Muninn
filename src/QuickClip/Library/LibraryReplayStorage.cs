using Microsoft.Data.Sqlite;
using QuickClip.Gallery;
using QuickClip.Media;
using static QuickClip.Library.LibraryDatabase;

namespace QuickClip.Library;

internal sealed partial class LibraryIndex
{
    private Task<T> RunReplayStorageChange<T>(CancellationToken token,
        Func<ReplayStorageJournal, CancellationToken, T> operation, Func<string>? failureStage = null) =>
        Run(token, cancellation =>
        {
            var journal = NewReplayJournal();
            try { return operation(journal, cancellation); }
            catch (Exception ex) when (failureStage != null && ex is not OperationCanceledException)
            {
                string code = ex is SqliteException sqlite
                    ? $"SQLite {sqlite.SqliteErrorCode}/{sqlite.SqliteExtendedErrorCode}"
                    : $"0x{ex.HResult:X8}";
                Log.Essential(DiagnosticCategory.Library,
                    $"Combined replay transaction failed during {failureStage()} ({ex.GetType().Name}, {code}).");
                throw;
            }
            finally { RecoverReplayStorageAfterMutation(journal); }
        });

    private static void FenceReplayRoots(SqliteConnection db, SqliteTransaction tx, string union) =>
        Execute(db, tx, """
            UPDATE roots SET scan_revision=scan_revision+1 WHERE id IN (
                SELECT root_id FROM clips WHERE id=$id OR id IN (
                    SELECT clip_id FROM replay_union_members WHERE union_id=$id));
            """, ("$id", union));

    // Check the complete catalog-bound dependency set before any media
    // verification or managed-directory allocation for Undo.
    private static bool UnionMutationAllowed(SqliteConnection db, SqliteTransaction tx, string union,
        string? predecessor, GalleryReadScope scope)
    {
        using var command = Command(db, tx, """
            SELECT u.result_path,u.media_path,NULL FROM replay_unions u
                WHERE u.clip_id=$id OR u.clip_id=$previous
            UNION ALL
            SELECT c.path,c.path,k.retained_path FROM replay_union_members m
                JOIN clips c ON c.id=m.clip_id LEFT JOIN replay_retained_media k ON k.clip_id=c.id
                WHERE m.union_id=$id OR m.union_id=$previous
            UNION ALL
            SELECT c.path,c.path,k.retained_path FROM clips c
                JOIN replay_retained_media k ON k.clip_id=c.id WHERE c.id=$previous;
            """, ("$id", union), ("$previous", predecessor));
        using var rows = command.ExecuteReader();
        while (rows.Read())
        {
            scope.RequireCurrent();
            if (!scope.AllowsPublic(rows.GetString(0)) || !scope.AllowsDependency(rows.GetString(1)) ||
                (!rows.IsDBNull(2) && !scope.AllowsDependency(rows.GetString(2)))) return false;
        }
        return true;
    }

    private static bool HasRetainedReplayMembers(SqliteConnection db, SqliteTransaction tx, string union) =>
        Convert.ToInt64(Scalar(db, tx, """
            SELECT count(*) FROM replay_union_members m JOIN replay_retained_media k ON k.clip_id=m.clip_id
            WHERE m.union_id=$id;
            """, ("$id", union))) != 0;

    private static List<ReplayStorageJournal.Move> PrepareRetainedReplayUndo(SqliteConnection db, SqliteTransaction tx,
        string union, string? predecessor, AppSettings settings)
    {
        var result = ReadStandardUnionResult(db, tx, union);
        var originals = new List<(string Id, MediaSource Media, bool KeptByPredecessor)>();
        using (var command = Command(db, tx, """
            SELECT m.clip_id,c.path,m.created_ticks,m.modified_ticks,m.bytes,m.file_id,
                EXISTS(SELECT 1 FROM replay_union_members p WHERE p.union_id=$previous AND p.clip_id=m.clip_id)
            FROM replay_union_members m JOIN clips c ON c.id=m.clip_id
            WHERE m.union_id=$id;
            """, ("$id", union), ("$previous", predecessor)))
        using (var reader = command.ExecuteReader())
            while (reader.Read()) originals.Add((reader.GetString(0), ReadSource(reader, 1), reader.GetBoolean(6)));

        var moves = new List<ReplayStorageJournal.Move>();
        RequireAllowed(result);
        RetainReplayMedia(db, tx, moves, union, result);
        foreach (var original in originals)
        {
            if (RetainedPath(db, tx, original.Id) is not { } stored)
                throw new LibraryConflictException("An original replay's retention record is unavailable.");
            (original.Media with { Path = stored }).Verify();
            if (!original.KeptByPredecessor)
            {
                RequireAllowed(original.Media);
                RestoreReplayMedia(db, tx, moves, original.Id, original.Media);
            }
        }
        if (predecessor != null)
        {
            var prior = ReadStandardUnionResult(db, tx, predecessor);
            RequireAllowed(prior);
            RestoreReplayMedia(db, tx, moves, predecessor, prior);
        }

        return moves;

        void RequireAllowed(MediaSource media)
        {
            if (!SavedRecordingFolders.ContainsMedia(settings, media.Path))
                throw new LibraryConflictException("An original recording folder is no longer in the library. The media is retained.");
        }
    }

    private static IDisposable HoldReplayPlacement(IReadOnlyList<ReplayStorageJournal.Move> moves, CancellationToken token)
    {
        var placed = MediaSource.HoldVerifiedReads(moves.Select(move => move.Source with { Path = move.Destination }), token);
        try
        {
            foreach (var move in moves)
            {
                token.ThrowIfCancellationRequested();
                if (LibraryFiles.InspectPath(move.Source.Path, false) != ClipAvailability.Missing)
                    throw new LibraryConflictException("A vacated replay path changed before commit.");
            }
            return placed;
        }
        catch
        {
            placed.Dispose();
            throw;
        }
    }

    private static MediaSource ReadStandardUnionResult(SqliteConnection db, SqliteTransaction tx, string union)
    {
        using var command = Command(db, tx, """
            SELECT u.result_path,u.result_created,u.result_modified,u.result_bytes,u.result_identity
            FROM replay_unions u JOIN clips c ON c.id=u.clip_id JOIN roots r ON r.id=c.root_id
            WHERE u.clip_id=$id AND u.result_path=u.media_path AND c.path=u.result_path
                AND c.hidden=0 AND r.availability=0 AND c.file_id=u.result_identity
                AND c.created_ticks=u.result_created AND c.modified_ticks=u.result_modified AND c.bytes=u.result_bytes;
            """, ("$id", union));
        using var reader = command.ExecuteReader();
        if (!reader.Read()) throw new LibraryConflictException("The combined replay changed.");
        return ReadSource(reader, 0);
    }

    internal Task<string> ReplayStorageDirectoryAsync(Guid clipId, CancellationToken token) =>
        Run(token, _ =>
        {
            using var db = _database.Open();
            var root = Scalar(db, null, """
                SELECT r.path FROM clips c JOIN roots r ON r.id=c.root_id
                WHERE c.id=$id AND r.availability=0;
                """, ("$id", Id(clipId))) as string
                ?? throw new LibraryConflictException("The Gallery location is unavailable.");
            var scope = CaptureGalleryReadScope();
            scope?.RequireCurrent();
            if (scope != null && !scope.AllowsRoot(root))
                throw new LibraryConflictException("The Gallery location is no longer included.");
            return ReplayStorageJournal.PrepareManagedDirectory(root);
        });

    internal bool ReplayStoragePending => NewReplayJournal().Pending;

    internal bool IsReplayPathReserved(string path)
    {
        using var db = _database.Open();
        return Scalar(db, null, "SELECT 1 FROM clips WHERE path_key=$path LIMIT 1;",
            ("$path", LibraryFiles.PathKey(path))) != null;
    }

    internal Task<string> NextCombinedReplayPathAsync(string folder, string stem, CancellationToken token) =>
        Run(token, cancellation =>
        {
            using var db = _database.Open();
            for (int ordinal = 1; ; ordinal++)
            {
                cancellation.ThrowIfCancellationRequested();
                string path = ClipNaming.Candidate(folder, stem, ".mp4", ordinal);
                var scope = CaptureGalleryReadScope();
                scope?.RequireCurrent();
                if (scope != null && !scope.AllowsPublic(path))
                    throw new LibraryConflictException("The Gallery location is no longer included.");
                // A missing clip of any kind keeps its path key, so its name stays
                // reserved even though nothing is on disk.
                if (!Path.Exists(path) && Scalar(db, null,
                    "SELECT 1 FROM clips WHERE path_key=$path LIMIT 1;",
                    ("$path", LibraryFiles.PathKey(path))) == null)
                    return path;
            }
        });

    internal Task<Dictionary<string, MediaSource>> ReadRetainedReplayInputsAsync(Guid predecessor, CancellationToken token) =>
        Run(token, _ =>
        {
            var journal = NewReplayJournal();
            var scope = CaptureGalleryReadScope();
            journal.RecoverIfPending(scope);
            using var db = _database.Open();
            using var command = Command(db, null, """
                SELECT c.path,k.retained_path,m.created_ticks,m.modified_ticks,m.bytes,m.file_id
                FROM replay_union_members m JOIN replay_unions u ON u.clip_id=m.union_id
                    JOIN clips c ON c.id=m.clip_id JOIN replay_retained_media k ON k.clip_id=c.id
                WHERE u.active=1 AND u.cleanup_started=0 AND u.clip_id=$id AND c.file_id=m.file_id AND c.created_ticks=m.created_ticks
                    AND c.modified_ticks=m.modified_ticks AND c.bytes=m.bytes;
                """, ("$id", Id(predecessor)));
            using var rows = command.ExecuteReader();
            var result = new Dictionary<string, MediaSource>(SavedRecordingFolders.Paths);
            while (rows.Read())
            {
                scope?.RequireCurrent();
                string path = rows.GetString(0);
                var retained = ReadSource(rows, 1);
                if (scope != null && (!scope.AllowsPublic(path) || !scope.AllowsDependency(retained.Path)))
                    throw new LibraryConflictException("A retained replay source is no longer included.");
                result.Add(path, retained);
            }
            return result;
        });

    private static string? RetainedPath(SqliteConnection db, SqliteTransaction tx, string clip) =>
        Scalar(db, tx, "SELECT retained_path FROM replay_retained_media WHERE clip_id=$id;",
            ("$id", clip)) as string;

    private static string ClipRoot(SqliteConnection db, SqliteTransaction tx, string clip) =>
        (string)Scalar(db, tx, "SELECT r.path FROM roots r JOIN clips c ON c.root_id=r.id WHERE c.id=$id;",
            ("$id", clip))!;

    private static void RetainReplayMedia(SqliteConnection db, SqliteTransaction tx,
        List<ReplayStorageJournal.Move> moves, string clip, MediaSource original)
    {
        if (RetainedPath(db, tx, clip) is { } retained)
        {
            (original with { Path = retained }).Verify();
            return;
        }
        string root = ClipRoot(db, tx, clip);
        string destination = ReplayStorageJournal.AllocateManaged(root, original.Path);
        Execute(db, tx, "INSERT INTO replay_retained_media VALUES($id,$path);", ("$id", clip), ("$path", destination));
        moves.Add(new(root, original, destination));
    }

    private static void RestoreReplayMedia(SqliteConnection db, SqliteTransaction tx,
        List<ReplayStorageJournal.Move> moves, string clip, MediaSource original)
    {
        if (RetainedPath(db, tx, clip) is not { } retained) return;
        if (LibraryFiles.InspectPath(original.Path, false) != ClipAvailability.Missing)
            throw new LibraryConflictException("An original filename is occupied or unavailable. The original is retained.");
        string key = LibraryFiles.PathKey(original.Path);
        // A scan may have seen a different occupant that has since been removed.
        // Retire its path binding only; its annotations and identity remain intact.
        Execute(db, tx, """
            UPDATE clips SET path_key=NULL,availability=1 WHERE id<>$id AND path_key=$key
                AND root_id=(SELECT root_id FROM clips WHERE id=$id);
            UPDATE clips SET path_key=$key,availability=0 WHERE id=$id;
            DELETE FROM replay_retained_media WHERE clip_id=$id;
            """, ("$id", clip), ("$key", key));
        moves.Add(new(ClipRoot(db, tx, clip), original with { Path = retained }, original.Path));
    }

    private static void RecoverReplayStorageAfterMutation(ReplayStorageJournal journal)
    {
        try { journal.RecoverOwnedIfPending(); }
        catch (Exception ex) when (LibraryFiles.IsAccessError(ex) ||
            ex is ExportException or LibraryConflictException or SqliteException or System.Text.Json.JsonException)
        {
            // Keep the flushed intent for restart/retry. Never delete a possible
            // recovery source, or report an already committed catalog as rolled back.
            Log.Failure(DiagnosticCategory.Library, "Replay storage recovery pending", ex);
        }
    }
}
