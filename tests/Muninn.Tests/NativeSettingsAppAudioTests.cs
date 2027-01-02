using System.Windows;
using Muninn.NativeUi;
using Muninn.Recording;
using Button = System.Windows.Controls.Button;
using ComboBox = System.Windows.Controls.ComboBox;
using ComboBoxItem = System.Windows.Controls.ComboBoxItem;
using ProgressBar = System.Windows.Controls.ProgressBar;
using RadioButton = System.Windows.Controls.RadioButton;

namespace Muninn.Tests;

public sealed partial class NativeSettingsPresentationTests
{
    [Fact]
    public void App_preferences_round_trip_and_damaged_app_route_does_not_select_desktop()
    {
        Assert.False(AppSettings.Parse("{}").AppAudio.Enabled);
        var damaged = AppSettings.Parse("{\"AppAudio\":null}");
        Assert.True(damaged.AppAudio.Enabled);
        Assert.False(damaged.AppAudio.IsValid);
        var settings = new AppSettings { AppAudio = new(true, Music: new(177777, 1234, "Music"), MicrophoneId: "mic") };
        Assert.Equal(settings.AppAudio, AppSettings.Parse(settings.ToJson()).AppAudio);
        Assert.Equal("recording.audio", NativeSettingsView.FindSettingIds("selected apps")[0]);
    }

    [Theory]
    [InlineData(0, false)]
    [InlineData(1, true)]
    public Task Unsupported_app_audio_preserves_saved_rules_until_an_explicit_route_change(int alternative, bool mixer) => Sta(() =>
    {
        var selection = new AppAudioSelection(true, Game: new(177777, 1234, "Synthetic")) { Mixer = new(mixer) };
        var settings = new AppSettings { AppAudio = selection };
        int writes = 0, lists = 0;
        var panel = View().CreateAudioRoutingPanel(settings, null, (_, next) =>
        {
            writes++;
            next.Write(settings);
            return Task.FromResult(AudioRoutingApplyResult.SavedDeferred);
        }, listApps: () =>
        {
            lists++;
            return Task.FromResult<IReadOnlyList<AppAudioCandidate>>([]);
        }, appAudioSupported: false);
        ApplyTheme(panel, "Dark");
        Arrange(panel, 560);

        var mode = Find<ComboBox>(panel, "AudioRoutingMode");
        var tile = Find<RadioButton>(panel, "AudioRouteChoice:Apps");
        var reason = Find<System.Windows.Controls.TextBlock>(panel, "AudioApplicationCaptureStatus");
        Assert.Equal(2, mode.SelectedIndex);
        Assert.True(tile.IsChecked);
        Assert.False(tile.IsEnabled);
        Assert.False(Assert.IsType<ComboBoxItem>(mode.Items[2]).IsEnabled);
        Assert.Equal(Visibility.Visible, reason.Visibility);
        Assert.Equal(AudioRouting.AppAudioUnsupportedMessage, reason.Text);
        Assert.DoesNotContain(Walk(panel), e => System.Windows.Automation.AutomationProperties.GetAutomationId(e) is "MixerEnabled" or "AppAudioList");
        Assert.Equal(selection, settings.AppAudio);
        Assert.Equal(0, writes);

        var other = Find<RadioButton>(panel, alternative == 0 ? "AudioRouteChoice:Simple" : "AudioRouteChoice:Exact");
        Assert.True(other.IsEnabled);
        other.IsChecked = true;
        Assert.Equal(Visibility.Collapsed, reason.Visibility);
        Assert.Equal(alternative == 1, settings.UseAudioEndpoints);
        Assert.Equal(selection with { Enabled = false }, settings.AppAudio);

        // Disabled items can still be selected programmatically. Neither selector may re-arm Apps.
        tile.IsChecked = true;
        mode.SelectedIndex = 2;
        Assert.False(tile.IsChecked);
        Assert.True(other.IsChecked);
        Assert.Equal(alternative, mode.SelectedIndex);
        Assert.Equal(1, writes);
        Assert.Equal(0, lists);
    });

