using System.Text.Json;
using Muninn.Gallery;
using Muninn.Library;
using Muninn.Recording;

namespace Muninn.Media;

// Durable, non-destructive replacement. A receipt is flushed before the first
// rename. No path is overwritten, no backup is removed, and recovery only
// moves a file whose full identity and content stamp match the receipt.
//
// Managed receipts (Store set) keep the retained original, the parked edit and the
// export stage in the configured Muninn folder, never beside the clip. On the same
// volume each step is an identity-preserving rename. Across volumes each step is a
// SHA-256 verified copy whose target identity is journaled before its first byte;
// the user's file is retired only after its verified copy is durable, and a retained
// original is never deleted. Legacy receipts (Store null) keep their sibling layout.
// The one exception is AcceptAutomatic: the user gives up Undo for clips that automatic
// compression replaced, and only then are those retained originals deleted.
internal sealed class EditorReplacement(string journal, Func<string, string>? storage = null)
{
    internal const string StorageFolder = "Replacements";
    // Test seam: simulate power loss at a named phase. The halt bypasses every rollback handler.
    internal sealed class HaltedException(string phase) : Exception(phase);
    internal Func<string, bool>? Halt { get; init; }
    // Several instances share one journal. Recovery must not settle a receipt that another one is still executing.
    private static readonly object Transactions = new();
    /// <summary>Moves a library row (path, replaced stamp, new stamp) with an automatic replacement or its undo.
    /// A scan would index the changed file identity as a new clip.</summary>
    internal Func<string, FileStamp, FileStamp, CancellationToken, Task>? Rebind { get; init; }
    private void Checkpoint(string phase) { if (Halt?.Invoke(phase) == true) throw new HaltedException(phase); }
    internal sealed record Receipt(Guid Id, string Original, string Output, string Stage,
        FileStamp Before, FileStamp After, ClipDetails OriginalDetails, ClipDetails OutputDetails,
        string? Store = null, string? BeforeHash = null, string? AfterHash = null)
    {
        internal bool Managed => Store != null;
        internal bool CrossVolume => Managed && Volume(Before) != Volume(After);
        internal string Backup => Managed
            ? Path.Combine(Store!, Id.ToString("N") + ".original" + Path.GetExtension(Original))
            : Path.Combine(Path.GetDirectoryName(Original)!, ".muninn-original-" + Id.ToString("N") + ".bak");
        internal string Parked => Managed
            ? Path.Combine(Store!, Id.ToString("N") + ".edited" + Path.GetExtension(Output))
            : Path.Combine(Path.GetDirectoryName(Original)!, ".muninn-edited-" + Id.ToString("N") + ".bak");
    }
    // One journaled copy: the target's identity before its first byte, then its verified result.
    private sealed record Copy(bool Before, string Path, FileStamp Writing, FileStamp? Result = null);
    private static string? Volume(FileStamp stamp) => stamp.Identity?.Split(':')[0];
    private static StringComparer Paths => StringComparer.OrdinalIgnoreCase;
    private string ReceiptPath(Guid id) => Path.Combine(journal, id.ToString("N") + ".json");
    private static bool Missing(string p) => LibraryFiles.InspectPath(p, false) == ClipAvailability.Missing;
    private static FileStamp? Match(string p, FileStamp expected)
    {
        if (LibraryFiles.InspectPath(p, false) != ClipAvailability.Available) return null;
        try
        {
            var stamp = MediaSource.Capture(p).Stamp;
            return expected.MatchesPublishedRename(stamp) ? stamp : null;
        }
        catch (Exception ex) when (LibraryFiles.IsAccessError(ex) || ex is ExportException) { return null; }
    }
    private static FileStamp? Current(string p)
    {
        if (LibraryFiles.InspectPath(p, false) != ClipAvailability.Available) return null;
        try { return MediaSource.Capture(p).Stamp; }
        catch (Exception ex) when (LibraryFiles.IsAccessError(ex) || ex is ExportException) { return null; }
    }

