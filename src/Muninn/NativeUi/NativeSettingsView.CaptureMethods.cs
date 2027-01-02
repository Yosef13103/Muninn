using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using Muninn.Recording;

using ComboBox = System.Windows.Controls.ComboBox;
using Backend = Muninn.Recording.CaptureEngine.MonitorBackend;

namespace Muninn.NativeUi;

internal sealed partial class NativeSettingsView
{
    private void BuildCaptureMethods(GroupUi group, AppSettings settings)
    {
        var desktop = TechnicalGroup(group.Section, "Manual desktop capture", SettingsLayoutText.Get("row.desktopCapture"),
            () => settings.CaptureBackend != Backend.Automatic);
        bool automaticWgc = CaptureSourcePolicy.GameWindowOptionsAvailable;

        bool active = Hrimthur.Active;
        bool granted = active && CaptureSourcePolicy.ExplicitGameWindowOptionsAvailable;
        var gameMethods = AddMethods("Game capture", CaptureSourcePolicy.AutomaticSourceNote(automaticWgc) +
            " Explicit methods never fall back.",
            "AutomaticGameCaptureSource", "GameCaptureMethodChoice", GameMethods(active), () => settings.AutomaticGameCaptureSource,
            value => App.Host!.RequestGameCaptureSourceAsync(value),
            value => settings.AutomaticGameCaptureSource = value, 155, active ? 4 : 3,
            "OBS: records the authorized game through bundled OBS Game Capture." +
            "\nDXGI: records the individually permitted display, including other visible content.");
        if (active)
        {
            SetWindowCaptureAvailable(gameMethods.Picker, gameMethods.Tiles, granted);
            var request = new System.Windows.Controls.Button { Content = UiText.Get("borderlab.ask"), IsEnabled = !granted };
            AutomationProperties.SetAutomationId(request, "AskBorderlessPermission");
            var status = Note(UiText.Get(granted ? "borderlab.allowed" : "borderlab.off"));
            var controls = new StackPanel();
            controls.Children.Add(request);
            controls.Children.Add(status);
            Row(borderGroup ?? group, UiText.Get("borderlab.title"), UiText.Get("borderlab.description"), controls);
            request.Click += async (_, _) =>
            {
                if (!NativeWindow.LiveRecorderAllowed || App.Host is not { RecorderCommandsAllowed: true }) return;
                request.IsEnabled = false;
                var access = await Task.Run(() => CaptureEngine.ReadDiscordBorderPermission(true));
                bool allowed = access == CaptureEngine.DiscordBorderPermission.Granted;
                SetWindowCaptureAvailable(gameMethods.Picker, gameMethods.Tiles, allowed);
                status.Text = UiText.Get(allowed ? "borderlab.allowed" : access == CaptureEngine.DiscordBorderPermission.Denied
                    ? "borderlab.denied" : "borderlab.unavailable");
                request.IsEnabled = !allowed;
            };
        }
        var manual = new (Backend Value, string Label, string Hint, bool Available)[]
        {
            (Backend.Automatic, "Automatic", "DXGI (stable beta)", true),
            (Backend.DesktopDuplication, "DXGI", "Allowed monitor", true)
        };
        AddMethods("Manual desktop capture", "Used on the next deliberate desktop recording. No game method or OBS is used.",
            "Capturemethod", "CapturemethodChoice", manual, () => settings.CaptureBackend,
            value => App.Host!.RequestManualCaptureMethodAsync(value),
            value => settings.CaptureBackend = value, 155, 2,
            "Automatic uses Desktop Duplication on the selected display.");
        var fallback = new ComboBox { MinWidth = 150 };
        AutomationProperties.SetAutomationId(fallback, "AutomaticObsFallback");
        AutomationProperties.SetName(fallback, "Automatic fallback");
        var missingChoice = new ComboBoxItem
        {
            Content = "Automatic (recommended)",
            IsEnabled = false
        };
        var unknownChoice = new ComboBoxItem { Content = "Unrecognized choice (stay off)", IsEnabled = false };
        fallback.Items.Add(missingChoice);
        fallback.Items.Add(unknownChoice);
        fallback.Items.Add(new ComboBoxItem { Tag = AutomaticObsFallback.None, Content = "Stay off" });
        fallback.Items.Add(new ComboBoxItem { Tag = AutomaticObsFallback.WholeDisplay, Content = "Allowed display (DXGI)" });
        ComboBoxItem SavedFallback() => AppSettings.Current.AutomaticObsFallback is { } saved
            ? fallback.Items.Cast<ComboBoxItem>().FirstOrDefault(item => Equals(item.Tag, saved)) ?? unknownChoice
            : missingChoice;
        fallback.SelectedItem = SavedFallback();
        bool applyingFallback = false;
        fallback.SelectionChanged += async (_, _) =>
        {
            if (applyingFallback) return;
            var selected = fallback.SelectedItem as ComboBoxItem;
            bool selectable = selected?.IsEnabled == true;
            applyingFallback = true;
            fallback.IsEnabled = false;
            bool accepted = false;
            try
            {
                if (!selectable || selected?.Tag is not AutomaticObsFallback requested ||
                    requested == AppSettings.Current.AutomaticObsFallback || !NativeWindow.LiveRecorderAllowed) return;
                if (Recorder.Instance.State is { Running: true, Mode: RecordingMode.GameTriggered } && Recorder.Instance.BufferStatus is { Available.TotalSeconds: > 0 } && settings.AutomaticGameCaptureSource == AutomaticGameCaptureSource.Automatic &&
                    !(Window.GetWindow(this) is NativeWindow window && await window.ConfirmOperationOverlayAsync(
                        "Change Automatic fallback?", "Changing the fallback can discard unsaved replay.",
                        "Apply change", warning: true, confirmId: "ConfirmLibraryOperation"))) return;
                if (NativeWindow.LiveRecorderAllowed) accepted = await App.Host!.RequestAutomaticObsFallbackAsync(requested);
            }
            catch (Exception ex) { Log.Failure(DiagnosticCategory.Settings, "Automatic fallback change rejected", ex); }
            finally
            {
                fallback.SelectedItem = SavedFallback();
                fallback.IsEnabled = true;
                applyingFallback = false;
                Report("Automatic fallback", accepted);
                if (accepted) DisplaySelectionChanged?.Invoke();
            }
        };
        Row(group, "Automatic fallback", "Applies to Automatic only. Stay off uses OBS alone. Whole-display DXGI requires individual display permission and includes other visible content.", fallback);


        (ComboBox Picker, NativeSettingsColumnsPanel Tiles) AddMethods<T>(string title, string description, string id, string tileId,
            (T Value, string Label, string Hint, bool Available)[] choices, Func<T> read,
            Func<T, Task<bool>> apply, Action<T> preview, double width, int columns, string tooltip) where T : struct, Enum
        {
            var picker = new ComboBox { MinWidth = 150 };
            AutomationProperties.SetAutomationId(picker, id);
            AutomationProperties.SetName(picker, title);
            var values = choices.Select(c => c.Value).ToList();
            foreach (var c in choices)
                picker.Items.Add(new ComboBoxItem { Tag = c.Value, Content = c.Label + (c.Available ? "" : " (unavailable)"), IsEnabled = c.Available });
            if (!values.Contains(read()))
            {
                values.Add(read());
                picker.Items.Add(new ComboBoxItem { Content = "Legacy / unavailable (saved)", IsEnabled = false });
            }
            picker.SelectedIndex = values.IndexOf(read());
            bool syncingMethod = false;
            bool busy = false;
            var tiles = ChoiceTiles(picker, tileId, title,
                choices.Select(c => (c.Value.ToString(), c.Label, c.Available ? c.Hint : "Unavailable in this build")).ToArray(), columns);
            var info = new DockPanel();
            var help = new NativeSettingsInfoButton(id + ":Help", "About " + title.ToLowerInvariant(), tooltip)
                { Margin = new Thickness(0, 0, 6, 0) };
            DockPanel.SetDock(help, Dock.Left);
            info.Children.Add(help);
            info.Children.Add(Note("Capture method details"));
            picker.SelectionChanged += async (_, _) =>
            {
                if (syncingMethod || busy || picker.SelectedIndex < 0) return;
                int index = picker.SelectedIndex;
                if (index >= choices.Length || picker.SelectedItem is not ComboBoxItem { IsEnabled: true }) { Restore(); return; }
                var requested = values[index];
                if (EqualityComparer<T>.Default.Equals(requested, read())) return;
                busy = true;
                picker.IsEnabled = false;
                bool accepted = false;
                try
                {
                    if (NativeWindow.LiveRecorderAllowed)
                    {
                        if (typeof(T) == typeof(AutomaticGameCaptureSource) && Recorder.Instance.State is { Running: true, Mode: RecordingMode.GameTriggered } && Recorder.Instance.BufferStatus is { Available.TotalSeconds: > 0 } &&
                            !(Window.GetWindow(this) is NativeWindow window && await window.ConfirmOperationOverlayAsync(
                                "Change game capture method?", "Changing this method can discard unsaved replay. Saved clips are unaffected.",
                                "Apply change", warning: true, confirmId: "ConfirmLibraryOperation"))) return;
                        if (NativeWindow.LiveRecorderAllowed) accepted = await apply(requested);
                    }
                    else if (AppSettings.SaveDisabled)
                    {
                        preview(requested);
                        accepted = true;
                    }
                }
                catch (Exception ex) { Log.Failure(DiagnosticCategory.Settings, "Capture method change rejected", ex); }
                finally
                {
                    busy = false;
                    Restore();
                    picker.IsEnabled = true;
                    Report(title, accepted);
                    if (accepted) DisplaySelectionChanged?.Invoke();
                }
            };
            void Restore()
            {
                syncingMethod = true;
                try { picker.SelectedIndex = values.IndexOf(read()); }
                finally { syncingMethod = false; }
            }
            HeadedRow(id == "Capturemethod" ? desktop : group, title, description, Chooser(picker, tiles), info);
            return (picker, tiles);
        }
    }

