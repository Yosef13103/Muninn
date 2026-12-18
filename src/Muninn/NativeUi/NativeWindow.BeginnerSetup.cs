using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using Muninn.Recording;
using Muninn.Shell;

namespace Muninn.NativeUi;

public partial class NativeWindow
{
    private ScrollViewer? beginnerSetupView;

    internal void OpenBeginnerSetup()
    {
        if (LiveRecorderAllowed && CanNavigateWorkspace("Setup"))
            _ = ChangeNativeWorkspaceAsync("Setup");
    }

    internal static bool BeginnerCanSave(RecorderState state, Hotkey? shortcut) =>
        state.Running && state.ReadyEpoch.HasValue && state.Error == null &&
        state.Mode is not (RecordingMode.Unavailable or RecordingMode.Recovering) && shortcut is { IsEmpty: false };

    private ScrollViewer BuildBeginnerSetup()
    {
        var settings = AppSettings.Current;
        var host = App.Host!;
        Hotkey shortcut = host.SuggestBeginnerShortcut();
        bool listening = false;
        CancellationTokenSource? checking = null;
        var panel = new StackPanel { MaxWidth = 600 };
        var card = new Border
        {
            Child = panel, Padding = new Thickness(24), Margin = new Thickness(16),
            CornerRadius = new CornerRadius(12), BorderThickness = new Thickness(1),
            MaxWidth = 650, HorizontalAlignment = HorizontalAlignment.Stretch, VerticalAlignment = VerticalAlignment.Top,
        };
        Res(card, Border.BackgroundProperty, "Raised");
        Res(card, Border.BorderBrushProperty, "Line");
        var scroll = new ScrollViewer
        {
            Content = card, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
        };
        Auto(scroll, "BeginnerSetup", "Set up Muninn");

        TextBlock Words(string text, double size = 14, string ink = "Fg2")
        {
            var block = T(text, size, ink, size >= 16);
            block.TextWrapping = TextWrapping.Wrap;
            block.TextTrimming = TextTrimming.None;
            return block;
        }
        Button Action(string id, string text, string help, string style = "StandardButton")
        {
            var button = new Button { Content = text, MinHeight = 32, MinWidth = 76, Margin = new Thickness(0, 0, 8, 6) };
            Res(button, Control.StyleProperty, style);
            Res(button, FocusVisualStyleProperty, "SetupFocusRing");
            Auto(button, id, text);
            AutomationProperties.SetHelpText(button, help);
            return button;
        }

        var heading = Words("Save your first clip", 24, "Fg1");
        AutomationProperties.SetHeadingLevel(heading, AutomationHeadingLevel.Level1);
        panel.Children.Add(heading);
        var intro = Words("Muninn keeps the most recent gameplay ready to save. Press your clip shortcut after something happens. The video goes into the folder you choose.");
        intro.Margin = new Thickness(0, 6, 0, 18);
        panel.Children.Add(intro);

        var fields = new StackPanel();
        panel.Children.Add(fields);
        fields.Children.Add(Words("Clip shortcut", 16, "Fg1"));
        var shortcutField = new WrapPanel { Margin = new Thickness(0, 6, 0, 12) };
        var keys = new Border { Child = Words(shortcut.ToString(), 14, "Fg1"), CornerRadius = new CornerRadius(6),
            Padding = new Thickness(12, 6, 12, 6), Margin = new Thickness(0, 0, 8, 6) };
        var keyText = (TextBlock)keys.Child;
        Res(keys, Border.BackgroundProperty, "Sunken");
        var change = Action("BeginnerSetupChangeShortcut", "Change", "Change the keyboard shortcut used to save a clip.");
        Auto(change, "BeginnerSetupChangeShortcut", "Change clip shortcut");
        change.Tag = "NativeHotkeyCapture";
        shortcutField.Children.Add(keys);
        shortcutField.Children.Add(change);
        fields.Children.Add(shortcutField);

        fields.Children.Add(Words("Save clips to", 16, "Fg1"));
        var folder = new TextBox { Text = settings.ClipsFolder, MinHeight = 32, Margin = new Thickness(0, 0, 8, 6),
            VerticalContentAlignment = VerticalAlignment.Center };
        Res(folder, FocusVisualStyleProperty, "SetupFocusRing");
        Auto(folder, "BeginnerSetupFolder", "Save clips to");
        AutomationProperties.SetHelpText(folder, "Enter a local folder or select Browse.");
        var browse = Action("BeginnerSetupBrowse", "Browse", "Choose a local folder.");
        var folderField = new DockPanel { Margin = new Thickness(0, 6, 0, 12) };
        DockPanel.SetDock(browse, Dock.Right);
        folderField.Children.Add(browse);
        folderField.Children.Add(folder);
        KeyboardNavigation.SetTabIndex(folder, 1);
        KeyboardNavigation.SetTabIndex(browse, 2);
        fields.Children.Add(folderField);

        const string discordHelp = "Record Discord windows during calls. Clips can show private messages and video. Choose playback devices and microphones separately in Audio settings.";
        var discord = new CheckBox
        {
            Content = Words("Discord clips", 14, "Fg1"), MinHeight = 32, VerticalContentAlignment = VerticalAlignment.Center,
        };
        Res(discord, FocusVisualStyleProperty, "SetupFocusRing");
        Auto(discord, "BeginnerSetupDiscord", "Discord clips");
        AutomationProperties.SetHelpText(discord, discordHelp);
        var discordNote = Words(discordHelp, 12);
        var discordContent = new StackPanel { Margin = new Thickness(12, 0, 0, 6) };
        discordContent.Children.Add(discord);
        discordContent.Children.Add(discordNote);
        discordContent.Visibility = Visibility.Collapsed;
        if (settings.RequiresLegacyMigrationReview)
        {
            var migrated = Words("Your QuickClip library is here. Setup uses safe recording defaults. Review audio and other capture options in Settings when you need them.");
            migrated.Margin = new Thickness(0, 2, 0, 10);
            fields.Children.Add(migrated);
        }
        var oneClick = Words("Keep these choices and select Set up Muninn to start with recommended settings.");
        oneClick.Margin = new Thickness(0, 2, 0, 0);
        fields.Children.Add(oneClick);
        fields.Children.Add(Words("To record sound, choose audio devices in More settings.", 12));

        var footer = new WrapPanel { Margin = new Thickness(0, 10, 0, 0) };
        var start = Action("BeginnerSetupSubmit", "Set up Muninn", "Check this PC and turn on replay with the selected settings.", "PrimaryButton");
        var more = Action("BeginnerSetupMore", "More settings", "Open Settings to choose audio devices and change recording options.", "GhostButton");
        var discordOptions = Action("BeginnerSetupDiscordOptions", "Show Discord options", "Change whether the optional Discord window capture choice is shown.", "GhostButton");
        discordOptions.HorizontalAlignment = HorizontalAlignment.Left;
        discordOptions.Click += (_, _) =>
        {
            bool show = discordContent.Visibility != Visibility.Visible;
            discordContent.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
            string label = show ? "Hide Discord options" : "Show Discord options";
            discordOptions.Content = label;
            AutomationProperties.SetName(discordOptions, label);
        };
        var optional = new StackPanel();
        optional.Children.Add(discordOptions);
        optional.Children.Add(discordContent);
        var cancel = Action("BeginnerSetupCancel", "Cancel", "Cancel the setup check.");
        var recover = Action("BeginnerSetupRecovery", "", "");
        var openFolder = Action("BeginnerSetupOpenFolder", "Open clip folder", "Open the folder where Muninn saves clips.", "PrimaryButton");
        var openClips = Action("BeginnerSetupOpenClips", "View clips", "Open your clip library.");
        KeyboardNavigation.SetTabIndex(start, 4);
        KeyboardNavigation.SetTabIndex(discord, 3);
        KeyboardNavigation.SetTabIndex(change, 0);
        KeyboardNavigation.SetTabIndex(more, 10);
        start.IsDefault = true;
        var statusLine = new DockPanel { Visibility = Visibility.Collapsed, Margin = new Thickness(0, 10, 0, 0) };
        var statusMark = new ContentControl { Margin = new Thickness(0, 1, 8, 0), VerticalAlignment = VerticalAlignment.Top };
        var status = Words("");
        Auto(status, "BeginnerSetupStatus", "Setup status");
        AutomationProperties.SetLiveSetting(status, AutomationLiveSetting.Polite);
        statusLine.Children.Add(statusMark);
        statusLine.Children.Add(status);
        panel.Children.Add(statusLine);
        panel.Children.Add(footer);
        foreach (var button in new[] { start, cancel, recover, openFolder, openClips, more }) footer.Children.Add(button);
        panel.Children.Add(optional);

        BeginnerSetupResult? outcome = null;
        Action? recoverAction = null;
        void Status(string message, string? glyph = null, bool error = false)
        {
            if (status.Text == message) return;
            status.Text = message;
            statusLine.Visibility = message.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
            AutomationProperties.SetName(status, message);
            statusMark.Content = glyph == null ? null : Glyph(glyph, 14, error ? "Err" : "Fg2");
            statusMark.Visibility = glyph == null ? Visibility.Collapsed : Visibility.Visible;
            AutomationProperties.SetLiveSetting(status, error ? AutomationLiveSetting.Assertive : AutomationLiveSetting.Polite);
            if (System.Windows.Automation.Peers.UIElementAutomationPeer.FromElement(status) is { } peer)
                peer.RaiseAutomationEvent(System.Windows.Automation.Peers.AutomationEvents.LiveRegionChanged);
        }
        void BeginShortcutChange()
        {
            listening = true;
            Status("Press a new shortcut. Press Esc to keep your current shortcut.");
            change.Focus();
        }
        void ChooseFolder()
        {
            var dialog = new Microsoft.Win32.OpenFolderDialog { Title = "Choose a clips folder" };
            if (Directory.Exists(folder.Text)) dialog.InitialDirectory = folder.Text;
            if (dialog.ShowDialog(this) == true) folder.Text = dialog.FolderName;
            folder.Focus();
        }
        void Refresh()
        {
            bool busy = checking != null;
            bool complete = !settings.CanRunBeginnerSetup;
            fields.Visibility = complete ? Visibility.Collapsed : Visibility.Visible;
            fields.IsEnabled = !busy;
            start.Visibility = !complete && !busy ? Visibility.Visible : Visibility.Collapsed;
            start.IsEnabled = !listening;
            cancel.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
            recover.Visibility = Visibility.Collapsed;
            more.IsEnabled = !busy;
            openFolder.Visibility = Visibility.Collapsed;
            openClips.Visibility = complete ? Visibility.Visible : Visibility.Collapsed;
            optional.Visibility = complete ? Visibility.Collapsed : Visibility.Visible;
            optional.IsEnabled = !busy;
            if (busy)
            {
                Status("Checking your PC. This usually takes a few seconds.", "clock");
                return;
            }
            if (listening) return;
            if (outcome is { Accepted: false } issue)
            {
                start.Visibility = Visibility.Collapsed;
                Status(issue.Message ?? "Could not finish setup.", "info", error: true);
                (string Label, Action Run) recovery = issue.Recovery switch
                {
                    BeginnerSetupRecovery.Folder or BeginnerSetupRecovery.Space => ("Choose another folder", ChooseFolder),
                    BeginnerSetupRecovery.Shortcut => ("Press a new shortcut", BeginShortcutChange),
                    _ => ("Try again", () => _ = SubmitAsync())
                };
                recoverAction = recovery.Run;
                recover.Content = recovery.Label;
                AutomationProperties.SetName(recover, recovery.Label);
                AutomationProperties.SetHelpText(recover, issue.Message ?? recovery.Label);
                recover.Visibility = Visibility.Visible;
                return;
            }
            if (!complete)
            {
                Status("");
                return;
            }
            var state = Recorder.Instance.State;
            var active = host.ActiveSaveShortcut;
            if (BeginnerCanSave(state, active))
            {
                Status($"Ready. Press {active} to save a clip.", "check");
                openFolder.Visibility = Visibility.Visible;
            }
            else if (state.Error != null || state.Mode == RecordingMode.Unavailable)
            {
                Status("Muninn could not start recording. Check Capture & displays.", "info", error: true);
                const string label = "Open capture settings";
                recover.Content = label;
                AutomationProperties.SetName(recover, label);
                AutomationProperties.SetHelpText(recover, "Review capture methods and allowed displays.");
                recoverAction = () => OpenPopoverSettings("capture");
                recover.Visibility = Visibility.Visible;
            }
            else
            {
                string waiting = !settings.RecordingEnabled ? "Replay is off. Turn it on in Settings to save clips." :
                    state.Running ? "Filling the replay buffer." :
                    settings.DiscordCaptureEnabled ? "Open a supported game or join a Discord call to start recording." :
                    "Open a supported game to start recording.";
                Status(outcome?.Message is { } detail ? $"{waiting} {detail}" : waiting, "clock");
            }
        }
        async Task SubmitAsync()
        {
            if (!LiveRecorderAllowed || !ReferenceEquals(App.Host, host) || !settings.CanRunBeginnerSetup || checking != null || listening)
                return;
            using var request = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
            checking = request;
            outcome = null;
            Refresh();
            try
            {
                var result = await host.RequestBeginnerSetupAsync(folder.Text.Trim(), shortcut, discord.IsChecked == true, request.Token);
                if (!request.IsCancellationRequested) outcome = result;
            }
            finally
            {
                checking = null;
                if (scroll.IsLoaded && !closed)
                {
                    Refresh();
                    if (outcome is { Accepted: false }) recover.Focus();
                    else if (settings.CanRunBeginnerSetup) start.Focus();
                }
            }
        }
        change.Click += (_, _) => { BeginShortcutChange(); Refresh(); };
        change.LostKeyboardFocus += (_, _) => { listening = false; Refresh(); };
        change.PreviewKeyDown += (_, e) =>
        {
            if (!listening) return;
            var key = e.Key == Key.System ? e.SystemKey : e.Key;
            if (key == Key.Tab) return;
            e.Handled = true;
            if (key == Key.Escape) { listening = false; Refresh(); return; }
            if (Hotkey.IsModifierKey(key)) return;
            var candidate = Hotkey.FromWpf(Keyboard.Modifiers, key);
            if (RecordingHotkeys.Validate(candidate) != HotkeyRegistration.Registered)
            {
                Status("Choose a different shortcut. Windows reserves this one.", "info", error: true);
                return;
            }
            shortcut = candidate;
            keyText.Text = shortcut.ToString();
            outcome = null;
            listening = false;
            Refresh();
        };
        browse.Click += (_, _) => ChooseFolder();
        folder.TextChanged += (_, _) =>
        {
            if (outcome?.Recovery is BeginnerSetupRecovery.Folder or BeginnerSetupRecovery.Space) outcome = null;
            Refresh();
        };
        start.Click += async (_, _) => await SubmitAsync();
        cancel.Click += (_, _) => checking?.Cancel();
        recover.Click += (_, _) => recoverAction?.Invoke();
        more.Click += (_, _) => Navigate("Settings");
        openClips.Click += (_, _) => Navigate("Clips");
        openFolder.Click += (_, _) =>
        {
            try
            {
                using var explorer = Process.Start(new ProcessStartInfo(settings.ClipsFolder) { UseShellExecute = true });
            }
            catch (System.ComponentModel.Win32Exception)
            {
                Notify("Could not open the clip folder. Check the location in Settings.");
            }
        };

        var updates = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
        updates.Tick += (_, _) => { if (!settings.CanRunBeginnerSetup) Refresh(); };
        scroll.Loaded += (_, _) =>
        {
            Refresh();
            updates.Start();
            if (start.IsVisible) Dispatcher.BeginInvoke(DispatcherPriority.Input, () => FocusInWindow(start));
        };
        scroll.Unloaded += (_, _) => { updates.Stop(); checking?.Cancel(); };
        Refresh();
        return scroll;
    }
}