    /// <summary>The configured Muninn folder's replacement storage. No sibling, profile or other fallback.</summary>
    internal static string PrepareStorage(string clipsFolder)
    {
        try { return ManagedLibraryArea.Ensure(clipsFolder).PrepareDirectory(StorageFolder); }
        catch (Exception ex) when (LibraryFiles.IsAccessError(ex) || ex is ArgumentException)
        {
            Log.Failure(DiagnosticCategory.Editor, "Managed replacement storage unavailable", ex);
            throw new ExportException("The Muninn folder in your clips folder is unavailable. Nothing was replaced.");
        }
    }

    /// <summary>Where a new replacement's export is staged: always the managed storage.</summary>
    internal string StagingDirectory(string original) =>
        storage?.Invoke(original) ?? throw new ExportException("Muninn storage is not configured. Nothing was replaced.");

    // The content (original or edit) a path holds now: the receipt's own file moved by
    // rename, or a copy this receipt wrote and verified. Never a foreign occupant.
    private FileStamp? Holds(Receipt r, string path, bool before)
    {
        var expected = before ? r.Before : r.After;
        if (Match(path, expected) is { } moved) return moved;
        if (!r.Managed || Current(path) is not { } stamp) return null;
        return Copies(r).Any(c => c.Before == before && c.Result is { } done && done.MatchesPublishedRename(stamp)) ? stamp : null;
    }
    private string CopyPath(Receipt r, string slot) => Path.Combine(journal, r.Id.ToString("N") + ".copy-" + slot + ".json");
    private IEnumerable<Copy> Copies(Receipt r)
    {
        foreach (string slot in new[] { "backup", "output", "parked", "restore" })
        {
            string path = CopyPath(r, slot);
            if (LibraryFiles.InspectPath(path, false) != ClipAvailability.Available) continue;
            Copy? copy = null;
            try
            {
                using var stream = File.OpenRead(path);
                if (stream.Length <= 64 * 1024) copy = JsonSerializer.Deserialize<Copy>(stream);
            }
            catch (Exception ex) when (LibraryFiles.IsAccessError(ex) || ex is JsonException) { }
            if (copy != null) yield return copy;
        }
    }
    private void Record(Receipt r, string slot, Copy copy)
    {
        string path = CopyPath(r, slot), temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
        {
            JsonSerializer.Serialize(stream, copy);
            stream.Flush(flushToDisk: true);
        }
        File.Move(temp, path, overwrite: true);
    }

    // Same volume: rename the exact file. Otherwise copy it with a verified SHA-256 and keep the source.
    private bool Transfer(Receipt r, string slot, string from, bool before, string to, CancellationToken token)
    {
        if (!Missing(to) || Holds(r, from, before) is not { } exact) return false;
        SharedReplaySourceProtection.RequireStableDestructivePath(from);
        SharedReplaySourceProtection.RequireStableDestructivePath(to);
        if (!r.CrossVolume || LibraryFiles.RootVolume(Path.GetDirectoryName(from)!) == LibraryFiles.RootVolume(Path.GetDirectoryName(to)!))
            return r.Managed ? LibraryFiles.TryMoveVerifiedWithinVolume(from, exact, to) : LibraryFiles.TryRenameVerifiedSibling(from, exact, to);
        string hash = (before ? r.BeforeHash : r.AfterHash) ?? throw new ExportException("Replacement copy has no content hash.");
        using var source = new MediaSource(from, exact).OpenVerified(sequential: true);
        using var target = new FileStream(to, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None, 1 << 20, FileOptions.SequentialScan);
        var opened = LibraryFiles.ReadStamp(target.SafeFileHandle);
        if (opened.Identity == null || !LibraryFiles.HasSingleLink(target.SafeFileHandle))
            throw new ExportException("Replacement copy target is not a plain local file.");
        // Ownership is durable before the first byte: an interrupted copy is recognizably ours.
        Record(r, slot, new Copy(before, to, opened));
        var sha = System.Security.Cryptography.IncrementalHash.CreateHash(System.Security.Cryptography.HashAlgorithmName.SHA256);
        byte[] buffer = System.Buffers.ArrayPool<byte>.Shared.Rent(1 << 20);
        try
        {
            long copied = 0;
            while (copied < exact.Bytes)
            {
                token.ThrowIfCancellationRequested();
                int count = RandomAccess.Read(source, buffer.AsSpan(0, (int)Math.Min(buffer.Length, exact.Bytes - copied)), copied);
                if (count == 0) throw new ExportException("Replacement source ended early.");
                target.Write(buffer, 0, count);
                Checkpoint(slot + "-partial");
                sha.AppendData(buffer, 0, count);
                copied += count;
            }
            target.Flush(flushToDisk: true);
            if (LibraryFiles.ReadStamp(source) != exact || Convert.ToHexString(sha.GetHashAndReset()) != hash)
                throw new ExportException("Replacement source changed during copy.");
        }
        finally { System.Buffers.ArrayPool<byte>.Shared.Return(buffer, clearArray: true); sha.Dispose(); }
        target.Dispose();
        var written = MediaSource.Capture(to);
        if (written.Stamp.Identity != opened.Identity || written.Stamp.Bytes != exact.Bytes)
            throw new ExportException("Replacement copy changed.");
        using (var check = written.OpenVerified(sequential: true))
            if (LibraryFiles.HashMedia(check, token) != hash) throw new ExportException("Replacement copy failed verification.");
        Record(r, slot, new Copy(before, to, opened, written.Stamp));
        Checkpoint(slot + "-copied");
        return true;
    }

