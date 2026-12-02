using QuickClip.NativeUi;
using QuickClip.Recording;

namespace QuickClip.Tests;

public sealed class NativeRecorderIntegrationTests
{
    [Fact]
    public void Native_preferences_round_trip_without_overwriting_legacy_scale()
    {
        var settings=new AppSettings{NativeDenseLayout=true,NativeInterfaceScale=1.3,NativeOpenMode="Advanced",InterfaceScale=new(105,115)};
        var read=AppSettings.Parse(settings.ToJson());
        Assert.True(read.NativeDenseLayout);Assert.Equal(1.3,read.NativeInterfaceScale);Assert.Equal("Advanced",read.NativeOpenMode);
        Assert.Equal(new InterfaceScale(105,115),read.InterfaceScale);
        var legacy=AppSettings.Parse("{}");Assert.False(legacy.NativeDenseLayout);Assert.Equal(1,legacy.NativeInterfaceScale);Assert.Equal("Watch",legacy.NativeOpenMode);
    }

    [Fact]
    public async Task Capture_status_exposes_accessibility_peer_and_live_name()
    {
        var done=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread=new Thread(()=>{
            try
            {
                var status=new NativeCaptureStatus();status.UpdateDescription("Recording off - isolated preview");
                var peer=System.Windows.Automation.Peers.UIElementAutomationPeer.CreatePeerForElement(status);
                Assert.NotNull(peer);Assert.True(peer.IsControlElement());Assert.True(peer.IsContentElement());
                Assert.Equal("CaptureStatus",peer.GetAutomationId());Assert.Equal("Recording off - isolated preview",peer.GetName());
                status.UpdateDescription("Waiting for game");Assert.Equal("Waiting for game",peer.GetName());
                done.SetResult();
            }
            catch(Exception ex){done.SetException(ex);}
        }){IsBackground=true};
        thread.SetApartmentState(ApartmentState.STA);thread.Start();
        await done.Task.WaitAsync(TimeSpan.FromSeconds(20));
    }

    [Fact]
    public void Preview_cannot_advertise_save_even_with_ready_recorder()
    {
        var state=new RecorderState(true,null,"Fixture",[],[]){ReadyEpoch=1,Mode=RecordingMode.GameTriggered};
        Assert.Equal(NativeWindow.ReplayMark.Hollow,NativeWindow.PresentReplay(false,true,state,false).Mark);
        Assert.False(NativeWindow.PresentReplay(false,true,state,false).CanSave);
        Assert.False(NativeWindow.PresentReplay(true,false,state,false).CanSave);
        var ready=NativeWindow.PresentReplay(true,true,state,false);
        Assert.Equal(NativeWindow.ReplayMark.Ready,ready.Mark);Assert.True(ready.CanSave);Assert.Null(ready.Fill);
        Assert.Equal(NativeWindow.ReplayMark.Saving,NativeWindow.PresentReplay(true,true,state,true).Mark);
        var starting=state with{ReadyEpoch=null};
        var unknown=NativeWindow.PresentReplay(true,true,starting,false);
        Assert.Equal(NativeWindow.ReplayMark.Filling,unknown.Mark);Assert.Null(unknown.Fill);Assert.False(unknown.CanSave);
        var facts=new NativeWindow.ReplayFacts(NativeWindow.ReplaySource.Game,10,30);
        Assert.Equal(1d/3,NativeWindow.PresentReplay(true,true,starting,false,facts).Fill);
        Assert.Null(NativeWindow.PresentReplay(true,true,starting,false,facts with{AvailableSeconds=double.NaN}).Fill);
        Assert.Equal(NativeWindow.ReplayMark.Warning,NativeWindow.PresentReplay(true,true,state with{Mode=RecordingMode.Recovering,Error="retry"},false).Mark);
        Assert.False(NativeWindow.PresentReplay(true,true,state with{Mode=RecordingMode.Unavailable},false).CanSave);
        Assert.Equal(NativeWindow.ReplayMark.Completed,NativeWindow.PresentReplay(true,true,state,false,facts with{SaveSucceeded=true}).Mark);
        Assert.Equal(NativeWindow.ReplayMark.Warning,NativeWindow.PresentReplay(true,true,state,false,facts with{SaveSucceeded=false}).Mark);
        Assert.Equal(NativeWindow.ReplaySource.Game,NativeWindow.ReplaySourceFor(state));
        Assert.Equal(NativeWindow.ReplaySource.Desktop,NativeWindow.ReplaySourceFor(state with{Mode=RecordingMode.ManualDesktop}));
        Assert.Equal(NativeWindow.ReplaySource.Discord,NativeWindow.ReplaySourceFor(state with{Mode=RecordingMode.Companion}));
    }

    [Fact]
    public void Typed_setting_commit_validates_and_rolls_back()
    {
        int value=60,saves=0;
        bool Save(){saves++;return false;}
        Assert.False(NativeSettingCommit.TrySet(()=>value,v=>value=v,0,Save,v=>v>0));
        Assert.Equal(0,saves);
        Assert.False(NativeSettingCommit.TrySet(()=>value,v=>value=v,30,Save));
        Assert.Equal(60,value);Assert.Equal(1,saves);
        Assert.True(NativeSettingCommit.TrySet(()=>value,v=>value=v,30,()=>true));
        Assert.Equal(30,value);
        Assert.Throws<IOException>(()=>NativeSettingCommit.TrySet(()=>value,v=>value=v,120,()=>throw new IOException()));
        Assert.Equal(30,value);
    }
}
