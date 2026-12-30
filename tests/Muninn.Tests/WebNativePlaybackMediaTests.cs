using Muninn.Gallery;
using Muninn.Media;
using Muninn.Mpv;
using Muninn.Web;

namespace Muninn.Tests;

[Collection("media")]
public sealed class WebNativePlaybackMediaTests(MediaFixture media)
{
    [Fact]
    public async Task First_watch_uses_the_displayed_index_while_discovery_is_blocked_or_cancelled()
    {
        var file = new FileInfo(media.TwoTracks);
        var captured = new DateTimeOffset(file.CreationTimeUtc);
        var clip = new ClipItem(file, new ClipDetails(captured, "Fixture", "two tracks"), new ClipHeader(6, captured));
        var snapshot = new LibrarySnapshot([clip], 1);
        var registry = new SessionMediaRegistry();
        var startup = new LibraryPageService(_ => Task.FromResult(snapshot), () => 1,
            c => MediaSource.Capture(c.Path), registry, () => [media.Dir]);
        string id = (await startup.PageAsync(new(0, 10, "", true, false), 1, default)).Items.Single().Id;
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        using var scan = CancellationTokenSource.CreateLinkedTokenSource(timeout.Token);
        var discovered = new TaskCompletionSource<LibrarySnapshot>(TaskCreationOptions.RunContinuationsAsynchronously);
        int loads = 0;
        var library = new LibraryPageService(ct => { loads++; return discovered.Task.WaitAsync(ct); }, () => 1,
            c => MediaSource.Capture(c.Path), registry, () => [media.Dir],
            probe: (path, ct) => MediaInfo.ProbeAsync(path, ct, localOnly: true));
        library.RememberStartupGallery(snapshot, library.StorageEpoch);
        var refresh = library.SummaryAsync(scan.Token);
        var jobs = new MediaJobs(new MediaOwnership(), () => 1);
        try
        {
            Assert.Equal(1, loads);
            var inspection = new WatchInspection();
            var source = await library.OpenPlaybackAsync(id, timeout.Token, inspection);
            using var reads = source.Reads;
            Assert.Null(source.Error);
            Assert.False(refresh.IsCompleted);
            scan.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => refresh);
            var editor = new WebEditorService(library, jobs);
            Assert.True((await editor.InspectAsync(id, timeout.Token, inspection)).Duration > 0);
            Assert.Equal(1, loads);
            discovered.SetResult(new([], 1));
            await Assert.ThrowsAsync<BridgeException>(() => library.ResolveEditAsync(id, timeout.Token));
            await Assert.ThrowsAsync<BridgeException>(() => library.OpenPlaybackAsync(id, timeout.Token, new()));
            Assert.Equal(2, loads);
        }
        finally { scan.Cancel(); await jobs.StopAsync(); }
    }

    [Theory]
    [InlineData("policy")]
    [InlineData("epoch")]
    [InlineData("revision")]
    public async Task First_watch_rejects_expired_startup_indexes(string change)
    {
        var file = new FileInfo(media.TwoTracks);
        var captured = new DateTimeOffset(file.CreationTimeUtc);
        var clip = new ClipItem(file, new ClipDetails(captured, "Fixture", "cached"), new ClipHeader(6, captured));
        var registry = new SessionMediaRegistry();
        var snapshot = new LibrarySnapshot([clip], 1) { SourcePolicy = "original" };
        var startup = new LibraryPageService(_ => Task.FromResult(snapshot), () => 1,
            c => MediaSource.Capture(c.Path), registry, () => [media.Dir]);
        string id = (await startup.PageAsync(new(0, 10, "", true, false), 1, default)).Items.Single().Id;
        var library = new LibraryPageService(_ => Task.FromResult(new LibrarySnapshot([], 1)),
            () => change == "revision" ? 2 : 1, c => MediaSource.Capture(c.Path), registry, () => [media.Dir],
            sourcePolicy: () => change == "policy" ? "changed" : "original");
        library.RememberStartupGallery(snapshot, library.StorageEpoch);
        if (change == "epoch") library.Invalidate();
        await Assert.ThrowsAsync<BridgeException>(() => library.OpenPlaybackAsync(id, default, new()));
    }

    [Fact]
    public async Task Watch_reuses_only_the_current_verified_playback_probe_once()
    {
        var file = new FileInfo(media.TwoTracks);
        var captured = new DateTimeOffset(file.CreationTimeUtc);
        var clip = new ClipItem(file, new ClipDetails(captured, "Fixture", "two tracks"), new ClipHeader(6, captured));
        double duration = 0;
        int probes = 0;
        var library = new LibraryPageService(_ => Task.FromResult(new LibrarySnapshot([clip], 1)), () => 1,
            c => MediaSource.Capture(c.Path), new SessionMediaRegistry(), () => [media.Dir],
            probe: async (path, token) =>
            {
                probes++;
                var result = await MediaInfo.ProbeAsync(path, token, localOnly: true);
                duration = result.Duration;
                // Distinguish a handoff from an independent inspection of the same file.
                result.Duration += 1;
                return result;
            });
        string id = (await library.PageAsync(new(0, 10, "", true, false), 1, default)).Items.Single().Id;
        var jobs = new MediaJobs(new MediaOwnership(), () => 1);
        try
        {
            var editor = new WebEditorService(library, jobs);
            var inspection = new WatchInspection();
            var source = await library.OpenPlaybackAsync(id, default, inspection);
            using var reads = source.Reads;
            Assert.Null(source.Error);
            Assert.Equal(1, probes);
            Assert.Equal(duration + 1, (await editor.InspectAsync(id, default, inspection)).Duration);
            Assert.Equal(duration, (await editor.InspectAsync(id, default, inspection)).Duration);
            var next = new WatchInspection();
            var reopened = await library.OpenPlaybackAsync(id, default, next);
            using var reopenedReads = reopened.Reads;
            Assert.Null(reopened.Error);
            Assert.Equal(1, probes);
            Assert.Equal(duration, (await editor.InspectAsync(id, default, next)).Duration);
        }
        finally { await jobs.StopAsync(); }
    }

    [Fact]
    public async Task Watch_probe_never_authorizes_a_changed_file_or_another_open()
    {
        string path = media.Out("watch-probe-identity" + Path.GetExtension(media.TwoTracks));
        File.Copy(media.TwoTracks, path);
        var file = new FileInfo(path);
        var captured = new DateTimeOffset(file.CreationTimeUtc);
        var clip = new ClipItem(file, new ClipDetails(captured, "Fixture", "original"), new ClipHeader(6, captured));
        var library = new LibraryPageService(_ => Task.FromResult(new LibrarySnapshot([clip], 1)), () => 1,
            c => MediaSource.Capture(c.Path), new SessionMediaRegistry(), () => [media.Dir],
            probe: (input, token) => MediaInfo.ProbeAsync(input, token, localOnly: true));
        string id = (await library.PageAsync(new(0, 10, "", true, false), 1, default)).Items.Single().Id;
        var jobs = new MediaJobs(new MediaOwnership(), () => 1);
        try
        {
            var handoff = new WatchInspection();
            var playback = await library.OpenPlaybackAsync(id, default, handoff);
            playback.Reads?.Dispose();
            Assert.Null(playback.Error);
            File.AppendAllText(path, "replacement");
            var editor = new WebEditorService(library, jobs);
            await Assert.ThrowsAsync<ExportException>(() => editor.InspectAsync(id, default, handoff));
        }
        finally { await jobs.StopAsync(); }
    }

    [Fact]
    public async Task Verified_volume_path_probes_and_plays_both_legacy_stems_without_audio_device()
    {
        var file = new FileInfo(media.TwoTracks);
        var captured = new DateTimeOffset(file.CreationTimeUtc);
        var clip = new ClipItem(file, new ClipDetails(captured, "Fixture", "two tracks"), new ClipHeader(6, captured));
        var library = new LibraryPageService(_ => Task.FromResult(new LibrarySnapshot([clip], 1)), () => 1,
            c => MediaSource.Capture(c.Path), new SessionMediaRegistry(), () => [media.Dir],
            probe: (path, token) => MediaInfo.ProbeAsync(path, token, localOnly: true));
        string id = (await library.PageAsync(new(0, 10, "", true, false), 1, CancellationToken.None)).Items.Single().Id;
        var source = await library.OpenPlaybackAsync(id, CancellationToken.None);
        Assert.Null(source.Error);
        Assert.NotNull(source.Audio);
        Assert.Equal([1, 2], source.Audio.Ids);
        Assert.Null(source.Audio.MixId);
        Assert.StartsWith(@"\\?\Volume{", source.Input!, StringComparison.OrdinalIgnoreCase);
        var wav = media.Out("web-native-verified-stems.wav");
        var ready = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        var ended = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        IDisposable? reads = source.Reads;
        try
        {
            var player = new MpvPlayer(IntPtr.Zero, new Dictionary<string, string>
            {
                ["vo"] = "null", ["hwdec"] = "no", ["force-window"] = "no",
                ["keep-open"] = "no", ["ao"] = "pcm", ["ao-pcm-file"] = wav, ["ao-pcm-waveheader"] = "yes",
            });
            // The adapter is the same one used by the WebView2 preview.
            using var engine = new MpvPlaybackEngine(player);
            engine.Ready += (_, error) => ready.TrySetResult(error);
            player.EventReceived += (evt, _) => { if (evt == MpvEventId.EndFile) ended.TrySetResult(); };
            Assert.True(engine.Set("pause", "yes"));
            Assert.True(source.Audio.Configure(engine));
            var transfer = reads;
            reads = null;
            Assert.True(engine.Load(source.Input!, transfer, CancellationToken.None) > 0);
            Assert.Equal(0, await ready.Task.WaitAsync(TimeSpan.FromSeconds(15)));
            Assert.True(source.Audio.Matches(engine));
            Assert.Equal("yes", engine.Get("pause"));
            Assert.True(engine.Set("pause", "no"));
            await ended.Task.WaitAsync(TimeSpan.FromSeconds(20));
        }
        finally { reads?.Dispose(); }

        Assert.True(new FileInfo(wav).Length > 10_000);
        Assert.True(await MediaFixture.BandLevel(wav, 0, MediaFixture.MicHz, 0.25, 1) > -35);
        Assert.True(await MediaFixture.BandLevel(wav, 0, MediaFixture.DesktopHz, 0.25, 1) > -35);
    }

    [Fact]
    public async Task Edited_native_audio_uses_verified_stem_selection_and_crop()
    {
        var info = await MediaInfo.ProbeAsync(media.TwoTracks, CancellationToken.None, localOnly: true);
        var plan = PlaybackAudioPlan.FromMedia(info)!;
        var wav = media.Out("web-native-edited.wav");
        var ready = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        var ended = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var player = new MpvPlayer(IntPtr.Zero, new Dictionary<string, string>
        {
            ["vo"] = "null", ["hwdec"] = "no", ["force-window"] = "no",
            ["keep-open"] = "no", ["ao"] = "pcm", ["ao-pcm-file"] = wav, ["ao-pcm-waveheader"] = "yes",
        });
        using (var engine = new MpvPlaybackEngine(player))
        {
            engine.Ready += (_, error) => ready.TrySetResult(error);
            player.EventReceived += (evt, _) => { if (evt == MpvEventId.EndFile) ended.TrySetResult(); };
            Assert.True(engine.Set("pause", "yes"));
            Assert.True(plan.Configure(engine));
            Assert.True(engine.Load(media.TwoTracks, null, CancellationToken.None) > 0);
            Assert.Equal(0, await ready.Task.WaitAsync(TimeSpan.FromSeconds(15)));
            Assert.True(plan.ConfigureEdited(engine, [new EditTrack(info.EditableAudio[0].Index, 1)]));
            Assert.Throws<BridgeException>(() => plan.ConfigureEdited(engine, [new EditTrack(int.MaxValue, 1)]));
            Assert.True(engine.Set("vf", "lavfi=[crop=100:80:0:0]"));
            Assert.True(engine.Set("pause", "no"));
            await ended.Task.WaitAsync(TimeSpan.FromSeconds(20));
        }
        Assert.True(new FileInfo(wav).Length > 10_000);
        Assert.True(await MediaFixture.BandLevel(wav, 0, MediaFixture.MicHz, 0.25, 1) > -35);
        double mic = await MediaFixture.BandLevel(wav, 0, MediaFixture.MicHz, 2.5, 1);
        double desk = await MediaFixture.BandLevel(wav, 0, MediaFixture.DesktopHz, 2.5, 1);
        Assert.True(mic - desk > 30, $"Edited preview mic {mic} dB, desktop {desk} dB");
    }

    [Theory]
    [InlineData(false,100,false)]
    [InlineData(true,100,false)]
    [InlineData(false,50,false)]
    [InlineData(true,50,false)]
    [InlineData(false,100,true)]
    [InlineData(true,100,true)]
    public async Task Playback_master_volume_preserves_calibrated_stereo_tones_without_duplicate_mix(bool hybrid,int master,bool muted)
    {
        string suffix=(hybrid?"hybrid":"legacy")+$"-{master}-{muted}";
        string source=media.Out("unity-"+suffix+".mkv");
        string wav=media.Out("unity-"+suffix+".wav");
        // Both stems are stereo and below the limiter knee. A duplicate
        // Full Mix plus stems would raise each band by roughly six dB.
        var args=new List<string>
        {
            "-f","lavfi","-i","testsrc2=size=320x180:rate=30",
            "-f","lavfi","-i",$"aevalsrc=0.08*sin(2*PI*{MediaFixture.MicHz}*t)|0.08*sin(2*PI*{MediaFixture.MicHz}*t):s=48000",
            "-f","lavfi","-i",$"aevalsrc=0.08*sin(2*PI*{MediaFixture.DesktopHz}*t)|0.08*sin(2*PI*{MediaFixture.DesktopHz}*t):s=48000",
            "-t","3","-map","0:v"
        };
        if(hybrid)args.AddRange(["-filter_complex","[1:a][2:a]amix=inputs=2:normalize=0:dropout_transition=0[mix]","-map","[mix]"]);
        args.AddRange(["-map","1:a","-map","2:a","-c:v","libx264","-preset","ultrafast","-c:a","pcm_s16le",
            "-disposition:a:0","default","-metadata:s:a:0","REPLAYGAIN_TRACK_GAIN=+6.00 dB"]);
        if(hybrid)args.AddRange(["-metadata:s:a:0","title="+ExportBuilder.FullMixTitle,
            "-disposition:a:1","0","-disposition:a:2","0","-metadata:s:a:1","title=Mic","-metadata:s:a:2","title=Desktop"]);
        else args.AddRange(["-metadata:s:a:0","title=Mic","-metadata:s:a:1","title=Desktop","-disposition:a:1","0"]);
        args.Add(source);await MediaFixture.Run(args);
        var info=await MediaInfo.ProbeAsync(source,default,localOnly:true);
        var plan=PlaybackAudioPlan.FromMedia(info)!;
        Assert.Equal(hybrid?1:(int?)null,plan.MixId);
        var ready=new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        var ended=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var player=new MpvPlayer(IntPtr.Zero,new Dictionary<string,string>
        {
            ["vo"]="null",["hwdec"]="no",["force-window"]="no",["keep-open"]="no",
            ["ao"]="pcm",["ao-pcm-file"]=wav,["ao-pcm-waveheader"]="yes"
        });
        using(var engine=new MpvPlaybackEngine(player))
        {
            engine.Ready+=(_,error)=>ready.TrySetResult(error);
            player.EventReceived+=(evt,_)=>{if(evt==MpvEventId.EndFile)ended.TrySetResult();};
            Assert.True(engine.Set("pause","yes"));
            Assert.True(plan.Configure(engine));
            Assert.True(engine.Load(source,null,default)>0);
            Assert.Equal(0,await ready.Task.WaitAsync(TimeSpan.FromSeconds(15)));
            Assert.True(plan.Matches(engine));
            Assert.Equal(100d,double.Parse(engine.Get("volume")!,System.Globalization.CultureInfo.InvariantCulture));
            Assert.True(engine.Set("volume",master.ToString(System.Globalization.CultureInfo.InvariantCulture)));
            Assert.True(engine.Set("mute",muted?"yes":"no"));
            Assert.True(engine.Set("pause","no"));
            await ended.Task.WaitAsync(TimeSpan.FromSeconds(20));
        }
        foreach(var (ordinal,hz) in new[]{(0,MediaFixture.MicHz),(hybrid?0:1,MediaFixture.DesktopHz)})
        {
            double expected=await MediaFixture.BandLevel(source,ordinal,hz,.5,1);
            double actual=await MediaFixture.BandLevel(wav,0,hz,.5,1);
            // Pinned libmpv uses cubic master-volume scaling; 100% is unity.
            double delta=60*Math.Log10(master/100d);
            if(muted)Assert.True(actual < -75,$"Muted {hz} Hz band: {actual} dB");
            else Assert.InRange(actual-expected,delta-1d,delta+1d);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task X2_Matched_reference_default_track_legacy_player_and_native_preview_levels(bool hybrid)
    {
        string suffix=hybrid?"hybrid":"ordinary";
        string source=media.Out("x2-reference-"+suffix+".mkv");
        // Both stems contain a coherent 300 Hz tone; only the second has 2000 Hz.
        // This distinguishes an intentional sum (+6 dB on the shared band) from
        // an accidental duplicate Full Mix, and from a default-track-only player.
        string mic=$"0.04*sin(2*PI*{MediaFixture.MicHz}*t)";
        string desk=mic+$"+0.04*sin(2*PI*{MediaFixture.DesktopHz}*t)";
        var args=new List<string>{"-f","lavfi","-i","testsrc2=size=160x90:rate=25",
            "-f","lavfi","-i",$"aevalsrc={mic}|{mic}:s=48000",
            "-f","lavfi","-i",$"aevalsrc={desk}|{desk}:s=48000",
            "-t","3","-map","0:v"};
        if(hybrid)args.AddRange(["-filter_complex","[1:a][2:a]amix=inputs=2:normalize=0:dropout_transition=0[mix]","-map","[mix]"]);
        args.AddRange(["-map","1:a","-map","2:a","-c:v","libx264","-preset","ultrafast","-c:a","pcm_s16le",
            "-disposition:a:0","default","-disposition:a:1","0"]);
        if(hybrid)args.AddRange(["-metadata:s:a:0","title="+ExportBuilder.FullMixTitle,"-disposition:a:2","0"]);
        args.Add(source);await MediaFixture.Run(args);
        string sourceHash=Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(await File.ReadAllBytesAsync(source)));
        var info=await MediaInfo.ProbeAsync(source,localOnly:true);
        Assert.Equal(hybrid?1:(int?)null,PlaybackAudioPlan.FromMedia(info)!.MixId);
        async Task<(double Common,double Distinct)> Measure(string route)
        {
            string wav=media.Out($"x2-{suffix}-{route}.wav");
            var ready=new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
            var ended=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var player=new MpvPlayer(IntPtr.Zero,new Dictionary<string,string>{
                ["vo"]="null",["hwdec"]="no",["force-window"]="no",["keep-open"]="no",
                ["ao"]="pcm",["ao-pcm-file"]=wav,["ao-pcm-waveheader"]="yes"});
            using(var engine=new MpvPlaybackEngine(player))
            {
                engine.Ready+=(_,error)=>ready.TrySetResult(error);
                player.EventReceived+=(evt,_)=>{if(evt==MpvEventId.EndFile)ended.TrySetResult();};
                var plan=PlaybackAudioPlan.FromMedia(info)!;
                Assert.True(engine.Set("pause","yes"));
                if(route=="default")Assert.True(engine.Set("aid","1"));
                else if(route=="legacy")new PreviewAudio(player).ConfigurePlayback(info);
                else Assert.True(plan.Configure(engine));
                Assert.True(engine.Load(source,null,default)>0);
                Assert.Equal(0,await ready.Task.WaitAsync(TimeSpan.FromSeconds(15)));
                if(route=="edited")Assert.True(plan.ConfigureEdited(engine,info.EditableAudio.Select(a=>new EditTrack(a.Index,1)).ToArray()));
                Assert.Equal("100.000000",engine.Get("volume"));
                Assert.True(engine.Set("pause","no"));
                await ended.Task.WaitAsync(TimeSpan.FromSeconds(20));
            }
            return(await MediaFixture.BandLevel(wav,0,MediaFixture.MicHz,.5,1),
                await MediaFixture.BandLevel(wav,0,MediaFixture.DesktopHz,.5,1));
        }
        var reference=await Measure("default");
        var legacy=await Measure("legacy");
        var watch=await Measure("watch");
        var edited=await Measure("edited");
        double sourceCommon=await MediaFixture.BandLevel(source,0,MediaFixture.MicHz,.5,1);
        double secondDistinct=await MediaFixture.BandLevel(source,hybrid?2:1,MediaFixture.DesktopHz,.5,1);
        Assert.InRange(reference.Common-sourceCommon,-.5,.5);
        Assert.InRange(watch.Common-reference.Common,hybrid?-.6:5.4,hybrid?.6:6.6);
        Assert.InRange(watch.Distinct-secondDistinct,-.6,.6);
        Assert.InRange(legacy.Common-watch.Common,-.6,.6);
        Assert.InRange(legacy.Distinct-watch.Distinct,-.6,.6);
        Assert.InRange(edited.Common-watch.Common,-.6,.6);
        Assert.InRange(edited.Distinct-watch.Distinct,-.6,.6);
        if(hybrid)Assert.InRange(reference.Distinct-watch.Distinct,-.6,.6);
        else Assert.True(reference.Distinct<watch.Distinct-30);
        Assert.Equal(sourceHash,Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(await File.ReadAllBytesAsync(source))));
        File.WriteAllText(Path.Combine(Path.GetTempPath(),$"muninn-x2-reference-{suffix}.json"),
            System.Text.Json.JsonSerializer.Serialize(new{hybrid,sourceHash,sourceCommon,secondDistinct,
                reference=new{reference.Common,reference.Distinct},legacy=new{legacy.Common,legacy.Distinct},
                watch=new{watch.Common,watch.Distinct},edited=new{edited.Common,edited.Distinct}}));
    }

    [Fact]
    public void Audio_plan_recognizes_only_a_default_first_full_mix()
    {
        MediaInfo Make(bool isDefault)
        {
            var info = new MediaInfo { Path = "fixture.mp4" };
            info.Audio.Add(new AudioStreamInfo { Ordinal = 0, Title = ExportBuilder.FullMixTitle, IsDefault = isDefault });
            info.Audio.Add(new AudioStreamInfo { Ordinal = 1, Title = "Mic" });
            return info;
        }
        Assert.Equal(1, PlaybackAudioPlan.FromMedia(Make(true))!.MixId);
        Assert.Null(PlaybackAudioPlan.FromMedia(Make(false))!.MixId);
    }
    [Fact]
    public async Task Shared_manifest_opens_real_edl_and_retains_verified_sources()
    {
        using var fixture = new SharedPlaybackFixture();
        var (path, manifest) = await fixture.CreateAsync("web-edl");
        var file = new FileInfo(manifest);
        var captured = new DateTimeOffset(file.CreationTimeUtc);
        var clip = new ClipItem(file, new ClipDetails(captured, "Fixture", "shared"), new ClipHeader(1.5, captured));
        var library = new LibraryPageService(_ => Task.FromResult(new LibrarySnapshot([clip], 1)), () => 1,
            c => MediaSource.Capture(c.Path), new SessionMediaRegistry(), () => [fixture.Root],
            probe: (p, ct) => MediaInfo.ProbeAsync(p, ct, localOnly: true));
        string id = (await library.PageAsync(new(0, 10, "", true, false), 1, CancellationToken.None)).Items.Single().Id;
        var source = await library.OpenPlaybackAsync(id, CancellationToken.None);
        Assert.Null(source.Error);
        Assert.StartsWith("edl://", source.Input!);
        Assert.NotNull(source.Audio);
        var ready = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        IDisposable? reads = source.Reads;
        try
        {
            Assert.True(SharedReplayPlaybackSafetyTests.IsLocked(path));
            using var engine = new MpvPlaybackEngine(SharedReplayPlaybackSafetyTests.Headless());
            engine.Ready += (_, error) => ready.TrySetResult(error);
            Assert.True(engine.Set("pause", "yes"));
            Assert.True(source.Audio.Configure(engine));
            var transfer = reads;
            reads = null;
            Assert.True(engine.Load(source.Input!, transfer, CancellationToken.None) > 0);
            Assert.Equal(0, await ready.Task.WaitAsync(TimeSpan.FromSeconds(15)));
            Assert.True(source.Audio.Matches(engine));
            Assert.InRange(double.Parse(engine.Get("duration")!, System.Globalization.CultureInfo.InvariantCulture), 1.4, 1.6);
            Assert.True(SharedReplayPlaybackSafetyTests.IsLocked(path));
        }
        finally { reads?.Dispose(); }
        await SharedReplayPlaybackSafetyTests.UntilAsync(() => !SharedReplayPlaybackSafetyTests.IsLocked(path));
        File.Delete(path);
        var unavailable = await library.OpenPlaybackAsync(id, CancellationToken.None);
        Assert.NotNull(unavailable.Error);
        Assert.Null(unavailable.Reads);
    }

}