    internal static (AutomaticGameCaptureSource Value, string Label, string Hint, bool Available)[] GameMethods(bool active)
    {
        var options = new List<(AutomaticGameCaptureSource, string, string, bool)>
        {
            (AutomaticGameCaptureSource.Automatic, "Automatic", "Uses Automatic fallback", true),
            (AutomaticGameCaptureSource.ObsGameHook, "OBS", "Bundled game capture only", true)
        };
        if (active)
            options.Add((AutomaticGameCaptureSource.GameWindowOnly, UiText.Get("borderlab.window"), UiText.Get("borderlab.hint"), true));
        options.Add((AutomaticGameCaptureSource.DisplayDuplication, "DXGI", "Allowed game display", true));
        return options.ToArray();
    }

    internal static void SetWindowCaptureAvailable(ComboBox picker, NativeSettingsColumnsPanel tiles, bool granted)
    {
        var item = picker.Items.OfType<ComboBoxItem>().Single(i => i.Tag is AutomaticGameCaptureSource.GameWindowOnly);
        var tile = tiles.Children[picker.Items.IndexOf(item)];
        item.Visibility = tile.Visibility = granted ? Visibility.Visible : Visibility.Collapsed;
        item.IsEnabled = granted;
        tile.IsEnabled = granted && picker.IsEnabled;
        item.Content = UiText.Get(granted ? "borderlab.window" : "borderlab.unavailable.choice");
    }
}
