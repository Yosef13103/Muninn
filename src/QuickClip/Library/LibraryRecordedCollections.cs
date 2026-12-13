using System.Collections.Concurrent;
using Microsoft.Data.Sqlite;
using QuickClip.Discovery;
using QuickClip.Gallery;
using static QuickClip.Library.LibraryDatabase;

namespace QuickClip.Library;

internal sealed partial class LibraryIndex
{
    // Capture sidecar is a hint, not authority to create a collection. Deletion,
    // scope changes and stale choices safely resolve to no membership.
    private static void AssignImportedCollection(SqliteConnection connection, SqliteTransaction tx,
        string clipId, Guid collectionId)
    {
        Execute(connection, tx, """
            INSERT INTO clip_collections(clip_id,collection_id)
            SELECT c.id,d.id FROM clips c JOIN collections d ON d.id=$collection
            WHERE c.id=$clip AND c.game_id IS NOT NULL AND (d.game_id='' OR d.game_id=c.game_id)
            ON CONFLICT(clip_id) DO NOTHING;
            """, ("$clip", clipId), ("$collection", Id(collectionId)));
    }

    // Exact path repair for a save callback, or for a later reconcile when that
    // callback never ran. A filesystem watcher may have indexed the published
    // file before its sidecar became visible.
    // Never infer identity or reapply a selection to an edited/imported clip.
    internal Task<bool> RepairRecordedCollectionAsync(string path, CancellationToken token = default, Func<string,bool>? rootAllowed = null) =>
        Run(token, ct => RepairRecordedCollection(path, ct, rootAllowed, out _));

    // Sidecars already read that cannot apply to this occupant. A rewritten
    // sidecar or changed media misses the cache; read failures are never cached.
    private const int InapplicableSidecarCacheLimit = 4096;
    private readonly ConcurrentDictionary<string, (long Written, long Length, FileStamp Media)> _inapplicableSidecars = new();

    // Recovers only unchanged-by-the-user, unidentified rows seen by this scan.
    // One stat per such row; a sidecar is opened only when present and new.
    private int RepairLateRecordings(SqliteConnection connection, Guid rootId,
        IReadOnlyDictionary<string, Observation> seen, GalleryReadScope? readScope, CancellationToken token)
    {
        if (_legacyDetails == null) return 0;
        var candidates = new List<(string Key, string Path)>();
        try
        {
            using var command = Command(connection, null, """
                SELECT path_key,path FROM clips
                WHERE root_id=$root AND path_key IS NOT NULL AND availability=0 AND revision=0 AND hidden=0
                  AND game_id IS NULL AND session_id IS NULL AND legacy_metadata<>$imported;
                """, ("$root", Id(rootId)), ("$imported", (int)LegacyMetadataStatus.Imported));
            command.CommandTimeout = 1;
            using var reader = command.ExecuteReader();
            while (reader.Read())
                if (seen.ContainsKey(reader.GetString(0))) candidates.Add((reader.GetString(0), reader.GetString(1)));
        }
        catch (SqliteException ex) when (ex.SqliteErrorCode is 5 or 6)
        {
            Log.Event(DiagnosticCategory.Library, "Recorded metadata recovery deferred: database busy",
                DiagnosticSeverity.Warning, ex.SqliteErrorCode);
            return 0;
        }

        int repaired = 0;
        foreach (var (key, path) in candidates)
        {
            token.ThrowIfCancellationRequested();
            readScope?.RequireCurrent();
            try
            {
                var sidecar = new FileInfo(LegacyLibraryMetadata.FilePath(_legacyDetails, path));
                if (!sidecar.Exists) continue;
                var version = (sidecar.LastWriteTimeUtc.Ticks, sidecar.Length, seen[key].Stamp);
                if (_inapplicableSidecars.TryGetValue(key, out var known) && known == version) continue;
                if (RepairRecordedCollection(path, token, null, out bool inapplicable, scanRepair: true))
                    repaired++;
                else if (inapplicable)
                {
                    if (_inapplicableSidecars.Count >= InapplicableSidecarCacheLimit) _inapplicableSidecars.Clear();
                    _inapplicableSidecars[key] = version;
                }
            }
            catch (SqliteException ex) when (ex.SqliteErrorCode is 5 or 6)
            {
                // The base scan already committed. Keep its results and successful repairs visible.
                Log.Event(DiagnosticCategory.Library, "Recorded metadata recovery deferred: database busy",
                    DiagnosticSeverity.Warning, ex.SqliteErrorCode);
                break;
            }
            // The next reconcile retries; one unreadable clip must not fail the scan.
            catch (Exception ex) when (LibraryFiles.IsAccessError(ex) ||
                ex is InvalidDataException or System.Text.Json.JsonException or NotSupportedException)
            {
                Log.Failure(DiagnosticCategory.Library, "Could not recover recorded clip details", ex);
            }
        }
        return repaired;
    }

