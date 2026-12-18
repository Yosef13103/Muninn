using System.Diagnostics;
using Muninn.Mpv;

namespace Muninn.Media;

internal sealed record CropPreview(int Width, int Height, byte[] Pixels);
internal sealed record AutomaticCropPlan(MediaSource Source, EditSelection Selection, (int W, int H) Canvas,
    IReadOnlyList<CropPreview> Previews);

// Analysis returns proposed crops. The caller decides whether to apply them.
internal static class AutomaticCropExport
{
    internal static async Task<Library.ClipEditDraft?> AnalyzeRecordingAsync(MediaSource source,
        Gallery.ClipDetails details, bool preserveOverlays, CancellationToken token)
    {
        if (Recording.SharedReplayManifest.IsManifest(source.Path)) return null;
        using var lease = MediaOwnership.Current.TryAcquire([source], []);
        if (lease == null) return null;
        var pin = MediaSource.HoldVerifiedPaths([source], token);
        using var reads = pin.Reads;
        var media = await MediaInfo.ProbeAsync(pin.Paths[0], token, localOnly: true).ConfigureAwait(false);
        var video = RequireVideo(media);
        var info = EditorExportService.Describe(media, details);
        var crop = await DetectAsync(pin.Paths[0], video, new(0, info.Duration), preserveOverlays,
            null, token).ConfigureAwait(false);
        if (crop == null) return null;
        var tracks = info.Tracks.Select(t => new Library.DraftTrack(t.Index, true, t.InitialGain, t.Name)).ToArray();
        return new(0, info.Duration, 0, false, tracks, new(true, crop.X, crop.Y, crop.W, crop.H, 0));
    }

    internal static async Task<AutomaticCropPlan> AnalyzeAsync(MediaSource source, EditSelection selection,
        bool preserveOverlays, IProgress<double> progress, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (Recording.SharedReplayManifest.IsManifest(source.Path))
            throw new ExportException("Export the shared timeline to a video file before applying automatic crop.");
        using var lease = MediaOwnership.Current.TryAcquire([source], [])
            ?? throw new ExportException("This clip is in use by another edit.");
        var pin = MediaSource.HoldVerifiedPaths([source], token);
        using var reads = pin.Reads;
        string path = pin.Paths[0];
        var media = await MediaInfo.ProbeAsync(path, token, localOnly: true).ConfigureAwait(false);
        var format = EditorExportService.OutputContainer(selection.Format, Path.GetExtension(source.Path).ToLowerInvariant());
        if (!format.HasVideo || format.IsGif)
            throw new ExportException("Choose a video format for automatic crop.");
        var v = RequireVideo(media);
        if (selection.Ranges.Length == 0) throw new ExportException("Select a video range first.");
        var parts = selection.NativeParts ?? EditorParts.FromLegacy(selection.Ranges, selection.Crop);
        if (parts.Validate(media.Duration, v.Width, v.Height) != null ||
            !parts.Ranges.SequenceEqual(selection.Ranges) || parts.Selected.Crop != selection.Crop)
            throw new ExportException("Reopen the clip to refresh its edit ranges.");

        var analysis = await ScanAsync(path, v, parts.Selected, preserveOverlays, progress, token).ConfigureAwait(false);
        var result = analysis.Apply(parts, false, v);
        var canvas = result.Canvas(v.Width, v.Height);
        var preview = await PreviewAsync(path,v,result.Selected,canvas,token).ConfigureAwait(false);
        progress.Report(1);
        token.ThrowIfCancellationRequested();
        return new(source, result.Project(selection), canvas, [preview]);
    }

    internal static async Task<(VideoStreamInfo Video, FrameAnalysis Analysis)> AnalyzePartAsync(
        MediaSource source, EditorPart part, bool preserve, IProgress<double> progress, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (Recording.SharedReplayManifest.IsManifest(source.Path))
            throw new ExportException("Export the shared timeline to a video file first.");
        using var lease = MediaOwnership.Current.TryAcquire([source], [])
            ?? throw new ExportException("This clip is in use by another edit.");
        var pin = MediaSource.HoldVerifiedPaths([source], token);
        using var reads = pin.Reads;
        var media = await MediaInfo.ProbeAsync(pin.Paths[0], token, localOnly:true).ConfigureAwait(false);
        var video = RequireVideo(media);
        if (EditorParts.ValidateRanges([part.Range],media.Duration) != null ||
            !EditorParts.ValidCrop(part.Crop,video.Width,video.Height))
            throw new ExportException("Reopen the clip to refresh this Part.");
        return (video, await ScanAsync(pin.Paths[0],video,part,preserve,progress,token).ConfigureAwait(false));
    }

