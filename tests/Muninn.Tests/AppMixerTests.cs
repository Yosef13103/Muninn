using Muninn.Recording;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace Muninn.Tests;

public class AppMixerTests
{
    [DllImport("ReplayStopFixture.dll", ExactSpelling=true)]
    private static extern int qc_fixture_mixer(int firstGain, int secondGain, [Out] float[] stereo);

    [Theory]
    [InlineData(6000,10000,.15f,-.25f)]
    [InlineData(0,22500,0f,-.5625f)]
    public void Native_group_mix_applies_each_gain_before_summing(int a,int b,float left,float right)
    {
        Assert.True(CaptureEngine.IsAvailable);
        CaptureEngine.Initialize();
        var stereo = new float[2];
        Assert.Equal(1,qc_fixture_mixer(a,b,stereo));
        Assert.Equal(left,stereo[0],5);
        Assert.Equal(right,stereo[1],5);
    }

    private static readonly MixerConfig Config = new(true, [
        new("chrome","Google Chrome","Media",75),new("spotify","Spotify","Media"),
        new("discord","Discord","Chat"),new("private","Private","Off"),
        new("studio","Studio","Solo",150)], Media:80);

    private static ProcessScan.Entry Entry(uint pid,string name,uint parent=0) => new(pid,parent,name+".exe");
    private static AppAudioProcess App(int pid,string name) => new(pid,123+pid,name);

    [Fact]
    public void New_apps_default_to_game_and_updates_retain_saved_groups_and_gains()
    {
        var saved = new AppSettings { AppAudio = new(true) {Mixer=Config} };
        var apps = AppSettings.Parse(saved.ToJson()).AppAudio;
        Assert.Equal(saved.AppAudio,apps);
        Assert.True(apps.IsCurrent());
        var mixer = apps.Mixer!;
        Assert.Equal(["Game","Chat","Media","Studio"], mixer.Layout().Select(t=>t.Title));
        var lanes = AudioSourcePlan.ForApps(apps);
        Assert.Empty(lanes.Endpoints!);
        Assert.Equal(4,lanes.AudioTracks);
        Assert.Empty(CaptureEngine.AppSources(apps));
        foreach (int id in new[]{100001,100002})
        {
            AppAudioProcess[] live = [App(id,"Discord"),App(101,"chrome"),App(102,"spotify"),
                App(103,"newapp"),App(104,"private"),App(105,"studio")];
            var sources = mixer.Resolve(live.Select(a=>Entry((uint)a.Pid,a.Name)).ToArray(),live);
            Assert.Equal([1,2,2,0,3],sources.Select(s=>s.Track));
            Assert.Equal([10000,6000,8000,10000,15000],sources.Select(s=>s.Gain));
            Assert.Equal(id,sources[0].Pid);
            Assert.Equal(123+id,sources[0].Started);
        }
        Assert.Equal(24,Marshal.SizeOf<CaptureEngine.MixerSource>());
    }

    [Fact]
    public void Tray_clients_and_audio_sessions_are_visible_without_promoting_helpers()
    {
        var apps = MixerConfig.Catalog([new(App(101,"Steam"),false),new(App(102,"steam"),false),
            new(App(103,"steamwebhelper"),true,true),new(App(104,"Discord"),false),
            new(App(105,"unknown"),false,true),new(App(106,"worker"),false)]);
        Assert.Equal(["Discord","Steam","unknown"], apps.Where(a => !a.Background).Select(a => a.Name));
        Assert.Equal(2, apps.Count(a => a.Background));
    }

    [Fact]
    public void Active_mixer_keeps_stream_identity_and_skips_unavailable_roles()
    {
        var changed = new MixerConfig(true,[new("chrome","Chrome","Media",60),new("discord","Discord","Chat")]);
        var layout = new MixerConfig(true, [new("chrome","Chrome","Media")]).Layout();
        var results = changed.Resolve([Entry(101,"chrome"),Entry(102,"discord")],
            [App(101,"chrome"),App(102,"discord")],layout);
        var source = Assert.Single(results);
        Assert.Equal(1,source.Track);
        Assert.Equal(6000,source.Gain);
        Assert.Equal(101,source.Pid);
    }

    [Fact]
    public void Friendly_catalog_hides_helpers_without_removing_them()
    {
        var catalog=MixerConfig.Catalog([new(App(101,"chrome"),true),new(App(102,"Chrome"),false),
            new(App(103,"TextInputHost"),true),new(App(104,"explorer"),true)]);
        Assert.Equal("Google Chrome",Assert.Single(catalog,a=>!a.Background).Name);
        Assert.Contains(catalog,a=>a.Key=="textinputhost" && a.Background);
        Assert.Contains(catalog,a=>a.Name=="File Explorer" && a.Background);
    }

    [Fact]
    public void Same_tree_never_doubles_and_different_child_can_be_separate()
    {
        var parent=Entry(101,"chrome");
        Assert.Single(Config.Resolve([parent,Entry(102,"chrome",101)],[App(101,"chrome"),App(102,"chrome")]));
        Assert.Empty(Config.Resolve([parent,Entry(102,"private",101)],[App(101,"chrome")]));
        Assert.Empty(Config.Resolve([parent],[App(101,"mismatch")]));
        var child = Assert.Single(Config.Resolve([parent,Entry(102,"Discord",101)],[App(101,"chrome"),App(102,"discord")]));
        Assert.Equal(1,child.Track);
        Assert.Empty(Config.Resolve([parent,Entry((uint)Environment.ProcessId,"Muninn",101)],[App(101,"chrome")]));
    }

    [Fact]
    public void Bad_rules_never_activate_a_broad_route_or_reuse_a_stale_selection()
    {
        var rule = new MixerRule("bad","Bad","Solo");
        foreach (var config in new[]{Config with{Chat=151},Config with{Rules=[rule,rule]},
            Config with{Rules=[rule with{Channel="All"}]},Config with{Rules=[rule with{Volume=-1}]},
            Config with{Rules=Enumerable.Range(1,4).Select(i=>rule with{Key="app"+i}).ToArray()}})
        {
            Assert.False(new AppAudioSelection(true,Game:App(111,"old")){Mixer=config}.IsValid);
            Assert.Empty(config.Resolve([Entry(101,"chrome")],[App(101,"chrome")]));
        }
        Assert.Empty((Config with{Media=0}).Resolve([Entry(101,"chrome")],[App(101,"chrome")]));
    }

    [Fact]
    public void Session_routing_cost_for_a_busy_synthetic_desktop()
    {
        var tree=Enumerable.Range(100001,500).Select(i=>Entry((uint)i,"app"+i)).ToArray();
        var apps=tree.Take(20).Select(p=>App((int)p.Pid,"app"+p.Pid)).ToArray();
        var clock=Stopwatch.StartNew();
        for(int n=0;n<100;n++) Assert.Equal(20,Config.Resolve(tree,apps).Length);
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(5));
    }
}
