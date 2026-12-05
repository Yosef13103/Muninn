using System.Globalization;
using System.Text.Json;
using System.Windows.Media.Imaging;
using QuickClip.Gallery;
using QuickClip.Library;
using QuickClip.Recording;

namespace QuickClip.Media;

internal sealed record FrameScreenshot(Guid Id, Guid SourceClipId, string SourcePath, FileStamp SourceStamp,
    string Path, FileStamp ImageStamp, string Game, string Title, double SourceSeconds, long Pts, string TimeBase,
    int Width, int Height, DateTimeOffset CreatedAt);

internal static class FrameScreenshots
{
    private static string Journal => Path.Combine(AppProfile.LocalDirectory, "frame-screenshots");
    private static string Number(double n) => n.ToString("0.#########", CultureInfo.InvariantCulture);
    internal static async Task<FrameScreenshot> CaptureAsync(MediaSource source, Guid clipId, string game, string title,
        double seconds, string directory, CancellationToken ct, Action<FileStream>? flushJournal = null)
    {
        if (clipId == Guid.Empty || source.Stamp.Identity == null || !double.IsFinite(seconds) || seconds < 0 ||
            SharedReplayManifest.IsManifest(source.Path))
            throw new ExportException("An indexed ordinary video with a settled source frame is required.");
        using var lease = MediaOwnership.Current.TryAcquire([source], []) ?? throw new ExportException("Source is busy.");
        var stable = MediaSource.HoldVerifiedPaths([source], ct);
        using var reads = stable.Reads;
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(TimeSpan.FromSeconds(45));
        var token = deadline.Token;
        var input = stable.Paths[0];
        var info = await MediaInfo.ProbeAsync(input, token, localOnly: true);
        var video = info.Video ?? throw new ExportException("No video stream.");
        string tb = video.TimeBase ?? "";
        var fraction = tb.Split('/');
        if (fraction.Length != 2 || !long.TryParse(fraction[0], out long numerator) ||
            !long.TryParse(fraction[1], out long denominator) || numerator <= 0 || denominator <= 0)
            throw new ExportException("Video time base unavailable.");
        double target = seconds + info.StartTime;
        double start = Math.Max(0, target - 8);
        var probe = await Proc.RunAsync(Deps.FFprobe ?? throw new ExportException("FFprobe unavailable."),
            ["-v","error","-protocol_whitelist","file","-select_streams", video.Index.ToString(CultureInfo.InvariantCulture),
             "-read_intervals", Number(start)+"%"+Number(target+2), "-show_frames",
             "-show_entries","frame=best_effort_timestamp","-of","json",input],token);
        if (probe.ExitCode != 0) throw new ExportException("Could not inspect decoded timestamps.");
        using var json = JsonDocument.Parse(probe.StdOut);
        var pts = new List<long>();
        foreach (var f in json.RootElement.GetProperty("frames").EnumerateArray())
            if (f.TryGetProperty("best_effort_timestamp", out var p) && p.TryGetInt64(out long t) &&
                Math.Abs(t * (double)numerator / denominator - target) <= 0.001)
                pts.Add(t);
        if (pts.Distinct().Count() != 1) throw new ExportException("The displayed frame could not be matched unambiguously. Pause and try another frame.");
        long chosen = pts[0];
        double actual = chosen * (double)numerator / denominator - info.StartTime;
        MediaProcessing.RequireSafeDirectory(directory);
        if (!NativeUi.NativePreviewGate.PermitsPath(directory, directory: true, allowMissing: true))
            throw new ExportException("Screenshot destination is not permitted.");
        Directory.CreateDirectory(directory);
        using var stage = MediaStaging.Reserve(directory, ".png");
        var args = new List<string> { "-hide_banner","-nostdin","-v","error","-y","-protocol_whitelist","file","-copyts" };
        if (seconds > 8) args.AddRange(["-ss", Number(seconds - 8)]);
        args.AddRange(["-i",input,"-map","0:"+video.Index,"-vf","settb=expr="+tb+",select=eq(pts\\,"+chosen.ToString(CultureInfo.InvariantCulture)+")",
            "-frames:v","1","-fps_mode","passthrough","-threads","2","-c:v","png","-f","image2","-update","1",stage.Path]);
        using (stage.HoldForExternalWrite())
        {
            var result = await Proc.RunAsync(Deps.FFmpeg ?? throw new ExportException("FFmpeg unavailable."), args, token);
            if (result.ExitCode != 0) throw new ExportException("Could not extract the exact decoded frame.");
        }
        var stamp = stage.ReadCompletedStamp();
        var bitmap = ReadImage(new MediaSource(stage.Path, stamp));
        if (bitmap.PixelWidth != video.Width || bitmap.PixelHeight != video.Height)
            throw new ExportException("Decoded frame dimensions differ from the source.");
        string stem = ClipNaming.SafeComponent(game+" - "+title+" - "+TimeSpan.FromSeconds(Math.Max(0, actual)).ToString(@"hh\-mm\-ss\.fff",CultureInfo.InvariantCulture));
        Guid id = Guid.NewGuid();
        string path = Path.Combine(directory, stem+" - "+id.ToString("N")[..8]+".png");
        token.ThrowIfCancellationRequested();
        if (!LibraryFiles.TryRenameVerifiedSibling(stage.Path, stamp, path))
            throw new ExportException("Could not publish the verified screenshot.");
        FileStamp publishedStamp = stamp;
        try
        {
            var published = MediaSource.Capture(path);
            if (!stamp.MatchesPublishedRename(published.Stamp))
                throw new ExportException("The screenshot changed during publication.");
            publishedStamp = published.Stamp;
            using var image = published.OpenVerified();
            var record = new FrameScreenshot(id,clipId,source.Path,source.Stamp,path,publishedStamp,game,title,actual,chosen,tb,bitmap.PixelWidth,bitmap.PixelHeight,DateTimeOffset.UtcNow);
            string journal = Journal;
            MediaProcessing.RequireSafeDirectory(journal);
            Directory.CreateDirectory(journal);
            var (journalStage, writer) = MediaStaging.ReserveOpen(journal, ".tmp");
            using (journalStage)
            {
                using (writer)
                {
                    JsonSerializer.Serialize(writer, record);
                    if (flushJournal == null) writer.Flush(flushToDisk: true);
                    else flushJournal(writer);
                }
                token.ThrowIfCancellationRequested();
                if (!LibraryFiles.TryRenameVerifiedSibling(journalStage.Path, journalStage.ReadCompletedStamp(),
                    Path.Combine(journal, id.ToString("N") + ".json")))
                    throw new ExportException("Could not publish the screenshot journal.");
            }
            return record;
        }
        catch (Exception failure)
        {
            if (!LibraryFiles.TryDeleteVerified(path, publishedStamp, requireSingleLink: true))
                throw new IOException("Could not roll back the published screenshot.", failure);
            throw;
        }
    }