    [Fact]
    public Task Choosing_app_audio_records_every_app_until_one_is_switched_off() => Sta(() =>
    {
        var view = View();
        var settings = new AppSettings();
        var panel = view.CreateAudioRoutingPanel(settings,
            () => Task.FromResult<IReadOnlyList<AudioEndpoint>>([]),
            (_, after) => { after.Write(settings); return Task.FromResult(AudioRoutingApplyResult.SavedDeferred); },
            listApps: () => Task.FromResult<IReadOnlyList<AppAudioCandidate>>([]), appAudioSupported: true);
        Find<RadioButton>(panel, "AudioRouteChoice:Apps").IsChecked = true;
        Assert.True(settings.AppAudio.Enabled);
        Assert.True(settings.AppAudio.Mixer is { Enabled: true });
        Assert.DoesNotContain(Walk(panel), e => System.Windows.Automation.AutomationProperties.GetAutomationId(e) == "AppAudioSearch");
    });

    [Theory]
    [InlineData(560, "Light")]
    [InlineData(1280, "Dark")]
    public Task App_sources_are_explicit_stamped_and_no_default_microphone_is_added(int width, string theme) => Sta(() =>
    {
        var view = View(theme);
        // "Record every app" switched off by hand: the pick-your-own-apps route.
        var settings = new AppSettings { UseAudioEndpoints = true,
            EndpointTracks = [new(EndpointFlow.Playback, "sonar", "Sonar")], AppAudio = new() { Mixer = new() } };
        var initial = AudioRoutingPreferences.Read(settings).Copy();
        var game = new AppAudioProcess(177777, 1234, "Game");
        var chat = new AppAudioProcess(177778, 1235, "Chat");
        var music = new AppAudioProcess(177779, 1236, "Music");
        int calls = 0, lists = 0;
        var panel = view.CreateAudioRoutingPanel(settings,
            () => Task.FromResult<IReadOnlyList<AudioEndpoint>>([new(EndpointFlow.Microphone, "mic", "Studio", true)]),
            (before, after) =>
            {
                Assert.True(before.Equivalent(AudioRoutingPreferences.Read(settings)));
                calls++;
                after.Write(settings);
                return Task.FromResult(AudioRoutingApplyResult.SavedDeferred);
            }, listApps: () =>
            {
                lists++;
                return Task.FromResult<IReadOnlyList<AppAudioCandidate>>([new(game, true), new(chat, true), new(music, false), new(new(177780, 2345, "Chat"), false)]);
            }, appAudioSupported: true);
        ApplyTheme(panel, theme);
        Assert.True(Find<RadioButton>(panel, "AudioRouteChoice:Apps").IsEnabled);
        Assert.True(Assert.IsType<ComboBoxItem>(Find<ComboBox>(panel, "AudioRoutingMode").Items[2]).IsEnabled);
        Find<RadioButton>(panel, "AudioRouteChoice:Apps").IsChecked = true;
        Arrange(panel, width);
        Assert.Equal(0, lists);
        Assert.Equal(0, calls);
        Assert.True(initial.Equivalent(AudioRoutingPreferences.Read(settings)));
        Assert.DoesNotContain(Walk(panel), e => System.Windows.Automation.AutomationProperties.GetAutomationId(e) == "AudioApplyRouting");
        Click(panel, "AudioRefreshDevices");
        Click(panel, "AppAudioList");
        Assert.Equal(1, lists);
        Assert.Equal("+ Add Chat", Find<Button>(panel, "AppAudioAdd177778").Content);
        var search = Find<System.Windows.Controls.TextBox>(panel, "AppAudioSearch");
        Assert.DoesNotContain(Walk(panel), e => System.Windows.Automation.AutomationProperties.GetAutomationId(e) == "AppAudioAdd177780");
        search.Text = "gam";
        Assert.DoesNotContain(Walk(panel), e => System.Windows.Automation.AutomationProperties.GetAutomationId(e) == "AppAudioAdd177778");
        Click(panel, "AppAudioAdd177777");
        Assert.Equal(1, calls);
        Assert.Equal(game, settings.AppAudio.Game);
        Click(panel, "AppAudioGameRemove");
        Assert.Equal(2, calls);
        Assert.True(settings.AppAudio.AllowEmpty);
        Assert.Null(settings.AppAudio.Game);
        Assert.DoesNotContain(Walk(panel), e => System.Windows.Automation.AutomationProperties.GetAutomationId(e) == "AudioApplyRouting");
        Click(panel, "AppAudioAdd177777");
        Click(panel, "AppAudioAdd177778");
        Find<System.Windows.Controls.Primitives.ToggleButton>(panel, "AppAudioBackground").IsChecked = true;
        Assert.Contains("177780", Find<Button>(panel, "AppAudioAdd177780").Content.ToString());
        Click(panel, "AppAudioAdd177779");
        Assert.DoesNotContain(Walk(panel), e => System.Windows.Automation.AutomationProperties.GetAutomationId(e) == "AppAudioSearch");
        Assert.Equal(0, Find<ComboBox>(panel, "AppAudioMicrophone").SelectedIndex);
        Find<ComboBox>(panel, "AppAudioMicrophone").SelectedIndex = 1;
        Assert.Equal(6, calls);
        Assert.Equal(new AppAudioSelection(true, game, chat, music, "mic") { Mixer = new() }, settings.AppAudio);
        Assert.Equal(initial.Tracks, settings.EndpointTracks);
        Assert.True(settings.UseAudioEndpoints);
        Find<ComboBox>(panel, "AudioRoutingMode").SelectedIndex = 1;
        Assert.Equal(7, calls);
        Assert.False(settings.AppAudio.Enabled);
        Assert.Equal(game, settings.AppAudio.Game);
        Assert.Equal(initial.Tracks, settings.EndpointTracks);
    });

