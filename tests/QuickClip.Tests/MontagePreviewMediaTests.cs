using System.Security.Cryptography;
using System.Windows.Media.Imaging;
using QuickClip.Gallery;
using QuickClip.Media;
using QuickClip.Mpv;

namespace QuickClip.Tests;

public sealed class MontagePreviewMediaTests
{
    private static async Task<MpvMontagePreview.View> Wait(MpvMontagePreview decoder,Func<MpvMontagePreview.View,bool> condition)
    {
        var deadline=DateTime.UtcNow.AddSeconds(15);
        while(DateTime.UtcNow<deadline)
        {
            var state=decoder.Snapshot();Assert.Null(state.Error);
            if(condition(state))return state;
            await Task.Delay(20);
        }
        var last=decoder.Snapshot();
        Assert.Fail($"Preview timeout: index={last.Index} offset={last.Offset} position={last.Position} ready={last.Ready} ended={last.Ended} playing={last.Playing}");
        return last;
    }

    private static (byte R,byte G,byte B) Pixel(BitmapSource frame)
    {
        Assert.True(frame.IsFrozen);
        byte[] pixel=new byte[4];
        frame.CopyPixels(new System.Windows.Int32Rect(frame.PixelWidth/2,frame.PixelHeight/2,1,1),pixel,4,0);
        return (pixel[2],pixel[1],pixel[0]);
    }
    private static void Color(MpvMontagePreview.View state,string color)
    {
        var (r,g,b)=Pixel(Assert.IsAssignableFrom<BitmapSource>(state.Frame));
        bool matches=color switch
        {
            "red"=>r>150&&g<85&&b<85,
            "green"=>g>85&&r<85&&b<85,
            "blue"=>b>150&&r<85&&g<85,
            "yellow"=>r>150&&g>150&&b<85,
            _=>false
        };
        Assert.True(matches,$"{color}: RGB {r},{g},{b} at {state.Index}/{state.Offset}");
    }
    private static async Task Make(string path,string first,string second,int hz)
    {
        await MediaFixture.Run(["-f","lavfi","-i",$"color=c={first}:s=160x90:r=20",
            "-f","lavfi","-i",$"sine=frequency={hz}:sample_rate=48000",
            "-vf",$"drawbox=x=0:y=0:w=iw:h=ih:color={second}:t=fill:enable='gte(t,1)'",
            "-t","2","-c:v","libx264","-threads","1","-c:a","aac","-pix_fmt","yuv420p",path]);
    }

