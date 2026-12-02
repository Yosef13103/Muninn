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

    // Exact path repair only for a fresh save callback. A filesystem watcher
    // may have indexed the published file before its sidecar became visible.
    // Never infer identity or reapply a selection to an edited/imported clip.
    internal Task<bool> RepairRecordedCollectionAsync(string path, CancellationToken token = default, Func<string,bool>? rootAllowed = null) =>
        Run(token, ct =>
        {
            if (!Path.IsPathFullyQualified(path) || ClipLibrary.IsMomentsPath(path) ||
                !LibraryFiles.EligibleFile(path) || LibraryFiles.InspectPath(path, false) != ClipAvailability.Available)
                return false;
            using var lease = LibraryFiles.OpenMedia(path);
            var stamp = LibraryFiles.ReadStamp(lease);
            if (stamp.Identity == null) return false;
            var details = LegacyLibraryMetadata.Read(_legacyDetails, path, stamp).Details?.Normalize();
            if (details == null) return false;
            string? gameId = GameRecordingPolicy.IsId(details.GameId, 256) ? details.GameId : null;
            string? sessionId = details.RecordingSessionId is Guid session && session != Guid.Empty ? Id(session) : null;
            if (gameId == null && sessionId == null) return false;
            using var connection = _database.Open();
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
        });
}
