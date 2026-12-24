using System.Collections.Concurrent;
using Muninn.Media;
using Muninn.Web;

namespace Muninn.Tests;

[Collection("media")]
public sealed class NativeEditorScopeMediaTests(MediaFixture media)
{
    private sealed class Geometry : ISurfaceGeometry
    {
        public bool TryMap(PlaybackLayoutRequest layout,out DeviceRect rect){rect=default;return false;}
    }

    [Theory]
    [InlineData(96,1,1,true)]
    [InlineData(120,1.25,1.25,true)]
    [InlineData(144,1.5,1.5,true)]
    [InlineData(192,2,2,true)]
    [InlineData(144,1,1,false)]
    [InlineData(96,1.5,1.5,false)]
    [InlineData(120,1.25,1,false)]
    [InlineData(0,1,1,false)]
    public void Native_dpi_mismatch_does_not_admit_stale_coordinate_space(uint dpi,double x,double y,bool allowed)
        =>Assert.Equal(allowed,Muninn.NativeUi.NativeWindow.MediaDpiMatches(dpi,x,y));

    [Theory]
    [InlineData("""{"w":1280,"h":720,"dw":640,"dh":360,"crop-x":160,"crop-y":90,"crop-w":640,"crop-h":360}""",160,90,640,360)]
    [InlineData("""{"w":640,"h":360,"dw":853,"dh":360,"crop-x":0,"crop-y":0,"crop-w":640,"crop-h":360}""",0,0,640,360)]
    [InlineData("""{"w":1280,"h":720,"dw":1280,"dh":720}""",0,0,1280,720)]
    public void Visible_sample_region_uses_decoder_metadata_not_texture_or_display_aspect(string json,int x,int y,int w,int h)
        =>Assert.Equal(new DeviceRect(x,y,w,h),PlaybackController.ParseVideoOutput(json));

    [Theory]
    [InlineData(null)]
    [InlineData("not-json")]
    [InlineData("""{"w":1280,"h":720,"crop-w":640}""")]
    [InlineData("""{"w":1280,"h":720,"crop-x":800,"crop-y":0,"crop-w":640,"crop-h":360}""")]
    [InlineData("""{"w":1280,"h":720,"crop-x":-1,"crop-y":0,"crop-w":640,"crop-h":360}""")]
    [InlineData("""{"w":1280,"h":720,"crop-x":0,"crop-y":0,"crop-w":0,"crop-h":360}""")]
    public void Invalid_or_partial_output_metadata_fails_closed(string? json)
        =>Assert.Null(PlaybackController.ParseVideoOutput(json));

