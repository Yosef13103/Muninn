using QuickClip;
using QuickClip.Discovery;
using QuickClip.Recording;

namespace QuickClip.Tests;

public sealed class UtilityRecordingPolicyTests
{
    private static UtilityRule Rule(string name, UtilityCondition condition = UtilityCondition.WhileVisible) =>
        new(Guid.NewGuid(),name,$@"C:\Apps\{name}\{name}.exe",true,condition);

    private static PassiveGameWindow Window(UtilityRule rule, int pid, long area = 100) =>
        new(new(new IntPtr(pid),1,(uint)pid,100),rule.Executable,area);

    [Fact]
    public void GameAndManualPreemptUtilities_DiscordRankOnlyMattersWhenEligible()
    {
        var vlc = Rule("VLC");
        var editor = Rule("Editor", UtilityCondition.ForegroundOnly);
        var vw = Window(vlc,2);
        var ew = Window(editor,3);
        var display = new CaptureDisplay("display","identity");
        UtilityRule[] rules = [UtilityRule.Discord,editor,vlc];
        UtilityTarget? Choose(bool priority = false, bool front = false, bool supported = true) =>
            UtilityRecordingPolicy.Select(rules,true,priority,supported,[vw,ew],null,_=>true,
                w=>front && w==ew.Owner,(_,_)=>new(CatalogMatchKind.Application),_=>display);
        Assert.Null(Choose(priority:true));
        Assert.Null(Choose(supported:false));
        var fallback = Assert.IsType<UtilityTarget>(Choose());
        Assert.Equal(vlc,fallback.Rule);
        Assert.False(UtilityRecordingPolicy.BeforeDiscord(rules,fallback));
        Assert.Equal(editor,Choose(front:true)!.Rule);
        rules = [vlc,UtilityRule.Discord,editor];
        Assert.True(UtilityRecordingPolicy.BeforeDiscord(rules,Choose(front:true)));
        Assert.Equal(vlc,Choose(front:true)!.Rule);
    }

    [Fact]
    public void ExactIdentityPermissionBlocksAndStableTieBreaking()
    {
        var a = Rule("VLC"); var b = Rule("Editor");
        var a1 = Window(a,11,100); var a2 = Window(a,12,100);
        var b1 = Window(b,13,120);
        var display = new CaptureDisplay("display","identity");
        UtilityRule[] rules = [a,b,UtilityRule.Discord];
        UtilityTarget? Choose(WindowOwner? retained = null,bool blocked = false,bool permitted = true,bool current = true) =>
            UtilityRecordingPolicy.Select(rules,true,false,true,[b1,a2,a1],retained,
                w=>current || w==b1.Owner,_=>false,
                (path,_)=>new(blocked && path==a.Executable?CatalogMatchKind.Ignored:CatalogMatchKind.Application),
                w=>permitted || w==b1.Owner?display:null);
        Assert.Equal(a1.Owner,Choose()!.Owner);
        Assert.Equal(a2.Owner,Choose(a2.Owner)!.Owner);
        Assert.Equal(b1.Owner,Choose(blocked:true)!.Owner);
        Assert.Equal(b1.Owner,Choose(permitted:false)!.Owner);
        Assert.Equal(b1.Owner,Choose(current:false)!.Owner);
        Assert.Null(UtilityRecordingPolicy.Select([a],true,false,true,[a1 with { Executable=@"C:\Other\VLC.exe" }],null,
            _=>true,_=>true,(_,_)=>new(CatalogMatchKind.Application),_=>display));
    }

