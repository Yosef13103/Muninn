using System.Diagnostics;
using System.Reflection;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using Muninn.NativeUi;
using Muninn.Web;
using System.Security.Cryptography;
using System.Text.Json;
using Muninn.Gallery;
using Muninn.Media;
using Muninn.Mpv;

namespace Muninn.Tests;

// The native window and share jobs use process-wide settings. Do not race another
// editor fixture changing the active library or share destination.
[Collection("Exclusive profile settings")]
public sealed class AutoFrameTests : IDisposable
{
    private readonly DirectoryInfo media=Directory.CreateTempSubdirectory("muninn-framing-");
    public void Dispose() => media.Delete(recursive:true);

    [Fact]
    public void Repeated_sources_keep_independent_manual_endpoints_and_crops()
    {
        var framing = new PartFraming(new(1.25,-1,0),new(2,1,.5));
        var parts = EditorParts.FromLegacy([new(2,5),new(2,5),new(1,4)],null);
        var first = parts.Selected with { Framing=framing, Crop=new(80,20,480,320) };
        parts.Parts[0] = first;
        var reordered = parts.Move(first.Id,2);
        var copy = JsonSerializer.Deserialize<EditorParts>(JsonSerializer.Serialize(reordered))!;
        Assert.Null(copy.Validate(6,640,360));
        Assert.Equal(first,copy.Selected);
        Assert.Null(copy.Parts[0].Framing);
        var single = copy.Single(new(copy.Ranges,null,[],"mp4","high",null),2);
        Assert.Equal(framing,single.NativeParts!.Selected.Framing);
        Assert.Empty(FrameFilters.Zoom(first with { Framing=null },640,360,(640,360),0));
        Assert.Empty(FrameFilters.Zoom(first with { Framing=new(new(1)) },640,360,(640,360),0));
        Assert.False(new PartFraming(new(double.NaN)).Valid(640,360));
        Assert.Throws<ExportException>(() => new FrameAnalysis(null,[],false).Apply(parts,true,new(){Width=640,Height=360}));
        var legacy = JsonSerializer.Deserialize<EditorPart>($$$"""{"Id":"{{{first.Id}}}","Color":1,"Range":{"Start":1,"End":2}}""");
        Assert.Null(legacy!.Framing);
    }

    [Fact]
    public void Offline_confirmation_vetoes_reveals_and_only_zooms_for_real_gain()
    {
        var scan = new FrameScan(640,360,new(0,3),true);
        for(int i=0;i<30;i++) scan.Observe(i/10d,i==15?null:new(70,40,480,270));
        var plan = scan.Finish();
        Assert.Null(plan.Fixed);
        Assert.Equal(2,plan.Spans.Length);
        Assert.Equal(1.4,plan.Spans[0].Last);
        Assert.Equal(1.6,plan.Spans[1].First);
        var part = new EditorPart(Guid.NewGuid(),0,new(0,3),null,PartFraming.Auto(plan.Spans));
        Assert.NotEmpty(FrameFilters.Zoom(part,640,360,(640,360),0));
        part = part with {Framing=PartFraming.Auto([new(0,2,new(80,0,480,360))])};
        Assert.Empty(FrameFilters.Zoom(part,640,360,(640,360),0));
        Assert.NotEmpty(FrameFilters.Zoom(part,640,360,(360,640),0));
        Assert.Null(part.WithCrop(new(0,0,480,360)).Framing);
    }