    [Fact]
    public async Task Discord_audio_tail_does_not_reject_first_part_trim_or_manual_framing()
    {
        const string id = "discord-tail";
        string clip = media.Out("hevc-audio-tail.mp4");
        await MediaFixture.Run([
            "-f", "lavfi", "-i", "testsrc2=s=320x180:r=60:d=2",
            "-itsoffset", "0.042667", "-f", "lavfi", "-i", "anullsrc=r=48000:cl=stereo:d=1.973",
            "-map", "0:v:0", "-map", "1:a:0", "-map", "1:a:0", "-map", "1:a:0", "-map", "1:a:0",
            "-c:v", "libx265", "-preset", "ultrafast", "-x265-params", "pools=2:log-level=error",
            "-c:a", "aac", "-movflags", "faststart", "-video_track_timescale", "16000", "-movie_timescale", "48000", clip,
        ]);
        var source = await MediaInfo.ProbeAsync(clip, default, localOnly: true);
        var engine = new MpvPlaybackEngine(SharedReplayPlaybackSafetyTests.Headless());
        var queue = new ConcurrentQueue<Action>();
        using var player = new PlaybackController(() => engine, (_, _) =>
            Task.FromResult(new PlaybackSource(clip, null, null, PlaybackAudioPlan.FromMedia(source))),
            new NativeSurfaceState(), new Geometry(), queue.Enqueue);
        await player.OpenAsync(id, default);
        async Task Until(Func<bool> predicate)
        {
            var deadline = DateTime.UtcNow.AddSeconds(8);
            while (DateTime.UtcNow < deadline)
            {
                while (queue.TryDequeue(out var action)) action();
                if (predicate()) return;
                await Task.Delay(10);
            }
            Assert.Fail("The test player did not settle.");
        }

        await Until(() => player.State(id).Status == PlaybackStateDto.Ready);
        double decoderDuration = Assert.IsType<double>(player.State(id).DurationSeconds);
        Assert.InRange(source.Duration - decoderDuration, .010, .020);
        var full = new MediaRange(0, source.Duration);
        var firstPart = new MediaRange(.2, source.Duration);
        player.SetNativeScope(id, full, false, source.Duration);
        player.SetNativeScope(id, firstPart with { End = 1.5 }, false, source.Duration);
        player.SetNativeScope(id, firstPart, true, source.Duration);
        var parts = EditorParts.FromLegacy([firstPart], null);
        parts.Parts[0] = parts.Selected with { Framing = new(new(1.5)) };
        var selection = new EditSelection([firstPart], null, [], "mp4", "high", null) { NativeParts = parts };
        Assert.Throws<BridgeException>(() => player.ApplyEdit(id, selection));
        player.ApplyEdit(id, selection, constrainRanges: false);
        Assert.Contains("lavfi", engine.Get("vf"));
        Assert.Equal(source.Duration, selection.NativeParts.Selected.Range.End);
        player.Command(new(id, PlaybackAction.Play, null));
        await Until(() => engine.Get("pause") == "no");
        Assert.Equal(decoderDuration, double.Parse(engine.Get("ab-loop-b")!, System.Globalization.CultureInfo.InvariantCulture), 5);
    }

    [Fact]
    public async Task Actual_scope_stops_without_dispatcher_and_allows_paused_source_seek()
    {
        const string id="native-end";
        var source=await MediaInfo.ProbeAsync(media.TwoTracks,default,localOnly:true);
        var engine=new MpvPlaybackEngine(SharedReplayPlaybackSafetyTests.Headless());
        var queue=new ConcurrentQueue<Action>();
        using var player=new PlaybackController(()=>engine,(_,_)=>Task.FromResult(new PlaybackSource(media.TwoTracks,null,null,PlaybackAudioPlan.FromMedia(source))),new NativeSurfaceState(),new Geometry(),queue.Enqueue);
        await player.OpenAsync(id,default);
        async Task Until(Func<bool> test,bool pump=true)
        {
            var deadline=DateTime.UtcNow.AddSeconds(8);
            while(DateTime.UtcNow<deadline)
            {
                if(pump)while(queue.TryDequeue(out var a))a();
                if(test())return;await Task.Delay(10);
            }
            Assert.Fail($"Decoder end test timed out: position={engine.Get("time-pos")}, pause={engine.Get("pause")}, eof={engine.Get("eof-reached")}, end={engine.Get("options/end")}");
        }
        await Until(()=>player.State(id).Status==PlaybackStateDto.Ready);
        player.SetNativeScope(id,new(.2,1.35),false);
        player.Command(new(id,PlaybackAction.Speed,4));
        player.Command(new(id,PlaybackAction.Play,null));
        await Until(()=>engine.Get("eof-reached")=="yes"&&engine.Get("pause")=="yes",pump:false);
        Assert.InRange(double.Parse(engine.Get("time-pos")!,System.Globalization.CultureInfo.InvariantCulture),1.20,1.40);
        while(queue.TryDequeue(out var a))a();
        await Until(()=>player.State(id).Status==PlaybackStateDto.Ended);
        Assert.Equal(1.35,player.NativeStoppedScopeEnd);
        Assert.True(player.State(id).Paused);
        player.Command(new(id,PlaybackAction.Seek,4.5));
        await Until(()=>engine.Get("seeking")=="no"&&Math.Abs(double.Parse(engine.Get("time-pos")!,System.Globalization.CultureInfo.InvariantCulture)-4.5)<.09);
        Assert.Null(player.NativeStoppedScopeEnd);
        player.Command(new(id,PlaybackAction.Speed,1));
        player.Command(new(id,PlaybackAction.Play,null));
        await Until(()=>engine.Get("pause")=="no"&&double.Parse(engine.Get("time-pos")!,System.Globalization.CultureInfo.InvariantCulture) is >.2 and <1);
        player.Command(new(id,PlaybackAction.Pause,null));
    }

