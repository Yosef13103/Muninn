using Microsoft.Data.Sqlite;
using QuickClip.Media;
using QuickClip.NativeUi;
using QuickClip.Recording;
using static QuickClip.Library.LibraryDatabase;

namespace QuickClip.Library;

internal sealed partial class LibraryIndex
{
    internal sealed record OriginalCleanup(int Deleted, long FileBytes, long AllocatedBytes, int AlreadyMissing, bool Complete);
    private sealed record CleanupSource(string Id, string Root, string PublicPath, MediaSource Media);

    internal Task<OriginalCleanup> PurgeCombinedOriginalsAsync(Guid resultId, AppSettings settings, bool confirmed,
        CancellationToken token, DateTime? automaticUtc = null, Action? afterIntent = null) =>
        RunReplayStorageChange(token, (journal, cancellation) =>
        {
            if (!confirmed && automaticUtc == null)
                throw new LibraryConflictException("Confirm permanent deletion of the retained originals.");
            string id = Id(resultId);
            using var db = _database.Open();
            using var tx = db.BeginTransaction(deferred: false);
            var scope=CaptureGalleryReadScope() ?? GalleryReadScope.ForSettings(settings,()=>settings);
            journal.Recover(db, tx, scope);
            bool started, complete, eligible;
            long published;
            string? predecessor;
            using (var query = Command(db, tx, """
                SELECT cleanup_started,cleanup_complete,cleanup_eligible,published_ticks,predecessor_id
                FROM replay_unions WHERE clip_id=$id AND active=1 AND result_path=media_path;
                """, ("$id", id)))
            using (var row = query.ExecuteReader())
            {
                if (!row.Read()) throw new LibraryConflictException("Only a self-contained active combination can be cleaned.");
                started = row.GetBoolean(0); complete = row.GetBoolean(1); eligible = row.GetBoolean(2);
                published = row.GetInt64(3); predecessor = ReadText(row, 4);
            }
            if (complete) return new OriginalCleanup(0, 0, 0, 0, true);
            if (automaticUtc is DateTime now && (!eligible || settings.CombinedOriginalRetentionDays < 0 ||
                now.Ticks - published < TimeSpan.FromDays(settings.CombinedOriginalRetentionDays).Ticks))
                return new OriginalCleanup(0, 0, 0, 0, false);
            var result = ReadStandardUnionResult(db, tx, id);
            if (!scope.AllowsPublic(result.Path) || !SavedRecordingFolders.ContainsMedia(settings, result.Path) ||
                !NativePreviewGate.PermitsPath(result.Path, false))
                throw new LibraryConflictException("The result is outside the admitted library.");
            var sources = new List<CleanupSource>();
            using (var query = Command(db, tx, """
                SELECT m.clip_id,r.path,c.path,k.retained_path,m.created_ticks,m.modified_ticks,m.bytes,m.file_id
                FROM replay_union_members m JOIN clips c ON c.id=m.clip_id JOIN roots r ON r.id=c.root_id
                LEFT JOIN replay_retained_media k ON k.clip_id=c.id
                WHERE m.union_id=$id AND c.file_id=m.file_id AND c.created_ticks=m.created_ticks
                  AND c.modified_ticks=m.modified_ticks AND c.bytes=m.bytes AND r.availability=0;
                """, ("$id", id)))
            using (var rows = query.ExecuteReader())
                while (rows.Read())
                {
                    if (rows.IsDBNull(3)) throw new LibraryConflictException("An original is not in managed retention.");
                    sources.Add(new(rows.GetString(0), rows.GetString(1), rows.GetString(2), ReadSource(rows, 3)));
                }
            if (sources.Count < 2 || sources.Count != Convert.ToInt32(Scalar(db, tx,
                "SELECT count(*) FROM replay_union_members WHERE union_id=$id;", ("$id", id))))
                throw new LibraryConflictException("Original membership changed.");
            var visited = new HashSet<string> { id };
            while (predecessor != null)
            {
                if (!visited.Add(predecessor) || visited.Count > ReplayOverlap.MaxClips)
                    throw new LibraryConflictException("Invalid combination history.");
                var prior = ReadStandardUnionResult(db, tx, predecessor);
                string stored = RetainedPath(db, tx, predecessor)
                    ?? throw new LibraryConflictException("Predecessor retention is unavailable.");
                sources.Add(new(predecessor, ClipRoot(db, tx, predecessor), prior.Path, prior with { Path = stored }));
                predecessor = Scalar(db, tx, "SELECT predecessor_id FROM replay_unions WHERE clip_id=$id AND active=0;",
                    ("$id", predecessor)) as string;
            }
            foreach (var source in sources)
            {
                cancellation.ThrowIfCancellationRequested();
                scope.RequireCurrent();
                if (!scope.AllowsPublic(source.Root,source.PublicPath) || !scope.AllowsDependency(source.Media.Path) ||
                    !SavedRecordingFolders.ContainsMedia(settings, source.PublicPath) ||
                    !NativePreviewGate.PermitsPath(source.Media.Path, false, allowMissing: true) ||
                    !ReplayStorageJournal.IsRecordedRetentionPath(source.Root, source.Media.Path) ||
                    source.Media.Stamp.Identity == result.Stamp.Identity ||
                    sources.Count(s => s.Media.Stamp.Identity == source.Media.Stamp.Identity) != 1)
                    throw new LibraryConflictException("A retained source is not independently owned.");
                if (Referenced(source, tx)) throw new LibraryConflictException("A retained source is still referenced.");
                ReplayStorageJournal.RequireManagedDestination(source.Root, source.Media.Path);
            }
            bool Referenced(CleanupSource source, SqliteTransaction transaction) => Convert.ToInt64(Scalar(db, transaction, """
                    SELECT (SELECT count(*) FROM clips WHERE file_id=$identity AND id<>$clip)
                      + (SELECT count(*) FROM replay_union_members m JOIN replay_unions u ON u.clip_id=m.union_id
                         WHERE u.active=1 AND u.clip_id<>$id AND m.file_id=$identity)
                      + (SELECT count(*) FROM replay_unions WHERE active=1 AND
                         (result_identity=$identity OR media_identity=$identity))
                      + (SELECT count(*) FROM edit_drafts WHERE file_id=$identity)
                      + (SELECT count(*) FROM remux_retained_media WHERE retained_path=$path COLLATE NOCASE)
                      + (SELECT count(*) FROM remux_restores WHERE output_retained_path=$path COLLATE NOCASE);
                    """, ("$identity", source.Media.Stamp.Identity), ("$clip", source.Id),
                    ("$id", id), ("$path", source.Media.Path))) != 0;
            using var visibility = MediaOwnership.Current.TryReserveVisibility(sources.Select(s => s.Media)
                .Concat(sources.Select(s => new MediaSource(s.PublicPath, default))).Append(result))
                ?? throw new LibraryConflictException("The combination or its originals are in use.");
            using var resultRead = result.OpenVerified();
            foreach (var source in sources)
            {
                var state = LibraryFiles.InspectPath(source.Media.Path, false);
                if (started && state == ClipAvailability.Missing) continue;
                using var read = source.Media.OpenVerified();
                if (!LibraryFiles.HasSingleLink(read))
                    throw new LibraryConflictException("A retained source has other file links.");
            }
            cancellation.ThrowIfCancellationRequested();
            scope.RequireCurrent();
            // Durable irreversible intent precedes the first unlink. Undo/extension
            // cannot race it. Retained bindings remain tombstones even after deletion.
            Execute(db, tx, "UPDATE replay_unions SET cleanup_started=1 WHERE clip_id=$id;", ("$id", id));
            tx.Commit();
            afterIntent?.Invoke();
            using var finish = db.BeginTransaction(deferred: false);
            int deleted = 0, missing = 0;
            long bytes = 0, allocated = 0;
            bool all = true;
            foreach (var source in sources)
            {
                if (LibraryFiles.InspectPath(source.Media.Path, false) == ClipAvailability.Missing)
                {
                    missing++;
                    continue; // interrupted/missing bytes never credited as newly reclaimed
                }
                try
                {
                    if (!Referenced(source, finish) &&
                        SavedRecordingFolders.Paths.Equals(RetainedPath(db, finish, source.Id), source.Media.Path) &&
                        LibraryFiles.DeleteRetainedReplayVerified(source.Root, source.Media.Path, source.Media.Stamp) is long freed)
                    {
                        deleted++; bytes += source.Media.Stamp.Bytes; allocated += freed;
                    }
                    else all = false;
                }
                catch (Exception ex) when (LibraryFiles.IsAccessError(ex) || ex is InvalidDataException)
                { all = false; }
            }
            if (all) Execute(db, finish, "UPDATE replay_unions SET cleanup_complete=1 WHERE clip_id=$id;", ("$id", id));
            finish.Commit();
            return new OriginalCleanup(deleted, bytes, allocated, missing, all);
        });

