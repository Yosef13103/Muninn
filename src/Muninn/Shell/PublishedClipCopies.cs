using System.Resources;
using System.Windows;
using Muninn.Media;
using Muninn.NativeUi;
using Muninn.Recording;

namespace Muninn.Shell;

internal static class CopyText
{
    private static readonly ResourceManager Strings = new("Muninn.Shell.CopyStrings", typeof(CopyText).Assembly);
    internal static string Get(string key) => Strings.GetString(key) ?? key;
}

// Dispatcher-owned, like the tray and Activity panel. Only publication advances the tray.
// Late verification and automatic remux update the matching row in place.
internal sealed class PublishedClipCopies
{
    internal sealed record Entry(long Id, ReplaySaveReceipt Receipt, MediaSource? Source);
    private readonly List<Entry> entries = [];
    internal int Version { get; private set; }
    internal MediaSource? Latest => entries.LastOrDefault()?.Source;
    internal Entry? Find(long id) => entries.Find(e => e.Id == id);

    internal void Publish(long id, ReplaySaveReceipt receipt)
    {
        if (Find(id) != null) return;
        if (entries.Count == ShellActivityHistory.DefaultCapacity) entries.RemoveAt(0);
        entries.Add(new(id, receipt, null));
        Version++;
    }

    internal void Verify(ReplaySaveReceipt receipt)
    {
        if (receipt.ArchivePending || receipt.PublishedMedia is not { Stamp.Identity: not null } source ||
            source.Path != receipt.Path) return;
        int index = entries.FindIndex(e => e.Source == null && e.Receipt.SessionId == receipt.SessionId &&
            (receipt.ArchiveJobId is { } job
                ? e.Receipt.ArchiveJobId == job
                : e.Receipt.ArchiveJobId == null && !e.Receipt.ArchivePending &&
                  e.Receipt.Path == receipt.Path && e.Receipt.FollowUp?.SaveId == receipt.FollowUp?.SaveId &&
                  e.Receipt.FirstFrameTime == receipt.FirstFrameTime && e.Receipt.LastFrameTime == receipt.LastFrameTime));
        if (index < 0) return;
        entries[index] = entries[index] with { Source = source };
        Version++;
    }

    internal void Remux(MediaSource original, MediaSource output)
    {
        int index = entries.FindIndex(e => e.Source == original);
        if (index < 0 || output.Stamp.Identity == null) return;
        entries[index] = entries[index] with { Source = output };
        Version++;
    }

    internal static SharingProfile Profile(AppSettings settings) =>
        new(Guid.NewGuid(), CopyText.Get("Clipboard"), SharingProfiles.Default(settings).LimitMB, ShareDestination.Clipboard);

    internal static async Task CompleteAsync(Guid id, Task<MediaJobView> completion, Func<bool> current,
        Func<string, Func<bool>, Task<bool>> copy, Action<string, string, bool> notify)
    {
        var result = await completion;
        if (!current() || result.Id != id) return;
        await ClipSharing.ReportCompletionAsync(completion, notify,
            path => result.CanReveal && current() ? copy(path, current) : Task.FromResult(false));
    }

    private static bool Allowed => Application.Current is App { NativeProduction: true } && !NativePreviewGate.Protected;

    internal static (Guid Id, Task<MediaJobView> Completion) Submit(MediaSource source, SharingProfile profile, MediaJobs jobs) =>
        ClipSharing.SubmitShare(source.Path, profile, null, jobs, expected: source);

    internal static async Task CopyAsync(MediaSource source, SharingProfile profile)
    {
        if (!Allowed) return;
        var requested = ClipSharing.BeginClipboardCopy();
        try
        {
            var job = await Task.Run(() => Submit(source, profile, MediaJobs.Current));
            if (Allowed && requested()) ClipSharing.Notify(CopyText.Get("Queued"), profile.Description, false);
            await CompleteAsync(job.Id, job.Completion, () => Allowed && requested(),
                ClipSharing.CopyVerifiedShareAsync, ClipSharing.Notify);
        }
        catch (Exception ex)
        {
            Log.Failure(DiagnosticCategory.Editor, "Published clip share failed", ex);
            if (Allowed && requested()) ClipSharing.Notify(CopyText.Get("Failed"), CopyText.Get("Retry"), true);
        }
    }
}
