using System.Windows.Threading;
using Muninn.Media;
using Muninn.Web;

namespace Muninn.NativeUi;

/// <summary>
/// Throttles a failing edited preview. The same selection that just failed is not pushed at the player again
/// until a cool-down passes, so a retry loop (ready events, repeated edits, repeated toggling) cannot produce
/// an endless run of rejection and restore failures. A different selection, or an explicit user toggle, always tries.
/// </summary>
internal sealed class EditPreviewFaultGate(Func<long>? clock = null)
{
    internal static readonly long[] Backoff = [0, 2_000, 5_000, 15_000, 30_000];
    internal const long LogWindowMs = 10_000;
    private readonly Func<long> now = clock ?? (() => Environment.TickCount64);
    private readonly Dictionary<string, long> logged = [];
    private string? signature;
    private int failures;
    private long retryAt;
    internal int Failures => failures;

    /// <summary>True while an automatic application of the same failed selection should be skipped.</summary>
    internal bool Blocked(string selectionSignature) => signature == selectionSignature && failures > 0 && now() < retryAt;

    internal int RecordFailure(string selectionSignature)
    {
        if (signature != selectionSignature) { signature = selectionSignature; failures = 0; }
        failures++;
        retryAt = now() + Backoff[Math.Min(failures, Backoff.Length - 1)];
        return failures;
    }

    internal void RecordSuccess() { signature = null; failures = 0; retryAt = 0; }

    /// <summary>One diagnostic line per identical incident per window; the activity row still counts every occurrence.</summary>
    internal bool ShouldLog(string incident)
    {
        long time = now();
        if (logged.TryGetValue(incident, out long last) && time - last < LogWindowMs) return false;
        if (logged.Count >= 32) logged.Clear();
        logged[incident] = time;
        return true;
    }
}

public partial class NativeWindow
{
    private readonly EditPreviewFaultGate previewFaults = new();
    // What the user asked for. A rejected preview switches the toggle off but must not forget the request.
    private bool previewIntent = true;
    private DispatcherTimer? sourceRecoveryTimer;
    private int sourceRecoveryAttempt;
    private static readonly TimeSpan[] SourceRecoveryDelays = [TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(3), TimeSpan.FromSeconds(8)];

    private void ApplyEditPreview(bool explicitRequest = false)
    {
        if (!Ready || player == null || activeClip == null) return;
        var selection = previewEdits ? edit?.PreviewSelection : null;
        string signature = PreviewSignature(selection);
        if (selection != null && !explicitRequest && previewFaults.Blocked(signature))
        {
            // This exact selection was just rejected; leave the source playing instead of hammering the player.
            previewEdits = false;
            edit?.ClearPreview();
            return;
        }
        try
        {
            if (videoCrop != null && selection != null) selection = selection with { Crop = null, NativeParts = null, PreviewCanvas = null };
            ApplySoundAwarePreview(selection);
            previewFaults.RecordSuccess();
            EndSourceRecovery();
        }
        catch (Exception ex)
        {
            OnPreviewRejected(ex, signature);
            return;
        }
        // Scope, position and crop geometry are not the edited preview. Their failures are reported
        // on their own and never switch the Preview edits toggle off.
        try { ApplyPlaybackScope(); UpdatePlayback(); RefreshVideoCropGeometry(); }
        catch (Exception ex) when (ex is not OperationCanceledException) { ReportEditorIncident("Playback position unavailable", ex); }
    }

    private void OnPreviewRejected(Exception ex, string signature)
    {
        previewFaults.RecordFailure(signature);
        CancelSoundPreparation();
        previewEdits = false;
        edit?.ClearPreview();
        if (edit?.Selection.HasSounds == true) edit.SetSoundPreviewStatus("Added sound preview unavailable. Re-select or remove the source.");
        ReportEditorIncident("Edited preview unavailable", ex);
        if (!TryRestoreSourcePreview(quiet: false)) BeginSourceRecovery();
    }

    private bool TryRestoreSourcePreview(bool quiet)
    {
        if (player == null || activeClip == null) return false;
        try
        {
            player.ApplyEdit(activeClip.Id, null, constrainRanges: false);
            ApplyPlaybackScope();
            UpdatePlayback();
            return true;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            if (!quiet) ReportEditorIncident("Source playback restore failed", ex);
            return false;
        }
    }

    // Bounded recovery: three quiet attempts with growing delay, then one failure that says what to do.
    private void BeginSourceRecovery()
    {
        if (sourceRecoveryTimer != null || closed) return;
        sourceRecoveryAttempt = 0;
        sourceRecoveryTimer = new DispatcherTimer { Interval = SourceRecoveryDelays[0] };
        sourceRecoveryTimer.Tick += (_, _) =>
        {
            if (closed || activeClip == null || player == null) { EndSourceRecovery(); return; }
            if (!Ready) return;
            if (TryRestoreSourcePreview(quiet: true)) { EndSourceRecovery(); return; }
            if (++sourceRecoveryAttempt >= SourceRecoveryDelays.Length)
            {
                EndSourceRecovery();
                ShellActivityHistory.Current.RecordFailure("Playback needs to be reopened",
                    "The player did not accept the original preview. Reopen the clip to restore playback.");
                RefreshActivityIfOpen();
                return;
            }
            sourceRecoveryTimer!.Interval = SourceRecoveryDelays[sourceRecoveryAttempt];
        };
        sourceRecoveryTimer.Start();
    }

    private void EndSourceRecovery()
    {
        sourceRecoveryTimer?.Stop();
        sourceRecoveryTimer = null;
    }

    private void ResetPreviewRecovery()
    {
        EndSourceRecovery();
        previewFaults.RecordSuccess();
    }

    private void RefreshActivityIfOpen()
    {
        if (!closed && activityPopup?.IsOpen == true) activityPanel?.Refresh();
    }

    /// <summary>Files the incident as one failure row that counts repeats; the diagnostic log gets one line per window.</summary>
    private void ReportEditorIncident(string title, Exception ex)
    {
        string reason = ex is BridgeException ? ex.Message : ex.GetType().Name + ": " + ex.Message;
        if (previewFaults.ShouldLog(title + "|" + reason)) Log.Failure(DiagnosticCategory.Editor, title, ex);
        ShellActivityHistory.Current.RecordFailure(title, reason);
        RefreshActivityIfOpen();
    }

    // Identifies what the player was asked to show, so an unchanged request is not retried while it is failing.
    internal static string PreviewSignature(EditSelection? s) => s == null ? "source" : string.Join("|",
        s.Crop is { } c ? $"{c.X},{c.Y},{c.W},{c.H}" : "-",
        string.Join(",", s.Ranges.Select(r => $"{r.Start:0.###}-{r.End:0.###}")),
        string.Join(",", s.Tracks.Select(t => t.Index)),
        s.HasSounds ? "sound" : "",
        s.PreviewCanvas is { } canvas ? $"{canvas.W}x{canvas.H}" : "",
        s.NativeParts?.Selected.Framing != null ? "framing" : "");
}
