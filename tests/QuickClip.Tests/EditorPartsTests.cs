using QuickClip.Media;
using QuickClip.Library;
using QuickClip.Gallery;
using System.Text.Json;
using QuickClip.Web;

namespace QuickClip.Tests;

[Collection("media")]
public sealed class EditorPartsTests(MediaFixture media)
{
    [Fact]
    public void Add_overlaps_without_displacing_and_preserves_identity_crop_and_order()
    {
        var initial=EditorParts.FromLegacy([new(0,6)],new(0,0,200,100));
        var added=initial.Add(6,5);
        Assert.Equal(initial.Selected,added.Parts[0]);
        Assert.Equal(new MediaRange(4,6),added.Selected.Range);
        Assert.Null(added.Selected.Crop);
        Assert.Null(added.Validate(6,640,360));
        Assert.NotNull(MediaRanges.Validate(added.Ranges,6));
        var cropped=added.WithCrop(new(2,4,100,200));
        Assert.Equal(initial.Selected,cropped.Select(0).Selected);
        Assert.Equal(added.Selected.Id,cropped.Selected.Id);
        Assert.Equal(added.Selected.Color,cropped.Selected.Color);
        Assert.Equal(initial.Selected,cropped.Remove(1).Selected);
    }

    [Fact]
    public void Ten_part_cap_does_not_truncate_existing_larger_legacy_drafts()
    {
        var p=EditorParts.FromLegacy([new(0,6)],null);
        for(int i=1;i<10;i++)p=p.Add(6,0);
        Assert.Equal(10,p.Parts.Length);
        Assert.Equal(10,p.Parts.Select(x=>x.Id).Distinct().Count());
        Assert.Equal(10,p.Parts.Select(x=>x.Color).Distinct().Count());
        Assert.Equal(EditorParts.AddLimitMessage,Assert.Throws<ExportException>(()=>p.Add(6,0)).Message);
        Assert.Equal(10,p.Remove(9).Add(6,0).Parts.Length);
        var legacy=EditorParts.FromLegacy(Enumerable.Range(0,64).Select(i=>new MediaRange(i,i+0.5)).ToArray(),null);
        Assert.Null(legacy.Validate(64));
        Assert.Equal(64,legacy.Parts.Length);
        foreach(var count in new[]{64,63,11,10})
        {
            var current=legacy;
            while(current.Parts.Length>count)current=current.Remove(0);
            var before=current.Parts.ToArray();
            var selected=current.SelectedId;
            Assert.Equal("Part limit reached (10). Remove parts until fewer than 10 remain.",
                Assert.Throws<ExportException>(()=>current.Add(64,0)).Message);
            Assert.Equal(before,current.Parts);
            Assert.Equal(selected,current.SelectedId);
        }
        var nine=legacy;
        while(nine.Parts.Length>9)nine=nine.Remove(0);
        Assert.Equal(10,nine.Add(64,0).Parts.Length);
        Assert.Equal(new MediaRange(0,0.5),EditorParts.FromLegacy([new(0,0.5)],null).Add(.5,.4).Selected.Range);
    }

    [Fact]
    public void Draft_roundtrip_preserves_order_selected_id_and_independent_crops()
    {
        var parts=EditorParts.FromLegacy([new(3,5)],new(0,0,160,320)).Add(6,1).WithRanges([new(3,5),new(1,4)]).WithCrop(new(20,10,320,180));
        var moved=parts.Move(parts.SelectedId,0);
        Assert.Equal(parts.Parts[1],moved.Parts[0]);
        Assert.Equal(parts.Parts[0],moved.Parts[1]);
        Assert.Equal(parts.SelectedId,moved.SelectedId);
        parts=moved;
        var draft=ClipEditDraft.ForParts(parts,2,false,[]);
        Assert.True(draft.IsValid);
        Assert.Equal(3,draft.StorageVersion);
        Assert.Equal(5,draft.KeptDuration);
        var restored=JsonSerializer.Deserialize<ClipEditDraft>(draft.Serialize())!;
        Assert.True(restored.IsValid);
        Assert.Equal(parts.Parts,restored.NativeParts!.Parts);
        Assert.Equal(parts.SelectedId,restored.NativeParts.SelectedId);
        Assert.Equal((320,180),parts.Canvas(640,360));
        Assert.Equal((640,360),parts.WithCrop(null).Canvas(640,360));
    }