    [Fact]
    public async Task Actual_sequential_preview_pixels_seek_pause_eof_restart_and_reorder_music()
    {
        Assert.True(Deps.HasLibMpv);
        var scratch=Directory.CreateTempSubdirectory("montage-preview-");
        try
        {
            string a=Path.Combine(scratch.FullName,"a.mp4"),b=Path.Combine(scratch.FullName,"b.mp4"),
                music=Path.Combine(scratch.FullName,"music.wav");
            await Make(a,"red","green",440);await Make(b,"blue","yellow",880);
            await MediaFixture.Run(["-f","lavfi","-i","sine=frequency=1320:sample_rate=48000","-t","3","-c:a","pcm_s16le",music]);
            var sourceA=MediaSource.Capture(a);var sourceB=MediaSource.Capture(b);var sourceMusic=MediaSource.Capture(music);
            var hashA=SHA256.HashData(File.ReadAllBytes(a));var hashB=SHA256.HashData(File.ReadAllBytes(b));
            var workspace=new ProjectWorkspace(scratch.FullName,()=>true);
            var project=workspace.Create("Preview");
            await workspace.AddAsync(project,[sourceA,sourceB],default);
            await workspace.SetMusicAsync(project,sourceMusic,default);
            string metadata=Path.Combine(project.Folder,"project.json");
            var saved=File.ReadAllBytes(metadata);
            var decoder=new MpvMontagePreview();
            using var stop=new CancellationTokenSource(TimeSpan.FromSeconds(60));
            var worker=Task.Run(()=>decoder.RunAsync(workspace,project,null,stop.Token,"null"));
            MpvMontagePreview.Cursor? cursor;
            try
            {
                var first=await Wait(decoder,x=>x.Ready&&x.Index==0);
                Color(first,"red");Assert.False(first.Playing);Assert.InRange(first.Total,3.9,4.2);
                Assert.Equal("[aid1][aid2]amix=inputs=2:normalize=0:dropout_transition=0[ao]",first.AudioGraph);
                decoder.Seek(1.35);
                var green=await Wait(decoder,x=>x.Ready&&x.Index==0&&x.Offset>1.2);
                Color(green,"green");Assert.InRange(green.Position,1.2,1.5);
                decoder.Seek(2.35);
                var blue=await Wait(decoder,x=>x.Ready&&x.Index==1&&x.Offset>.2);
                Color(blue,"blue");Assert.InRange(blue.Position,2.2,2.5);
                Assert.Equal(first.AudioGraph,blue.AudioGraph);
                decoder.Select(0);
                Color(await Wait(decoder,x=>x.Ready&&x.Index==0&&x.Offset<.15),"red");
                decoder.Seek(1.65);await Wait(decoder,x=>x.Ready&&x.Index==0&&x.Offset>1.5);
                decoder.Toggle();
                var next=await Wait(decoder,x=>x.Ready&&x.Index==1&&x.Playing&&x.Offset<.8);
                Color(next,"blue");
                var end=await Wait(decoder,x=>x.Ready&&x.Ended&&x.Index==1);
                Color(end,"yellow");Assert.False(end.Playing);Assert.Equal(end.Total,end.Position,3);
                decoder.Toggle();
                Color(await Wait(decoder,x=>x.Ready&&x.Index==0&&x.Playing&&x.Offset<.8),"red");
                decoder.Pause();await Wait(decoder,x=>x.Ready&&!x.Playing);
                decoder.Select(1);await Wait(decoder,x=>x.Ready&&x.Index==1&&x.Offset<.2);
                decoder.Seek(3.35);var yellow=await Wait(decoder,x=>x.Ready&&x.Index==1&&x.Offset>1.2);
                Color(yellow,"yellow");cursor=decoder.CaptureCursor();Assert.NotNull(cursor);
            }
            finally{stop.Cancel();await worker.WaitAsync(TimeSpan.FromSeconds(15));}
            Assert.Equal(saved,File.ReadAllBytes(metadata));
            // Drain has actually released decoder and verified file handles.
            using(var exclusive=new FileStream(project.Clips[1],FileMode.Open,FileAccess.Read,FileShare.None)){}
            using(var exclusive=new FileStream(project.Music!,FileMode.Open,FileAccess.Read,FileShare.None)){}
            workspace.Move(project,1,0);
            await workspace.SetMusicAsync(project,null,default);
            var reopened=workspace.Open(project.Folder);
            var secondDecoder=new MpvMontagePreview();
            using var endStop=new CancellationTokenSource(TimeSpan.FromSeconds(30));
            // A minimize/hidden event before asynchronous probing completes
            // must suppress an otherwise-playing resumed cursor.
            secondDecoder.Pause();
            var secondWorker=Task.Run(()=>secondDecoder.RunAsync(workspace,reopened,cursor! with{Playing=true},endStop.Token,"null"));
            try
            {
                var kept=await Wait(secondDecoder,x=>x.Ready);
                Color(kept,"yellow");Assert.Equal(0,kept.Index);Assert.Equal(cursor!.Path,kept.Path);
                Assert.InRange(kept.Position,1.2,1.5);Assert.False(kept.Playing);
                Assert.Equal("",kept.AudioGraph);Assert.Equal("1",kept.AudioId);
            }
            finally{endStop.Cancel();await secondWorker.WaitAsync(TimeSpan.FromSeconds(15));}
            Assert.Equal(sourceA,MediaSource.Capture(a));Assert.Equal(sourceB,MediaSource.Capture(b));
            Assert.Equal(sourceMusic,MediaSource.Capture(music));
            Assert.Equal(hashA,SHA256.HashData(File.ReadAllBytes(a)));Assert.Equal(hashB,SHA256.HashData(File.ReadAllBytes(b)));
            Assert.Equal(new[]{"b.mp4","a.mp4"},workspace.Open(project.Folder).Clips.Select(Path.GetFileName));
        }
        finally{scratch.Delete(true);}
    }

