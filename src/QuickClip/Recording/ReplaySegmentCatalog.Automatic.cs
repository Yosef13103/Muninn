using System.Text.Json;
using QuickClip.Gallery;
using QuickClip.Library;
using QuickClip.Media;

namespace QuickClip.Recording;

internal sealed record ReplayPolicy(Guid SaveId, string Root, int Limit, bool Desktop, long FirstUs = 0, Guid Process = default)
{
    internal static readonly Guid CurrentProcess = Guid.NewGuid();
}

internal sealed partial class ReplaySegmentCatalog
{
    // A ticket contains no media or mutable clip metadata. Only the recording receipt creates
    // work. On recovery the current root, exact occupant, session and packet proofs must agree.
    internal sealed record PendingReplay(Guid Session, MediaSource Media, ReplayPolicy Policy, Guid? ArchiveId);

    internal void Remember(ReplaySaveReceipt receipt)
    {
        if (receipt.FollowUp is not { } policy || receipt.PublishedMedia is not { Stamp.Identity: not null } media ||
            receipt.SessionId == Guid.Empty || receipt.PublishedDetails?.RecordingSessionId != receipt.SessionId ||
            policy.SaveId == Guid.Empty || receipt.Path != media.Path) return;
        lock (_gate)
        {
            using var db = Open();
            using var insert = Command(db, null, """
                INSERT INTO automatic_replays(save_id,session,media,policy,archive_id)
                VALUES($id,$session,$media,$policy,$archive) ON CONFLICT(save_id) DO NOTHING;
                """, ("$id", policy.SaveId.ToString("N")), ("$session", receipt.SessionId.ToString("N")),
                ("$media", JsonSerializer.Serialize(media)), ("$policy", JsonSerializer.Serialize(policy)),
                ("$archive", (object?)receipt.ArchiveJobId?.ToString("N") ?? DBNull.Value));
            insert.ExecuteNonQuery();
        }
    }

    internal List<PendingReplay> PendingReplays()
    {
        List<PendingReplay> result = [];
        lock (_gate)
        {
            if (!File.Exists(_database)) return result;
            using var db = Open();
            using var command = Command(db, null, "SELECT session,media,policy,archive_id FROM automatic_replays ORDER BY rowid;");
            using var reader = command.ExecuteReader();
            while (reader.Read())
                result.Add(new(Guid.ParseExact(reader.GetString(0), "N"),
                    JsonSerializer.Deserialize<MediaSource>(reader.GetString(1))!,
                    JsonSerializer.Deserialize<ReplayPolicy>(reader.GetString(2))!,
                    reader.IsDBNull(3) ? null : Guid.ParseExact(reader.GetString(3), "N")));
        }
        return result;
    }

    internal bool ArchivePending(MediaSource media)
    {
        lock (_gate)
        {
            if (!File.Exists(_database)) return false;
            using var db = Open();
            using var command = Command(db, null, "SELECT archive_id FROM automatic_replays WHERE media=$media;",
                ("$media", JsonSerializer.Serialize(media)));
            if (command.ExecuteScalar() is not string value) return false;
            var id = Guid.ParseExact(value, "N");
            return LibraryFiles.InspectPath(Path.Combine(_archiveRoot, "jobs", $"{id:N}.json"),
                directory: false) != ClipAvailability.Missing;
        }
    }

    internal void CompleteAutomatic(IEnumerable<MediaSource> media)
    {
        // The library transaction is authoritative. A ticket cleanup failure must not
        // report a committed publication as failed. Recovery checks that transaction.
        try { DeleteTickets(media); }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        { Log.Failure(DiagnosticCategory.Library, "Committed replay queue cleanup deferred", ex); }
    }

    private void DeleteTickets(IEnumerable<MediaSource> media)
    {
        lock (_gate)
        {
            if (!File.Exists(_database)) return;
            using var db = Open();
            using var cmd = Command(db, null,
                "DELETE FROM automatic_replays WHERE media IN (SELECT value FROM json_each($media));",
                ("$media", JsonSerializer.Serialize(media.Select(item => JsonSerializer.Serialize(item)))));
            cmd.ExecuteNonQuery();
        }
    }
}