    // Retire a user-folder file or a private stage only while a verified copy of the same
    // content is retained elsewhere. Retained originals in storage are never passed here.
    private bool Retire(Receipt r, string path, bool before, string retainedCopy)
    {
        if (Holds(r, path, before) is not { } exact || Holds(r, retainedCopy, before) == null) return false;
        if (Paths.Equals(path, r.Backup) || Paths.Equals(path, r.Parked)) return false;
        SharedReplaySourceProtection.RequireStableDestructivePath(path);
        return LibraryFiles.TryDeleteVerified(path, exact, requireSingleLink: true);
    }

    // Only an incomplete copy this receipt created (same identity, no verified result) is removed.
    // Its source is always still in place: a source is retired only after the copy's result is recorded.
    private void DiscardPartials(Receipt r)
    {
        foreach (var copy in Copies(r).Where(c => c.Result == null))
            if (Current(copy.Path) is { } stamp && stamp.Identity == copy.Writing.Identity)
                LibraryFiles.TryDeleteVerified(copy.Path, stamp, requireSingleLink: true);
    }

    private void Validate(Receipt r)
    {
        if (r.Id == Guid.Empty || string.IsNullOrEmpty(r.Original) || string.IsNullOrEmpty(r.Output) || string.IsNullOrEmpty(r.Stage) || r.OriginalDetails == null || r.OutputDetails == null || r.Before.Identity == null || r.After.Identity == null ||
            r.Before.Identity == r.After.Identity || r.Before.Bytes <= 0 || r.After.Bytes <= 0)
            throw new ExportException("Invalid replacement receipt.");
        string dir = Path.GetDirectoryName(r.Original)!;
        var siblings = r.Managed ? new[] { r.Original, r.Output } : new[] { r.Original, r.Output, r.Stage, r.Backup, r.Parked };
        foreach (string p in siblings)
        {
            if (!Path.IsPathFullyQualified(p) || !Paths.Equals(Path.GetFullPath(p),p) ||
                !Paths.Equals(Path.GetDirectoryName(p),dir) || ClipLibrary.IsMomentsPath(p) || ClipLibrary.IsSourcePoolPath(p))
                throw new ExportException("Replacement paths must be verified local siblings.");
        }
        if (r.Managed)
        {
            foreach (string p in new[] { r.Stage, r.Backup, r.Parked })
                if (!Path.IsPathFullyQualified(p) || !Paths.Equals(Path.GetFullPath(p), p) || !Paths.Equals(Path.GetDirectoryName(p), r.Store))
                    throw new ExportException("Replacement storage paths must stay in Muninn storage.");
            // Shape only: an offline Muninn folder must still list the receipt as needing attention.
            if (!Paths.Equals(Path.GetFileName(r.Store), StorageFolder) ||
                !ManagedLibraryArea.IsCandidateName(Path.GetFileName(Path.GetDirectoryName(r.Store))) ||
                ManagedLibraryArea.Contains(r.Original) || ManagedLibraryArea.Contains(r.Output) ||
                r.CrossVolume && (r.BeforeHash?.Length != 64 || r.AfterHash?.Length != 64))
                throw new ExportException("Invalid replacement storage.");
        }
        string ext = Path.GetExtension(r.Output).ToLowerInvariant();
        if (ext is not (".mkv" or ".mp4") || Path.GetExtension(r.Stage).ToLowerInvariant() != ext ||
            !ClipNaming.IsStagingStem(Path.GetFileNameWithoutExtension(r.Stage)) ||
            Paths.Equals(r.Stage,r.Original) || Paths.Equals(r.Stage,r.Output) ||
            (!Paths.Equals(r.Original,r.Output) && (!SharedReplayManifest.IsManifest(r.Original) ||
                !Paths.Equals(Path.GetFileNameWithoutExtension(r.Original), Path.GetFileNameWithoutExtension(r.Output)))))
            throw new ExportException("Invalid replacement destination.");
    }
    private void Write(Receipt r)
    {
        Directory.CreateDirectory(journal);
        if (LibraryFiles.InspectPath(journal,true) != ClipAvailability.Available)
            throw new ExportException("Replacement recovery storage is unavailable.");
        using var stream = new FileStream(ReceiptPath(r.Id), FileMode.CreateNew, FileAccess.Write, FileShare.Read);
        JsonSerializer.Serialize(stream,r);
        stream.Flush(flushToDisk:true);
    }
    private string Marker(Receipt r, string phase) => Path.Combine(journal, r.Id.ToString("N") + "." + phase);
    private bool Marked(Receipt r, string phase) => LibraryFiles.InspectPath(Marker(r, phase), false) == ClipAvailability.Available;
    private void Mark(Receipt r, string phase)
    {
        if (Marked(r, phase)) return;
        using var stream = new FileStream(Marker(r, phase), FileMode.CreateNew, FileAccess.Write, FileShare.Read);
        stream.WriteByte(1);
        stream.Flush(true);
    }
    private void WriteVerified(Receipt r, string path, bool before, ClipDetails details)
    {
        var actual = Holds(r, path, before) ?? throw new ExportException("Replacement identity changed.");
        using var read = new MediaSource(path, actual).OpenVerified();
        ClipDetailsStore.Write(path, details);
    }
    // Folder moves cannot invalidate the original/edited path of a recovery receipt.
    internal bool HasFolderMoveDependency(string source, string destination)
    {
        var state = LibraryFiles.InspectPath(journal, true);
        if (state == ClipAvailability.Missing) return false;
        if (state != ClipAvailability.Available) return true;
        foreach (string file in Directory.EnumerateFiles(journal, "*.json"))
        {
            if (Path.GetFileNameWithoutExtension(file).Contains('.')) continue; // copy journal of a receipt
            if (!Guid.TryParseExact(Path.GetFileNameWithoutExtension(file), "N", out var id) || Read(id) is not { } receipt)
                return true;
            if (new[] { receipt.Original, receipt.Output, receipt.Stage }.Any(p => Paths.Equals(p, source) || Paths.Equals(p, destination)))
                return true;
        }
        return false;
    }

