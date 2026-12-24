using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using Muninn.NativeUi;
using Muninn.Recording;
using Muninn.Shell;
using Button = System.Windows.Controls.Button;
using ComboBox = System.Windows.Controls.ComboBox;
using CheckBox = System.Windows.Controls.CheckBox;
using ListBox = System.Windows.Controls.ListBox;
using TextBox = System.Windows.Controls.TextBox;

namespace Muninn.Tests;

public sealed partial class NativeSettingsPresentationTests
{
    private static DiagnosticSnapshot? ReadDiagnosticFixture(DiagnosticBuffer buffer)
    {
        DiagnosticCursor cursor = default;
        return buffer.Read(ref cursor);
    }

    private static NativeSettingsView DiagnosticFixture(AppSettings settings, DiagnosticBuffer buffer,
        Func<bool> admitted, Func<bool> current, Func<DiagnosticSnapshot?> read, NativeDiagnosticOutput output,
        Func<Task<bool>>? confirm = null, NativeDiagnosticHistoryAccess? history = null)
    {
        var access = new NativeSettingsServiceAccess(admitted, () => true,
            () => new RecordingStartupPreferences(null, false, false),
            () => throw new InvalidOperationException("No registry access"),
            (_, _) => throw new InvalidOperationException("No startup change"),
            (_, _) => throw new InvalidOperationException("No registry change"),
            () => Task.FromResult(new RecorderDiagnosticsSnapshot(false, false, false, false, null, null, null, null, null, null)),
            () => throw new InvalidOperationException("No recorder retry"),
            (_, _) => throw new InvalidOperationException("No timing change"),
            () => buffer.Enabled,
            (expected, requested) =>
            {
                Assert.Equal(buffer.Enabled, expected);
                buffer.SetEnabled(requested);
                return RecordingPreferenceResult.Success;
            }, read,
            (_, _, _, _, _) => confirm?.Invoke() ?? Task.FromResult(true),
            output with { Current = _ => current() }, history);
        var model = new NativeSettingsModel("Dark", false, 1, "Watch", settings.RecordFps,
            RecordingPresets.FrameRates.ToArray(), "Separate", ["Separate"]);
        var view = new NativeSettingsView(model, _ => {}, _ => {}, _ => {}, _ => {}, _ => {}, _ => {}, serviceAccess: access);
        ApplyTheme(view, "Dark");
        return view;
    }

    [Fact]
    public Task Diagnostic_history_controls_keep_sampling_outside_settings_and_export_independently_of_filters() => WithSettings(settings =>
    {
        using var buffer = new DiagnosticBuffer();
        bool active = false, retained = false, current = true, admitted = true, replaceOnPick = false;
        bool automatic = false, writable = true;
        Guid session = Guid.Empty; int starts = 0, stops = 0, exports = 0, picks = 0;
        var history = new NativeDiagnosticHistoryAccess(() => active, () => retained, () => session,
            (budget, resources) => { Assert.True(resources); Assert.Equal(128, budget); starts++; active = retained = true; session = Guid.NewGuid(); },
            () => { stops++; active = false; return Task.CompletedTask; },
            () => { picks++; if (replaceOnPick) session = Guid.NewGuid(); return "owned-fixture.zip"; },
            path => { Assert.Equal("owned-fixture.zip", path); exports++; return Task.CompletedTask; }, () => true,
            () => automatic, value => { if (writable) automatic = value; return writable; });
        var output = new NativeDiagnosticOutput(_ => current, _ => throw new InvalidOperationException("No clipboard"),
            () => throw new InvalidOperationException("No filtered picker"), (_, _) => throw new InvalidOperationException("No filtered export"));
        var view = DiagnosticFixture(settings, buffer, () => admitted, () => current, () => ReadDiagnosticFixture(buffer), output, history: history);
        Assert.False(Find<Button>(view, "ExportDiagnosticBundle").IsEnabled);
        var autoStart = Find<CheckBox>(view, "AutoStartDiagnosticHistory");
        Assert.False(autoStart.IsChecked);
        void ChangeStart(bool value)
        {
            autoStart.IsChecked = value;
            autoStart.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
        }
        ChangeStart(true);
        Assert.True(automatic);
        Assert.False(active);
        writable = false;
        ChangeStart(false);
        Assert.True(autoStart.IsChecked);
        writable = true;
        ChangeStart(false);
        Assert.False(automatic);
        var resources = Find<CheckBox>(view, "DiagnosticResourceSampling");
        Assert.False(resources.IsChecked);
        resources.IsChecked = true;
        Click(view, "StartDiagnosticSession"); Assert.True(active); Assert.Equal(1, starts);
        Assert.False(resources.IsEnabled);
        current = false; view.RaiseEvent(new RoutedEventArgs(FrameworkElement.UnloadedEvent));
        ChangeStart(true);
        Assert.False(automatic);
        Assert.True(active); Assert.Equal(0, stops);
        Click(view, "StopDiagnosticSession"); Assert.Equal(0, stops);
        current = true;
        Find<TextBox>(view, "DiagnosticSearch").Text = "no matching filtered events";
        Find<CheckBox>(view, "DiagnosticErrorsOnly").IsChecked = true;
        Click(view, "StopDiagnosticSession"); Assert.False(active); Assert.Equal(1, stops);
        Assert.True(resources.IsEnabled);
        Click(view, "ExportDiagnosticBundle"); Assert.Equal(1, exports); Assert.Equal(1, picks);
        replaceOnPick = true; Click(view, "ExportDiagnosticBundle"); Assert.Equal(1, exports);
        admitted = false; Click(view, "StartDiagnosticSession"); Assert.Equal(1, starts);
        Assert.False(NativeWindow.LiveRecorderAllowed);
    });