    [Fact]
    public void Canvas_uses_largest_area_and_breaks_equal_area_ties_by_export_order()
    {
        var parts=EditorParts.FromLegacy([new(0,2)],new(0,0,320,180)).Add(6,3).WithCrop(new(0,0,180,320));
        Assert.Equal((320,180),parts.Canvas(640,360));
        Assert.Equal((180,320),parts.Move(parts.SelectedId,0).Canvas(640,360));
        Assert.Equal((640,360),parts.WithCrop(null).Canvas(641,361));
    }

    [Fact]
    public async Task Actual_exports_repeat_overlap_in_creation_order_and_use_independent_crop_canvases()
    {
        var input=media.Out("ordered-parts-source.mp4");
        await MediaFixture.Run(["-f","lavfi","-i","color=red:s=640x360:r=30:d=2","-f","lavfi","-i","color=green:s=640x360:r=30:d=2","-f","lavfi","-i","color=blue:s=640x360:r=30:d=2",
            "-f","lavfi","-i","sine=frequency=300:sample_rate=48000:duration=2",
            "-f","lavfi","-i","sine=frequency=1000:sample_rate=48000:duration=2",
            "-f","lavfi","-i","sine=frequency=2000:sample_rate=48000:duration=2",
            "-f","lavfi","-i","sine=frequency=5000:sample_rate=48000:duration=6",
            "-filter_complex","[0:v][1:v][2:v]concat=n=3:v=1:a=0[v];[3:a][4:a][5:a]concat=n=3:v=0:a=1[a]",
            "-map","[v]","-map","[a]","-map","6:a","-c:a","aac","-c:v","libx264","-pix_fmt","yuv420p",input]);
        var src=await MediaInfo.ProbeAsync(input);
        var before=Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(await File.ReadAllBytesAsync(input)));
        var parts=EditorParts.FromLegacy([new(3,5)],new(0,0,160,320)).Add(6,1).WithRanges([new(3,5),new(1,4)]).WithCrop(new(20,10,320,180));
        var selection=parts.Project(new EditSelection(parts.Ranges,null,[new(src.EditableAudio[0].Index,.5)],"mp4","high",null));
        var details=new ClipDetails(DateTimeOffset.UtcNow,"Test"){Bookmarks=[new(3.5,"Repeat")]};
        var combined=EditorExportService.Plan(src,details,selection,media.Out("ordered-parts-combined.mp4"));
        Assert.Equal(5,combined.Duration,6);
        Assert.Equal((320,180),combined.PartCanvas!.Value);
        var mapped=RangeExportDetails.ForExport(details,combined);
        Assert.Equal(new[]{.5,4.5},mapped.Bookmarks.Select(b=>b.Seconds));
        await ExportRunner.RunAsync(ExportBuilder.BuildArgs(combined),combined.OutputPath,5,new Progress<double>(),CancellationToken.None);
        var probe=await MediaInfo.ProbeAsync(combined.OutputPath);
        Assert.InRange(probe.Duration,4.95,5.1);
        Assert.Equal(320,probe.Video!.Width);
        Assert.Equal(180,probe.Video.Height);
        Assert.Single(probe.Audio);
        async Task CheckTone(string path,double at,int hz)
        {
            double level=await MediaFixture.BandLevel(path,0,hz,at,.35);
            Assert.InRange(level,-39,-23);
            foreach(int other in new[]{300,1000,2000,5000}.Where(x=>x!=hz))
                Assert.True(level-(await MediaFixture.BandLevel(path,0,other,at,.35))>22);
        }
        await CheckTone(combined.OutputPath,.35,1000);
        await CheckTone(combined.OutputPath,1.35,2000);
        await CheckTone(combined.OutputPath,2.35,300);
        await CheckTone(combined.OutputPath,4.35,1000);
        // Actual decoded RGB samples, not merely graph strings: green, blue, red, green.
        async Task<byte[]> Pixel(double at,int x,int y)
        {
            string path=media.Out($"ordered-pixel-{at}-{x}-{y}.rgb");
            await MediaFixture.Run(["-ss",Fmt.Num(at),"-i",combined.OutputPath,"-frames:v","1","-vf",$"format=rgb24,crop=1:1:{x}:{y}","-f","rawvideo","-pix_fmt","rgb24",path]);
            return await File.ReadAllBytesAsync(path);
        }
        var green=await Pixel(.5,160,90);
        var blue=await Pixel(1.5,160,90);
        var red=await Pixel(2.5,160,90);
        var repeated=await Pixel(4.5,160,90);
        Assert.True(green[1]>90&&green[0]<30&&green[2]<30);
        Assert.True(blue[2]>180&&blue[0]<30&&blue[1]<30);
        Assert.True(red[0]>180&&red[1]<30&&red[2]<30);
        Assert.True(repeated[1]>90&&repeated[0]<30&&repeated[2]<30);
        Assert.All(await Pixel(.5,8,90),b=>Assert.InRange(b,0,15));
        Assert.True((await Pixel(2.5,8,90))[0]>180);
        for(int i=0;i<2;i++)
        {
            var request=EditorExportService.Plan(src,details,parts.Single(selection,i),media.Out($"ordered-separate-{i}.mp4"));
            await ExportRunner.RunAsync(ExportBuilder.BuildArgs(request),request.OutputPath,request.Duration,new Progress<double>(),CancellationToken.None);
            var separate=await MediaInfo.ProbeAsync(request.OutputPath);
            Assert.InRange(separate.Duration,parts.Parts[i].Range.Length-.05,parts.Parts[i].Range.Length+.1);
            Assert.Equal(parts.Parts[i].Crop!.W,separate.Video!.Width);
            Assert.Equal(parts.Parts[i].Crop!.H,separate.Video.Height);
            Assert.Single(separate.Audio);
            await CheckTone(request.OutputPath,i==0?.35:2.35,1000);
        }
        var reordered=parts.Move(parts.SelectedId,0);
        var reversed=EditorExportService.Plan(src,details,reordered.Project(selection),media.Out("reordered-combined.mp4"));
        Assert.Equal(5,reversed.Duration,6);
        Assert.Equal(new[]{2.5,3.5},RangeExportDetails.ForExport(details,reversed).Bookmarks.Select(b=>b.Seconds));
        await ExportRunner.RunAsync(ExportBuilder.BuildArgs(reversed),reversed.OutputPath,5,new Progress<double>(),CancellationToken.None);
        await CheckTone(reversed.OutputPath,.35,300);
        await CheckTone(reversed.OutputPath,1.35,1000);
        await CheckTone(reversed.OutputPath,3.35,1000);
        await CheckTone(reversed.OutputPath,4.35,2000);
        Assert.InRange((await MediaInfo.ProbeAsync(reversed.OutputPath)).Duration,4.95,5.1);
        // Cancellation during a real encode: synchronous callback cancels when
        // FFmpeg has reported progress, not merely a pre-cancelled token.
        var cancelled=combined with{OutputPath=media.Out("ordered-cancelled.mp4")};
        using var cts=new CancellationTokenSource();
        bool progressSeen=false;
        await Assert.ThrowsAnyAsync<OperationCanceledException>(()=>ExportRunner.RunAsync(
            ExportBuilder.BuildArgs(cancelled),cancelled.OutputPath,cancelled.Duration,
            new ProgressCallback<double>(_=>{progressSeen=true;cts.Cancel();}),cts.Token));
        Assert.True(progressSeen);
        Assert.False(File.Exists(cancelled.OutputPath));
        Assert.Equal(before,Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(await File.ReadAllBytesAsync(input))));
    }
}