    internal Receipt? Read(Guid id)
    {
        string path = ReceiptPath(id);
        if (LibraryFiles.InspectPath(path,false) != ClipAvailability.Available) return null;
        try
        {
            using var stream = File.OpenRead(path);
            if (stream.Length > 1024*1024) return null;
            var r = JsonSerializer.Deserialize<Receipt>(stream);
            if (r?.Id != id) return null;
            Validate(r);
            return r;
        }
        catch(Exception ex) when (LibraryFiles.IsAccessError(ex) || ex is ExportException or JsonException or ArgumentException) { return null; }
    }
    internal sealed record Retained(string Id, string Name, string State, long RetainedBytes, bool CanUndo)
    {
        internal MediaSource[] AccountingSources { get; init; } = [];
    }
    private Receipt[] Receipts(Func<string,bool> allowed)
    {
        if (LibraryFiles.InspectPath(journal,true) != ClipAvailability.Available) return [];
        return Directory.EnumerateFiles(journal,"*.json").Select(p => Guid.TryParseExact(Path.GetFileNameWithoutExtension(p),"N",out var id) ? Read(id) : null)
            .OfType<Receipt>().Where(r=>allowed(r.Original) && allowed(r.Output)).ToArray();
    }

    private bool CanUndo(Receipt r) =>
        Holds(r, r.Backup, true) != null && Marked(r,"committed") && !Marked(r,"done") && !Marked(r,"undo") && !Marked(r,"rollback") && !Marked(r,"accepted") &&
        Holds(r, r.Output, false) != null && (Paths.Equals(r.Original,r.Output) || Missing(r.Original)) && Missing(r.Parked);