    private static async Task<FrameAnalysis> ScanAsync(string path, VideoStreamInfo video, EditorPart part,
        bool preserve, IProgress<double> progress, CancellationToken token)
    {
        int width = part.Crop?.W ?? video.Width, height = part.Crop?.H ?? video.Height;
        if (width < 64 || height < 64) throw new ExportException("The retained picture is too small to analyze.");
        var (w,h) = AutoCropDetector.AnalysisSize(width,height);
        var data = new byte[w*h];
        var frame = new AutoCropFrame(data,w,h,w,fullRange:false);
        var scan = new FrameScan(width,height,part.Range,preserve);
        string crop = part.Crop is {} c ? $"crop={c.W}:{c.H}:{c.X}:{c.Y}," : "";
        string filters = crop + $"format=yuv420p,settb=AVTB,bbox=min_val=32,scale={w}:{h}:flags=area:out_range=tv,format=yuv420p,extractplanes=y";
        int percent = -1;
        await DecodeAsync(path,video,part.Range,filters,"gray",data,null,token,inspect:line =>
        {
            int next = (int)(90*scan.Read(line,frame));
            if (next > percent) progress.Report((percent=next)/100d);
        }).ConfigureAwait(false);
        progress.Report(.9);
        token.ThrowIfCancellationRequested();
        return scan.Finish();
    }

    private static VideoStreamInfo RequireVideo(MediaInfo media)
    {
        if (media.Video is not { Width: >= 64, Height: >= 64 } v || (long)v.Width * v.Height > 33_554_432 ||
            ((v.Width | v.Height) & 1) != 0 || v.SampleAspectRatio is not (null or "1:1" or "0:1" or "N/A"))
            throw new ExportException("Automatic crop needs an even-sized, square-pixel video.");
        return v;
    }

    // Inspect every decoded frame, including short reveals between sampling intervals. Only trim
    // the intersection of verified mattes. A changing aspect or ambiguous scene can veto a crop.
    private static async Task<EditCrop?> DetectAsync(string path, VideoStreamInfo video, MediaRange range,
        bool preserve, Action<double>? progress, CancellationToken token)
    {
        // Scale luma before it crosses the process boundary. Retain every frame so a
        // brief full-frame reveal can still veto a fixed crop for the entire range.
        var (w, h) = AutoCropDetector.AnalysisSize(video.Width, video.Height);
        int left = w, top = h, right = 0, bottom = 0, frames = 0;
        var data = new byte[w * h];
        var frame = new AutoCropFrame(data, w, h, w, fullRange: false);
        bool stable = await DecodeAsync(path, video, range, $"scale={w}:{h}:flags=area:out_range=tv,format=yuv420p,extractplanes=y",
            "gray", data, () =>
            {
                var observation = AutoCropDetector.Analyze(frame, preserveOverlays: preserve);
                if (observation.Kind != AutoCropKind.Bars) return false;
                var rect = observation.Active;
                left = Math.Min(left, rect.X);
                top = Math.Min(top, rect.Y);
                right = Math.Max(right, rect.Right);
                bottom = Math.Max(bottom, rect.Bottom);
                if (++frames % 30 == 0 && video.Fps > 0)
                    progress?.Invoke(Math.Min(.99, frames / (range.Length * video.Fps)));
                return left != 0 || top != 0 || right != w || bottom != h;
            }, token, background: progress == null).ConfigureAwait(false);
        if (!stable || frames < AutoCropTracker.Needed) return null;
        var rect = AutoCropDetector.ToSource(new(left, top, right - left, bottom - top), w, h, video.Width, video.Height);
        return new(rect.X, rect.Y, rect.W, rect.H);
    }

