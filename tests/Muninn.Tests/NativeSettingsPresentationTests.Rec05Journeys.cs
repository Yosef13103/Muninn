using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using Muninn.NativeUi;
using Muninn.Themes;
using Muninn.Updates;
using Button = System.Windows.Controls.Button;
using ComboBox = System.Windows.Controls.ComboBox;

namespace Muninn.Tests;

public sealed partial class NativeSettingsPresentationTests
{
    [Fact]
    public Task Saved_theme_rename_preserves_palette_active_choice_and_unsaved_draft() => WithSettings(settings =>
    {
        var before = (settings.Theme, settings.CustomThemeJson, settings.SavedCustomThemes);
        bool accept = true;
        int writes = 0;
        string? requested = null;
        try
        {
            var first = new ThemeDocument("First", ThemePalette.Get(ThemeChoice.Dark));
            var second = new ThemeDocument("Second", ThemePalette.Get(ThemeChoice.Light));
            settings.Theme = "Custom";
            settings.CustomThemeJson = SavedThemes.Encode(first);
            settings.SavedCustomThemes = [SavedThemes.Encode(first), SavedThemes.Encode(second)];
            var view=View();
            view.SelectFromShell("appearance");
            view.ThemeFileAccess = new NativeThemeFileAccess(_ => {}, () => null, () => null,
                () => { writes++; return accept; }, (_, _, _) => Task.FromResult(true), RenameText: _ => requested);
            Find<ToggleButton>(view, "CustomThemeExpansion").IsChecked = true;
            Find<ToggleButton>(view, "SavedCustomThemes").IsChecked = true;
            var draft = Find<TextBox>(view, "CustomThemeJson");
            var status = Find<TextBlock>(view, "ThemeDraftStatus");
            void Rename(string saved, string name)
            {
                requested = name;
                var button = Walk(view).OfType<Button>().Single(b =>
                    System.Windows.Automation.AutomationProperties.GetName(b) == "Rename " + saved);
                button.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            }
            draft.Text = "unsaved independent draft";
            Rename("Second", "first");
            Assert.Contains("already uses", status.Text);
            Assert.Equal(0, writes);
            accept = false;
            Rename("Second", "Second revised");
            Assert.Contains("not saved", status.Text);
            Assert.Equal(1, writes);
            Assert.Equal("Second", ThemeResources.ReadSaved(settings.SavedCustomThemes[1])!.Name);
            accept = true;
            Rename("Second", "Second revised");
            Assert.Equal(2, writes);
            Assert.Contains(Walk(view), item => System.Windows.Automation.AutomationProperties.GetName(item) == "Rename Second revised");
            Assert.Equal(SavedThemes.Encode(second with { Name = "Second revised" }), settings.SavedCustomThemes[1]);
            Assert.Equal(SavedThemes.Encode(first), settings.CustomThemeJson);
            Assert.Equal("unsaved independent draft", draft.Text);
            Rename("First", "First revised");
            Assert.Equal(3, writes);
            Assert.Equal("Custom", settings.Theme);
            Assert.Equal(SavedThemes.Encode(first with { Name = "First revised" }), settings.CustomThemeJson);
            var restored = AppSettings.Parse(settings.ToJson());
            Assert.Equal(settings.CustomThemeJson, restored.CustomThemeJson);
            Assert.Equal(settings.SavedCustomThemes, restored.SavedCustomThemes);
            Assert.Equal("unsaved independent draft", draft.Text);
        }
        finally { (settings.Theme, settings.CustomThemeJson, settings.SavedCustomThemes) = before; }
    });

