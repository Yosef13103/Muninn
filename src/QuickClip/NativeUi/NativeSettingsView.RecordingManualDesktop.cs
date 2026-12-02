using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using QuickClip.Recording;
using QuickClip.Shell;
using ComboBox = System.Windows.Controls.ComboBox;

namespace QuickClip.NativeUi;

internal sealed partial class NativeSettingsView
{
    // Display preference is independent of permission. No selection here grants capture.
    internal sealed record ManualTargetChoice(string Label, string? Identity, bool Selectable = true);
    internal static (ManualTargetChoice[] Choices, int Selected) ManualTargetChoices(AppSettings settings, IReadOnlyList<MonitorInfo> displays)
    {
        var choices = new List<ManualTargetChoice> { new("No preferred display", null) };
        var selected = CaptureSourcePolicy.StoredManualTarget(settings, displays);
        int index = 0;
        foreach (var display in displays)
        {
            if (display.CaptureIdentity is not { } id || Monitors.FindPhysicalDisplay(displays, id) != display) continue;
            bool allowed = CaptureSourcePolicy.HasExplicitDisplayPermission(settings, id);
            choices.Add(new(display.Label + (allowed ? "" : " (not allowed)"), id, allowed));
            if (display == selected) index = choices.Count - 1;
        }
        if (index == 0 && AppHost.HasManualTargetPreference(settings))
        {
            choices.Add(new("Saved display disconnected or ambiguous", null, false));
            index = choices.Count - 1;
        }
        return (choices.ToArray(), index);
    }

    private void BuildRecordingManualDesktop(GroupUi group, AppSettings settings)
    {
        if (!NativeWindow.LiveRecorderAllowed)
        {
            Unavailable(group, "Screen for manual capture", "Choose a preferred physical display. Permission is separate.",
                "Displays are not listed or selected in this preview.");
            return;
        }
        var panel = new StackPanel();
        var action = ActionButton("Start desktop recording", "ManualDesktopRecording");
        var reason = Note("Checking desktop capture availability...");
        AutomationProperties.SetAutomationId(reason, "RecordingManualStatus");
        panel.Children.Add(reason);
        panel.Children.Add(action);
        bool busy = false, pending = false, subscribed = false;
        int generation = 0;
        ManualDesktopStatus? status = null;
        string? feedback = null;
        (RecordingMode Mode, bool Running, bool Ready, string? Error, bool Master, bool Desktop, int Revision)? lastState = null;
        bool VisibleNow() => panel.IsLoaded && panel.IsVisible && NativeWindow.LiveRecorderAllowed;

        void PresentStatus(string? feedback = null)
        {
            action.Content = status?.CanStop == true ? "Stop desktop recording" : "Start desktop recording";
            action.IsEnabled = !busy && status is { } s && (s.CanStart || s.CanStop);
            var text = status?.Reason ?? (status is { Running: true } current
                ? current.ReplayReady ? "Desktop replay ready." : "Desktop replay filling."
                : status?.DefaultDisplayLabel is { } name ? "Manual capture target: " + name : "Desktop capture status unavailable.");
            reason.Text = feedback == null ? text : feedback + " " + text;
        }

        async Task RefreshAsync(Func<Task<bool>>? change = null)
        {
            if (!VisibleNow()) return;
            if (busy) { pending = true; return; }
            busy = true;
            int expected = generation;
            if (change != null) feedback = null;
            action.IsEnabled = false;
            try
            {
                if (change != null && !await change()) feedback = "Request rejected. Saved preferences are shown.";
                var current = await App.Host!.ReadManualDesktopStatusAsync();
                if (expected != generation || !VisibleNow()) return;
                status = current;
            }
            catch (Exception ex)
            {
                Log.Failure(DiagnosticCategory.Settings, "Manual desktop controls could not refresh", ex);
                if (expected != generation || !VisibleNow()) return;
                status = null;
                feedback = "Could not verify desktop controls.";
            }
            finally
            {
                busy = false;
                if (expected == generation && VisibleNow())
                {
                    PresentStatus(feedback);
                }
                if (pending) { pending = false; await RefreshAsync(); }
            }
        }

        action.Click += async (_, _) =>
        {
            if (busy || status is not { } current || !(current.CanStart || current.CanStop)) return;
            await RefreshAsync(() => App.Host!.RequestManualDesktopAsync(current.CanStart));
        };
        DisplaySelectionChanged += () => { if (VisibleNow()) _ = RefreshAsync(); };
        Action<RecorderState> changed = state => Dispatcher.BeginInvoke(new Action(() =>
        {
            var observed = (state.Mode, state.Running, state.ReadyEpoch.HasValue, state.Error, settings.RecordingEnabled, settings.DesktopCaptureEnabled, settings.ManualDesktopPolicyRevision);
            if (VisibleNow() && lastState != observed) { lastState = observed; _ = RefreshAsync(); }
        }));
        EventHandler topology = (_, _) => Dispatcher.BeginInvoke(new Action(() =>
        {
            if (VisibleNow()) _ = RefreshAsync();
        }));
        panel.Loaded += (_, _) =>
        {
            if (!subscribed)
            {
                Recorder.Instance.StateChanged += changed;
                Microsoft.Win32.SystemEvents.DisplaySettingsChanged += topology;
                subscribed = true;
            }
            if (VisibleNow()) _ = RefreshAsync();
        };
        panel.Unloaded += (_, _) =>
        {
            generation++;
            pending = false;
            if (subscribed)
            {
                Recorder.Instance.StateChanged -= changed;
                Microsoft.Win32.SystemEvents.DisplaySettingsChanged -= topology;
                subscribed = false;
            }
        };
        panel.IsVisibleChanged += (_, _) => { if (VisibleNow()) _ = RefreshAsync(); };
        action.IsEnabled = false;
        Row(group, "Manual desktop session", "Start or stop on the selected allowed display. The default does not grant permission.", panel);
    }
}
