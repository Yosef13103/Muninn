using System.IO.Compression;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text.Json;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using QuickClip.Media;

namespace QuickClip.Tests;

[Collection("media")]
public sealed class PostShareMediaStatusTests(MediaFixture media)
{
    [Fact]
    public async Task PhoneAdmissionKeeps32VerifiedOutputsAcrossHistoryEviction()
    {
        var jobs = new MediaJobs(MediaOwnership.Current, () => 1);
        var source = MediaSource.Capture(media.TwoTracks);
        byte[] original = SHA256.HashData(File.ReadAllBytes(source.Path));
        var expected = new List<MediaSource>();
        Guid first = Guid.Empty;
        var (unrelatedId, unrelatedOutput) = (Guid.Empty, media.Out("phone-unrelated.mp4"));
        (Guid Id, Task<MediaJobView> Completion) Submit(string path) =>
            jobs.Submit(new("Generated share", true, [source], path, (job, _) =>
            {
                File.Copy(source.Path, path);
                return Task.FromResult(job.Published(MediaSource.Capture(path)));
            }));

        try
        {
            bool admitted = false;
            await LanShareSession.PrepareAndAdmitAsync(32, [], async i =>
            {
                if (i == 16)
                {
                    var unrelated = Submit(unrelatedOutput);
                    unrelatedId = unrelated.Id;
                    Assert.Equal(MediaJobState.Completed, (await unrelated.Completion).State);
                }
                var job = Submit(media.Out($"phone-batch-{i}.mp4"));
                if (i == 0) first = job.Id;
                var result = await job.Completion;
                expected.Add(MediaSource.Capture(media.Out($"phone-batch-{i}.mp4")));
                return result;
            }, selected =>
            {
                admitted = true;
                Assert.Null(jobs.CompletionFor(first));
                Assert.Contains(jobs.Snapshot(), job => job.Id == unrelatedId);
                Assert.Equal(expected.ToArray(), selected.Select(item => item.Source).ToArray());
                foreach (var item in selected)
                {
                    using var mutation = MediaOwnership.Current.TryMutate(item.Source.Path);
                    Assert.Null(mutation);
                    Assert.ThrowsAny<IOException>(() =>
                        File.OpenHandle(item.Source.Path, FileMode.Open, FileAccess.Write, FileShare.ReadWrite).Dispose());
                }
            }, default);
            Assert.True(admitted);
            using var released = MediaOwnership.Current.TryMutate(expected[0].Path);
            Assert.NotNull(released);
            source.Verify();
            Assert.Equal(original, SHA256.HashData(File.ReadAllBytes(source.Path)));
        }
        finally { await jobs.StopAsync(); }
    }

    [Fact]
    public async Task PhoneShareEncodesH264Yuv444pAsVerifiedYuv420p()
    {
        string path = media.Out("phone-high444.mp4");
        await MediaFixture.Run(["-f", "lavfi", "-i", "testsrc=size=640x360:rate=30:duration=2",
            "-c:v", "libx264", "-preset", "ultrafast", "-qp", "0", "-pix_fmt", "yuv444p", path]);
        var source = MediaSource.Capture(path);
        byte[] original = SHA256.HashData(File.ReadAllBytes(path));
        Assert.Equal("yuv444p", (await MediaInfo.ProbeAsync(path, localOnly: true)).Video!.PixelFormat);
        var jobs = new MediaJobs(new MediaOwnership(), () => 1);
        try
        {
            var phone = new SharingProfile(Guid.NewGuid(), "Phone", 4000);
            var result = await ClipSharing.SubmitShare(path, phone, null, jobs, source,
                phoneCompatible: true).Completion;
            Assert.True(result.State == MediaJobState.Completed, result.Message);
            var output = await MediaInfo.ProbeAsync(result.Output!, localOnly: true);
            Assert.Equal("h264", output.Video!.Codec);
            Assert.Equal("yuv420p", output.Video.PixelFormat);
            source.Verify();
            Assert.Equal(original, SHA256.HashData(File.ReadAllBytes(path)));
        }
        finally { await jobs.StopAsync(); }
    }

