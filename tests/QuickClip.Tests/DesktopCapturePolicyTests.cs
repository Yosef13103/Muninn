using QuickClip.Recording;

namespace QuickClip.Tests;

[Collection("Exclusive routing settings file")]
public sealed class DesktopCapturePolicyTests
{
    [Fact]
    public void Legacy_and_explicit_policy_roundtrip_without_changing_master_or_discord()
    {
        var legacy=AppSettings.Parse("{}");
        Assert.True(legacy.DesktopCaptureEnabled);
        var settings=new AppSettings{RecordingEnabled=true,DiscordCaptureEnabled=true,DesktopCaptureEnabled=false};
        var reopened=AppSettings.Parse(settings.ToJson());
        Assert.False(reopened.DesktopCaptureEnabled);
        Assert.True(reopened.RecordingEnabled);
        Assert.True(reopened.DiscordCaptureEnabled);
        Assert.False(reopened.AllowsManualDesktop(reopened.RecordingDisableRevision));
    }

    [Fact]
    public void Persistent_intent_roundtrips_and_never_retargets_or_reuses_legacy_eligibility()
    {
        var a=new MonitorInfo("DISPLAY1","A",0,0,1280,720){CaptureIdentity="fixture-a"};
        var b=new MonitorInfo("DISPLAY2","B",1280,0,1280,720){CaptureIdentity="fixture-b"};
        var settings=AppSettings.Parse("{}");
        settings.RecordingEnabled=true;
        settings.AllowedRecordingDisplays=["fixture-a","fixture-b"];
        Assert.Null(Recorder.PersistentDesktopTarget(settings,[a,b]));
        Assert.True(settings.TrySave(desktopCaptureEnabled:true,persistentDesktopDisplay:"fixture-a"));
        var reopened=AppSettings.Parse(settings.ToJson());
        Assert.Equal(a,Recorder.PersistentDesktopTarget(reopened,[a,b]));
        Assert.Null(Recorder.PersistentDesktopTarget(reopened,[b]));
        reopened.AllowedRecordingDisplays=["fixture-b"];
        Assert.Null(Recorder.PersistentDesktopTarget(reopened,[a,b]));
        reopened.AllowedRecordingDisplays=["fixture-a","fixture-b"];
        reopened.RecordingEnabled=false;
        Assert.Null(Recorder.PersistentDesktopTarget(reopened,[a,b]));
        Assert.True(reopened.PersistentDesktopEnabled);
        reopened.RecordingEnabled=true;
        Assert.Equal(a,Recorder.PersistentDesktopTarget(reopened,[a,b]));
        Assert.True(reopened.TrySave(desktopCaptureEnabled:false,persistentDesktopDisplay:""));
        Assert.Null(Recorder.PersistentDesktopTarget(AppSettings.Parse(reopened.ToJson()),[a,b]));
    }

    [Fact]
    public void Disable_revokes_old_consent_and_enable_requires_fresh_manual_request()
    {
        var settings=new AppSettings{RecordingEnabled=true,DiscordCaptureEnabled=true};
        int consent=settings.RecordingDisableRevision,revocations=0,saves=0;
        Assert.True(settings.AllowsManualDesktop(consent));
        bool Save(bool value){saves++;settings.DesktopCaptureEnabled=value;return true;}
        Assert.True(Recorder.TryChangeDesktopPolicy(settings,false,Save,()=>revocations++));
        Assert.False(settings.AllowsManualDesktop(consent));
        Assert.False(settings.AllowsManualDesktop(settings.RecordingDisableRevision));
        Assert.True(settings.RecordingEnabled);Assert.True(settings.DiscordCaptureEnabled);
        Assert.True(Recorder.TryChangeDesktopPolicy(settings,false,Save,()=>revocations++));
        Assert.Equal(1,saves);Assert.Equal(1,revocations);
        Assert.True(Recorder.TryChangeDesktopPolicy(settings,true,Save,()=>revocations++));
        Assert.False(settings.AllowsManualDesktop(consent));
        Assert.True(settings.AllowsManualDesktop(settings.RecordingDisableRevision));
        Assert.Equal(2,saves);Assert.Equal(1,revocations);
        settings.RecordingEnabled=false;
        Assert.False(settings.AllowsManualDesktop(settings.RecordingDisableRevision));
    }

    [Fact]
    public void Failed_persistence_does_not_publish_policy_or_revoke_consent()
    {
        var settings=new AppSettings{RecordingEnabled=true};
        int consent=settings.RecordingDisableRevision;
        Assert.False(Recorder.TryChangeDesktopPolicy(settings,false,_=>false,()=>throw new InvalidOperationException("No revoke on failure")));
        Assert.True(settings.DesktopCaptureEnabled);
        Assert.Equal(consent,settings.RecordingDisableRevision);
        Assert.True(settings.AllowsManualDesktop(consent));
    }

    [Fact]
    public void Protected_save_path_applies_only_the_requested_policy_without_grants()
    {
        Assert.True(AppSettings.SaveDisabled);
        var settings=new AppSettings{RecordingEnabled=true,DiscordCaptureEnabled=true};
        var displays=settings.AllowedRecordingDisplays;
        int consent=settings.RecordingDisableRevision;
        Assert.True(settings.TrySave(desktopCaptureEnabled:false));
        Assert.False(settings.DesktopCaptureEnabled);
        Assert.Same(displays,settings.AllowedRecordingDisplays);
        Assert.True(settings.RecordingEnabled);Assert.True(settings.DiscordCaptureEnabled);
        Assert.True(settings.TrySave(desktopCaptureEnabled:true));
        Assert.False(settings.AllowsManualDesktop(consent));
    }

    [Fact]
    public void Committed_desktop_policy_survives_actual_settings_file_reopen()
    {
        string path=Path.GetFullPath(AppSettings.FilePath);
        Assert.StartsWith(Path.GetFullPath(Path.GetTempPath()),path,StringComparison.OrdinalIgnoreCase);
        Assert.False(AppProfile.UsesDefaultDataRoot);
        var previous=File.Exists(path)?File.ReadAllBytes(path):null;
        bool saveDisabled=AppSettings.SaveDisabled;
        var settings=new AppSettings{RecordingEnabled=true,DiscordCaptureEnabled=true,AllowedRecordingDisplays=["fixture-display"]};
        int oldConsent=settings.RecordingDisableRevision;
        try
        {
            AppSettings.SaveDisabled=false;
            Assert.True(settings.TrySave(desktopCaptureEnabled:false));
            var reopened=AppSettings.Parse(File.ReadAllText(path));
            Assert.False(reopened.DesktopCaptureEnabled);
            Assert.True(reopened.RecordingEnabled);Assert.True(reopened.DiscordCaptureEnabled);
            Assert.Equal(settings.AllowedRecordingDisplays,reopened.AllowedRecordingDisplays);
            Assert.False(settings.AllowsManualDesktop(oldConsent));
            Assert.True(settings.TrySave(desktopCaptureEnabled:true));
            Assert.True(AppSettings.Parse(File.ReadAllText(path)).DesktopCaptureEnabled);
            Assert.False(settings.AllowsManualDesktop(oldConsent));
        }
        finally
        {
            AppSettings.SaveDisabled=saveDisabled;
            if(previous==null)File.Delete(path);else File.WriteAllBytes(path,previous);
        }
    }
 }