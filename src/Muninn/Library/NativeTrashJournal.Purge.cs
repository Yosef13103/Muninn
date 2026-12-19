using Muninn.Media;

namespace Muninn.Library;

/// <summary>Where a Deleted entry's retained bytes stand, judged without trusting the drive letter.</summary>
internal enum RetainedState
{
    /// <summary>The exact retained file is present.</summary>
    Available,
    /// <summary>Its volume is mounted and the file is gone: removed outside Muninn.</summary>
    Missing,
    /// <summary>Something else occupies the retained path; it is never deleted by Muninn.</summary>
    Changed,
    /// <summary>The volume is absent, a different disk, or unreadable: the bytes may still exist.</summary>
    Offline,
    /// <summary>A permanent delete was interrupted after intent; the file is gone from a mounted volume.</summary>
    Interrupted,
}

internal sealed partial class NativeTrashJournal
{
    /// <summary>Per-entry outcome: purged, forgotten, refused (nothing deleted), uncertain, not-found or skipped (not attempted).</summary>
    internal sealed record ItemResult(Guid Id, string Outcome, string? Reason, long ReclaimedBytes);
    internal sealed record Report(ItemResult[] Items, bool Cancelled)
    {
        internal int Completed => Items.Count(i => i.Outcome is "purged" or "forgotten");
        internal long ReclaimedBytes => Items.Sum(i => i.ReclaimedBytes);
    }
    internal sealed record Target(Guid Id, FileStamp? Expected = null);

    private bool Closed(Receipt r) => Marked(r, "done") || Marked(r, "purged") || Marked(r, "forgotten");

    private static string? VolumeOf(FileStamp stamp) => stamp.Identity?.Split(':')[0];

    private RetainedState Classify(Receipt r, out FileStamp? retained)
    {
        retained = Match(r.Retained, r.Before);
        if (retained != null) return RetainedState.Available;
        var file = LibraryFiles.InspectPath(r.Retained, false);
        // The retained file lived on the same volume as the trashed original. Only that mounted
        // volume can prove absence; another disk under the same letter proves nothing.
        string? root = Path.GetPathRoot(r.Retained);
        string? mounted = root == null ? null : LibraryFiles.RootVolume(root);
        if (mounted == null || mounted != VolumeOf(r.Before)) return RetainedState.Offline;
        if (file == ClipAvailability.Available) return RetainedState.Changed;
        if (file != ClipAvailability.Missing) return RetainedState.Offline;
        return Marked(r, "purging") ? RetainedState.Interrupted : RetainedState.Missing;
    }

    private static bool CanForgetState(RetainedState state) =>
        state is RetainedState.Missing or RetainedState.Changed or RetainedState.Interrupted;

    private static string? StateReason(RetainedState state, bool purging = false) => state switch
    {
        RetainedState.Changed when purging => "Deletion was interrupted and a different file now occupies the retained location; Muninn will not delete it. Forget this entry to clear it.",
        RetainedState.Missing => "The retained file was removed outside Muninn. Forget this entry to clear it.",
        RetainedState.Changed => "A different file now occupies the retained location; Muninn will not delete it. Forget this entry to clear it.",
        RetainedState.Interrupted => "A permanent delete was interrupted and the file is already gone. Forget this entry to clear it.",
        RetainedState.Offline => "The drive holding this retained clip is unavailable. Reconnect it to delete or restore.",
        _ => null,
    };

    // A brief retry absorbs a preview or thumbnail that is closing as the user confirms.
    private static T? Retry<T>(Func<T?> attempt, CancellationToken token) where T : class
    {
        for (int i = 0; ; i++)
        {
            if (attempt() is { } value) return value;
            if (i == 4) return null;
            token.WaitHandle.WaitOne(100);
            token.ThrowIfCancellationRequested();
        }
    }

    /// <summary>Delete exactly one retained file after its identity, link count, ownership and (optionally) the
    /// identity the user saw are verified. Returns the reclaimed bytes. Throws ExportException when refused.</summary>
    internal long PurgeExact(Guid id, FileStamp? expected, Func<string, bool> allowed, CancellationToken token)
    {
        var r = Read(id) ?? throw new ExportException("Trash receipt is unavailable.");
        if (Closed(r)) throw new ExportException("Trash entry is no longer available.");
        var state = Classify(r, out var retained);
        if (PurgeBlock(r, allowed(r.Original), retained) is { } reason)
            throw new ExportException(retained == null && StateReason(state, Marked(r, "purging")) is { } why ? why : reason);
        var stamp = retained!.Value;
        if (expected is { } seen && seen != stamp)
            throw new ExportException("This entry changed since it was shown. Nothing was deleted.");
        // Never delete bytes that are an active clip again (restored or relinked outside Deleted).
        if (Match(r.Original, r.Before) != null)
            throw new ExportException("This clip is back in the library. Nothing was deleted.");
        using var ownership = Retry(() => MediaOwnership.Current.TryReserveVisibility([new(r.Retained, stamp), new(r.Original, r.Before)]), token)
            ?? throw new ExportException("Clip is in use by another media operation (for example a preview). Nothing was deleted.");
        Recording.SharedReplaySourceProtection.RequireStableDestructivePath(r.Retained);
        token.ThrowIfCancellationRequested();
        // Persist intent before irreversible unlink. A missing file after an
        // interruption is unresolved, not evidence that we reclaimed its bytes.
        Mark(r, "purging");
        if (Retry(() => LibraryFiles.TryDeleteVerified(r.Retained, stamp, requireSingleLink: true) ? "deleted" : null, token) == null)
            throw new ExportException("Retained clip changed, is shared or locked. Nothing was deleted.");
        try { Mark(r, "purged"); }
        catch (Exception ex) when (LibraryFiles.IsAccessError(ex))
        { throw new ExportException("Retained file was deleted, but the recovery receipt update failed. Disk space reclaimed is unknown."); }
        return stamp.Bytes;
    }