    [Fact]
    public Task App_picker_rejects_reused_pid_and_stale_meters() => Sta(() =>
    {
        var view = View();
        var game = new AppAudioProcess(177777, 1234, "Synthetic");
        var selection = new AppAudioSelection(true, Game: game);
        var settings = new AppSettings { AppAudio = selection };
        var panel = view.CreateAudioRoutingPanel(settings, null,
            (_, _) => throw new InvalidOperationException("Must not apply"),
            listApps: () => Task.FromResult<IReadOnlyList<AppAudioCandidate>>([new(game with { Started = 5678 }, true)]),
            appAudioSupported: true);
        var meter = Find<ProgressBar>(panel, "AppAudioGameMeter");
        var track = new EndpointTrack(EndpointFlow.Playback, "muninn:app:game", "Game");
        var status = new EndpointStatus(0, EndpointFlow.Playback, EndpointStage.Streaming, 0, 48000, 2, 48000, 42, 5, .5f) { RecentPeak = .5f };
        var graph = new AudioGraphReading(3, [new(track, status)]) { AppAudio = selection };
        view.RefreshAudioWarnings(graph);
        Assert.Equal(Visibility.Visible, meter.Visibility);
        Assert.True(meter.Value > 0);
        view.RefreshAudioWarnings(graph with { Generation = 2 });
        Assert.Equal(0, meter.Value);
        view.RefreshAudioWarnings(graph with { Lanes = [new(track, status with { TrackIndex = 1 })] });
        Assert.Equal(0, meter.Value);
        view.RefreshAudioWarnings(graph with { AppAudio = selection with { Game = game with { Started = 5678 } } });
        Assert.Equal(Visibility.Collapsed, meter.Visibility);
        view.RefreshAudioWarnings(graph with { Lanes = [
            new(track with { DeviceId = "inactive", Enabled = false }, null),
            new(track, status with { TrackIndex = 1 })] });
        Assert.Equal(Visibility.Visible, meter.Visibility);
        Click(panel, "AppAudioList");
        Assert.Contains("unavailable", Find<System.Windows.Controls.TextBlock>(panel, "AppAudioGame").Text);
        Assert.DoesNotContain(Walk(panel), e => System.Windows.Automation.AutomationProperties.GetAutomationId(e) == "AudioApplyRouting");
        Assert.Equal(selection, settings.AppAudio);
    });

    [Fact]
    public Task App_preview_never_enumerates_processes() => Sta(() =>
    {
        var panel = View().CreateAudioRoutingPanel(new() { AppAudio = new() { Mixer = new() } }, null, (_, _) => throw new InvalidOperationException(),
            preview: true, listApps: () => throw new InvalidOperationException(), appAudioSupported: true);
        Find<ComboBox>(panel, "AudioRoutingMode").SelectedIndex = 2;
        Assert.False(Find<Button>(panel, "AppAudioList").IsEnabled);
        Assert.DoesNotContain(Walk(panel), e => System.Windows.Automation.AutomationProperties.GetAutomationId(e) == "AudioApplyRouting");
    });
}