    internal Retained[] Inventory(Func<string,bool> allowed)
    {
        return Receipts(allowed).Select(r =>
        {
            var backupStamp=Holds(r,r.Backup,true);
            var parkedStamp=Holds(r,r.Parked,false);
            bool backup = backupStamp!=null;
            bool parked = parkedStamp!=null;
            bool restored = Marked(r,"done") && Holds(r,r.Original,true)!=null;
            bool undo = CanUndo(r);
            string state = undo ? (Marked(r,"indexed") ? "undoAvailable" : "indexPending") :
                restored ? (Marked(r,"restored-indexed") ? "restored" : "indexPending") : "needsAttention";
            long bytes = (backup ? r.Before.Bytes : 0) + (parked ? r.After.Bytes : 0);
            return new Retained(r.Id.ToString("N"),Path.GetFileName(r.Original),state,bytes,undo)
            {
                AccountingSources=new MediaSource?[]{backupStamp is {} b?new(r.Backup,b):null,
                    parkedStamp is {} p?new(r.Parked,p):null}.OfType<MediaSource>().ToArray()
            };
        }).Where(r=>r.RetainedBytes>0 || r.State is "needsAttention" or "indexPending")
            .OrderByDescending(r=>r.State=="needsAttention").ThenByDescending(r=>r.State=="indexPending").ThenByDescending(r=>r.CanUndo).ToArray();
    }

    internal async Task ReconcileIndexAsync(Receipt r, Func<string,FileStamp?,CancellationToken,Task> sync, CancellationToken ct)
    {
        bool restored = Marked(r,"done");
        if (!restored && !Marked(r,"committed")) return;
        string phase = restored ? "restored-indexed" : "indexed";
        if (Marked(r,phase)) return;
        string path = restored ? r.Original : r.Output;
        var expected = restored ? r.Before : r.After;
        var stamp = Holds(r,path,restored) ?? throw new ExportException("Replacement index recovery needs attention.");
        using var held = new MediaSource(path,stamp).OpenVerified();
        if (Rebind != null && Marked(r,"automatic")) await Rebind(path,restored ? r.After : r.Before,stamp,ct);
        await sync(path,restored ? expected : null,ct);
        Mark(r,phase);
    }

    // A tray-only startup can index clips before the window recovers the journal.
    // Bind the file already at the public path first. Leave all filesystem recovery
    // and completion markers to the normal recovery pass.
    internal async Task RebindBeforeScanAsync(Func<string, bool> allowed, CancellationToken ct)
    {
        if (Rebind == null) return;
        foreach (var receipt in Receipts(allowed))
        {
            ct.ThrowIfCancellationRequested();
            if (!Paths.Equals(receipt.Original, receipt.Output) || !Marked(receipt, "automatic") ||
                Marked(receipt, "restored-indexed") || Marked(receipt, "accepted")) continue;
            bool restoring = Marked(receipt, "done") || Marked(receipt, "undo") || Marked(receipt, "rollback");
            if (!restoring && Marked(receipt, "indexed")) continue;
            if (Holds(receipt, receipt.Output, restoring) is { } stamp)
                await Rebind(receipt.Output, restoring ? receipt.After : receipt.Before, stamp, ct).ConfigureAwait(false);
        }
    }

