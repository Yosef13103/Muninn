using QuickClip.Recording;
using QuickClip.Shell;

namespace QuickClip.Tests;

public sealed class RecordingHotkeysTests
{
    [Fact]
    public void Fresh_profile_has_only_save_binding_and_saved_unbind_survives()
    {
        var fresh = new AppSettings();
        Assert.Equal(new Hotkey(Hotkey.Alt, 0x79), RecordingHotkeys.Read(fresh, RecordingCommand.SaveClip));
        Assert.All(Enum.GetValues<RecordingCommand>().Skip(1), command =>
            Assert.True(RecordingHotkeys.Read(fresh, command).IsEmpty));
        var saved = AppSettings.Parse("""{"HotkeyKey":0,"HotkeyModifiers":0}""");
        Assert.True(RecordingHotkeys.Read(saved, RecordingCommand.SaveClip).IsEmpty);
        saved.DesktopHotkey = new(Hotkey.Control, 0x78);
        Assert.Equal(saved.DesktopHotkey, AppSettings.Parse(saved.ToJson()).DesktopHotkey);
        var customized = AppSettings.Parse("""{"HotkeyKey":120,"HotkeyModifiers":4}""");
        Assert.Equal(new Hotkey(Hotkey.Shift, 120), RecordingHotkeys.Read(customized, RecordingCommand.SaveClip));
        Assert.Equal(RecordingHotkeys.Read(fresh, RecordingCommand.SaveClip), RecordingHotkeys.Default(RecordingCommand.SaveClip));
        foreach (var command in Enum.GetValues<RecordingCommand>())
            RecordingHotkeys.Write(customized, command, default);
        var reloaded = AppSettings.Parse(customized.ToJson());
        Assert.All(Enum.GetValues<RecordingCommand>(), command => Assert.True(RecordingHotkeys.Read(reloaded, command).IsEmpty));
        Assert.All(Enum.GetValues<RecordingCommand>().Skip(1), command => Assert.True(RecordingHotkeys.Default(command).IsEmpty));
    }

    [Fact]
    public void Registration_reports_internal_and_windows_conflicts_without_binding_them()
    {
        var settings = new AppSettings
        {
            MasterHotkey = new(Hotkey.Alt, 0x79),
            DesktopHotkey = new(Hotkey.Control, 0x78),
            SwitchMonitorHotkey = new(0x100, 0x77),
        };
        var calls = new List<RecordingCommand>();
        var results = RecordingHotkeys.Register(settings, true, (command, _) =>
        {
            calls.Add(command);
            return command == RecordingCommand.SaveClip;
        });
        Assert.Equal([RecordingCommand.SaveClip, RecordingCommand.ToggleDesktop], calls);
        Assert.Equal(HotkeyRegistration.Registered, results[RecordingCommand.SaveClip]);
        Assert.Equal(HotkeyRegistration.Duplicate, results[RecordingCommand.ToggleMaster]);
        Assert.Equal(HotkeyRegistration.Unavailable, results[RecordingCommand.ToggleDesktop]);
        Assert.Equal(HotkeyRegistration.Invalid, results[RecordingCommand.SwitchMonitor]);
        Assert.Single(RecordingHotkeys.Register(settings, false, (_, _) => true));
    }

    [Fact]
    public void Dispatch_requires_the_registered_id_and_exact_binding()
    {
        var binding = RecordingHotkeys.Default(RecordingCommand.SaveClip);
        int active = (int)RecordingCommand.SaveClip;
        bool Matches(int id, Hotkey key, HotkeyRegistration status = HotkeyRegistration.Registered) =>
            RecordingHotkeys.MatchesMessage(id, active, status, binding, key);

        Assert.True(Matches(active, binding));
        Assert.False(Matches(active ^ 0x100, binding));
        Assert.False(Matches(active, new(Hotkey.Control, binding.VirtualKey)));
        Assert.False(Matches(active, new(Hotkey.Alt, binding.VirtualKey - 1)));
        Assert.False(Matches(active, binding, HotkeyRegistration.Unavailable));
        Assert.False(RecordingHotkeys.MatchesMessage(active, active, HotkeyRegistration.Registered, binding, binding, admitted: false));
    }