    [Fact]
    public void Scanned_darkness_and_protected_overlays_never_authorize_a_tighter_picture()
    {
        const int w=640,h=360;
        FrameAnalysis Read(byte[] pixels,bool protect,string bounds)
        {
            var scan = new FrameScan(w,h,new(0,1),protect);
            for(int i=0;i<6;i++)
                scan.Read($"[Parsed_bbox_2 @ test] n:{i} pts:{i*100000} pts_time:0 {bounds}",
                    new(pixels,w,h,w,fullRange:false));
            return scan.Finish();
        }
        var dark = AutoCropTestScenes.Render(w,h,new(0,0,w,h),SceneKind.DarkVignette,3);
        var darkPlan = Read(dark,false,"x1:0 x2:639 y1:0 y2:359");
        Assert.Null(darkPlan.Fixed);
        Assert.Empty(darkPlan.Spans);
        var scene = AutoCropTestScenes.Render(w,h,new(80,44,480,272),SceneKind.Bright,4);
        AutoCropOverlayTests.Box(scene,w,new(12,120,24,14));
        string box = "x1:12 x2:559 y1:44 y2:315";
        var free = Read(scene,false,box);
        var safe = Read(scene,true,box);
        Assert.True(Assert.Single(free.Spans).Picture.X>36);
        Assert.All(safe.Spans,s=>Assert.True(s.Picture.X<=12));
        Assert.True(safe.Fixed==null || safe.Fixed.X<=12);
    }

    [Fact]
    public async Task Selected_range_and_baked_zoom_survive_actual_editor_export()
    {
        var evidence = Environment.GetEnvironmentVariable("MUNINN_AUTO_FRAME_EVIDENCE");
        if (string.IsNullOrEmpty(evidence)) await Exercise(media.FullName,640,360,480,272,false);
        else
        {
            Assert.True(Path.IsPathFullyQualified(evidence) && !Directory.EnumerateFileSystemEntries(evidence).Any(),
                "Use a new, empty evidence directory.");
            await Exercise(evidence,3440,1440,2560,1072,true);
            await Exercise(evidence,1920,1080,1440,812,true);
        }
    }

