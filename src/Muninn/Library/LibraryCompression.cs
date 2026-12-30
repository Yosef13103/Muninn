using Microsoft.Data.Sqlite;
using Muninn.Gallery;
using Muninn.Media;
using Muninn.NativeUi;
using Muninn.Recording;
using static Muninn.Library.LibraryDatabase;

namespace Muninn.Library;

internal sealed partial class LibraryIndex
{
    internal enum CompressionOutcome { Completed, Skipped, Interrupted, Failed }
    internal sealed record CompressionResult(CompressionOutcome Outcome, string? Reason = null, MediaSource? Output = null);

    /// <summary>
    /// Compress one exact, finished library MP4 in place. The file swap is the editor's journaled replacement, made
    /// inside the transaction that moves the clip's row to the new file, so its ID, tags and collections stay attached.
    /// Nothing changes unless every check passes.
    /// </summary>
    internal async Task<CompressionResult> CompressRecordingAsync(MediaSource source, Func<AppSettings> settings,
        EditorReplacement replacement, MediaJobs jobs, bool lastAttempt, Func<bool> mustStop, CancellationToken token,
        Func<MediaJobRequest, (Guid Id, Task<MediaJobView> Completion)>? submit = null)
    {
        static CompressionResult Skip(string reason) => new(CompressionOutcome.Skipped, reason);
        string directory = Path.GetDirectoryName(source.Path)!, name = Path.GetFileName(source.Path);
        Guid clip;
        MediaInfo info;
        string storage;
        var scope = GalleryReadScope.ForSettings(settings(), settings);
        try
        {
            if (!Path.GetExtension(source.Path).Equals(".mp4", StringComparison.OrdinalIgnoreCase) ||
                new DriveInfo(Path.GetPathRoot(source.Path)!).DriveType != DriveType.Fixed) return Skip("not-local-mp4");
            clip = await Run(token, _ =>
            {
                using var db = _database.Open();
                using var tx = db.BeginTransaction(deferred: true);
                return RequireCompressionRow(db, tx, source, scope);
            }).ConfigureAwait(false);
            await ReplayDiskAdmission.Current.WaitForBackgroundAsync(directory, "compression planning", token, deferUntilIdle: true).ConfigureAwait(false);
            using (var read = source.OpenVerified())
            {
                if (!LibraryFiles.HasSingleLink(read)) return Skip("linked");
                info = await MediaInfo.ProbeAsync(source.Path, token, localOnly: true,
                    formatWhitelist: ClipCompression.Formats, verifyCodecData: true).ConfigureAwait(false);
            }
            if (ClipCompression.Refusal(info) is { } refusal) return Skip(refusal);
            storage = replacement.StagingDirectory(source.Path);
            // The swap must be two renames, so it can share a transaction with the index.
            if (LibraryFiles.RootVolume(storage) is not { } volume || volume != LibraryFiles.RootVolume(directory)) return Skip("other-volume");
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { return new(CompressionOutcome.Interrupted); }
        catch (LibraryConflictException ex) { return Skip(ex.Message); }
        // The exact file is gone or replaced. A newer version of the clip is never compressed on its behalf.
        catch (ExportException ex) { return Skip(ex.Message); }
        catch (Exception ex) when (RemuxFailure(ex) || ex is InvalidOperationException) { return new(CompressionOutcome.Failed, ex.Message); }

        CompressionResult? settled = null;
        MediaStaging? staging = null;
        MediaJobContext? context = null;
        // A deferred job settles without a Jobs entry or alert. Use it for clips that are fine as they are and for
        // failures that will be tried again. The last failure is thrown as itself and stays visible.
        async Task<string> Quietly(Func<Task<string>> work)
        {
            try { return await work().ConfigureAwait(false); }
            catch (ClipCompression.NotWorthwhileException ex) { settled = Skip(ex.Message); }
            catch (LibraryConflictException ex) { settled = Skip(ex.Message); }
            catch (Exception ex) when (!lastAttempt && ex is not OperationCanceledException)
            {
                Log.Failure(DiagnosticCategory.Editor, "Clip compression will be tried again", ex);
                settled = new(CompressionOutcome.Failed, ex.Message);
            }
            throw new AutomaticRemuxDeferredException();
        }
        (Guid Id, Task<MediaJobView> Completion) submission;
        try
        {
            // The destination is a name in private storage. Reserving the clip itself would block playing it while it
            // encodes; the commit below takes that exclusive lease only for the swap.
            submission = (submit ?? jobs.Submit)(new MediaJobRequest("Compress " + name, false, [source], Path.Combine(storage, name),
                (job, ct) => Quietly(async () =>
                {
                    context = job;
                    await ReplayDiskAdmission.Current.WaitForBackgroundAsync(directory, "compression", ct, deferUntilIdle: true).ConfigureAwait(false);
                    MediaProcessing.CheckFreeSpace(storage, checked(source.Stamp.Bytes * 2));
                    staging = MediaStaging.Reserve(storage, ".mp4");
                    using (staging.HoldForExternalWrite())
                        await ClipCompression.EncodeAsync(info, staging.Path, job, ct).ConfigureAwait(false);
                    using (var writer = new FileStream(staging.Path, FileMode.Open, FileAccess.Write, FileShare.ReadWrite))
                        writer.Flush(flushToDisk: true);
                    job.Validating();
                    // Writes are denied from here until the bytes that passed are bound to a stamp.
                    using var verified = LibraryFiles.OpenMedia(staging.Path);
                    var stamp = staging.ReadCompletedStamp();
                    await ClipCompression.VerifyAsync(info, staging.Path, ct).ConfigureAwait(false);
                    if (!LibraryFiles.HasSingleLink(verified) || LibraryFiles.ReadStamp(verified) != stamp)
                        throw new ExportException("The compressed clip changed during verification.");
                    return staging.Path;
                }))
            {
                ActivityName = "Compressing clip", AllowRetry = false, CommitWithOwnReservation = true,
                Cleanup = () => staging?.Dispose(),
                Replace = (stage, ct) => Quietly(async () =>
                {
                    if (mustStop()) throw new AutomaticRemuxDeferredException();
                    var output = await CommitCompressionAsync(clip, source, stage, replacement, settings, scope, ct).ConfigureAwait(false);
                    settled = new(CompressionOutcome.Completed, null, output);
                    return context!.Published(output);
                })
            });
        }
        // The queue is full or something else owns the clip right now.
        catch (Exception ex) when (ex is ExportException || LibraryFiles.IsAccessError(ex)) { return new(CompressionOutcome.Interrupted, ex.Message); }

        using var cancellation = token.Register(() => jobs.Cancel(submission.Id, defer: true));
        var done = await submission.Completion.ConfigureAwait(false);
        return settled ?? (done.State == MediaJobState.Failed ? new(CompressionOutcome.Failed, done.Message)
            : done.Deferred ? new(CompressionOutcome.Interrupted) : Skip("cancelled"));
    }

    private async Task<MediaSource> CommitCompressionAsync(Guid clip, MediaSource source, string stage, EditorReplacement replacement,
        Func<AppSettings> settings, GalleryReadScope scope, CancellationToken token)
    {
        // Playback, an open editor or a queued share keeps the clip. Try again when it is free.
        using var ownership = MediaOwnership.Current.TryReserveVisibility([source], [clip]) ?? throw new AutomaticRemuxDeferredException();
        EditorReplacement.Receipt? receipt = null;
        var output = await Run(token, cancellation =>
        {
            using var db = _database.Open();
            using var tx = db.BeginTransaction(deferred: false);
            if (RequireCompressionRow(db, tx, source, scope) != clip || !SavedRecordingFolders.ContainsMedia(settings(), source.Path))
                throw new LibraryConflictException("The clip changed while it was being compressed.");
            // Read again: tags, a title or markers may have been added during the encode.
            var details = ReadRemuxDetails(db, tx, Id(clip), source.Path);
            receipt = replacement.Commit(source, source.Path, stage, details, details, cancellation, automatic: true);
            try
            {
                var published = MediaSource.Capture(source.Path);
                if (!receipt.After.MatchesPublishedRename(published.Stamp) ||
                    RebindReplacedMedia(db, tx, source.Path, source.Stamp, published.Stamp) != 1)
                    throw new LibraryConflictException("The compressed clip changed during publication.");
                tx.Commit();
                return published;
            }
            catch
            {
                // The row still names the original, so put that file back. If this fails too, both files stay
                // retained and startup recovery moves the row instead.
                replacement.Undo(receipt, CancellationToken.None);
                throw;
            }
        }).ConfigureAwait(false);
        // The row is already exact. Only record that, so recovery does not repeat it.
        try { await replacement.ReconcileIndexAsync(receipt!, (_, _, _) => Task.CompletedTask, CancellationToken.None).ConfigureAwait(false); }
        catch (Exception ex) { Log.Failure(DiagnosticCategory.Library, "Compressed clip index receipt pending", ex); }
        return output;
    }

    /// <summary>Move a clip's row to the file that replaced it (or was restored) at the same path. A scan would read
    /// the new file identity as a different clip and drop its ID and collections.</summary>
    internal Task<bool> RebindReplacedMediaAsync(string path, FileStamp before, FileStamp after, CancellationToken token) =>
        Run(token, _ =>
        {
            using var held = new MediaSource(path, after).OpenVerified();
            using var db = _database.Open();
            using var tx = db.BeginTransaction(deferred: false);
            bool changed = RebindReplacedMedia(db, tx, path, before, after) != 0;
            tx.Commit();
            return changed;
        });

    // A rename can carry over the previous file's creation time, so match identity, write time and size.
    private static int RebindReplacedMedia(SqliteConnection db, SqliteTransaction tx, string path, FileStamp before, FileStamp after)
    {
        int changed = Execute(db, tx, """
            UPDATE clips SET file_id=$newId,created_ticks=$newCreated,modified_ticks=$newModified,bytes=$newBytes,
                availability=0,revision=revision+1
            WHERE path_key=$path AND file_id=$id AND modified_ticks=$modified AND bytes=$bytes;
            """, ("$newId", after.Identity), ("$newCreated", after.Created), ("$newModified", after.Modified), ("$newBytes", after.Bytes),
            ("$path", LibraryFiles.PathKey(path)), ("$id", before.Identity), ("$modified", before.Modified), ("$bytes", before.Bytes));
        // Discard any scan that looked at the folder during the swap.
        if (changed != 0)
            Execute(db, tx, "UPDATE roots SET scan_revision=scan_revision+1 WHERE id IN (SELECT root_id FROM clips WHERE path_key=$path);",
                ("$path", LibraryFiles.PathKey(path)));
        return changed;
    }

    // Edited, combined and hidden clips are left alone, and so is one that overlaps another save of its session:
    // combining those needs the original packets.
    private static Guid RequireCompressionRow(SqliteConnection db, SqliteTransaction tx, MediaSource source, GalleryReadScope scope)
    {
        scope.RequireCurrent();
        var stamp = source.Stamp;
        if (stamp.Identity == null || !NativePreviewGate.PermitsPath(source.Path, false))
            throw new LibraryConflictException("The clip is not an available library recording.");
        var rows = new List<(Guid Id, string Root)>();
        using (var query = Command(db, tx, """
            SELECT c.id,r.path FROM clips c JOIN roots r ON r.id=c.root_id
            WHERE c.path_key=$path AND c.file_id=$identity AND c.created_ticks=$created AND c.modified_ticks=$modified
                AND c.bytes=$bytes AND c.hidden=0 AND c.availability=0 AND r.availability=0
                AND NOT EXISTS(SELECT 1 FROM replay_unions u WHERE u.clip_id=c.id)
                AND NOT EXISTS(SELECT 1 FROM replay_union_members m WHERE m.clip_id=c.id)
                AND NOT EXISTS(SELECT 1 FROM replay_retained_media m WHERE m.clip_id=c.id)
                AND NOT EXISTS(SELECT 1 FROM edit_drafts d WHERE d.file_id=c.file_id AND d.created_ticks=c.created_ticks
                    AND d.modified_ticks=c.modified_ticks AND d.bytes=c.bytes)
                AND NOT EXISTS(SELECT 1 FROM clips o WHERE o.id<>c.id AND o.session_id=c.session_id AND o.hidden=0 AND o.availability=0
                    AND abs(o.captured_ticks-c.captured_ticks)<max(coalesce(o.duration_ticks,0),coalesce(c.duration_ticks,0)));
            """, ("$path", LibraryFiles.PathKey(source.Path)), ("$identity", stamp.Identity), ("$created", stamp.Created),
            ("$modified", stamp.Modified), ("$bytes", stamp.Bytes)))
        using (var reader = query.ExecuteReader())
            while (reader.Read()) rows.Add((Guid.ParseExact(reader.GetString(0), "N"), reader.GetString(1)));
        if (rows is not [var row] || !scope.AllowsPublic(row.Root, source.Path))
            throw new LibraryConflictException("The clip changed, has edits, or overlaps another recording.");
        SharedReplaySourceProtection.RequireStableDestructivePath(source.Path);
        return row.Id;
    }
}