    /// <summary>Clear an entry whose retained bytes are definitely gone or replaced. Never touches any media file.</summary>
    internal void Forget(Guid id, Func<string, bool> allowed)
    {
        var r = Read(id) ?? throw new ExportException("Trash receipt is unavailable.");
        if (Closed(r)) throw new ExportException("Trash entry is no longer available.");
        if (!allowed(r.Original)) throw new ExportException("Original location is no longer allowed.");
        if (Marked(r, "restoring") && Match(r.Original, r.Before) != null)
            throw new ExportException("Finish the interrupted restore instead; the clip is back in place.");
        var state = Classify(r, out _);
        if (!CanForgetState(state))
            throw new ExportException(state == RetainedState.Available
                ? "The retained clip still exists. Restore it or delete it permanently."
                : StateReason(state) ?? "This entry cannot be cleared now.");
        Mark(r, "forgotten");
    }

    /// <summary>Exact one-item or selected-set purge with a truthful result per entry, in the given order.</summary>
    internal Task<Report> PurgeAsync(IReadOnlyList<Target> targets, bool confirmed, Func<string, bool> allowed, CancellationToken token)
    {
        if (!confirmed) throw new ExportException("Confirm irreversible Delete Permanently first.");
        return RunAsync(targets, t => { long bytes = PurgeExact(t.Id, t.Expected, allowed, token); return new(t.Id, "purged", null, bytes); }, token);
    }

    /// <summary>Every currently purgeable entry in scope, frozen with the identity shown at the start. Missing,
    /// changed, offline, shared and restoring entries are reported as refused, never deleted.</summary>
    internal Task<Report> PurgeAllAsync(bool confirmed, Func<string, bool> allowed, CancellationToken token, int retentionDays = TrashRetentionPolicy.DefaultDays)
    {
        if (!confirmed) throw new ExportException("Confirm irreversible Delete Permanently first.");
        var inventory = Inventory(allowed, token, retentionDays);
        var refused = inventory.Where(e => !e.CanPurge).Select(e => new ItemResult(e.Id, "refused", e.PurgeBlockReason, 0)).ToArray();
        var targets = inventory.Where(e => e.CanPurge).Select(e => new Target(e.Id, e.RetainedStamp)).ToArray();
        return RunAsync(targets, t => { long bytes = PurgeExact(t.Id, t.Expected, allowed, token); return new(t.Id, "purged", null, bytes); }, token, refused);
    }

    /// <summary>Forget the selected definitely-missing or changed entries; other media is never touched.</summary>
    internal Task<Report> ForgetAsync(IReadOnlyList<Guid> ids, Func<string, bool> allowed, CancellationToken token) =>
        RunAsync(ids.Select(id => new Target(id)).ToArray(), t => { Forget(t.Id, allowed); return new(t.Id, "forgotten", null, 0); }, token);

    private static Task<Report> RunAsync(IReadOnlyList<Target> targets, Func<Target, ItemResult> apply, CancellationToken token, ItemResult[]? prefix = null)
    {
        var frozen = targets.ToArray();
        if (frozen.Any(t => t.Id == Guid.Empty) || frozen.Select(t => t.Id).Distinct().Count() != frozen.Length)
            throw new ArgumentException("Select distinct Deleted entries.");
        return Task.Run(() =>
        {
            var results = new List<ItemResult>(prefix ?? []);
            bool cancelled = false;
            foreach (var target in frozen)
            {
                if (cancelled || token.IsCancellationRequested)
                {
                    cancelled = true;
                    results.Add(new(target.Id, "skipped", "Cancelled before this entry was attempted.", 0));
                    continue;
                }
                try { results.Add(apply(target)); }
                catch (OperationCanceledException) when (token.IsCancellationRequested)
                {
                    cancelled = true;
                    results.Add(new(target.Id, "skipped", "Cancelled before this entry was changed.", 0));
                }
                catch (ExportException ex) when (ex.Message.StartsWith("Retained file was deleted,", StringComparison.Ordinal))
                { results.Add(new(target.Id, "uncertain", ex.Message, 0)); }
                catch (Exception ex) when (ex is ExportException or LibraryConflictException)
                { results.Add(new(target.Id, ex.Message == "Trash receipt is unavailable." ? "not-found" : "refused", ex.Message, 0)); }
                catch (Exception ex)
                {
                    Log.Failure(DiagnosticCategory.Library, "Deleted entry operation incomplete", ex);
                    results.Add(new(target.Id, "refused", MediaJobFailure.From(ex, "commit").Message, 0));
                }
            }
            return new Report(results.ToArray(), cancelled);
        });
    }
}