    private bool RepairRecordedCollection(string path, CancellationToken ct, Func<string,bool>? rootAllowed,
        out bool inapplicable, bool scanRepair = false)
    {
            inapplicable = false;
            if (!Path.IsPathFullyQualified(path) || ClipLibrary.IsMomentsPath(path) ||
                !LibraryFiles.EligibleFile(path) || LibraryFiles.InspectPath(path, false) != ClipAvailability.Available)
                return false;
            using var lease = LibraryFiles.OpenMedia(path);
            var stamp = LibraryFiles.ReadStamp(lease);
            if (stamp.Identity == null) return false;
            var read = LegacyLibraryMetadata.Read(_legacyDetails, path, stamp);
            var details = read.Details?.Normalize();
            if (details == null)
            {
                inapplicable = read.Status == LegacyMetadataStatus.StatMismatch;
                return false;
            }
            string? gameId = GameRecordingPolicy.IsId(details.GameId, 256) ? details.GameId : null;
            string? sessionId = details.RecordingSessionId is Guid session && session != Guid.Empty ? Id(session) : null;
            if (gameId == null && sessionId == null)
            {
                inapplicable = true;
                return false;
            }
            using var connection = _database.Open();
            if (scanRepair) connection.DefaultTimeout = 1;
            using var tx = connection.BeginTransaction(deferred: false);
            string id,root;
            using (var command = Command(connection, tx, """
                SELECT c.id,r.path FROM clips c JOIN roots r ON c.root_id=r.id
                WHERE c.path_key=$path AND c.file_id=$identity AND c.created_ticks=$created
                  AND c.modified_ticks=$modified AND c.bytes=$bytes AND c.availability=0 AND r.availability=0
                  AND c.revision=0 AND c.hidden=0 AND c.game_id IS NULL AND c.session_id IS NULL AND c.legacy_metadata<>$imported
                  AND NOT EXISTS(SELECT 1 FROM clip_collections cc WHERE cc.clip_id=c.id)
                  AND NOT EXISTS(SELECT 1 FROM clip_reference_collections cr WHERE cr.clip_id=c.id);
                """, ("$path", LibraryFiles.PathKey(path)), ("$identity", stamp.Identity),
                ("$created", stamp.Created), ("$modified", stamp.Modified), ("$bytes", stamp.Bytes),
                ("$imported", (int)LegacyMetadataStatus.Imported)))
            using (var row = command.ExecuteReader())
            {
                if (!row.Read()) return false;
                id=row.GetString(0);root=row.GetString(1);
                if (row.Read()) return false; // do not choose between ambiguous roots
            }
            if (rootAllowed?.Invoke(root)==false) return false;
            long? duration = details.RecordedDurationSeconds is double seconds ? TimeSpan.FromSeconds(seconds).Ticks : null;
            Execute(connection, tx, """
                UPDATE clips SET game_id=$game,session_id=$session,captured_ticks=$captured,captured_offset=$offset,
                    date_source=$dateSource,legacy_metadata=$imported,
                    game=$label,game_key=$labelKey,game_edited=1,
                    title=COALESCE($title,title),title_key=COALESCE($titleKey,title_key),
                    title_edited=CASE WHEN $title IS NULL THEN title_edited ELSE 1 END,
                    duration_ticks=COALESCE(duration_ticks,$duration),revision=revision+1 WHERE id=$id;
                """, ("$game", gameId), ("$session", sessionId), ("$id", id), ("$captured", details.CapturedAt.UtcTicks),
                ("$label", details.Game), ("$labelKey", LibraryFiles.TextKey(details.Game)),
                ("$title", details.Title), ("$titleKey", details.Title==null?null:LibraryFiles.TextKey(details.Title)),
                ("$offset", (int)details.CapturedAt.Offset.TotalMinutes), ("$dateSource", (int)CaptureDateSource.LegacyDetails),
                ("$imported", (int)LegacyMetadataStatus.Imported), ("$duration", duration));
            if (details.RecordedCollectionId is Guid selected && selected != Guid.Empty)
                AssignImportedCollection(connection, tx, id, selected);
            var bound = Scalar(connection, tx, "SELECT duration_ticks FROM clips WHERE id=$id;", ("$id", id)) as long?;
            WriteGalleryAnnotations(connection, tx, id, details, bound);
            ct.ThrowIfCancellationRequested();
            tx.Commit();
            return true;
    }
}
