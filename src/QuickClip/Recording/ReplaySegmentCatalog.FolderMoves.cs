using QuickClip.Library;
using QuickClip.Media;

namespace QuickClip.Recording;

internal sealed partial class ReplaySegmentCatalog
{
    // Caller holds the catalog gate while planning and committing the library move.
    // The source ID and every timeline selection remain unchanged. Only the verified
    // public MKV path can be rebound; private packet proofs remain in place.
    internal Guid? PlanFolderMove(MediaSource source, string destination) =>
        PlanFolderMove(source, destination, out _, allowSibling: false);

    internal Guid? PlanFolderMove(MediaSource source, string destination, out MediaSource? sibling, bool allowSibling = true)
    {
        sibling = null;
        lock (_gate)
        {
            using var db = Open();
            using var query = Command(db, null, """
                SELECT s.id,s.path,s.file_identity,s.created_ticks,s.modified_ticks,s.bytes,
                    p.path,p.file_identity,p.created_ticks,p.modified_ticks,p.bytes
                FROM sources s LEFT JOIN packet_proofs p ON p.source_id=s.id
                WHERE s.path=$source OR s.path=$dest OR s.file_identity=$identity;
                """, ("$source", source.Path), ("$dest", destination), ("$identity", source.Stamp.Identity!));
            using var rows = query.ExecuteReader();
            if (!rows.Read()) return null;
            if (!SavedRecordingFolders.Paths.Equals(rows.GetString(1), source.Path) ||
                source.Stamp != new FileStamp(rows.GetInt64(3), rows.GetInt64(4), rows.GetInt64(5), rows.GetString(2)))
                throw new LibraryConflictException("A replay source path or identity conflicts with the move.");
            Guid id = Guid.ParseExact(rows.GetString(0), "N");
            if (!rows.IsDBNull(6))
            {
                var proof = new MediaSource(rows.GetString(6), new(rows.GetInt64(8), rows.GetInt64(9), rows.GetInt64(10), rows.GetString(7)));
                if (!IsPrivateProof(proof.Path))
                {
                    if (!allowSibling || !Path.GetExtension(source.Path).Equals(".mkv", StringComparison.OrdinalIgnoreCase) ||
                        !SavedRecordingFolders.Paths.Equals(proof.Path, SharedReplayStore.ProofPath(source.Path)) ||
                        proof.Stamp.Identity == null || proof.Stamp.Identity == source.Stamp.Identity)
                        throw new LibraryConflictException("The replay proof cannot be safely relocated.");
                    using var handle = proof.OpenVerified();
                    if (!LibraryFiles.HasSingleLink(handle)) throw new LibraryConflictException("The replay proof has another hard link.");
                    sibling = proof;
                }
                else proof.Verify();
            }
            if (rows.Read()) throw new LibraryConflictException("More than one replay source matches this media.");
            return id;
        }
    }

    internal void VerifyUncommittedFolderProof(Guid id, MediaSource proof)
    {
        lock (_gate)
        {
            using var db = Open();
            RequireFolderProofBinding(db, null, id, proof, proof.Path, false);
        }
    }

    private static void RequireFolderProofBinding(Microsoft.Data.Sqlite.SqliteConnection db,
        Microsoft.Data.Sqlite.SqliteTransaction? tx, Guid id, MediaSource proof, string next, bool committed)
    {
        using var query = Command(db, tx, """
            SELECT path,file_identity,created_ticks,modified_ticks,bytes FROM packet_proofs WHERE source_id=$id;
            """, ("$id", id.ToString("N")));
        using var row = query.ExecuteReader();
        if (!row.Read() ||
            (!SavedRecordingFolders.Paths.Equals(row.GetString(0), proof.Path) &&
             !(committed && SavedRecordingFolders.Paths.Equals(row.GetString(0), next))) ||
            proof.Stamp != new FileStamp(row.GetInt64(2), row.GetInt64(3), row.GetInt64(4), row.GetString(1)) || row.Read())
            throw new LibraryConflictException("Legacy replay proof binding changed; recovery requires review.");
    }

    // Idempotent completion after the library's durable commit decision. The
    // receipt remains until every verified path has been rebound and metadata
    // saved. Uncommitted library moves never change this catalog.
    internal void FinishFolderMoves(IReadOnlyList<(Guid? Id, MediaSource Source, string Destination, string? Physical, MediaSource? LegacyProof)> moves)
    {
        lock (_gate)
        {
            using var db = Open();
            using var tx = db.BeginTransaction();
            foreach (var move in moves)
            {
                var final = move.Source with { Path = move.Physical ?? move.Destination };
                using var read = final.OpenVerified();
                using var query = Command(db, tx, """
                    SELECT id,path,file_identity,created_ticks,modified_ticks,bytes FROM sources
                    WHERE path=$source OR path=$dest OR file_identity=$identity;
                    """, ("$source", move.Source.Path), ("$dest", move.Destination), ("$identity", move.Source.Stamp.Identity!));
                using var rows = query.ExecuteReader();
                if (move.Id == null)
                {
                    if (rows.Read()) throw new LibraryConflictException("Unexpected replay source during folder move recovery.");
                    continue;
                }
                if (!rows.Read() || rows.GetString(0) != move.Id.Value.ToString("N") ||
                    (!SavedRecordingFolders.Paths.Equals(rows.GetString(1), move.Source.Path) &&
                     !SavedRecordingFolders.Paths.Equals(rows.GetString(1), move.Destination)) ||
                    move.Source.Stamp != new FileStamp(rows.GetInt64(3), rows.GetInt64(4), rows.GetInt64(5), rows.GetString(2)) || rows.Read())
                    throw new LibraryConflictException("Replay source changed during folder move recovery.");
                rows.Close();
                if (move.LegacyProof is { } proof)
                {
                    string next = SharedReplayStore.ProofPath(move.Destination);
                    using var proofRead = (proof with { Path = next }).OpenVerified();
                    if (!LibraryFiles.HasSingleLink(proofRead)) throw new LibraryConflictException("The relocated proof has another hard link.");
                    RequireFolderProofBinding(db, tx, move.Id.Value, proof, next, true);
                    using var updateProof = Command(db, tx, "UPDATE packet_proofs SET path=$dest WHERE source_id=$id;",
                        ("$dest", next), ("$id", move.Id.Value.ToString("N")));
                    if (updateProof.ExecuteNonQuery() != 1) throw new LibraryConflictException("Replay proof disappeared.");
                }
                using var update = Command(db, tx, "UPDATE sources SET path=$dest WHERE id=$id;",
                    ("$dest", move.Destination), ("$id", move.Id.Value.ToString("N")));
                if (update.ExecuteNonQuery() != 1) throw new LibraryConflictException("Replay source disappeared.");
            }
            tx.Commit();
        }
    }
}
