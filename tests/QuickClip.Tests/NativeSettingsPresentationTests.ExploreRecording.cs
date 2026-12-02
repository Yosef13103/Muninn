using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Threading;
using QuickClip.NativeUi;
using QuickClip.Recording;
using Button = System.Windows.Controls.Button;
using ComboBox = System.Windows.Controls.ComboBox;
using RadioButton = System.Windows.Controls.RadioButton;
using TextBox = System.Windows.Controls.TextBox;

namespace QuickClip.Tests;

public sealed partial class NativeSettingsPresentationTests
{
    [Fact]
    public Task Explore_apply_search_and_second_edit_keep_recording_navigation_responsive() => WithSettings(settings =>
    {
        var before = AudioRoutingPreferences.Read(settings).Copy();
        try
        {
            new AudioRoutingPreferences(false, false, false, [""], []).Write(settings);
            var view = View();
            // The old search metadata omitted the exact visible Apply heading.
            Find<TextBox>(view, "SettingsSearch").Text = "Apply routing";
            Arrange(view, 1212);
            var panel = Find<StackPanel>(view, "AudioSourcesPanel");
            Assert.True(VisibleLayout(panel));
            Assert.False(Find<Button>(panel, "AudioRefreshDevices").IsEnabled);
            var apply = Find<Button>(panel, "AudioApplyRouting");
            Assert.False(apply.IsEnabled);
            Assert.Equal("Apply for this session", apply.Content);
            Find<RadioButton>(panel, "AudioRouteChoice:Exact").IsChecked = true;
            Assert.True(apply.IsEnabled);
            Click(panel, "AudioApplyRouting");
            Assert.True(settings.UseAudioEndpoints);
            Assert.Contains("Session routing applied", Find<TextBlock>(panel, "AudioRoutingStatus").Text);
            Assert.True(panel.IsEnabled);
            Assert.True(Find<RadioButton>(panel, "AudioRouteChoice:Simple").IsEnabled);
            Assert.False(apply.IsEnabled); // no unapplied edits
            Find<RadioButton>(panel, "AudioRouteChoice:Simple").IsChecked = true;
            Assert.True(apply.IsEnabled);
            Click(panel, "AudioApplyRouting");
            Assert.False(settings.UseAudioEndpoints);
            Assert.Contains("Session routing applied", Find<TextBlock>(panel, "AudioRoutingStatus").Text);
            Find<RadioButton>(view, "SettingsCategory:audio").IsChecked = true;
            Find<RadioButton>(view, "SettingsCategory:recording").IsChecked = true;
            foreach (int width in new[] { 1212, 640 })
            {
                Arrange(view, width);
                var discord = Find<Button>(view, "OpenDiscordRecordingSettings");
                Assert.True(discord.IsEnabled);
                Assert.True(VisibleLayout(discord));
                Assert.True(discord.ActualWidth > 0 && discord.ActualHeight > 0);
                // This is an offscreen control check, not an actual modal or physical pointer click.
            }
            Find<RadioButton>(view, "SettingsCategory:audio").IsChecked = true;
            Assert.True(Find<RadioButton>(panel, "AudioRouteChoice:Exact").IsEnabled);
            Find<RadioButton>(panel, "AudioRouteChoice:Exact").IsChecked = true;
            Assert.True(apply.IsEnabled);
        }
        finally { before.Write(settings); }
    });

    [Fact]
    public Task Pending_routing_does_not_disable_parent_or_duplicate_and_recovers_after_fault() => WithSettings(_ =>
    {
        var settings = new AppSettings { UseAudioEndpoints = false, RecordMic = false };
        var view = View();
        var dispatcher = Dispatcher.CurrentDispatcher;
        var priorContext = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(dispatcher));
        try
        {
            int calls = 0;
            var pending = new TaskCompletionSource<AudioRoutingApplyResult>(TaskCreationOptions.RunContinuationsAsynchronously);
            var panel = view.CreateAudioRoutingPanel(settings, null, (baseline, candidate, confirmedGeneration) =>
            {
                calls++;
                return pending.Task;
            });
            var mode = Find<ComboBox>(panel, "AudioRoutingMode");
            var apply = Find<Button>(panel, "AudioApplyRouting");
            mode.SelectedIndex = 1;
            Click(panel, "AudioApplyRouting");
            Assert.True(panel.IsEnabled);
            Assert.False(mode.IsEnabled);
            Assert.False(apply.IsEnabled);
            Assert.True(Find<Button>(view, "OpenDiscordRecordingSettings").IsEnabled);
            Click(panel, "AudioApplyRouting");
            Assert.Equal(1, calls);
            Assert.False(settings.UseAudioEndpoints);
            // Dispatcher remains usable while the service owns its transaction.
            var ping = new DispatcherFrame();
            bool dispatched = false;
            dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() => { dispatched = true; ping.Continue = false; }));
            Dispatcher.PushFrame(ping);
            Assert.True(dispatched);
            pending.SetException(new IOException("controlled service fault"));
            var frame = new DispatcherFrame();
            var timer = new DispatcherTimer(DispatcherPriority.Background, dispatcher) { Interval = TimeSpan.FromMilliseconds(10) };
            var clock = System.Diagnostics.Stopwatch.StartNew();
            timer.Tick += (_, _) => { if (mode.IsEnabled || clock.Elapsed > TimeSpan.FromSeconds(3)) frame.Continue = false; };
            timer.Start();
            try { Dispatcher.PushFrame(frame); }
            finally { timer.Stop(); }
            Assert.True(mode.IsEnabled);
            Assert.False(apply.IsEnabled);
            Assert.Contains("could not be confirmed", Find<TextBlock>(panel, "AudioRoutingStatus").Text);
            Assert.False(settings.UseAudioEndpoints);
            mode.SelectedIndex = 1;
            Assert.True(apply.IsEnabled);
        }
        finally { SynchronizationContext.SetSynchronizationContext(priorContext); }
    });

    [Fact]
    public Task Explore_service_rejects_stale_invalid_and_unprotected_requests() => WithSettings(_ =>
    {
        var settings = new AppSettings { UseAudioEndpoints = false };
        var before = AudioRoutingPreferences.Read(settings).Copy();
        var candidate = before.Copy() with { Exact = true };
        var invalid = candidate.Copy();
        invalid.Mics.Add("bad\0id");
        Assert.Equal(AudioRoutingApplyResult.Rejected, NativeSettingsView.ApplyExploreRouting(settings, before, invalid));
        Assert.True(before.Equivalent(AudioRoutingPreferences.Read(settings)));
        settings.RecordMic = !settings.RecordMic;
        Assert.Equal(AudioRoutingApplyResult.StaleDraft, NativeSettingsView.ApplyExploreRouting(settings, before, candidate));
        var current = AudioRoutingPreferences.Read(settings).Copy();
        AppSettings.SaveDisabled = false;
        try { Assert.Equal(AudioRoutingApplyResult.Rejected, NativeSettingsView.ApplyExploreRouting(settings, current, candidate)); }
        finally { AppSettings.SaveDisabled = true; }
        Assert.True(current.Equivalent(AudioRoutingPreferences.Read(settings)));
    });
}
