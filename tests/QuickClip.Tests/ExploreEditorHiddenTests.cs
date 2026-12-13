using System.Reflection;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using QuickClip.Media;
using QuickClip.NativeUi;
using QuickClip.Web;

namespace QuickClip.Tests;

[Collection("WPF controls")]
public sealed class ExploreEditorHiddenTests
{
    private sealed class Geometry : ISurfaceGeometry
    {
        public bool TryMap(PlaybackLayoutRequest layout,out DeviceRect rect){rect=default;return false;}
    }
    private static IEnumerable<T> Descendants<T>(DependencyObject root) where T:DependencyObject
    {
        if(root is T typed)yield return typed;
        for(int i=0;i<VisualTreeHelper.GetChildrenCount(root);i++)
            foreach(var child in Descendants<T>(VisualTreeHelper.GetChild(root,i)))yield return child;
    }
    private static T Find<T>(DependencyObject root,string id)where T:FrameworkElement=>
        Descendants<T>(root).Single(c=>AutomationProperties.GetAutomationId(c)==id);

    [Fact]
    public async Task LEGOPEN_Actual_indexed_and_standalone_open_without_import_then_existing_import_copies()
    {
        string dir=Path.Combine(Path.GetTempPath(),"legopen-"+Guid.NewGuid().ToString("N"));
        string root=Path.Combine(dir,"library"),outside=Path.Combine(dir,"external");
        Directory.CreateDirectory(root);Directory.CreateDirectory(outside);
        string external=Path.Combine(outside,"standalone.mp4"),indexed=Path.Combine(root,"indexed.mp4");
        try
        {
            await MediaFixture.Run(["-f","lavfi","-i","testsrc2=size=320x240:rate=30","-f","lavfi","-i","sine=frequency=400:sample_rate=48000","-t","4","-c:v","libx264","-preset","ultrafast","-c:a","aac",external]);
            File.Copy(external,indexed);
            string excludedDir=Path.Combine(root,"excluded");Directory.CreateDirectory(excludedDir);
            string excluded=Path.Combine(excludedDir,"hidden.mp4");File.Copy(external,excluded);
            var original=File.ReadAllBytes(external);
            await NativeOverlayTests.Sta(async()=>
            {
                Assert.True(AppSettings.SaveDisabled);Assert.False(NativeWindow.LiveRecorderAllowed);
                var settings=AppSettings.Current;
                var saved=(settings.ClipsFolder,settings.AdditionalClipSources,settings.LibraryExclusions,settings.EnableLibraryIndex,settings.GalleryEditorAutoplay,settings.NativeDefaultExportAction);
                NativeWindow? window=null;const BindingFlags flags=BindingFlags.Instance|BindingFlags.NonPublic;
                try
                {
                    settings.ClipsFolder=root;settings.AdditionalClipSources=[];settings.LibraryExclusions=["excluded"];settings.EnableLibraryIndex=true;
                    settings.GalleryEditorAutoplay=false;settings.NativeDefaultExportAction=AppSettings.ReplaceOriginalExport;
                    var engines=new List<MpvPlaybackEngine>();
                    window=new NativeWindow{PlaybackEngineFactory=_=>{var e=new MpvPlaybackEngine(SharedReplayPlaybackSafetyTests.Headless());engines.Add(e);return e;}};
                    _=new System.Windows.Interop.WindowInteropHelper(window).EnsureHandle();
                    object? Get(string n)=>typeof(NativeWindow).GetField(n,flags)!.GetValue(window);
                    void Set(string n,object? v)=>typeof(NativeWindow).GetField(n,flags)!.SetValue(window,v);
                    object? Call(string n,params object?[] a)=>typeof(NativeWindow).GetMethod(n,flags)!.Invoke(window,a);
                    var session=Assert.IsType<NativeLibrarySession>(Get("session"));
                    TextBlock DraftLifetime()=>Find<TextBlock>(Assert.IsType<StackPanel>(window.FindName("MediaIdentity")),"DraftLifetime");
                    async Task<string[]> SaveNotices()
                    {
                        var history=ShellActivityHistory.Current;
                        long previous=history.Snapshot().Select(entry=>entry.Id).DefaultIfEmpty().Max();
                        await (Task)Call("SaveEditsFromHeaderAsync")!;
                        return history.Snapshot().Where(entry=>entry.Id>previous).Select(entry=>entry.Title).ToArray();
                    }
                    async Task<ClipDto[]> Rows()=>(await session.Library.PageAsync(new(0,100,"",true,false),0,default)).Items;
                    var clips=await Rows();Assert.Single(clips);Set("clips",clips);Set("libraryReady",true);
                    await Assert.ThrowsAsync<ExportException>(()=>session.OpenSelectedFileAsync(excluded,default));
                    var normal=await session.OpenSelectedFileAsync(indexed,default);Assert.Null(normal.Standalone);Assert.Equal(clips[0].Id,normal.Clip.Id);
                    await window.OpenSelectedFileAsync(indexed);
                    async Task Until(Func<bool> condition,string label)
                    {
                        var deadline=DateTime.UtcNow.AddSeconds(6);
                        while(DateTime.UtcNow<deadline){if(condition())return;await Task.Delay(15);}
                        Assert.Fail(label+" | "+Get("qualificationFailure"));
                    }
                    bool Ready()=>Get("playback") is PlaybackStateDto p&&p.Status==PlaybackStateDto.Ready&&Get("edit") is NativeEditView;
                    await Until(Ready,"indexed editor ready");
                    Assert.Equal(Visibility.Collapsed,DraftLifetime().Visibility);
                    var indexedView=Assert.IsType<NativeEditView>(Get("edit"));
                    var indexedCrop=new EditCrop(12,12,160,120);
                    Assert.True(indexedView.SetCrop(indexedCrop));
                    Assert.Contains("Edits saved to the library.",await SaveNotices());
                    var indexedDraft=await session.Drafts.ReadAsync(normal.Clip.Id,default,native:true);
                    Assert.Equal(indexedCrop,indexedDraft.Selection?.Crop);

                    var newerCrop=new EditCrop(16,16,180,120);
                    Assert.True(indexedView.SetCrop(newerCrop));
                    Set("draftRevision","stale revision");
                    var failedSave=await SaveNotices();
                    Assert.Contains(failedSave,notice=>notice.StartsWith("Saved edits changed.",StringComparison.Ordinal));
                    Assert.DoesNotContain("Edits saved to the library.",failedSave);
                    Assert.Equal(newerCrop,indexedView.Selection.Crop);
                    Assert.Equal(indexedCrop,(await session.Drafts.ReadAsync(normal.Clip.Id,default,native:true)).Selection?.Crop);
                    Set("draftRevision",indexedDraft.Revision);
                    Assert.Contains("Edits saved to the library.",await SaveNotices());

                    await window.OpenSelectedFileAsync(external);
                    await Until(Ready,"standalone editor ready");
                    Assert.Equal("Session only",DraftLifetime().Text);
                    Assert.Equal(Visibility.Visible,DraftLifetime().Visibility);
                    var standalone=Assert.IsType<NativeLibrarySession.StandaloneMedia>(Get("standaloneMedia"));
                    Assert.Equal(external,(await standalone.Library.ResolveEditAsync(standalone.Clip.Id,default)).Source.Path);
                    Assert.False(session.Library.Registry.TryGetBinding(standalone.Clip.Id,out _,out _));
                    Assert.Single(await Rows());Assert.False(File.Exists(Path.Combine(root,"standalone.mp4")));
                    Assert.Equal(original,File.ReadAllBytes(external));Assert.Equal(root,settings.ClipsFolder);Assert.Empty(settings.AdditionalClipSources);
                    var view=Assert.IsType<NativeEditView>(Get("edit"));
                    await (Task)Call("ChangeModeAsync","Advanced")!;
                    Assert.Equal(Visibility.Visible,DraftLifetime().Visibility);
                    view.SelectTab("Export");view.ShowExportOptions();
                    var visual=(Grid)window.Content;visual.Measure(new Size(1440,900));visual.Arrange(new Rect(0,0,1440,900));visual.UpdateLayout();
                    Assert.Equal("Export as new",AutomationProperties.GetName(Find<Button>(visual,"ExportClip")));
                    Assert.False(window.BuildExportMenuItems().OfType<MenuItem>().Single(i=>AutomationProperties.GetAutomationId(i)=="ReplaceClip").IsEnabled);
                    Find<RadioButton>(view.Inspector,"ExportFormatWEBM").IsChecked=true;
                    var encoder=Find<ComboBox>(view.Inspector,"ExportVideoEncoder");
                    Assert.Equal("libvpx-vp9",encoder.SelectedValue);
                    Assert.Equal("webm",view.Selection.Format);
                    Assert.DoesNotContain(encoder.Items.Cast<VideoEncoder>(),e=>e.Family=="h264");
                    Find<RadioButton>(view.Inspector,"ExportFormatWAV").IsChecked=true;
                    Assert.False(encoder.IsEnabled);Assert.False(Find<RadioButton>(view.Inspector,"ExportQualitySize").IsEnabled);
                    Find<RadioButton>(view.Inspector,"ExportFormatSource").IsChecked=true;
                    Assert.Equal("source",view.Selection.Format);Assert.Equal("libx264",encoder.SelectedValue);
                    Find<RadioButton>(view.Inspector,"ExportFormatMP4").IsChecked=true;
                    Assert.True(view.SetCrop(new EditCrop(20,20,200,120)));
                    var sessionSave=await SaveNotices();
                    Assert.Contains("Edits kept for this session.",sessionSave);
                    Assert.DoesNotContain("Edits saved to the library.",sessionSave);
                    Assert.Equal(Visibility.Visible,DraftLifetime().Visibility);
                    Assert.Single(Directory.GetFileSystemEntries(outside));
                    await (Task)Call("ShowNativeWorkspaceAsync","Settings")!;
                    Assert.Null(Get("player"));Call("Navigate","Editor");
                    await Until(()=>Ready()&&Get("standaloneMedia")!=null,"standalone session return");
                    view=Assert.IsType<NativeEditView>(Get("edit"));
                    Assert.Equal(new EditCrop(20,20,200,120),view.Selection.Crop);
                    string output=Path.Combine(outside,"standalone-edited.mp4");
                    await (Task)Call("QueueExportAsync",false,null,output,null)!;
                    await Until(()=>MediaJobs.Current.Snapshot().Any(j=>j.Output==output&&j.State==MediaJobState.Completed),"standalone real export completed");
                    var result=await MediaInfo.ProbeAsync(output,localOnly:true);
                    Assert.Equal((200,120),(result.Video!.Width,result.Video.Height));Assert.Single(result.Audio);
                    Assert.Single(await Rows());
                    Assert.Equal(original,File.ReadAllBytes(external));
                    await (Task)Call("DisposeMediaAsync",false)!;
                    await window.OpenSelectedFileAsync(external);
                    await Until(Ready,"standalone file reopened with a fresh editor");
                    Assert.NotSame(standalone,Get("standaloneMedia"));
                    Assert.Null(Assert.IsType<NativeEditView>(Get("edit")).Selection.Crop);
                    Assert.Equal(Visibility.Visible,DraftLifetime().Visibility);
                    Assert.Equal(2,Directory.GetFileSystemEntries(outside).Length);
                    // The same existing Gallery Import service, not Open File,
                    // is responsible for the actual byte-identical managed copy.
                    await (Task)Call("DisposeMediaAsync",false)!;
                    Assert.True(await session.CreateImporter(_=>Task.FromResult<string?>(external)).SubmitAsync(default));
                    await Until(()=>File.Exists(Path.Combine(root,"standalone.mp4"))&&MediaJobs.Current.Snapshot().Any(j=>j.Import&&j.State==MediaJobState.Completed),"import publication/index");
                    Assert.Equal(original,File.ReadAllBytes(Path.Combine(root,"standalone.mp4")));Assert.Equal(original,File.ReadAllBytes(external));
                    await session.Library.RefreshFromDiskAsync(default);Assert.Equal(2,(await Rows()).Length);
                }
                finally
                {
                    if(window!=null)
                    {
                        await (Task)typeof(NativeWindow).GetMethod("DisposeMediaAsync",flags)!.Invoke(window,[false])!;
                        typeof(NativeWindow).GetMethod("DisposeWindow",flags)!.Invoke(window,null);window.Close();
                    }
                    (settings.ClipsFolder,settings.AdditionalClipSources,settings.LibraryExclusions,settings.EnableLibraryIndex,settings.GalleryEditorAutoplay,settings.NativeDefaultExportAction)=saved;
                }
            });
        }
        finally{Directory.Delete(dir,true);}
    }