    internal static BitmapSource ReadImage(MediaSource source)
    {
        using var handle = source.OpenVerified();
        using var stream = new FileStream(handle,FileAccess.Read);
        var image = new PngBitmapDecoder(stream,BitmapCreateOptions.PreservePixelFormat,BitmapCacheOption.OnLoad).Frames[0];
        image.Freeze();
        return image;
    }

    internal static IReadOnlyList<FrameScreenshot> List()
    {
        if (!Directory.Exists(Journal)) return [];
        var result = new List<FrameScreenshot>();
        foreach (string file in Directory.EnumerateFiles(Journal,"*.json").Take(4096))
        {
            try
            {
                if (LibraryFiles.InspectPath(file,false)!=ClipAvailability.Available || new FileInfo(file).Length > 65536) continue;
                using var stream = File.OpenRead(file);
                if (JsonSerializer.Deserialize<FrameScreenshot>(stream) is {} row &&
                    row.SourceClipId != Guid.Empty && row.ImageStamp.Identity != null &&
                    Path.GetExtension(row.Path).Equals(".png",StringComparison.OrdinalIgnoreCase) &&
                    string.Equals(Path.GetFileName(Path.GetDirectoryName(row.Path)),"Screenshots",StringComparison.OrdinalIgnoreCase))
                    result.Add(row);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or ArgumentException) { }
        }
        return result.OrderByDescending(r=>r.CreatedAt).ToArray();
    }
}
