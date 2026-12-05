using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using QuickClip.Shell;
using Button = System.Windows.Controls.Button;

namespace QuickClip.NativeUi;

internal sealed partial class NativeSettingsView
{
    private void BuildExternalPlayer(GroupUi group, AppSettings settings)
    {
        bool admitted = NativeWindow.LiveRecorderAllowed;
        var panel = CreateExternalPlayerPanel(settings,
            admitted ? () =>
            {
                if (!NativeWindow.LiveRecorderAllowed) return null;
                var picker = new Microsoft.Win32.OpenFileDialog
                {
                    Title = "Choose external player", Filter = "Applications (*.exe)|*.exe",
                    CheckFileExists = true, Multiselect = false
                };
                return picker.ShowDialog(Window.GetWindow(this)) == true ? picker.FileName : null;
            } : null,
            admitted ? () => NativeWindow.LiveRecorderAllowed ? ExternalPlayer.FindVlc() : null : null,
            admitted ? requested => NativeWindow.LiveRecorderAllowed &&
                !AppSettings.SaveDisabled && TryExternalPlayerPreference(settings, requested, () => settings.TrySave()) : null);
        Row(group, "External player",
            "Used when explicitly opening a saved clip outside Muninn. Windows file associations are not changed.", panel);
    }

    internal static bool TryExternalPlayerPreference(AppSettings settings, string? requested, Func<bool> save) =>
        NativeSettingCommit.TrySet(() => settings.ExternalPlayerPath, value => settings.ExternalPlayerPath = value,
            requested, save, value => value == null || ExternalPlayer.IsExecutablePath(value));

    // No discovery, validation of saved paths, process launches or writes during construction.
    // The production delegates are admitted explicitly; fixture tests can exercise the same controls.
    internal FrameworkElement CreateExternalPlayerPanel(AppSettings settings,
        Func<string?>? browse, Func<string?>? findVlc, Func<string?, bool>? commit)
    {
        var panel = new StackPanel();
        AutomationProperties.SetAutomationId(panel, "ExternalPlayerPreferences");
        var current = Text("", "Fg1", 13, FontWeights.SemiBold);
        AutomationProperties.SetAutomationId(current, "CurrentExternalPlayer");
        AutomationProperties.SetName(current, "Current external player");
        panel.Children.Add(current);
        var status = Note(commit == null
            ? "Read-only in protected preview. No player or installed applications are accessed."
            : "Choose an existing player or use the Windows default.");
        AutomationProperties.SetAutomationId(status, "ExternalPlayerPreferenceStatus");
        AutomationProperties.SetLiveSetting(status, AutomationLiveSetting.Polite);
        var actions = new WrapPanel();
        var choose = ActionButton("Browse for player…", "ChooseExternalPlayer");
        var vlc = ActionButton("Use installed VLC", "ChooseExternalVlc");
        var reset = ActionButton("Use Windows default", "ResetExternalPlayer");
        actions.Children.Add(choose);
        actions.Children.Add(vlc);
        actions.Children.Add(reset);
        panel.Children.Add(actions);
        panel.Children.Add(status);
        bool busy = false;

        void Refresh()
        {
            current.Text = ExternalPlayer.Label(settings.ExternalPlayerPath);
            bool windows = settings.ExternalPlayerPath == null;
            // Use the same VLC identification as the persisted player label;
            // do not scan installations or access the filesystem on refresh.
            bool isVlc = !windows && string.Equals(System.IO.Path.GetFileNameWithoutExtension(settings.ExternalPlayerPath),
                "vlc", StringComparison.OrdinalIgnoreCase);
            MarkSelected(choose, !windows && !isVlc, "Browse for player…");
            MarkSelected(vlc, isVlc, "Use installed VLC");
            MarkSelected(reset, windows, "Use Windows default");
            choose.IsEnabled = !busy && commit != null && browse != null;
            vlc.IsEnabled = !busy && commit != null && findVlc != null;
            reset.IsEnabled = !busy && commit != null && settings.ExternalPlayerPath != null;
        }

        static void MarkSelected(Button button, bool selected, string label)
        {
            button.Content = selected ? label + " (selected)" : label;
            button.SetResourceReference(FrameworkElement.StyleProperty, selected ? "PrimaryButton" : "StandardButton");
            AutomationProperties.SetItemStatus(button, selected ? "Selected" : "");
        }
        void Apply(Func<string?> selection, bool nullMeansDefault, string emptyMessage)
        {
            if (busy || commit == null) return;
            busy = true;
            Refresh();
            try
            {
                string? requested = selection();
                if (requested == null && !nullMeansDefault)
                {
                    status.Text = emptyMessage;
                    return;
                }
                if (requested != null && !ExternalPlayer.IsExecutablePath(requested))
                {
                    status.Text = "Choose an existing player executable other than Muninn.";
                    return;
                }
                status.Text = commit(requested)
                    ? "External player preference saved. No player was opened."
                    : "Could not save external player preference. Previous selection retained.";
            }
            catch (Exception ex)
            {
                Log.Failure(DiagnosticCategory.Settings, "External player preference failed", ex);
                status.Text = "Could not change external player. Current preference retained.";
            }
            finally { busy = false; Refresh(); }
        }

        choose.Click += (_, _) => { if (choose.IsEnabled && browse != null) Apply(browse, false, "Player selection cancelled."); };
        vlc.Click += (_, _) => { if (vlc.IsEnabled && findVlc != null) Apply(findVlc, false, "VLC was not found in the standard installation locations."); };
        reset.Click += (_, _) => { if (reset.IsEnabled) Apply(() => null, true, ""); };
        Refresh();
        return panel;
    }
}
