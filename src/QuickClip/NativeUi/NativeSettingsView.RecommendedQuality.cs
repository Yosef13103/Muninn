using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using QuickClip.Recording;

namespace QuickClip.NativeUi;

internal sealed partial class NativeSettingsView
{
    private void BuildRecommendedQuality(GroupUi group, AppSettings settings)
    {
        var panel = new StackPanel();
        panel.Children.Add(Text("A good place to start", "Fg1", 15, FontWeights.SemiBold));
        panel.Children.Add(Note("Clear video with reasonable file sizes. Check your PC to find a supported starting point."));
        var metrics = new WrapPanel { Margin = new Thickness(0, 8, 0, 6), Visibility = Visibility.Collapsed };
        TextBlock Metric(string label)
        {
            var words = new StackPanel();
            var value = Text("", "Fg1", 19, FontWeights.SemiBold);
            words.Children.Add(value);
            words.Children.Add(SubText(label));
            var tile = new Border { Child = words, Padding = new Thickness(12, 8, 12, 8),
                CornerRadius = new CornerRadius(8), MinWidth = 110, Margin = new Thickness(0, 0, 8, 6) };
            tile.SetResourceReference(Border.BackgroundProperty, "Sunken");
            metrics.Children.Add(tile);
            return value;
        }
        var resolution = Metric("Resolution");
        var fps = Metric("Frame rate");
        var quality = Metric("Quality");
        panel.Children.Add(metrics);
        var check = ActionButton("Check my PC", "CheckRecommendedQuality");
        var apply = ActionButton("Use this recommendation", "ApplyRecommendedQuality");
        apply.SetResourceReference(Control.StyleProperty, "PrimaryButton");
        var status = Note("Checks encoder support without recording or running a game benchmark.");
        AutomationProperties.SetAutomationId(status, "RecommendedQualityStatus");
        AutomationProperties.SetLiveSetting(status, AutomationLiveSetting.Polite);
        var buttons = new WrapPanel();
        buttons.Children.Add(apply);
        buttons.Children.Add(check);
        panel.Children.Add(buttons);
        panel.Children.Add(status);
        RecordingQualityPreferences? expected = null, recommendation = null;
        bool busy = false, applied = false;
        string message = status.Text;
        bool Admitted() => NativeWindow.LiveRecorderAllowed && panel.IsLoaded && panel.IsVisible;
        void Update()
        {
            bool live = NativeWindow.LiveRecorderAllowed;
            bool running = live && Recorder.Instance.IsRunning;
            bool stale = expected != null && expected != RecordingQualityPreferences.Read(settings);
            check.Content = recommendation == null ? "Check my PC" : "Check again";
            check.IsEnabled = live && !busy;
            apply.Visibility = recommendation != null ? Visibility.Visible : Visibility.Collapsed;
            apply.Content = applied && !stale ? "Recommendation applied" : "Use this recommendation";
            apply.IsEnabled = Admitted() && !busy && !running && !applied && recommendation != null && !stale;
            metrics.Visibility = recommendation != null ? Visibility.Visible : Visibility.Collapsed;
            if (recommendation is { } rec)
            {
                resolution.Text = rec.Resolution + "p";
                fps.Text = rec.Fps + " fps";
                quality.Text = RecordingPresets.Label(rec.Quality);
            }
            status.Text = busy ? message : stale ? "Your video settings changed. Check again for a new recommendation." :
                running && recommendation != null && !applied ? "Stop recording before applying these settings." : message;
        }
        async Task Run(bool commit)
        {
            if (!Admitted() || busy || (commit && !apply.IsEnabled)) return;
            busy = true;
            message = commit ? "Saving your settings..." : "Checking your PC...";
            Update();
            try
            {
                if (commit)
                {
                    var result = await App.Host!.RequestRecommendedQualityAsync(expected!, recommendation!);
                    message = result.Accepted ? "Saved. Applies when your next recording starts." : result.Message ?? "Could not save the recommendation.";
                    if (result.Accepted)
                    {
                        applied = true;
                        expected = RecordingQualityPreferences.Read(settings);
                        RefreshPresentation();
                    }
                }
                else
                {
                    expected = null;
                    recommendation = null;
                    applied = false;
                    var cap = await App.Host!.ReadRecordingEncoderCapabilitiesAsync();
                    if (!Admitted()) return;
                    expected = RecordingQualityPreferences.Read(settings);
                    recommendation = RecordingQualityPreferences.Recommend(cap);
                    message = recommendation != null
                        ? "Hardware encoder available. This is a starting point, not a measured game performance result."
                        : cap.Message ?? "No supported hardware encoder was found.";
                }
            }
            catch (Exception ex)
            {
                Log.Failure(DiagnosticCategory.Settings, "Recommended recording quality check failed", ex);
                message = "Could not check or save recommended quality. Your existing settings are unchanged.";
                recommendation = null;
                expected = null;
                applied = false;
            }
            finally { busy = false; Update(); }
        }
        check.Click += async (_, _) => await Run(false);
        apply.Click += async (_, _) => await Run(true);
        Action<RecorderState> changed = _ => Dispatcher.BeginInvoke(new Action(Update));
        if (NativeWindow.LiveRecorderAllowed)
        {
            panel.Loaded += (_, _) => { Recorder.Instance.StateChanged -= changed; Recorder.Instance.StateChanged += changed; Update(); };
            panel.Unloaded += (_, _) => Recorder.Instance.StateChanged -= changed;
        }
        panel.IsVisibleChanged += (_, _) => Update();
        Present(Update);
        Update();
        AddRow(group, panel, "Recommended recording quality", "Find a supported starting point for your PC.");
    }
}
