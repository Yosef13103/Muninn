using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;

namespace Muninn.NativeUi;

internal sealed record NativeDiagnosticHistoryAccess(Func<bool> Active, Func<bool> HasHistory, Func<Guid> Session,
    Action<int, bool> Start, Func<Task> Stop, Func<string?> ChoosePath, Func<string, Task> Export,
    Func<bool> ResourceSampling, Func<bool> AutoStart, Func<bool, bool> SaveAutoStart);

internal sealed partial class NativeSettingsView
{
    private NativeDiagnosticHistoryAccess LiveDiagnosticHistory() => new(
        () => DiagnosticSession.Current.Active, () => DiagnosticSession.Current.HasHistory,
        () => DiagnosticSession.Current.SessionId,
        (budget, resources) => DiagnosticSession.Current.Start(budget, resources),
        DiagnosticSession.Current.StopAsync,
        () =>
        {
            var dialog = new Microsoft.Win32.SaveFileDialog
            {
                Filter = "Diagnostic bundle (*.zip)|*.zip", DefaultExt = ".zip", FileName = "muninn-diagnostic-session.zip",
                AddExtension = true, OverwritePrompt = false,
            };
            return dialog.ShowDialog(Window.GetWindow(this)) == true ? dialog.FileName : null;
        }, DiagnosticSession.Current.ExportAsync, () => DiagnosticSession.Current.ResourceSampling,
        () => AppSettings.Current.AutoStartDiagnosticHistory,
        enabled => AppSettings.Current.TrySave(autoStartDiagnosticHistory: enabled));

    private void BuildDiagnosticHistoryPanel(GroupUi group, NativeSettingsServiceAccess access)
    {
        if (access.History is not {} history) return;
        var panel = new StackPanel();
        panel.Children.Add(Note("Opt in before gameplay. Samples once a second, even with Settings closed. Includes frame drops, replay picture availability, Discord window eligibility, audio packet activity and detailed events. Does not start capture. Timing sampling above is separate; enable it before recording for native timing and audio clock details."));
        panel.Children.Add(Note("Keeps up to 8 hours in memory, limited by the selected payload budget and event counts. Busy or missing samples and expired spans are reported. Export before exiting; a new session replaces history. Additional memory and sampling CPU cost. History has no sampling writes or uploads; an existing development event log can still update."));
        var autoStart = new System.Windows.Controls.CheckBox
        {
            Content = "Start a diagnostic session when Muninn opens",
            Margin = new Thickness(0, 6, 0, 4),
            IsChecked = history.AutoStart()
        };
        AutomationProperties.SetAutomationId(autoStart, "AutoStartDiagnosticHistory");
        panel.Children.Add(autoStart);
        panel.Children.Add(Note("Applies on the next launch for this profile. Automatic sessions use 64 MiB of in-memory history without resource counters. Stop sampling ends the current session. Export before closing Muninn."));
        var budget = RecordingPicker("DiagnosticHistoryBudget", "Diagnostic history payload budget");
        budget.ItemsSource = new[] { 64, 128, 256 }; budget.SelectedItem = 128;
        budget.ToolTip = "MiB of retained UTF-8 payload; object and export memory are additional. 75% recorder samples, 25% events.";
        panel.Children.Add(Text("History payload budget (MiB)", "Fg2", null, FontWeights.Normal));
        panel.Children.Add(budget);
        var resources = new System.Windows.Controls.CheckBox
        {
            Content = "Include CPU, GPU, memory and I/O samples",
            Margin = new Thickness(0, 6, 0, 6),
            ToolTip = "Optional for performance investigations. Reading system counters adds work once per second."
        };
        AutomationProperties.SetAutomationId(resources, "DiagnosticResourceSampling");
        panel.Children.Add(resources);
        var actions = new WrapPanel();
        var start = ActionButton("Start diagnostic session", "StartDiagnosticSession");
        var stop = ActionButton("Stop sampling", "StopDiagnosticSession");
        var export = ActionButton("Export full bundle…", "ExportDiagnosticBundle");
        actions.Children.Add(start); actions.Children.Add(stop); actions.Children.Add(export); panel.Children.Add(actions);
        var status = RecordingStatus("DiagnosticSessionStatus"); panel.Children.Add(status);
        AddRow(group, panel, "Diagnostic session history full bundle", "Opt-in local recording history");
        bool busy = false;
        bool Current() => access.Admitted() && access.Current() && access.EventOutput?.Current(panel) == true && panel.IsEnabled;
        void Refresh()
        {
            bool allowed = Current() && !busy;
            autoStart.IsEnabled = allowed;
            autoStart.IsChecked = history.AutoStart();
            start.IsEnabled = budget.IsEnabled = resources.IsEnabled = allowed && !history.Active();
            if (history.Active()) resources.IsChecked = history.ResourceSampling();
            stop.IsEnabled = allowed && history.Active();
            export.IsEnabled = allowed && history.HasHistory();
            if (!busy) status.Text = history.Active() ? "Sampling in background, including detailed events."
                : history.HasHistory() ? "Sampling stopped. Retained history is available for full ZIP export." : "No diagnostic session started.";
        }
        autoStart.Click += (_, _) =>
        {
            bool requested = autoStart.IsChecked == true;
            if (!Current() || busy) { Refresh(); return; }
            bool saved = history.SaveAutoStart(requested);
            Refresh();
            if (!saved) status.Text = "Could not save the startup preference. The previous choice is unchanged.";
        };
        panel.Loaded += (_, _) => Refresh();
        panel.IsVisibleChanged += (_, _) => Refresh();
        start.Click += async (_, _) =>
        {
            if (!Current() || busy || history.Active() || budget.SelectedItem is not int selected) return;
            busy = true; Refresh();
            string? failure = null;
            try
            {
                if (history.HasHistory() && !await access.Confirm("Replace diagnostic history?",
                    "Starting a new diagnostic session discards retained history. Export the current bundle first if needed.",
                    "Start new session", false, "ConfirmDiagnosticSession")) return;
                if (!Current()) return;
                history.Start(selected, resources.IsChecked == true);
            }
            catch (Exception) { failure = "Could not start diagnostics. Previous history may still be stopping."; }
            finally { busy = false; Refresh(); if (failure != null) status.Text = failure; }
        };
        stop.Click += async (_, _) =>
        {
            if (!Current() || busy || !history.Active()) return;
            busy = true; Refresh(); status.Text = "Taking final sample…";
            string? failure = null;
            try { await history.Stop(); }
            catch (Exception) { failure = "Diagnostics stopped with an error; export retained history for review."; }
            finally { busy = false; Refresh(); if (failure != null) status.Text = failure; }
        };
        export.Click += async (_, _) =>
        {
            if (!Current() || busy || !history.HasHistory()) return;
            Guid session = history.Session();
            busy = true; Refresh();
            try
            {
                string? path = history.ChoosePath();
                if (string.IsNullOrWhiteSpace(path) || !Current() || history.Session() != session) return;
                status.Text = "Exporting full retained history…";
                await history.Export(path);
                if (Current()) status.Text = "Exported full retained history. Review the bundle before sharing.";
            }
            catch (Exception) { if (Current()) status.Text = "Could not export. Choose a new file in a writable folder; existing files are never replaced."; }
            finally
            {
                string result = status.Text; busy = false; Refresh(); status.Text = result;
            }
        };
        Refresh();
    }
}
