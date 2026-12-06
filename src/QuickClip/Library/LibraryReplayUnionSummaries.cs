using static QuickClip.Library.LibraryDatabase;

namespace QuickClip.Library;

internal sealed partial class LibraryIndex
{
    internal sealed record CombinedMember(Guid Id,string Title,DateTimeOffset CapturedAt,double? Duration);
    /// <summary>An active combination whose visible result still matches the published file stamp.</summary>
    internal sealed record CombinedSummary(Guid ResultId,DateTime PublishedUtc,string Title,string Game,
        double? Duration,CombinedMember[] Members, bool UndoAvailable = true, bool CleanupSupported = false,
        bool CleanupStarted = false, bool CleanupComplete = false);

    /// <summary>Read-only presentation query. Member counts come from the published membership rows,
    /// never from names, durations or timestamps.</summary>
    internal Task<CombinedSummary[]> ReadCombinedSummariesAsync(CancellationToken token, GalleryReadScope? readScope = null) =>
        Run(token, cancellation =>
        {
            var scope = readScope ?? _galleryReadScope?.Invoke();
            scope?.RequireCurrent();
            if (scope != null) NewReplayJournal().RecoverIfPending(scope);
            using var db = _database.Open();
            using var tx = db.BeginTransaction(deferred: true);
            var visible = scope == null ? null : ReadAvailableReplayUnions(db,tx,cancellation,scope).ToHashSet(StringComparer.Ordinal);
            using var command = Command(db, tx, """
                SELECT u.clip_id,u.published_ticks,c.title,c.game,c.duration_ticks,
                    o.id,o.title,o.captured_ticks,o.captured_offset,o.duration_ticks,
                    u.cleanup_started,u.cleanup_complete,u.result_path=u.media_path,
                    EXISTS(SELECT 1 FROM edit_drafts d WHERE d.file_id=c.file_id AND d.created_ticks=c.created_ticks
                        AND d.modified_ticks=c.modified_ticks AND d.bytes=c.bytes),ro.path,o.path
                FROM replay_unions u JOIN clips c ON c.id=u.clip_id JOIN roots r ON r.id=c.root_id
                JOIN replay_union_members m ON m.union_id=u.clip_id JOIN clips o ON o.id=m.clip_id
                JOIN roots ro ON ro.id=o.root_id
                WHERE u.active=1 AND c.hidden=0 AND c.availability=0 AND r.availability=0
                    AND c.path=u.result_path AND c.file_id=u.result_identity AND c.created_ticks=u.result_created
                    AND c.modified_ticks=u.result_modified AND c.bytes=u.result_bytes
                ORDER BY u.published_ticks DESC,u.clip_id,o.captured_ticks,o.id;
                """);
            using var reader = command.ExecuteReader();
            var result = new List<CombinedSummary>();
            var members = new List<CombinedMember>();
            string? current = null;
            CombinedSummary? head = null;
            bool allowed = true;
            double? Seconds(int column) => reader.IsDBNull(column) ? null : TimeSpan.FromTicks(reader.GetInt64(column)).TotalSeconds;
            void Flush()
            {
                if (head != null && allowed) result.Add(head with { Members = members.ToArray() });
                members.Clear();
            }
            while (reader.Read())
            {
                cancellation.ThrowIfCancellationRequested();
                string id = reader.GetString(0);
                if (id != current)
                {
                    Flush();
                    current = id;
                    allowed = visible == null || visible.Contains(id);
                    head = new(Guid.Parse(id), new DateTime(reader.GetInt64(1), DateTimeKind.Utc),
                        reader.GetString(2), reader.GetString(3), Seconds(4), [], !reader.GetBoolean(10) && !reader.GetBoolean(13),
                        reader.GetBoolean(12), reader.GetBoolean(10), reader.GetBoolean(11));
                }
                // Never expose member metadata from a removed or excluded source.
                // Suppress the complete review rather than advertise partial membership/Undo.
                scope?.RequireCurrent();
                if (scope != null && !scope.AllowsPublic(reader.GetString(14), reader.GetString(15))) allowed = false;
                if (allowed)
                    members.Add(new(Guid.Parse(reader.GetString(5)), reader.GetString(6), ReadDate(reader, 7, 8), Seconds(9)));
            }
            Flush();
            scope?.RequireCurrent();
            return result.ToArray();
        });
}
