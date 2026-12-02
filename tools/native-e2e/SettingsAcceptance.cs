using System.IO;
using System.Text.Json;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.Definitions;

namespace MuninnE2E;

/// <summary>Actual preview binding actions. Recreate the Settings workspace
/// before reading back each change, then restore initial values. No claim of
/// disk persistence, hardware effects or physical pointer acceptance.</summary>
internal static class SettingsAcceptance
{
    private static readonly (string Category,string[] Controls)[] Switches=[
        ("capture",["Capturecursor"]),

        ("camera",["Mirrorcamera","Cropcameratoframe"]),
        ("notifications",["Clipnotifications","Playasound","Windowsnotification","Showanoticeingame","Notifyoncapturefailure","Notifywhensaveisinactive"]),
        ("sharing",["Motionblurwhensharing"]),
        ("general",["Startintray"]),
        ("appearance",["Denselayout"])
    ];
    private static readonly (string Category,string[] Controls)[] Choices=[
        ("recording",["Overlapmode:Separate","Overlapmode:ExtendPrevious","Overlapmode:CombineAfterRecording"]),
        ("quality",["Framerate:30","Framerate:60","Framerate:90","Framerate:120","Framerate:144","Framerate:165","Framerate:240"]),
        ("general",["Openmode:Watch","Openmode:Quick Edit","Openmode:Advanced"]),
        ("general",["Whenyouclosethewindow:True","Whenyouclosethewindow:False"]),
        ("appearance",["Interfacescale:1","Interfacescale:1.15","Interfacescale:1.3"])
    ];
    private static void Open(NativePage p,string category)
    {
        p.Nav("NavSettings");p.Get("SettingsSearch");
        if(p.Find("SettingsCategory:"+category)==null&&p.Find("SettingsCategories")!=null)p.Click("SettingsCategories");
        p.SelectEvenIfScrolled("SettingsCategory:"+category);
    }
    private static void Leave(NativePage p){p.Nav("NavClips");p.Get("ImportClip");}
    private static void Reopen(NativePage p,string category){Leave(p);Open(p,category);}
    private static ToggleState State(NativePage p,string id)
    {
        var e=p.Get(id);
        Check.That(e.Patterns.Toggle.IsSupported,id+" missing toggle role");
        return e.Patterns.Toggle.Pattern.ToggleState.Value;
    }
    private static bool Selected(NativePage p,string id)
    {
        var e=p.Get(id);Check.That(e.Patterns.SelectionItem.IsSupported,id+" missing selection role");
        return e.Patterns.SelectionItem.Pattern.IsSelected.Value;
    }
    // Read-only lookup: the About panel can be below the current scroll position.
    // Never invoke, toggle, focus or scroll a protected update control.
    private static AutomationElement ReadUpdateControl(NativePage p,string id)
    {
        return Check.Until(()=>{
            var root=p.Root;
            var matches=root.FindAllDescendants(c=>c.ByAutomationId(id));
            Check.That(matches.Length<=1,"Ambiguous update control "+id);
            if(matches.Length==0)return null;
            var e=matches[0];
            Check.That(e.Properties.ProcessId.Value==root.Properties.ProcessId.Value,"Update control PID mismatch");
            return e;
        },id);
    }
    private static void AssertProtectedUpdates(AcceptanceContext context,string phase)
    {
        var p=context.Page;
        Core10.VerifyProfile(context.Fixture.Profile);
        var settings=Path.Combine(context.Fixture.Profile,"settings","settings.json");
        Check.That(Core10.Sha(settings)==context.Fixture.SettingsHash,"Preview settings changed before update gate check");
        using var disk=JsonDocument.Parse(File.ReadAllText(settings));
        bool expected=disk.RootElement.GetProperty("CheckForUpdates").GetBoolean();
        Check.That(!expected,"Prepared preview must have automatic updates off");
        Open(p,"general");
        var automatic=ReadUpdateControl(p,"Checkforupdatesautomatically");
        var manual=ReadUpdateControl(p,"CheckForUpdatesNow");
        Check.That(!automatic.Properties.IsEnabled.Value&&!manual.Properties.IsEnabled.Value,
            "Protected preview must disable both update actions");
        Check.That(automatic.Patterns.Toggle.IsSupported,"Automatic update preference missing TogglePattern");
        var state=automatic.Patterns.Toggle.Pattern.ToggleState.Value;
        Check.That(state==ToggleState.Off,"Protected update preference differs from prepared settings");
        const string reason="Protected preview: no update service access.";
        var observed=ReadUpdateControl(p,"UpdateAvailabilityStatus").Properties.Name.Value;
        Check.That(observed==reason,"Protected preview must report no update service access");
        Leave(p);
        Check.That(Core10.Sha(settings)==context.Fixture.SettingsHash,"Preview settings changed during update gate check");
        Check.Log("update_preview_gate",new{phase,automaticDisabled=true,manualDisabled=true,
            preference=expected,observedPreference=state==ToggleState.On,reason=observed,settingsHash=context.Fixture.SettingsHash,
            scope="UIA read-only; no update action requested; not service-call telemetry"});
    }
    internal static void Run(AcceptanceContext context)
    {
        var p=context.Page;
        AssertProtectedUpdates(context,"before");
        Open(p,"audio");
        var refresh=p.Get("AudioRefreshDevices",false);
        Check.That(!refresh.Properties.IsEnabled.ValueOrDefault &&
            (refresh.Properties.HelpText.ValueOrDefault??"").Contains("not admitted"),
            "Protected audio preview must refuse real device enumeration");
        const string simple="AudioRouteChoice:Simple", exact="AudioRouteChoice:Exact";
        string initial=Selected(p,simple)?simple:exact, other=initial==simple?exact:simple;
        Check.That(Selected(p,initial),"Initial audio route selected");
        p.SelectEvenIfScrolled(other);
        Check.Wait(()=>Selected(p,other),"Audio routing draft selected");
        p.Click("AudioDiscardRouting");
        Check.Wait(()=>Selected(p,initial),"Discard restores saved route");
        p.SelectEvenIfScrolled(other);
        p.Click("AudioApplyRouting");
        Check.Wait(()=>p.Name("AudioRoutingStatus").Contains("Session routing applied"),"Audio draft applied without capture");
        Reopen(p,"audio");
        Check.That(Selected(p,other),"Applied audio route survived workspace recreation");
        if(other!=simple)
        {
            p.SelectEvenIfScrolled(simple);p.Click("AudioApplyRouting");
            Check.Wait(()=>p.Name("AudioRoutingStatus").Contains("Session routing applied"),"Simple route applied");
        }
        bool micWasOn=State(p,"RecordMicrophone")==ToggleState.On;
        if(!micWasOn)p.Toggle("RecordMicrophone");
        bool splitWasOn=State(p,"SeparateMicrophoneTracks")==ToggleState.On;
        p.Toggle("SeparateMicrophoneTracks");
        p.Click("AudioApplyRouting");
        Check.Wait(()=>p.Name("AudioRoutingStatus").Contains("Session routing applied"),"Microphone draft applied without device access");
        Reopen(p,"audio");
        Check.That(State(p,"RecordMicrophone")==ToggleState.On &&
            (State(p,"SeparateMicrophoneTracks")==ToggleState.On)!=splitWasOn,"Microphone draft persisted in session");
        p.Toggle("SeparateMicrophoneTracks");
        if(!micWasOn)p.Toggle("RecordMicrophone");
        if(initial!=simple)p.SelectEvenIfScrolled(initial);
        p.Click("AudioApplyRouting");
        Check.Wait(()=>p.Name("AudioRoutingStatus").Contains("Session routing applied"),"Initial audio settings restored");
        Reopen(p,"audio");Check.That(Selected(p,initial),"Original audio route restored");
        Check.Log("control_result",new{id="AudioRoutingMode",category="audio",action="draft, discard, apply, reopen and restore",scope="preview session; no endpoint enumeration or capture",restored=true});
        Leave(p);
        foreach(var (category,controls) in Switches)
        {
            Open(p,category);
            foreach(var id in controls)
            {
                var before=State(p,id);Check.That(before is ToggleState.On or ToggleState.Off,id+" indeterminate");
                var target=before==ToggleState.On?ToggleState.Off:ToggleState.On;
                p.Toggle(id);Check.Wait(()=>State(p,id)==target,id+" changed");
                Reopen(p,category);Check.That(State(p,id)==target,id+" session readback after workspace recreation");
                p.Toggle(id);Check.Wait(()=>State(p,id)==before,id+" restored");
                Check.Log("control_result",new{id,category,action="toggle",before=before.ToString(),after=target.ToString(),restored=true,scope="preview semantic binding; workspace recreation; not disk persistence"});
            }
            Leave(p);
        }
        foreach(var (category,controls) in Choices)
        {
            Open(p,category);string before=controls.Single(id=>Selected(p,id));
            foreach(var id in controls)
            {
                p.SelectEvenIfScrolled(id);Check.Wait(()=>Selected(p,id),id+" selected");
                Reopen(p,category);Check.That(Selected(p,id),id+" readback after workspace recreation");
                Check.Log("control_result",new{id,category,action="select",before,after=id,scope="preview semantic binding; workspace recreation; not disk persistence"});
            }
            p.SelectEvenIfScrolled(before);Check.Wait(()=>Selected(p,before),before+" restored");Leave(p);
        }
        AssertProtectedUpdates(context,"after");
    }
}
