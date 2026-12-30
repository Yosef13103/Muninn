using System.Resources;
using System.Windows;
using Muninn.Media;
using Muninn.Library;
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
    internal sealed record Transfer(PendingReplays Registry, PendingReplayOutput Output)
    {
        internal TaskCompletionSource Verified { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    internal sealed record Entry(long Id, ReplaySaveReceipt Receipt, MediaSource? Source)
    {
        internal Transfer? PendingTransfer { get; init; }
        internal PendingReplayOutput? Pending => PendingTransfer?.Output;
        internal MediaSource? CopySource => Source ?? (Pending?.Available == true ? Pending.Source : null);
    }
    internal Entry? LastPublication => entries.LastOrDefault();
    private readonly List<Entry> entries = [];
    // AppHost runs one automatic remux at a time. Only its verified replacement
    // can redirect a clipboard request that raced the original file's retirement.
    internal Func<MediaSource, Task?>? AutomaticRemux { private get; set; }
    internal int Version { get; private set; }
    internal MediaSource? Latest => entries.LastOrDefault()?.Source;
    internal Entry? Find(long id) => entries.Find(e => e.Id == id);

    internal void Publish(long id, ReplaySaveReceipt receipt, PendingReplays? registry = null)
    {
        if (Find(id) != null) return;
        if (entries.Count == ShellActivityHistory.DefaultCapacity)
        {
            entries[0].PendingTransfer?.Verified.TrySetCanceled();
            entries.RemoveAt(0);
        }
        registry ??= PendingReplays.Current;
        entries.Add(new(id, receipt, null)
        {
            PendingTransfer = registry.OutputFor(receipt) is { } pending ? new(registry, pending) : null
        });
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
        var original = entries[index];
        entries[index] = original with { Source = source, PendingTransfer = null };
        original.PendingTransfer?.Verified.TrySetResult();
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

    internal static (Guid Id, Task<MediaJobView> Completion) Submit(MediaSource source, SharingProfile profile, MediaJobs jobs,
        PendingReplayOutput? pending = null)
    {
        if (pending == null) return ClipSharing.SubmitShare(source.Path, profile, null, jobs, expected: source);
        using var admission = pending.Acquire();
        if (!pending.Allows(source)) throw new ExportException(CopyText.Get("Unavailable"));
        return ClipSharing.SubmitShare(source.Path, profile, null, jobs, expected: source,
            allowed: () => pending.Allows(source), pending: pending);
    }

    // A menu can outlive placement or automatic remux. Resolve its original
    // activity ID on the dispatcher, never the newest publication.
    internal Task CopyAsync(Entry selected, SharingProfile profile)
    {
        if (!Allowed) return Task.CompletedTask;
        return CopySelectedAsync(selected, profile, MediaJobs.Current, Begin, ClipSharing.CopyVerifiedShareAsync, ClipSharing.Notify);

        static Func<bool> Begin()
        {
            var requested = ClipSharing.BeginClipboardCopy();
            return () => Allowed && requested();
        }
    }

    internal async Task CopySelectedAsync(Entry selected, SharingProfile profile, MediaJobs jobs, Func<Func<bool>> begin,
        Func<string, Func<bool>, Task<bool>> copy, Action<string, string, bool> notify)
    {
        // Claim the clipboard before checking placement. A delayed click still supersedes older copies.
        var requested = begin();
        try
        {
            var current = Resolve();
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            using var reader = current.PendingTransfer is { } transfer && current.Receipt.ArchiveJobId is Guid id
                ? await Task.Run(() => transfer.Registry.AcquireForOpenAsync(id, deadline.Token), deadline.Token)
                : null;
            if (!requested()) return;
            if (current.PendingTransfer is { } waiting && reader == null)
            {
                // The worker can release the SSD journal before OnReplaySaved runs on the dispatcher.
                // Never fall back to an unverified path or to the latest tray publication.
                if (!waiting.Output.Allows(waiting.Output.Source)) throw new ExportException(CopyText.Get("Unavailable"));
                await waiting.Verified.Task.WaitAsync(deadline.Token);
            }
            if (!requested()) return;
            current = Resolve();
            if (current.CopySource is not { } source ||
                (current.Pending != null && reader?.Item.Source != source))
                throw new ExportException(CopyText.Get("Unavailable"));
            (Guid Id, Task<MediaJobView> Completion) job;
            try
            {
                job = await Task.Run(() => Submit(source, profile, jobs, current.Pending), deadline.Token);
            }
            catch (Exception ex) when (current.Source != null && ex is ExportException or IOException)
            {
                // Prefer immediate admission while the MKV is still readable. If it
                // was just retired, wait for the dispatcher to bind the exact MP4.
                if (!requested()) return;
                if (Resolve().Source == source)
                {
                    // An unrelated failure (e.g. a full queue) with the original still
                    // available should be reported immediately, not delayed by conversion.
                    if (AutomaticRemux == null || await Task.Run(() => File.Exists(source.Path), deadline.Token)) throw;
                    if (AutomaticRemux?.Invoke(source) is { IsCompleted: false } remux)
                        await remux.WaitAsync(deadline.Token);
                }
                if (!requested()) return;
                if (Resolve().Source is not { } replacement || replacement == source) throw;
                job = await Task.Run(() => Submit(replacement, profile, jobs), deadline.Token);
            }
            reader?.Dispose(); // The queue now holds its own lease.
            if (requested()) notify(CopyText.Get("Queued"), profile.Description, false);
            await CompleteAsync(job.Id, job.Completion, requested, copy, notify);
        }
        catch (Exception ex)
        {
            Log.Failure(DiagnosticCategory.Editor, "Published clip share failed", ex);
            if (requested()) notify(CopyText.Get("Failed"), CopyText.Get("Retry"), true);
        }

        Entry Resolve() => Find(selected.Id) is { } current && current.Receipt == selected.Receipt
            ? current : throw new ExportException(CopyText.Get("Unavailable"));
    }
}