    private static async Task Exercise(string dir,int w,int h,int aw,int ah,bool measure)
    {
        string FileFor(string key) => Path.Combine(dir,$"{w}-{key}.mp4");
        string path = FileFor("source");
        int left=(w-aw)/2, top=(h-ah)/2;
        string side="enable='between(n,24,95)'", nested="enable='between(n,48,95)'";
        string filters = $"drawbox=0:0:iw:ih:white:12,drawbox=0:0:{left}:ih:black:fill:{side},"+
            $"drawbox={w-left}:0:{left}:ih:black:fill:{side},drawbox={left}:0:{aw}:ih:white:12:{side},"+
            $"drawbox=0:0:iw:{top}:black:fill:{nested},drawbox=0:{h-top}:iw:{top}:black:fill:{nested},"+
            $"drawbox={left}:{top}:{aw}:{ah}:white:12:{nested},drawbox=iw/2-40:ih/2-40:80:80:black:fill,drawbox=iw/2-24:ih/2-24:48:48:yellow:fill";
        await MediaFixture.Run(["-f","lavfi","-i",$"testsrc2=s={w}x{h}:r=24:d=5",
            "-f","lavfi","-i","sine=frequency=440:sample_rate=48000:d=5,volume=0:enable='lt(t,2)'",
            "-f","lavfi","-i","sine=frequency=880:sample_rate=48000:d=5,volume=0:enable='gte(t,4)'",
            "-map","0:v","-map","1:a","-map","2:a","-vf",filters,"-c:v","libx264","-preset","ultrafast",
            "-crf","15","-g","24","-c:a","aac",path]);
        string Hash() { using var f=File.OpenRead(path); return Convert.ToHexString(SHA256.HashData(f)); }
        var hash=Hash();
        var info=await MediaInfo.ProbeAsync(path,localOnly:true);
        var source=MediaSource.Capture(path);
        var parts=EditorParts.FromLegacy([new(0,5)],null);
        var selection=new EditSelection(parts.Ranges,null,info.EditableAudio.Select(a=>new EditTrack(a.Index,1)).ToArray(),"mp4","high",null)
            {NativeEncoder="libx264"};
        var details=new ClipDetails(DateTimeOffset.UtcNow,"Synthetic Auto Frame");
        var progress=new ProgressCallback<double>(_=>{});
        var times=new Dictionary<string,long>();
        async Task<FrameAnalysis> Scan(EditorPart part,string name)
        {
            if(measure) File.WriteAllText(Path.Combine(dir,"phase"),$"{w}-{name}");
            var clock=Stopwatch.StartNew();
            var result=await AutomaticCropExport.AnalyzePartAsync(source,part,true,progress,default);
            times[name]=clock.ElapsedMilliseconds;
            return result.Analysis;
        }
        async Task Render(string name,EditorParts edited)
        {
            if(measure) File.WriteAllText(Path.Combine(dir,"phase"),$"{w}-{name}");
            var plan=EditorExportService.Plan(info,details,edited.Project(selection),FileFor(name),mixAudio:false);
            using var hardware=new SemaphoreSlim(1);
            var clock=Stopwatch.StartNew();
            await EditorExportService.EncodeExportAsync(plan,info.Size,null,new((_,_)=>{},hardware),default);
            times[name]=clock.ElapsedMilliseconds;
            var result=await MediaInfo.ProbeAsync(plan.OutputPath,localOnly:true);
            Assert.Equal(edited.Canvas(w,h),(result.Video!.Width,result.Video.Height));
            Assert.Equal(2,result.Audio.Count);
            Assert.InRange(result.Duration,plan.Duration-.06,plan.Duration+.06);
        }
        Assert.Throws<ExportException>(()=>EditorExportService.Plan(info,details,selection with{Format="invalid"},path));
        Assert.Throws<ExportException>(()=>EditorExportService.Plan(info,details,selection with{NativeEncoder="missing"},path));
        var scan=await Scan(parts.Selected,"analysis");
        Assert.Null(scan.Fixed);
        var dynamicParts=scan.Apply(parts,true,info.Video!);
        Assert.Null(dynamicParts.Selected.Crop);
        Assert.Contains(scan.Spans,s=>s.First==2 && Math.Abs(s.Last-95d/24)<.001);
        // Seek in both directions through the very same source-time filter used by the native player.
        using (var preview = SharedReplayPlaybackSafetyTests.Headless())
        {
            var clock = Stopwatch.StartNew();
            var filter = FrameFilters.Zoom(dynamicParts.Selected,w,h,(w,h),0);
            Assert.True(preview.SetProperty("vf",$"lavfi=[{filter}]"));
            Assert.True(preview.Command("loadfile",path));
            while (preview.GetDouble("time-pos")==null && clock.Elapsed.TotalSeconds<8) await Task.Delay(10);
            times["previewStartup"]=clock.ElapsedMilliseconds;
            await CheckMarkers(preview,h);
        }
        var plain=EditorExportService.Plan(info,details,parts.Project(selection),FileFor("unused"));
        var neutral = parts with {Parts=[parts.Selected with {Framing=new(new(1),new(1))}]};
        Assert.Null(EditorExportService.Plan(info,details,neutral.Project(selection),FileFor("neutral")).FramedParts);
        var copy=plain with {VideoMode=VideoMode.Copy,Quality="original"};
        Assert.Null(ExportBuilder.ReencodeReason(copy,false,null));
        Assert.Contains("copy",ExportBuilder.BuildArgs(copy));
        Assert.Throws<ExportException>(()=>ExportBuilder.BuildArgs(copy with {FramedParts=dynamicParts}));
        await Render("plain",parts);
        await Render("dynamic",dynamicParts);
        var sideOnly=parts.WithRanges([new(1,2)]);
        var fixedParts=(await Scan(sideOnly.Selected,"fixedAnalysis")).Apply(sideOnly,false,info.Video!);
        if(measure) Assert.Equal(new EditCrop(left,0,aw,h),fixedParts.Selected.Crop);
        await Render("fixed",fixedParts);
        var manual=parts.WithRanges([new(1,4)]);
        manual.Parts[0]=manual.Selected with { Framing=new(new(1.5,.25,0)) };
        await Render("static",manual);
        await CheckManual(path,FileFor("static"),manual.Selected,w,h);
        manual.Parts[0]=manual.Selected with { Framing=new(new(1),new(2)) };
        await Render("animated",manual);
        await CheckManual(path,FileFor("animated"),manual.Selected,w,h);
        var index = new Muninn.Library.LibraryIndex(Path.Combine(dir,$"framing-{w}.sqlite3"));
        var saved = new EditorParts([manual.Selected,dynamicParts.Selected with {Id=Guid.NewGuid(),Color=1}],manual.SelectedId);
        var draft=Muninn.Library.ClipEditDraft.ForParts(saved,1,false,
            selection.Tracks.Select(a=>new Muninn.Library.DraftTrack(a.Index,true,a.Gain,"Tone")).ToArray());
        await index.SaveEditDraftAsync(path,source.Stamp,null,draft);
        var reopened=await new Muninn.Library.LibraryIndex(Path.Combine(dir,$"framing-{w}.sqlite3")).ReadEditDraftAsync(path,source.Stamp);
        Assert.Equal(manual.Selected,reopened?.State?.NativeParts?.Selected);
        Assert.Equal(scan.Spans,reopened!.State!.NativeParts!.Parts[1].Framing!.Dynamic);
        var repeated=dynamicParts.Selected with { Id=Guid.NewGuid(),Color=1,Range=new(1.5,4.5) };
        var mixed=new EditorParts([repeated,fixedParts.Selected],repeated.Id);
        await Render("mixed",mixed);
        Assert.Equal(hash,Hash());
        foreach(string name in new[]{"plain","dynamic","fixed","mixed","static","animated"})
        {
            using var player=SharedReplayPlaybackSafetyTests.Headless();
            var clock=Stopwatch.StartNew();
            Assert.True(player.Command("loadfile",FileFor(name)));
            while(player.GetDouble("time-pos")==null && clock.Elapsed.TotalSeconds<8) await Task.Delay(10);
            times[name+"Startup"]=clock.ElapsedMilliseconds;
            Assert.True(player.SetProperty("pause","no"));
            while(player.GetDouble("time-pos") is < .25 && clock.Elapsed.TotalSeconds<8) await Task.Delay(20);
            Assert.True(player.GetDouble("time-pos")>=.25,$"{name} time={player.GetDouble("time-pos")} pause={player.GetString("pause")}");
            if(name=="dynamic")
            {
                Assert.True(player.SetProperty("pause","yes"));
                await CheckMarkers(player,h);
            }
        }
        if(measure) await File.WriteAllTextAsync(Path.Combine(dir,$"{w}.json"),JsonSerializer.Serialize(new{hash,times,scan}));
    }

