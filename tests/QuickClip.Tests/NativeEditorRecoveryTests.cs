using System.Globalization;
using System.Reflection;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Threading;
using QuickClip.Gallery;
using QuickClip.Library;
using QuickClip.Media;
using QuickClip.NativeUi;
using QuickClip.Web;

namespace QuickClip.Tests;

[Collection("WPF controls")]
public sealed class NativeEditorRecoveryTests
{
    private const BindingFlags Private = BindingFlags.NonPublic | BindingFlags.Instance;

    // Control only decoder callbacks and storage completion. Source verification, probe,
    // native window, player controller, draft validation and revision checks are real.
    private sealed class Decoder(double duration) : IPlaybackEngine, IPlaybackScrubEngine
    {
        private IDisposable? reads;
        private readonly Dictionary<string,string> properties = new()
        {
            ["track-list/count"]="3", ["duration"]=duration.ToString(CultureInfo.InvariantCulture),
            ["time-pos"]="0", ["seeking"]="no",
            ["track-list/0/type"]="audio", ["track-list/0/id"]="1",
            ["track-list/1/type"]="audio", ["track-list/1/id"]="2",
            ["track-list/2/type"]="audio", ["track-list/2/id"]="3"
        };
        internal readonly List<double> Seeks = [];
        internal bool Disposed;
        public event Action<long,int>? Ready;
        public event Action? Restarted;
        public long Load(string input,IDisposable? pin,CancellationToken token)
        {
            reads=pin;
            return 1;
        }
        internal void Complete(int error=0)=>Ready?.Invoke(1,error);
        internal void Land(string position)
        {
            Set("seeking","no");Set("time-pos",position);Restarted?.Invoke();
        }
        public bool CommandAsync(params string[] args)=>Command(args);
        public bool Command(params string[] args)
        {
            if(args[0]=="seek")
            {
                Seeks.Add(double.Parse(args[1],CultureInfo.InvariantCulture));
                Set("seeking","yes");
            }
            return true;
        }
        public string? Get(string name)=>properties.GetValueOrDefault(name);
        public bool Set(string name,string value){properties[name]=value;return true;}
        internal int? StopThread;
        public void Stop(){StopThread??=Environment.CurrentManagedThreadId;reads?.Dispose();reads=null;}
        public void Dispose(){Stop();Disposed=true;}
    }

