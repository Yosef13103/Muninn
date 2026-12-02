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
        var check = ActionButton("Check supported encoders", "CheckRecommendedQuality");
        var apply = ActionButton("Apply recommendation", "ApplyRecommendedQuality");
        var status = Note("Check supported encoders to get a conservative starting point. No game benchmark or capture.");
        AutomationProperties.SetAutomationId(status, "RecommendedQualityStatus");
        panel.Children.Add(status);
        panel.Children.Add(check);
        panel.Children.Add(apply);
        RecordingQualityPreferences? expected = null, recommendation = null;
        bool busy = false;
        bool Admitted() => NativeWindow.LiveRecorderAllowed && panel.IsLoaded && panel.IsVisible;
        void Update()
        {
            check.IsEnabled = NativeWindow.LiveRecorderAllowed && !busy;
            apply.IsEnabled = Admitted() && !busy && !settings.RecordingEnabled &&
                recommendation != null && expected == RecordingQualityPreferences.Read(settings);
        }
        async Task Run(bool commit)
        {
            if (!Admitted() || busy || (commit && !apply.IsEnabled)) return;
            busy = true; Update();
            try
            {
                if (commit)
                {
                    var result = await App.Host!.RequestRecommendedQualityAsync(expected!, recommendation!);
                    status.Text = result.Accepted ? "Recommended quality saved. Applies on the next recording." : result.Message ?? "Recommendation rejected.";
                    if (result.Accepted)
                    {
                        expected = null;
                        recommendation = null;
                        RefreshPresentation();
                    }
                }
                else
                {
                    expected = null;
                    recommendation = null;
                    status.Text = "Checking supported encoders...";
                    var cap = await App.Host!.ReadRecordingEncoderCapabilitiesAsync();
                    if (!Admitted()) return;
                    expected = RecordingQualityPreferences.Read(settings);
                    recommendation = RecordingQualityPreferences.Recommend(cap);
                    status.Text = recommendation is { } rec
                        ? $"{rec.Resolution}p / {rec.Fps} fps / {rec.Quality} / {rec.EncoderId}. {rec.Reason} Availability is not a performance benchmark. Turn Instant Replay off to apply."
                        : cap.Message ?? "No supported hardware encoder was verified.";
                }
            }
            catch (Exception ex)
            {
                Log.Failure(DiagnosticCategory.Settings, "Recommended recording quality check failed", ex);
                status.Text = "Recommendation unavailable. Existing settings are unchanged.";
                recommendation = null;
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
        AddRow(group, panel, "Recommended recording quality", "Check actual encoder capability; apply explicitly while replay is off.");
    }
}
