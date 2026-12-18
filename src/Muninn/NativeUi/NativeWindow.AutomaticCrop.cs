using Muninn.Media;
using Muninn.Web;

namespace Muninn.NativeUi;

public partial class NativeWindow
{
    private CancellationTokenSource? cropSampling;
    private sealed record CachedScan(MediaSource Source, MediaRange Range, EditCrop? Crop, bool Preserve,
        VideoStreamInfo Video, FrameAnalysis Analysis);
    private CachedScan? lastScan;

    private async Task ApplyAutomaticCropAsync(bool dynamicZoom)
    {
        if (cropSampling is { } running) { running.Cancel(); return; }
        if (!Ready || edit is not { } view || player is not { } current || activeClip is not {} clip ||
            mediaLife == null || transition || activeOverlay != null || mode == "Watch") return;
        view.FlushGesture();
        FinishVideoCrop(restorePreview:true);
        var selection = view.Selection;
        var parts = view.Parts;
        var part = parts.Selected;
        var initialMode = mode;
        bool preserve = AppSettings.Current.AutoFitPreserveOverlays;
        using var sampling = CancellationTokenSource.CreateLinkedTokenSource(mediaLife.Token);
        cropSampling = sampling;
        bool Current() => !sampling.IsCancellationRequested && !closed && !closingPending && !transition &&
            mode == initialMode && ReferenceEquals(player,current) && ReferenceEquals(edit,view) &&
            ReferenceEquals(view.Selection,selection) && view.Parts.SelectedId == part.Id &&
            AppSettings.Current.AutoFitPreserveOverlays == preserve && videoCrop == null && activeOverlay == null;
        try
        {
            view.SetCropSampling(true);
            var token = sampling.Token;
            var (source,_) = await MediaLibrary.ResolveEditAsync(clip.Id,token);
            if (!Current()) return;
            var progress = new Progress<double>(value => { if (Current()) view.FrameProgress(value); });
            if (lastScan is not {} scan || scan.Source != source || scan.Range != part.Range ||
                scan.Crop != part.Crop || scan.Preserve != preserve)
            {
                var result = await Task.Run(() => AutomaticCropExport.AnalyzePartAsync(source,part,preserve,progress,token),token);
                if (!Current()) return;
                scan = lastScan = new(source,part.Range,part.Crop,preserve,result.Video,result.Analysis);
            }
            await Task.Run(source.Verify,token);
            if (!Current()) return;
            var resolved = scan.Analysis.Apply(parts,dynamicZoom,scan.Video,view.SeparateOutputs);
            cropSampling = null;
            if (dynamicZoom) view.SetFraming(resolved.Selected.Framing);
            else if (view.SetCrop(resolved.Selected.Crop)) view.SetPreview(true);
        }
        catch (OperationCanceledException) when (sampling.IsCancellationRequested) { }
        catch (ExportException ex) { if (Current()) ShowNavigationToast(ex.Message); }
        catch (Exception ex)
        {
            Log.Failure(DiagnosticCategory.Editor,"Auto Frame analysis failed",ex);
            if (Current()) ShowNavigationToast("Could not analyze this Part. Framing unchanged.");
        }
        finally
        {
            if (ReferenceEquals(cropSampling,sampling)) cropSampling = null;
            if (ReferenceEquals(edit,view)) view.SetCropSampling(false);
        }
    }
}