    private sealed class Fixture
    {
        internal readonly NativeWindow Window;
        internal readonly List<Decoder> Decoders=[];
        internal Decoder Engine=>Decoders[^1];
        internal readonly NativeLibrarySession.StandaloneMedia Source;
        internal string InputPath { get; }
        internal bool DenyNextRead;
        internal bool Headless;
        internal StoredClipDraft? Stored;
        internal Func<Task<StoredClipDraft?>>? Read;
        internal Func<Task>? Write;
        internal int Writes;
        internal Fixture(string path,double duration)
        {
            InputPath=path;
            var date=DateTimeOffset.UtcNow;
            var item=new ClipItem(new FileInfo(path),new ClipDetails(date,"Fixture","Generated"),new ClipHeader(duration,date));
            var pin=MediaSource.Capture(path);
            var library=new LibraryPageService(_=>Task.FromResult(new LibrarySnapshot([item],1)),()=>1,
                _=>pin,new SessionMediaRegistry(),()=>[Path.GetDirectoryName(path)!],
                probe:(p,ct)=>MediaInfo.ProbeAsync(p,ct,localOnly:true),isEligible:_=>{
                    if(!DenyNextRead)return true;
                    DenyNextRead=false;return false;
                });
            var editor=new WebEditorService(library,MediaJobs.Current);
            var drafts=new WebEditDraftService(library,editor,_=>Read?.Invoke()??Task.FromResult(Stored),
                async (_,previous,draft,token)=>{
                    token.ThrowIfCancellationRequested();
                    Writes++;
                    // Model an admitted commit that may finish after its caller stops waiting.
                    if(Write!=null)await Write();
                    if(Stored?.Payload!=previous)throw new LibraryConflictException("Fixture revision changed.");
                    Stored=draft==null?null:new(draft.Serialize(),draft);
                });
            Source=new(Assert.IsType<ClipDto>(library.Map(item)),library,editor,drafts);
            Window=new NativeWindow
            {
                PlaybackEngineFactory=_=>{
                    if(Headless)return new MpvPlaybackEngine(SharedReplayPlaybackSafetyTests.Headless());
                    var d=new Decoder(duration);Decoders.Add(d);return d;
                },
                DraftSaveTimeout=TimeSpan.FromSeconds(2)
            };
            _=new WindowInteropHelper(Window).EnsureHandle();
        }
        internal object? Get(string name)=>typeof(NativeWindow).GetField(name,Private)!.GetValue(Window);
        internal void Set(string name,object value)=>typeof(NativeWindow).GetField(name,Private)!.SetValue(Window,value);
        internal object? Call(string name,params object?[] args)=>typeof(NativeWindow).GetMethod(name,Private)!.Invoke(Window,args);
        internal Task Open(string mode)=>(Task)typeof(NativeWindow).GetMethods(Private)
            .Single(m=>m.Name=="OpenClipAsync"&&m.GetParameters().Length==4).Invoke(Window,[Source.Clip,mode,null,Source])!;
        internal NativeEditView Editor=>Assert.IsType<NativeEditView>(Get("edit"));
        internal PlaybackStateDto Playback=>Assert.IsType<PlaybackStateDto>(Get("playback"));
        internal async Task Ready()
        {
            Engine.Complete();
            await Dispatcher.Yield(DispatcherPriority.Background);
            Assert.Equal(PlaybackStateDto.Ready,Playback.Status);
        }
        internal async Task Cleanup()
        {
            if(Get("closed") is true)return;
            await (Task)Call("DisposeMediaAsync",false)!;
            Call("DisposeWindow");Window.Close();
        }
    }

    [Fact]
    public Task Empty_gallery_notifies_for_player_and_opens_editor_for_external_files() =>
        WithClip(async fixture=>{
            fixture.Call("Navigate","Player");
            Assert.True(fixture.Window.IsGallery);
            Assert.Equal(System.Windows.Visibility.Visible,fixture.Window.Toast.Visibility);
            Assert.Equal("Nothing to play",fixture.Window.ToastText.Text);
            fixture.Call("Navigate","Editor");
            await Dispatcher.Yield(DispatcherPriority.Background);
            Assert.Equal("Editor",fixture.Get("page"));
            Assert.Null(fixture.Get("activeClip"));
            var panel=Assert.IsType<System.Windows.Controls.StackPanel>(fixture.Window.OtherWorkspace.Content);
            var button=Assert.IsType<System.Windows.Controls.Button>(panel.Children[1]);
            Assert.Equal("OpenStandaloneFile",System.Windows.Automation.AutomationProperties.GetAutomationId(button));

            fixture.Set("libraryReady",true);
            await fixture.Window.OpenSelectedFileAsync(fixture.InputPath);
            Assert.NotNull(fixture.Get("activeClip"));
            Assert.Equal("Editor",fixture.Get("page"));
        });

    private static async Task WithClip(Func<Fixture,Task> test)
    {
        var root=Directory.CreateTempSubdirectory("ed-");
        string path=Path.Combine(root.FullName,"test.mkv");
        try
        {
            await MediaFixture.Run(["-f","lavfi","-i","testsrc2=size=320x240:rate=30",
                "-f","lavfi","-i","sine=frequency=400:sample_rate=48000",
                "-f","lavfi","-i","sine=frequency=800:sample_rate=48000",
                "-filter_complex","[1:a][2:a]amix=inputs=2[mix]","-t","4",
                "-map","0:v","-map","[mix]","-map","1:a","-map","2:a","-c:v","libx264","-preset","ultrafast",
                "-c:a","aac","-metadata:s:a:0","title=Muninn Full Mix","-metadata:s:a:1","title=Game","-metadata:s:a:2","title=Mic",path]);
            // The muxed duration includes AAC priming and can exceed the FFmpeg -t value.
            var media=await MediaInfo.ProbeAsync(path,localOnly:true);
            var before=File.ReadAllBytes(path);
            await NativeOverlayTests.Sta(async ()=>{
                Assert.True(AppSettings.SaveDisabled);
                Assert.False(NativeWindow.LiveRecorderAllowed);
                var fixture=new Fixture(path,media.Duration);
                try{await test(fixture);}
                finally{await fixture.Cleanup();}
            });
            Assert.Equal(before,File.ReadAllBytes(path));
        }
        finally{root.Delete(true);}
    }