    [Fact]
    public void FailedUtilitiesKeepIndependentCooldownsAndAllowLowerRankedFallback()
    {
        var a = Rule("VLC"); var b = Rule("Editor"); var c = Rule("Other");
        var a1 = Window(a, 11); var a2 = Window(a, 12); var b1 = Window(b, 13); var c1 = Window(c, 14);
        var display = new CaptureDisplay("display", "identity");
        UtilityRule[] rules = [a, b, UtilityRule.Discord, c];
        long now = 100;
        var retry = new UtilityRetryCooldown(() => now);
        UtilityTarget? Choose() => UtilityRecordingPolicy.Select(rules, true, false, true,
            [a1, a2, b1, c1], null, _ => true, _ => false,
            (_, _) => new(CatalogMatchKind.Application), _ => display, retry.Allows);

        var first = Assert.IsType<UtilityTarget>(Choose());
        Assert.Equal(a, first.Rule);
        retry.MarkFailed(first);
        Assert.False(retry.Allows(new(a, a2.Owner, display)));
        now += 1000;
        var second = Assert.IsType<UtilityTarget>(Choose());
        Assert.Equal(b, second.Rule);
        retry.MarkFailed(second);
        var fallback = Assert.IsType<UtilityTarget>(Choose());
        Assert.Equal(c, fallback.Rule);
        Assert.False(UtilityRecordingPolicy.BeforeDiscord(rules, fallback));
        now = 5099;
        Assert.Equal(c, Choose()!.Rule);
        now = 5100;
        Assert.Equal(a, Choose()!.Rule);
        Assert.False(retry.Allows(second));
        retry.Clear();
        Assert.True(retry.Allows(second));
    }

    [Fact]
    public void OrderRoundTripsAndInvalidOrStaleMutationsDoNotSave()
    {
        var a = Rule("VLC"); var b = Rule("Editor");
        var s = new AppSettings();
        var initial = UtilityRecordingPolicy.Get(s);
        Assert.Equal(new[]{UtilityRule.Discord},initial);
        Assert.False(UtilityRecordingPolicy.TryUpdate(s,initial,[a,UtilityRule.Discord,b],_=>false));
        Assert.Equal(initial,UtilityRecordingPolicy.Get(s));
        Assert.True(UtilityRecordingPolicy.TryUpdate(s,initial,[a,UtilityRule.Discord,b],_=>true));
        Assert.Equal(new[]{a,UtilityRule.Discord,b},UtilityRecordingPolicy.Get(AppSettings.Parse(s.ToJson())));
        Assert.False(UtilityRecordingPolicy.TryUpdate(s,initial,[b,UtilityRule.Discord,a],_=>throw new Exception()));
        var current = UtilityRecordingPolicy.Get(s);
        Assert.False(UtilityRecordingPolicy.TryUpdate(s,current,[a,a with {Id=Guid.NewGuid()},UtilityRule.Discord],_=>throw new Exception()));
        Assert.False(UtilityRecordingPolicy.TryUpdate(s,current,[a],_=>throw new Exception()));
        Assert.Null(UtilityRecordingPolicy.Normalize(a with { Executable=@"C:\Apps\DiscordCanary.exe" }));
        Assert.Null(UtilityRecordingPolicy.Normalize(a with { Executable=@"C:\Apps\Muninn.exe" }));
        Assert.Equal(current,UtilityRecordingPolicy.Get(s));
    }

    [Fact]
    public void MalformedRowsFailClosedWithoutResettingOtherPreferences()
    {
        var s = AppSettings.Parse("""
            {"RecordingEnabled":false,"TrashRetentionDays":14,"UtilityRecordingRules":[
            {"Id":"00000000-0000-0000-0000-000000000001","Name":"Bad","Executable":"C:\\Apps\\bad.exe","Enabled":true,"Condition":"invalid"},
            {"Id":"00000000-0000-0000-0000-000000000002","Name":"Missing condition","Executable":"C:\\Apps\\bad.exe","Enabled":true}]}
            """);
        Assert.False(s.RecordingEnabled);
        Assert.Equal(14,s.TrashRetentionDays);
        Assert.Equal(new[]{UtilityRule.Discord},UtilityRecordingPolicy.Get(s));
    }
}