    [Fact]
    public async Task Paused_decoder_reapplies_moved_crop_after_source_overlay_without_recreation()
    {
        const string id="crop-overlay";
        var source=await MediaInfo.ProbeAsync(media.TwoTracks,default,localOnly:true);
        var engine=new MpvPlaybackEngine(SharedReplayPlaybackSafetyTests.Headless());
        var queue=new ConcurrentQueue<Action>();
        using var player=new PlaybackController(()=>engine,(_,_)=>Task.FromResult(new PlaybackSource(media.TwoTracks,null,null,PlaybackAudioPlan.FromMedia(source))),new NativeSurfaceState(),new Geometry(),queue.Enqueue);
        async Task Until(Func<bool> test,string label)
        {
            var deadline=DateTime.UtcNow.AddSeconds(8);
            while(DateTime.UtcNow<deadline)
            {
                while(queue.TryDequeue(out var action))action();
                if(test())return;await Task.Delay(10);
            }
            Assert.Fail($"{label}: output={player.VideoOutputSize()}, vf={engine.Get("vf")}, hwdec={engine.Get("hwdec-current")}, time={engine.Get("time-pos")}, pause={engine.Get("pause")}");
        }
        await player.OpenAsync(id,default);
        await Until(()=>player.State(id).Status==PlaybackStateDto.Ready,"ready");
        var range=new MediaRange(0,2);
        var tracks=source.EditableAudio.Select(t=>new EditTrack(t.Index,1)).ToArray();
        var original=new EditSelection([range],new(0,0,320,180),tracks,"mp4","high",null);
        player.SetNativeScope(id,range,false);
        player.ApplyEdit(id,original,constrainRanges:false);
        await Until(()=>player.VideoOutputSize()==(320,180),"initial crop");
        player.ApplyEdit(id,original with{Crop=null},constrainRanges:false);
        await Until(()=>player.VideoOutputSize()==(source.Video!.Width,source.Video.Height),"overlay source restored");
        var moved=original with{Crop=new(80,40,320,180)};
        player.ApplyEdit(id,moved with{Crop=null},constrainRanges:false);
        player.ApplyEdit(id,moved,constrainRanges:false);
        await Until(()=>player.VideoOutputSize()==(320,180),"moved crop output");
        Assert.Contains("320:180:80:40",engine.Get("vf"));
        Assert.True(player.State(id).Paused);
        Assert.InRange(player.State(id).PositionSeconds!.Value,0,.1);
    }