    [Fact]
    public async Task LEGED_Actual_native_open_navigation_autoplay_and_one_time_size_dialog()
    {
        string dir=Path.Combine(Path.GetTempPath(),"leged-open-"+Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            foreach(var name in new[]{"first","second"})
                await MediaFixture.Run(["-f","lavfi","-i","testsrc2=size=320x240:rate=30","-t","6","-c:v","libx264","-preset","ultrafast",Path.Combine(dir,name+".mp4")]);
            await NativeOverlayTests.Sta(async()=>
            {
                Assert.True(AppSettings.SaveDisabled);Assert.False(NativeWindow.LiveRecorderAllowed);
                var settings=AppSettings.Current;
                var saved=(settings.ClipsFolder,settings.AdditionalClipSources,settings.LibraryExclusions,settings.EnableLibraryIndex,settings.GalleryEditorAutoplay);
                NativeWindow? window=null;
                const BindingFlags flags=BindingFlags.Instance|BindingFlags.NonPublic;
                try
                {
                    settings.ClipsFolder=dir;settings.AdditionalClipSources=[];settings.LibraryExclusions=[];settings.EnableLibraryIndex=true;
                    var engines=new List<MpvPlaybackEngine>();
                    window=new NativeWindow{PlaybackEngineFactory=_=>{var e=new MpvPlaybackEngine(SharedReplayPlaybackSafetyTests.Headless());engines.Add(e);return e;}};
                    _=new System.Windows.Interop.WindowInteropHelper(window).EnsureHandle();
                    object? Get(string name)=>typeof(NativeWindow).GetField(name,flags)!.GetValue(window);
                    void Set(string name,object? value)=>typeof(NativeWindow).GetField(name,flags)!.SetValue(window,value);
                    object? Call(string name,params object?[] args)=>typeof(NativeWindow).GetMethod(name,flags)!.Invoke(window,args);
                    var session=Assert.IsType<NativeLibrarySession>(Get("session"));
                    var clips=(await session.Library.PageAsync(new(0,100,"",true,false),0,default)).Items;
                    Assert.Equal(2,clips.Length);Set("clips",clips);Set("libraryReady",true);
                    var first=clips.Single(c=>c.Title=="first");var second=clips.Single(c=>c.Title=="second");
                    async Task Until(Func<bool> condition,string label)
                    {
                        var deadline=DateTime.UtcNow.AddSeconds(5);
                        while(DateTime.UtcNow<deadline){if(condition())return;await Task.Delay(15);}
                        Assert.Fail(label+" | "+Get("qualificationFailure")+" | "+Get("playback"));
                    }
                    bool Settled()=>Get("initialCursor")==null&&Get("settleTarget")==null&&Get("playback") is PlaybackStateDto p&&p.Status==PlaybackStateDto.Ready;
                    double Position()=>((PlaybackController)Get("player")!).State(((ClipDto)Get("activeClip")!).Id).PositionSeconds??0;
                    settings.GalleryEditorAutoplay=false;
                    await window.OpenClipAsync(first,"Quick Edit");
                    await Until(()=>Settled()&&engines[^1].Get("pause")=="yes","disabled Quick entry paused");
                    Assert.InRange(Position(),0,.1);
                    settings.GalleryEditorAutoplay=true;
                    await (Task)Call("ChangeModeAsync","Advanced")!;
                    Assert.Equal("yes",engines[^1].Get("pause"));Assert.Single(engines);
                    await window.OpenClipAsync(second,"Advanced");
                    await Until(()=>Settled()&&engines[^1].Get("pause")=="no"&&Position()>.15,"enabled Advanced clip navigation plays");
                    Call("RunCommand",PlaybackAction.Pause,null);
                    await Until(()=>engines[^1].Get("pause")=="yes","explicit pause");
                    var pausedAt=Position();
                    await (Task)Call("ShowNativeWorkspaceAsync","Settings")!;
                    Assert.Null(Get("player"));Assert.Equal("Settings",Get("page"));
                    Call("Navigate","Editor");
                    await Until(()=>Settled()&&engines.Count==3&&engines[^1].Get("pause")=="yes"&&Get("page")?.ToString()=="Editor","remembered pause overrides autoplay");
                    Assert.InRange(Math.Abs(Position()-pausedAt),0,.15);
                    // A real overlay; cancel and invalid custom size never modify the draft.
                    var view=Assert.IsType<NativeEditView>(Get("edit"));var selection=view.Selection;
                    var root=(Grid)window.Content;
                    void Layout(){root.Measure(new Size(1440,900));root.Arrange(new Rect(0,0,1440,900));root.UpdateLayout();}
                    var choose=(Task<ExportSizeChoice?>)Call("PickOneOffExportSizeAsync",false,false)!;Layout();
                    var combo=Find<ComboBox>(root,"OneOffExportSize");combo.SelectedIndex=5;
                    var input=Find<TextBox>(root,"OneOffExportCustomMB");input.Text="NaN";
                    var submit=Find<Button>(root,"AcceptOneOffExportSize");Assert.False(submit.IsEnabled);
                    input.Text="1";Find<CheckBox>(root,"OneOffExportAdaptive").IsChecked=true;Assert.True(submit.IsEnabled);
                    submit.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    Assert.Equal(new ExportSizeChoice(1,true),await choose);Assert.Same(selection,view.Selection);
                    choose=(Task<ExportSizeChoice?>)Call("PickOneOffExportSizeAsync",true,false)!;Layout();
                    Find<Button>(root,"CancelOperation").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    Assert.Null(await choose);Assert.Same(selection,view.Selection);
                    await window.OpenClipAsync(first,"Watch");
                    await Until(()=>Settled()&&engines[^1].Get("pause")=="yes","Watch unaffected");
                    settings.GalleryEditorAutoplay=true;
                    await window.OpenClipAsync(second,"Quick Edit");
                    await Until(()=>Settled()&&engines[^1].Get("pause")=="no"&&Position()>.15,"enabled Quick fresh entry");
                }
                finally
                {
                    if(window!=null)
                    {
                        await (Task)typeof(NativeWindow).GetMethod("DisposeMediaAsync",flags)!.Invoke(window,[false])!;
                        typeof(NativeWindow).GetMethod("DisposeWindow",flags)!.Invoke(window,null);
                        window.Close();
                    }
                    (settings.ClipsFolder,settings.AdditionalClipSources,settings.LibraryExclusions,settings.EnableLibraryIndex,settings.GalleryEditorAutoplay)=saved;
                }
            });
        }
        finally{Directory.Delete(dir,true);}
    }

