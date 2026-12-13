using System.Text.Json;
using Microsoft.Data.Sqlite;
using QuickClip.Gallery;
using QuickClip.Media;
using QuickClip.NativeUi;
using QuickClip.Recording;
using static QuickClip.Library.LibraryDatabase;

namespace QuickClip.Library;

internal sealed partial class LibraryIndex
{
    private static void ValidateFolderUnion(SqliteConnection db, SqliteTransaction tx, Guid id, MediaSource source, GalleryReadScope scope)
    {
        using var cmd = Command(db,tx,"""
            SELECT media_path,media_created,media_modified,media_bytes,media_identity
            FROM replay_unions WHERE clip_id=$id AND active=1;
            """,("$id",Id(id)));
        using var row = cmd.ExecuteReader();
        if (!row.Read()) return;
        var media = ReadSource(row,0);
        scope.RequireCurrent();
        if (!scope.AllowsDependency(media.Path))
            throw new LibraryConflictException("The combined replay backing source is no longer included.");
        if (SavedRecordingFolders.Paths.Equals(media.Path,source.Path))
        {
            if (media.Stamp != source.Stamp) throw new LibraryConflictException("Combined replay identity changed.");
        }
        else
        {
            if (!SharedReplayManifest.IsManifest(source.Path) || !SharedReplayManifest.Read(source.Path).IsCombined)
                throw new LibraryConflictException("Combined replay backing path changed.");
            media.Verify();
        }
    }

    private RemuxFolderBinding? PlanRemuxFolderBinding(SqliteConnection db, SqliteTransaction tx, Guid id,
        MediaSource source, string destination, LibraryRoot root, AppSettings settings, CancellationToken ct)
    {
        // Restored receipts are immutable history; only the currently published MP4
        // has a live original/restore binding to relocate.
        using var cmd = Command(db,tx,"""
            SELECT m.operation_id,m.original_path,m.retained_path,m.original_stamp,m.original_sha256,
                m.output_path,m.output_stamp,m.output_sha256,b.source_id,b.receipt
            FROM remux_retained_media m LEFT JOIN remux_proof_bindings b ON b.operation_id=m.operation_id
            WHERE m.clip_id=$id AND NOT EXISTS(SELECT 1 FROM remux_restores s WHERE s.operation_id=m.operation_id);
            """,("$id",Id(id)));
        using var row = cmd.ExecuteReader();
        if (!row.Read()) return null;
        var operation = Guid.ParseExact(row.GetString(0),"N");
        var original = new MediaSource(row.GetString(1),JsonSerializer.Deserialize<FileStamp>(row.GetString(3)));
        var retained = original with { Path=row.GetString(2) };
        var output = new MediaSource(row.GetString(5),JsonSerializer.Deserialize<FileStamp>(row.GetString(6)));
        var hash = row.GetString(4); var outputHash = row.GetString(7);
        Guid? proofId = row.IsDBNull(8) ? null : Guid.ParseExact(row.GetString(8),"N");
        string? proofJson = ReadText(row,9);
        if (row.Read() || output != source || !MediaRemux.IsSibling(original.Path, source.Path) ||
            !ReplayStorageJournal.IsRecordedRetentionPath(root.Directory,retained.Path))
            throw new LibraryConflictException("The live remux receipt cannot be verified.");
        string nextOriginal = Path.Combine(Path.GetDirectoryName(destination)!, Path.GetFileName(original.Path));
        var scope=CaptureGalleryReadScope() ?? GalleryReadScope.ForSettings(settings,()=>settings);
        scope.RequireCurrent();
        if (!scope.AllowsPublic(root.Directory,original.Path) || !scope.AllowsDependency(retained.Path) ||
            !SavedRecordingFolders.ContainsMedia(settings,nextOriginal) || LibraryFiles.IsExcluded(root.Directory,nextOriginal,root.ExcludedDirectories) ||
            !NativePreviewGate.PermitsPath(nextOriginal,false,true) ||
            LibraryFiles.InspectPath(original.Path,false)!=ClipAvailability.Missing ||
            LibraryFiles.InspectPath(nextOriginal,false)!=ClipAvailability.Missing ||
            Scalar(db,tx,"SELECT 1 FROM clips WHERE root_id=$root AND path_key=$key;",("$root",Id(root.Id)),("$key",LibraryFiles.PathKey(nextOriginal)))!=null)
            throw new LibraryConflictException("The remux original's restore destination is occupied or unavailable.");
        SharedReplaySourceProtection.RequireStableDestructivePath(nextOriginal);
        using (var kept = retained.OpenVerified(sequential:true))
        using (var current = source.OpenVerified(sequential:true))
            if (LibraryFiles.HashMedia(kept,ct)!=hash || LibraryFiles.HashMedia(current,ct)!=outputHash)
                throw new LibraryConflictException("Retained original or remux output changed.");
        Guid? registered = FolderMoveCatalog.PlanFolderMove(original,nextOriginal);
        if (registered != proofId)
            throw new LibraryConflictException("The remux replay source registration changed.");
        if (proofJson != null)
        {
            var receipt = JsonSerializer.Deserialize<MediaRemuxProof.Receipt>(proofJson);
            if (receipt == null || receipt.Original != original || receipt.OriginalSha256 != hash || receipt.StageSha256 != outputHash ||
                !FolderMoveCatalog.IsPrivateProof(receipt.Proof.Path))
                throw new LibraryConflictException("The remux packet proof binding changed.");
            using var proof = receipt.Proof.OpenVerified(sequential:true);
            if (LibraryFiles.HashMedia(proof,ct)!=receipt.ProofSha256) throw new LibraryConflictException("The remux packet proof changed.");
        }
        return new(operation,original,retained,nextOriginal,registered,hash,outputHash,proofJson);
    }

    private static void UpdateRemuxFolderBinding(SqliteConnection db, SqliteTransaction tx, PhysicalFolderTagPlan plan, RemuxFolderBinding remux)
    {
        Execute(db,tx,"""
            UPDATE remux_retained_media SET original_path=$original,output_path=$output
            WHERE operation_id=$op AND clip_id=$id AND original_path=$oldOriginal AND output_path=$oldOutput;
            """,("$original",remux.Destination),("$output",plan.Destination),("$op",Id(remux.Operation)),
            ("$id",Id(plan.ClipId)),("$oldOriginal",remux.Original.Path),("$oldOutput",plan.Source.Path));
        if (remux.ProofReceipt is { } proof)
        {
            var receipt = JsonSerializer.Deserialize<MediaRemuxProof.Receipt>(proof)!;
            Execute(db,tx,"UPDATE remux_proof_bindings SET receipt=$receipt WHERE operation_id=$op;",
                ("$receipt",JsonSerializer.Serialize(receipt with { Original=remux.Original with { Path=remux.Destination } })),
                ("$op",Id(remux.Operation)));
        }
    }
}
