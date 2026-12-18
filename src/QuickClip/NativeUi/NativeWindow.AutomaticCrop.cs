using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using QuickClip.Media;

namespace QuickClip.NativeUi;

public partial class NativeWindow
{
    private async Task ApplyAutomaticCropAsync()
    {
        if(edit is not {} view || activeClip is not {} clip || mediaLife == null || transition || activeOverlay != null)return;
        view.FlushGesture();
        var selection=view.Selection;
        var token=mediaLife.Token;
        try
        {
            var plan=await PreviewAutomaticCropAsync(clip.Id,selection,token);
            if(plan==null || token.IsCancellationRequested || closed || closingPending ||
                !ReferenceEquals(edit,view) || !ReferenceEquals(view.Selection,selection) || activeClip?.Id!=clip.Id)return;
            FinishVideoCrop(restorePreview:false);
            view.ApplyCropPlan(plan.Selection);
            view.SetPreview(true);
        }
        catch(OperationCanceledException) when(token.IsCancellationRequested) { }
        catch(Exception ex)
        {
            Log.Failure(DiagnosticCategory.Editor,"Automatic crop analysis failed",ex);
            Notify(ex is ExportException?ex.Message:"Automatic crop could not be applied.");
        }
    }

    private async Task<AutomaticCropPlan?> PreviewAutomaticCropAsync(string id, EditSelection selection, CancellationToken token)
    {
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(token);
        var panel = new StackPanel();
        var status = T("Checking the selected ranges for black bars…", 13, "Fg2");
        status.TextWrapping = TextWrapping.Wrap;
        panel.Children.Add(status);
        var bar = new ProgressBar { Maximum = 1, Height = 6, Margin = new Thickness(0, 12, 0, 8) };
        Auto(bar, "AutomaticCropProgress", "Automatic crop analysis");
        panel.Children.Add(bar);
        NativeOverlaySession? session = null;
        Button? confirm = null;
        var dialog = ShowInWindowOverlayAsync("Auto crop", 560, overlay =>
        {
            session = overlay;
            overlay.FixedHeader = T("Auto crop", 18, "Fg1", true);
            var actions = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Right };
            var back = Btn("Cancel", () => overlay.RequestDismiss(false), null, "StandardButton", 32, "CancelAutomaticCrop");
            actions.Children.Add(back);
            confirm = Btn("Apply crop", overlay.Complete, null, "PrimaryButton", 32, "ConfirmAutomaticCrop");
            confirm.Margin = new Thickness(8, 0, 0, 0);
            confirm.IsEnabled = false;
            actions.Children.Add(confirm);
            overlay.InitialFocus = back;
            overlay.AllowQuitDismiss = () => true;
            overlay.FixedActions = actions;
            return panel;
        });
        if (session == null || confirm == null) return null;
        using var close = token.Register(() => session.CancelLifetime());
        try
        {
            bool preserve = AppSettings.Current.AutoFitPreserveOverlays;
            var progress = new Progress<double>(value => bar.Value = value);
            var analysis = MediaEditor.PreviewAutomaticCropAsync(id, selection, preserve, progress, cancel.Token);
            if (await Task.WhenAny(dialog, analysis) == dialog) cancel.Cancel();
            var plan = await analysis;
            if (dialog.IsCompleted) return null;
            bar.Visibility = Visibility.Collapsed;
            string policy = preserve ? "Keeps detected overlays." : "Overlays in black bars may be removed.";
            status.Text = $"Review the crop for each part, then apply it to the editor preview. {policy}";
            var parts = plan.Selection.NativeParts!.Parts;
            for (int i = 0; i < parts.Length; i++)
            {
                var part = parts[i];
                bool manual = selection.NativeParts is { } original ? original.Parts[i].Crop != null : selection.Crop != null;
                string label = part.Crop == null ? "Full frame" : manual ? "Manual crop" : "Automatic crop";
                var title = T($"Part {i + 1}  ·  {part.Range.Start:0.###}–{part.Range.End:0.###} s  ·  {label}", 13, "Fg1", true);
                title.Margin = new Thickness(0, 14, 0, 6);
                panel.Children.Add(title);
                var frame = plan.Previews[i];
                var bitmap = BitmapSource.Create(frame.Width, frame.Height, 96, 96, PixelFormats.Bgr24, null, frame.Pixels, frame.Width * 3);
                panel.Children.Add(new Image { Source = bitmap, MaxHeight = 270, Stretch = Stretch.Uniform });
            }
            confirm.IsEnabled = true;
            return await dialog == true ? plan : null;
        }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested && !token.IsCancellationRequested)
        {
            return null;
        }
        finally
        {
            session.RequestDismiss(false);
            await dialog;
        }
    }
}