    [Fact]
    public async Task GeneratedLanFilesDownloadRangeZipAndRevoke()
    {
        var adapter=new LanShareSession.Adapter("Loopback fixture",IPAddress.Loopback,IPAddress.Parse("255.0.0.0"));
        var png=media.Out("phone-test.png");
        await MediaFixture.Run(["-i",media.TwoTracks,"-frames:v","1","-threads","1",png]);
        var paths=new[]{media.TwoTracks,png};
        var files=paths.Select(p=>new LanShareSession.Selection(MediaSource.Capture(p),Path.GetFileName(p))).ToArray();
        Assert.Throws<ExportException>(()=>LanShareSession.Start(adapter,files,true));
        Assert.Throws<ExportException>(()=>LanShareSession.StartLoopbackFixture(files,false,TimeSpan.FromSeconds(30)));
        var session=LanShareSession.StartLoopbackFixture(files,true,TimeSpan.FromSeconds(30));
        Assert.Equal(IPAddress.Loopback.ToString(),session.Address.Host);
        using var client=new HttpClient(new HttpClientHandler{UseProxy=false}){Timeout=TimeSpan.FromSeconds(6)};
        try
        {
            var page=await client.GetStringAsync(session.Address);
            Assert.Contains("download/0",page);Assert.Contains("download/1",page);
            for(int i=0;i<paths.Length;i++)
            {
                var data=await client.GetByteArrayAsync(new Uri(session.Address,"download/"+i));
                Assert.Equal(SHA256.HashData(File.ReadAllBytes(paths[i])),SHA256.HashData(data));
            }
            using var req=new HttpRequestMessage(HttpMethod.Get,new Uri(session.Address,"preview/0"));
            req.Headers.Range=new RangeHeaderValue(10,29);
            using var response=await client.SendAsync(req);
            Assert.Equal(HttpStatusCode.PartialContent,response.StatusCode);
            Assert.Equal(File.ReadAllBytes(paths[0])[10..30],await response.Content.ReadAsByteArrayAsync());
            using var zip=new ZipArchive(new MemoryStream(await client.GetByteArrayAsync(new Uri(session.Address,"all"))));
            Assert.Equal(2,zip.Entries.Count);
            foreach(var p in paths){using var content=zip.GetEntry(Path.GetFileName(p))!.Open();Assert.Equal(SHA256.HashData(File.ReadAllBytes(p)),SHA256.HashData(content));}
            using var denied=await client.GetAsync(new Uri(session.Address,"/wrong/download/0"));
            Assert.Equal(HttpStatusCode.NotFound,denied.StatusCode);
        }
        catch(HttpRequestException){throw new InvalidOperationException("Generated LAN transfer request failed; token suppressed.");}
        finally{await session.DisposeAsync();}
        Assert.False(session.Active);
        bool blocked=false;
        try{using var response=await client.GetAsync(session.Address);blocked=!response.IsSuccessStatusCode;}
        catch(HttpRequestException){blocked=true;}
        Assert.True(blocked,"Revoked transfer remained reachable.");
        await using var expiring=LanShareSession.StartLoopbackFixture(files,true,TimeSpan.FromMilliseconds(200));
        await Task.Delay(700);Assert.False(expiring.Active);
    }