    [Theory]
    [InlineData(Hotkey.Control, 0x11, (int)HotkeyRegistration.Invalid)]
    [InlineData(0, 0xA4, (int)HotkeyRegistration.Invalid)]
    [InlineData(0, 0x7B, (int)HotkeyRegistration.Reserved)]
    [InlineData(0, 0x2C, (int)HotkeyRegistration.Reserved)]
    [InlineData(Hotkey.Windows, 0x41, (int)HotkeyRegistration.Reserved)]
    [InlineData(Hotkey.Alt, 0x09, (int)HotkeyRegistration.Reserved)]
    [InlineData(Hotkey.Alt, 0x79, (int)HotkeyRegistration.Registered)]
    public void Rejects_modifier_keys_and_reserved_chords(int modifiers, int vk, int expected)
    {
        Assert.Equal((HotkeyRegistration)expected, RecordingHotkeys.Validate(new(modifiers, vk)));
    }

    [Fact]
    public void Failed_replacement_keeps_the_old_registration_and_clear_removes_only_its_id()
    {
        var original = RecordingHotkeys.Default(RecordingCommand.SaveClip);
        var taken = new Hotkey(Hotkey.Control, 0x79);
        var replacement = new Hotkey(Hotkey.Shift, 0x79);
        int id = 1;
        var active = new Dictionary<int, Hotkey> { [1] = original, [2] = taken };
        bool Register(int next, Hotkey key) => !active.ContainsValue(key) && active.TryAdd(next, key);
        Assert.Equal(HotkeyRegistration.Unavailable, RecordingHotkeys.Replace(taken, ref id, true, Register, active.Remove));
        Assert.Equal(1, id);
        Assert.Equal(original, active[id]);
        Assert.Equal(HotkeyRegistration.Registered, RecordingHotkeys.Replace(replacement, ref id, true, Register, active.Remove));
        Assert.False(active.ContainsKey(1));
        Assert.Equal(replacement, active[id]);
        Assert.Equal(HotkeyRegistration.Unbound, RecordingHotkeys.Replace(default, ref id, true, Register, active.Remove));
        Assert.Single(active);
        Assert.Equal(taken, active[2]);
    }

    [Theory]
    [InlineData(false,false,false,(int)HotkeyRegistration.SaveFailed,true)]
    [InlineData(false,false,true,(int)HotkeyRegistration.CleanupFailed,true)]
    [InlineData(true,false,false,(int)HotkeyRegistration.Registered,false)]
    [InlineData(true,true,false,(int)HotkeyRegistration.Unavailable,true)]
    [InlineData(true,true,true,(int)HotkeyRegistration.CleanupFailed,false)]
    public void Replacement_persists_before_releasing_old_and_keeps_truthful_active_id(
        bool initialSave,bool failOldRelease,bool failRollback,int expected,bool keepOld)
    {
        var outcome=(HotkeyRegistration)expected;
        var old=RecordingHotkeys.Default(RecordingCommand.SaveClip);
        var requested=new Hotkey(Hotkey.Control,0x79);
        var active=new Dictionary<int,Hotkey>{{1,old}};
        var stored=old;int saves=0;
        bool Register(int id,Hotkey key)=>active.TryAdd(id,key);
        bool Unregister(int id)
        {
            if(id==1&&failOldRelease||id==257&&!initialSave&&failRollback)return false;
            return active.Remove(id);
        }
        bool Persist(Hotkey key)
        {
            saves++;
            // Persistence must happen before the working old registration is released.
            Assert.Equal(old,active[1]);
            if(saves==1&&!initialSave||saves>1&&failRollback)return false;
            stored=key;return true;
        }
        var result=RecordingHotkeys.ReplacePersisted(old,requested,1,HotkeyRegistration.Registered,Register,Unregister,Persist);
        Assert.Equal(outcome,result.Outcome);
        Assert.Equal(keepOld?1:257,result.ActiveId);
        Assert.Equal(keepOld?old:requested,stored);
        Assert.Equal(stored,active[result.ActiveId]);
        Assert.Equal(HotkeyRegistration.Registered,result.ActiveStatus);
        Assert.True(RecordingHotkeys.MatchesMessage(result.ActiveId, result.ActiveId, result.ActiveStatus,
            stored, active[result.ActiveId]));
        int staleId = result.ActiveId ^ 0x100;
        if (active.TryGetValue(staleId, out var stale))
            Assert.False(RecordingHotkeys.MatchesMessage(staleId, result.ActiveId, result.ActiveStatus, stored, stale));
        if(outcome!=HotkeyRegistration.CleanupFailed)Assert.Single(active);
    }

