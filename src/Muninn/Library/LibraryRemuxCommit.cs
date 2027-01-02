using System.Text.Json;
using System.Security.Cryptography;
using Muninn.Gallery;
using Muninn.Media;
using Muninn.Recording;
using static Muninn.Library.LibraryDatabase;

namespace Muninn.Library;

internal sealed partial class LibraryIndex
{
    internal async Task<string> CommitRemuxAsync(RemuxCandidate item, MediaRemux.StagedRemux stage,
        ReplaySegmentCatalog catalog, Func<AppSettings> settings, CancellationToken token, Action? beforeCommit = null,
        MediaJobContext? publication = null, Action? beginAutomaticCommit = null,
        Func<CancellationToken, Task>? awaitSaves = null, Action? hashed = null)
    {
        var configured = GalleryReadScope.ForSettings(settings(), settings);
        var scope = CaptureGalleryReadScope() ?? configured;
        scope.RequireCurrent();
        if (!scope.AllowsPublic(item.Media.Source.Path) || !scope.AllowsPublic(item.Media.Destination) ||
            (item.Proof is { } admitted && !scope.AllowsDependency(admitted.Packets.Proof.Path) &&
             !catalog.IsPrivateProof(admitted.Packets.Proof.Path)))
            throw new LibraryConflictException("The remux source or destination is no longer included.");
        MediaRemuxProof.Receipt? proofReceipt = null;
        if (item.Proof is { } admission)
        {
            var source = admission.Packets.Source;
            proofReceipt = await MediaRemuxProof.VerifyRetainedSourceAsync(stage, item.Media.Source,
                admission.Packets.Proof, source.FirstSourceId, source.FirstUs, admission.LastFrameUs, token).ConfigureAwait(false);
            if (proofReceipt.OriginalSha256 != item.SourceSha256 || proofReceipt.StageSha256 != stage.Sha256)
                throw new LibraryConflictException("The replay proof receipt does not match the remux plan.");
        }
        // The copy runs outside the library lock. Direct callers without one start it here.
        using var copying = stage.TakeTransfer() ?? StartRemuxTransfer(
            await ReadRemuxRootAsync(item, catalog, settings, token).ConfigureAwait(false),
            stage.Output.Path, stage.Output.Stamp.Bytes, beginAutomaticCommit != null, token);
        var (transfer, copiedHash) = await copying.Completion.ConfigureAwait(false);
        if (copiedHash != stage.Sha256 || transfer.Stamp.Bytes != stage.Output.Stamp.Bytes)
            throw new LibraryConflictException("The durable MP4 copy differs from the verified stage.");
        // A save in progress finishes first. Waiting happens before the library is locked.
        if (awaitSaves != null) await awaitSaves(token).ConfigureAwait(false);
        // A save registering its replay waits for the catalog lock, so every file the commit trusts is
        // hashed here, through pins that keep writers out until the commit has ended.
        using var pins = await Task.Run(() => RemuxPins.Hash(item, transfer, stage.Sha256, proofReceipt, token), token)
            .ConfigureAwait(false);
        hashed?.Invoke();
        if (stage.BeforeSwap != null) await stage.BeforeSwap(token).ConfigureAwait(false);
        if (awaitSaves != null) await awaitSaves(token).ConfigureAwait(false);
        return await RunReplayStorageChange(token, (journal, cancellation) =>
        {
            // A rollback moves the media back, so the pins end with this attempt, before recovery runs.
            using var held = pins;
            var source = item.Media.Source;
            string destination = item.Media.Destination;
            if (stage.Candidate != item.Media || !MediaRemux.IsSibling(source.Path, destination))
                throw new LibraryConflictException("The verified remux receipt does not match this clip.");
            using var ownership = MediaOwnership.Current.TryReserveVisibility([source, new(destination, default)], [item.ClipId])
                ?? throw new LibraryConflictException("The clip or destination is in use.");
            using var db = _database.Open();
            using var tx = db.BeginTransaction(deferred: false);
            journal.Recover(db, tx, scope);
            // Favouriting, retitling or tagging while it converted is no reason to refuse: those are
            // read again below. The file itself must still be the planned one.
            var current = item with
            {
                Revision = Scalar(db, tx, "SELECT revision FROM clips WHERE id=$id;", ("$id", Id(item.ClipId))) is long latest
                    ? latest : item.Revision
            };
            var root = RequireRemuxPlan(db, tx, current, catalog, configured);
            source.Verify();
            string id = Id(item.ClipId);
            var details=ReadRemuxDetails(db,tx,id,source.Path);
            using var publicParent = LibraryFiles.OpenSafeDirectory(Path.GetDirectoryName(source.Path)!);
            string storage = ReplayStorageJournal.PrepareManagedDirectory(root.Directory);
            using var pinned = LibraryFiles.OpenSafeDirectory(storage);
            string retained = ReplayStorageJournal.AllocateManaged(root.Directory, source.Path);
            // The copy was made before the lock: confirm it is still that file, in this root.
            if (!SavedRecordingFolders.Paths.Equals(Path.GetDirectoryName(transfer.Path), storage))
                throw new LibraryConflictException("The recording folder changed during remux.");
            transfer.Verify();
            cancellation.ThrowIfCancellationRequested();
            using var proofAdmission = catalog.ReserveRemuxAdmission();
            scope.RequireCurrent();
            RequireRemuxPlan(db, tx, current, catalog, configured);
            // All expensive reversible staging above is still cancellable.
            // From durable journal intent onward, automatic interruption must
            // not compete with placement/recovery. Explicit cancellation retains
            // the existing transaction and rollback semantics.
            cancellation.ThrowIfCancellationRequested();
            beginAutomaticCommit?.Invoke();
            cancellation.ThrowIfCancellationRequested();
            var operation = Guid.NewGuid();
            journal.Apply(new(item.ClipId, true,
                [new(root.Directory, source, retained, item.SourceSha256),
                 new(root.Directory, transfer, destination, stage.Sha256)],
                new(operation, details)), cancellation, scope: scope, hashPinned: true);
            var stamp2 = transfer.Stamp;
            Execute(db, tx, """
                INSERT INTO remux_retained_media(operation_id,clip_id,original_path,retained_path,original_stamp,
                    original_sha256,output_path,output_stamp,output_sha256)
                VALUES($operation,$id,$original,$retained,$before,$hash,$output,$after,$outputHash);
                UPDATE clips SET path=$output,path_key=$key,file_id=$identity,created_ticks=$created,
                    modified_ticks=$modified,bytes=$bytes,revision=revision+1 WHERE id=$id;
                UPDATE roots SET scan_revision=scan_revision+1 WHERE id=$root;
                """, ("$operation", Id(operation)), ("$id", id), ("$original", source.Path), ("$retained", retained),
                ("$before", JsonSerializer.Serialize(source.Stamp)), ("$hash", item.SourceSha256),
                ("$output", destination), ("$after", JsonSerializer.Serialize(stamp2)), ("$outputHash", stage.Sha256),
                ("$key", LibraryFiles.PathKey(destination)), ("$identity", stamp2.Identity), ("$created", stamp2.Created),
                ("$modified", stamp2.Modified), ("$bytes", stamp2.Bytes), ("$root", Id(root.Id)));
            Execute(db, tx, "UPDATE physical_folder_tags SET current_path=$new WHERE clip_id=$id AND current_path=$old;",
                ("$new", destination), ("$id", id), ("$old", source.Path));
            if (proofReceipt != null)
                Execute(db, tx, """
                    INSERT INTO remux_proof_bindings(operation_id,source_id,receipt) VALUES($operation,$source,$receipt);
                    """, ("$operation", Id(operation)), ("$source", Id(item.Proof!.Packets.Source.Id)),
                    ("$receipt", JsonSerializer.Serialize(proofReceipt)));
            // Preserve the original draft for recovery and bind an exact copy to the new stamp.
            Execute(db, tx, $"""
                INSERT INTO edit_drafts(file_id,created_ticks,modified_ticks,bytes,version,start,end,payload)
                SELECT $newId,$newCreated,$newModified,$newBytes,version,start,end,payload
                FROM edit_drafts WHERE {MatchDraft};
                """, [.. DraftKey(source.Stamp), ("$newId", stamp2.Identity), ("$newCreated", stamp2.Created),
                    ("$newModified", stamp2.Modified), ("$newBytes", stamp2.Bytes)]);
            beforeCommit?.Invoke();
            cancellation.ThrowIfCancellationRequested();
            // Pin both final files through commit against outside replacement. Their bytes were
            // hashed before the lock and no writer could open them since: identity is what remains.
            using var finalRead = (transfer with { Path = destination }).OpenVerified();
            using var originalRead = (source with { Path = retained }).OpenVerified();
            if (LibraryFiles.InspectPath(source.Path, false) != ClipAvailability.Missing)
                throw new LibraryConflictException("Media placement changed before remux commit.");
            // If the folder was removed or excluded during the transfer,
            // roll back even after successful physical placement.
            scope.RequireCurrent();
            var currentSettings = settings();
            if (!currentSettings.EnableLibraryIndex || !SavedRecordingFolders.ContainsMedia(currentSettings, source.Path) ||
                !SavedRecordingFolders.ContainsMedia(currentSettings, destination))
                throw new LibraryConflictException("The recording folder changed during remux.");
            proofReceipt?.Proof.Verify();
            // Bind queue completion to the verified final file while it is
            // still pinned. A later path occupant must never become success.
            var committed = new MediaSource(destination, LibraryFiles.ReadStamp(finalRead));
            tx.Commit();
            publication?.Published(committed);
            return destination;
        }).ConfigureAwait(false);
    }

