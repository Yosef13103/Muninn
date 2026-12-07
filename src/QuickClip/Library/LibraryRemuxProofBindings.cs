using System.Text.Json;
using QuickClip.Media;
using QuickClip.Recording;
using QuickClip.Gallery;
using static QuickClip.Library.LibraryDatabase;

namespace QuickClip.Library;

internal sealed partial class LibraryIndex
{
    // Read only a committed binding from the same transaction that replaced the public row.
    // Never substitute the MP4 for the authoritative packet source. The union
    // packer may defer hashes until it verifies the exact pinned inputs.
    internal sealed record RemuxProofBinding(Guid ClipId, Guid SourceId, MediaSource Output,
        MediaSource Retained, MediaRemuxProof.Receipt Receipt)
    {
        internal MediaSource Original => Receipt.Original;
    }

    internal Task<RemuxProofBinding[]> ReadRemuxProofBindingsAsync(IEnumerable<string> paths, Guid? predecessor,
        CancellationToken token, bool deferHashVerification = false, GalleryReadScope? readScope = null,
        Func<string,bool>? isPrivateProof = null) => Run(token, cancellation =>
    {
        var scope = readScope ?? _galleryReadScope?.Invoke();
        scope?.RequireCurrent();
        NewReplayJournal().RecoverIfPending(scope);
        using var db = _database.Open();
        var result = new List<RemuxProofBinding>();
        using var query = Command(db, null, """
            SELECT m.clip_id,b.source_id,m.original_path,m.retained_path,m.original_stamp,m.original_sha256,
                m.output_path,m.output_stamp,m.output_sha256,b.receipt,k.retained_path,r.path,
                c.created_ticks,c.modified_ticks,c.bytes,c.file_id,
                CASE WHEN k.clip_id IS NULL THEN 1 ELSE EXISTS(
                    SELECT 1 FROM replay_union_members p JOIN replay_unions u ON u.clip_id=p.union_id
                    WHERE u.active=1 AND u.clip_id=$previous AND p.clip_id=c.id
                      AND p.file_id=c.file_id AND p.created_ticks=c.created_ticks
                      AND p.modified_ticks=c.modified_ticks AND p.bytes=c.bytes) END
            FROM remux_retained_media m JOIN remux_proof_bindings b ON b.operation_id=m.operation_id
                JOIN clips c ON c.id=m.clip_id JOIN roots r ON r.id=c.root_id
                LEFT JOIN replay_retained_media k ON k.clip_id=c.id
            WHERE c.path=m.output_path AND c.hidden=0 AND c.availability=0 AND r.availability=0
              AND NOT EXISTS(SELECT 1 FROM remux_restores s WHERE s.operation_id=m.operation_id)
              AND (m.original_path COLLATE NOCASE IN (SELECT value FROM json_each($paths))
                   OR m.output_path COLLATE NOCASE IN (SELECT value FROM json_each($paths)));
            """, ("$paths", JsonSerializer.Serialize(paths.Distinct(SavedRecordingFolders.Paths))), ("$previous", predecessor?.ToString("N")));
        // Validate both visible/retained output and original/proof against recorded stamps and hashes.
        // A missing or changed binding is not evidence of overlap.
        using var rows = query.ExecuteReader();
        while (rows.Read())
        {
            cancellation.ThrowIfCancellationRequested();
            if (!rows.GetBoolean(16)) continue;
            try
            {
                var receipt = JsonSerializer.Deserialize<MediaRemuxProof.Receipt>(rows.GetString(9));
                if (receipt == null) continue;
                var original = new MediaSource(rows.GetString(2), JsonSerializer.Deserialize<FileStamp>(rows.GetString(4)));
                var output = new MediaSource(rows.GetString(6), JsonSerializer.Deserialize<FileStamp>(rows.GetString(7)));
                var retained = original with { Path = rows.GetString(3) };
                var physicalOutput = output with { Path = ReadText(rows, 10) ?? output.Path };
                string root = rows.GetString(11);
                scope?.RequireCurrent();
                if (scope != null && (!scope.AllowsPublic(root, output.Path) ||
                    !scope.AllowsPublic(root, original.Path) || !scope.AllowsDependency(retained.Path) ||
                    !scope.AllowsDependency(physicalOutput.Path) ||
                    (!scope.AllowsDependency(receipt.Proof.Path) &&
                     !(isPrivateProof ?? FolderMoveCatalog.IsPrivateProof)(receipt.Proof.Path)))) continue;
                if (output.Stamp != new FileStamp(rows.GetInt64(12),rows.GetInt64(13),rows.GetInt64(14),ReadText(rows,15)) ||
                    receipt.Original != original || receipt.OriginalSha256 != rows.GetString(5) ||
                    receipt.StageSha256 != rows.GetString(8) ||
                    !SavedRecordingFolders.Paths.Equals(output.Path, Path.ChangeExtension(original.Path, ".mp4")) ||
                    !LibraryFiles.Within(output.Path, root) ||
                    !ReplayStorageJournal.IsRecordedRetentionPath(root, retained.Path) ||
                    (physicalOutput.Path != output.Path && !ClipLibrary.IsRetainedReplayPath(physicalOutput.Path)))
                    continue;
                if (!deferHashVerification)
                {
                    using var kept = retained.OpenVerified(sequential: true);
                    using var proof = receipt.Proof.OpenVerified(sequential: true);
                    using var published = physicalOutput.OpenVerified(sequential: true);
                    if (LibraryFiles.HashMedia(kept,cancellation) != receipt.OriginalSha256 ||
                        LibraryFiles.HashMedia(proof,cancellation) != receipt.ProofSha256 ||
                        LibraryFiles.HashMedia(published,cancellation) != receipt.StageSha256) continue;
                }
                result.Add(new(Guid.ParseExact(rows.GetString(0),"N"),Guid.ParseExact(rows.GetString(1),"N"),output,retained,receipt));
            }
            catch (Exception ex) when (RemuxFailure(ex) || ex is JsonException or ArgumentException or FormatException) { }
        }
        scope?.RequireCurrent();
        return result.ToArray();
    });
}
