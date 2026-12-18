using System.Diagnostics;
using QuickClip.Mpv;
using QuickClip.Web;

namespace QuickClip.NativeUi;

public partial class NativeWindow
{
    private CancellationTokenSource? cropSampling;

    private async Task ApplyAutomaticCropAsync()
    {
        if (cropSampling is { } running)
        {
            running.Cancel();
            return;
        }
        if (!Ready || edit is not { } view || player is not { } current || info is not { } video ||
            mediaLife == null || transition || activeOverlay != null || mode == "Watch") return;

        view.FlushGesture();
        var selection = view.Selection;
        var range = view.SelectedRange;
        var initialMode = mode;
        using var sampling = CancellationTokenSource.CreateLinkedTokenSource(mediaLife.Token);
        cropSampling = sampling;
        bool Current() => !sampling.IsCancellationRequested && !closed && !closingPending &&
            !transition && view.SelectedRange == range && mode == initialMode && ReferenceEquals(player, current) && ReferenceEquals(edit, view) &&
            ReferenceEquals(view.Selection, selection) && videoCrop == null && activeOverlay == null;
        try
        {
            FinishVideoCrop(restorePreview: false);
            if (previewEdits) ApplyEditPreview();
            if (CurrentEditorPosition < range.Start || CurrentEditorPosition >= range.End - 1.5)
                RunCommand(PlaybackAction.Seek, range.Start);
            RunCommand(PlaybackAction.Play);
            view.SetCropSampling(true);
            var tracker = new AutoCropTracker();
            var clock = Stopwatch.StartNew();
            double previous = -1;
            while (clock.Elapsed.TotalSeconds < 5 && Current())
            {
                await Task.Delay(previous < 0 ? 120 : 500, sampling.Token);
                if (!Current() || !PlayingIntent) return;
                var sample = await current.SampleEditorCropAsync(video.Width, video.Height,
                    AppSettings.Current.AutoFitPreserveOverlays, sampling.Token);
                if (!Current() || !PlayingIntent) return;
                if (sample is not { } frame || frame.Time < range.Start || frame.Time >= range.End ||
                    frame.Time == previous) continue;
                if (frame.Time < previous || frame.Time - previous > 2) tracker.Reset();
                previous = frame.Time;
                tracker.Observe(frame.Observation, clock.Elapsed.TotalSeconds);
                if (tracker.Confirmed is not { } crop) continue;

                cropSampling = null;
                if (view.SetCrop(new(crop.X, crop.Y, crop.W, crop.H))) view.SetPreview(true);
                return;
            }
            if (Current()) ShowNavigationToast("No stable black bars found");
        }
        catch (OperationCanceledException) when (sampling.IsCancellationRequested) { }
        catch (Exception ex)
        {
            Log.Failure(DiagnosticCategory.Editor, "Live automatic crop failed", ex);
            if (Current()) ShowNavigationToast("Could not detect a crop");
        }
        finally
        {
            if (ReferenceEquals(cropSampling, sampling)) cropSampling = null;
            if (ReferenceEquals(edit, view))
            {
                view.SetCropSampling(false);
                if (previewEdits && ReferenceEquals(player, current) && videoCrop == null &&
                    !closed && !transition && mode != "Watch") ApplyEditPreview();
            }
        }
    }
}
