using System.Security.Cryptography;
using System.Text.Json;
using Muninn.Gallery;
using Muninn.Library;
using Muninn.Media;
using Muninn.Web;

namespace Muninn.Tests;

[Collection("media")]
public sealed class WebEditorExportTests(MediaFixture media)
{
    private static string Hash(string path) => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path)));

    // Production replacements always keep their artifacts in the clips folder's Muninn area.
    private static EditorReplacement Replacements(string clips) =>
        new(Path.Combine(clips, "journal"), _ => EditorReplacement.PrepareStorage(clips));

    private static async Task<(LibraryPageService Library, string Id)> Indexed(string path,ClipDetails? details=null)
    {
        var file = new FileInfo(path);
        var created = new DateTimeOffset(file.CreationTimeUtc);
        var clip = new ClipItem(file, details??new ClipDetails(created, "Generated", "Editor fixture"), new ClipHeader(null, created));
        var library = new LibraryPageService(_ => Task.FromResult(new LibrarySnapshot([clip], 1)), () => 1,
            c => MediaSource.Capture(c.Path), new SessionMediaRegistry(), () => [Path.GetDirectoryName(path)!]);
        string id = (await library.PageAsync(new(0, 10, "", true, false), 1, CancellationToken.None)).Items.Single().Id;
        return (library, id);
    }

    private static async Task<MediaJobView> Terminal(MediaJobs jobs, string id)
    {
        var deadline = DateTime.UtcNow.AddSeconds(45);
        while (DateTime.UtcNow < deadline)
        {
            var result = jobs.Snapshot().Single(j => j.Id.ToString("N") == id);
            if (!result.Active) return result;
            await Task.Delay(50);
        }
        throw new TimeoutException("Export did not settle.");
    }

    [Fact]
    public async Task Resolution_bounds_apply_to_save_as_separate_and_replacement_and_output_dimensions_are_real()
    {
        string dir=Directory.CreateDirectory(media.Out("resolution-gate")).FullName;
        string original=Path.Combine(dir,"source.mkv"), saveAs=Path.Combine(dir,"custom.mp4");
        await MediaFixture.Run(["-f","lavfi","-i","color=red:s=640x480:r=20:d=2.5",
            "-c:v","libx264","-pix_fmt","yuv420p",original]);
        var (library,id)=await Indexed(original);
        var jobs=new MediaJobs(new MediaOwnership(),()=>1);
        var editor=new WebEditorService(library,jobs,replacement:Replacements(dir));
        var parts=EditorParts.FromLegacy([new(0,1.25),new(1.25,2.5)],null)
            .WithCrop(new(0,0,480,400)).Select(1).WithCrop(new(0,0,320,320)).Select(0);
        var draft=parts.Project(new EditSelection(parts.Ranges,parts.Selected.Crop,[],"mp4","high",null));
        Assert.Equal(400,EditorExportService.EffectiveExportShortSide(640,480,draft));
        Assert.Equal(320,EditorExportService.EffectiveExportShortSide(640,480,draft,true));
        await Assert.ThrowsAsync<ExportException>(()=>editor.SubmitAsync(id,draft with{NativeMaxShortSide=480},default,exportDestination:saveAs));
        await Assert.ThrowsAsync<ExportException>(()=>editor.ReplaceAsync(id,draft with{NativeMaxShortSide=480},default));
        await Assert.ThrowsAsync<ExportException>(()=>editor.SubmitAsync(id,parts.Single(draft,1) with{NativeMaxShortSide=360},default,partNumber:2));
        Assert.Empty(jobs.Snapshot());
        Assert.False(File.Exists(saveAs));
        var saved=await editor.SubmitAsync(id,draft with{NativeMaxShortSide=360},default,exportDestination:saveAs);
        var done=await Terminal(jobs,saved.Id);
        Assert.True(done.State==MediaJobState.Completed,done.Message);
        var output=(await MediaInfo.ProbeAsync(saveAs,localOnly:true)).Video!;
        Assert.Equal((432,360),(output.Width,output.Height));
        var part=await editor.SubmitAsync(id,parts.Single(draft,1),default,partNumber:2);
        done=await Terminal(jobs,part.Id);
        Assert.True(done.State==MediaJobState.Completed,done.Message);
        var small=(await MediaInfo.ProbeAsync(done.Output!,localOnly:true)).Video!;
        Assert.Equal((320,320),(small.Width,small.Height));
        var replace=await editor.ReplaceAsync(id,draft with{NativeMaxShortSide=360},default);
        done=await Terminal(jobs,replace.Id);
        Assert.True(done.State==MediaJobState.Completed,done.Message);
        var replaced=(await MediaInfo.ProbeAsync(done.Output!,localOnly:true)).Video!;
        Assert.Equal((432,360),(replaced.Width,replaced.Height));
    }

    private sealed class CropProgress(Action<double> update) : IProgress<double>
    {
        public void Report(double value) => update(value);
    }

    [Fact]
    public async Task Automatic_crop_preview_and_combined_export_keep_manual_overlap_pixels_timing_and_audio()
    {
        string dir = Directory.CreateDirectory(media.Out("automatic-export")).FullName;
        string original = Path.Combine(dir, "original.mkv");
        await MediaFixture.Run(["-f", "lavfi", "-i",
            "color=red:s=320x160:r=30:d=3,drawbox=color=lime:t=fill:enable='gte(t,1.5)',pad=320:240:0:40:black",
            "-f", "lavfi", "-i", "sine=frequency=880:sample_rate=48000:duration=3,volume=0:enable='gte(t,1.5)'",
            "-c:v", "libx264", "-pix_fmt", "yuv420p", "-c:a", "pcm_s16le", original]);
        var hash = Hash(original);
        var (library, id) = await Indexed(original);
        var jobs = new MediaJobs(new MediaOwnership(), () => 1);
        try
        {
            var editor = new WebEditorService(library, jobs);
            var info = await editor.InspectAsync(id, default);
            var manual = new EditCrop(80, 40, 160, 160);
            var parts = EditorParts.FromLegacy([new(.5, 2), new(1, 2.5)], null).Select(1).WithCrop(manual).Select(0);
            var draft = parts.Project(new EditSelection(parts.Ranges, null, [new(info.Tracks.Single().Index, 1)], "mp4", "high", null));
            List<double> values = [];
            var progress = new CropProgress(values.Add);
            using var stop = new CancellationTokenSource();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => editor.PreviewAutomaticCropAsync(id, draft,
                false, new CropProgress(_ => stop.Cancel()), stop.Token));
            Assert.Empty(jobs.Snapshot());
            var plan = await editor.PreviewAutomaticCropAsync(id, draft, false, progress, default);
            Assert.Equal(1, values.Last());
            Assert.Equal(values.Order(), values);
            Assert.Null(draft.NativeParts!.Parts[0].Crop);
            Assert.Equal(manual, plan.Selection.NativeParts!.Parts[1].Crop);
            Assert.Equal(parts.Ranges, plan.Selection.Ranges);
            Assert.Equal((320, 164), plan.Canvas);
            Assert.Single(plan.Previews);
            Assert.True(plan.Previews[0].Pixels[2 + 3 * (plan.Previews[0].Width * 20 + 20)] > 180);
            Assert.Equal(parts.Parts[1], plan.Selection.NativeParts.Parts[1]);
            await Assert.ThrowsAsync<ExportException>(() => editor.SubmitAsync(id, plan.Selection, default,
                previewSource: plan.Source with { Path = original + ".different" }));
            Assert.Empty(jobs.Snapshot());
            var job = await editor.SubmitAsync(id, plan.Selection, default, previewSource: plan.Source);
            var result = await Terminal(jobs, job.Id);
            Assert.True(result.State == MediaJobState.Completed, result.Message);
            string path = Assert.IsType<string>(result.Output);
            var exported = await MediaInfo.ProbeAsync(path, localOnly: true);
            Assert.Equal(plan.Canvas, (exported.Video!.Width, exported.Video.Height));
            Assert.Single(exported.Audio);
            Assert.InRange(exported.Duration, 2.97, 3.05);
            var (code, json, error) = await Proc.RunAsync(Deps.FFprobe!,
                ["-v", "error", "-show_frames", "-show_entries", "frame=media_type,best_effort_timestamp_time,nb_samples", "-of", "json", path]);
            Assert.True(code == 0, error);
            using var doc = JsonDocument.Parse(json);
            var frames = doc.RootElement.GetProperty("frames").EnumerateArray().ToArray();
            static double Time(JsonElement frame) => double.Parse(frame.GetProperty("best_effort_timestamp_time").GetString()!,
                System.Globalization.CultureInfo.InvariantCulture);
            var video = frames.Where(f => f.GetProperty("media_type").GetString() == "video").ToArray();
            var audio = frames.Where(f => f.GetProperty("media_type").GetString() == "audio").ToArray();
            Assert.Equal(90, video.Length);
            for (int i = 0; i < video.Length; i++) Assert.InRange(Math.Abs(Time(video[i]) - i / 30d), 0, .002);
            int samples = 0;
            foreach (var frame in audio)
            {
                Assert.InRange(Math.Abs(Time(frame) - samples / 48000d), 0, .002);
                samples += frame.GetProperty("nb_samples").GetInt32();
            }
            Assert.InRange(samples, 143990, 145024);
            foreach (var (at, red, padded) in new[] { (.2, true, false), (1.2, false, false), (1.65, true, true), (2.3, false, true) })
            {
                string file = Path.Combine(dir, "pixels.rgb");
                await MediaFixture.Run(["-ss", Fmt.Num(at), "-i", path, "-frames:v", "1", "-f", "rawvideo", "-pix_fmt", "rgb24", file]);
                var pixels = File.ReadAllBytes(file);
                Assert.Equal(320 * 164 * 3, pixels.Length);
                int channel = red ? 0 : 1;
                Assert.True(pixels[(80 * 320 + 160) * 3 + channel] > 190);
                Assert.Equal(padded, pixels[(12 * 320 + 10) * 3 + channel] < 20);
                double tone = await MediaFixture.BandLevel(path, 0, 880, at, .2);
                Assert.True(red ? tone > -30 : tone < -60, $"Audio at {at}s: {tone} dB");
            }
            Assert.Equal(hash, Hash(original));
        }
        finally { await jobs.StopAsync(); }
    }

    [Fact]
    public async Task Downscaled_crop_keeps_full_source_coordinates_and_rejects_a_one_frame_reveal()
    {
        string file = media.Out("automatic-crop-scaled.mp4");
        await MediaFixture.Run(["-f", "lavfi", "-i",
            "color=red:s=1920x804:r=30:d=2,pad=1920:1080:0:138:black,drawbox=color=yellow:t=fill:enable='eq(n,17)'",
            "-c:v", "libx264", "-pix_fmt", "yuv420p", file]);
        var source = MediaSource.Capture(file);
        var draft = new EditSelection([new(0, 2)], null, [], "mp4", "high", null);
        var progress = new CropProgress(_ => { });
        var error = await Assert.ThrowsAsync<ExportException>(() =>
            AutomaticCropExport.AnalyzeAsync(source, draft, false, progress, default));
        Assert.Contains("No stable bars", error.Message);
        var plan = await AutomaticCropExport.AnalyzeAsync(source, draft with { Ranges = [new(1,2)] }, false, progress, default);
        var crop = Assert.IsType<EditCrop>(plan.Selection.Crop);
        Assert.Equal(1920, crop.W);
        Assert.InRange(crop.Y, 128, 138);
        Assert.InRange(1080 - crop.Y - crop.H, 128, 138);
        Assert.Equal(0, (crop.Y | crop.H) & 1);
    }

    [Fact]
    public async Task Automatic_crop_rejects_one_full_frame_reveal_even_between_preview_samples()
    {
        string file = media.Out("automatic-crop-reveal.mp4");
        await MediaFixture.Run(["-f", "lavfi", "-i",
            "color=red:s=320x160:r=30:d=2,pad=320:240:0:40:black,drawbox=color=yellow:t=fill:enable='eq(n,17)'",
            "-c:v", "libx264", "-pix_fmt", "yuv420p", file]);
        var source = MediaSource.Capture(file);
        var draft = new EditSelection([new(0, 2)], null, [], "mp4", "high", null);
        var progress = new CropProgress(_ => { });
        var error = await Assert.ThrowsAsync<ExportException>(() =>
            AutomaticCropExport.AnalyzeAsync(source, draft, false, progress, default));
        Assert.Contains("No stable bars", error.Message);
        var trimmed = draft with { Ranges = [new(1, 2)] };
        var plan = await AutomaticCropExport.AnalyzeAsync(source, trimmed, false, progress, default);
        Assert.Equal(new EditCrop(0, 38, 320, 164), plan.Selection.Crop);
        Assert.Null(trimmed.Crop);
    }

    [Fact]
    public async Task Native_export_mix_preference_keeps_separate_streams_and_share_compatible()
    {
        string dir=media.Out("vi-export-audio");Directory.CreateDirectory(dir);
        string original=Path.Combine(dir,"source.mkv");
        await MediaFixture.Run(["-f","lavfi","-i","testsrc2=size=320x240:rate=30:duration=2",
            "-f","lavfi","-i","sine=frequency=440:sample_rate=48000:duration=2",
            "-f","lavfi","-i","sine=frequency=880:sample_rate=48000:duration=2",
            "-map","0:v","-map","1:a","-map","2:a","-c:v","libx264","-pix_fmt","yuv420p",
            "-c:a","pcm_s16le",original]);
        var hash=Hash(original);var (library,id)=await Indexed(original);
        var jobs=new MediaJobs(new MediaOwnership(),()=>1);
        try
        {
            var service=new WebEditorService(library,jobs);
            var info=await service.InspectAsync(id,default);
            Assert.Equal(2,info.Tracks.Length);
            var selection=new EditSelection([new(0,info.Duration)],null,
                info.Tracks.Select(t=>new EditTrack(t.Index,1)).ToArray(),"mp4","high",null);
            async Task<MediaInfo> Output(WebExportJob job)
            {
                var result=await Terminal(jobs,job.Id);
                Assert.True(result.State==MediaJobState.Completed,result.Message);
                return await MediaInfo.ProbeAsync(result.Output!,localOnly:true);
            }
            var separate=await Output(await service.SubmitAsync(id,selection,default,mixAudio:false));
            Assert.Equal(2,separate.Audio.Count);
            var mixed=await Output(await service.SubmitAsync(id,selection,default,mixAudio:true));
            Assert.Single(mixed.Audio);
            var share=await Output(await service.SubmitAsync(id,selection,default,share:true,
                shareProfile:new(Guid.NewGuid(),"Fixture",4),mixAudio:false));
            Assert.Single(share.Audio);
            var audio=await Output(await service.SubmitAsync(id,selection with{Format="wav"},default,mixAudio:false));
            Assert.Single(audio.Audio);
            Assert.Equal(hash,Hash(original));
        }
        finally{await jobs.StopAsync();}
    }

    [Fact]
    public async Task EDITOR1926_Cropped_ordered_exports_and_reversible_replacement_preserve_recorded_mix_once()
    {
        string dir=media.Out("editor1926-recorded-mix");Directory.CreateDirectory(dir);
        string original=Path.Combine(dir,"recorded.mkv");
        await MediaFixture.Run(["-f","lavfi","-i","color=red:s=320x240:r=30:d=4,drawbox=x=160:y=0:w=160:h=240:color=blue:t=fill",
            "-f","lavfi","-i","sine=frequency=300:sample_rate=48000:duration=4",
            "-f","lavfi","-i","sine=frequency=2000:sample_rate=48000:duration=4",
            "-map","0:v","-map","1:a","-map","2:a","-c:v","libx264","-pix_fmt","yuv420p",
            "-c:a","pcm_s16le","-ac","2","-metadata:s:a:0","title=Mic","-metadata:s:a:1","title=Desktop",original]);
        var before=Hash(original);
        var details=new ClipDetails(DateTimeOffset.UtcNow,"Generated","Recorded fixture")
        {
            InitialAudioMix=[new(0,"Mic",50),new(1,"Desktop",75)],Bookmarks=[new(1.5,"Overlap")],
            Tags=["fixture"],IsFavorite=true,RecordedDurationSeconds=4
        };
        ClipDetailsStore.Write(original,details);
        // The index may expose a snapshot (e.g. a metadata-backed library) or only annotations.
        var (library,id)=await Indexed(original,details);
        var jobs=new MediaJobs(new MediaOwnership(),()=>1);
        var journal=Replacements(dir);
        try
        {
            var editor=new WebEditorService(library,jobs,replacement:journal);
            var info=await editor.InspectAsync(id,default);
            Assert.Equal(new[]{.5,.75},info.Tracks.Select(t=>t.InitialGain));
            var parts=EditorParts.FromLegacy([new(1,3)],new(0,0,160,240)).Add(4,0)
                .WithRanges([new(1,3),new(0,2)]).WithCrop(new(160,0,160,240));
            var selection=parts.Project(new EditSelection(parts.Ranges,null,[new(info.Tracks[0].Index,.6)],"mkv","high",null));
            async Task<string> Export(EditSelection edit)
            {
                var job=await editor.SubmitAsync(id,edit,default);
                var result=await Terminal(jobs,job.Id);
                Assert.True(result.State==MediaJobState.Completed,result.Message);
                return Assert.IsType<string>(result.Output);
            }
            double mic=await MediaFixture.BandLevel(original,0,300,.4,.4);
            double desktop=await MediaFixture.BandLevel(original,1,2000,.4,.4);
            async Task CheckLevel(string path,int stream,int hz,double baseline,double gain,double at)
            {
                double expected=20*Math.Log10(gain);
                Assert.InRange(await MediaFixture.BandLevel(path,stream,hz,at,.35)-baseline,expected-2,expected+2);
            }
            async Task CheckCanvas(string path)
            {
                var actual=await MediaInfo.ProbeAsync(path,localOnly:true);
                Assert.Equal(160,actual.Video!.Width);Assert.Equal(240,actual.Video.Height);
                Assert.InRange(actual.Duration,3.95,4.12);
                async Task<byte[]> Pixel(double at)
                {
                    string file=media.Out("editor1926-"+Guid.NewGuid().ToString("N")+".rgb");
                    await MediaFixture.Run(["-ss",Fmt.Num(at),"-i",path,"-frames:v","1","-vf","format=rgb24,crop=1:1:80:120","-f","rawvideo","-pix_fmt","rgb24",file]);
                    return await File.ReadAllBytesAsync(file);
                }
                var red=await Pixel(.5);var blue=await Pixel(2.5);
                Assert.True(red[0]>180&&red[2]<30);Assert.True(blue[2]>180&&blue[0]<30);
            }
            var exported=await Export(selection);
            await CheckCanvas(exported);await CheckLevel(exported,0,300,mic,.6,.5);
            await CheckLevel(exported,0,300,mic,.6,2.5);
            Assert.Equal(before,Hash(original));
            var exportedInfo=await MediaInfo.ProbeAsync(exported,localOnly:true);
            Assert.Equal("Mic",Assert.Single(exportedInfo.EditableAudio).Title);
            var saved=ClipDetailsStore.Read(new FileInfo(exported),details.Game,details.CapturedAt);
            Assert.Equal(details.CapturedAt,saved.CapturedAt);Assert.Equal(details.Title,saved.Title);
            Assert.Equal(details.Tags,saved.Tags);Assert.True(saved.IsFavorite);Assert.Null(saved.RecordedDurationSeconds);
            Assert.Equal(new[]{.5,3.5},saved.Bookmarks.Select(b=>b.Seconds));
            // Reopening must not apply the recording snapshot a second time.
            var (exportLibrary,exportId)=await Indexed(exported,saved);
            var reopened=await new WebEditorService(exportLibrary,jobs).InspectAsync(exportId,default);
            Assert.Equal(1,Assert.Single(reopened.Tracks).InitialGain);
            Assert.Null(saved.InitialAudioMix);

            // Simulate actual SQLite annotation projection (no recording snapshot).
            var (replaceLibrary,replaceId)=await Indexed(original,details with{InitialAudioMix=null});
            var replacementEditor=new WebEditorService(replaceLibrary,jobs,replacement:journal);
            var both=selection with{Tracks=[new(info.Tracks[0].Index,.6),new(info.Tracks[1].Index,.8)]};
            var queued=await replacementEditor.ReplaceAsync(replaceId,both,default);
            var completed=await Terminal(jobs,queued.Id);
            Assert.True(completed.State==MediaJobState.Completed,completed.Message);
            var receipt=Assert.Single(journal.Available(_=>true));
            Assert.Equal(before,Hash(receipt.Backup));Assert.NotEqual(before,Hash(original));
            await CheckCanvas(original);
            var output=await MediaInfo.ProbeAsync(original,localOnly:true);
            Assert.Equal(3,output.Audio.Count);Assert.NotNull(output.PlaybackMix);
            Assert.Equal(new[]{"Mic","Desktop"},output.EditableAudio.Select(t=>t.Title));
            await CheckLevel(original,1,300,mic,.6,.5);await CheckLevel(original,2,2000,desktop,.8,2.5);
            await CheckLevel(original,0,300,mic,.6,.5);await CheckLevel(original,0,2000,desktop,.8,2.5);
            var (editedLibrary,editedId)=await Indexed(original);
            Assert.All((await new WebEditorService(editedLibrary,jobs).InspectAsync(editedId,default)).Tracks,t=>Assert.Equal(1,t.InitialGain));
            var editedHash=Hash(original);
            queued=await replacementEditor.UndoReplacementAsync(receipt.Id.ToString("N"),default);
            completed=await Terminal(jobs,queued.Id);
            Assert.True(completed.State==MediaJobState.Completed,completed.Message);
            Assert.Equal(before,Hash(original));Assert.Equal(editedHash,Hash(receipt.Parked));
            var (restoredLibrary,restoredId)=await Indexed(original);
            var restored=await new WebEditorService(restoredLibrary,jobs).InspectAsync(restoredId,default);
            Assert.Equal(new[]{.5,.75},restored.Tracks.Select(t=>t.InitialGain));
            Assert.Equal(details.InitialAudioMix,ClipDetailsStore.Read(new FileInfo(original),details.Game,details.CapturedAt).InitialAudioMix);
        }
        finally { await jobs.StopAsync(); }
    }

    [Fact]
    public async Task L6_10_Real_editor_export_reveals_exact_shell_item_and_rejects_stale_output()
    {
        string dir = media.Out("Jobs reveal, \u96ea");
        Directory.CreateDirectory(dir);
        string original = Path.Combine(dir, "Original clip, \u96ea.mp4");
        File.Copy(media.TwoTracks, original);
        string originalHash = Hash(original);
        var (library, id) = await Indexed(original);
        var jobs = new MediaJobs(new MediaOwnership(), () => 1);
        try
        {
            var editor = new WebEditorService(library, jobs);
            var info = await editor.InspectAsync(id, default);
            var selection = new EditSelection([new(1,3)], null,
                [new(info.Tracks[0].Index,.5)], "mp4","high",null);
            var submitted = await editor.SubmitAsync(id, selection, default);
            var completed = await Terminal(jobs, submitted.Id);
            Assert.True(completed.State == MediaJobState.Completed, completed.Message);
            Assert.True(completed.CanReveal);
            Assert.Equal(1d, completed.Progress);
            string output = Assert.IsType<string>(completed.Output);
            Assert.Equal(dir, Path.GetDirectoryName(output));
            Assert.NotEqual(original, output);
            var actual = await MediaInfo.ProbeAsync(output, localOnly:true);
            Assert.NotNull(actual.Video);
            Assert.Single(actual.Audio);
            Assert.InRange(actual.Duration, 1.9, 2.15);
            double originalLevel = await MediaFixture.BandLevel(original,0,MediaFixture.MicHz,1.1,.5);
            double exportedLevel = await MediaFixture.BandLevel(output,0,MediaFixture.MicHz,.1,.5);
            Assert.InRange(exportedLevel-originalLevel,-8,-4);
            string outputHash = Hash(output);
            string? resolved = null;
            Assert.True(jobs.TryRevealOutput(completed.Id, path =>
            {
                Assert.Equal(output,path);
                MediaJobReveal.WithItem(path,item =>
                {
                    Assert.NotEqual(IntPtr.Zero,item);
                    resolved = path;
                });
            }));
            Assert.Equal(output,resolved);
            Assert.Equal(originalHash,Hash(original));
            Assert.Equal(outputHash,Hash(output));
            string moved = Path.Combine(dir,"Moved actual output.mp4");
            File.Move(output,moved);
            Assert.False(jobs.TryRevealOutput(completed.Id,_ => Assert.Fail("Missing output revealed")));
            File.Copy(original,output);
            Assert.False(jobs.TryRevealOutput(completed.Id,_ => Assert.Fail("Replacement occupant revealed")));
            Assert.True(jobs.DismissTerminal(completed.Id));
            Assert.Empty(jobs.Snapshot());
            Assert.Equal(originalHash,Hash(original));
            Assert.Equal(outputHash,Hash(moved));
            Assert.Equal(originalHash,Hash(output));
            Assert.False(jobs.TryRevealOutput(completed.Id,_ => Assert.Fail("Dismissed output revealed")));
        }
        finally { await jobs.StopAsync(); }
    }

    [Fact]
    public async Task Replacement_and_undo_preserve_verified_original_and_edit()
    {
        var dir = media.Out("replacement");
        Directory.CreateDirectory(dir);
        var path = Path.Combine(dir,"original.mp4");
        File.Copy(media.TwoTracks,path);
        var before = Hash(path);
        var (library,id) = await Indexed(path);
        var jobs = new MediaJobs(new MediaOwnership(),()=>1);
        var store = Replacements(dir);
        try
        {
            var editor = new WebEditorService(library,jobs,replacement:store);
            var info = await editor.InspectAsync(id,default);
            var selection = new EditSelection([new(.5,1.5),new(3,4)],null,
                info.Tracks.Select(t=>new EditTrack(t.Index,1)).ToArray(),"mp4","high",null);
            var replace = await editor.ReplaceAsync(id,selection,default);
            var completed = await Terminal(jobs,replace.Id);
            Assert.True(completed.State == MediaJobState.Completed, completed.Message);
            Assert.True(completed.CanReveal);
            Assert.True(jobs.TryRevealOutput(completed.Id, target => Assert.Equal(path,target)));
            Guid replacedJob = completed.Id;
            var receipt = Assert.Single(store.Available(_=>true));
            Assert.Equal(before,Hash(receipt.Backup));
            Assert.NotEqual(before,Hash(path));
            var editedHash = Hash(path);
            var actual = await MediaInfo.ProbeAsync(path,localOnly:true);
            Assert.InRange(actual.Duration,1.9,2.2);
            Assert.Equal(3,actual.Audio.Count);
            var undo = await editor.UndoReplacementAsync(receipt.Id.ToString("N"),default);
            completed = await Terminal(jobs,undo.Id);
            Assert.True(completed.State == MediaJobState.Completed,completed.Message);
            Assert.Equal(before,Hash(path));
            Assert.Equal(editedHash,Hash(receipt.Parked));
            Assert.True(completed.CanReveal);
            Assert.True(jobs.TryRevealOutput(completed.Id, target => Assert.Equal(path,target)));
            Assert.False(jobs.TryRevealOutput(replacedJob,_ => Assert.Fail("Pre-undo output revealed")));
            Assert.Empty(store.Available(_=>true));
        }
        finally { await jobs.StopAsync(); }
    }

    [Fact]
    public async Task Replacement_failure_rolls_back_and_cancellation_preserves_source()
    {
        var dir = media.Out("replace-failure");
        Directory.CreateDirectory(dir);
        var path = Path.Combine(dir,"original.mp4");
        var stage = Path.Combine(dir,".muninn-tmp-"+Guid.NewGuid().ToString("N")+".mp4");
        File.Copy(media.TwoTracks,path);
        File.Copy(media.ThreeTracks,stage);
        var original = MediaSource.Capture(path);
        var before = Hash(path);
        var after = Hash(stage);
        var details = new ClipDetails(DateTimeOffset.UtcNow,"Fixture","Original");
        var store = new EditorReplacement(Path.Combine(dir,"journal"));   // Legacy receipt: a sibling stage.
        Assert.ThrowsAny<OperationCanceledException>(()=>store.Commit(original,path,stage,details,details,new CancellationToken(true)));
        Assert.Equal(before,Hash(path));
        Assert.Throws<IOException>(()=>store.Commit(original,path,stage,details,details,default,()=>throw new IOException("Injected")));
        Assert.Equal(before,Hash(path));
        Assert.Equal(after,Hash(stage));
        store.RecoverAll(_=>true);
        Assert.Equal(before,Hash(path));
        var pending = Assert.Single(store.Inventory(_=>true));
        Assert.Equal("indexPending",pending.State);
        Assert.Equal(0L,pending.RetainedBytes);
        Assert.False(pending.CanUndo);
        var reconciled = new List<(string Path, FileStamp? Stamp)>();
        Task Sync(string restoredPath, FileStamp? restoredStamp, CancellationToken _)
        {
            reconciled.Add((restoredPath,restoredStamp));
            return reconciled.Count == 1 ? Task.FromException(new IOException("Index unavailable")) : Task.CompletedTask;
        }
        await store.RecoverIndexAsync(_=>true,Sync,default);
        Assert.Single(reconciled);
        Assert.Equal(pending.Id,Assert.Single(store.Inventory(_=>true)).Id);
        Assert.Equal(before,Hash(path));
        await store.RecoverIndexAsync(_=>true,Sync,default);
        Assert.Empty(store.Inventory(_=>true));
        Assert.Equal(before,Hash(path));
        Assert.Equal(after,Hash(stage));
        await store.RecoverIndexAsync(_=>true,Sync,default);
        Assert.Equal(new[]{(path,(FileStamp?)original.Stamp),(path,(FileStamp?)original.Stamp)},reconciled);
    }

    [Fact]
    public async Task Shared_replacement_materializes_and_undo_restores_manifest_without_mutating_pool()
    {
        using var fixture = new SharedPlaybackFixture();
        var (source,manifest) = await fixture.CreateAsync("editor-shared-replacement");
        var sourceHash = Hash(source);
        var manifestHash = Hash(manifest);
        var (library,id) = await Indexed(manifest);
        var jobs = new MediaJobs(new MediaOwnership(),()=>1);
        var store = Replacements(Path.GetDirectoryName(manifest)!);
        try
        {
            var editor = new WebEditorService(library,jobs,replacement:store);
            var queued = await editor.ReplaceAsync(id,new([new(.2,.6),new(1,1.4)],null,[],"mp4","high",null),default);
            var result = await Terminal(jobs,queued.Id);
            Assert.True(result.State==MediaJobState.Completed,result.Message);
            Assert.False(File.Exists(manifest));
            var r=Assert.Single(store.Available(_=>true));
            Assert.Equal(manifestHash,Hash(r.Backup));
            Assert.Equal(sourceHash,Hash(source));
            var output=await MediaInfo.ProbeAsync(r.Output,localOnly:true);
            Assert.InRange(output.Duration,.65,1.0);
            var undo=await editor.UndoReplacementAsync(r.Id.ToString("N"),default);
            result=await Terminal(jobs,undo.Id);
            Assert.True(result.State==MediaJobState.Completed,result.Message);
            Assert.Equal(manifestHash,Hash(manifest));
            Assert.Equal(sourceHash,Hash(source));
            Assert.False(File.Exists(r.Output));
            Assert.Empty(store.Available(_=>true));
        }
        finally { await jobs.StopAsync(); }
    }

    // Host readers are drained only for the file swap: the encode runs without the exclusive hook,
    // and the original is untouched until the hook is granted.
    [Fact]
    public async Task Replacement_and_undo_take_commit_exclusivity_only_after_the_encode()
    {
        string dir = media.Out("editor-commit-exclusivity"); Directory.CreateDirectory(dir);
        string original = Path.Combine(dir, "clip.mp4");
        await MediaFixture.Run(["-f","lavfi","-i","testsrc2=s=320x240:r=30:d=3","-f","lavfi","-i","sine=frequency=440:duration=3",
            "-c:v","libx264","-pix_fmt","yuv420p","-c:a","aac",original]);
        string before = Hash(original);
        var (library, id) = await Indexed(original);
        var jobs = new MediaJobs(new MediaOwnership(), () => 1);
        var store = Replacements(dir);
        TaskCompletionSource entered = new(TaskCreationOptions.RunContinuationsAsynchronously),
            release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        int grants = 0, held = 0;
        var editor = new WebEditorService(library, jobs, replacement: store)
        {
            CommitExclusivity = async ct =>
            {
                Interlocked.Increment(ref grants);
                Interlocked.Exchange(ref held, 1);
                entered.TrySetResult();
                await release.Task.WaitAsync(ct);
                return new Released(() => Interlocked.Exchange(ref held, 0));
            }
        };
        try
        {
            var queued = await editor.ReplaceAsync(id, new([new(.5, 2)], null, [], "mp4", "high", null), default);
            await entered.Task.WaitAsync(TimeSpan.FromMinutes(1));
            Assert.Equal(before, Hash(original));
            Assert.False(jobs.CompletionFor(Guid.ParseExact(queued.Id, "N"))!.IsCompleted);
            release.SetResult();
            var result = await Terminal(jobs, queued.Id);
            Assert.True(result.State == MediaJobState.Completed, result.Message);
            Assert.NotEqual(before, Hash(original));
            Assert.Equal((1, 0), (grants, held));

            var r = Assert.Single(store.Available(_ => true));
            var undo = await editor.UndoReplacementAsync(r.Id.ToString("N"), default);
            result = await Terminal(jobs, undo.Id);
            Assert.True(result.State == MediaJobState.Completed, result.Message);
            Assert.Equal(before, Hash(original));
            Assert.Equal((2, 0), (grants, held));
        }
        finally { release.TrySetResult(); await jobs.StopAsync(); }
    }

    private sealed class Released(Action release) : IDisposable { public void Dispose() => release(); }

    [Theory]
    [InlineData(640, 360, "mp4")]
    [InlineData(360, 640, "mkv")]
    [InlineData(840, 360, "mp4")]
    public async Task Browser_selection_publishes_real_joined_cropped_mixed_media_without_mutating_source(int width, int height, string format)
    {
        var directory = media.Out($"editor-web-{width}-{height}");
        Directory.CreateDirectory(directory);
        var original = Path.Combine(directory, "original.mp4");
        await MediaFixture.Run([
            "-f", "lavfi", "-i", $"testsrc2=size={width}x{height}:rate=30",
            "-f", "lavfi", "-i", $"sine=frequency={MediaFixture.MicHz}:sample_rate=48000",
            "-f", "lavfi", "-i", $"sine=frequency={MediaFixture.DesktopHz}:sample_rate=48000",
            "-t", "6", "-map", "0:v", "-map", "1:a", "-map", "2:a",
            "-c:v", "libx264", "-preset", "ultrafast", "-g", "30", "-pix_fmt", "yuv420p", "-c:a", "aac", original
        ]);
        string hash = Hash(original);
        var (library, id) = await Indexed(original);
        var jobs = new MediaJobs(new MediaOwnership(), () => 1);
        try
        {
            var editor = new WebEditorService(library, jobs);
            var info = await editor.InspectAsync(id, CancellationToken.None);
            Assert.Equal(width, info.Width);
            Assert.Equal(height, info.Height);
            Assert.Equal(2, info.Tracks.Length);
            // Round-trip the exact frontend payload through the strict parser.
            var json = JsonSerializer.SerializeToElement(new
            {
                id, ranges = new[] { new { start = .5, end = 1.5 }, new { start = 3.0, end = 4.0 } },
                crop = new { x = 10, y = 12, w = width - 20, h = height - 24 },
                tracks = new[] { new { index = info.Tracks[0].Index, gain = 1.0 }, new { index = info.Tracks[1].Index, gain = .5 } },
                format, quality = "high", sizeMB = (double?)null
            });
            var parsed = WebEditorService.Parse(json);
            var submitted = await editor.SubmitAsync(parsed.Id, parsed.Selection, CancellationToken.None);
            var result = await Terminal(jobs, submitted.Id);
            Assert.True(result.State == MediaJobState.Completed, result.Message);
            Assert.NotNull(result.Output);
            Assert.Equal(directory, Path.GetDirectoryName(result.Output));
            Assert.NotEqual(original, result.Output);
            var actual = await MediaInfo.ProbeAsync(result.Output, localOnly: true);
            Assert.InRange(actual.Duration, 1.92, 2.12);
            Assert.Equal(width - 20, actual.Video!.Width);
            Assert.Equal(height - 24, actual.Video.Height);
            Assert.Single(actual.Audio);
            double mic = await MediaFixture.BandLevel(result.Output, 0, MediaFixture.MicHz, .25, 1);
            double game = await MediaFixture.BandLevel(result.Output, 0, MediaFixture.DesktopHz, .25, 1);
            Assert.True(mic > -40 && game > -40);
            Assert.InRange(mic - game, 3, 10);
            Assert.Equal(hash, Hash(original));
            Assert.Equal("completed", editor.Snapshot().Single(j => j.Id == submitted.Id).State);
            Assert.DoesNotContain(Directory.EnumerateFiles(directory), p => Path.GetFileName(p).StartsWith(".muninn-tmp-"));
        }
        finally { await jobs.StopAsync(); }
    }

    [Fact]
    public async Task Invalid_selection_and_stale_identity_never_admit_jobs()
    {
        var directory = media.Out("editor-web-invalid");
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, "source.mp4");
        File.Copy(media.TwoTracks, path);
        var (library, id) = await Indexed(path);
        var jobs = new MediaJobs(new MediaOwnership(), () => 1);
        try
        {
            var editor = new WebEditorService(library, jobs);
            var info = await editor.InspectAsync(id, CancellationToken.None);
            var valid = new EditSelection([new(0, 1)], null, [new(info.Tracks[0].Index, 1)], "mp4", "high", null);
            await Assert.ThrowsAsync<ExportException>(() => editor.SubmitAsync(id, valid with { Ranges = [new(0, 2), new(1, 3)] }, CancellationToken.None));
            await Assert.ThrowsAsync<ExportException>(() => editor.SubmitAsync(id, valid with { Crop = new(1, 0, 100, 100) }, CancellationToken.None));
            await Assert.ThrowsAsync<ExportException>(() => editor.SubmitAsync(id, valid with { Tracks = [new(9999, 1)] }, CancellationToken.None));
            await Assert.ThrowsAsync<ExportException>(() => editor.SubmitAsync(id, valid with { Format = "../other" }, CancellationToken.None));
            await Assert.ThrowsAsync<BridgeException>(() => editor.SubmitAsync("not-a-library-id", valid, CancellationToken.None));
            File.Move(path, path + ".parked");
            File.Copy(media.TwoTracks, path);
            await Assert.ThrowsAsync<ExportException>(() => editor.SubmitAsync(id, valid, CancellationToken.None));
            Assert.Empty(jobs.Snapshot());
            Assert.Single(Directory.EnumerateFiles(directory, "*.mp4"));
        }
        finally { await jobs.StopAsync(); }
    }

    [Fact]
    public async Task Cancel_queued_export_leaves_source_and_destination_untouched()
    {
        string directory = media.Out("editor-web-cancel");
        Directory.CreateDirectory(directory);
        string original = Path.Combine(directory, "source.mp4");
        File.Copy(media.TwoTracks, original);
        string hash = Hash(original);
        var (library, id) = await Indexed(original);
        var jobs = new MediaJobs(new MediaOwnership(), () => 1);
        try
        {
            var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var blocker = jobs.Submit(new("Blocker", false, [MediaSource.Capture(original)], Path.Combine(directory, "blocker.mp4"), async (_, ct) =>
            {
                started.TrySetResult();
                await Task.Delay(Timeout.Infinite, ct);
                return "unreachable";
            }));
            await started.Task.WaitAsync(TimeSpan.FromSeconds(10));
            var editor = new WebEditorService(library, jobs);
            var info = await editor.InspectAsync(id, CancellationToken.None);
            var queued = await editor.SubmitAsync(id, new([new(0, 1)], null, [new(info.Tracks[0].Index, 1)], "mp4", "high", null), CancellationToken.None);
            Assert.Equal("queued", editor.Snapshot().Single(j => j.Id == queued.Id).State);
            editor.Cancel(queued.Id);
            Assert.Equal(MediaJobState.Cancelled, (await Terminal(jobs, queued.Id)).State);
            Assert.Equal(hash, Hash(original));
            Assert.Single(Directory.EnumerateFiles(directory, "*.mp4"));
        }
        finally { await jobs.StopAsync(); }
    }
    [Fact]
    public async Task External_player_handoff_uses_verified_saved_clip_and_rejects_invalid_or_changed_source()
    {
        var directory=media.Out("editor-external-player");Directory.CreateDirectory(directory);
        var original=Path.Combine(directory,"clip & spaces.mp4");File.Copy(media.TwoTracks,original);
        var executable=Path.Combine(directory,"fixture player.exe");File.WriteAllText(executable,"not executed");
        var (library,id)=await Indexed(original);var jobs=new MediaJobs(new MediaOwnership(),()=>1);
        try
        {
            var editor=new WebEditorService(library,jobs);
            var launches=new List<System.Diagnostics.ProcessStartInfo>();
            await editor.OpenSavedExternalAsync(id,executable,default,launches.Add);
            var custom=Assert.Single(launches);Assert.False(custom.UseShellExecute);
            Assert.Equal(executable,custom.FileName);Assert.Equal(original,Assert.Single(custom.ArgumentList));
            await editor.OpenSavedExternalAsync(id,null,default,launches.Add);
            Assert.True(launches[1].UseShellExecute);Assert.Equal(original,launches[1].FileName);
            await Assert.ThrowsAsync<IOException>(()=>editor.OpenSavedExternalAsync(id,"missing.exe",default,launches.Add));
            File.AppendAllText(original,"changed");
            await Assert.ThrowsAsync<ExportException>(()=>editor.OpenSavedExternalAsync(id,null,default,launches.Add));
            Assert.Equal(2,launches.Count);Assert.Empty(jobs.Snapshot());
        }
        finally{await jobs.StopAsync();}
    }

    [Fact]
    public async Task Share_prepares_real_selected_ranges_with_no_automatic_clipboard_copy()
    {
        var directory = media.Out("editor-web-share");
        Directory.CreateDirectory(directory);
        var original = Path.Combine(directory, "original.mp4");
        File.Copy(media.TwoTracks, original);
        string hash = Hash(original);
        var (library, id) = await Indexed(original);
        var jobs = new MediaJobs(new MediaOwnership(), () => 1);
        try
        {
            var editor = new WebEditorService(library, jobs);
            var info = await editor.InspectAsync(id, CancellationToken.None);
            var selection = new EditSelection([new(.5, 1.5), new(3, 4)], null,
                [new(info.Tracks[0].Index, 1)], "mp4", "high", null);
            var profile=new SharingProfile(Guid.NewGuid(),"Fixture 2 MB",2);
            await Assert.ThrowsAsync<ExportException>(()=>editor.SubmitAsync(id,selection,CancellationToken.None,shareProfile:profile));
            await Assert.ThrowsAsync<ExportException>(()=>editor.SubmitAsync(id,selection,CancellationToken.None,share:true,shareProfile:profile with{LimitMB=0}));
            Assert.Empty(jobs.Snapshot());
            var result = await editor.SubmitAsync(id, selection, CancellationToken.None, share: true,shareProfile:profile);
            Assert.Contains(profile.Name,result.Name);
            Assert.True(result.Share);
            var terminal = await Terminal(jobs, result.Id);
            Assert.True(terminal.State == MediaJobState.Completed, terminal.Message);
            Assert.True(terminal.Share);
            Assert.NotNull(terminal.Output);
            Assert.InRange(new FileInfo(terminal.Output).Length,1,2_000_000);
            Assert.True(ClipSharing.OwnedSharePath(ClipSharing.Folder, terminal.Output,
                ClipSharing.ReceiptKey(ClipSharing.Folder,terminal.Output)!));
            var actual = await MediaInfo.ProbeAsync(terminal.Output, localOnly: true);
            Assert.InRange(actual.Duration, 1.9, 2.2);
            Assert.Single(actual.Audio);
            Assert.True(await MediaFixture.BandLevel(terminal.Output, 0, MediaFixture.MicHz, .25, 1) > -40);
            Assert.True(await MediaFixture.BandLevel(terminal.Output, 0, MediaFixture.DesktopHz, .25, 1) < -60);
            Assert.Equal(hash, Hash(original));
            // Wrong job ids cannot request clipboard access.
            await Assert.ThrowsAsync<BridgeException>(() => editor.CopyShareAsync(Guid.NewGuid().ToString("N"), CancellationToken.None));
        }
        finally { await jobs.StopAsync(); }
    }

    [Fact]
    public async Task LEGOPEN_Actual_compatible_formats_codecs_and_nonlibrary_outputs()
    {
        var directory=media.Out("legopen-formats");Directory.CreateDirectory(directory);
        string original=Path.Combine(directory,"source.mp4");File.Copy(media.TwoTracks,original);
        string hash=Hash(original);var (library,id)=await Indexed(original);
        var jobs=new MediaJobs(new MediaOwnership(),()=>1);
        var indexed=new List<string>();
        try
        {
            var service=new WebEditorService(library,jobs,indexPublished:(p,_)=>{indexed.Add(p);return Task.CompletedTask;});
            var info=await service.InspectAsync(id,default);
            var selection=new EditSelection([new(1,2.5)],new(0,0,320,180),[new(info.Tracks[0].Index,.75)],"mp4","high",null);
            var available=await VideoEncoders.GetAvailableAsync();
            Assert.Contains("libx264",available);Assert.Contains("libx265",available);Assert.Contains("libvpx-vp9",available);
            await Assert.ThrowsAsync<ExportException>(()=>service.SubmitAsync(id,selection with{Format="webm",NativeEncoder="libx264"},default));
            await Assert.ThrowsAsync<ExportException>(()=>service.SubmitAsync(id,selection with{Format="wav",Tracks=[]},default));
            await Assert.ThrowsAsync<ExportException>(()=>service.SubmitAsync(id,selection with{Format="gif"},default,sizeChoice:new(1,true)));
            Assert.Empty(jobs.Snapshot());
            async Task<MediaInfo> Run(string format,string? encoder)
            {
                var path=Path.Combine(directory,"output."+format);
                var job=await service.SubmitAsync(id,selection with{Format=format,NativeEncoder=encoder},default,exportDestination:path);
                var done=await Terminal(jobs,job.Id);Assert.True(done.State==MediaJobState.Completed,done.Message);
                Assert.Equal(path,done.Output);Assert.Equal(hash,Hash(original));
                var probe=await MediaInfo.ProbeAsync(path,localOnly:true);
                Assert.InRange(probe.Duration,1.25,1.8);
                return probe;
            }
            var mov=await Run("mov","libx265");
            Assert.Equal("hevc",mov.Video!.Codec);Assert.Equal((320,180),(mov.Video.Width,mov.Video.Height));Assert.Single(mov.Audio);
            var webm=await Run("webm","libvpx-vp9");
            Assert.Equal("vp9",webm.Video!.Codec);Assert.Equal("opus",Assert.Single(webm.Audio).Codec);
            var (movLibrary,movId)=await Indexed(mov.Path);
            var sourceService=new WebEditorService(movLibrary,jobs);
            var movInfo=await sourceService.InspectAsync(movId,default);
            var originalFormat=new EditSelection([new(0,1)],null,[new(movInfo.Tracks[0].Index,1)],"source","high",null);
            var sourceJob=await sourceService.SubmitAsync(movId,originalFormat,default,exportDestination:Path.Combine(directory,"same-source.mov"));
            var sourceDone=await Terminal(jobs,sourceJob.Id);Assert.True(sourceDone.State==MediaJobState.Completed,sourceDone.Message);
            Assert.Equal("hevc",(await MediaInfo.ProbeAsync(sourceDone.Output!,localOnly:true)).Video!.Codec);
            Assert.Contains("libsvtav1",available);
            var av1Path=Path.Combine(directory,"av1.mp4");
            var av1Job=await service.SubmitAsync(id,selection with{NativeEncoder="libsvtav1"},default,exportDestination:av1Path);
            var av1Done=await Terminal(jobs,av1Job.Id);Assert.True(av1Done.State==MediaJobState.Completed,av1Done.Message);
            Assert.Equal("av1",(await MediaInfo.ProbeAsync(av1Path,localOnly:true)).Video!.Codec);
            var gif=await Run("gif",null);Assert.Equal("gif",gif.Video!.Codec);Assert.Empty(gif.Audio);
            foreach(var (format,codec) in new[]{("mp3","mp3"),("m4a","aac"),("wav","pcm_s16le"),("flac","flac"),("opus","opus")})
            {
                var output=await Run(format,null);Assert.Null(output.Video);Assert.Equal(codec,Assert.Single(output.Audio).Codec);
                Assert.True(await MediaFixture.BandLevel(output.Path,0,MediaFixture.MicHz,.2,.5)>-40);
            }
            Assert.Equal(3,indexed.Count);
            var share=await service.SubmitAsync(id,selection with{Format="wav"},default,share:true,shareProfile:new(Guid.NewGuid(),"Fixture",4));
            var shared=await Terminal(jobs,share.Id);Assert.True(shared.State==MediaJobState.Completed,shared.Message);
            var copy=await MediaInfo.ProbeAsync(shared.Output!,localOnly:true);Assert.Equal("h264",copy.Video!.Codec);Assert.Single(copy.Audio);
            Assert.Equal(hash,Hash(original));
        }
        finally{await jobs.StopAsync();}
    }

    [Fact]
    public async Task LEGED_Adaptive_one_time_size_changes_actual_resolution_without_changing_draft_and_replacement_is_reversible()
    {
        string dir=media.Out("leged");Directory.CreateDirectory(dir);
        string original=Path.Combine(dir,"source.mp4");
        await MediaFixture.Run(["-f","lavfi","-i","testsrc2=size=1280x720:rate=30","-f","lavfi","-i","sine=frequency=500:sample_rate=48000",
            "-t","5","-c:v","libx264","-preset","ultrafast","-crf","15","-c:a","aac",original]);
        string hash=Hash(original);var (library,id)=await Indexed(original);
        var jobs=new MediaJobs(new MediaOwnership(),()=>1);var journal=Replacements(dir);
        try
        {
            var service=new WebEditorService(library,jobs,replacement:journal);
            var info=await service.InspectAsync(id,default);
            var parts=EditorParts.FromLegacy([new(1,4)],null).Add(info.Duration,0).WithRanges([new(1,4),new(0,2)]);
            var selection=parts.Project(new EditSelection(parts.Ranges,parts.Selected.Crop,[new(info.Tracks[0].Index,1)],"mp4","size",30));
            var choice=new ExportSizeChoice(.55,true);
            var source=await MediaInfo.ProbeAsync(original,localOnly:true);
            var details=new ClipDetails(DateTimeOffset.UtcNow,"Fixture","Adaptive");
            var fixedPlan=EditorExportService.Plan(source,details,selection,"fixture.mp4",sizeChoice:choice with{Adaptive=false});
            var adaptivePlan=EditorExportService.Plan(source,details,selection,"fixture.mp4",sizeChoice:choice);
            Assert.Equal(0,fixedPlan.MaxShortSide);Assert.InRange(adaptivePlan.MaxShortSide,360,480);
            Assert.True(adaptivePlan.AdaptiveSize);Assert.Equal(550000L,adaptivePlan.SizeCeilingBytes);
            Assert.Null(EditorExportService.Plan(source,details,selection,"fixture.mp4",sizeChoice:new(null,false)).SizeCeilingBytes);
            await Assert.ThrowsAsync<ExportException>(()=>service.SubmitAsync(id,selection,default,sizeChoice:new(0,true)));
            await Assert.ThrowsAsync<ExportException>(()=>service.SubmitAsync(id,selection,default,share:true,sizeChoice:choice));
            Assert.Empty(jobs.Snapshot());
            async Task<string> Completed(WebExportJob job)
            {
                var result=await Terminal(jobs,job.Id);Assert.True(result.State==MediaJobState.Completed,result.Message);return Assert.IsType<string>(result.Output);
            }
            string output=await Completed(await service.SubmitAsync(id,selection,default,sizeChoice:choice));
            var actual=await MediaInfo.ProbeAsync(output,localOnly:true);
            Assert.InRange(actual.Duration,4.85,5.2);Assert.InRange(actual.Video!.Height,2,480);
            Assert.InRange(actual.Size,1,550000);Assert.Single(actual.Audio);
            Assert.True(await MediaFixture.BandLevel(output,0,500,.3,.5)>-40);
            Assert.Equal("size",selection.Quality);Assert.Equal(30,selection.SizeMB);
            Assert.Equal(hash,Hash(original));
            string noCap=await Completed(await service.SubmitAsync(id,selection,default,exportDestination:Path.Combine(dir,"no-cap.mp4"),sizeChoice:new(null,false)));
            var uncapped=await MediaInfo.ProbeAsync(noCap,localOnly:true);
            Assert.Equal((1280,720),(uncapped.Video!.Width,uncapped.Video.Height));
            // Actual separate output also receives the per-output adaptive cap.
            string separate=await Completed(await service.SubmitAsync(id,parts.Single(selection,0),default,partNumber:1,sizeChoice:new(.35,true)));
            var single=await MediaInfo.ProbeAsync(separate,localOnly:true);
            Assert.InRange(single.Size,1,350000);Assert.InRange(single.Duration,2.9,3.2);
            Assert.True(single.Video!.Height<720);
            var replaced=await Completed(await service.ReplaceAsync(id,selection,default,choice));
            Assert.Equal(original,replaced);var receipt=Assert.Single(journal.Available(_=>true));
            Assert.Equal(hash,Hash(receipt.Backup));var edited=await MediaInfo.ProbeAsync(original,localOnly:true);
            Assert.InRange(edited.Size,1,550000);Assert.InRange(edited.Video!.Height,2,480);
            await Completed(await service.UndoReplacementAsync(receipt.Id.ToString("N"),default));
            Assert.Equal(hash,Hash(original));
        }
        finally{await jobs.StopAsync();}
    }

    [Fact]
    public async Task ED05_One_off_export_and_share_preserve_order_overlap_source_and_defaults()
    {
        var directory=media.Out("ed05");Directory.CreateDirectory(directory);
        var original=Path.Combine(directory,"original.mp4");File.Copy(media.TwoTracks,original);
        string hash=Hash(original);
        var details=new ClipDetails(DateTimeOffset.UtcNow,"Fixture","Export journey"){Bookmarks=[new(2,"Repeated")]};
        var (library,id)=await Indexed(original,details);
        var jobs=new MediaJobs(new MediaOwnership(),()=>1);
        var indexed=new List<string>();
        try
        {
            var editor=new WebEditorService(library,jobs,indexPublished:(p,_)=>{indexed.Add(p);return Task.CompletedTask;});
            var info=await editor.InspectAsync(id,default);
            var parts=EditorParts.FromLegacy([new(1,3)],new(0,0,320,180)).Add(info.Duration,0)
                .WithRanges([new(1,3),new(0,2.5)]).WithCrop(new(80,40,240,160));
            var selection=parts.Project(new EditSelection(parts.Ranges,parts.Selected.Crop,[new(info.Tracks[0].Index,.75)],"mp4","high",null));
            async Task<string> Complete(WebExportJob job)
            {
                var result=await Terminal(jobs,job.Id);Assert.True(result.State==MediaJobState.Completed,result.Message);
                return Assert.IsType<string>(result.Output);
            }
            var exportDir=media.Out("ed05-out");Directory.CreateDirectory(exportDir);
            string destination=Path.Combine(exportDir,"chosen.mp4"),occupied=Path.Combine(exportDir,"occupied.mp4");
            File.WriteAllText(occupied,"foreign");
            await Assert.ThrowsAsync<ExportException>(()=>editor.SubmitAsync(id,selection,default,exportDestination:original));
            await Assert.ThrowsAsync<ExportException>(()=>editor.SubmitAsync(id,selection,default,exportDestination:occupied));
            await Assert.ThrowsAsync<ExportException>(()=>editor.SubmitAsync(id,selection,default,exportDestination:Path.Combine(exportDir,"wrong.mkv")));
            await Assert.ThrowsAsync<ExportException>(()=>editor.SubmitAsync(id,selection,default,share:true,exportDestination:destination));
            var managed=Muninn.Library.ManagedLibraryArea.Ensure(exportDir);
            string internalFile=Path.Combine(managed.PrepareDirectory(Muninn.Library.ManagedLibraryArea.DeletedFolder),"not-public.mp4");
            await Assert.ThrowsAsync<ExportException>(()=>editor.SubmitAsync(id,selection,default,exportDestination:internalFile));
            Assert.False(File.Exists(internalFile));
            Assert.Empty(jobs.Snapshot());
            var output=await Complete(await editor.SubmitAsync(id,selection,default,exportDestination:destination));
            Assert.Equal(destination,output);Assert.Empty(indexed);
            var actual=await MediaInfo.ProbeAsync(output,localOnly:true);
            Assert.InRange(actual.Duration,4.4,4.7);Assert.Equal((320,180),(actual.Video!.Width,actual.Video.Height));Assert.Single(actual.Audio);
            var saved=ClipDetailsStore.Read(new FileInfo(output),details.Game,details.CapturedAt);
            Assert.Equal(new[]{1d,4d},saved.Bookmarks.Select(b=>b.Seconds));
            for(int i=0;i<parts.Parts.Length;i++)
            {
                var separate=await Complete(await editor.SubmitAsync(id,parts.Single(selection,i),default,partNumber:i+1));
                Assert.Contains($"part {i+1:00}",Path.GetFileName(separate));
                var probe=await MediaInfo.ProbeAsync(separate,localOnly:true);
                var part=parts.Parts[i];Assert.InRange(probe.Duration,part.Range.End-part.Range.Start-.1,part.Range.End-part.Range.Start+.2);
                Assert.Equal((part.Crop!.W,part.Crop.H),(probe.Video!.Width,probe.Video.Height));Assert.Single(probe.Audio);
                Assert.True(await MediaFixture.BandLevel(separate,0,MediaFixture.MicHz,.25,.5)>-40);
                Assert.True(await MediaFixture.BandLevel(separate,0,MediaFixture.DesktopHz,.25,.5)<-55);
            }
            Assert.Equal(2,indexed.Count);
            var profile=new SharingProfile(Guid.NewGuid(),"Custom",4);
            var profilesBefore=SharingProfiles.Get(AppSettings.Current);
            var defaultsBefore=(AppSettings.Current.DefaultShareProfile,AppSettings.Current.ShareSizeMB,AppSettings.Current.NativeDefaultExportAction);
            var editedShare=await Complete(await editor.SubmitAsync(id,selection,default,share:true,shareProfile:profile));
            Assert.InRange((await MediaInfo.ProbeAsync(editedShare,localOnly:true)).Duration,4.4,4.7);
            Assert.InRange(new FileInfo(editedShare).Length,1,4_000_000);
            var originalShare=await Complete(await editor.SubmitSavedShareAsync(id,profile,default));
            var shared=await MediaInfo.ProbeAsync(originalShare,localOnly:true);
            Assert.InRange(shared.Duration,info.Duration-.1,info.Duration+.2);
            Assert.Equal((info.Width,info.Height),(shared.Video!.Width,shared.Video.Height));
            Assert.InRange(new FileInfo(originalShare).Length,1,4_000_000);
            Assert.Equal(profilesBefore,SharingProfiles.Get(AppSettings.Current));
            Assert.Equal(defaultsBefore,(AppSettings.Current.DefaultShareProfile,AppSettings.Current.ShareSizeMB,AppSettings.Current.NativeDefaultExportAction));
            Assert.Equal("foreign",File.ReadAllText(occupied));Assert.Equal(hash,Hash(original));
            Assert.Equal(2,indexed.Count); // shares and outside-library Save As are not indexed
        }
        finally{await jobs.StopAsync();}
    }

    [Fact]
    public async Task Shared_editor_exports_verified_logical_time_without_changing_manifest_or_pool()
    {
        using var fixture = new SharedPlaybackFixture();
        var (source, manifest) = await fixture.CreateAsync("editor-shared");
        string originalHash = Hash(source), manifestHash = Hash(manifest);
        var (library, id) = await Indexed(manifest);
        var jobs = new MediaJobs(new MediaOwnership(), () => 1);
        try
        {
            var editor = new WebEditorService(library, jobs);
            var info = await editor.InspectAsync(id, CancellationToken.None);
            Assert.Equal(160, info.Width);
            Assert.Equal(90, info.Height);
            Assert.Equal(1.5, info.Duration);
            await Assert.ThrowsAsync<ExportException>(()=>editor.OpenSavedExternalAsync(id,null,default,_=>Assert.Fail("Manifest must not launch externally.")));
            var result = await editor.SubmitAsync(id, new([new(.2, .6), new(1, 1.4)], null, [], "mp4", "high", null), CancellationToken.None);
            var finished = await Terminal(jobs, result.Id);
            Assert.True(finished.State == MediaJobState.Completed, finished.Message);
            Assert.NotNull(finished.Output);
            var actual = await MediaInfo.ProbeAsync(finished.Output, localOnly: true);
            Assert.InRange(actual.Duration, .65, 1.0);
            Assert.Equal(160, actual.Video!.Width);
            Assert.Equal(90, actual.Video.Height);
            Assert.Equal(originalHash, Hash(source));
            Assert.Equal(manifestHash, Hash(manifest));
        }
        finally { await jobs.StopAsync(); }
    }

    [Fact]
    public async Task Browser_drafts_roundtrip_through_existing_index_and_reject_stale_revision()
    {
        string directory = media.Out("editor-draft-web");
        Directory.CreateDirectory(directory);
        string path = Path.Combine(directory, "original.mp4");
        File.Copy(media.TwoTracks, path);
        string hash = Hash(path);
        var (library, id) = await Indexed(path);
        var jobs = new MediaJobs(new MediaOwnership(), () => 1);
        try
        {
            var index = new Muninn.Library.LibraryIndex(Path.Combine(directory, "test-index.sqlite3"));
            var editor = new WebEditorService(library, jobs);
            var drafts = new WebEditDraftService(library, editor,
                s => index.ReadEditDraftAsync(s.Path, s.Stamp),
                (s, previous, draft, ct) => index.SaveEditDraftAsync(s.Path, s.Stamp, previous, draft, ct));
            var info = await editor.InspectAsync(id, default);
            Assert.Null((await drafts.ReadAsync(id, default)).Revision);
            var selected = new EditSelection([new(.5, 1.5),new(3,4)], new(0,0,100,100), [new(info.Tracks[0].Index,.5)],"mp4","high",null)
            {
                DisabledTrackGains = new Dictionary<int, double> { [info.Tracks[1].Index] = .375 }
            };
            var first = await drafts.SaveAsync(id, selected, null, 1, default);
            Assert.NotNull(first.Revision);
            var stored = await index.ReadEditDraftAsync(path, MediaSource.Capture(path).Stamp);
            Assert.NotNull(stored?.State);
            Assert.Equal(2, stored.State.StorageVersion);
            Assert.Equal(selected.Ranges, stored.State.KeptRanges.ToArray());
            Assert.Equal(2, stored.State.Tracks.Length);
            Assert.Single(stored.State.Tracks, t => t.Include);
            Assert.Equal(.375, Assert.Single(stored.State.Tracks, t => !t.Include).Volume);
            var reopenedIndex = new Muninn.Library.LibraryIndex(Path.Combine(directory, "test-index.sqlite3"));
            var fresh = new WebEditDraftService(library, editor,
                s => reopenedIndex.ReadEditDraftAsync(s.Path,s.Stamp),
                (s,p,d,ct) => reopenedIndex.SaveEditDraftAsync(s.Path,s.Stamp,p,d,ct));
            var restored = await fresh.ReadAsync(id, default);
            Assert.Equal(first.Revision,restored.Revision);
            Assert.Equal(first.Selection!.Ranges,restored.Selection!.Ranges);
            Assert.Equal(first.Selection.Crop,restored.Selection.Crop);
            Assert.Equal(first.Selection.Tracks,restored.Selection.Tracks);
            Assert.Equal(.375,restored.Selection.DisabledTrackGains[info.Tracks[1].Index]);
            Assert.Equal(1,restored.Position);
            await Assert.ThrowsAsync<BridgeException>(()=>fresh.SaveAsync(id,selected,null,0,default));
            var native=await fresh.ReadAsync(id,default,native:true);
            var parts=native.Selection!.NativeParts!.Add(info.Duration,1).WithCrop(new(20,10,200,100));
            parts=parts.Move(parts.SelectedId,0);
            var saved=await fresh.SaveAsync(id,parts.Project(selected),native.Revision,2,default);
            var reopened=new Muninn.Library.LibraryIndex(Path.Combine(directory,"test-index.sqlite3"));
            var verified=new WebEditDraftService(library,editor,s=>reopened.ReadEditDraftAsync(s.Path,s.Stamp),
                (s,p,d,ct)=>reopened.SaveEditDraftAsync(s.Path,s.Stamp,p,d,ct));
            var actual=await verified.ReadAsync(id,default,native:true);
            Assert.Equal(saved.Revision,actual.Revision);
            Assert.Equal(parts.Parts,actual.Selection!.NativeParts!.Parts);
            Assert.Equal(parts.SelectedId,actual.Selection.NativeParts.SelectedId);
            Assert.Equal(.375,actual.Selection.DisabledTrackGains[info.Tracks[1].Index]);
            await Assert.ThrowsAsync<BridgeException>(()=>verified.ReadAsync(id,default));
            await Assert.ThrowsAsync<BridgeException>(()=>verified.SaveAsync(id,selected,actual.Revision,0,default));
            Assert.Equal(hash,Hash(path));
        }
        finally { await jobs.StopAsync(); }
    }

    [Fact]
    public async Task Actual_filmstrip_and_waveform_are_source_bound_and_not_placeholders()
    {
        var directory = media.Out("editor-visual-data");
        Directory.CreateDirectory(directory);
        string path = Path.Combine(directory, "moving.mp4");
        await MediaFixture.Run([
            "-f", "lavfi", "-i", "testsrc2=size=160x90:rate=30",
            "-f", "lavfi", "-i", "sine=frequency=440:sample_rate=48000",
            "-t", "3", "-map", "0:v", "-map", "1:a",
            "-c:v", "libx264", "-preset", "ultrafast", "-pix_fmt", "yuv420p", "-c:a", "aac", path
        ]);
        var file = new FileInfo(path);
        var captured = new DateTimeOffset(file.CreationTimeUtc);
        var clip = new ClipItem(file, new ClipDetails(captured,"Fixture","moving"),new ClipHeader(3,captured));
        var library = new LibraryPageService(_=>Task.FromResult(new LibrarySnapshot([clip],1)),()=>1,
            c=>MediaSource.Capture(c.Path),new SessionMediaRegistry(),()=>[directory],
            probe:(p,ct)=>MediaInfo.ProbeAsync(p,ct,localOnly:true),thumbnails:true);
        string id=(await library.PageAsync(new(0,10,"",true,false),1,default)).Items.Single().Id;
        string url=$"https://muninn-media.invalid/media/filmstrip/{id}/0.jpg";
        Assert.True(WebThumbnailRoute.TryParseFilmstrip(url,out string parsed,out int sample));
        Assert.Equal(id,parsed);
        Assert.Equal(0,sample);
        Assert.False(WebThumbnailRoute.TryParseFilmstrip(url.Replace("0.jpg","8.jpg"),out _,out _));
        Assert.False(WebThumbnailRoute.TryParseFilmstrip(url+"?x=1",out _,out _));
        var first=await library.ThumbnailAsync(id,480,default,0);
        var last=await library.ThumbnailAsync(id,480,default,7);
        Assert.NotNull(first);
        Assert.NotNull(last);
        Assert.True(first.Length>100 && last.Length>100);
        Assert.False(first.SequenceEqual(last));
        var jobs=new MediaJobs(new MediaOwnership(),()=>1);
        try
        {
            var editor=new WebEditorService(library,jobs);
            var info=await editor.InspectAsync(id,default);
            var peaks=await editor.WaveformAsync(id,Assert.Single(info.Tracks).Index,default);
            Assert.InRange(peaks.Length,1,768);
            Assert.Contains(peaks,p=>p>.05f);
            Assert.All(peaks,p=>Assert.InRange(p,0,1));
            await Assert.ThrowsAsync<BridgeException>(()=>editor.WaveformAsync(id,9999,default));
            File.Move(path,path+".parked");
            File.Copy(media.TwoTracks,path);
            Assert.Null(await library.ThumbnailAsync(id,480,default,0));
        }
        finally { await jobs.StopAsync(); }
    }

    private sealed class WaveformSink : IBridgeTransport
    {
        public string? Reply { get; private set; }
        public void Send(string json) => Reply=json;
    }
    private sealed class NoWindow : IWebHostWindow
    {
        public void Minimize() { }
        public void ToggleMaximize() { }
        public void CloseUi() { }
    }

    [Fact]
    public async Task Waveform_wire_contract_for_real_decoded_audio()
    {
        var (library,id)=await Indexed(media.TwoTracks);
        var jobs=new MediaJobs(new MediaOwnership(),()=>1);
        try
        {
            var editor=new WebEditorService(library,jobs);
            var info=await editor.InspectAsync(id,default);
            var lifecycle=new WebHostLifecycle();
            lifecycle.TryBeginCreate();lifecycle.BeginNavigate();
            var sink=new WaveformSink();
            var snapshot=new AppSnapshotService(()=>new("off",false,"",null),
                ()=>new(false,60,"Dark","Separate"),()=>new([],false),library.SummaryAsync);
            using var session=new WebBridgeSession(sink,lifecycle,snapshot,library,new NoWindow(),a=>a(),editor:editor);
            var request=JsonSerializer.Serialize(new {v=1,id="wire-wave",method="editor.waveform",@params=new {id,index=info.Tracks[0].Index}});
            await session.HandleAsync(request,BridgeProtocol.Document);
            Assert.NotNull(sink.Reply);
            using var doc=JsonDocument.Parse(sink.Reply);
            Assert.True(doc.RootElement.GetProperty("ok").GetBoolean());
            var peaks=doc.RootElement.GetProperty("result").GetProperty("peaks").Deserialize<float[]>()!;
            Assert.InRange(peaks.Length,1,768);
            Assert.Contains(peaks,p=>p>.05f);
            Assert.All(peaks,p=>Assert.InRange(p,0,1));
            // Explicit cross-language gate consumes the exact production session response,
            // plus the previous envelope shape using the same actual decoded peaks.
            if(Environment.GetEnvironmentVariable("MUNINN_WAVEFORM_CONTRACT_FILE") is {Length:>0} path)
                File.WriteAllText(path,JsonSerializer.Serialize(new {fixedWire=sink.Reply,legacyWire=BridgeProtocol.Success("wire-wave",peaks)}));
        }
        finally { await jobs.StopAsync(); }
    }


    [Fact]
    public async Task AC_Q01_Native_reset_and_undo_roundtrip_SQLite_and_actual_export()
    {
        string directory=media.Out("ac-q01-reset");
        Directory.CreateDirectory(directory);
        string path=Path.Combine(directory,"original.mp4");
        File.Copy(media.TwoTracks,path);
        string hash=Hash(path);
        var (library,id)=await Indexed(path);
        var jobs=new MediaJobs(new MediaOwnership(),()=>1);
        try
        {
            var editor=new WebEditorService(library,jobs);
            var info=await editor.InspectAsync(id,default);
            var database=Path.Combine(directory,"draft.sqlite3");
            WebEditDraftService Drafts()
            {
                var index=new Muninn.Library.LibraryIndex(database);
                return new(library,editor,s=>index.ReadEditDraftAsync(s.Path,s.Stamp),
                    (s,p,d,ct)=>index.SaveEditDraftAsync(s.Path,s.Stamp,p,d,ct));
            }
            var parts=EditorParts.FromLegacy([new(.5,1.5),new(3,4)],null).Select(1).WithCrop(new(20,10,320,180));
            var edited=parts.Project(new EditSelection(parts.Ranges,parts.Selected.Crop,[new(info.Tracks[0].Index,.35)],"mp4","high",null)
                {DisabledTrackGains=new Dictionary<int,double>{{info.Tracks[1].Index,.6}}});
            var saved=await Drafts().SaveAsync(id,edited,null,3.2,default);
            var loaded=await Drafts().ReadAsync(id,default,native:true);
            Assert.Equal(parts.Parts,loaded.Selection!.NativeParts!.Parts);
            var selection=loaded.Selection.NativeParts.Project(edited with{Tracks=loaded.Selection.Tracks,DisabledTrackGains=loaded.Selection.DisabledTrackGains});
            var completion=new TaskCompletionSource<(EditSelection Reset,EditSelection Undo,EditSelection Redo)>(TaskCreationOptions.RunContinuationsAsynchronously);
            var sta=new Thread(()=>
            {
                try
                {
                    using var view=new Muninn.NativeUi.NativeEditView(info,selection,null!,id,default);
                    view.SetPosition(3.2);view.Timeline.SetView(1,5);
                    view.ResetEdits();var reset=view.Selection;
                    Assert.Equal((1d,5d),(view.Timeline.ViewStart,view.Timeline.ViewEnd));
                    view.Undo();var undo=view.Selection;
                    view.Redo();var redo=view.Selection;
                    completion.SetResult((reset,undo,redo));
                }
                catch(Exception ex){completion.SetException(ex);}
            }){IsBackground=true};
            sta.SetApartmentState(ApartmentState.STA);sta.Start();
            var snapshots=await completion.Task.WaitAsync(TimeSpan.FromSeconds(20));
            var resetSaved=await Drafts().SaveAsync(id,snapshots.Reset,saved.Revision,3.2,default);
            var resetRead=await Drafts().ReadAsync(id,default,native:true);
            Assert.Equal(resetSaved.Revision,resetRead.Revision);
            Assert.Equal(new[]{new MediaRange(0,info.Duration)},resetRead.Selection!.Ranges);
            Assert.Null(resetRead.Selection.Crop);Assert.Empty(resetRead.Selection.DisabledTrackGains);
            Assert.Equal(info.Tracks.Select(t=>new EditTrack(t.Index,1)),resetRead.Selection.Tracks);
            Assert.Equal(3.2,resetRead.Position);
            var undoSaved=await Drafts().SaveAsync(id,snapshots.Undo,resetRead.Revision,3.2,default);
            var undoRead=await Drafts().ReadAsync(id,default,native:true);
            Assert.Equal(undoSaved.Revision,undoRead.Revision);
            Assert.Equal(parts.Parts,undoRead.Selection!.NativeParts!.Parts);
            Assert.Equal(parts.SelectedId,undoRead.Selection.NativeParts.SelectedId);
            Assert.Equal(edited.Tracks,undoRead.Selection.Tracks);
            Assert.Equal(.6,undoRead.Selection.DisabledTrackGains[info.Tracks[1].Index]);
            var finalSaved=await Drafts().SaveAsync(id,snapshots.Redo,undoRead.Revision,3.2,default);
            var finalRead=await Drafts().ReadAsync(id,default,native:true);
            Assert.Equal(finalSaved.Revision,finalRead.Revision);
            Assert.Equal(resetRead.Selection.NativeParts!.Parts,finalRead.Selection!.NativeParts!.Parts);
            Assert.Equal(resetRead.Selection.Tracks,finalRead.Selection.Tracks);
            var export=await editor.SubmitAsync(id,snapshots.Redo,default);
            var terminal=await Terminal(jobs,export.Id);
            Assert.True(terminal.State==MediaJobState.Completed,terminal.Message);
            var output=Assert.IsType<string>(terminal.Output);
            var decoded=await MediaInfo.ProbeAsync(output,localOnly:true);
            Assert.Equal((info.Width,info.Height),(decoded.Video!.Width,decoded.Video.Height));
            Assert.InRange(decoded.Duration,info.Duration-.15,info.Duration+.15);
            Assert.Single(decoded.Audio);
            Assert.True(await MediaFixture.BandLevel(output,0,MediaFixture.MicHz,.25,1)>-40);
            Assert.True(await MediaFixture.BandLevel(output,0,MediaFixture.DesktopHz,.25,1)>-40);
            var (code,_,stderr)=await Proc.RunAsync(Deps.FFmpeg!,[
                "-hide_banner","-nostdin","-i",path,"-i",output,"-lavfi",
                "[0:v]trim=end_frame=1,setpts=PTS-STARTPTS[a];[1:v]trim=end_frame=1,setpts=PTS-STARTPTS[b];[a][b]ssim",
                "-frames:v","1","-an","-f","null","-"]);
            Assert.Equal(0,code);
            var similarity=System.Text.RegularExpressions.Regex.Match(stderr,@"All:([0-9.]+)");
            Assert.True(similarity.Success,stderr);
            Assert.InRange(double.Parse(similarity.Groups[1].Value,System.Globalization.CultureInfo.InvariantCulture),.90,1);
            Assert.Equal(hash,Hash(path));
        }
        finally{await jobs.StopAsync();}
    }

    private sealed class FinishSoundGeometry : ISurfaceGeometry
    {
        public bool TryMap(PlaybackLayoutRequest layout,out DeviceRect rect){rect=default;return false;}
    }

    [Fact]
    public async Task FINISH_R02_Real_added_sound_controls_draft_preview_export_and_source_identity()
    {
        string folder=media.Out("finish-added-sound");
        Directory.CreateDirectory(folder);
        string video=Path.Combine(folder,"video.mp4"),soundPath=Path.Combine(folder,"added.wav");
        File.Copy(media.TwoTracks,video);
        // Distinct first tone proves trim is applied rather than merely shifted.
        await MediaFixture.Run(["-f","lavfi","-i","sine=frequency=7000:sample_rate=48000:duration=1",
            "-f","lavfi","-i","sine=frequency=5000:sample_rate=48000:duration=2",
            "-filter_complex","[0:a][1:a]concat=n=2:v=0:a=1[a]","-map","[a]","-c:a","pcm_s16le",soundPath]);
        string videoHash=Hash(video),soundHash=Hash(soundPath);
        var (library,id)=await Indexed(video);
        var jobs=new MediaJobs(new MediaOwnership(),()=>1);
        try
        {
            var service=new WebEditorService(library,jobs);
            var info=await service.InspectAsync(id,default);
            var imported=await EditorSound.ImportAsync(soundPath,2,info.Duration,default);
            Assert.InRange(imported.SourceDuration,2.99,3.01);
            var parts=EditorParts.FromLegacy([new(.5,5.5)],null);
            var original=parts.Project(new EditSelection(parts.Ranges,null,info.Tracks.Select(t=>new EditTrack(t.Index,1)).ToArray(),"mp4","high",null));
            var completion=new TaskCompletionSource<(EditSelection Edit,EditSelection Removed)>(TaskCreationOptions.RunContinuationsAsynchronously);
            var sta=new Thread(()=>
            {
                try
                {
                    using var view=new Muninn.NativeUi.NativeEditView(info,original,null!,id,default);
                    view.SelectTab("Audio");var inspector=view.Inspector;
                    inspector.Measure(new System.Windows.Size(330,900));inspector.Arrange(new System.Windows.Rect(0,0,330,900));inspector.UpdateLayout();
                    IEnumerable<T> All<T>(System.Windows.DependencyObject root)where T:System.Windows.DependencyObject
                    {
                        if(root is T item)yield return item;
                        for(int i=0;i<System.Windows.Media.VisualTreeHelper.GetChildrenCount(root);i++)
                            foreach(var child in All<T>(System.Windows.Media.VisualTreeHelper.GetChild(root,i)))yield return child;
                    }
                    T Find<T>(string aid)where T:System.Windows.FrameworkElement=>All<T>(inspector).Single(c=>System.Windows.Automation.AutomationProperties.GetAutomationId(c)==aid);
                    void Click(string aid)=>Find<System.Windows.Controls.Button>(aid).RaiseEvent(new System.Windows.RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
                    // No real file picker or physical input: deliver the generated, verified
                    // import result through the actual editor request event.
                    view.ChooseSoundRequested+=()=>Assert.True(view.SetSound(imported));
                    var addAudio=Find<System.Windows.Controls.Button>("AddExternalSound");
                    Assert.Equal("Add audio…",System.Windows.Automation.AutomationProperties.GetName(addAudio));
                    Assert.True(addAudio.IsEnabled);
                    Click("AddExternalSound");
                    inspector.UpdateLayout();
                    Assert.Equal(imported,view.Selection.Sound);
                    Find<System.Windows.Controls.TextBox>("SoundOffset").Text="2";
                    Find<System.Windows.Controls.TextBox>("SoundTrimStart").Text="1.1";
                    Find<System.Windows.Controls.TextBox>("SoundTrimLength").Text="1.5";
                    Find<System.Windows.Controls.TextBox>("SoundGain").Text="50";
                    Click("ApplyExternalSound");
                    var edited=view.Selection;
                    Assert.Equal(imported with{Offset=2,TrimStart=1.1,TrimLength=1.5,Gain=.5},edited.Sound);
                    Assert.True(view.PreviewingEdits);
                    view.Undo();Assert.Equal(imported,view.Selection.Sound);
                    view.Redo();Assert.Equal(edited.Sound,view.Selection.Sound);
                    Click("RemoveExternalSound");Assert.Null(view.Selection.Sound);
                    var removed=view.Selection;
                    view.Undo();Assert.Equal(edited.Sound,view.Selection.Sound);
                    Assert.Equal(parts.Parts,view.Parts.Parts);
                    view.AddRangeAt(1);Assert.Equal(2,view.Selection.Ranges.Length);Assert.Equal(edited.Sound,view.Selection.Sound);
                    view.Undo();Assert.Single(view.Selection.Ranges);Assert.Equal(edited.Sound,view.Selection.Sound);
                    completion.SetResult((edited,removed));
                }
                catch(Exception ex){completion.SetException(ex);}
            }){IsBackground=true};
            sta.SetApartmentState(ApartmentState.STA);sta.Start();
            var snapshots=await completion.Task.WaitAsync(TimeSpan.FromSeconds(20));
            var sound=snapshots.Edit.Sound!;
            string database=Path.Combine(folder,"draft.sqlite3");
            WebEditDraftService Drafts()
            {
                var index=new Muninn.Library.LibraryIndex(database);
                return new(library,service,s=>index.ReadEditDraftAsync(s.Path,s.Stamp),
                    (s,p,d,ct)=>index.SaveEditDraftAsync(s.Path,s.Stamp,p,d,ct));
            }
            var saved=await Drafts().SaveAsync(id,snapshots.Edit,null,2.5,default);
            var read=await Drafts().ReadAsync(id,default,native:true);
            Assert.Equal(saved.Revision,read.Revision);Assert.Equal(sound,read.Selection!.Sound);
            Assert.Equal(parts.Parts,read.Selection.NativeParts!.Parts);
            Assert.Equal(2.5,read.Position);
            var storage=await new Muninn.Library.LibraryIndex(database).ReadEditDraftAsync(video,MediaSource.Capture(video).Stamp);
            Assert.Equal(4,storage!.State!.StorageVersion);
            await Assert.ThrowsAsync<BridgeException>(()=>Drafts().ReadAsync(id,default));
            await Assert.ThrowsAsync<BridgeException>(()=>Drafts().SaveAsync(id,original with{NativeParts=null},read.Revision,2.5,default));
            var removedSaved=await Drafts().SaveAsync(id,snapshots.Removed,read.Revision,2.5,default);
            var removed=await Drafts().ReadAsync(id,default,native:true);
            Assert.Equal(removedSaved.Revision,removed.Revision);Assert.Null(removed.Selection!.Sound);
            var restored=await Drafts().SaveAsync(id,snapshots.Edit,removed.Revision,2.5,default);
            read=await Drafts().ReadAsync(id,default,native:true);
            Assert.Equal(restored.Revision,read.Revision);Assert.Equal(sound,read.Selection!.Sound);
            using var alignedStage=await EditorSound.PreparePreviewAsync(snapshots.Edit,info.Duration,folder,default);
            string aligned=alignedStage.Path;
            Assert.EndsWith(".wv",aligned,StringComparison.OrdinalIgnoreCase);
            var alignment=await MediaInfo.ProbeAsync(aligned,localOnly:true);
            Assert.InRange(alignment.Duration,info.Duration-.02,info.Duration+.02);
            Assert.True(await MediaFixture.BandLevel(aligned,0,5000,.4,.6)<-65);
            Assert.True(await MediaFixture.BandLevel(aligned,0,5000,2.25,.6)>-32);
            Assert.True(await MediaFixture.BandLevel(aligned,0,7000,2.25,.6)<-55);
            Assert.True(await MediaFixture.BandLevel(aligned,0,5000,4.1,.6)<-65);
            string pcm=Path.Combine(folder,"native-preview.wav");
            var engine=new MpvPlaybackEngine(new Muninn.Mpv.MpvPlayer(IntPtr.Zero,new Dictionary<string,string>{
                ["vo"]="null",["hwdec"]="no",["force-window"]="no",["ao"]="pcm",["ao-pcm-file"]=pcm,["ao-pcm-waveheader"]="yes",["keep-open"]="yes"
            }));
            var queue=new System.Collections.Concurrent.ConcurrentQueue<Action>();
            var mediaInfo=await MediaInfo.ProbeAsync(video,localOnly:true);
            using(var controller=new PlaybackController(()=>engine,(_,_)=>Task.FromResult(new PlaybackSource(video,null,null,PlaybackAudioPlan.FromMedia(mediaInfo))),
                new NativeSurfaceState(),new FinishSoundGeometry(),queue.Enqueue))
            {
                async Task Until(Func<bool> predicate,string label)
                {
                    var deadline=DateTime.UtcNow.AddSeconds(15);
                    while(DateTime.UtcNow<deadline)
                    {
                        while(queue.TryDequeue(out var callback))callback();
                        if(predicate())return;
                        await Task.Delay(15);
                    }
                    Assert.Fail(label+": "+engine.Get("time-pos")+" "+engine.Get("lavfi-complex"));
                }
                await controller.OpenAsync(id,default);
                await Until(()=>controller.State(id).Status==PlaybackStateDto.Ready,"base decoder ready");
                var identity=controller.NativeDecoderIdentity;
                controller.ApplyEdit(id,snapshots.Edit,constrainRanges:false,preparedSoundPath:aligned);
                Assert.Equal(aligned,controller.NativeSoundPath);
                Assert.Equal(identity,controller.NativeDecoderIdentity);
                controller.ApplyEdit(id,null,constrainRanges:false);
                Assert.Null(controller.NativeSoundPath);Assert.Equal(identity,controller.NativeDecoderIdentity);
                controller.ApplyEdit(id,snapshots.Edit,constrainRanges:false,preparedSoundPath:aligned);
                Assert.Equal(identity,controller.NativeDecoderIdentity);
                controller.Command(new(id,PlaybackAction.Seek,0));
                await Until(()=>engine.Get("seeking")=="no","preview seek settled");
                controller.Command(new(id,PlaybackAction.Play,null));
                await Until(()=>engine.Get("eof-reached")=="yes","preview reached end");
            }
            Assert.True(File.Exists(pcm)&&new FileInfo(pcm).Length>44);
            double previewInside=await MediaFixture.BandLevel(pcm,0,5000,2.3,.5);
            Assert.True(previewInside>-45,$"native added tone {previewInside}");
            Assert.True(await MediaFixture.BandLevel(pcm,0,5000,.4,.5)<-55);
            Assert.True(await MediaFixture.BandLevel(pcm,0,5000,4.2,.5)<-55);
            Assert.True(await MediaFixture.BandLevel(pcm,0,300,2.3,.5)>-40);
            var share=await service.SubmitAsync(id,snapshots.Edit,default,share:true,shareProfile:new SharingProfile(Guid.NewGuid(),"Sound share",2));
            var shared=await Terminal(jobs,share.Id);Assert.True(shared.State==MediaJobState.Completed,shared.Message);
            Assert.True(await MediaFixture.BandLevel(shared.Output!,0,5000,1.8,.5)>-45);
            Assert.True(await MediaFixture.BandLevel(shared.Output!,0,5000,.3,.5)<-55);
            await Assert.ThrowsAsync<ExportException>(()=>service.ReplaceAsync(id,snapshots.Edit,default));
            var job=await service.SubmitAsync(id,snapshots.Edit,default);
            var terminal=await Terminal(jobs,job.Id);Assert.True(terminal.State==MediaJobState.Completed,terminal.Message);
            var output=Assert.IsType<string>(terminal.Output);
            var actual=await MediaInfo.ProbeAsync(output,localOnly:true);
            Assert.InRange(actual.Duration,4.85,5.15);Assert.Single(actual.Audio);
            double exportInside=await MediaFixture.BandLevel(output,0,5000,1.8,.5);
            Assert.True(exportInside>-45,$"export added tone {exportInside}");
            Assert.InRange(exportInside-previewInside,-2,2);
            Assert.True(await MediaFixture.BandLevel(output,0,5000,.3,.5)<-55);
            Assert.True(await MediaFixture.BandLevel(output,0,5000,3.7,.5)<-55);
            Assert.True(await MediaFixture.BandLevel(output,0,7000,1.8,.5)<-50);
            Assert.True(await MediaFixture.BandLevel(output,0,300,1.8,.5)>-40);
            Assert.Equal(videoHash,Hash(video));Assert.Equal(soundHash,Hash(soundPath));
            // Nonchronological overlapping parts must retain source-time sound, including silence.
            var multiParts=EditorParts.FromLegacy([new(2,3.5),new(.5,1.5),new(2.5,4)],null);
            var multi=multiParts.Project(snapshots.Edit);
            var multiSaved=await Drafts().SaveAsync(id,multi,read.Revision,2.5,default);
            read=await Drafts().ReadAsync(id,default,native:true);
            Assert.Equal(multiSaved.Revision,read.Revision);
            Assert.Equal(multiParts.Parts,read.Selection!.NativeParts!.Parts);
            Assert.Equal(sound,read.Selection.Sound);
            var multiStorage=await new Muninn.Library.LibraryIndex(database).ReadEditDraftAsync(video,MediaSource.Capture(video).Stamp);
            Assert.Equal(4,multiStorage!.State!.StorageVersion);
            async Task<string> ExportParts(EditSelection selection,int? part=null)
            {
                var submitted=await service.SubmitAsync(id,selection,default,partNumber:part);
                var result=await Terminal(jobs,submitted.Id);
                Assert.True(result.State==MediaJobState.Completed,result.Message);
                return Assert.IsType<string>(result.Output);
            }
            var combined=await ExportParts(multi);
            Assert.InRange((await MediaInfo.ProbeAsync(combined,localOnly:true)).Duration,3.85,4.15);
            Assert.True(await MediaFixture.BandLevel(combined,0,5000,.25,.6)>-45);
            Assert.True(await MediaFixture.BandLevel(combined,0,5000,1.7,.6)<-55);
            Assert.True(await MediaFixture.BandLevel(combined,0,5000,2.7,.6)>-45);
            var disjoint=await ExportParts(multiParts.Single(multi,1),2);
            Assert.InRange((await MediaInfo.ProbeAsync(disjoint,localOnly:true)).Duration,.9,1.1);
            Assert.True(await MediaFixture.BandLevel(disjoint,0,5000,.2,.6)<-55);
            var audible=await ExportParts(multiParts.Single(multi,0),1);
            Assert.InRange((await MediaInfo.ProbeAsync(audible,localOnly:true)).Duration,1.4,1.6);
            Assert.True(await MediaFixture.BandLevel(audible,0,5000,.25,.6)>-45);
            Assert.Equal(videoHash,Hash(video));Assert.Equal(soundHash,Hash(soundPath));
            // Changed source must not be re-captured and silently exported.
            File.AppendAllText(soundPath,"changed");
            await Assert.ThrowsAnyAsync<Exception>(()=>service.SubmitAsync(id,snapshots.Edit,default));
            Assert.Equal(sound,(await Drafts().ReadAsync(id,default,native:true)).Selection!.Sound);
            Assert.Equal(videoHash,Hash(video));
            string evidence=Path.Combine(Path.GetTempPath(),"muninn-finish-sound-results.json");
            File.WriteAllText(evidence,System.Text.Json.JsonSerializer.Serialize(new{sourceSha256=videoHash,soundSha256=soundHash,previewInside,exportInside,exportDuration=actual.Duration,previewSha256=Hash(pcm),exportSha256=Hash(output),alignedSha256=Hash(aligned),draftVersion=4,revision=read.Revision},new System.Text.Json.JsonSerializerOptions{WriteIndented=true}));
        }
        finally{await jobs.StopAsync();}
    }
    [Fact]
    public async Task ED03_Muted_stem_and_sound_solo_audition_preserves_export_gain_and_mute()
    {
        string folder=media.Out("ed03-solo");Directory.CreateDirectory(folder);
        string video=Path.Combine(folder,"source.mp4"),soundPath=Path.Combine(folder,"tone.wav");
        File.Copy(media.TwoTracks,video);
        await MediaFixture.Run(["-f","lavfi","-i","sine=frequency=5000:sample_rate=48000:duration=2","-c:a","pcm_s16le",soundPath]);
        string videoHash=Hash(video),soundHash=Hash(soundPath);
        var (library,id)=await Indexed(video);
        var jobs=new MediaJobs(new MediaOwnership(),()=>1);
        try
        {
            var service=new WebEditorService(library,jobs);
            var info=await service.InspectAsync(id,default);
            var source=await MediaInfo.ProbeAsync(video,localOnly:true);
            var sound=(await EditorSound.ImportAsync(soundPath,1,info.Duration,default)) with{Gain=.4};
            var parts=EditorParts.FromLegacy([new(0,info.Duration)],null);
            var original=parts.Project(new EditSelection(parts.Ranges,null,info.Tracks.Select(t=>new EditTrack(t.Index,1)).ToArray(),"mp4","high",null));
            int mic=info.Tracks[0].Index,desktop=info.Tracks[1].Index;
            var done=new TaskCompletionSource<(EditSelection Export,EditSelection Normal,EditSelection StemSolo,EditSelection SoundSolo)>(TaskCreationOptions.RunContinuationsAsynchronously);
            var sta=new Thread(()=>
            {
                try
                {
                    using var view=new Muninn.NativeUi.NativeEditView(info,original,null!,id,default);
                    var quick=view.QuickFooter;var advanced=view.AdvancedTimeline;view.SelectTab("Audio");var inspector=view.Inspector;
                    void Layout(System.Windows.FrameworkElement element,double w,double h)
                    {
                        element.Measure(new System.Windows.Size(w,h));element.Arrange(new System.Windows.Rect(0,0,w,h));element.UpdateLayout();
                    }
                    IEnumerable<T> All<T>(System.Windows.DependencyObject root)where T:System.Windows.DependencyObject
                    {
                        if(root is T item)yield return item;
                        for(int i=0;i<System.Windows.Media.VisualTreeHelper.GetChildrenCount(root);i++)
                            foreach(var child in All<T>(System.Windows.Media.VisualTreeHelper.GetChild(root,i)))yield return child;
                    }
                    T Find<T>(System.Windows.DependencyObject root,string aid)where T:System.Windows.FrameworkElement=>
                        All<T>(root).Single(c=>System.Windows.Automation.AutomationProperties.GetAutomationId(c)==aid);
                    Layout(quick,1200,280);Layout(advanced,1200,380);Layout(inspector,350,900);
                    Find<System.Windows.Controls.TextBox>(quick,"QuickGainPercent"+mic).Text="50%";
                    Find<System.Windows.Controls.CheckBox>(quick,"QuickTrack"+mic).IsChecked=false;
                    Find<System.Windows.Controls.TextBox>(advanced,"LaneGainPercent"+desktop).Text="75%";
                    Assert.Equal(.5,view.Selection.DisabledTrackGains[mic]);
                    Assert.Equal(new EditTrack(desktop,.75),Assert.Single(view.Selection.Tracks));
                    Assert.True(view.AddSounds([sound]));Layout(inspector,350,900);
                    var mute=Find<System.Windows.Controls.CheckBox>(inspector,"MuteExternalSound");mute.IsChecked=true;
                    var saved=view.Selection;Assert.True(Assert.Single(saved.ExternalSounds).Muted);
                    var normal=view.PreviewSelection;
                    var stemSolo=Find<System.Windows.Controls.Primitives.ToggleButton>(advanced,"LaneSolo"+mic);
                    stemSolo.IsChecked=true;
                    Assert.True(Find<System.Windows.Controls.Primitives.ToggleButton>(inspector,"InspectorSolo"+mic).IsChecked);
                    Assert.False(Find<System.Windows.Controls.CheckBox>(quick,"QuickTrack"+mic).IsChecked);
                    var stem=view.PreviewSelection;Assert.Same(saved,view.Selection);
                    stemSolo.IsChecked=false;
                    var externalSolo=Find<System.Windows.Controls.CheckBox>(inspector,"SoloExternalSound");externalSolo.IsChecked=true;
                    var external=view.PreviewSelection;
                    Assert.Same(saved,view.Selection);Assert.True(mute.IsChecked);
                    externalSolo.IsChecked=false;
                    Assert.Same(saved,view.Selection);
                    view.SetPreview(false);
                    Assert.False(stemSolo.IsChecked);Assert.False(externalSolo.IsChecked);
                    view.SetPreview(true);
                    done.SetResult((saved,normal,stem,external));
                }
                catch(Exception ex){done.SetException(ex);}
            }){IsBackground=true};sta.SetApartmentState(ApartmentState.STA);sta.Start();
            var snapshots=await done.Task.WaitAsync(TimeSpan.FromSeconds(20));
            async Task<string> Preview(EditSelection? selection,string name)
            {
                string? aligned=null;
                if(selection?.HasSounds==true)
                {
                    aligned=Path.Combine(folder,name+".wv");
                    await EditorSound.RenderMixAsync(selection.ExternalSounds,info.Duration,aligned,default,compressed:true);
                }
                string pcm=Path.Combine(folder,name+".wav");
                var player=new Muninn.Mpv.MpvPlayer(IntPtr.Zero,new Dictionary<string,string>{
                    ["vo"]="null",["hwdec"]="no",["force-window"]="no",["ao"]="pcm",["ao-pcm-file"]=pcm,["ao-pcm-waveheader"]="yes",["keep-open"]="yes"
                });
                int seeks=0,restartedSeek=-1;
                player.EventReceived+=(evt,_)=>{
                    if(evt==Muninn.Mpv.MpvEventId.Seek)Interlocked.Increment(ref seeks);
                    if(evt==Muninn.Mpv.MpvEventId.PlaybackRestart)
                        Volatile.Write(ref restartedSeek,Volatile.Read(ref seeks));
                };
                var engine=new MpvPlaybackEngine(player);
                var callbacks=new System.Collections.Concurrent.ConcurrentQueue<Action>();
                using(var controller=new PlaybackController(()=>engine,(_,_)=>Task.FromResult(new PlaybackSource(video,null,null,PlaybackAudioPlan.FromMedia(source))),
                    new NativeSurfaceState(),new FinishSoundGeometry(),callbacks.Enqueue))
                {
                    async Task Until(Func<bool> predicate)
                    {
                        var deadline=DateTime.UtcNow.AddSeconds(15);
                        while(DateTime.UtcNow<deadline){while(callbacks.TryDequeue(out var callback))callback();if(predicate())return;await Task.Delay(15);}
                        Assert.Fail("ED03 playback did not reach expected state: "+engine.Get("time-pos")+" "+engine.Get("lavfi-complex"));
                    }
                    await controller.OpenAsync(id,default);
                    await Until(()=>controller.State(id).Status==PlaybackStateDto.Ready&&Volatile.Read(ref restartedSeek)>=0);
                    Assert.Equal("yes",engine.Get("pause"));
                    Assert.Equal(0d,player.GetDouble("time-pos"));
                    int beforeEdit=Volatile.Read(ref seeks);
                    if(selection!=null)controller.ApplyEdit(id,selection,constrainRanges:false,preparedSoundPath:aligned);
                    // ApplyEdit restores the paused playhead after attaching a sound.
                    // A second seek can start after Play and append a duplicate prefix
                    // to mpv's PCM output, even if seeking still reads "no" here.
                    int settled=Volatile.Read(ref seeks);
                    if(aligned!=null)
                    {
                        Assert.True(settled>beforeEdit,"Attaching the solo sound did not restore the playhead.");
                        Assert.Equal(0d,player.GetDouble("audio-pts"));
                    }
                    Assert.Equal(settled,Volatile.Read(ref restartedSeek));
                    Assert.Equal("yes",engine.Get("pause"));
                    Assert.Equal("no",engine.Get("seeking"));
                    Assert.Equal(0d,player.GetDouble("time-pos"));
                    Assert.True(!File.Exists(pcm)||new FileInfo(pcm).Length<=68,"PCM written before Play");
                    controller.Command(new(id,PlaybackAction.Play,null));await Until(()=>engine.Get("eof-reached")=="yes");
                    Assert.Equal(settled,Volatile.Read(ref seeks));
                }
                // Validate the complete, untrimmed audition before probing its bands.
                // The aligned sound is lossless. AAC stems can include a final partial block.
                double tolerance=aligned!=null?1d/48000:1024d/48000;
                double duration=(await MediaInfo.ProbeAsync(pcm,localOnly:true)).Duration;
                Assert.InRange(duration,info.Duration-tolerance,info.Duration+tolerance);
                return pcm;
            }
            double micBase=await MediaFixture.BandLevel(video,0,MediaFixture.MicHz,1.5,.5);
            double desktopBase=await MediaFixture.BandLevel(video,1,MediaFixture.DesktopHz,1.5,.5);
            var stemPcm=await Preview(snapshots.StemSolo,"stem-solo");
            double stemLevel=await MediaFixture.BandLevel(stemPcm,0,MediaFixture.MicHz,1.5,.5);
            Assert.True(stemLevel>micBase-12,$"Muted stem solo must audition saved 50% gain: source={micBase}, preview={stemLevel}");
            Assert.True(await MediaFixture.BandLevel(stemPcm,0,MediaFixture.DesktopHz,1.5,.5)<-55);
            Assert.Equal(new EditTrack(mic,.5),Assert.Single(snapshots.StemSolo.Tracks));
            Assert.False(snapshots.StemSolo.HasSounds);
            var soundPcm=await Preview(snapshots.SoundSolo,"sound-solo");
            Assert.True(await MediaFixture.BandLevel(soundPcm,0,5000,1.5,.5)>-45);
            Assert.True(await MediaFixture.BandLevel(soundPcm,0,5000,.2,.5)<-55);
            Assert.True(await MediaFixture.BandLevel(soundPcm,0,MediaFixture.DesktopHz,1.5,.5)<-55);
            Assert.Empty(snapshots.SoundSolo.Tracks);Assert.Equal(sound,Assert.Single(snapshots.SoundSolo.ExternalSounds));
            var normalPcm=await Preview(snapshots.Normal,"normal");
            Assert.False(snapshots.Normal.HasSounds); // muted external bus is not an active preview input
            double normalDesktop=await MediaFixture.BandLevel(normalPcm,0,MediaFixture.DesktopHz,1.5,.5);
            Assert.InRange(normalDesktop-desktopBase,-4,0);
            Assert.True(await MediaFixture.BandLevel(normalPcm,0,MediaFixture.MicHz,1.5,.5)<-55);
            Assert.True(await MediaFixture.BandLevel(normalPcm,0,5000,1.5,.5)<-55);
            var job=await service.SubmitAsync(id,snapshots.Export,default);
            var result=await Terminal(jobs,job.Id);Assert.True(result.State==MediaJobState.Completed,result.Message);
            string output=Assert.IsType<string>(result.Output);
            Assert.Single((await MediaInfo.ProbeAsync(output,localOnly:true)).Audio);
            Assert.InRange(await MediaFixture.BandLevel(output,0,MediaFixture.DesktopHz,1.5,.5)-normalDesktop,-2,2);
            Assert.True(await MediaFixture.BandLevel(output,0,MediaFixture.MicHz,1.5,.5)<-55);
            Assert.True(await MediaFixture.BandLevel(output,0,5000,1.5,.5)<-55);
            Assert.Equal(videoHash,Hash(video));Assert.Equal(soundHash,Hash(soundPath));
        }
        finally{await jobs.StopAsync();}
    }


    [Fact]
    public async Task W03_Multiple_sounds_controls_draft_pcm_and_ordered_exports()
    {
        string folder=media.Out("w03-sounds");Directory.CreateDirectory(folder);
        string video=Path.Combine(folder,"video.mp4"),a=Path.Combine(folder,"a.wav"),b=Path.Combine(folder,"b.wav");
        File.Copy(media.TwoTracks,video);
        await MediaFixture.Run(["-f","lavfi","-i","sine=frequency=5000:sample_rate=48000:duration=2","-c:a","pcm_s16le",a]);
        await MediaFixture.Run(["-f","lavfi","-i","sine=frequency=9000:sample_rate=48000:duration=2","-c:a","pcm_s16le",b]);
        string videoHash=Hash(video),aHash=Hash(a),bHash=Hash(b);
        var (library,id)=await Indexed(video);
        var jobs=new MediaJobs(new MediaOwnership(),()=>1);
        try
        {
            var service=new WebEditorService(library,jobs);
            var info=await service.InspectAsync(id,default);
            var first=(await EditorSound.ImportAsync(a,2,info.Duration,default)) with{Gain=.5};
            var second=await EditorSound.ImportAsync(b,2.5,info.Duration,default);
            var parts=EditorParts.FromLegacy([new(2,3.5),new(.5,1.5),new(2.5,4)],null);
            var original=parts.Project(new EditSelection(parts.Ranges,null,info.Tracks.Select(t=>new EditTrack(t.Index,1)).ToArray(),"mp4","high",null));
            var done=new TaskCompletionSource<EditSelection>(TaskCreationOptions.RunContinuationsAsynchronously);
            var sta=new Thread(()=>
            {
                try
                {
                    using var view=new Muninn.NativeUi.NativeEditView(info,original,null!,id,default);
                    view.SelectTab("Audio");var inspector=view.Inspector;
                    inspector.Measure(new System.Windows.Size(330,900));inspector.Arrange(new System.Windows.Rect(0,0,330,900));inspector.UpdateLayout();
                    IEnumerable<T> All<T>(System.Windows.DependencyObject root)where T:System.Windows.DependencyObject
                    {
                        if(root is T item)yield return item;
                        for(int i=0;i<System.Windows.Media.VisualTreeHelper.GetChildrenCount(root);i++)
                            foreach(var child in All<T>(System.Windows.Media.VisualTreeHelper.GetChild(root,i)))yield return child;
                    }
                    T Find<T>(string aid)where T:System.Windows.FrameworkElement=>All<T>(inspector).Single(c=>System.Windows.Automation.AutomationProperties.GetAutomationId(c)==aid);
                    void Click(string aid)=>Find<System.Windows.Controls.Button>(aid).RaiseEvent(new System.Windows.RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
                    view.ChooseSoundRequested+=()=>Assert.True(view.AddSounds([first,second]));
                    Click("AddExternalSound");inspector.UpdateLayout();
                    Assert.Equal([first,second],view.Selection.ExternalSounds);
                    Assert.True(view.CanDropSounds([a,b]));
                    Assert.False(view.CanDropSounds(["relative.wav"]));
                    Assert.False(view.CanDropSounds([video+".exe"]));
                    view.Timeline.SetView(2,4);Assert.Equal(3,view.DropSoundTime(400,800),3);view.Timeline.Fit();
                    var solo=Find<System.Windows.Controls.CheckBox>("SoloExternalSound");solo.IsChecked=true;
                    Assert.Empty(view.PreviewSelection.Tracks);Assert.Equal(first,Assert.Single(view.PreviewSelection.ExternalSounds));
                    Assert.Equal([first,second],view.Selection.ExternalSounds);
                    solo.IsChecked=false;Assert.Equal([first,second],view.PreviewSelection.ExternalSounds);
                    var timeline=view.AdvancedTimeline;
                    timeline.Measure(new System.Windows.Size(800,340));timeline.Arrange(new System.Windows.Rect(0,0,800,340));timeline.UpdateLayout();
                    var lane=All<Muninn.NativeUi.NativeExternalSoundLane>(timeline).Single(c=>System.Windows.Automation.AutomationProperties.GetAutomationId(c)=="ExternalSoundLane"+info.Tracks.Length);
                    Assert.Equal(System.Windows.Visibility.Visible,lane.Visibility);Assert.True(lane.ActualWidth>0);
                    var region=lane.Region(first);
                    Assert.Equal(view.Timeline.TimeToX(first.Offset,lane.ActualWidth),region.Left,3);
                    Assert.Equal(first.TrimLength/view.Timeline.ViewSpan*lane.ActualWidth,region.Width,3);
                    view.Timeline.SetView(2,4);region=lane.Region(first);
                    Assert.Equal(0,region.Left,3);Assert.Equal(lane.ActualWidth,region.Width,3);view.Timeline.Fit();
                    view.MoveExternalSound(1,3);Assert.Equal(3,view.Selection.ExternalSounds[1].Offset);
                    view.Undo();Assert.Equal(second,view.Selection.ExternalSounds[1]);
                    view.Redo();Assert.Equal(3,view.Selection.ExternalSounds[1].Offset);
                    view.Undo();Assert.Equal(second,view.Selection.ExternalSounds[1]);
                    var picker=Find<System.Windows.Controls.ComboBox>("ExternalSoundTrack");picker.SelectedIndex=1;
                    Find<System.Windows.Controls.TextBox>("SoundOffset").Text="2.5";
                    Find<System.Windows.Controls.TextBox>("SoundTrimStart").Text=".25";
                    Find<System.Windows.Controls.TextBox>("SoundTrimLength").Text="1.25";
                    Find<System.Windows.Controls.TextBox>("SoundGain").Text="75";
                    Click("ApplyExternalSound");
                    var edited=second with{Offset=2.5,TrimStart=.25,TrimLength=1.25,Gain=.75};
                    Assert.Equal([first,edited],view.Selection.ExternalSounds);
                    var mute=Find<System.Windows.Controls.CheckBox>("MuteExternalSound");mute.IsChecked=true;
                    Assert.True(view.Selection.ExternalSounds[1].Muted);Assert.Equal(.75,view.Selection.ExternalSounds[1].Gain);
                    view.Undo();Assert.Equal(edited,view.Selection.ExternalSounds[1]);
                    view.Redo();Assert.True(view.Selection.ExternalSounds[1].Muted);
                    mute.IsChecked=false;Assert.Equal(edited,view.Selection.ExternalSounds[1]);
                    Click("RemoveExternalSound");Assert.Single(view.Selection.ExternalSounds);
                    view.Undo();Assert.Equal([first,edited],view.Selection.ExternalSounds);
                    var addFromTimeline = All<System.Windows.Controls.Button>(timeline).Single(
                        c => System.Windows.Automation.AutomationProperties.GetAutomationId(c) == "TimelineAddAudio");
                    var addFromInspector = Find<System.Windows.Controls.Button>("AddExternalSound");
                    Assert.True(view.AddSounds(Enumerable.Repeat(first, EditorSound.MaxCount - 2).ToArray()));
                    Assert.False(addFromTimeline.IsEnabled);
                    Assert.False(addFromInspector.IsEnabled);
                    view.Undo();
                    Assert.True(addFromTimeline.IsEnabled);
                    Assert.True(addFromInspector.IsEnabled);
                    Assert.Equal([first,edited],view.Selection.ExternalSounds);
                    Assert.Equal(parts.Parts,view.Parts.Parts);
                    done.SetResult(view.Selection);
                }
                catch(Exception ex){done.SetException(ex);}
            }){IsBackground=true};sta.SetApartmentState(ApartmentState.STA);sta.Start();
            var multi=await done.Task.WaitAsync(TimeSpan.FromSeconds(20));
            string database=Path.Combine(folder,"draft.sqlite3");
            WebEditDraftService Drafts()
            {
                var index=new Muninn.Library.LibraryIndex(database);
                return new(library,service,s=>index.ReadEditDraftAsync(s.Path,s.Stamp),(s,p,d,ct)=>index.SaveEditDraftAsync(s.Path,s.Stamp,p,d,ct));
            }
            var legacy=await Drafts().SaveAsync(id,original with{Sound=first},null,2.5,default);
            var old=await Drafts().ReadAsync(id,default,native:true);
            Assert.Equal(first,old.Selection!.Sound);Assert.Null(old.Selection.Sounds);
            var saved=await Drafts().SaveAsync(id,multi,legacy.Revision,2.5,default);
            var read=await Drafts().ReadAsync(id,default,native:true);
            Assert.Equal(saved.Revision,read.Revision);Assert.Null(read.Selection!.Sound);
            Assert.Equal(multi.ExternalSounds,read.Selection.Sounds!);
            Assert.Equal(parts.Parts,read.Selection.NativeParts!.Parts);
            var stored=await new Muninn.Library.LibraryIndex(database).ReadEditDraftAsync(video,MediaSource.Capture(video).Stamp);
            Assert.Equal(5,stored!.State!.StorageVersion);
            await Assert.ThrowsAsync<BridgeException>(()=>Drafts().ReadAsync(id,default));
            var muted=multi.WithSounds([first,multi.ExternalSounds[1] with{Muted=true}]);
            string aligned=Path.Combine(folder,"mixed.wv"),silenced=Path.Combine(folder,"muted.wv");
            await EditorSound.RenderMixAsync(multi.ExternalSounds,info.Duration,aligned,default,compressed:true);
            await EditorSound.RenderMixAsync(muted.ExternalSounds,info.Duration,silenced,default,compressed:true);
            var peaks=await ExternalSoundWaveform.ExtractAsync(first,default);
            Assert.Equal((int)Math.Ceiling(first.SourceDuration*ExternalSoundWaveform.PeaksPerSecond),peaks.Length);
            Assert.True(ExternalSoundWaveform.Peak(peaks,.2,.8)>.04);
            Assert.Equal(0,ExternalSoundWaveform.Peak(peaks,first.SourceDuration+.1,first.SourceDuration+.5));
            Assert.InRange((await MediaInfo.ProbeAsync(aligned,localOnly:true)).Duration,info.Duration-.02,info.Duration+.02);
            Assert.True(await MediaFixture.BandLevel(aligned,0,5000,2.8,.5)>-40);
            Assert.True(await MediaFixture.BandLevel(aligned,0,9000,2.8,.5)>-40);
            Assert.True(await MediaFixture.BandLevel(aligned,0,9000,.2,.5)<-65);
            Assert.True(await MediaFixture.BandLevel(silenced,0,9000,2.8,.5)<-65);
            Assert.InRange(await MediaFixture.BandLevel(silenced,0,5000,2.8,.5)-await MediaFixture.BandLevel(aligned,0,5000,2.8,.5),-1,1);
            using(var cancel=new CancellationTokenSource())
            {
                cancel.Cancel();
                await Assert.ThrowsAnyAsync<OperationCanceledException>(()=>EditorSound.RenderMixAsync(multi.ExternalSounds,info.Duration,Path.Combine(folder,"cancel.wav"),cancel.Token));
                Assert.False(File.Exists(Path.Combine(folder,"cancel.wav")));
            }
            string pcm=Path.Combine(folder,"preview.wav");
            var engine=new MpvPlaybackEngine(new Muninn.Mpv.MpvPlayer(IntPtr.Zero,new Dictionary<string,string>{
                ["vo"]="null",["hwdec"]="no",["force-window"]="no",["ao"]="pcm",["ao-pcm-file"]=pcm,["ao-pcm-waveheader"]="yes",["keep-open"]="yes"
            }));
            var callbacks=new System.Collections.Concurrent.ConcurrentQueue<Action>();
            var mediaInfo=await MediaInfo.ProbeAsync(video,localOnly:true);
            using(var controller=new PlaybackController(()=>engine,(_,_)=>Task.FromResult(new PlaybackSource(video,null,null,PlaybackAudioPlan.FromMedia(mediaInfo))),
                new NativeSurfaceState(),new FinishSoundGeometry(),callbacks.Enqueue))
            {
                async Task Until(Func<bool> predicate)
                {
                    var deadline=DateTime.UtcNow.AddSeconds(15);
                    while(DateTime.UtcNow<deadline){while(callbacks.TryDequeue(out var callback))callback();if(predicate())return;await Task.Delay(15);}
                    Assert.Fail("Native preview did not reach expected state: "+engine.Get("time-pos"));
                }
                await controller.OpenAsync(id,default);await Until(()=>controller.State(id).Status==PlaybackStateDto.Ready);
                var identity=controller.NativeDecoderIdentity;
                var single=parts.Single(multi,0);
                controller.ApplyEdit(id,single,constrainRanges:false,preparedSoundPath:aligned);
                Assert.Equal(aligned,controller.NativeSoundPath);Assert.Equal(identity,controller.NativeDecoderIdentity);
                controller.ApplyEdit(id,null,constrainRanges:false);Assert.Null(controller.NativeSoundPath);
                controller.ApplyEdit(id,single,constrainRanges:false,preparedSoundPath:aligned);
                Assert.Equal(identity,controller.NativeDecoderIdentity);
                controller.Command(new(id,PlaybackAction.Seek,0));await Until(()=>engine.Get("seeking")=="no");
                controller.Command(new(id,PlaybackAction.Play,null));await Until(()=>engine.Get("eof-reached")=="yes");
            }
            Assert.True(await MediaFixture.BandLevel(pcm,0,5000,2.8,.5)>-45);
            Assert.True(await MediaFixture.BandLevel(pcm,0,9000,2.8,.5)>-45);
            Assert.True(await MediaFixture.BandLevel(pcm,0,300,2.8,.5)>-40);
            async Task<string> Export(EditSelection selection,int? part=null)
            {
                var submitted=await service.SubmitAsync(id,selection,default,partNumber:part);
                var result=await Terminal(jobs,submitted.Id);Assert.True(result.State==MediaJobState.Completed,result.Message);
                return Assert.IsType<string>(result.Output);
            }
            var combined=await Export(multi);
            Assert.InRange((await MediaInfo.ProbeAsync(combined,localOnly:true)).Duration,3.85,4.15);
            Assert.True(await MediaFixture.BandLevel(combined,0,5000,.8,.4)>-45);
            Assert.True(await MediaFixture.BandLevel(combined,0,9000,.8,.4)>-45);
            Assert.True(await MediaFixture.BandLevel(combined,0,9000,1.7,.6)<-55);
            Assert.True(await MediaFixture.BandLevel(combined,0,9000,2.7,.6)>-45);
            var mutedOut=await Export(parts.Single(muted,2),3);
            Assert.True(await MediaFixture.BandLevel(mutedOut,0,5000,.2,.6)>-45);
            Assert.True(await MediaFixture.BandLevel(mutedOut,0,9000,.2,.6)<-55);
            var share=await service.SubmitAsync(id,multi,default,share:true,shareProfile:new SharingProfile(Guid.NewGuid(),"Ordered sounds",2));
            var shared=await Terminal(jobs,share.Id);Assert.True(shared.State==MediaJobState.Completed,shared.Message);
            Assert.InRange(new FileInfo(shared.Output!).Length,1,2_000_000);
            Assert.True(await MediaFixture.BandLevel(shared.Output!,0,5000,.8,.4)>-45);
            Assert.True(await MediaFixture.BandLevel(shared.Output!,0,9000,.8,.4)>-45);
            Assert.True(await MediaFixture.BandLevel(shared.Output!,0,9000,1.7,.6)<-55);
            Assert.True(await MediaFixture.BandLevel(shared.Output!,0,9000,2.7,.6)>-45);
            await Assert.ThrowsAsync<ExportException>(()=>service.ReplaceAsync(id,multi,default));
            Assert.Equal(videoHash,Hash(video));Assert.Equal(aHash,Hash(a));Assert.Equal(bHash,Hash(b));
            File.AppendAllText(b,"changed");
            await Assert.ThrowsAsync<ExportException>(()=>service.SubmitAsync(id,multi,default,share:true));
            await Assert.ThrowsAnyAsync<Exception>(()=>service.SubmitAsync(id,multi,default));
            await Assert.ThrowsAnyAsync<Exception>(()=>EditorSound.RenderMixAsync(multi.ExternalSounds,info.Duration,Path.Combine(folder,"stale.wav"),default));
            Assert.Equal(multi.ExternalSounds,(await Drafts().ReadAsync(id,default,native:true)).Selection!.Sounds!);
            // Editor-owned restore rebind: preserve v5 payload across a real creation stamp change.
            var index=new Muninn.Library.LibraryIndex(database);
            var before=MediaSource.Capture(video).Stamp;
            File.SetCreationTimeUtc(video,new DateTime(before.Created,DateTimeKind.Utc).AddMinutes(-10));
            var after=MediaSource.Capture(video).Stamp;
            Assert.NotEqual(before.Created,after.Created);Assert.True(before.MatchesPublishedRename(after));
            await index.RebindRestoredDraftAsync(video,before,after,default);
            var rebound=await index.ReadEditDraftAsync(video,after);
            Assert.Equal(stored.Payload,rebound!.Payload);Assert.Equal(multi.ExternalSounds,rebound.State!.Sounds!);
            Assert.Equal(videoHash,Hash(video));
        }
        finally{await jobs.StopAsync();}
    }
    [Fact]
    public async Task Added_sound_pieces_trim_split_delete_stay_inside_and_export_what_is_shown()
    {
        string folder=media.Out("sound-pieces");Directory.CreateDirectory(folder);
        string video=Path.Combine(folder,"video.mp4"),song=Path.Combine(folder,"song.wav");
        File.Copy(media.TwoTracks,video,true);
        // Longer than the 6 s clip: 5 kHz for ten seconds, then 7 kHz, with a swell that shows in a waveform.
        await MediaFixture.Run(["-f","lavfi","-i","sine=frequency=5000:sample_rate=48000:duration=10",
            "-f","lavfi","-i","sine=frequency=7000:sample_rate=48000:duration=10",
            "-filter_complex","[0:a][1:a]concat=n=2:v=0:a=1,volume='0.5+7*abs(sin(2*PI*t/3.7))':eval=frame[a]","-map","[a]","-c:a","pcm_s16le",song]);
        var (library,id)=await Indexed(video);
        var jobs=new MediaJobs(new MediaOwnership(),()=>1);
        try
        {
            var service=new WebEditorService(library,jobs);
            var info=await service.InspectAsync(id,default);
            var imported=await EditorSound.ImportAsync(song,2,info.Duration,default);
            Assert.Equal(2,imported.Offset,3);Assert.Equal(info.Duration-2,imported.TrimLength,3);Assert.InRange(imported.SourceDuration,19.9,20.1);
            var peaks=await ExternalSoundWaveform.ExtractAsync(imported,default);
            var parts=EditorParts.FromLegacy([new(0,info.Duration)],null);
            var original=parts.Project(new EditSelection(parts.Ranges,null,info.Tracks.Select(t=>new EditTrack(t.Index,1)).ToArray(),"mp4","high",null));
            var done=new TaskCompletionSource<EditSelection>(TaskCreationOptions.RunContinuationsAsynchronously);
            var sta=new Thread(()=>
            {
                try
                {
                    using var view=new Muninn.NativeUi.NativeEditView(info,original,null!,id,default);
                    Assert.True(view.AddSounds([imported]));
                    var timeline=view.AdvancedTimeline;
                    foreach(var name in new[]{"Design","GalleryMenus","PlaybackControls","EditorInspectorControls","EditorControls"})
                        timeline.Resources.MergedDictionaries.Add(new System.Windows.ResourceDictionary{Source=new Uri($"/Muninn;component/NativeUi/{name}.xaml",UriKind.Relative)});
                    void Layout(){timeline.Measure(new System.Windows.Size(1100,340));timeline.Arrange(new System.Windows.Rect(0,0,1100,340));timeline.UpdateLayout();}
                    Layout();
                    IEnumerable<T> All<T>(System.Windows.DependencyObject root)where T:System.Windows.DependencyObject
                    {
                        if(root is T item)yield return item;
                        for(int i=0;i<System.Windows.Media.VisualTreeHelper.GetChildrenCount(root);i++)
                            foreach(var child in All<T>(System.Windows.Media.VisualTreeHelper.GetChild(root,i)))yield return child;
                    }
                    var lane=All<Muninn.NativeUi.NativeExternalSoundLane>(timeline).Single(c=>System.Windows.Automation.AutomationProperties.GetAutomationId(c)=="ExternalSoundLane"+info.Tracks.Length);
                    void Shot(string name)
                    {
                        lane.SetPeaks(peaks);
                        // Synthetic stem envelopes, so the added row can be compared with the clip's own.
                        foreach(var stem in All<Muninn.NativeUi.NativeWaveformLane>(timeline))stem.SetPeaks(Enumerable.Range(0,600).Select(k=>(float)(.05+.5*Math.Abs(Math.Sin(k/37d)*Math.Sin(k/5d)))).ToArray());
                        Layout();
                        var bounds=new System.Windows.Size(1100,340);
                        var visual=new System.Windows.Media.DrawingVisual();
                        using(var dc=visual.RenderOpen())
                        {
                            dc.DrawRectangle(System.Windows.Media.Brushes.Black,null,new System.Windows.Rect(bounds));
                            dc.DrawRectangle(new System.Windows.Media.VisualBrush(timeline){Stretch=System.Windows.Media.Stretch.None,AlignmentX=System.Windows.Media.AlignmentX.Left,AlignmentY=System.Windows.Media.AlignmentY.Top},null,new System.Windows.Rect(bounds));
                        }
                        var bitmap=new System.Windows.Media.Imaging.RenderTargetBitmap(1650,510,144,144,System.Windows.Media.PixelFormats.Pbgra32);
                        bitmap.Render(visual);
                        var png=new System.Windows.Media.Imaging.PngBitmapEncoder();png.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bitmap));
                        string output=Environment.GetEnvironmentVariable("MUNINN_S3_UI_EVIDENCE")??folder;
                        using var file=File.Create(Path.Combine(output,name+".png"));png.Save(file);
                    }
                    EditorSound Piece(int i=0)=>view.Selection.ExternalSounds[i];
                    double Pixels(double seconds)=>seconds/view.Timeline.ViewSpan*lane.ActualWidth;
                    // A drag of the named handle or block by a number of clip (or, on the strip, file) seconds.
                    void Drag(System.Windows.Point from,double dx,Muninn.NativeUi.NativeExternalSoundLane.Gesture expected)
                    {
                        Assert.Equal(expected,lane.HitGesture(from,System.Windows.Input.ModifierKeys.None).Gesture);
                        Assert.True(lane.BeginGesture(from,System.Windows.Input.ModifierKeys.None));
                        lane.UpdateGesture(new(from.X+dx,from.Y));lane.FlushGesture();Layout();
                    }
                    System.Windows.Point Body(int i=0){var r=lane.Region(Piece(i));return new(r.Left+r.Width/2,r.Top+r.Height/2);}
                    System.Windows.Point Left(int i=0){var r=lane.Region(Piece(i));return new(r.Left+2,r.Top+r.Height/2);}
                    System.Windows.Point Right(int i=0){var r=lane.Region(Piece(i));return new(r.Right-2,r.Top+r.Height/2);}
                    Shot("added-sound-imported");
                    // It cannot be dragged off either end.
                    Drag(Body(),-9000,Muninn.NativeUi.NativeExternalSoundLane.Gesture.Move);
                    Assert.Equal(0,Piece().Offset,3);Assert.Equal(info.Duration-2,Piece().TrimLength,3);
                    Drag(Body(),9000,Muninn.NativeUi.NativeExternalSoundLane.Gesture.Move);
                    Assert.Equal(info.Duration,Piece().Offset+Piece().TrimLength,3);
                    view.MoveExternalSound(0,-100);Assert.Equal(0,Piece().Offset,3);Layout();
                    // Both edges trim; the audio stays put under the left edge.
                    view.Timeline.Snap=false;
                    Drag(Left(),Pixels(1),Muninn.NativeUi.NativeExternalSoundLane.Gesture.TrimIn);
                    Assert.Equal(1,Piece().Offset,2);Assert.Equal(1,Piece().TrimStart,2);Assert.Equal(3,Piece().TrimLength,2);
                    Drag(Left(),-9000,Muninn.NativeUi.NativeExternalSoundLane.Gesture.TrimIn);
                    Assert.Equal(0,Piece().TrimStart,3);Assert.Equal(0,Piece().Offset,3);Assert.Equal(4,Piece().TrimLength,2);
                    Drag(Right(),9000,Muninn.NativeUi.NativeExternalSoundLane.Gesture.TrimOut);
                    Assert.Equal(info.Duration,Piece().TrimLength,3);
                    // The strip shows the whole file; dragging its chosen part changes what plays, not where.
                    var window=lane.SourceWindow(Piece());
                    Assert.Equal(lane.ActualWidth*info.Duration/imported.SourceDuration,window.Width,1);
                    Drag(new(window.Left+window.Width/2,lane.ActualHeight-12),lane.ActualWidth*10/imported.SourceDuration,Muninn.NativeUi.NativeExternalSoundLane.Gesture.SourceSlip);
                    Assert.Equal(10,Piece().TrimStart,2);Assert.Equal(0,Piece().Offset,3);Assert.Equal(info.Duration,Piece().TrimLength,3);
                    // Cut twice and take out the middle.
                    lane.SplitAt(2);Layout();lane.SplitAt(4);Layout();
                    Assert.Equal(3,view.Selection.ExternalSounds.Count);Assert.Equal(1,view.SoundRowCount);
                    lane.Select(1);Assert.True(lane.HandleKey(System.Windows.Input.Key.Delete,System.Windows.Input.ModifierKeys.None));Layout();
                    Assert.Equal(2,view.Selection.ExternalSounds.Count);
                    Assert.Equal(0,Piece(0).Offset,3);Assert.Equal(2,Piece(0).TrimLength,2);Assert.Equal(4,Piece(1).Offset,2);Assert.Equal(14,Piece(1).TrimStart,2);
                    view.Undo();Assert.Equal(3,view.Selection.ExternalSounds.Count);view.Redo();Assert.Equal(2,view.Selection.ExternalSounds.Count);Layout();
                    // Neighbours stop a drag, and keys move and trim the selected piece.
                    var kept=view.Selection.ExternalSounds.ToArray();
                    Drag(Body(0),9000,Muninn.NativeUi.NativeExternalSoundLane.Gesture.Move);
                    Assert.Equal(2,Piece(0).Offset,2);Assert.Equal(4,Piece(1).Offset,2);view.Undo();Layout();
                    lane.Select(1);
                    Assert.True(lane.HandleKey(System.Windows.Input.Key.Right,System.Windows.Input.ModifierKeys.Alt));Assert.Equal(4.1,Piece(1).Offset,2);
                    Assert.True(lane.HandleKey(System.Windows.Input.Key.Left,System.Windows.Input.ModifierKeys.Alt));
                    Assert.Equal(kept.Length,view.Selection.ExternalSounds.Count);Assert.Equal(4,Piece(1).Offset,2);
                    // Escape leaves everything as it was.
                    var before=view.Selection.ExternalSounds.ToArray();
                    Assert.True(lane.BeginGesture(Body(0),System.Windows.Input.ModifierKeys.None));lane.UpdateGesture(new(900,Body(0).Y));
                    Assert.True(view.CancelGestures());Assert.Equal(before,view.Selection.ExternalSounds);
                    view.Timeline.SetPosition(1);
                    Shot("added-sound-cut");
                    done.SetResult(view.Selection);
                }
                catch(Exception ex){done.SetException(ex);}
            }){IsBackground=true};sta.SetApartmentState(ApartmentState.STA);sta.Start();
            var edited=await done.Task.WaitAsync(TimeSpan.FromSeconds(30));
            var sounds=edited.ExternalSounds;

            // The draft keeps the pieces, and brings a saved out-of-reach block back without changing what is heard.
            string database=Path.Combine(folder,"draft.sqlite3");
            WebEditDraftService Drafts()
            {
                var index=new Muninn.Library.LibraryIndex(database);
                return new(library,service,s=>index.ReadEditDraftAsync(s.Path,s.Stamp),(s,p,d,ct)=>index.SaveEditDraftAsync(s.Path,s.Stamp,p,d,ct));
            }
            var saved=await Drafts().SaveAsync(id,edited,null,0,default);
            Assert.Equal(sounds,(await Drafts().ReadAsync(id,default,native:true)).Selection!.Sounds!);
            var sliver=imported with{Offset=.02-imported.SourceDuration,TrimLength=imported.SourceDuration};
            saved=await Drafts().SaveAsync(id,original with{Sound=sliver},saved.Revision,0,default);
            var repaired=(await Drafts().ReadAsync(id,default,native:true)).Selection!.Sound!;
            Assert.Equal(0,repaired.Offset);Assert.Equal(info.Duration,repaired.TrimLength,3);
            var overhang=(imported with{Offset=-3,TrimLength=5}).Fit(info.Duration);
            Assert.Equal((0d,3d,2d),(overhang.Offset,overhang.TrimStart,overhang.TrimLength));

            // Preview and export carry the two pieces and the gap between them, as one track.
            string preview=Path.Combine(folder,"preview.wv");
            await EditorSound.RenderMixAsync(sounds,info.Duration,preview,default,compressed:true);
            async Task<string> Export(EditSelection selection)
            {
                var submitted=await service.SubmitAsync(id,selection,default);
                var result=await Terminal(jobs,submitted.Id);Assert.True(result.State==MediaJobState.Completed,result.Message);
                return Assert.IsType<string>(result.Output);
            }
            async Task Heard(string file,double from,bool expected)
            {
                double level=await MediaFixture.BandLevel(file,0,7000,from,.5);
                Assert.True(expected?level>-40:level<-55,$"{Path.GetFileName(file)} at {from} s: {level:0.0} dB");
            }
            var combined=await Export(edited);
            foreach(var file in new[]{preview,combined}){await Heard(file,.7,true);await Heard(file,2.7,false);await Heard(file,4.7,true);}
            var cuts=EditorParts.FromLegacy([new(1,3),new(3.5,6)],null);
            var joined=await Export(cuts.Project(edited with{NativeParts=cuts,Ranges=cuts.Ranges}));
            await Heard(joined,.2,true);await Heard(joined,1.2,false);await Heard(joined,3.2,true);
            var plan=EditorExportService.Plan(await MediaInfo.ProbeAsync(video,localOnly:true),new ClipDetails(DateTimeOffset.UtcNow,null,null),edited,
                Path.Combine(folder,"plan.mp4"),sounds.Select(s=>(s.Source.Path,new AudioStreamInfo{Index=s.StreamIndex,Codec="pcm_s16le",Channels=1})).ToArray(),mixAudio:false);
            Assert.Equal(info.Tracks.Length+1,plan.Tracks.Count);
        }
        finally{await jobs.StopAsync();}
    }

    [Fact]
    public async Task W05_First_native_edit_uses_frozen_mix_then_saved_draft_and_preserves_source()
    {
        string folder=media.Out("w05-initial-mix");Directory.CreateDirectory(folder);
        string video=Path.Combine(folder,"hybrid.mkv");
        await MediaFixture.Run(["-f","lavfi","-i","testsrc2=size=160x90:rate=25",
            "-f","lavfi","-i","sine=frequency=5000:sample_rate=48000",
            "-f","lavfi","-i","sine=frequency=300:sample_rate=48000",
            "-f","lavfi","-i","sine=frequency=2000:sample_rate=48000",
            "-t","4","-map","0:v","-map","1:a","-map","2:a","-map","3:a",
            "-c:v","libx264","-preset","ultrafast","-c:a","pcm_s16le","-ac","2",
            "-metadata:s:a:0","title="+ExportBuilder.FullMixTitle,"-disposition:a:0","default",
            "-metadata:s:a:1","title=Mic","-disposition:a:1","0",
            "-metadata:s:a:2","title=Desktop","-disposition:a:2","0",video]);
        var hash=Hash(video);var (library,id)=await Indexed(video);
        ClipDetailsStore.Write(video,new ClipDetails(DateTimeOffset.UtcNow,"Generated")
            {InitialAudioMix=[new(0,"Mic",0),new(1,"Desktop",25)]});
        var jobs=new MediaJobs(new MediaOwnership(),()=>1);
        try
        {
            var service=new WebEditorService(library,jobs);
            var info=await service.InspectAsync(id,default);
            Assert.Equal(new[]{0d,.25},info.Tracks.Select(t=>t.InitialGain));
            var db=Path.Combine(folder,"draft.sqlite3");
            WebEditDraftService Drafts()
            {
                var index=new Muninn.Library.LibraryIndex(db);
                return new(library,service,s=>index.ReadEditDraftAsync(s.Path,s.Stamp),(s,p,d,ct)=>index.SaveEditDraftAsync(s.Path,s.Stamp,p,d,ct));
            }
            var initial=Muninn.NativeUi.NativeWindow.InitialEditorSelection(info,await Drafts().ReadAsync(id,default,native:true));
            Assert.Equal(new[]{0d,.25},initial.Tracks.Select(t=>t.Gain));
            var actual=await MediaInfo.ProbeAsync(video,localOnly:true);
            Assert.NotNull(actual.PlaybackMix);Assert.DoesNotContain(initial.Tracks,t=>t.Index==actual.PlaybackMix!.Index);
            string pcm=Path.Combine(folder,"first-edit.wav");
            var engine=new MpvPlaybackEngine(new Muninn.Mpv.MpvPlayer(IntPtr.Zero,new Dictionary<string,string>{
                ["vo"]="null",["hwdec"]="no",["force-window"]="no",["ao"]="pcm",["ao-pcm-file"]=pcm,["ao-pcm-waveheader"]="yes",["keep-open"]="yes"}));
            var callbacks=new System.Collections.Concurrent.ConcurrentQueue<Action>();
            using(var controller=new PlaybackController(()=>engine,(_,_)=>Task.FromResult(new PlaybackSource(video,null,null,PlaybackAudioPlan.FromMedia(actual))),new NativeSurfaceState(),new FinishSoundGeometry(),callbacks.Enqueue))
            {
                async Task Until(Func<bool> predicate)
                {
                    var deadline=DateTime.UtcNow.AddSeconds(15);
                    while(DateTime.UtcNow<deadline){while(callbacks.TryDequeue(out var cb))cb();if(predicate())return;await Task.Delay(15);}
                    Assert.Fail("Playback did not settle: "+engine.Get("time-pos"));
                }
                await controller.OpenAsync(id,default);await Until(()=>controller.State(id).Status==PlaybackStateDto.Ready);
                controller.ApplyEdit(id,initial,constrainRanges:false);
                controller.Command(new(id,PlaybackAction.Seek,0));await Until(()=>engine.Get("seeking")=="no");
                controller.Command(new(id,PlaybackAction.Play,null));await Until(()=>engine.Get("eof-reached")=="yes");
            }
            async Task Check(string file)
            {
                Assert.True(await MediaFixture.BandLevel(file,0,300,1,.5)<-60);
                Assert.True(await MediaFixture.BandLevel(file,0,5000,1,.5)<-60);
                double reference=await MediaFixture.BandLevel(video,2,2000,1,.5);
                Assert.InRange(await MediaFixture.BandLevel(file,0,2000,1,.5)-reference,-14,-10);
            }
            await Check(pcm);
            var queued=await service.SubmitAsync(id,initial,default);var completed=await Terminal(jobs,queued.Id);
            Assert.True(completed.State==MediaJobState.Completed,completed.Message);await Check(completed.Output!);
            var edit=initial with{Tracks=[new(initial.Tracks[0].Index,.75)],DisabledTrackGains=new Dictionary<int,double>{{initial.Tracks[1].Index,.5}}};
            await Drafts().SaveAsync(id,edit,null,1.25,default);
            var saved=await Drafts().ReadAsync(id,default,native:true);
            var restored=Muninn.NativeUi.NativeWindow.InitialEditorSelection(await service.InspectAsync(id,default),saved);
            Assert.Equal(edit.Tracks,restored.Tracks);Assert.Equal(.5,restored.DisabledTrackGains[initial.Tracks[1].Index]);Assert.Equal(1.25,saved.Position);
            Assert.Equal(hash,Hash(video));
        }
        finally{await jobs.StopAsync();}
    }

    [Fact]
    public async Task X2_Legacy_single_sound_uses_bounded_float_stage_and_keeps_live_gain_unbaked()
    {
        string folder=media.Out("x2-legacy-preview");Directory.CreateDirectory(folder);
        string path=Path.Combine(folder,"hot-float.wav");
        await MediaFixture.Run(["-f","lavfi","-i","aevalsrc=1.4*sin(2*PI*1000*t)|1.4*sin(2*PI*1000*t):s=48000:d=1",
            "-c:a","pcm_f32le",path]);
        string original=Hash(path);
        var sound=(await EditorSound.ImportAsync(path,3598,3600,default)) with{Gain=.25};
        var selection=new EditSelection([new(0,3600)],null,[],"mp4","high",null) with{Sound=sound};
        var unity=sound with{Gain=1};
        long budget=EditorSound.PreviewBudget([unity],3600);
        Assert.InRange(budget,1,20_000_000);
        // Several coincident sources still produce one stereo bus. A disjoint
        // effect increases only the audible portion of the reservation.
        Assert.Equal(budget,EditorSound.PreviewBudget(Enumerable.Repeat(unity,8).ToArray(),3600));
        Assert.Equal(budget+480000,EditorSound.PreviewBudget([unity,unity with{Offset=1}],3600));
        Assert.Equal(budget,EditorSound.PreviewBudget([unity,unity with{Offset=1,Muted=true}],3600));
        string stagePath;long actualBytes;float peak;
        using(var stage=await EditorSound.PreparePreviewAsync(selection,3600,folder,default))
        {
            stagePath=stage.Path;actualBytes=new FileInfo(stagePath).Length;
            Assert.InRange(actualBytes,1,budget);
            Assert.Equal(".wv",Path.GetExtension(stagePath));
            var info=await MediaInfo.ProbeAsync(stagePath,localOnly:true);
            Assert.InRange(info.Duration,3599.975,3600.025);
            Assert.Equal(2,Assert.Single(info.Audio).Channels);
            string raw=Path.Combine(folder,"hot-window.f32");
            await MediaFixture.Run(["-ss","3598.2","-i",stagePath,"-t","0.5","-map","0:a:0","-c:a","pcm_f32le","-f","f32le",raw]);
            byte[] bytes=File.ReadAllBytes(raw);Assert.InRange(bytes.Length,191000,193000);
            peak=0;for(int i=0;i+4<=bytes.Length;i+=4)peak=Math.Max(peak,Math.Abs(BitConverter.ToSingle(bytes,i)));
            Assert.InRange(peak,1.38f,1.42f); // not clipped by FLAC or pre-scaled by .25
            Assert.True(await MediaFixture.BandLevel(stagePath,0,1000,3597.1,.4)<-65);
            Assert.True(await MediaFixture.BandLevel(stagePath,0,1000,3599.1,.4)<-65);
        }
        Assert.False(File.Exists(stagePath));
        using(var cancel=new CancellationTokenSource())
        {
            var render=EditorSound.PreparePreviewAsync(selection,3600,folder,cancel.Token);
            var deadline=DateTime.UtcNow.AddSeconds(15);
            while(!render.IsCompleted&&DateTime.UtcNow<deadline&&!Directory.EnumerateFiles(folder,".muninn-tmp-*.wv").Any(f=>new FileInfo(f).Length>0))
                await Task.Delay(5);
            Assert.False(render.IsCompleted,"Fixture must cancel an active production staging render.");
            cancel.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(()=>render);
            Assert.Empty(Directory.EnumerateFiles(folder,".muninn-tmp-*.wv"));
        }
        Assert.Equal(original,Hash(path));
        File.WriteAllText(Path.Combine(Path.GetTempPath(),"muninn-x2-legacy-preview-proof.json"),
            System.Text.Json.JsonSerializer.Serialize(new{duration=3600,sourceGain=sound.Gain,legacyReservation=3600L*192000+65536,budget,actualBytes,peak,sourceSha256=original}));
    }

    [Fact]
    public async Task W04_Sparse_hour_preview_budget_cancel_and_verified_waveform()
    {
        string folder=media.Out("w04-hour");Directory.CreateDirectory(folder);
        string path=Path.Combine(folder,"tone.wav");
        await MediaFixture.Run(["-f","lavfi","-i","sine=frequency=5000:sample_rate=48000:duration=1","-c:a","pcm_s16le",path]);
        var original=Hash(path);var sound=await EditorSound.ImportAsync(path,3598,3600,default);
        long budget=EditorSound.PreviewBudget([sound],3600);
        Assert.InRange(budget,1,20_000_000);
        string stagedPath;
        using(var stage=MediaStaging.Reserve(folder,".wv"))
        {
            stagedPath=stage.Path;
            await EditorSound.RenderMixAsync([sound],3600,stage.Path,default,compressed:true,budget:budget);
            Assert.InRange(new FileInfo(stage.Path).Length,1,budget);
            Assert.InRange((await MediaInfo.ProbeAsync(stage.Path,localOnly:true)).Duration,3599.98,3600.02);
            Assert.True(await MediaFixture.BandLevel(stage.Path,0,5000,3598.2,.4)>-40);
            Assert.True(await MediaFixture.BandLevel(stage.Path,0,5000,3597.2,.4)<-65);
            Assert.True(await MediaFixture.BandLevel(stage.Path,0,5000,3599.2,.4)<-65);
        }
        Assert.False(File.Exists(stagedPath));
        using(var stage=MediaStaging.Reserve(folder,".wv"))
        {
            stagedPath=stage.Path;
            await Assert.ThrowsAnyAsync<Exception>(()=>EditorSound.RenderMixAsync([sound],3600,stage.Path,default,compressed:true,budget:4096));
        }
        Assert.False(File.Exists(stagedPath));
        using(var stage=MediaStaging.Reserve(folder,".wv"))
        using(var cancel=new CancellationTokenSource())
        {
            stagedPath=stage.Path;
            var render=EditorSound.RenderMixAsync([sound],3600,stage.Path,cancel.Token,compressed:true,budget:budget);
            var deadline=DateTime.UtcNow.AddSeconds(15);
            while(!render.IsCompleted&&new FileInfo(stage.Path).Length==0&&DateTime.UtcNow<deadline)await Task.Delay(5);
            Assert.False(render.IsCompleted,"Fixture must cancel an active render.");
            cancel.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(()=>render);
        }
        Assert.False(File.Exists(stagedPath));
        var wave=await ExternalSoundWaveform.ExtractAsync(sound,default);
        Assert.Equal(50,wave.Length);Assert.All(wave,p=>Assert.True(p>.04));
        Assert.Equal(original,Hash(path));
        File.AppendAllText(path,"changed");
        await Assert.ThrowsAsync<ExportException>(()=>ExternalSoundWaveform.ExtractAsync(sound,default));
    }

    [Fact]
    public async Task W03_Video_audio_import_and_float_bus_headroom()
    {
        string folder=media.Out("w03-sound-headroom");Directory.CreateDirectory(folder);
        string video=Path.Combine(folder,"donor.mp4");File.Copy(media.TwoTracks,video);
        string videoHash=Hash(video);
        var imported=await EditorSound.ImportAsync(video,0,6,default);
        var donorInfo=await MediaInfo.ProbeAsync(video,localOnly:true);
        Assert.Equal(donorInfo.Audio[0].Index,imported.StreamIndex);
        string donorMix=Path.Combine(folder,"video-audio.wav");
        await EditorSound.RenderMixAsync([imported],6,donorMix,default);
        Assert.True(await MediaFixture.BandLevel(donorMix,0,MediaFixture.MicHz,.25,.5)>-40);
        Assert.True(await MediaFixture.BandLevel(donorMix,0,MediaFixture.DesktopHz,.25,.5)<-60);
        Assert.Equal(videoHash,Hash(video));
        string loud=Path.Combine(folder,"loud.wav");
        await MediaFixture.Run(["-f","lavfi","-i","aevalsrc=0.8*sin(2*PI*5000*t)|0.8*sin(2*PI*5000*t):s=48000:d=1","-c:a","pcm_f32le",loud]);
        var tone=await EditorSound.ImportAsync(loud,1,6,default);
        string bus=Path.Combine(folder,"loud-bus.wv");
        await EditorSound.RenderMixAsync([tone,tone],6,bus,default,compressed:true);
        async Task<float> Peak(string path,string name)
        {
            string raw=Path.Combine(folder,name);
            await MediaFixture.Run(["-i",path,"-map","0:a:0","-c:a","pcm_f32le","-f","f32le",raw]);
            var bytes=File.ReadAllBytes(raw);float peak=0;
            for(int i=0;i+4<=bytes.Length;i+=4)peak=Math.Max(peak,Math.Abs(BitConverter.ToSingle(bytes,i)));
            return peak;
        }
        Assert.InRange(await Peak(bus,"bus.f32"),1.55f,1.61f);
        var info=await MediaInfo.ProbeAsync(media.TwoTracks,localOnly:true);
        var parts=EditorParts.FromLegacy([new(0,info.Duration)],null);
        var selection=parts.Project(new EditSelection(parts.Ranges,null,[],"mp4","high",null)).WithSounds([tone,tone]);
        string pcm=Path.Combine(folder,"only-sound-preview.wav");
        var engine=new MpvPlaybackEngine(new Muninn.Mpv.MpvPlayer(IntPtr.Zero,new Dictionary<string,string>{
            ["vo"]="null",["hwdec"]="no",["force-window"]="no",["ao"]="pcm",["ao-pcm-file"]=pcm,["ao-pcm-waveheader"]="yes",["keep-open"]="yes"
        }));
        var callbacks=new System.Collections.Concurrent.ConcurrentQueue<Action>();
        using(var controller=new PlaybackController(()=>engine,(_,_)=>Task.FromResult(new PlaybackSource(media.TwoTracks,null,null,PlaybackAudioPlan.FromMedia(info))),
            new NativeSurfaceState(),new FinishSoundGeometry(),callbacks.Enqueue))
        {
            async Task Until(Func<bool> predicate)
            {
                var deadline=DateTime.UtcNow.AddSeconds(15);
                while(DateTime.UtcNow<deadline){while(callbacks.TryDequeue(out var callback))callback();if(predicate())return;await Task.Delay(15);}
                Assert.Fail("Only-sound preview did not reach expected state: "+engine.Get("time-pos"));
            }
            await controller.OpenAsync("fixture",default);await Until(()=>controller.State("fixture").Status==PlaybackStateDto.Ready);
            controller.ApplyEdit("fixture",selection,constrainRanges:false,preparedSoundPath:bus);
            controller.Command(new("fixture",PlaybackAction.Seek,0));await Until(()=>engine.Get("seeking")=="no");
            controller.Command(new("fixture",PlaybackAction.Play,null));await Until(()=>engine.Get("eof-reached")=="yes");
        }
        Assert.InRange(await Peak(pcm,"preview.f32"),.8f,.97f);
        Assert.Equal(videoHash,Hash(video));
    }
}
