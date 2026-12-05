using System.Windows;
using System.Windows.Controls;
using QuickClip.Shell;
using System.Windows.Automation;
using System.Windows.Controls.Primitives;
using QuickClip.NativeUi;
using QuickClip.Recording;

namespace QuickClip.Tests;

public sealed class NativeSettingsServiceBindingsTests
{
    private static RecorderDiagnosticsSnapshot Snapshot(bool master, bool running, RecordingMode mode, long? ready = null) =>
        new(false, false, false, master, new RecorderState(running, null, "", [], []) { Mode = mode, ReadyEpoch = ready },
            null, null, null, null, null);

    [Fact]
    public void Status_and_retry_use_the_observed_graph_and_ready_epoch()
    {
        var armed = Snapshot(true, false, RecordingMode.Armed);
        var filling = Snapshot(true, true, RecordingMode.GameTriggered);
        Assert.Equal("Unsupported or unavailable", NativeSettingsView.RecordingDiagnosticsStatus(null));
        Assert.Equal("Busy", NativeSettingsView.RecordingDiagnosticsStatus(armed with { Busy = true, State = null }));
        Assert.Equal("Off", NativeSettingsView.RecordingDiagnosticsStatus(Snapshot(false, false, RecordingMode.Off)));
        Assert.Equal("Armed", NativeSettingsView.RecordingDiagnosticsStatus(armed));
        Assert.Equal("Recovering", NativeSettingsView.RecordingDiagnosticsStatus(armed with
            { State = armed.State! with { Mode = RecordingMode.Recovering } }));
        Assert.Equal("Unavailable", NativeSettingsView.RecordingDiagnosticsStatus(armed with
            { State = armed.State! with { Mode = RecordingMode.Unavailable } }));
        Assert.Equal("Filling", NativeSettingsView.RecordingDiagnosticsStatus(filling));
        Assert.Equal("Ready", NativeSettingsView.RecordingDiagnosticsStatus(filling with
            { State = filling.State! with { ReadyEpoch = 7 } }));
        Assert.True(NativeSettingsView.CanRetryRecording(armed));
        Assert.False(NativeSettingsView.CanRetryRecording(armed with { Busy = true }));
        Assert.False(NativeSettingsView.CanRetryRecording(armed with { State = null }));
        Assert.False(NativeSettingsView.CanRetryRecording(armed with { MasterEnabled = false }));
        Assert.False(NativeSettingsView.CanRetryRecording(filling));
    }

    [Fact]
    public void Recording_statistics_distinguish_measured_from_active_target_and_cumulative_loss()
    {
        var sample = Snapshot(true, true, RecordingMode.GameTriggered) with
        {
            Stats = new CaptureEngine.Stats { Running = 1, Width = 1920, Height = 1080, Fps = 30,
                DroppedFrames = 5000, BufferSeconds = 60 },
            ActiveVideo = RecordingVideoOptions.Resolve(new AppSettings { RecordFps = 60 })
        };
        string text = NativeSettingsView.RecordingDiagnosticsStats(sample);
        Assert.Contains("measured fps / 60 target fps", text);
        Assert.Contains("dropped (total for this capture)", text);
        Assert.Contains("target fps unavailable", NativeSettingsView.RecordingDiagnosticsStats(sample with { ActiveVideo = null }));
        Assert.Equal("Not reported", NativeSettingsView.RecordingDiagnosticsStats(sample with { Busy = true }));
        Assert.Equal("Not reported", NativeSettingsView.RecordingDiagnosticsStats(null));
    }

    [Theory]
    [InlineData(false, true, 0)]
    [InlineData(true, false, 0)]
    [InlineData(true, true, 1)]
    public async Task Timing_waits_for_consent_and_passes_the_saved_snapshot_through_to_the_service(
        bool confirm, bool stillAdmitted, int expectedCalls)
    {
        int calls = 0;
        bool admitted = true;
        var confirmation = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var rejected = RecordingPreferenceResult.Rejected("Previous timing preference restored.");
        var operation = NativeSettingsView.ApplyTimingSamplingAsync(false, true, () => confirmation.Task, () => admitted,
            (expected, requested) =>
            {
                calls++;
                Assert.False(expected);
                Assert.True(requested);
                return Task.FromResult(rejected);
            });
        Assert.Equal(0, calls);
        admitted = stillAdmitted;
        confirmation.SetResult(confirm);
        Assert.Same(expectedCalls == 1 ? rejected : null, await operation);
        Assert.Equal(expectedCalls, calls);
    }
}

public sealed partial class NativeSettingsPresentationTests
{
    [Fact]
    public Task Save_failure_label_preserves_the_original_event_binding() => WithSettings(settings =>
    {
        var previous = settings.ClipEvents;
        try
        {
            settings.ClipEvents = (previous ?? new()) with { Failed = true };
            var toggle = Find<ToggleButton>(View(), "Notifyoncapturefailure");
            Assert.Equal("Notify when saving fails", AutomationProperties.GetName(toggle));
            toggle.IsChecked = false;
            Assert.False(settings.ClipEvents.Failed);
        }
        finally { settings.ClipEvents = previous; }
    });