    internal async Task RecoverIndexAsync(Func<string,bool> allowed, Func<string,FileStamp?,CancellationToken,Task> sync, CancellationToken ct)
    {
        foreach (var r in Receipts(allowed))
        {
            ct.ThrowIfCancellationRequested();
            try { await ReconcileIndexAsync(r,sync,ct); }
            catch (Exception ex) when (ex is not OperationCanceledException)
            { Log.Failure(DiagnosticCategory.Library,"Replacement index reconciliation incomplete; backups retained",ex); }
        }
    }

    internal Receipt[] Available(Func<string,bool> allowed)
    {
        if (!Directory.Exists(journal) || LibraryFiles.InspectPath(journal,true) != ClipAvailability.Available) return [];
        return Receipts(_ => true).Where(r=>allowed(r.Output) && CanUndo(r)).ToArray();
    }

    /// <summary>Exact receipts of the originals still kept for clips that automatic compression replaced.</summary>
    internal sealed record KeptOriginals(Guid[] Receipts, long Bytes, long Saved)
    {
        internal static KeptOriginals None { get; } = new([], 0, 0);
        internal int Count => Receipts.Length;
    }
    // The original may only go while the exact compressed file that replaced it is in place. An interrupted
    // acceptance stays listed until it is finished.
    private bool CanAccept(Receipt r) => Marked(r, "automatic") && Marked(r, "indexed") && (Marked(r, "accepted")
        ? Missing(r.Backup) || Holds(r, r.Backup, true) != null && Holds(r, r.Output, false) != null : CanUndo(r));
    internal KeptOriginals AutomaticOriginals()
    {
        var kept = Receipts(_ => true).Where(CanAccept).ToArray();
        return new(kept.Select(r => r.Id).ToArray(), kept.Sum(r => Missing(r.Backup) ? 0 : r.Before.Bytes), kept.Sum(r => r.Before.Bytes - r.After.Bytes));
    }

    /// <summary>Delete the retained originals of exactly these automatic replacements, the ones the user was shown and
    /// accepted. Later arrivals and editor originals are never touched.</summary>
    internal int AcceptAutomatic(IReadOnlyCollection<Guid> accepted)
    {
        int removed = 0;
        lock (Transactions)
            foreach (var id in accepted.Distinct())
                try
                {
                    if (Read(id) is not { } r || !CanAccept(r)) continue;
                    if (!Missing(r.Backup))
                    {
                        // Hold the compressed file, so it cannot change or disappear while its original is deleted.
                        if (Holds(r, r.Output, false) is not { } current || Holds(r, r.Backup, true) is not { } original) continue;
                        using var compressed = new MediaSource(r.Output, current).OpenVerified();
                        // Durable first: from here Undo is no longer offered, even if the delete is interrupted.
                        Mark(r, "accepted");
                        if (!LibraryFiles.TryDeleteVerified(r.Backup, original, requireSingleLink: true)) continue;
                    }
                    File.Delete(ReceiptPath(id));
                    foreach (string marker in Directory.EnumerateFiles(journal, id.ToString("N") + ".*")) File.Delete(marker);
                    removed++;
                }
                catch (Exception ex) when (LibraryFiles.IsAccessError(ex) || ex is ExportException)
                { Log.Failure(DiagnosticCategory.Editor, "Accepted original could not be removed", ex); }
        return removed;
    }

    internal Receipt Commit(MediaSource original, string output, string stage, ClipDetails originalDetails,
        ClipDetails outputDetails, CancellationToken ct, Action? afterOriginalMoved = null, bool automatic = false)
    {
        lock (Transactions) return CommitCore(original, output, stage, originalDetails, outputDetails, ct, afterOriginalMoved, automatic);
    }