    // Read handles that refuse writers but allow the journal to rename what they hold.
    private sealed class RemuxPins : IDisposable
    {
        private readonly List<Microsoft.Win32.SafeHandles.SafeFileHandle> _handles = [];

        internal static RemuxPins Hash(RemuxCandidate item, MediaSource transfer, string stageSha256,
            MediaRemuxProof.Receipt? proof, CancellationToken token)
        {
            var pins = new RemuxPins();
            try
            {
                pins.Add(item.Media.Source, item.SourceSha256, "Media placement changed before remux commit.", token);
                pins.Add(transfer, stageSha256, "Media placement changed before remux commit.", token);
                if (proof != null)
                    pins.Add(proof.Proof, proof.ProofSha256, "The verified replay proof changed.", token);
                return pins;
            }
            catch
            {
                pins.Dispose();
                throw;
            }
        }

        private void Add(MediaSource media, string sha256, string changed, CancellationToken token)
        {
            var handle = LibraryFiles.OpenPinned(media.Path);
            _handles.Add(handle);
            if (LibraryFiles.ReadStamp(handle) != media.Stamp || LibraryFiles.HashMedia(handle, token) != sha256)
                throw new LibraryConflictException(changed);
        }

        public void Dispose() => _handles.ForEach(handle => handle.Dispose());
    }