    [Fact]
    public async Task Actual_pcm_soundtrack_uses_montage_offset_and_stops_without_cutting_clip_audio()
    {
        var scratch=Directory.CreateTempSubdirectory("montage-preview-pcm-");
        try
        {
            string a=Path.Combine(scratch.FullName,"a.mp4"),b=Path.Combine(scratch.FullName,"b.mp4"),
                music=Path.Combine(scratch.FullName,"music.wav");
            await Make(a,"red","green",440);await Make(b,"blue","yellow",880);
            // Two seconds of the first tone, one second of the second tone.
            // Restarting the music at zero on member 2 would fail the PCM oracle.
            await MediaFixture.Run(["-f","lavfi","-i","sine=frequency=1320:sample_rate=48000:duration=2",
                "-f","lavfi","-i","sine=frequency=1760:sample_rate=48000:duration=1",
                "-filter_complex","[0:a][1:a]concat=n=2:v=0:a=1[a]","-map","[a]","-c:a","pcm_s16le",music]);
            var workspace=new ProjectWorkspace(scratch.FullName,()=>true);
            var project=workspace.Create("Audio");
            await workspace.AddAsync(project,[MediaSource.Capture(a),MediaSource.Capture(b)],default);
            await workspace.SetMusicAsync(project,MediaSource.Capture(music),default);
            var decoder=new MpvMontagePreview();
            using var stop=new CancellationTokenSource(TimeSpan.FromSeconds(30));
            var worker=Task.Run(()=>decoder.RunAsync(workspace,project,null,stop.Token,pcmDirectory:scratch.FullName));
            try
            {
                await Wait(decoder,x=>x.Ready);
                decoder.Toggle();
                await Wait(decoder,x=>x.Ready&&x.Ended&&x.Index==1);
            }
            finally{stop.Cancel();await worker.WaitAsync(TimeSpan.FromSeconds(15));}
            string first=Assert.Single(Directory.GetFiles(scratch.FullName,"member-0-*.wav"));
            string second=Assert.Single(Directory.GetFiles(scratch.FullName,"member-1-*.wav"));
            double clip0=await MediaFixture.BandLevel(first,0,440,.25,.5);
            double song0=await MediaFixture.BandLevel(first,0,1320,.25,.5);
            double clip1=await MediaFixture.BandLevel(second,0,880,.25,.5);
            double song1=await MediaFixture.BandLevel(second,0,1760,.25,.5);
            double wrongSlice=await MediaFixture.BandLevel(second,0,1320,.25,.5);
            double clipAfter=await MediaFixture.BandLevel(second,0,880,1.25,.5);
            double songAfter=await MediaFixture.BandLevel(second,0,1760,1.25,.5);
            Assert.True(clip0> -45&&song0> -45&&clip1> -45&&song1> -45,
                $"Missing decoded audio: {clip0}, {song0}, {clip1}, {song1}");
            Assert.True(song1-wrongSlice>20,$"Wrong soundtrack slice: {song1} vs {wrongSlice}");
            Assert.True(clipAfter> -45&&clipAfter-songAfter>20,$"Soundtrack tail: {clipAfter} vs {songAfter}");
        }
        finally{scratch.Delete(true);}
    }
}