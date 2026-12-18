using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Threading;
using Button = System.Windows.Controls.Button;
using ComboBox = System.Windows.Controls.ComboBox;
using CheckBox = System.Windows.Controls.CheckBox;
using ListBox = System.Windows.Controls.ListBox;
using TextBox = System.Windows.Controls.TextBox;

namespace QuickClip.NativeUi;

// Explicit output capability. Headless/service fixtures without this seam
// cannot open a file picker or access the user's clipboard.
internal sealed record NativeDiagnosticOutput(
    Func<FrameworkElement, bool> Current,
    Action<string> Copy,
    Func<string?> ChoosePath,
    Func<string, IReadOnlyList<DiagnosticEntry>, Task> Export);

internal sealed partial class NativeSettingsView
{
    private NativeDiagnosticOutput LiveDiagnosticOutput() => new(
        panel => panel.IsLoaded && panel.IsVisible &&
            Window.GetWindow(panel) is { WindowState: not WindowState.Minimized },
        text => System.Windows.Clipboard.SetText(text),
        () =>
        {
            var dialog = new Microsoft.Win32.SaveFileDialog
            {
                Filter = "Text log (*.txt)|*.txt", DefaultExt = ".txt", FileName = "muninn-diagnostics.txt",
                AddExtension = true, OverwritePrompt = false,
            };
            return dialog.ShowDialog(Window.GetWindow(this)) == true ? dialog.FileName : null;
        },
        (path, entries) => Task.Run(() => DiagnosticSnapshot.Export(path, entries)));

    private sealed record DiagnosticCategoryChoice(DiagnosticCategory? Value, string Label);