    [Fact]
    public async Task Native_quick_edit_exports_the_selected_dynamic_plan_after_switching_to_advanced()
    {
        string folder=Path.Combine(media.FullName,"auto-frame-ui");
        Directory.CreateDirectory(folder);
        string path=Path.Combine(folder,"scenes.mp4");
        await MediaFixture.Run(["-f","lavfi","-i","testsrc2=s=640x360:r=24:d=5","-vf",
            "drawbox=0:0:iw:ih:white:12,drawbox=0:0:80:ih:black:fill:enable='between(n,24,95)',"+
            "drawbox=560:0:80:ih:black:fill:enable='between(n,24,95)',drawbox=0:0:iw:44:black:fill:enable='between(n,48,95)',"+
            "drawbox=0:316:iw:44:black:fill:enable='between(n,48,95)',drawbox=80:44:480:272:white:12:enable='between(n,48,95)'",
            "-c:v","libx264","-g","24",path]);
        var original=MediaSource.Capture(path);
        await NativeOverlayTests.Sta(async () =>
        {
            Assert.True(AppSettings.SaveDisabled);
            Assert.False(NativeWindow.LiveRecorderAllowed);
            var settings=AppSettings.Current;
            var saved=(settings.ClipsFolder,settings.AdditionalClipSources,settings.LibraryExclusions,settings.EnableLibraryIndex,settings.GalleryEditorAutoplay,settings.NativeAfterExport,settings.ShareFolder);
            NativeWindow? window=null;
            const BindingFlags hidden=BindingFlags.Instance|BindingFlags.NonPublic;
            object? Field(string name)=>typeof(NativeWindow).GetField(name,hidden)!.GetValue(window);
            async Task Until(Func<bool> condition,string label)
            {
                var clock=Stopwatch.StartNew();
                while(!condition() && clock.Elapsed.TotalSeconds<30) await Task.Delay(30);
                Assert.True(condition(),label);
            }
            try
            {
                settings.ShareFolder=Path.Combine(media.FullName,"prepared-shares");
                settings.ClipsFolder=folder;settings.AdditionalClipSources=[];settings.LibraryExclusions=[];
                settings.EnableLibraryIndex=true;settings.GalleryEditorAutoplay=false;settings.NativeAfterExport=AppSettings.ExportNothing;
                window=new NativeWindow
                {
                    PlaybackEngineFactory=_=>new MpvPlaybackEngine(SharedReplayPlaybackSafetyTests.Headless()),
                    WindowStartupLocation=WindowStartupLocation.Manual,Left=-16000,Top=-16000,Width=1540,Height=800,
                    ShowActivated=false,ShowInTaskbar=false
                };
                window.Show();
                var session=Assert.IsType<NativeLibrarySession>(Field("session"));
                var clips=(await session.Library.PageAsync(new(0,100,"",true,false),0,default)).Items;
                typeof(NativeWindow).GetField("clips",hidden)!.SetValue(window,clips);
                typeof(NativeWindow).GetField("libraryReady",hidden)!.SetValue(window,true);
                async Task<string> Prepare(MenuItem action)
                {
                    var prior=MediaJobs.Current.Snapshot().Select(j=>j.Id).ToHashSet();
                    action.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                    MediaJobView? Share()=>MediaJobs.Current.Snapshot().SingleOrDefault(j=>!prior.Contains(j.Id)&&j.Share);
                    await Until(()=>Share() is {Active:false},"share completed");
                    Assert.True(Share()!.State==MediaJobState.Completed,Share()!.Message);
                    var file=Share()!.Output!;
                    Assert.Equal(settings.ShareFolder,Path.GetDirectoryName(file));
                    bool verified=false;
                    Assert.False(await ClipSharing.CopyVerifiedShareAsync(file,()=>{verified=true;return false;}));
                    Assert.True(verified,"verified the receipt before declining the clipboard write");
                    return file;
                }
                await Until(()=>Field("loading") is false,"library ready");
                var card=window.PrepareCardMenu(window,clips.Single(),false,_=>{});
                var general=card.Items.OfType<MenuItem>().Single(i=>AutomationProperties.GetAutomationId(i)=="GalleryShare");
                var send=general.Items.OfType<MenuItem>().Single(i=>AutomationProperties.GetAutomationId(i)=="ShareSendTo");
                // Only request native popups on the isolated Windows test desktop.
                bool popups=Environment.GetEnvironmentVariable("MUNINN_TEST_SHARE_POPUPS")=="1";
                if(popups){card.IsOpen=true;await Until(()=>general.IsVisible,"Share menu visible");}
                foreach(var parent in new[]{general,send})
                {
                    if(!popups)parent.Style=(Style)window.FindResource(typeof(MenuItem));
                    parent.ApplyTemplate();
                    var popup=Assert.IsType<System.Windows.Controls.Primitives.Popup>(parent.Template.FindName("PART_Popup",parent));
                    if(popups)
                    {
                        parent.IsSubmenuOpen=true;
                        await Until(()=>popup.IsOpen && parent.Items.OfType<MenuItem>().First().IsVisible,"submenu content visible");
                    }
                }
                await Prepare(general.Items.OfType<MenuItem>().First());
                card=window.PrepareCardMenu(window,clips.Single(),false,_=>{});
                var savedShare=await Prepare(card.Items.OfType<MenuItem>().Single(i=>AutomationProperties.GetAutomationId(i)=="GalleryShareClipboard"));
                await window.OpenClipAsync(clips.Single(),"Quick Edit");
                var view=Assert.IsType<NativeEditView>(Field("edit"));
                var player=Assert.IsType<PlaybackController>(Field("player"));
                await Until(()=>player.VideoOutputSize()==(640,360),"ready");
                var menu=view.BuildAspectMenu(window);
                var frame=menu.Items.OfType<MenuItem>().Single(i=>AutomationProperties.GetAutomationId(i)=="QuickAutoFrame");
                var dynamicZoom=frame.Items.OfType<MenuItem>().Single(i=>AutomationProperties.GetAutomationId(i)=="FrameDynamic");
                dynamicZoom.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                await Until(()=>Field("cropSampling")==null,"analysis completed");
                Assert.NotEmpty(view.Parts.Selected.Framing!.Dynamic!);
                Assert.Null(view.Selection.Crop);
                Assert.True(view.PreviewingEdits);
                await (Task)typeof(NativeWindow).GetMethod("ChangeModeAsync",hidden)!.Invoke(window,["Advanced"])!;
                Assert.Equal("Advanced",Field("mode"));
                var old=MediaJobs.Current.Snapshot().Select(j=>j.Id).ToHashSet();
                string output=Path.Combine(folder,"baked.mp4");
                await (Task)typeof(NativeWindow).GetMethod("QueueExportAsync",hidden)!.Invoke(window,[false,null,output,null])!;
                MediaJobView? Job()=>MediaJobs.Current.Snapshot().SingleOrDefault(j=>!old.Contains(j.Id));
                await Until(()=>Job() is {Active:false},"native editor export finished");
                Assert.True(Job()!.State==MediaJobState.Completed,Job()!.Message);
                using var check=SharedReplayPlaybackSafetyTests.Headless();
                Assert.True(check.Command("loadfile",output));
                await Until(()=>check.GetDouble("time-pos")!=null,"reopen MP4");
                await CheckMarkers(check,360);
                var bakedShare=await Prepare(window.BuildShareMenuItems(settings).OfType<MenuItem>()
                    .Single(i=>AutomationProperties.GetAutomationId(i)=="ShareClipboard"));
                Assert.NotEqual(savedShare,bakedShare);
                var shares=ClipSharing.ListShares(settings.ShareFolder!,default);
                Assert.Equal(3,shares.Length);
                var overlay=new NativeOverlaySession();
                var browser=Assert.IsType<Grid>(window.ScreenshotsAndShares(overlay,[],settings.ShareFolder!,shares,_=>{},_=>{}));
                var list=Assert.IsType<ListBox>(overlay.InitialFocus);
                Assert.Equal(3,list.Items.Count);
                var tabs=Assert.IsType<StackPanel>(overlay.FixedHeader);
                tabs.Children.OfType<Button>().Single(b=>AutomationProperties.GetAutomationId(b)=="BrowseScreenshots")
                    .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert.Equal(Visibility.Visible,browser.Children[0].Visibility);
                Assert.Equal(Visibility.Collapsed,browser.Children[1].Visibility);
                using var shared=SharedReplayPlaybackSafetyTests.Headless();
                Assert.True(shared.Command("loadfile",bakedShare));
                await Until(()=>shared.GetDouble("time-pos")!=null,"reopen share");
                await CheckMarkers(shared,360);
                await (Task)typeof(NativeWindow).GetMethod("ChangeModeAsync",hidden)!.Invoke(window,["Watch"])!;
                Assert.Equal("Watch",Field("mode"));
                var watchShare=await Prepare(window.BuildShareMenuItems(settings).OfType<MenuItem>()
                    .Single(i=>AutomationProperties.GetAutomationId(i)=="ShareClipboard"));
                Assert.NotEqual(bakedShare,watchShare);
                using var playbackShare=SharedReplayPlaybackSafetyTests.Headless();
                Assert.True(playbackShare.Command("loadfile",watchShare));
                await Until(()=>playbackShare.GetDouble("time-pos")!=null,"reopen Watch share");
                await CheckMarkers(playbackShare,360);
                original.Verify();
            }
            finally
            {
                if(window!=null)
                {
                    await (Task)typeof(NativeWindow).GetMethod("DisposeMediaAsync",hidden)!.Invoke(window,[false])!;
                    typeof(NativeWindow).GetMethod("DisposeWindow",hidden)!.Invoke(window,null);
                    window.Close();
                }
                (settings.ClipsFolder,settings.AdditionalClipSources,settings.LibraryExclusions,settings.EnableLibraryIndex,settings.GalleryEditorAutoplay,settings.NativeAfterExport,settings.ShareFolder)=saved;
            }
        });
    }

