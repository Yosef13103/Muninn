using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using Muninn.Shell;
using Button = System.Windows.Controls.Button;

namespace Muninn.NativeUi;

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
                    Title = InterfaceText.Get("player.picker.title"), Filter = "Applications (*.exe)|*.exe",
                    CheckFileExists = true, Multiselect = false
                };
                return picker.ShowDialog(Window.GetWindow(this)) == true ? picker.FileName : null;
            } : null,
            admitted ? () => NativeWindow.LiveRecorderAllowed ? ExternalPlayer.FindVlc() : null : null,
            admitted ? requested => NativeWindow.LiveRecorderAllowed &&
                !AppSettings.SaveDisabled && TryExternalPlayerPreference(settings, requested, () => settings.TrySave()) : null);
        Row(group, "External player", InterfaceText.Get("player.help"), panel);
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
        var status = SubText("");
        AutomationProperties.SetAutomationId(status, "ExternalPlayerPreferenceStatus");
        AutomationProperties.SetLiveSetting(status, AutomationLiveSetting.Polite);
        var actions = new WrapPanel();
        var choose = ActionButton(InterfaceText.Get("player.browse"), "ChooseExternalPlayer");
        var vlc = ActionButton(InterfaceText.Get("player.vlc"), "ChooseExternalVlc");
        var reset = ActionButton(InterfaceText.Get("player.default"), "ResetExternalPlayer");
        AutomationProperties.SetName(choose, InterfaceText.Get("player.browse.name"));
        AutomationProperties.SetName(vlc, InterfaceText.Get("player.vlc.name"));
        AutomationProperties.SetName(reset, InterfaceText.Get("player.default.name"));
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
            // The current player is named above; only the alternatives are offered.
            bool vlcFocused = vlc.IsKeyboardFocused, resetFocused = reset.IsKeyboardFocused;
            vlc.Visibility = isVlc ? Visibility.Collapsed : Visibility.Visible;
            reset.Visibility = windows ? Visibility.Collapsed : Visibility.Visible;
            AutomationProperties.SetItemStatus(vlc, isVlc ? "Selected" : "");
            AutomationProperties.SetItemStatus(reset, windows ? "Selected" : "");
            choose.IsEnabled = !busy && commit != null && browse != null;
            vlc.IsEnabled = !busy && commit != null && findVlc != null;
            reset.IsEnabled = !busy && commit != null && settings.ExternalPlayerPath != null;
            if (vlcFocused && isVlc || resetFocused && windows) choose.Focus();
        }

        void Say(string message)
        {
            status.Text = message;
            status.Visibility = message.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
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
                    Say(emptyMessage);
                    return;
                }
                if (requested != null && !ExternalPlayer.IsExecutablePath(requested))
                {
                    Say(InterfaceText.Get("player.invalid"));
                    return;
                }
                Say(InterfaceText.Get(commit(requested) ? "player.saved" : "player.save.failed"));
            }
            catch (Exception ex)
            {
                Log.Failure(DiagnosticCategory.Settings, "External player preference failed", ex);
                Say(InterfaceText.Get("player.failed"));
            }
            finally { busy = false; Refresh(); }
        }

        choose.Click += (_, _) => { if (choose.IsEnabled && browse != null) Apply(browse, false, InterfaceText.Get("player.cancelled")); };
        vlc.Click += (_, _) => { if (vlc.IsEnabled && findVlc != null) Apply(findVlc, false, InterfaceText.Get("player.vlc.missing")); };
        reset.Click += (_, _) => { if (reset.IsEnabled) Apply(() => null, true, ""); };
        Say(commit == null ? InterfaceText.Get("player.preview") : "");
        Refresh();
        return panel;
    }
}