    [Fact]
    public async Task EX_E02_E05_E07_E08_Hidden_window_routes_space_and_speed_and_retains_chrome_on_session_switch()
    {
        string dir=Path.Combine(Path.GetTempPath(),"explore-editor-"+Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        string a=Path.Combine(dir,"a.mkv"),b=Path.Combine(dir,"b.mkv");
        try
        {
            foreach(var (path,hz,size) in new[]{(a,300,"320x240"),(b,2000,"640x360")})
                await MediaFixture.Run(["-f","lavfi","-i",$"testsrc2=size={size}:rate=30","-f","lavfi","-i",$"sine=frequency={hz}:sample_rate=48000",
                    "-t","5","-c:v","libx264","-preset","ultrafast","-c:a","pcm_s16le",path]);
            var mediaA=await MediaInfo.ProbeAsync(a,localOnly:true);var mediaB=await MediaInfo.ProbeAsync(b,localOnly:true);
            await NativeOverlayTests.Sta(async()=>
            {
                Assert.True(AppSettings.SaveDisabled);
                var window=new NativeWindow();
                const BindingFlags flags=BindingFlags.Instance|BindingFlags.NonPublic;
                void Set(string name,object? value)=>typeof(NativeWindow).GetField(name,flags)!.SetValue(window,value);
                object? Get(string name)=>typeof(NativeWindow).GetField(name,flags)!.GetValue(window);
                object? Call(string name,params object?[] args)=>typeof(NativeWindow).GetMethod(name,flags)!.Invoke(window,args);
                var first=new ClipDto("fixture-a","A","Short game","2026-11-30T00:00:00Z",5,100,false,false,[],null);
                var second=new ClipDto("fixture-b",new string('W',80),"Longer game and resolution","2026-11-30T00:00:00Z",5,100,false,false,[],null);
                var view=new WatchView();
                var content=(ContentControl)window.FindName("OtherWorkspace");
                var header=(FrameworkElement)window.FindName("MediaHeader");
                var root=(Grid)window.Content;
                void Layout(double width=1440){root.Measure(new Size(width,900));root.Arrange(new Rect(0,0,width,900));root.UpdateLayout();}
                async Task Until(Func<bool> condition,string label)
                {
                    var limit=DateTime.UtcNow.AddSeconds(5);
                    while(DateTime.UtcNow<limit){if(condition())return;await Task.Delay(10);}
                    Assert.Fail(label);
                }
                async Task<(PlaybackController Controller,MpvPlaybackEngine Engine,CancellationToken Life)> Open(ClipDto clip,string path,MediaInfo media)
                {
                    Set("activeClip",clip);Set("info",EditorExportService.Describe(media));
                    var life=new CancellationTokenSource();Set("mediaLife",life);
                    var engine=new MpvPlaybackEngine(SharedReplayPlaybackSafetyTests.Headless());
                    var player=new PlaybackController(()=>engine,(_,_)=>Task.FromResult(new PlaybackSource(path,null,null,PlaybackAudioPlan.FromMedia(media))),new NativeSurfaceState(),new Geometry(),action=>window.Dispatcher.BeginInvoke(action));
                    Set("player",player);await player.OpenAsync(clip.Id,life.Token);
                    await Until(()=>player.State(clip.Id).Status==PlaybackStateDto.Ready,"decoder ready "+clip.Id);
                    Set("playback",player.State(clip.Id));Call("BuildMediaHeader");Call("BuildWatchQueue",clip);Call("UpdatePlayback");
                    return(player,engine,life.Token);
                }
                using var presentation=new System.Windows.Interop.HwndSource(new System.Windows.Interop.HwndSourceParameters("Detached editor key fixture"){Width=1,Height=1,WindowStyle=unchecked((int)0x80000000)});
                KeyEventArgs Space(DependencyObject source)
                {
                    var args=new KeyEventArgs(Keyboard.PrimaryDevice,presentation,Environment.TickCount,Key.Space){RoutedEvent=Keyboard.PreviewKeyDownEvent,Source=source};
                    window.RaiseEvent(args);return args;
                }
                try
                {
                    Set("watch",view);Set("mode","Watch");Set("page","Player");Set("clips",new[]{first,second});
                    content.Content=view;content.Visibility=Visibility.Visible;((FrameworkElement)window.FindName("GalleryList")).Visibility=Visibility.Collapsed;
                    Call("ShowMediaHeader",true);
                    // Production queue construction with generated DTOs and no thumbnail URLs.
                    Call("BuildWatchQueue",first);
                    Assert.Equal(14,view.Details.Children.Count);
                    Assert.All(view.Details.Children.OfType<TextBlock>().Where((_,i)=>i%2==1),t=>Assert.False(string.IsNullOrWhiteSpace(t.Text)));
                    view.Requested+=typeof(NativeWindow).GetMethod("OnMediaRequest",flags)!.CreateDelegate<Action<string,double?>>(window);
                    var old=await Open(first,a,mediaA);Layout();
                    var title=Find<Button>(header,"ClipTitle");var share=Find<Button>(header,"ShareClip");
                    var back=Find<Button>(header,"Backtolibrary");
                    var selector=(ContentControl)window.FindName("MediaModes");var selectorContent=selector.Content;
                    var videoSlot=view.VideoSlot;var queue=view.Queue;var details=view.Details;
                    var rows=queue.Items.Cast<object>().ToArray();
                    Call("UpdateClipFacts");Layout();
                    var factRows=details.Children.Cast<UIElement>().ToArray();
                    double queueTop=queue.TransformToAncestor(view).Transform(new Point(0,0)).Y;
                    var keys=details.Children.OfType<TextBlock>().Where((_,i)=>i%2==0).Select(t=>t.Text).ToArray();
                    view.SetDetails(keys.Select(k=>(k,"—")));Layout();
                    Assert.Equal(queueTop,queue.TransformToAncestor(view).Transform(new Point(0,0)).Y,1);
                    Call("UpdateClipFacts");Layout();
                    Assert.Equal(factRows,details.Children.Cast<UIElement>().ToArray());
                    Assert.Equal(queueTop,queue.TransformToAncestor(view).Transform(new Point(0,0)).Y,1);
                    Assert.True(Space(share).Handled);
                    await Until(()=>old.Engine.Get("pause")=="no"&&double.TryParse(old.Engine.Get("time-pos"),System.Globalization.NumberStyles.Float,System.Globalization.CultureInfo.InvariantCulture,out var t)&&t>.1,"actual playback after focused button Space");
                    Assert.True(Space(back).Handled);await Until(()=>old.Engine.Get("pause")=="yes","pause after second Space");
                    Assert.False(Space(new TextBox()).Handled);Assert.False(Space(new ComboBox()).Handled);
                    Set("modalDepth",1);Assert.False(Space(share).Handled);Set("modalDepth",0);
                    Assert.Equal("yes",old.Engine.Get("pause"));

                    var info=EditorExportService.Describe(mediaA);
                    using var edit=new NativeEditView(info,new EditSelection([new(0,info.Duration)],null,info.Tracks.Select(t=>new EditTrack(t.Index,1)).ToArray(),"mp4","high",null),null!,"fixture",default);
                    Set("edit",edit);
                    await (Task)Call("ChangeModeAsync","Quick Edit")!;Layout();
                    Assert.Equal("Quick Edit",Get("mode"));Assert.True(edit.PreviewingEdits);
                    // Use actual header/menu composition, not a second export UI.
                    string savedExport=AppSettings.Current.NativeDefaultExportAction;
                    try
                    {
                        AppSettings.Current.NativeDefaultExportAction=AppSettings.NewClipExport;
                        Call("BuildMediaHeader");Layout();
                        var export=Find<Button>(header,"ExportClip");
                        Assert.Equal("Export as new",AutomationProperties.GetName(export));
                        var menu=window.BuildExportMenuItems().OfType<MenuItem>().ToArray();
                        var newItem=menu.Single(m=>AutomationProperties.GetAutomationId(m)=="SaveExportNew");
                        Assert.Contains(Descendants<TextBlock>((DependencyObject)newItem.Header),t=>t.Text.StartsWith("Default"));
                        Assert.Contains(menu,m=>AutomationProperties.GetAutomationId(m)=="ExportToFile");
                        Assert.Same(share,Find<Button>(header,"ShareClip"));
                        Assert.NotSame(share.Style,export.Style);
                        Assert.True(export.TransformToAncestor(header).Transform(new Point()).X>=share.TransformToAncestor(header).Transform(new Point()).X+share.ActualWidth);
                        AppSettings.Current.NativeDefaultExportAction=AppSettings.ReplaceOriginalExport;
                        Call("BuildMediaHeader");Layout();Assert.Same(export,Find<Button>(header,"ExportClip"));
                        Assert.Equal("Replace original",AutomationProperties.GetName(export));
                        menu=window.BuildExportMenuItems().OfType<MenuItem>().ToArray();
                        var replace=menu.Single(m=>AutomationProperties.GetAutomationId(m)=="ReplaceClip");
                        Assert.Contains(Descendants<TextBlock>((DependencyObject)replace.Header),t=>t.Text.StartsWith("Default"));
                        // The real replacement action requires an explicit confirmation.
                        Set("recoveryReady",true);
                        var confirmation=(Task)Call("QueueReplaceAsync")!;Layout();
                        Assert.False(confirmation.IsCompleted);
                        var overlay=Assert.IsType<NativeOverlaySession>(Get("activeOverlay"));
                        Assert.False(overlay.RequestDismiss(true));
                        Find<Button>(root,"CancelOperation").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                        await confirmation.WaitAsync(TimeSpan.FromSeconds(5));
                        Assert.Equal(first.Id,old.Controller.ActiveId);
                        Assert.Same(edit,Get("edit"));Assert.NotNull(Get("player"));
                        Assert.Contains(window.BuildShareMenuItems(AppSettings.Current).OfType<MenuItem>(),m=>AutomationProperties.GetAutomationId(m)=="ShareSavedOriginal");
                    }
                    finally{AppSettings.Current.NativeDefaultExportAction=savedExport;Call("BuildMediaHeader");}
                    var decoder=old.Controller.NativeDecoderIdentity;
                    Assert.Equal(decoder,((PlaybackController)Get("player")!).NativeDecoderIdentity);
                    var cropDone=(Button)view.FindName("CropDone");
                    Assert.True(edit.SetCrop(new EditCrop(40,20,160,120)));
                    Call("ApplyEditPreview");
                    await Until(()=>old.Controller.VideoOutputSize()==(160,120),"Quick cropped output");
                    Call("StartVideoCrop");Layout();
                    Assert.Equal(Visibility.Visible,cropDone.Visibility);
                    await Until(()=>old.Controller.VideoOutputSize()==(320,240),"Quick source overlay mode");
                    var crop=Assert.IsType<QuickClip.Controls.CropController>(Get("videoCrop"));
                    // Detached source-space gesture; no real HWND/physical input.
                    crop.SetOsd(320,240,0,0,0,0);
                    Assert.NotNull(crop.BuildOverlay());
                    crop.MouseDown(120,80);crop.MouseMove(140,100);
                    Assert.True(crop.DragChanged);Call("EndVideoCropDrag",true);
                    Assert.Equal(new EditCrop(60,40,160,120),edit.Selection.Crop);
                    Call("FinishVideoCrop",true);Layout();
                    Assert.Equal(Visibility.Collapsed,cropDone.Visibility);
                    await Until(()=>old.Controller.VideoOutputSize()==(160,120),"Quick committed crop restored");
                    Assert.Contains("160:120:60:40",old.Engine.Get("vf"));
                    Assert.Equal(decoder,old.Controller.NativeDecoderIdentity);
                    foreach(double speed in new[]{.5,2d,1d})
                    {
                        string id="QuickPlaybackSpeed:"+speed.ToString(System.Globalization.CultureInfo.InvariantCulture);
                        Find<RadioButton>(view,id).IsChecked=true;
                        Assert.Equal(speed,old.Controller.Speed,3);
                        Assert.Equal(speed,double.Parse(old.Engine.Get("speed")!,System.Globalization.CultureInfo.InvariantCulture),3);
                    }
                    view.SetMode("Advanced",edit,false);Set("mode","Advanced");Layout();
                    Find<RadioButton>(view,"PlaybackSpeed:2").IsChecked=true;Assert.Equal(2,old.Controller.Speed,3);
                    view.SetMode("Quick Edit",edit,false);Set("mode","Quick Edit");Layout();Assert.True(Find<RadioButton>(view,"QuickPlaybackSpeed:2").IsChecked);
                    await (Task)Call("ChangeModeAsync","Watch")!;Layout();
                    var trim=Find<Button>(view,"Playbackquick");Assert.Equal(Visibility.Visible,trim.Visibility);
                    view.SetFullscreen(true);Layout();Assert.Equal(Visibility.Collapsed,trim.Visibility);
                    view.SetFullscreen(false);Layout();Assert.Equal(Visibility.Visible,trim.Visibility);
                    await (Task)Call("ChangeModeAsync","Advanced")!;Layout();
                    Assert.Equal("Advanced",Get("mode"));Assert.True(edit.PreviewingEdits);
                    Assert.Equal(new EditCrop(60,40,160,120),edit.Selection.Crop);
                    edit.SelectTab("Crop");Layout();
                    edit.EditVideoCrop+=()=>Call("StartVideoCrop");
                    Find<Button>(edit.Inspector,"AdvancedVideoCrop").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    await Until(()=>old.Controller.VideoOutputSize()==(320,240),"Advanced source overlay mode");
                    crop=Assert.IsType<QuickClip.Controls.CropController>(Get("videoCrop"));
                    crop.SetOsd(320,240,0,0,0,0);Call("ToggleVideoCropLock");
                    crop.MouseDown(220,160);crop.MouseMove(180,130);Assert.True(crop.DragChanged);
                    Call("EndVideoCropDrag",true);
                    var resized=Assert.IsType<EditCrop>(edit.Selection.Crop);
                    Assert.True(resized.W<160&&resized.H<120);
                    Assert.InRange((double)resized.W/resized.H,1.28,1.39);
                    Call("FinishVideoCrop",true);
                    await Until(()=>old.Controller.VideoOutputSize()==(resized.W,resized.H),"Advanced committed crop restored");
                    Assert.Equal(decoder,old.Controller.NativeDecoderIdentity);
                    edit.Undo();Assert.Equal(new EditCrop(60,40,160,120),edit.Selection.Crop);
                    edit.Redo();Assert.Equal(resized,edit.Selection.Crop);
                    await (Task)Call("ChangeModeAsync","Watch")!;Layout();
                    await Until(()=>old.Controller.VideoOutputSize()==(320,240),"Watch restores original video");

                    await (Task)Call("DisposeMediaAsync",true)!;
                    Assert.True(old.Life.IsCancellationRequested);Assert.Null(old.Controller.ActiveId);Assert.Null(Get("player"));
                    Assert.Same(view,content.Content);Assert.Same(view,Get("watch"));Assert.Same(videoSlot,view.VideoSlot);
                    Assert.Same(queue,view.Queue);Assert.Same(details,view.Details);Assert.Same(selectorContent,selector.Content);
                    Assert.Equal(Visibility.Visible,header.Visibility);Assert.Same(title,Find<Button>(header,"ClipTitle"));
                    Assert.Same(share,Find<Button>(header,"ShareClip"));Assert.Equal(rows,queue.Items.Cast<object>().ToArray());

                    Assert.Equal(factRows,details.Children.Cast<UIElement>().ToArray());
                    Assert.All(details.Children.OfType<TextBlock>().Where((_,i)=>i%2==1),t=>Assert.Equal("\u2014",t.Text));
                    var next=await Open(second,b,mediaB);Call("UpdateClipFacts");Layout();
                    Assert.Same(title,Find<Button>(header,"ClipTitle"));Assert.Equal(second.Title,AutomationProperties.GetName(title));
                    Assert.Same(share,Find<Button>(header,"ShareClip"));Assert.Same(selectorContent,selector.Content);
                    Assert.Equal(rows,queue.Items.Cast<object>().ToArray());Assert.Same(rows[1],queue.SelectedItem);
                    Assert.Equal(factRows,details.Children.Cast<UIElement>().ToArray());Assert.Equal(second.Game,((TextBlock)details.Children[1]).Text);
                    Assert.Equal(1,next.Controller.Speed,3);
                    var selected=Assert.IsAssignableFrom<FrameworkElement>(selector.Content);
                    var bounds=selected.TransformToAncestor(header).TransformBounds(new Rect(selected.RenderSize));
                    Assert.InRange(Math.Abs(bounds.Left+bounds.Width/2-header.ActualWidth/2),0,1.1);
                    Assert.Equal("yes",next.Engine.Get("pause"));Assert.True(Space(share).Handled);
                    await Until(()=>next.Engine.Get("pause")=="no","new source playback");
                    Assert.Equal(second.Id,next.Controller.ActiveId);
                    var updated=new WebAnnotation("revision","Renamed clip","Updated game",true,["fixture"],[new WebBookmark(null,1,"Moment")]);
                    Call("ApplyAnnotation",second,updated);Layout();
                    Assert.Same(rows[1],queue.SelectedItem);
                    Assert.Equal(rows,queue.Items.Cast<object>().ToArray());
                    Assert.Equal("Renamed clip",((ClipDto)((ListBoxItem)rows[1]).Tag).Title);
                    Assert.Equal("Renamed clip",AutomationProperties.GetName((ListBoxItem)rows[1]));
                    Assert.Contains(Descendants<TextBlock>((ListBoxItem)rows[1]),t=>t.Text=="Renamed clip");
                    Assert.Equal("Updated game",((TextBlock)details.Children[1]).Text);
                    Assert.Equal(queueTop,queue.TransformToAncestor(view).Transform(new Point(0,0)).Y,1);
                }
                finally
                {
                    Set("modalDepth",0);
                    await (Task)Call("DisposeMediaAsync",false)!;
                    Call("DisposeWindow");
                }
            });
        }
        finally{Directory.Delete(dir,true);}
    }
}