    internal async Task CleanupDueReplayOriginalsAsync(AppSettings settings, DateTime utcNow, CancellationToken token,
        Guid? session = null, Guid? result = null)
    {
        if (settings.CombinedOriginalRetentionDays < 0 || !settings.EnableLibraryIndex) return;
        var ids = await Run(token, _ =>
        {
            using var db = _database.Open();
            using var query = Command(db, null, """
                SELECT u.clip_id FROM replay_unions u JOIN clips c ON c.id=u.clip_id
                WHERE u.active=1 AND u.cleanup_eligible=1 AND u.cleanup_complete=0
                  AND u.published_ticks<=$due AND ($session IS NULL OR c.session_id=$session)
                  AND ($result IS NULL OR u.clip_id=$result)
                ORDER BY u.published_ticks LIMIT 32;
                """, ("$due", utcNow.AddDays(-settings.CombinedOriginalRetentionDays).Ticks),
                ("$session", session?.ToString("N")), ("$result", result?.ToString("N")));
            using var rows = query.ExecuteReader();
            var found = new List<Guid>();
            while (rows.Read()) found.Add(Guid.ParseExact(rows.GetString(0), "N"));
            return found.ToArray();
        }).ConfigureAwait(false);
        foreach (var id in ids)
        {
            token.ThrowIfCancellationRequested();
            try { await PurgeCombinedOriginalsAsync(id, settings, false, token, utcNow).ConfigureAwait(false); }
            catch (Exception ex) when (ex is LibraryConflictException or ExportException or InvalidDataException or SqliteException ||
                LibraryFiles.IsAccessError(ex)) { Log.Failure(DiagnosticCategory.Library, "Combined original cleanup deferred", ex); }
        }
    }
}
