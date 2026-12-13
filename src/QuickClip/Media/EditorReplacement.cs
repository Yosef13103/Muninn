using System.Text.Json;
using QuickClip.Gallery;
using QuickClip.Library;
using QuickClip.Recording;

namespace QuickClip.Media;

// Durable, non-destructive replacement. A receipt is flushed before the first
// rename. No path is overwritten, no backup is removed, and recovery only
// moves a file whose full identity and content stamp match the receipt.
internal sealed class EditorReplacement(string journal)
{
    internal sealed record Receipt(Guid Id, string Original, string Output, string Stage,
        FileStamp Before, FileStamp After, ClipDetails OriginalDetails, ClipDetails OutputDetails)
    {
        internal string Backup => Path.Combine(Path.GetDirectoryName(Original)!, ".muninn-original-" + Id.ToString("N") + ".bak");
        internal string Parked => Path.Combine(Path.GetDirectoryName(Original)!, ".muninn-edited-" + Id.ToString("N") + ".bak");
    }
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
    private static bool Move(string from, FileStamp expected, string to, bool initial = false)
    {
        if (!Missing(to) || Match(from, expected) is not { } exact || (initial && exact != expected)) return false;
        SharedReplaySourceProtection.RequireStableDestructivePath(from);
        SharedReplaySourceProtection.RequireStableDestructivePath(to);
        return LibraryFiles.TryRenameVerifiedSibling(from, exact, to);
    }
    private static void Validate(Receipt r)
    {
        if (r.Id == Guid.Empty || string.IsNullOrEmpty(r.Original) || string.IsNullOrEmpty(r.Output) || string.IsNullOrEmpty(r.Stage) || r.OriginalDetails == null || r.OutputDetails == null || r.Before.Identity == null || r.After.Identity == null ||
            r.Before.Identity == r.After.Identity || r.Before.Bytes <= 0 || r.After.Bytes <= 0)
            throw new ExportException("Invalid replacement receipt.");
        string dir = Path.GetDirectoryName(r.Original)!;
        foreach (string p in new[] {r.Original, r.Output, r.Stage, r.Backup, r.Parked})
        {
            if (!Path.IsPathFullyQualified(p) || !Paths.Equals(Path.GetFullPath(p),p) ||
                !Paths.Equals(Path.GetDirectoryName(p),dir) || ClipLibrary.IsMomentsPath(p) || ClipLibrary.IsSourcePoolPath(p))
                throw new ExportException("Replacement paths must be verified local siblings.");
        }
        string ext = Path.GetExtension(r.Output).ToLowerInvariant();
        if (ext is not (".mkv" or ".mp4") || Path.GetExtension(r.Stage).ToLowerInvariant() != ext ||
            !Path.GetFileNameWithoutExtension(r.Stage).StartsWith(".quickclip-tmp-", StringComparison.Ordinal) ||
            !Guid.TryParseExact(Path.GetFileNameWithoutExtension(r.Stage)[".quickclip-tmp-".Length..], "N", out _) ||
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
    private static void WriteVerified(string path, FileStamp stamp, ClipDetails details)
    {
        var actual = Match(path, stamp) ?? throw new ExportException("Replacement identity changed.");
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

    internal Retained[] Inventory(Func<string,bool> allowed)
    {
        return Receipts(allowed).Select(r =>
        {
            var backupStamp=Match(r.Backup,r.Before);
            var parkedStamp=Match(r.Parked,r.After);
            bool backup = backupStamp!=null;
            bool parked = parkedStamp!=null;
            bool restored = Marked(r,"done") && Match(r.Original,r.Before)!=null;
            bool undo = backup && Marked(r,"committed") && !Marked(r,"done") && !Marked(r,"undo") && !Marked(r,"rollback") &&
                Match(r.Output,r.After)!=null && (Paths.Equals(r.Original,r.Output) || Missing(r.Original)) && Missing(r.Parked);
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
        var stamp = Match(path,expected) ?? throw new ExportException("Replacement index recovery needs attention.");
        using var held = new MediaSource(path,stamp).OpenVerified();
        await sync(path,restored ? expected : null,ct);
        Mark(r,phase);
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
        return Directory.EnumerateFiles(journal,"*.json").Select(p => Guid.TryParseExact(Path.GetFileNameWithoutExtension(p),"N",out var id) ? Read(id) : null)
            .OfType<Receipt>().Where(r=>allowed(r.Output) && Marked(r,"committed") && !Marked(r,"done") && !Marked(r,"undo") && !Marked(r,"rollback") && Match(r.Backup,r.Before)!=null && Match(r.Output,r.After)!=null &&
                (Paths.Equals(r.Original,r.Output) || Missing(r.Original)) && Missing(r.Parked)).ToArray();
    }
    internal Receipt Commit(MediaSource original, string output, string stage, ClipDetails originalDetails,
        ClipDetails outputDetails, CancellationToken ct, Action? afterOriginalMoved = null)
    {
        var produced = MediaSource.Capture(stage);
        var r = new Receipt(Guid.NewGuid(),original.Path,Path.GetFullPath(output),produced.Path,original.Stamp,produced.Stamp,originalDetails,outputDetails);
        Validate(r);
        using var directory = LibraryFiles.OpenSafeDirectory(Path.GetDirectoryName(r.Original)!);
        original.Verify();
        if (!Paths.Equals(r.Original,r.Output) && !Missing(r.Output)) throw new ExportException("Replacement destination already exists.");
        SharedReplaySourceProtection.RequireStableDestructivePath(r.Original);
        SharedReplaySourceProtection.RequireStableDestructivePath(r.Stage);
        ct.ThrowIfCancellationRequested();
        Write(r);
        // No cancellation after the first move: finish or recover the transaction.
        ct.ThrowIfCancellationRequested();
        if (!Move(r.Original,r.Before,r.Backup, initial:true)) throw new ExportException("Could not move the verified original; it was not replaced.");
        try
        {
            afterOriginalMoved?.Invoke();
            if (!Move(r.Stage,r.After,r.Output, initial:true)) throw new ExportException("Could not publish the verified edit.");
            WriteVerified(r.Output,r.After,r.OutputDetails);
            Mark(r,"committed");
            return r;
        }
        catch
        {
            Mark(r,"rollback"); Recover(r, _=>true, rollbackPublished:true);
            throw;
        }
    }
    internal void Undo(Receipt r, CancellationToken ct)
    {
        Validate(r);
        using var directory = LibraryFiles.OpenSafeDirectory(Path.GetDirectoryName(r.Original)!);
        if (Match(r.Backup,r.Before)==null || Match(r.Output,r.After)==null ||
            (!Paths.Equals(r.Original,r.Output) && !Missing(r.Original)) || !Missing(r.Parked))
            throw new ExportException("Replacement or backup changed. Nothing was moved.");
        ct.ThrowIfCancellationRequested();
        if (!Move(r.Output,r.After,r.Parked)) throw new ExportException("Could not move the edited version.");
        Mark(r,"undo");
        try
        {
            if (!Move(r.Backup,r.Before,r.Original)) throw new ExportException("Could not restore the verified original.");
            WriteVerified(r.Original,r.Before,r.OriginalDetails);
            Mark(r,"done");
        }
        catch
        {
            // If restoration already happened, preserve both files and let recovery
            // repair metadata. Otherwise restore the still-verified edit.
            // Both versions remain retained for verified recovery.
            throw;
        }
    }
    internal void RecoverAll(Func<string,bool> allowed)
    {
        if (!Directory.Exists(journal) || LibraryFiles.InspectPath(journal,true)!=ClipAvailability.Available) return;
        foreach (string p in Directory.EnumerateFiles(journal,"*.json"))
            if (Guid.TryParseExact(Path.GetFileNameWithoutExtension(p),"N",out var id) && Read(id) is { } r)
                try { Recover(r,allowed); }
                catch(Exception ex) when (LibraryFiles.IsAccessError(ex) || ex is ExportException)
                { Log.Event(DiagnosticCategory.Editor,"Replacement recovery needs manual attention; retained all files.",DiagnosticSeverity.Warning); }
    }
    private void Recover(Receipt r, Func<string,bool> allowed, bool rollbackPublished=false)
    {
        if (!allowed(r.Original) || !allowed(r.Output) || Marked(r,"done")) return;
        bool reversing = rollbackPublished || Marked(r,"undo") || Marked(r,"rollback") || Match(r.Parked,r.After)!=null;
        if (Marked(r,"committed") && !reversing) return;
        using var directory = LibraryFiles.OpenSafeDirectory(Path.GetDirectoryName(r.Original)!);
        if (Match(r.Original,r.Before)!=null)
        {
            if (reversing || Match(r.Parked,r.After)!=null) WriteVerified(r.Original,r.Before,r.OriginalDetails);
            Mark(r,"done");
            return;
        }
        if (Match(r.Backup,r.Before)==null) return;
        if (Match(r.Output,r.After)!=null)
        {
            if (!reversing)
            {
                WriteVerified(r.Output,r.After,r.OutputDetails);
                Mark(r,"committed");
                return;
            }
            if (!Move(r.Output,r.After,r.Parked)) return;
        }
        if (Missing(r.Original) && Missing(r.Output) && Move(r.Backup,r.Before,r.Original))
        {
            WriteVerified(r.Original,r.Before,r.OriginalDetails);
            Mark(r,"done");
        }
    }
}