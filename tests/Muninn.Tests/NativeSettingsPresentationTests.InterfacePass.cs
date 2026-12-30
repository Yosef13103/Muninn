using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Xml.Linq;
using Muninn.NativeUi;
using Muninn.Recording;
using Button = System.Windows.Controls.Button;

namespace Muninn.Tests;

// Layout and copy rules from the interface pass: spacing between neighbouring targets, one label per fact, controls that
// follow the active theme, and a mixer that uses the width it has.
public sealed partial class NativeSettingsPresentationTests
{
    private static string InterfaceSource()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir != null; dir = dir.Parent)
            if (File.Exists(Path.Combine(dir.FullName, "Muninn.slnx")))
                return Path.Combine(dir.FullName, "src", "Muninn", "NativeUi");
        throw new InvalidOperationException("Muninn.slnx not found.");
    }

    [Fact]
    public void Interface_catalog_has_every_used_key_no_orphans_and_contiguous_placeholders()
    {
        string folder = InterfaceSource();
        var entries = XDocument.Load(Path.Combine(folder, "InterfaceStrings.resx")).Root!.Elements("data").ToArray();
        var catalog = entries.ToDictionary(e => (string)e.Attribute("name")!, e => (string?)e.Element("value") ?? "", StringComparer.Ordinal);
        var code = Directory.EnumerateFiles(folder, "*.cs").Select(File.ReadAllText).ToArray();
        var literal = new Regex(@"""([a-z]+(?:\.[a-z]+)+)""");
        var literals = code.SelectMany(text => literal.Matches(text).Select(m => m.Groups[1].Value)).ToHashSet(StringComparer.Ordinal);
        var call = new Regex(@"InterfaceText\.(?:Get|Format)\(\s*""([^""]+)""");
        var direct = code.SelectMany(text => call.Matches(text).Select(m => m.Groups[1].Value)).ToHashSet(StringComparer.Ordinal);

        Assert.Empty(direct.Where(key => !catalog.ContainsKey(key)));
        Assert.Empty(catalog.Keys.Where(key => !literals.Contains(key)));
        foreach (var (key, text) in catalog)
        {
            Assert.False(string.IsNullOrWhiteSpace(text), key);
            var slots = Regex.Matches(text, @"\{(\d+)(?::[^}]*)?\}").Select(m => int.Parse(m.Groups[1].Value)).Distinct().Order().ToArray();
            Assert.True(slots.SequenceEqual(Enumerable.Range(0, slots.Length)), key);
        }
        Assert.Equal("no.such.key", InterfaceText.Get("no.such.key"));
    }

    [Theory]
    [InlineData(860, 4, 2)]
    [InlineData(560, 2, 2)]
    [InlineData(330, 1, 1)]
    public Task Mixer_groups_sit_side_by_side_and_stack_when_narrow(int width, int groupColumns, int destinationColumns) => Sta(() =>
    {
        var config = new MixerConfig(true, Rules: [new("discord", "Discord", "Chat"), new("obs", "OBS", "Off")]);
        var board = View().MixerBoard(() => config, next => config = next,
            () => Task.FromResult<IReadOnlyList<MixerApp>>([new("game", "Game App", false), new("discord", "Discord", false)]));
        ApplyTheme(board, "Dark");
        Arrange(board, width);
        Click(board, "MixerRefresh");
        Arrange(board, width);

        Border Strip(string channel) => Find<Border>(board, "MixerGroup:" + channel);
        int Columns(params string[] channels) => channels.Select(c => Math.Round(Bounds(Strip(c), board).Left)).Distinct().Count();
        Assert.Equal(groupColumns, Columns("Game", "Chat", "Media", "Aux"));
        Assert.Equal(destinationColumns, Columns("Solo", "Off"));
        // Destinations stay below the shared groups, and an empty strip is as tall a drop target as its neighbours.
        Assert.True(Bounds(Strip("Solo"), board).Top >= Bounds(Strip("Aux"), board).Bottom);
        if (groupColumns == 4)
            Assert.Single(new[] { "Game", "Chat", "Media", "Aux" }.Select(c => Math.Round(Strip(c).ActualHeight)).Distinct());
        foreach (string channel in new[] { "Game", "Chat", "Media", "Aux", "Solo", "Off" })
        {
            var strip = Strip(channel);
            Assert.True(strip.AllowDrop);
            Assert.True(Bounds(strip, board).Right <= board.ActualWidth + 1, channel);
            foreach (var control in Walk(strip).OfType<FrameworkElement>().Where(e => e is Slider or Button && VisibleLayout(e)))
                Assert.True(Bounds(control, strip).Right <= strip.ActualWidth + 1, $"{channel}: {AutomationProperties.GetAutomationId(control)}");
        }
        Assert.Equal("Move Discord", AutomationProperties.GetName(Find<Button>(board, "MixerAppMenu:discord")));
        Assert.DoesNotContain(Walk(Strip("Off")), e => e is Slider);
    });

    [Fact]
    public Task Mixer_cards_survive_a_resize_without_being_rebuilt() => Sta(() =>
    {
        var config = new MixerConfig(true);
        int writes = 0;
        var board = View().MixerBoard(() => config, next => { config = next; writes++; },
            () => Task.FromResult<IReadOnlyList<MixerApp>>([new("game", "Game App", false)]));
        ApplyTheme(board, "Dark");
        Arrange(board, 860);
        Click(board, "MixerRefresh");
        var level = Find<Slider>(board, "MixerAppLevel:game");
        foreach (int width in new[] { 330, 560, 860 })
        {
            Arrange(board, width);
            Assert.Same(level, Find<Slider>(board, "MixerAppLevel:game"));
        }
        Assert.Equal(0, writes);
    });

    [Fact]
    public Task Audio_devices_leave_space_between_refresh_and_the_first_switch() => Sta(() =>
    {
        var settings = new AppSettings { AppAudio = new(true) };
        var panel = View().CreateAudioRoutingPanel(settings, null,
            (_, _) => Task.FromResult(AudioRoutingApplyResult.Unchanged), appAudioSupported: true);
        ApplyTheme(panel, "Dark");
        Arrange(panel, 860);
        var refresh = Bounds(Find<Button>(panel, "AudioRefreshDevices"), panel);
        var first = Bounds(Find<ToggleButton>(panel, "MixerEnabled"), panel);
        Assert.True(first.Top - refresh.Bottom >= 8, $"{refresh} / {first}");
    });

    [Theory]
    [InlineData(840)]
    [InlineData(420)]
    public Task Updates_card_leads_with_the_result_and_keeps_every_fact(int width) => Sta(() =>
    {
        var settings = new AppSettings { CheckForUpdates = true };
        var observation = new NativeUpdateObservation(false, new DateTime(2026, 12, 30, 9, 39, 0), null, null);
        var access = new NativeUpdateSettingsAccess(() => true, () => true, () => observation, () => Task.CompletedTask,
            _ => true, _ => { }, _ => { }, () => true, _ => Task.FromResult<string?>(null));
        var panel = View().CreateUpdateSettingsPanel(settings, access);
        ApplyTheme(panel, "Dark");
        Arrange(panel, width);

        string[] Texts() => Walk(panel).OfType<TextBlock>().Where(t => t.Text.Length > 0).Select(t => t.Text).ToArray();
        Assert.DoesNotContain("Updates", Texts());
        Assert.Contains(Muninn.Updates.AppVersion.InstalledDisplay, Find<TextBlock>(panel, "UpdateInstalledVersion").Text);
        Assert.Contains("Last checked:", Find<TextBlock>(panel, "UpdateLastChecked").Text);
        // Checking never installs: that promise stays visible, not only in help text.
        Assert.Contains(Texts(), text => text.Contains("does not install or restart"));
        var install = Find<Button>(panel, "InstallMuninnUpdate");
        Assert.Equal(Visibility.Collapsed, install.Visibility);

        observation = observation with { AvailableVersion = "9.0.0" };
        panel.RaiseEvent(new RoutedEventArgs(FrameworkElement.LoadedEvent));
        Arrange(panel, width);
        Assert.Equal(Visibility.Visible, install.Visibility);
        Assert.Equal("Update available: 9.0.0", Find<TextBlock>(panel, "UpdateAvailabilityStatus").Text);
        foreach (string id in new[] { "InstallMuninnUpdate", "CheckForUpdatesNow" })
        {
            var bounds = Bounds(Find<Button>(panel, id), panel);
            Assert.True(bounds.Left >= -1 && bounds.Right <= panel.ActualWidth + 1, $"{id} at {width}: {bounds}");
        }
    });

    [Fact]
    public Task External_player_names_the_choice_once_and_offers_only_the_alternatives() => Sta(() =>
    {
        foreach (var (path, label, vlc, reset) in new (string?, string, bool, bool)[]
        {
            (null, "Windows default app", true, false),
            (@"C:\Fixture\vlc.exe", "VLC media player", false, true),
            (@"C:\Fixture\other.exe", "other", true, true),
        })
        {
            var settings = new AppSettings { ExternalPlayerPath = path };
            var panel = View().CreateExternalPlayerPanel(settings, () => null, () => null, _ => true);
            Assert.Equal(label, Find<TextBlock>(panel, "CurrentExternalPlayer").Text);
            Assert.Equal(Visibility.Visible, Find<Button>(panel, "ChooseExternalPlayer").Visibility);
            Assert.Equal(vlc, Find<Button>(panel, "ChooseExternalVlc").Visibility == Visibility.Visible);
            Assert.Equal(reset, Find<Button>(panel, "ResetExternalPlayer").Visibility == Visibility.Visible);
            Assert.DoesNotContain(Walk(panel).OfType<Button>(), b => b.Content?.ToString()?.Contains("(selected)") == true);
            Assert.Equal(Visibility.Collapsed, Find<TextBlock>(panel, "ExternalPlayerPreferenceStatus").Visibility);
        }
    });

    [Theory]
    [InlineData("Dark")]
    [InlineData("Light")]
    [InlineData("Onyx")]
    public Task Theme_card_actions_use_the_shell_accent_for_built_in_themes(string theme) => Sta(() =>
    {
        if (SystemParameters.HighContrast) return;
        var host = new Border();
        foreach (var token in new[] { "Accent", "AccentHover", "OnAccent", "Sunken" }) host.Resources[token] = new SolidColorBrush();
        NativeThemeCardLayout.ApplyColors(host, theme);
        Assert.Same(host.Resources["Accent"], host.Resources["ThemeCardAccent"]);
        Assert.Same(host.Resources["AccentHover"], host.Resources["ThemeCardAccentHover"]);
        Assert.Same(host.Resources["OnAccent"], host.Resources["ThemeCardOnAccent"]);
        Assert.Same(host.Resources["Sunken"], host.Resources["ThemeCardInput"]);
        // A token the host cannot see still resolves.
        Assert.IsAssignableFrom<Brush>(host.Resources["ThemeCardInk"]);
    });
}