    [Fact]
    public async Task ED04_Source_preview_reapply_preserves_viewport_until_actual_crop_change_or_reset()
    {
        const string id="ed04-viewport";
        var source=await MediaInfo.ProbeAsync(media.TwoTracks,default,localOnly:true);
        var engine=new MpvPlaybackEngine(SharedReplayPlaybackSafetyTests.Headless());
        var queue=new ConcurrentQueue<Action>();
        var surface=new NativeSurfaceState();
        using var player=new PlaybackController(()=>engine,(_,_)=>Task.FromResult(new PlaybackSource(media.TwoTracks,null,null,PlaybackAudioPlan.FromMedia(source))),surface,new Geometry(),queue.Enqueue);
        async Task Until(Func<bool> test,string label)
        {
            var deadline=DateTime.UtcNow.AddSeconds(8);
            while(DateTime.UtcNow<deadline){while(queue.TryDequeue(out var a))a();if(test())return;await Task.Delay(10);}
            Assert.Fail(label+": "+player.VideoOutputSize()+" "+engine.Get("vf"));
        }
        await player.OpenAsync(id,default);
        await Until(()=>player.State(id).Status==PlaybackStateDto.Ready,"ready");
        surface.ApplyLayout(new DeviceRect(0,0,640,360),[]);
        player.ZoomAt(400,160,240);
        Assert.True(player.BeginPan(320,180));player.MovePan(350,190);player.EndPan();
        var before=player.ViewportState;
        Assert.True(before.Percent>100);Assert.True(before.OffCenter);
        string? zoom=engine.Get("video-zoom"),pan=engine.Get("video-pan-x");
        var identity=player.NativeDecoderIdentity;
        player.ApplyEdit(id,null,constrainRanges:false);
        Assert.Equal(before,player.ViewportState);Assert.Equal(zoom,engine.Get("video-zoom"));Assert.Equal(pan,engine.Get("video-pan-x"));
        var edit=new EditSelection([new(0,source.Duration)],new(80,40,320,180),source.EditableAudio.Select(t=>new EditTrack(t.Index,1)).ToArray(),"mp4","high",null);
        player.ApplyEdit(id,edit,constrainRanges:false);
        await Until(()=>player.VideoOutputSize()==(320,180),"crop applied");
        Assert.Equal((100,false),player.ViewportState);
        Assert.Equal(identity,player.NativeDecoderIdentity);
        player.ApplyEdit(id,null,constrainRanges:false);
        await Until(()=>player.VideoOutputSize()==(source.Video!.Width,source.Video.Height),"source revealed");
        player.ZoomAt(320,180,120);Assert.True(player.ViewportState.Percent>100);
        player.ResetViewport(id);Assert.Equal((100,false),player.ViewportState);
        Assert.Equal(identity,player.NativeDecoderIdentity);
    }

    [Fact]
    public async Task W08_Switch_from_truncated_eof_and_play_immediately_preserves_new_scope_cursor()
    {
        const string id="scope-eof-switch";
        var source=await MediaInfo.ProbeAsync(media.TwoTracks,default,localOnly:true);
        var engine=new MpvPlaybackEngine(SharedReplayPlaybackSafetyTests.Headless());
        var queue=new ConcurrentQueue<Action>();
        using var player=new PlaybackController(()=>engine,(_,_)=>Task.FromResult(new PlaybackSource(media.TwoTracks,null,null,PlaybackAudioPlan.FromMedia(source))),new NativeSurfaceState(),new Geometry(),queue.Enqueue);
        void Pump(){while(queue.TryDequeue(out var action))action();}
        double At()=>double.TryParse(engine.Get("time-pos"),System.Globalization.NumberStyles.Float,System.Globalization.CultureInfo.InvariantCulture,out double p)?p:-1;
        async Task Until(Func<bool> predicate,string label,bool pump=true)
        {
            var deadline=DateTime.UtcNow.AddSeconds(8);
            while(DateTime.UtcNow<deadline)
            {
                if(pump)Pump();if(predicate())return;await Task.Delay(10);
            }
            Assert.Fail($"{label}: position={At()}, pause={engine.Get("pause")}, eof={engine.Get("eof-reached")}, seeking={engine.Get("seeking")}");
        }
        void Cmd(PlaybackAction action,double? value=null)=>player.Command(new(id,action,value));
        await player.OpenAsync(id,default);
        await Until(()=>player.State(id).Status==PlaybackStateDto.Ready,"ready");
        var first=new MediaRange(1,2.5);var second=new MediaRange(2,4);
        player.SetNativeScope(id,first,false);
        Cmd(PlaybackAction.Play);
        await Until(()=>engine.Get("eof-reached")=="yes"&&engine.Get("pause")=="yes","first endpoint",false);
        await Until(()=>player.State(id).Status==PlaybackStateDto.Ended,"first ended");
        Assert.Equal(first.End,player.NativeStoppedScopeEnd);
        double retained=At();Assert.InRange(retained,2.35,2.55);
        // No dispatcher pump or settlement wait between selection and Space.
        player.SetNativeScope(id,second,false);
        Cmd(PlaybackAction.Play);
        await Until(()=>engine.Get("seeking")=="no"&&engine.Get("pause")=="no","resume overlap",false);
        Assert.InRange(At(),retained-.08,3.0);
        await Until(()=>engine.Get("eof-reached")=="yes"&&engine.Get("pause")=="yes","second endpoint",false);
        await Until(()=>player.State(id).Status==PlaybackStateDto.Ended,"second ended");
        Assert.Equal(second.End,player.NativeStoppedScopeEnd);
        // The old frame can still be visible with seeking=no before mpv starts
        // the queued seek. Require a new decoder restart, never a target position.
        int restarts=0;
        engine.Restarted+=()=>Interlocked.Increment(ref restarts);
        Cmd(PlaybackAction.Seek,3.1);
        Cmd(PlaybackAction.Play);
        await Until(()=>Volatile.Read(ref restarts)>0&&engine.Get("seeking")=="no"&&engine.Get("pause")=="no","resume explicit interior seek",false);
        Assert.InRange(At(),3.02,3.65);
        await Until(()=>engine.Get("eof-reached")=="yes"&&engine.Get("pause")=="yes","second endpoint again",false);
        await Until(()=>player.State(id).Status==PlaybackStateDto.Ended,"second ended again");
        int beforeRestart=Volatile.Read(ref restarts);
        Cmd(PlaybackAction.Play);
        await Until(()=>Volatile.Read(ref restarts)>beforeRestart&&engine.Get("seeking")=="no"&&engine.Get("pause")=="no","restart second",false);
        Assert.InRange(At(),1.92,2.4);
        Cmd(PlaybackAction.Pause);
    }