    private static ClipDetails ReadRemuxDetails(Microsoft.Data.Sqlite.SqliteConnection db,Microsoft.Data.Sqlite.SqliteTransaction tx,string id,string sourcePath)
    {
            ClipDetails details;
            using (var query = Command(db, tx, """
                SELECT captured_ticks,captured_offset,game,CASE WHEN title_edited=1 THEN title END,
                    favorite,game_id,session_id,duration_ticks FROM clips WHERE id=$id;
                """, ("$id", id)))
            using (var row = query.ExecuteReader())
            {
                if (!row.Read()) throw new LibraryConflictException("The source disappeared.");
                var legacy = ClipDetailsStore.Read(new FileInfo(sourcePath), row.GetString(2), null);
                details = legacy with { CapturedAt = ReadDate(row, 0, 1), Game = row.GetString(2), Title = ReadText(row, 3),
                    IsFavorite = row.GetBoolean(4), GameId = ReadText(row, 5),
                    RecordingSessionId = Guid.TryParse(ReadText(row, 6), out var session) ? session : null,
                    RecordedDurationSeconds = row.IsDBNull(7) ? legacy.RecordedDurationSeconds : TimeSpan.FromTicks(row.GetInt64(7)).TotalSeconds };
            }
            // Compatibility sidecar; the authoritative index and annotation IDs remain intact.
            using (var query = Command(db, tx, """
                SELECT name FROM clip_tags JOIN tags ON tags.id=clip_tags.tag_id WHERE clip_id=$id ORDER BY name_key;
                """, ("$id", id)))
            using (var reader = query.ExecuteReader())
            {
                var tags = new List<string>();
                while (reader.Read()) tags.Add(reader.GetString(0));
                details = details with { Tags = tags.ToArray() };
            }
            using (var query = Command(db, tx, """
                SELECT id,offset_ticks,label,session_id FROM bookmarks WHERE clip_id=$id ORDER BY offset_ticks;
                """, ("$id", id)))
            using (var reader = query.ExecuteReader())
            {
                var marks = new List<Gallery.ClipBookmark>();
                while (reader.Read()) marks.Add(new(TimeSpan.FromTicks(reader.GetInt64(1)).TotalSeconds, ReadText(reader, 2) ?? "Marker")
                { Id = Guid.Parse(reader.GetString(0)), SessionId = Guid.TryParse(ReadText(reader, 3), out var session) ? session : null });
                details = details with { Bookmarks = marks.ToArray() };
            }
        return details;
    }
}