    private static async Task CheckManual(string source,string output,EditorPart part,int w,int h)
    {
        using var preview=SharedReplayPlaybackSafetyTests.Headless();
        using var baked=SharedReplayPlaybackSafetyTests.Headless();
        var filter=FrameFilters.Zoom(part,w,h,(w,h),0);
        Assert.True(preview.SetProperty("vf",$"lavfi=[{filter}]"));
        Assert.True(preview.Command("loadfile",source));
        Assert.True(baked.Command("loadfile",output));
        int center=part.Framing!.End==null ? w/2-w/16 : w/2;
        async Task<int> Marker(MpvPlayer player,double target)
        {
            var clock=Stopwatch.StartNew();
            while(player.GetDouble("time-pos")==null && clock.Elapsed.TotalSeconds<8) await Task.Delay(10);
            await Seek(player,target);
            return player.WithVideoFrame<int>(f=>
            {
                int left=center,right=center;
                while(left>0 && f.Level(left,h/2)>140) left--;
                while(right<w && f.Level(right,h/2)>140) right++;
                return right-left-1;
            }) ?? 0;
        }
        foreach(double at in new[]{2.75,.25,1.5})
        {
            var actual=await Marker(preview,part.Range.Start+at);
            var expected=48*(part.Framing.End==null ? 1.5 : 1+at/part.Range.Length);
            Assert.InRange(actual,expected-4,expected+4);
            Assert.InRange(await Marker(baked,at),actual-3,actual+3);
        }
    }

    private static async Task Seek(MpvPlayer player,double target)
    {
        // time-pos can move before the new decoded frame replaces the previous one.
        var restarted=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        void Observe(MpvEventId id,int error)
        {
            if(id==MpvEventId.PlaybackRestart && Math.Abs((player.GetDouble("time-pos")??-1)-target)<=.06)
                restarted.TrySetResult();
        }
        player.EventReceived+=Observe;
        try
        {
            Assert.True(player.Command("seek",target.ToString(System.Globalization.CultureInfo.InvariantCulture),"absolute+exact"));
            await restarted.Task.WaitAsync(TimeSpan.FromSeconds(6));
            Assert.InRange(player.GetDouble("time-pos")??-1,target-.06,target+.06);
        }
        finally { player.EventReceived-=Observe; }
    }

    private static async Task CheckMarkers(MpvPlayer player,int h)
    {
        foreach(var (at,lit) in new[]{(2.5,true),(1.5,false),(4.1,true)})
        {
            await Seek(player,at);
            int? level=player.WithVideoFrame<int>(f=>Enumerable.Range(0,20).Max(x=>f.Level(x,h/2)));
            Assert.True(level.HasValue && (level>120)==lit,$"marker at {at} level {level}");
        }
    }
}