    [Fact]
    public async Task Native_loop_is_decoder_owned_without_dispatcher_and_paused_seek_is_unconstrained()
    {
        const string id="native-loop-stall";
        var source=await MediaInfo.ProbeAsync(media.TwoTracks,default,localOnly:true);
        var engine=new MpvPlaybackEngine(SharedReplayPlaybackSafetyTests.Headless());
        var queue=new ConcurrentQueue<Action>();
        using var player=new PlaybackController(()=>engine,(_,_)=>Task.FromResult(new PlaybackSource(media.TwoTracks,null,null,PlaybackAudioPlan.FromMedia(source))),new NativeSurfaceState(),new Geometry(),queue.Enqueue);
        double At()=>double.TryParse(engine.Get("time-pos"),System.Globalization.NumberStyles.Float,System.Globalization.CultureInfo.InvariantCulture,out double p)?p:-1;
        async Task Until(Func<bool> predicate,string label,bool pump=false)
        {
            var deadline=DateTime.UtcNow.AddSeconds(8);
            while(DateTime.UtcNow<deadline)
            {
                if(pump)while(queue.TryDequeue(out var a))a();
                if(predicate())return;
                await Task.Delay(10);
            }
            Assert.Fail($"{label}: pos={At()}, pause={engine.Get("pause")}, eof={engine.Get("eof-reached")}, a={engine.Get("ab-loop-a")}, b={engine.Get("ab-loop-b")}");
        }
        void Cmd(PlaybackAction action,double? value=null)=>player.Command(new(id,action,value));
        await player.OpenAsync(id,default);
        await Until(()=>player.State(id).Status==PlaybackStateDto.Ready,"ready",true);
        var first=new MediaRange(1,2.5);
        player.SetNativeScope(id,first,true);
        Cmd(PlaybackAction.Seek,4.5);
        await Until(()=>engine.Get("seeking")=="no"&&Math.Abs(At()-4.5)<.09,"paused seek outside part");
        Cmd(PlaybackAction.Play);
        await Until(()=>engine.Get("seeking")=="no"&&At()>1.05&&At()<2.3,"start selected loop");
        await Until(()=>At()>2.15&&At()<2.5,"approach loop end");
        await Until(()=>At()>=1&&At()<1.8&&engine.Get("pause")=="no","decoder loops without dispatcher");
        var second=new MediaRange(3,4);
        player.SetNativeScope(id,second,true);
        await Until(()=>engine.Get("seeking")=="no"&&At()>3.05&&At()<3.85,"switch running scope");
        await Until(()=>At()>3.75&&At()<4,"approach new loop end");
        await Until(()=>At()>=3&&At()<3.6&&engine.Get("pause")=="no","new scope loops without dispatcher");
        Cmd(PlaybackAction.Pause);
        Cmd(PlaybackAction.Seek,.5);
        await Until(()=>engine.Get("seeking")=="no"&&Math.Abs(At()-.5)<.09,"paused seek outside switched scope");
        Assert.Null(player.NativeStoppedScopeEnd);
        player.SetNativeScope(id,second,false);
        Cmd(PlaybackAction.Play);
        await Until(()=>engine.Get("eof-reached")=="yes"&&engine.Get("pause")=="yes","non-looping endpoint");
        await Until(()=>player.State(id).Status==PlaybackStateDto.Ended,"logical ended",true);
        Assert.Equal(second.End,player.NativeStoppedScopeEnd);
        Cmd(PlaybackAction.Play);
        await Until(()=>engine.Get("seeking")=="no"&&At()>3.05&&At()<3.8,"restart same scope");
        Cmd(PlaybackAction.Pause);

        // Selected tail ends exactly at physical EOF; a full-file repeat would
        // incorrectly return to zero instead of the selected start.
        var tail=new MediaRange(source.Duration-1.5,source.Duration);
        player.SetNativeScope(id,tail,true);
        Cmd(PlaybackAction.Seek,tail.Start+.1);
        await Until(()=>engine.Get("seeking")=="no"&&Math.Abs(At()-(tail.Start+.1))<.09,"tail settled");
        Cmd(PlaybackAction.Play);
        await Until(()=>At()>tail.End-.4,"tail approaches EOF");
        await Until(()=>At()>=tail.Start&&At()<tail.Start+.7&&engine.Get("pause")=="no","tail loops to selected start without dispatcher");
        // Toggle Repeat off while playing, not after a manual pause.
        player.SetNativeScope(id,tail,false);
        await Until(()=>engine.Get("eof-reached")=="yes"&&engine.Get("pause")=="yes","tail ends after disabling repeat");
        await Until(()=>player.State(id).Status==PlaybackStateDto.Ended,"tail logical ended",true);
        Assert.Equal(tail.End,player.NativeStoppedScopeEnd);
        Cmd(PlaybackAction.Play);
        await Until(()=>engine.Get("seeking")=="no"&&At()>tail.Start&&At()<tail.Start+.8,"tail restarts selected scope");
        Cmd(PlaybackAction.Pause);


        player.SetNativeScope(id,new(0,source.Duration),true);
        Cmd(PlaybackAction.Seek,source.Duration-1);
        await Until(()=>engine.Get("seeking")=="no"&&Math.Abs(At()-(source.Duration-1))<.09,"full source near end");
        Cmd(PlaybackAction.Play);
        await Until(()=>At()>source.Duration-.4,"full source approaches end");
        await Until(()=>At()>=0&&At()<.8&&engine.Get("pause")=="no","full source loops without dispatcher");
        Cmd(PlaybackAction.Pause);
        player.SetNativeScope(id,null,false);
        Cmd(PlaybackAction.Seek,source.Duration-.7);
        await Until(()=>engine.Get("seeking")=="no"&&Math.Abs(At()-(source.Duration-.7))<.09,"watch near end");
        Cmd(PlaybackAction.Play);
        await Until(()=>engine.Get("eof-reached")=="yes"&&engine.Get("pause")=="yes","Watch does not inherit loop");
    }