    [Fact]
    public Task Startup_and_diagnostics_real_controls_apply_and_read_back_without_live_host()=>WithSettings(settings=>
    {
        var startup=new RecordingStartupPreferences(null,false,false);
        var registration=new WindowsStartupStatus(true,false,null);
        var diagnostic=new RecorderDiagnosticsSnapshot(false,false,false,true,
            new RecorderState(false,null,"",[],[]){Mode=RecordingMode.Armed},null,null,null,null,null);
        bool admitted=true,consent=false,logging=false,rejectTiming=true;
        int registryReads=0,registryWrites=0,preferenceWrites=0,diagnosticReads=0,retries=0,timingWrites=0,logWrites=0;
        var access=new NativeSettingsServiceAccess(
            ()=>admitted,()=>true,()=>startup,
            ()=>{registryReads++;return registration;},
            (expected,requested)=>{
                preferenceWrites++;if(expected!=startup)return Task.FromResult(RecordingPreferenceResult.Rejected("Changed elsewhere."));
                startup=requested;return Task.FromResult(RecordingPreferenceResult.Success);
            },
            (expected,requested)=>{
                registryWrites++;Assert.Equal(registration.Registered,expected);
                registration=registration with{Registered=requested};return Task.FromResult(RecordingPreferenceResult.Success);
            },
            ()=>{diagnosticReads++;return Task.FromResult(diagnostic);},
            ()=>{retries++;return Task.FromResult(new RecordingPreferenceResult(true,"Armed; waiting for authorized source."));},
            (expected,requested)=>{
                timingWrites++;Assert.Equal(diagnostic.SamplingRequested,expected);
                if(rejectTiming)return Task.FromResult(RecordingPreferenceResult.Rejected("Previous timing preference restored."));
                diagnostic=diagnostic with{SamplingRequested=requested};return Task.FromResult(RecordingPreferenceResult.Success);
            },
            ()=>logging,(expected,requested)=>{
                logWrites++;Assert.Equal(logging,expected);logging=requested;return RecordingPreferenceResult.Success;
            },()=>null,(_,_,_,_,_)=>Task.FromResult(consent));
        var model=new NativeSettingsModel("Dark",false,1,"Watch",settings.RecordFps,
            RecordingPresets.FrameRates.ToArray(),"Separate",["Separate"]);
        var view=new NativeSettingsView(model,_=>{},_=>{},_=>{},_=>{},_=>{},_=>{},serviceAccess:access);
        ApplyTheme(view,"Dark");
        Assert.Equal(0,registryReads);
        Assert.Equal(0,diagnosticReads);
        var register=Find<ToggleButton>(view,"StartwithWindows");
        Assert.False(register.IsEnabled);
        Click(view,"RefreshWindowsStartup");
        Assert.Equal(1,registryReads);
        Assert.True(register.IsEnabled);
        void Toggle(string id,bool value)
        {
            var control=Find<ToggleButton>(view,id);
            control.IsChecked=value;
            control.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        }
        Toggle("StartwithWindows",true);
        Assert.Equal(0,registryWrites);
        Assert.False(register.IsChecked);
        consent=true;
        Toggle("StartwithWindows",true);
        Assert.Equal(1,registryWrites);
        Assert.True(register.IsChecked);
        Toggle("Startintray",true);
        Assert.True(startup.StartInTray);
        Find<System.Windows.Controls.ComboBox>(view,"ReplayAtWindowsStartup").SelectedIndex=2;
        Assert.False(startup.ReplayAtWindowsStartup);
        Assert.Equal(2,preferenceWrites);
        startup=startup with{CloseToTray=true}; // external update; stale expected must be rejected
        Toggle("Startintray",false);
        Assert.True(Find<ToggleButton>(view,"Startintray").IsChecked);
        Assert.True(startup.CloseToTray);
        Assert.Equal(3,preferenceWrites);

        Click(view,"RefreshRecordingDiagnostics");
        Assert.Equal(1,diagnosticReads);
        Assert.Equal("Armed",Find<TextBlock>(view,"DiagnosticsStatus:Capture").Text);
        Click(view,"RetryRecordingDiagnostics");
        Assert.Equal(1,retries);
        Assert.Contains("waiting",Find<TextBlock>(view,"RecordingDiagnosticsResult").Text);
        Toggle("RecordingTimingSampling",true);
        Assert.Equal(1,timingWrites);
        Assert.False(Find<ToggleButton>(view,"RecordingTimingSampling").IsChecked);
        Assert.Contains("restored",Find<TextBlock>(view,"RecordingDiagnosticsResult").Text);
        rejectTiming=false;
        Toggle("RecordingTimingSampling",true);
        Assert.True(Find<ToggleButton>(view,"RecordingTimingSampling").IsChecked);
        Assert.Contains("Saved on",Find<TextBlock>(view,"RecordingTimingStatus").Text);
        Toggle("RecordingDiagnosticLog",true);
        Assert.Equal(1,logWrites);
        Assert.True(logging);
        diagnostic=diagnostic with{State=diagnostic.State! with{Running=true,ReadyEpoch=7}};
        Click(view,"RefreshRecordingDiagnostics");
        Assert.Equal("Ready",Find<TextBlock>(view,"DiagnosticsStatus:Capture").Text);
        Assert.False(Find<System.Windows.Controls.Button>(view,"RetryRecordingDiagnostics").IsEnabled);
        admitted=false;
        int before=diagnosticReads;
        Click(view,"RefreshRecordingDiagnostics");
        Assert.Equal(before,diagnosticReads);
        Assert.Equal(1,retries);
        Assert.Equal(2,timingWrites);
    });
}