    [Fact]
    public Task Diagnostic_filters_copy_only_fresh_matching_redacted_events_and_clear_on_scope_loss() => WithSettings(settings =>
    {
        using var buffer = new DiagnosticBuffer(4);
        buffer.SetEnabled(true);
        buffer.Publish(DiagnosticCategory.General, DiagnosticSeverity.Information, "Expired fixture event");
        buffer.Publish(DiagnosticCategory.Editor, DiagnosticSeverity.Information, "Synthetic export started");
        buffer.Publish(DiagnosticCategory.Editor, DiagnosticSeverity.Warning, "Synthetic export warning");
        buffer.Publish(DiagnosticCategory.Editor, DiagnosticSeverity.Error, "Synthetic export failed", unchecked((int)0x80004005));
        buffer.Publish(DiagnosticCategory.Audio, DiagnosticSeverity.Error, "Synthetic export failure from audio");
        bool admitted = true, current = true, busyClipboard = false, failRead = false;
        int reads = 0, copies = 0;
        string? copied = null;
        var output = new NativeDiagnosticOutput(_ => current, text =>
        {
            if (busyClipboard) throw new ExternalException("fixture clipboard contention");
            copies++; copied = text;
        }, () => throw new InvalidOperationException("No file picker"),
            (_, _) => throw new InvalidOperationException("No export"));
        var view = DiagnosticFixture(settings, buffer, () => admitted, () => current,
            () => { reads++; if (failRead) throw new IOException("private fixture exception"); return ReadDiagnosticFixture(buffer); }, output);
        var list = Find<ListBox>(view, "DiagnosticEvents");
        var count = Find<TextBlock>(view, "DiagnosticEventCount");
        var status = Find<TextBlock>(view, "DiagnosticEventOperation");
        var category = Find<ComboBox>(view, "DiagnosticCategory");
        var errors = Find<CheckBox>(view, "DiagnosticErrorsOnly");
        var search = Find<TextBox>(view, "DiagnosticSearch");
        Assert.Equal(4, list.Items.Count);
        Assert.Contains("1 expired or skipped", count.Text);
        category.SelectedIndex = (int)DiagnosticCategory.Editor + 1;
        Assert.Equal(3, list.Items.Count);
        errors.IsChecked = true;
        search.Text = "  SYNTHETIC EXPORT  ";
        Assert.Single(list.Items);
        string expected = Assert.IsType<string>(list.Items[0]);
        Assert.Contains("[Error] [Editor] Synthetic export failed (0x80004005)", expected);
        Click(view, "CopyDiagnosticEvents");
        Assert.Equal(expected, copied);
        Assert.Equal(1, copies);
        Assert.Contains("Copied 1", status.Text);
        busyClipboard = true;
        Click(view, "CopyDiagnosticEvents");
        Assert.Contains("clipboard is busy", status.Text);
        Assert.Equal(1, copies);
        busyClipboard = false;
        // Copy re-reads current retained history, not a stale selected result.
        buffer.Publish(DiagnosticCategory.Editor, DiagnosticSeverity.Error, "Synthetic export retried");
        Click(view, "CopyDiagnosticEvents");
        Assert.Equal(2, copies);
        Assert.Contains("Synthetic export retried", copied!);
        Assert.DoesNotContain("Synthetic export warning", copied!);
        Assert.DoesNotContain("failure from audio", copied!);
        search.Text = "does not match";
        Assert.Empty(list.Items);
        Assert.False(Find<Button>(view, "CopyDiagnosticEvents").IsEnabled);
        Click(view, "CopyDiagnosticEvents");
        Assert.Equal(2, copies);
        search.Text = "";
        failRead = true;
        Click(view, "RefreshDiagnosticEvents");
        Assert.Empty(list.Items);
        Assert.Contains("could not be read", count.Text);
        Assert.DoesNotContain("private fixture exception", count.Text);
        failRead = false;
        Click(view, "RefreshDiagnosticEvents");
        Assert.NotEmpty(list.Items);
        current = false;
        int before = reads;
        Click(view, "CopyDiagnosticEvents");
        Assert.Equal(before, reads);
        Assert.Empty(list.Items);
        Assert.Equal(2, copies);
        current = true;
        Click(view, "RefreshDiagnosticEvents");
        Assert.NotEmpty(list.Items);
        admitted = false;
        before = reads;
        Click(view, "RefreshDiagnosticEvents");
        Assert.Equal(before, reads);
        Assert.Empty(list.Items);
        Assert.False(Find<Button>(view, "ExportDiagnosticEvents").IsEnabled);
    });