    [Fact]
    public void Failed_persisted_replacement_registration_never_writes_or_releases_the_working_binding()
    {
        var old = RecordingHotkeys.Default(RecordingCommand.SaveClip);
        var requested = new Hotkey(Hotkey.Control, old.VirtualKey);
        var result = RecordingHotkeys.ReplacePersisted(old, requested, 1, HotkeyRegistration.Registered,
            (id, key) => { Assert.Equal(257, id); Assert.Equal(requested, key); return false; },
            _ => throw new InvalidOperationException("Failed registration released a shortcut"),
            _ => throw new InvalidOperationException("Failed registration persisted a shortcut"));
        Assert.Equal(HotkeyRegistration.Unavailable, result.Outcome);
        Assert.True(RecordingHotkeys.MatchesMessage(1, result.ActiveId, result.ActiveStatus, old, old));
        Assert.False(RecordingHotkeys.MatchesMessage(257, result.ActiveId, result.ActiveStatus, old, requested));
    }

    [Fact]
    public void Clearing_a_shortcut_cannot_release_it_when_persistence_fails()
    {
        var old=RecordingHotkeys.Default(RecordingCommand.SaveClip);
        var active=new Dictionary<int,Hotkey>{{1,old}};
        var result=RecordingHotkeys.ReplacePersisted(old,default,1,HotkeyRegistration.Registered,
            (_,_)=>throw new InvalidOperationException("Unbind must not register"),active.Remove,_=>false);
        Assert.Equal(HotkeyRegistration.SaveFailed,result.Outcome);
        Assert.Equal(old,active[1]);
        result=RecordingHotkeys.ReplacePersisted(old,default,1,HotkeyRegistration.Registered,
            (_,_)=>throw new InvalidOperationException("Unbind must not register"),active.Remove,_=>true);
        Assert.Equal(HotkeyRegistration.Unbound,result.ActiveStatus);Assert.Empty(active);
    }

    [Fact]
    public void Personal_hotkeys_respect_first_run_and_block_saves_during_master_shutdown()
    {
        var settings = new AppSettings { RecordingEnabled = false };
        Assert.False(RecordingHotkeys.CanDispatch(RecordingCommand.ToggleMaster, settings, true, false));
        Assert.False(RecordingHotkeys.CanDispatch(RecordingCommand.SaveClip, settings, true, true));
        Assert.True(RecordingHotkeys.CanDispatch(RecordingCommand.SaveClip, settings, true, false));
        settings.ReplayOnboardingCompleted = true;
        Assert.True(RecordingHotkeys.CanDispatch(RecordingCommand.ToggleMaster, settings, true, false));
        settings.RecordingEnabled = true;
        Assert.True(RecordingHotkeys.CanDispatch(RecordingCommand.SaveClip, settings, true, true));
    }

    [Fact]
    public void Manual_approval_expires_even_if_the_master_switch_is_immediately_turned_back_on()
    {
        var settings = new AppSettings { RecordingEnabled = true, AllowedRecordingDisplays = ["game-display"] };
        int consent = settings.RecordingDisableRevision;
        Assert.True(settings.AllowsManualDesktop(consent));

        settings.RecordingEnabled = false;
        Assert.False(settings.AllowsManualDesktop(consent));
        settings.RecordingEnabled = true;

        Assert.False(settings.AllowsManualDesktop(consent));
        Assert.True(settings.AllowsManualDesktop(settings.RecordingDisableRevision));
        Assert.Equal("game-display", Assert.Single(settings.AllowedRecordingDisplays));
    }

    [Fact]
    public void Cycling_requires_a_different_connected_authorized_display()
    {
        MonitorInfo Make(string id) => new(id, "", 0, 0, 1920, 1080) { CaptureIdentity = id };
        var allowed = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "A", "B", "offline" };
        MonitorInfo[] connected = [Make("A"), Make("unauthorized"), Make("B")];
        Assert.Equal("B", CaptureSourcePolicy.NextAuthorizedDisplay(connected, allowed, "A"));
        Assert.Equal("A", CaptureSourcePolicy.NextAuthorizedDisplay(connected, allowed, "B"));
        Assert.Null(CaptureSourcePolicy.NextAuthorizedDisplay([Make("A"), Make("unauthorized")], allowed, "A"));
        Assert.Null(CaptureSourcePolicy.NextAuthorizedDisplay([Make("unauthorized")], allowed, "offline"));
    }
}
