using Muninn.Recording;
using System.Windows.Controls.Primitives;
using System.Windows.Automation;
using System.Windows;
using TextBlock = System.Windows.Controls.TextBlock;
using Slider = System.Windows.Controls.Slider;

namespace Muninn.Tests;

public sealed partial class NativeSettingsPresentationTests
{
    [Fact]
    public Task Mixer_edits_in_flight_save_the_latest_levels_without_rebuilding_and_pending_clears() => Sta(() =>
    {
        var view = View();
        var settings = new AppSettings { AppAudio = new(true) };
        var gate = new TaskCompletionSource<AudioRoutingApplyResult>();
        var writes = new List<AudioRoutingPreferences>();
        bool pending = false, muted = false;
        var panel = view.CreateAudioRoutingPanel(settings, () => Task.FromResult<IReadOnlyList<AudioEndpoint>>([]), (before, after) =>
        {
            Assert.True(before.Equivalent(AudioRoutingPreferences.Read(settings)));
            writes.Add(after);
            if (writes.Count == 1) return gate.Task;
            after.Write(settings);
            return Task.FromResult(AudioRoutingApplyResult.SavedPendingLayout);
        }, pendingLayout: () => pending, inputsMuted: () => muted, appAudioSupported: true);
        var warning = Find<TextBlock>(panel, "AudioPendingLayout");
        Assert.Equal(Visibility.Collapsed, warning.Visibility);
        var mixer = Find<ToggleButton>(panel, "MixerEnabled");
        mixer.IsChecked = true;
        var level = Find<Slider>(panel, "MixerGroupLevel:Game");
        Click(panel, "AudioRefreshDevices");
        Assert.Same(mixer, Find<ToggleButton>(panel, "MixerEnabled"));
        level.Value = 65;
        level.Value = 50;
        Assert.Single(writes).Write(settings);
        pending = true;
        gate.SetResult(AudioRoutingApplyResult.SavedPendingLayout);
        Assert.Equal(2, writes.Count);
        Assert.Equal(50, settings.AppAudio.Mixer!.Game);
        Assert.Same(level, Find<Slider>(panel, "MixerGroupLevel:Game"));
        Assert.Equal(Visibility.Visible, warning.Visibility);
        muted = true;
        view.RefreshAudioWarnings(null);
        Assert.Contains("without audio", warning.Text);
        Assert.Contains("restart automatically", warning.Text);
        pending = false;
        view.RefreshAudioWarnings(null);
        Assert.Equal(Visibility.Collapsed, warning.Visibility);
        mixer.IsChecked = false;
        Assert.True(settings.AppAudio.AllowEmpty);
        Assert.True(settings.AppAudio.IsValid);
        Assert.False(settings.AppAudio.Mixer!.Enabled);
        Assert.Null(settings.AppAudio.MicrophoneId);
    });

    [Fact]
    public Task Mixer_saves_automatically_and_retains_selected_apps_when_switched_off() => Sta(() =>
    {
        var view=View();
        var selected=new AppAudioProcess(100001,1234,"Discord");
        var settings=new AppSettings { AppAudio=new(true,Game:selected) };
        int saves=0;
        var panel=view.CreateAudioRoutingPanel(settings,null,(before,after)=>
        {
            Assert.True(before.Equivalent(AudioRoutingPreferences.Read(settings)));
            after.Write(settings);
            saves++;
            return Task.FromResult(AudioRoutingApplyResult.SavedDeferred);
        }, listApps:()=>Task.FromResult<IReadOnlyList<AppAudioCandidate>>([new(selected,true)]), appAudioSupported:true);
        ApplyTheme(panel,"Dark");
        Arrange(panel,560);
        Find<ToggleButton>(panel,"MixerEnabled").IsChecked=true;
        Arrange(panel,560);
        Assert.DoesNotContain(Walk(panel), element => AutomationProperties.GetAutomationId(element) == "AudioApplyRouting");
        Assert.Equal(1,saves);
        Assert.True(settings.AppAudio.Mixer!.Enabled);
        Assert.Null(settings.AppAudio.MicrophoneId);
        Assert.Equal(selected,settings.AppAudio.Game);
        Assert.Empty(CaptureEngine.AppSources(settings.AppAudio));
        Find<ToggleButton>(panel,"MixerEnabled").IsChecked=false;
        Assert.Equal(2,saves);
        Assert.False(settings.AppAudio.Mixer!.Enabled);
        Assert.Equal(selected.Pid,(int)Assert.Single(CaptureEngine.AppSources(settings.AppAudio)).Pid);
    });
}