    [Fact]
    public Task Diagnostic_export_uses_selected_snapshot_new_file_and_rejects_replaced_session() => WithSettings(settings =>
    {
        using var buffer = new DiagnosticBuffer();
        buffer.SetEnabled(true);
        buffer.Publish(DiagnosticCategory.Audio, DiagnosticSeverity.Error, "Synthetic audio failure");
        buffer.Publish(DiagnosticCategory.Audio, DiagnosticSeverity.Warning, "Synthetic audio warning");
        buffer.Publish(DiagnosticCategory.Editor, DiagnosticSeverity.Error, "Synthetic editor failure");
        string path = Path.Combine(Path.GetTempPath(), "diagnostic-fixture-" + Guid.NewGuid().ToString("N") + ".txt");
        string blocked = path + ".blocked";
        bool consent = false, replaceOnPicker = false, cancelPicker = false;
        int confirms = 0, picks = 0, exports = 0;
        NativeSettingsView? view = null;
        var output = new NativeDiagnosticOutput(_ => true, _ => throw new InvalidOperationException("No clipboard"),
            () =>
            {
                picks++;
                if (cancelPicker) return null;
                if (!replaceOnPicker) return path;
                buffer.SetEnabled(false);
                buffer.SetEnabled(true);
                buffer.Publish(DiagnosticCategory.Audio, DiagnosticSeverity.Error, "Different session");
                return blocked;
            }, (destination, entries) =>
            {
                exports++;
                DiagnosticSnapshot.Export(destination, entries);
                return Task.CompletedTask;
            });
        try
        {
            view = DiagnosticFixture(settings, buffer, () => true, () => true, () => ReadDiagnosticFixture(buffer), output,
                () =>
                {
                    confirms++;
                    // Real NativeWindow confirmation temporarily disables its workspace.
                    view!.IsEnabled = false;
                    view.IsEnabled = true;
                    return Task.FromResult(consent);
                });
            Find<ComboBox>(view, "DiagnosticCategory").SelectedIndex = (int)DiagnosticCategory.Audio + 1;
            Find<CheckBox>(view, "DiagnosticErrorsOnly").IsChecked = true;
            string expected = Assert.IsType<string>(Assert.Single(Find<ListBox>(view, "DiagnosticEvents").Items));
            Click(view, "ExportDiagnosticEvents");
            Assert.Equal(1, confirms);
            Assert.Equal(0, picks + exports);
            consent = true; cancelPicker = true;
            Click(view, "ExportDiagnosticEvents");
            Assert.Equal(1, picks);
            Assert.Equal(0, exports);
            cancelPicker = false;
            Click(view, "ExportDiagnosticEvents");
            Assert.Equal(1, exports);
            Assert.Equal(expected + Environment.NewLine, File.ReadAllText(path));
            Assert.Contains("Exported 1", Find<TextBlock>(view, "DiagnosticEventOperation").Text);
            Click(view, "ExportDiagnosticEvents");
            Assert.Equal(2, exports);
            Assert.Equal(expected + Environment.NewLine, File.ReadAllText(path));
            Assert.Contains("Could not write", Find<TextBlock>(view, "DiagnosticEventOperation").Text);
            replaceOnPicker = true;
            Click(view, "ExportDiagnosticEvents");
            Assert.Equal(2, exports);
            Assert.False(File.Exists(blocked));
            Assert.Contains("Different session", Assert.IsType<string>(Assert.Single(Find<ListBox>(view, "DiagnosticEvents").Items)));
            buffer.SetEnabled(false);
            Click(view, "RefreshDiagnosticEvents");
            Assert.Empty(Find<ListBox>(view, "DiagnosticEvents").Items);
            Assert.Contains("logging is off", Find<TextBlock>(view, "DiagnosticEventCount").Text);
            Assert.False(Find<Button>(view, "CopyDiagnosticEvents").IsEnabled);
        }
        finally
        {
            File.Delete(path);
            File.Delete(blocked);
        }
    });
}