    [Fact]
    public Task Rejected_source_reopens_through_verified_real_decoder_and_seeks()=>WithClip(async f=>{
        f.Headless=true;
        f.DenyNextRead=true;
        await f.Open("Watch");
        Assert.Equal(PlaybackStateDto.Failed,f.Playback.Status);
        await f.Window.OpenClipAsync(f.Source.Clip,"Watch");
        var player=Assert.IsType<PlaybackController>(f.Get("player"));
        using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(10));
        while(f.Playback.Status==PlaybackStateDto.Loading)await Task.Delay(20,timeout.Token);
        Assert.Equal(PlaybackStateDto.Ready,f.Playback.Status);
        f.Call("OnScrub",1.25d,true);
        while(f.Get("settleTarget")!=null)await Task.Delay(20,timeout.Token);
        Assert.True(player.TryReadSettledPosition(f.Source.Clip.Id,out double at));
        Assert.InRange(at,1.17,1.33);
        Assert.True(f.Playback.Paused);
    });

    [Fact]
    public Task Failed_then_stalled_decoder_can_reopen_same_clip_without_replacing_editor()=>WithClip(async f=>{
        await f.Open("Quick Edit");
        var editor=f.Editor;
        var crop=new EditCrop(8,8,160,120);
        Assert.True(editor.SetCrop(crop));
        var first=f.Engine;
        first.Complete(-1);
        await Dispatcher.Yield(DispatcherPriority.Background);
        Assert.Equal(PlaybackStateDto.Failed,f.Playback.Status);
        await f.Window.OpenClipAsync(f.Source.Clip,"Quick Edit");
        Assert.True(first.Disposed);
        var stalled=f.Engine;
        Assert.Equal(PlaybackStateDto.Loading,f.Playback.Status);
        f.Set("playbackLoadUntil",Environment.TickCount64-1);
        f.Call("UpdatePlayback");
        Assert.Equal(PlaybackStateDto.Failed,f.Playback.Status);
        stalled.Complete();
        await f.Window.OpenClipAsync(f.Source.Clip,"Quick Edit");
        Assert.True(stalled.Disposed);
        Assert.Equal(PlaybackStateDto.Loading,f.Playback.Status);
        await f.Ready();
        Assert.Same(editor,f.Editor);
        Assert.True(editor.CanUndo);
        Assert.Equal(crop,editor.Selection.Crop);
        Assert.Equal(2,editor.Selection.Tracks.Length);
        await f.Window.OpenClipAsync(f.Source.Clip,"Quick Edit");
        Assert.Equal(3,f.Decoders.Count);
    });

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public Task Failed_probe_or_draft_falls_back_to_watch_then_retries_on_same_player(bool probe)=>WithClip(async f=>{
        f.DenyNextRead=probe;
        if(!probe)f.Read=()=>throw new IOException("Fixture draft unavailable");
        await f.Open("Advanced");
        await f.Ready();
        Assert.Equal("Watch",f.Get("mode"));
        Assert.Null(f.Get("edit"));
        Assert.Equal(0,f.Writes);
        f.Read=null;
        await f.Window.OpenClipAsync(f.Source.Clip,"Advanced");
        Assert.Equal("Advanced",f.Get("mode"));
        Assert.Equal(2,f.Editor.Selection.Tracks.Length);
        Assert.Single(f.Decoders);
    });

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public Task Quit_interrupts_pending_draft_read_and_ignores_late_result(bool direct)=>WithClip(async f=>{
        if(!direct){await f.Open("Watch");await f.Ready();}
        var read=new TaskCompletionSource<StoredClipDraft?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var started=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        f.Read=()=>{started.TrySetResult();return read.Task;};
        var opening=f.Open("Quick Edit");
        await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.False(opening.IsCompleted);
        Assert.True(await f.Window.RequestCloseAsync().WaitAsync(TimeSpan.FromSeconds(4)));
        read.SetResult(null);
        await opening;
        await Dispatcher.Yield(DispatcherPriority.Background);
        Assert.Null(f.Get("edit"));Assert.Null(f.Get("player"));Assert.Null(f.Get("activeClip"));
        Assert.Equal(0,f.Writes);
    });

    [Fact]
    public Task Opening_editor_keeps_synchronous_draft_storage_off_the_dispatcher()=>WithClip(async f=>{
        bool? onDispatcher=null;
        f.Read=()=>{
            onDispatcher=f.Window.Dispatcher.CheckAccess();
            return Task.FromResult<StoredClipDraft?>(null);
        };
        await f.Open("Quick Edit");
        Assert.False(onDispatcher);
        Assert.NotNull(f.Editor);
        await f.Ready();
        var decoder=f.Engine;
        int uiThread=Environment.CurrentManagedThreadId;
        Assert.True(await (Task<bool>)f.Call("LeaveMediaAsync",false)!);
        Assert.True(decoder.Disposed);
        Assert.NotNull(decoder.StopThread);
        Assert.NotEqual(uiThread,decoder.StopThread.Value);
    });

    [Fact]
    public Task Expired_read_cannot_replace_the_editor_on_same_id_reentry()=>WithClip(async f=>{
        await f.Open("Watch");await f.Ready();
        var delayed=new TaskCompletionSource<StoredClipDraft?>(TaskCreationOptions.RunContinuationsAsynchronously);
        f.Read=()=>delayed.Task;
        var first=f.Open("Quick Edit");
        Assert.False(first.IsCompleted);
        Assert.IsAssignableFrom<CancellationTokenSource>(f.Get("mediaRead")).Cancel();
        await first;
        Assert.Equal("Watch",f.Get("mode"));
        Assert.Null(f.Get("edit"));
        Assert.True(await (Task<bool>)f.Call("LeaveMediaAsync",false)!);
        f.Read=null;
        await f.Open("Watch");await f.Ready();
        await f.Open("Quick Edit");
        var current=f.Editor;
        Assert.True(current.SetCrop(new(4,4,180,140)));
        delayed.SetResult(null);
        await Dispatcher.Yield(DispatcherPriority.Background);
        Assert.Same(current,f.Editor);
        Assert.Equal(new EditCrop(4,4,180,140),current.Selection.Crop);
        Assert.False(f.Get("transition") is true);
    });

    [Fact]
    public Task Reload_requires_consent_and_preserves_dirty_view_on_read_failure()=>WithClip(async f=>{
        await f.Open("Watch");await f.Ready();
        await f.Open("Quick Edit");
        var editor=f.Editor;
        Assert.True(editor.SetCrop(new(4,4,180,140)));
        Assert.Equal(new MediaRange(0,f.Playback.DurationSeconds!.Value),editor.SelectedRange);
        var selection=editor.Selection;
        async Task Reload(bool confirm)
        {
            var pending=(Task)f.Call("ReloadSavedEditsAsync")!;
            var overlay=Assert.IsType<NativeOverlaySession>(f.Get("activeOverlay"));
            if(confirm)overlay.Complete();else Assert.True(overlay.RequestDismiss(false));
            await pending;
        }
        await Reload(false);
        Assert.Same(selection,f.Editor.Selection);
        f.Read=()=>throw new IOException("Fixture read failed");
        await Reload(true);
        Assert.Same(editor,f.Editor);
        Assert.Same(selection,f.Editor.Selection);
        Assert.True(editor.IsEnabled);
        Assert.True(f.Get("draftDirty") is true);
        f.Read=null;
        await Reload(true);
        Assert.NotSame(editor,f.Editor);
        Assert.Null(f.Editor.Selection.Crop);
        Assert.False(f.Get("draftDirty") is true);
        Assert.Equal(0,f.Writes);
    });

    [Fact]
    public Task Failed_close_keeps_edits_until_retry_saves_the_latest_revision()=>WithClip(async f=>{
        await f.Open("Watch");await f.Ready();
        await f.Window.OpenClipAsync(f.Source.Clip,"Quick Edit");
        var editor=f.Editor;
        Assert.True(editor.SetCrop(new(8,8,160,120)));
        f.Write=()=>throw new IOException("Fixture write failed");
        Assert.False(await f.Window.RequestCloseAsync());
        Assert.Same(editor,f.Editor);
        Assert.True(f.Get("draftDirty") is true);
        Assert.Equal("Edits not saved",f.Get("draftWarning"));
        Assert.Null(f.Stored);
        var latest=new EditCrop(4,4,180,140);
        Assert.True(editor.SetCrop(latest));
        f.Write=null;
        Assert.True(await f.Window.RequestCloseAsync());
        Assert.Equal(2,f.Writes);
        var draft=await f.Source.Drafts.ReadAsync(f.Source.Clip.Id,default,native:true);
        Assert.Equal(latest,draft.Selection!.Crop);
        Assert.Equal(2,draft.Selection.Tracks.Length);
    });

    [Fact]
    public Task Stalled_precommit_read_cancels_and_allows_retry_without_a_late_write()=>WithClip(async f=>{
        await f.Open("Watch");await f.Ready();
        await f.Open("Quick Edit");
        var stalled=new TaskCompletionSource<StoredClipDraft?>(TaskCreationOptions.RunContinuationsAsynchronously);
        f.Read=()=>stalled.Task;
        Assert.True(f.Editor.SetCrop(new(8,8,160,120)));
        Assert.False(await (Task<bool>)f.Call("SaveDraftAsync")!);
        Assert.False(await ((Task<bool>)f.Get("saveTask")!).WaitAsync(TimeSpan.FromSeconds(4)));
        Assert.True(f.Get("draftDirty") is true);
        Assert.Equal(0,f.Writes);
        f.Read=null;
        Assert.True(await (Task<bool>)f.Call("SaveDraftAsync")!);
        stalled.SetResult(null);
        await Dispatcher.Yield(DispatcherPriority.Background);
        Assert.Equal(1,f.Writes);
        Assert.Null(f.Get("draftWarning"));
    });

    [Fact]
    public Task Pending_write_vetoes_close_without_duplicate_writers_and_drains_newer_edit()=>WithClip(async f=>{
        await f.Open("Watch");await f.Ready();
        await f.Window.OpenClipAsync(f.Source.Clip,"Advanced");
        var started=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        f.Write=()=>{started.TrySetResult();return release.Task;};
        var editor=f.Editor;
        Assert.True(editor.SetCrop(new(8,8,160,120)));
        var saving=(Task<bool>)f.Call("SaveDraftAsync")!;
        await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var latest=new EditCrop(2,2,200,140);
        Assert.True(editor.SetCrop(latest));
        try
        {
            Assert.False(await f.Window.RequestCloseAsync().WaitAsync(TimeSpan.FromSeconds(5)));
            Assert.False(await saving);
            Assert.Equal(1,f.Writes);
            Assert.Same(editor,f.Editor);
            Assert.Equal("Save pending",f.Get("draftWarning"));
            Assert.False(((Task)f.Get("saveTask")!).IsCompleted);
        }
        finally{release.TrySetResult();}
        Assert.True(await f.Window.RequestCloseAsync());
        Assert.Equal(2,f.Writes);
        var draft=await f.Source.Drafts.ReadAsync(f.Source.Clip.Id,default,native:true);
        Assert.Equal(latest,draft.Selection!.Crop);
    });

    [Fact]
    public Task Idle_miss_advances_latest_drag_and_late_verified_release_resumes_only_once()=>WithClip(async f=>{
        await f.Open("Watch");await f.Ready();
        var engine=f.Engine;
        f.Call("RunCommand",PlaybackAction.Play,null);
        f.Call("OnScrub",1d,false);f.Call("OnScrub",2d,false);
        Assert.Equal(new[]{1d},engine.Seeks);
        f.Set("scrubIssuedAt",Environment.TickCount64-700);
        f.Call("UpdatePlayback");
        Assert.Single(engine.Seeks); // An active decode must never be preempted by the poll.
        engine.Land("0.25");
        await Dispatcher.Yield(DispatcherPriority.Background);
        Assert.Equal(new[]{1d,2d},engine.Seeks);
        f.Set("transition",true);
        f.Call("OnMediaRequest","scrubEnd",3d);
        f.Set("transition",false);
        Assert.Equal(new[]{1d,2d,3d},engine.Seeks);
        Assert.Equal("yes",engine.Get("pause"));
        await Task.Delay(1750);
        f.Call("UpdatePlayback");
        Assert.Equal(3d,f.Get("settleTarget"));
        engine.Land("2.5");
        await Dispatcher.Yield(DispatcherPriority.Background);
        Assert.Equal("yes",engine.Get("pause"));
        engine.Land("3.01");
        await Dispatcher.Yield(DispatcherPriority.Background);
        Assert.Null(f.Get("settleTarget"));
        Assert.Equal("no",engine.Get("pause"));
        Assert.Equal(3,engine.Seeks.Count);

        f.Call("OnScrub",1d,true);
        engine.Land("1");
        f.Call("OnSeekRestarted");
        f.Call("RunCommand",PlaybackAction.Pause,null);
        await Dispatcher.Yield(DispatcherPriority.Background);
        Assert.Equal("yes",engine.Get("pause")); // Explicit pause wins over queued resume.
        f.Call("RunCommand",PlaybackAction.Play,null);
        f.Call("OnScrub",2d,true);
        f.Set("seekPendingUntil",Environment.TickCount64-1);
        f.Call("UpdatePlayback");
        Assert.Null(f.Get("settleTarget"));
        engine.Land("2");
        await Dispatcher.Yield(DispatcherPriority.Background);
        Assert.Equal("yes",engine.Get("pause"));
    });

    [Fact]
    public Task Lost_capture_and_programmatic_flush_emit_one_final_seek_per_lane()=>NativeOverlayTests.Sta(()=>{
        var model=new TimelineModel();
        model.SetDuration(4);
        model.SetRanges([new MediaRange(0,4)]);
        var ruler=new NativeTimeline(model);
        var lane=new NativeWaveformLane(model,0,"Game");
        var releases=new List<double>();
        void Track(double position,bool final){if(final)releases.Add(position);}
        ruler.Scrub+=Track;lane.Scrub+=Track;
        Assert.True(ruler.BeginPointerGesture(new Point(100,10),400,ModifierKeys.None));
        ruler.RaiseEvent(new MouseEventArgs(Mouse.PrimaryDevice,0){RoutedEvent=Mouse.LostMouseCaptureEvent});
        ruler.FlushGesture();
        Assert.False(ruler.Gesturing);
        // Simulate an already admitted drag on a detached lane, without taking physical capture.
        typeof(NativeWaveformLane).GetField("scrubbing",Private)!.SetValue(lane,true);
        model.SetPosition(2);
        lane.RaiseEvent(new MouseEventArgs(Mouse.PrimaryDevice,0){RoutedEvent=Mouse.LostMouseCaptureEvent});
        lane.FlushGesture();
        Assert.False(lane.Scrubbing);
        Assert.Equal(new[]{1d,2d},releases);
        return Task.CompletedTask;
    });
}