    private Receipt CommitCore(MediaSource original, string output, string stage, ClipDetails originalDetails,
        ClipDetails outputDetails, CancellationToken ct, Action? afterOriginalMoved, bool automatic)
    {
        var produced = MediaSource.Capture(stage);
        string? store = null, beforeHash = null, afterHash = null;
        string stageDirectory = Path.GetDirectoryName(produced.Path)!;
        if (storage != null && Paths.Equals(stageDirectory, Path.GetDirectoryName(original.Path)))
            throw new ExportException("The replacement was staged beside the clip. Nothing was replaced.");
        if (!Paths.Equals(stageDirectory, Path.GetDirectoryName(original.Path)))
        {
            // Managed: the stage must already be in the storage this receipt names.
            store = StagingDirectory(original.Path);
            if (!Paths.Equals(store, stageDirectory)) throw new ExportException("The replacement was not staged in Muninn storage.");
            if (Volume(original.Stamp) != Volume(produced.Stamp))
            {
                using (var held = original.OpenVerified(sequential: true)) beforeHash = LibraryFiles.HashMedia(held, ct);
                using (var held = produced.OpenVerified(sequential: true)) afterHash = LibraryFiles.HashMedia(held, ct);
            }
        }
        var r = new Receipt(Guid.NewGuid(),original.Path,Path.GetFullPath(output),produced.Path,original.Stamp,produced.Stamp,originalDetails,outputDetails,store,beforeHash,afterHash);
        Validate(r);
        using var directory = LibraryFiles.OpenSafeDirectory(Path.GetDirectoryName(r.Original)!);
        using var storeDirectory = r.Managed ? LibraryFiles.OpenSafeDirectory(r.Store!) : null;
        original.Verify();
        if (!Paths.Equals(r.Original,r.Output) && !Missing(r.Output)) throw new ExportException("Replacement destination already exists.");
        SharedReplaySourceProtection.RequireStableDestructivePath(r.Original);
        SharedReplaySourceProtection.RequireStableDestructivePath(r.Stage);
        ct.ThrowIfCancellationRequested();
        Write(r);
        if (automatic) Mark(r, "automatic");
        Checkpoint("receipt");
        bool retained = false;
        try
        {
            // A cross-volume copy leaves the original in place, so it may still be cancelled.
            retained = Transfer(r, "backup", r.Original, true, r.Backup, r.CrossVolume ? ct : CancellationToken.None);
        }
        catch (Exception ex) when (ex is not HaltedException) { Recover(r, _=>true); throw; }
        // The original never left its path: recovery only discards an incomplete copy and closes the receipt.
        if (!retained)
        {
            Recover(r, _=>true);
            throw new ExportException("Could not retain the verified original; it was not replaced.");
        }
        // No cancellation after the original leaves its path: finish or recover the transaction.
        try
        {
            if (r.CrossVolume && !Retire(r, r.Original, true, r.Backup))
                throw new ExportException("Could not replace the verified original; it was kept.");
            Checkpoint("original-retired");
            afterOriginalMoved?.Invoke();
            if (!Transfer(r, "output", r.Stage, false, r.Output, CancellationToken.None)) throw new ExportException("Could not publish the verified edit.");
            Checkpoint("output-published");
            WriteVerified(r, r.Output, false, r.OutputDetails);
            Mark(r,"committed");
        }
        catch (Exception ex) when (ex is not HaltedException)
        {
            Mark(r,"rollback"); Recover(r, _=>true, rollbackPublished:true);
            throw;
        }
        RetireStage(r);
        return r;
    }

    // The private export stage is redundant once the verified edit is published.
    private void RetireStage(Receipt r)
    {
        if (!r.CrossVolume || !Marked(r, "committed")) return;
        try { Retire(r, r.Stage, false, r.Output); }
        catch (Exception ex) when (LibraryFiles.IsAccessError(ex) || ex is ExportException)
        { Log.Failure(DiagnosticCategory.Editor, "Replacement stage cleanup deferred", ex); }
    }

    internal void Undo(Receipt r, CancellationToken ct)
    {
        lock (Transactions) UndoCore(r, ct);
    }