    [Fact]
    public async Task Actual_decoder_stops_restarts_and_loops_current_scope_with_or_without_edit_preview()
    {
        const string id="scope-test";
        var source=await MediaInfo.ProbeAsync(media.TwoTracks,default,localOnly:true);
        var engine=new MpvPlaybackEngine(SharedReplayPlaybackSafetyTests.Headless());
        var queue=new ConcurrentQueue<Action>();
        using var player=new PlaybackController(()=>engine,(_,_)=>Task.FromResult(new PlaybackSource(media.TwoTracks,null,null,PlaybackAudioPlan.FromMedia(source))),new NativeSurfaceState(),new Geometry(),queue.Enqueue,()=>Environment.TickCount64);
        void Pump(){while(queue.TryDequeue(out var action))action();}
        async Task Until(Func<bool> predicate,string label)
        {
            var limit=DateTime.UtcNow.AddSeconds(12);
            while(DateTime.UtcNow<limit){Pump();if(predicate())return;await Task.Delay(10);}
            throw new TimeoutException($"{label}: pos={engine.Get("time-pos")}, pause={engine.Get("pause")}, eof={engine.Get("eof-reached")}, seeking={engine.Get("seeking")}");
        }
        void Cmd(PlaybackAction action,double? v=null)=>player.Command(new(id,action,v));
        double At()=>double.TryParse(engine.Get("time-pos"),System.Globalization.NumberStyles.Float,System.Globalization.CultureInfo.InvariantCulture,out double p)?p:-1;
        bool Settled(double p)=>engine.Get("seeking")=="no"&&Math.Abs(At()-p)<.09;
        bool Paused()=>engine.Get("pause")=="yes";
        await player.OpenAsync(id,default);
        await Until(()=>player.State(id).Status==PlaybackStateDto.Ready,"ready");
        var tracks=source.EditableAudio.Select(t=>new EditTrack(t.Index,.5)).ToArray();
        var first=new MediaRange(1,2.5);
        var second=new MediaRange(2,3.5);
        player.SetNativeScope(id,first,false);
        player.ApplyEdit(id,new EditSelection([first],new(0,0,320,180),tracks,"mp4","high",null),constrainRanges:false);
        await Until(()=>player.VideoOutputSize()==(320,180),"actual crop filter dimensions");
        Cmd(PlaybackAction.Play);
        await Until(()=>!Paused()&&At()>1.1&&At()<2.3,"first part playback");
        await Until(()=>Paused()&&Settled(2.5),"first part ends");
        Cmd(PlaybackAction.Play);
        await Until(()=>!Paused()&&At()>1.05&&At()<1.8,"restart first part");
        Cmd(PlaybackAction.Pause);
        player.ApplyEdit(id,null,constrainRanges:false);
        await Until(()=>player.VideoOutputSize()==(source.Video!.Width,source.Video.Height),"actual source restored dimensions");
        player.SetNativeScope(id,second,false);
        Cmd(PlaybackAction.Play);
        await Until(()=>!Paused()&&At()>2.05&&At()<3.3,"overlapping selected part");
        await Until(()=>Paused()&&Settled(3.5),"second part ends without preview");
        player.SetNativeScope(id,second,true);
        Cmd(PlaybackAction.Play);
        await Until(()=>!Paused()&&At()>3.15&&At()<3.5,"loop approaches boundary");
        await Until(()=>!Paused()&&At()>2&&At()<2.5,"loop returns to second start");
        Cmd(PlaybackAction.Pause);
        player.SetNativeScope(id,new(0,source.Duration),false);
        Cmd(PlaybackAction.Seek,5);
        await Until(()=>Settled(5),"full-source seek outside both parts");
        Cmd(PlaybackAction.Play);
        await Until(()=>player.State(id).Status==PlaybackStateDto.Ended,"source reaches EOF");
        Cmd(PlaybackAction.Play);
        await Until(()=>!Paused()&&At()>=0&&At()<.8,"restart entire source");
        Cmd(PlaybackAction.Pause);
        player.SetNativeScope(id,null,false);
        Cmd(PlaybackAction.Seek,4.5);
        await Until(()=>Settled(4.5),"watch full source");
    }
}