    private Action BuildDiagnosticEventPanel(GroupUi group, NativeSettingsServiceAccess access)
    {
        var panel = new StackPanel();
        panel.Children.Add(Text("Diagnostic events", "Fg1", null, FontWeights.SemiBold));
        panel.Children.Add(Note("Session-only, categorized summaries and numeric status codes. Turning detailed logging off clears this event list; retained diagnostic-session history remains until replaced or exit. Copy and text export use the current filters. Review before sharing."));
        var filters = new WrapPanel { Margin = new Thickness(0, 8, 0, 4) };
        var category = RecordingPicker("DiagnosticCategory", "Diagnostic category");
        category.DisplayMemberPath = nameof(DiagnosticCategoryChoice.Label);
        category.ItemsSource = new[] { new DiagnosticCategoryChoice(null, "All categories") }
            .Concat(Enum.GetValues<DiagnosticCategory>().Select(value => new DiagnosticCategoryChoice(value, DiagnosticEntry.CategoryLabel(value))));
        category.SelectedIndex = 0;
        category.Margin = new Thickness(0, 0, 8, 4);
        var errors = new CheckBox { Content = "Errors only", Margin = new Thickness(0, 0, 8, 4), VerticalAlignment = VerticalAlignment.Center };
        AutomationProperties.SetAutomationId(errors, "DiagnosticErrorsOnly");
        filters.Children.Add(category);
        filters.Children.Add(errors);
        var query = new TextBox { MinWidth = 145, MaxWidth = 300, MaxLength = 200, Margin = new Thickness(0, 0, 8, 4) };
        AutomationProperties.SetName(query, "Search diagnostic events");
        AutomationProperties.SetAutomationId(query, "DiagnosticSearch");
        filters.Children.Add(query);
        panel.Children.Add(Note("Filter by category, severity or search text"));
        panel.Children.Add(filters);
        var results = new ListBox { MinHeight = 120, MaxHeight = 300, BorderThickness = new Thickness(1) };
        results.SetResourceReference(Control.BackgroundProperty, "Sunken");
        results.SetResourceReference(Control.ForegroundProperty, "Fg1");
        results.SetResourceReference(Control.BorderBrushProperty, "Line");
        ScrollViewer.SetHorizontalScrollBarVisibility(results, ScrollBarVisibility.Auto);
        VirtualizingPanel.SetVirtualizationMode(results, VirtualizationMode.Recycling);
        AutomationProperties.SetName(results, "Matching diagnostic events");
        AutomationProperties.SetAutomationId(results, "DiagnosticEvents");
        // ListBox preserves keyboard scrolling but has no built-in copy command.
        // Explicit Copy below revalidates admission and reads fresh results.
        panel.Children.Add(results);
        var count = RecordingStatus("DiagnosticEventCount");
        var status = RecordingStatus("DiagnosticEventOperation");
        panel.Children.Add(count);
        var actions = new WrapPanel();
        var refresh = ActionButton("Refresh events", "RefreshDiagnosticEvents");
        var copy = ActionButton("Copy results", "CopyDiagnosticEvents");
        var export = ActionButton("Export events…", "ExportDiagnosticEvents");
        actions.Children.Add(refresh);
        actions.Children.Add(copy);
        actions.Children.Add(export);
        panel.Children.Add(actions);
        panel.Children.Add(status);
        AddRow(group, panel, "Diagnostic events category errors only search copy export", "Filter session logs");

        var output = access.EventOutput;
        DiagnosticSnapshot? snapshot = null;
        DiagnosticEntry[] visible = [];
        string[] lines = [];
        long generation = 0;
        bool busy = false;
        Window? owner = null;
        var timer = new DispatcherTimer(DispatcherPriority.Background, Dispatcher) { Interval = TimeSpan.FromSeconds(1) };

        bool Current() => access.Admitted() && access.Current() && output?.Current(panel) == true;
        bool EventsEnabled() => access.ReadLogEnabled() || access.History?.Active() == true;
        bool Allowed() => Current() && EventsEnabled();

        void Clear(string message)
        {
            if (snapshot != null || visible.Length != 0) generation++;
            snapshot = null;
            visible = [];
            lines = [];
            results.ItemsSource = null;
            count.Text = message;
            status.Text = "";
            copy.IsEnabled = export.IsEnabled = false;
            category.IsEnabled = errors.IsEnabled = query.IsEnabled = false;
            refresh.IsEnabled = Current() && !busy;
        }

        bool Refresh()
        {
            try
            {
                if (!Current())
                {
                    timer.Stop();
                    Clear("Diagnostic events unavailable in this view.");
                    return false;
                }
                if (!EventsEnabled())
                {
                    timer.Stop();
                    Clear("Diagnostic logging is off.");
                    return false;
                }
                var fresh = access.ReadEvents();
                if (!Allowed() || fresh is not { Session: > 0 })
                {
                    Clear("Diagnostic events could not be read. Refresh to retry.");
                    return false;
                }
                if (snapshot?.Session != fresh.Session)
                {
                    generation++;
                    status.Text = "";
                }
                snapshot = fresh;
                visible = fresh.Filter((category.SelectedItem as DiagnosticCategoryChoice)?.Value, errors.IsChecked == true,
                    query.Text.Trim()).ToArray();
                var next = visible.Select(entry => entry.ToLine()).ToArray();
                if (!next.SequenceEqual(lines))
                {
                    lines = next;
                    results.ItemsSource = lines;
                }
                count.Text = fresh.Dropped > 0
                    ? $"{visible.Length:N0} matching events · {fresh.Dropped:N0} expired or skipped"
                    : $"{visible.Length:N0} matching events";
                category.IsEnabled = errors.IsEnabled = query.IsEnabled = refresh.IsEnabled = !busy;
                copy.IsEnabled = export.IsEnabled = !busy && visible.Length > 0;
                // The in-window confirmation disables its sibling workspace.
                // Pause polling, but do not treat modal input isolation as a lost session.
                if (panel.IsLoaded && panel.IsVisible && panel.IsEnabled && !timer.IsEnabled) timer.Start();
                else if (!panel.IsEnabled) timer.Stop();
                return true;
            }
            catch (Exception)
            {
                timer.Stop();
                Clear("Diagnostic events could not be read. Refresh to retry.");
                return false;
            }
        }

        void Update() => Refresh();
        void WindowChanged(object? sender, EventArgs args) => Update();
        panel.Loaded += (_, _) =>
        {
            owner = Window.GetWindow(panel);
            if (owner != null) owner.StateChanged += WindowChanged;
            Update();
        };
        panel.Unloaded += (_, _) =>
        {
            if (owner != null) owner.StateChanged -= WindowChanged;
            owner = null;
            timer.Stop();
            generation++;
            Clear("Diagnostic events unavailable in this view.");
        };
        panel.IsVisibleChanged += (_, _) => Update();
        panel.IsEnabledChanged += (_, _) => Update();
        timer.Tick += (_, _) => Update();
        category.SelectionChanged += (_, _) => { if (!busy) Update(); };
        errors.Checked += (_, _) => { if (!busy) Update(); };
        errors.Unchecked += (_, _) => { if (!busy) Update(); };
        query.TextChanged += (_, _) => { if (!busy) Update(); };
        refresh.Click += (_, _) => Update();

        copy.Click += (_, _) =>
        {
            if (busy || !panel.IsEnabled || !Refresh() || visible.Length == 0 || output == null || !Allowed()) return;
            try
            {
                output.Copy(string.Join(Environment.NewLine, lines));
                ShowServiceResult(status, $"Copied {visible.Length:N0} events.");
            }
            catch (ExternalException) { ShowServiceResult(status, "The clipboard is busy. Try copying again."); }
            catch (Exception) { ShowServiceResult(status, "Could not copy diagnostic events."); }
        };

        export.Click += async (_, _) =>
        {
            if (busy || !panel.IsEnabled || !Refresh() || visible.Length == 0 || output == null) return;
            var entries = visible;
            long session = snapshot!.Session;
            long epoch = generation;
            busy = true;
            Refresh();
            bool StillCurrent() => panel.IsEnabled && Refresh() && snapshot?.Session == session && generation == epoch && Allowed();
            try
            {
                if (!await access.Confirm("Export diagnostic events?",
                    "Export the matching events selected now to a new text file. Review the output before sharing.",
                    "Choose destination", false, "ConfirmDiagnosticExport") || !StillCurrent()) return;
                string? path = output.ChoosePath();
                if (string.IsNullOrWhiteSpace(path) || !StillCurrent()) return;
                await output.Export(path, entries);
                if (Current() && generation == epoch)
                    ShowServiceResult(status, $"Exported {entries.Length:N0} events.");
            }
            catch (Exception)
            {
                if (Current() && generation == epoch)
                    ShowServiceResult(status, "Could not write the log. Choose a new file in a writable folder.");
            }
            finally
            {
                busy = false;
                Refresh();
            }
        };
        Update();
        return Update;
    }
}