    private void UndoCore(Receipt r, CancellationToken ct)
    {
        Validate(r);
        using var directory = LibraryFiles.OpenSafeDirectory(Path.GetDirectoryName(r.Original)!);
        using var storeDirectory = r.Managed ? LibraryFiles.OpenSafeDirectory(r.Store!) : null;
        if (Holds(r,r.Backup,true)==null || Holds(r,r.Output,false)==null ||
            (!Paths.Equals(r.Original,r.Output) && !Missing(r.Original)) || !Missing(r.Parked))
            throw new ExportException("Replacement or backup changed. Nothing was moved.");
        ct.ThrowIfCancellationRequested();
        bool parked;
        try { parked = Transfer(r, "parked", r.Output, false, r.Parked, r.CrossVolume ? ct : CancellationToken.None); }
        catch (OperationCanceledException) { DiscardPartials(r); throw; }
        if (!parked) throw new ExportException("Could not move the edited version.");
        Mark(r,"undo");
        Checkpoint("undo-marked");
        // Both versions remain retained for verified recovery if a later step fails.
        if (r.CrossVolume && !Retire(r, r.Output, false, r.Parked)) throw new ExportException("Could not move the edited version.");
        Checkpoint("edit-retired");
        if (!Transfer(r, "restore", r.Backup, true, r.Original, CancellationToken.None)) throw new ExportException("Could not restore the verified original.");
        Checkpoint("original-restored");
        WriteVerified(r, r.Original, true, r.OriginalDetails);
        Mark(r,"done");
    }
    internal void RecoverAll(Func<string,bool> allowed)
    {
        if (!Directory.Exists(journal) || LibraryFiles.InspectPath(journal,true)!=ClipAvailability.Available) return;
        foreach (string p in Directory.EnumerateFiles(journal,"*.json"))
            if (Guid.TryParseExact(Path.GetFileNameWithoutExtension(p),"N",out var id) && Read(id) is { } r)
                try { lock (Transactions) Recover(r,allowed); }
                catch(Exception ex) when (LibraryFiles.IsAccessError(ex) || ex is ExportException)
                { Log.Event(DiagnosticCategory.Editor,"Replacement recovery needs manual attention; retained all files.",DiagnosticSeverity.Warning); }
    }
    private void Recover(Receipt r, Func<string,bool> allowed, bool rollbackPublished=false)
    {
        if (!allowed(r.Original) || !allowed(r.Output) || Marked(r,"done")) return;
        // An interrupted copy (including an unfinished undo of a committed edit) is ours to discard first.
        if (r.Managed) DiscardPartials(r);
        bool reversing = rollbackPublished || Marked(r,"undo") || Marked(r,"rollback") || Holds(r,r.Parked,false)!=null;
        if (Marked(r,"committed") && !reversing) { RetireStage(r); return; }
        using var directory = LibraryFiles.OpenSafeDirectory(Path.GetDirectoryName(r.Original)!);
        using var storeDirectory = r.Managed ? LibraryFiles.OpenSafeDirectory(r.Store!) : null;
        if (Holds(r,r.Original,true)!=null)
        {
            if (reversing || Holds(r,r.Parked,false)!=null) WriteVerified(r,r.Original,true,r.OriginalDetails);
            Mark(r,"done");
            return;
        }
        if (Holds(r,r.Backup,true)==null) return;
        if (Holds(r,r.Output,false)!=null)
        {
            if (!reversing)
            {
                WriteVerified(r,r.Output,false,r.OutputDetails);
                Mark(r,"committed");
                RetireStage(r);
                return;
            }
            if (Holds(r,r.Parked,false)==null && !Transfer(r,"parked",r.Output,false,r.Parked,CancellationToken.None)) return;
            if (r.CrossVolume && !Retire(r,r.Output,false,r.Parked)) return;
        }
        else if (!reversing && r.Managed && Missing(r.Original) && Missing(r.Output) && Holds(r,r.Stage,false)!=null)
        {
            // The original already left its path and the verified edit is still staged: finish the replacement.
            if (Transfer(r,"output",r.Stage,false,r.Output,CancellationToken.None))
            {
                WriteVerified(r,r.Output,false,r.OutputDetails);
                Mark(r,"committed");
                RetireStage(r);
                return;
            }
        }
        if (Missing(r.Original) && Missing(r.Output) && Transfer(r,"restore",r.Backup,true,r.Original,CancellationToken.None))
        {
            WriteVerified(r,r.Original,true,r.OriginalDetails);
            Mark(r,"done");
        }
    }
}