    private static async Task<CropPreview> PreviewAsync(string path, VideoStreamInfo video, EditorPart part,
        (int W, int H) canvas, CancellationToken token)
    {
        double scale = Math.Min(480d / canvas.W, 270d / canvas.H);
        int w = Math.Max(1, (int)Math.Round(canvas.W * scale)), h = Math.Max(1, (int)Math.Round(canvas.H * scale));
        var bytes = new byte[w * h * 3];
        string filters = MultiRangeExportGraph.PartFilters(video, part.Crop, canvas);
        await DecodeAsync(path, video, part.Range, $"null{filters},scale={w}:{h}", "bgr24", bytes, null, token)
            .ConfigureAwait(false);
        return new(w, h, bytes);
    }

    private static async Task<bool> DecodeAsync(string path, VideoStreamInfo video, MediaRange range, string filters,
        string format, byte[] buffer, Func<bool>? acceptFrame, CancellationToken token, bool background = false, Action<string>? inspect = null)
    {
        token.ThrowIfCancellationRequested();
        string exe = Deps.FFmpeg ?? throw new ExportException("Video decoding is unavailable.");
        string threads = background ? "1" : "2";
        List<string> args = ["-hide_banner", "-nostdin", "-v", "error", "-xerror", "-filter_threads", threads,
            "-ss", Fmt.Num(range.Start, "0.######"), "-t", Fmt.Num(range.Length, "0.######"), "-threads", threads,
            "-protocol_whitelist", "file", "-format_whitelist", "mov,mp4,m4a,3gp,3g2,mj2,matroska,webm,avi,mpegts",
            "-i", path, "-map", $"0:{video.Index}", "-vf", filters, "-fps_mode", "passthrough"];
        if (background) args.InsertRange(args.IndexOf("-i"), ["-readrate", "2"]);
        if (inspect != null) { args[args.IndexOf("error")] = "info"; args.Insert(0,"-nostats"); }
        if (acceptFrame == null && inspect == null) args.AddRange(["-frames:v", "1"]);
        args.AddRange(["-pix_fmt", format, "-f", "rawvideo", "pipe:1"]);
        using var process = Process.Start(Proc.StartInfo(exe, args)) ?? throw new ExportException("Cannot start video analysis.");
        using var owned = LiveOwnedProcesses.Track(process);
        using var cancel = token.Register(() => Proc.KillQuietly(process));
        using var drain = CancellationTokenSource.CreateLinkedTokenSource(token);
        var stamps = System.Threading.Channels.Channel.CreateBounded<string>(64);
        async Task ReadBounds()
        {
            try
            {
                while (await process.StandardError.ReadLineAsync(drain.Token).ConfigureAwait(false) is {} line)
                    if (line.StartsWith("[Parsed_bbox_",StringComparison.Ordinal) && line.Contains("] n:"))
                        await stamps.Writer.WriteAsync(line,drain.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (drain.IsCancellationRequested) { }
            finally { stamps.Writer.TryComplete(); }
        }
        var errors = inspect == null ? process.StandardError.BaseStream.CopyToAsync(Stream.Null) : ReadBounds();
        bool any = false;
        try
        {
            var stream = process.StandardOutput.BaseStream;
            while (true)
            {
                int length = await stream.ReadAtLeastAsync(buffer, buffer.Length, false, token).ConfigureAwait(false);
                token.ThrowIfCancellationRequested();
                if (length == 0) break;
                if (length != buffer.Length) throw new ExportException("Incomplete video frame during automatic crop.");
                if (inspect != null)
                {
                    if (!stamps.Reader.TryRead(out var line))
                    {
                        drain.CancelAfter(TimeSpan.FromSeconds(5));
                        line = await stamps.Reader.ReadAsync(drain.Token).ConfigureAwait(false);
                        drain.CancelAfter(Timeout.InfiniteTimeSpan);
                    }
                    inspect(line);
                }
                any = true;
                if (acceptFrame != null && !acceptFrame()) return false;
            }
            await process.WaitForExitAsync(token).ConfigureAwait(false);
            if (!any || process.ExitCode != 0) throw new ExportException("Could not decode the selected video range.");
            return true;
        }
        finally
        {
            if (!process.HasExited) Proc.KillQuietly(process);
            drain.Cancel();
            await errors.ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
        }
    }
}
