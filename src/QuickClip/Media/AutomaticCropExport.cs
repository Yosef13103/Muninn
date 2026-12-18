using System.Diagnostics;
using QuickClip.Mpv;

namespace QuickClip.Media;

internal sealed record CropPreview(int Width, int Height, byte[] Pixels);
internal sealed record AutomaticCropPlan(MediaSource Source, EditSelection Selection, (int W, int H) Canvas,
    IReadOnlyList<CropPreview> Previews);

// One export gesture only. Never mutate the draft, source, playback transform or recording configuration.
internal static class AutomaticCropExport
{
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
        if (media.Video is not { Width: >= 64, Height: >= 64 } v || (long)v.Width * v.Height > 33_554_432 ||
            ((v.Width | v.Height) & 1) != 0 || v.SampleAspectRatio is not (null or "1:1" or "0:1" or "N/A"))
            throw new ExportException("Automatic crop needs an even-sized, square-pixel video.");
        if (selection.Ranges.Length == 0) throw new ExportException("Select a video range first.");
        var parts = selection.NativeParts ?? EditorParts.FromLegacy(selection.Ranges, selection.Crop);
        if (parts.Validate(media.Duration, v.Width, v.Height) != null ||
            !parts.Ranges.SequenceEqual(selection.Ranges) || parts.Selected.Crop != selection.Crop)
            throw new ExportException("Reopen the clip to refresh its edit ranges.");

        var planned = parts.Parts.ToArray();
        double total = parts.Ranges.Sum(r => r.Length), done = 0;
        bool changed = false;
        for (int i = 0; i < planned.Length; i++)
        {
            var part = planned[i];
            if (part.Crop == null)
            {
                var crop = await DetectAsync(path, v, part.Range, preserveOverlays,
                    fraction => progress.Report(.9 * (done + part.Range.Length * fraction) / total), token).ConfigureAwait(false);
                if (crop != null)
                {
                    planned[i] = part with { Crop = crop };
                    changed = true;
                }
            }
            done += part.Range.Length;
            progress.Report(.9 * done / total);
        }
        if (!changed) throw new ExportException("No stable bars to remove. Manual crops and the original are unchanged.");

        var result = parts with { Parts = planned };
        var canvas = result.Canvas(v.Width, v.Height);
        var previews = new List<CropPreview>();
        foreach (var part in planned)
        {
            previews.Add(await PreviewAsync(path, v, part, canvas, token).ConfigureAwait(false));
            progress.Report(.9 + .1 * previews.Count / planned.Length);
        }
        return new(source, result.Project(selection), canvas, previews);
    }

    // Inspect every decoded frame, including short reveals between sampling intervals. Only trim
    // the intersection of verified mattes. A changing aspect or ambiguous scene can veto a crop.
    private static async Task<EditCrop?> DetectAsync(string path, VideoStreamInfo video, MediaRange range,
        bool preserve, Action<double> progress, CancellationToken token)
    {
        int w = video.Width, h = video.Height;
        int left = w, top = h, right = 0, bottom = 0, frames = 0;
        var data = new byte[w * h];
        var frame = new AutoCropFrame(data, w, h, w, fullRange: false);
        bool stable = await DecodeAsync(path, video, range, $"scale={w}:{h}:out_range=tv,format=yuv420p,extractplanes=y",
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
                    progress(Math.Min(.99, frames / (range.Length * video.Fps)));
                return left != 0 || top != 0 || right != w || bottom != h;
            }, token).ConfigureAwait(false);
        return stable && frames >= AutoCropTracker.Needed
            ? new(left, top, right - left, bottom - top) : null;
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
        string format, byte[] buffer, Func<bool>? acceptFrame, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        string exe = Deps.FFmpeg ?? throw new ExportException("Video decoding is unavailable.");
        List<string> args = ["-hide_banner", "-nostdin", "-v", "error", "-xerror", "-filter_threads", "2",
            "-ss", Fmt.Num(range.Start, "0.######"), "-t", Fmt.Num(range.Length, "0.######"), "-threads", "2",
            "-protocol_whitelist", "file", "-format_whitelist", "mov,mp4,m4a,3gp,3g2,mj2,matroska,webm,avi,mpegts",
            "-i", path, "-map", $"0:{video.Index}", "-vf", filters, "-fps_mode", "passthrough"];
        if (acceptFrame == null) args.AddRange(["-frames:v", "1"]);
        args.AddRange(["-pix_fmt", format, "-f", "rawvideo", "pipe:1"]);
        using var process = Process.Start(Proc.StartInfo(exe, args)) ?? throw new ExportException("Cannot start video analysis.");
        using var owned = LiveOwnedProcesses.Track(process);
        using var cancel = token.Register(() => Proc.KillQuietly(process));
        var errors = process.StandardError.BaseStream.CopyToAsync(Stream.Null);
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
            await errors.ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
        }
    }
}
