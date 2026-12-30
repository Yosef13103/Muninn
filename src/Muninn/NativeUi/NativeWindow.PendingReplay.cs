using Muninn.Library;
using Muninn.Recording;
using Muninn.Web;

namespace Muninn.NativeUi;

public partial class NativeWindow
{
    // Activity and Transfers may be clicked just as the draft moves to the HDD.
    // Resolve the exact committed file through the normal editable library route.
    internal static async Task<ClipDto?> ResolveMigratedClipAsync(PendingPlacement handoff,
        LibraryPageService library, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (!handoff.Migrated || handoff.Destination is not { } source || !library.CanEditPath(source.Path) ||
            Recorder.VerifyAdmission(source.Path, handoff.SessionId) != source) return null;

        using var pin = source.OpenVerified();
        var clip = await library.FindIndexedFileAsync(source.Path, token).ConfigureAwait(false);
        // ReplaySaved and the watcher can still be queued behind this click.
        if (clip == null && library.CanEditPath(source.Path) &&
            await PersonalLibrary.Current.IndexPublishedRecordingAsync(source.Path, token).ConfigureAwait(false))
        {
            library.Invalidate();
            clip = await library.FindIndexedFileAsync(source.Path, token).ConfigureAwait(false);
        }
        token.ThrowIfCancellationRequested();
        return clip != null && library.Registry.TryGetBinding(clip.Id, out _, out var current) &&
            source.Equals(current) && library.CanEditPath(source.Path) ? clip : null;
    }

    internal async Task OpenPendingReplayAsync(Guid id, string mode, Func<Task>? reopenPlaced = null)
    {
        if (closed || closingPending || transition || libraryMutation || session.MutationActive ||
            modalDepth > 0 || standaloneOpen) return;
        string target = mode switch
        {
            "Quick" or "Quick Edit" => "Quick Edit",
            "Advanced" => "Advanced",
            _ => "Watch"
        };
        if (standaloneMedia?.Pending?.Item.Id == id)
        {
            await ChangeModeAsync(target);
            return;
        }

        var originalPage = page;
        var originalClip = activeClip?.Id;
        var source = PendingSource;
        var handoff = reopenPlaced == null ? source.PlacementForOpen(id) : null;
        ClipDto? placed = null;
        PendingReplayLease? lease = null;
        standaloneOpen = true;
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
        deadline.CancelAfter(MediaLoadTimeout);
        mediaRead = deadline;
        try
        {
            // Await the worker itself even on cancellation. An abandoned result
            // would hold the archive open indefinitely.
            var selected = await Task.Run(async () =>
            {
                lease = await source.AcquireForOpenAsync(id, deadline.Token).ConfigureAwait(false);
                if (lease != null) return session.OpenPending(lease);
                if (handoff != null)
                    placed = await ResolveMigratedClipAsync(handoff, session.Library, deadline.Token).ConfigureAwait(false);
                return null;
            }, deadline.Token);
            deadline.Token.ThrowIfCancellationRequested();
            if (closed || closingPending || page != originalPage || activeClip?.Id != originalClip) return;
            if (selected == null)
            {
                if (reopenPlaced != null) await reopenPlaced();
                else if (placed != null && session.TryBoundSource(placed.Id, out var current) &&
                    current != null && current == handoff?.Destination)
                    await OpenClipAsync(placed, target);
                else Notify(UiText.Get("transfer.unavailable"));
                return;
            }
            await OpenClipAsync(selected.Clip, target, null, selected);
        }
        catch (OperationCanceledException)
        {
            if (!closed && !closingPending) Notify(UiText.Get("transfer.timeout"));
        }
        catch (Exception ex)
        {
            Log.Failure(DiagnosticCategory.Editor, "Pending replay open failed", ex);
            if (!closed && !closingPending) Notify(UiText.Get("transfer.invalid"));
        }
        finally
        {
            standaloneOpen = false;
            if (ReferenceEquals(mediaRead, deadline)) mediaRead = null;
            if (!ReferenceEquals(standaloneMedia?.Pending, lease)) lease?.Dispose();
        }
    }
}