    [Fact]
    public async Task DestinationPreparedMediaAndProfileOrder()
    {
        var settings=new AppSettings();
        var local=new SharingProfile(Guid.NewGuid(),"Custom size",8);
        var x=new SharingProfile(Guid.NewGuid(),"Custom social",12,ShareDestination.X);
        Assert.True(SharingProfiles.TrySavePriority(settings,[x,local],_=>true));
        Assert.Equal(x,SharingProfiles.Default(settings));
        Assert.Equal(new[]{x,local},SharingProfiles.GetPriorityOrder(settings));
        Assert.Equal(12,ShareDestinations.Limit(x));
        var jobs=new MediaJobs(new MediaOwnership(),()=>1);
        try
        {
            var source=MediaSource.Capture(media.TwoTracks);
            var result=await ClipSharing.SubmitShare(media.TwoTracks,x,null,jobs,source).Completion;
            Assert.True(result.State==MediaJobState.Completed,result.Message);
            var output=await MediaInfo.ProbeAsync(result.Output!,localOnly:true);
            ShareDestinations.Verify(output,x);
            Assert.Equal("h264",output.Video!.Codec);Assert.Single(output.Audio);
            source.Verify();
        }
        finally{await jobs.StopAsync();}
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public async Task VerticalDestinationProducesVerifiedNineBySixteen(int framing)
    {
        var profile=new SharingProfile(Guid.NewGuid(),"Vertical fixture",12,ShareDestination.Shorts) with{Framing=(ShareFraming)framing};
        var jobs=new MediaJobs(new MediaOwnership(),()=>1);
        try
        {
            var source=MediaSource.Capture(media.TwoTracks);
            var result=await ClipSharing.SubmitShare(media.TwoTracks,profile,null,jobs,source).Completion;
            Assert.True(result.State==MediaJobState.Completed,result.Message);
            var output=await MediaInfo.ProbeAsync(result.Output!,localOnly:true);
            ShareDestinations.Verify(output,profile);
            Assert.Equal((long)output.Video!.Width*16,(long)output.Video.Height*9);
            source.Verify();
        }
        finally{await jobs.StopAsync();}
    }

    [Fact]
    public async Task AnamorphicFitPadPreservesDecodedDisplayAspect()
    {
        string path = media.Out("anamorphic-fit.mp4");
        await MediaFixture.Run(["-f", "lavfi", "-i", "color=white:size=720x576:rate=30:duration=2",
            "-vf", "noise=alls=6:allf=t,setsar=16/15", "-c:v", "libx264", "-preset", "ultrafast", "-qp", "0", path]);
        var source = MediaSource.Capture(path);
        byte[] original = SHA256.HashData(File.ReadAllBytes(path));
        Assert.Equal("16:15", (await MediaInfo.ProbeAsync(path, localOnly: true)).Video!.SampleAspectRatio);
        var jobs = new MediaJobs(new MediaOwnership(), () => 1);
        try
        {
            var profile = new SharingProfile(Guid.NewGuid(), "Vertical fixture", 12, ShareDestination.Shorts)
                with { Framing = ShareFraming.FitPad };
            var result = await ClipSharing.SubmitShare(path, profile, null, jobs, source).Completion;
            Assert.True(result.State == MediaJobState.Completed, result.Message);
            var video = (await MediaInfo.ProbeAsync(result.Output!, localOnly: true)).Video!;
            Assert.Equal("1:1", video.SampleAspectRatio);
            Assert.Equal(video.Width * 16, video.Height * 9);

            string decoded = media.Out("anamorphic-fit-decoded.png");
            await MediaFixture.Run(["-i", result.Output!, "-frames:v", "1", "-threads", "1", decoded]);
            var bitmap = new FormatConvertedBitmap(FrameScreenshots.ReadImage(MediaSource.Capture(decoded)), PixelFormats.Gray8, null, 0);
            var pixels = new byte[video.Width * video.Height];
            bitmap.CopyPixels(pixels, video.Width, 0);
            int width = Enumerable.Range(0, video.Width).Count(x => pixels[video.Height / 2 * video.Width + x] > 128);
            int height = Enumerable.Range(0, video.Height).Count(y => pixels[y * video.Width + video.Width / 2] > 128);
            Assert.True(width > 0 && height > 0 && height < video.Height);
            Assert.InRange(Math.Abs(width - height * 4d / 3), 0, 3);
            source.Verify();
            Assert.Equal(original, SHA256.HashData(File.ReadAllBytes(path)));
        }
        finally { await jobs.StopAsync(); }
    }

    [Fact]
    public async Task ScreenshotJournalFlushFailureRollsBackAndRetryPublishesOneRecord()
    {
        var source = MediaSource.Capture(media.TwoTracks);
        byte[] original = SHA256.HashData(File.ReadAllBytes(source.Path));
        string directory = media.Out(Path.Combine("screenshot-retry", "Screenshots"));
        string journal = Path.Combine(AppProfile.LocalDirectory, "frame-screenshots");
        string[] JournalFiles() => Directory.Exists(journal)
            ? Directory.GetFiles(journal).Order(StringComparer.Ordinal).ToArray() : [];
        var before = JournalFiles();
        Guid id = Guid.NewGuid();
        var failure = await Assert.ThrowsAsync<IOException>(() =>
            FrameScreenshots.CaptureAsync(source, id, "Fixture", "Retry", 0, directory, default, writer =>
            {
                Assert.Single(Directory.GetFiles(directory, "*.png"));
                writer.Flush(flushToDisk: true);
                throw new IOException("Injected journal flush failure.");
            }));
        Assert.Equal("Injected journal flush failure.", failure.Message);
        Assert.Empty(Directory.GetFiles(directory));
        Assert.Equal(before, JournalFiles());
        Assert.DoesNotContain(FrameScreenshots.List(), row => row.SourceClipId == id);
        source.Verify();
        Assert.Equal(original, SHA256.HashData(File.ReadAllBytes(source.Path)));

        var record = await FrameScreenshots.CaptureAsync(source, id, "Fixture", "Retry", 0, directory, default);
        Assert.Equal(record, Assert.Single(FrameScreenshots.List(), row => row.SourceClipId == id));
        Assert.Equal(record.Path, Assert.Single(Directory.GetFiles(directory)));
        Assert.Equal(Path.Combine(journal, record.Id.ToString("N") + ".json"), Assert.Single(JournalFiles().Except(before)));
        Assert.Equal(record.Width, FrameScreenshots.ReadImage(new MediaSource(record.Path, record.ImageStamp)).PixelWidth);
        source.Verify();
        Assert.Equal(original, SHA256.HashData(File.ReadAllBytes(source.Path)));
    }

    [Fact]
    public async Task ExactVfrFrameMatchesIndependentOrdinalAndPersists()
    {
        string vfr=media.Out("vfr-cut.mkv");
        await MediaFixture.Run(["-f","lavfi","-i","testsrc2=size=320x180:rate=30:duration=2",
            "-vf","select='not(mod(n,2))+not(mod(n,7))'","-fps_mode","vfr","-c:v","libx264","-pix_fmt","yuv420p",vfr]);
        var probe=await Proc.RunAsync(Deps.FFprobe!,["-v","error","-select_streams","v:0","-show_frames","-show_entries","frame=best_effort_timestamp,best_effort_timestamp_time","-of","json",vfr]);
        Assert.Equal(0,probe.ExitCode);
        using var json=JsonDocument.Parse(probe.StdOut);
        var frame=json.RootElement.GetProperty("frames")[10];
        long pts=frame.GetProperty("best_effort_timestamp").GetInt64();
        double time=double.Parse(frame.GetProperty("best_effort_timestamp_time").GetString()!,System.Globalization.CultureInfo.InvariantCulture);
        var info=await MediaInfo.ProbeAsync(vfr,localOnly:true);
        Guid id=Guid.NewGuid();
        var record=await FrameScreenshots.CaptureAsync(MediaSource.Capture(vfr),id,"Fixture","VFR",time-info.StartTime,media.Out("Screenshots"),default);
        Assert.Equal(pts,record.Pts);Assert.Equal(id,record.SourceClipId);Assert.Equal(320,record.Width);Assert.Equal(180,record.Height);
        var reference=media.Out("reference.png");
        await MediaFixture.Run(["-i",vfr,"-vf","select=eq(n\\,10)","-frames:v","1","-threads","2",reference]);
        var actual=FrameScreenshots.ReadImage(new MediaSource(record.Path,record.ImageStamp));
        var expected=FrameScreenshots.ReadImage(MediaSource.Capture(reference));
        int stride=(actual.PixelWidth*actual.Format.BitsPerPixel+7)/8;
        var a=new byte[stride*actual.PixelHeight];var b=new byte[a.Length];
        actual.CopyPixels(a,stride,0);expected.CopyPixels(b,stride,0);
        Assert.Equal(SHA256.HashData(b),SHA256.HashData(a));
        Assert.Contains(record,FrameScreenshots.List());
    }

    [Fact]
    public async Task ResourceCountersHaveRealMemoryAndWarmup()
    {
        using var sampler=new LiveResourceSampler();
        var first=sampler.Read();
        Assert.Null(first.CpuPercent);Assert.True(first.PrivateBytes>0);
        await Task.Delay(1100);
        var second=sampler.Read();
        Assert.NotNull(second.CpuPercent);Assert.InRange(second.CpuPercent!.Value,0,100);
        Assert.True(second.PrivateBytes>0);Assert.True(second.SystemTotalBytes>0);
        if(second.GpuPercent is double gpu)Assert.InRange(gpu,0,100);
    }
}