    [Fact]
    public Task Update_card_reports_gate_actual_observation_and_manual_result_without_network() => WithSettings(settings =>
    {
        var original = settings.CheckForUpdates;
        try
        {
            settings.CheckForUpdates = true;
            var view=View();
            view.SelectFromShell("appearance");
            view.AttachUpdateSettings(false);
            string installed = Muninn.Updates.AppVersion.InstalledDisplay;
            Assert.Equal(installed, Find<TextBlock>(view, "SettingsVersion").Text);
            Assert.Contains(installed, Find<TextBlock>(view, "UpdateInstalledVersion").Text);
            Assert.Empty(Walk(view).Where(e => System.Windows.Automation.AutomationProperties.GetAutomationId(e) == "SettingsUnavailable:Updates"));
            var blocked = Find<TextBlock>(view, "UpdateAvailabilityStatus");
            Assert.Contains("Protected preview", blocked.Text);
            Assert.False(Find<Button>(view, "CheckForUpdatesNow").IsEnabled);
            if (AppProfile.IsPersonal) Assert.False(Updater.IsEnabled);

            bool admitted = false, enabled = false, save = false;
            int reads = 0, checks = 0, writes = 0;
            var observation = new NativeUpdateObservation(false, null, null, null);
            var access = new NativeUpdateSettingsAccess(() => admitted, () => enabled,
                () => { reads++; return observation; },
                () => { checks++; observation = new(false, new DateTime(2026, 12, 1, 12, 0, 0), "9.0.0", null); return Task.CompletedTask; },
                requested => { writes++; if (!save) return false; settings.CheckForUpdates = requested; return true; },
                _ => {}, _ => {});
            var panel = view.CreateUpdateSettingsPanel(settings, access);
            var manual = Find<Button>(panel, "CheckForUpdatesNow");
            var automatic = Find<ToggleButton>(panel, "Checkforupdatesautomatically");
            var status = Find<TextBlock>(panel, "UpdateAvailabilityStatus");
            void Refresh() => panel.RaiseEvent(new RoutedEventArgs(FrameworkElement.LoadedEvent));
            void Toggle(bool value)
            {
                automatic.IsChecked = value;
                automatic.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            }
            Click(panel, "CheckForUpdatesNow");
            Toggle(false);
            Assert.Equal(0, reads + checks + writes);
            Assert.True(settings.CheckForUpdates);
            admitted = true;
            Refresh();
            Assert.Contains("isolated profile", status.Text);
            Assert.False(manual.IsEnabled);
            Click(panel, "CheckForUpdatesNow");
            Assert.Equal(0, checks);
            enabled = true;
            Refresh();
            Assert.Equal("Not checked yet.", status.Text);
            Assert.True(manual.IsEnabled);
            Toggle(false);
            Assert.Equal(1, writes);
            Assert.True(automatic.IsChecked);
            Assert.True(settings.CheckForUpdates);
            save = true;
            Toggle(false);
            Assert.Equal(2, writes);
            Assert.False(AppSettings.Parse(settings.ToJson()).CheckForUpdates);
            Assert.Equal(0, checks);
            Click(panel, "CheckForUpdatesNow");
            Assert.Equal(1, checks);
            Assert.Equal("Update available: 9.0.0", status.Text);
            Assert.Contains("Last checked:", Find<TextBlock>(panel, "UpdateLastChecked").Text);
            observation = new(false, null, "9.0.0", null, IsCached: true);
            Refresh();
            Assert.Equal("Update available: 9.0.0 (last known; not checked this session)", status.Text);
            observation = new(false, DateTime.Now, "9.0.0", "fixture failure", IsCached: true);
            Refresh();
            Assert.Contains("Update available: 9.0.0", status.Text);
            Assert.Contains("fixture failure", status.Text);
            Assert.True(manual.IsEnabled);
            observation = new(false, DateTime.Now, null, "fixture failure");
            Refresh();
            Assert.Contains("fixture failure", status.Text);
            observation = new(true, null, null, null);
            Refresh();
            Assert.False(manual.IsEnabled);
            Click(panel, "CheckForUpdatesNow");
            Assert.Equal(1, checks);
            admitted = false;
            Refresh();
            Assert.False(manual.IsEnabled);
            Assert.Contains("Protected preview", status.Text);
        }
        finally { settings.CheckForUpdates = original; }
    });

    [Fact]
    public Task Paused_completed_setup_review_can_resume_directly_without_rearming() => Sta(() =>
    {
        var settings = new AppSettings { ReplayOnboardingCompleted = true, GuidedSetupStep = 3, RecordingEnabled = false };
        int begin = 0, complete = 0;
        var routes = new List<int>();
        var guide = new NativeSettingsView.SetupGuide(settings, () => true,
            step => { settings.GuidedSetupStep = step; return true; },
            () => { begin++; return Task.FromResult(true); },
            () => { complete++; return Task.FromResult<string?>(null); }, routes.Add);
        guide.Attach(new NativeTourCoach());
        Assert.Equal(Visibility.Visible, guide.Card.Visibility);
        Assert.Equal("Resume setup", guide.Card.Start.Content);
        guide.Card.Start.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        Assert.True(guide.Active);
        Assert.Equal(3, Assert.Single(routes));
        guide.Card.Pause.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        Assert.False(guide.Active);
        Assert.Equal(Visibility.Visible, guide.Card.Visibility);
        guide.Card.Start.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        Assert.True(guide.Active);
        Assert.Equal(new[] { 3, 3 }, routes);
        Assert.Equal(0, begin + complete);
        Assert.False(settings.RecordingEnabled);
        Assert.True(AppSettings.Parse(settings.ToJson()).ReplayOnboardingCompleted);
        Assert.Equal(3, AppSettings.Parse(settings.ToJson()).GuidedSetupStep);
        Assert.True(new AppSettings().CloseToTray);
        Assert.False(AppSettings.Parse("{\"CloseToTray\":false}").CloseToTray);
    });
}
