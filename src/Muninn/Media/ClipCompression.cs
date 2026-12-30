using System.Globalization;
using System.Text.RegularExpressions;

namespace Muninn.Media;

/// <summary>
/// Re-encodes the picture of one finished MP4 clip with its own codec family and copies everything else. The result
/// is only offered for replacement after its frames, frame times, sound, tags and picture quality match the source.
/// </summary>
internal static partial class ClipCompression
{
    internal const string Formats = "mov,mp4,m4a,3gp,3g2,mj2";
    internal const double MinimumSaving = 0.2;
    internal const double MinimumAverageSsim = 0.985;
    internal const double MinimumFrameSsim = 0.95;
    internal static readonly TimeSpan MaximumDuration = TimeSpan.FromMinutes(20);

    /// <summary>A healthy clip that should simply stay as it is. Never reported as a failed job.</summary>
    internal sealed class NotWorthwhileException(string reason) : Exception(reason);

    internal static string EncoderFor(MediaInfo source) => source.Video?.Codec == "hevc" ? "libx265" : "libx264";

    /// <summary>Why this clip cannot be compressed without risking something it carries, or null.</summary>
    internal static string? Refusal(MediaInfo source)
    {
        if (source.Video is not { Width: > 0, Height: > 0, Fps: > 0 } v || v.Codec is not ("h264" or "hevc")) return "codec";
        // The encode is 8-bit 4:2:0. Anything else would lose precision or its HDR meaning.
        if (v.PixelFormat != "yuv420p" || v.HasHdrTransfer || v.ColorPrimaries == "bt2020") return "color";
        if (v.RotationDegrees != 0 || v.SampleAspectRatio is not (null or "1:1" or "0:1")) return "geometry";
        if (source.StreamCount != 1 + source.Audio.Count || source.Audio.Count > 16 || source.Audio.Any(a => a.Codec != "aac")) return "streams";
        if (!double.IsFinite(source.Duration) || source.Duration <= 0 || source.Duration > MaximumDuration.TotalSeconds) return "duration";
        double bitsPerPixel = v.BitRate / (v.Width * (double)v.Height * v.Fps);
        return bitsPerPixel < (v.Codec == "hevc" ? 0.04 : 0.06) ? "already-efficient" : null;
    }

    internal static string[] Args(MediaInfo source, string encoder, string destination)
    {
        var args = new List<string>
        {
            // MediaStaging already reserved this output; overwrite only that staged file.
            "-hide_banner", "-nostdin", "-y", "-v", "error", "-nostats", "-progress", "pipe:1",
            "-protocol_whitelist", "file", "-format_whitelist", Formats, "-threads", "2", "-i", source.Path,
            "-map", "0:v:0", "-map", "0:a?", "-map_metadata", "0", "-map_chapters", "0", "-c:a", "copy",
        };
        ExportBuilder.AddEncoder(args, VideoEncoders.Find(encoder)!, "best", appleTag: true,
            softwarePreset: encoder == "libx265" ? "superfast" : "veryfast");
        args.AddRange(["-threads:v", "4", "-pix_fmt", "yuv420p",
            // Keep each source frame at its own time, including variable frame rates.
            "-fps_mode", "passthrough", "-enc_time_base", "demux",
            "-movflags", "+faststart+use_metadata_tags+write_colr", "-use_editlist", "1", "-movie_timescale", "1000000",
            // The muxer writes its own brands; copying the source's would duplicate them as custom tags.
            "-metadata", "major_brand=", "-metadata", "minor_version=", "-metadata", "compatible_brands="]);
        for (int i = 0; i < source.Audio.Count; i++)
        {
            if (source.Audio[i].Title is { Length: > 0 } title)
                args.AddRange(["-metadata:s:a:" + i, "title=" + title, "-metadata:s:a:" + i, "handler_name=" + title]);
            args.AddRange(["-disposition:a:" + i, source.Audio[i].IsDefault ? "+default" : "-default"]);
        }
        // An encode that outgrows its source is abandoned instead of filling the drive.
        args.AddRange(["-fs", source.Size.ToString(CultureInfo.InvariantCulture), destination]);
        return args.ToArray();
    }

    internal static Task EncodeAsync(MediaInfo source, string destination, MediaJobContext job, CancellationToken ct) =>
        ExportRunner.RunAsync(Args(source, EncoderFor(source), destination), destination, source.Duration,
            new ProgressCallback<double>(p => job.Progress(1, p)), ct, deletePartial: false);

    internal static async Task VerifyAsync(MediaInfo before, string path, CancellationToken ct)
    {
        // Cheapest first. A truncated encode always fails this check, because -fs stops at the source size.
        if (new FileInfo(path).Length > before.Size * (1 - MinimumSaving)) throw new NotWorthwhileException("small-saving");

        var after = await MediaInfo.ProbeAsync(path, ct, localOnly: true, formatWhitelist: Formats, verifyCodecData: true).ConfigureAwait(false);
        var v = before.Video!;
        if (after.Video is not { } w || w.Codec != v.Codec || w.Width != v.Width || w.Height != v.Height ||
            w.PixelFormat != v.PixelFormat || w.RotationDegrees != 0 || Lost(v.ColorSpace, w.ColorSpace) ||
            Lost(v.ColorTransfer, w.ColorTransfer) || Lost(v.ColorPrimaries, w.ColorPrimaries) || Lost(v.ColorRange, w.ColorRange))
            throw new ExportException("Compression check failed: the picture format changed.");
        if (after.StreamCount != before.StreamCount || after.EmbeddedCreationTime != before.EmbeddedCreationTime ||
            Math.Abs(after.Duration - before.Duration) > Math.Max(0.05, 2 / v.Fps) ||
            !before.Audio.Select(Track).SequenceEqual(after.Audio.Select(Track)))
            throw new ExportException("Compression check failed: tracks, length or capture time changed.");

        var times = await FrameTimesAsync(before.Path, ct).ConfigureAwait(false);
        var kept = await FrameTimesAsync(path, ct).ConfigureAwait(false);
        if (times.Length == 0 || times.Length != kept.Length || times.Where((t, i) => Math.Abs(t - kept[i]) > 0.001).Any())
            throw new ExportException("Compression check failed: frames were dropped or moved.");

        if (before.Audio.Count != 0)
        {
            int[] ordinals = before.Audio.Select(a => a.Ordinal).ToArray();
            var sound = await MediaRemuxVerification.DecodedAudioHashes(before.Path, Formats, ordinals, ct).ConfigureAwait(false);
            var encodedSound = await MediaRemuxVerification.DecodedAudioHashes(path, Formats, ordinals, ct).ConfigureAwait(false);
            if (!sound.SequenceEqual(encodedSound))
                throw new ExportException("Compression check failed: decoded sound changed.");
        }

        var frames = await CompareFramesAsync(before.Path, path, ct).ConfigureAwait(false);
        if (frames.Length != times.Length) throw new ExportException("Compression check failed: some frames could not be compared.");
        if (frames.Average() < MinimumAverageSsim || frames.Min() < MinimumFrameSsim) throw new NotWorthwhileException("visible-loss");
    }

    private static bool Lost(string? before, string? after) => before is not (null or "" or "unknown") && before != after;

    private static (string, int, string?, int, string?, string?, string?, string, bool) Track(AudioStreamInfo a) =>
        (a.Codec, a.Channels, a.ChannelLayout, a.SampleRate, a.Profile, a.CodecPrivateHash, a.Title,
            string.IsNullOrEmpty(a.Language) ? "und" : a.Language, a.IsDefault);

    private static async Task<double[]> FrameTimesAsync(string path, CancellationToken ct)
    {
        if (Deps.FFprobe == null) throw new ExportException("ffprobe.exe was not found.");
        var (code, stdout, stderr) = await Proc.RunAsync(Deps.FFprobe, ["-v", "error", "-protocol_whitelist", "file",
            "-format_whitelist", Formats, "-select_streams", "v:0", "-show_entries", "packet=pts_time", "-of", "csv=p=0", path], ct).ConfigureAwait(false);
        if (code != 0 || !string.IsNullOrWhiteSpace(stderr)) throw new ExportException("Compression check could not read frame times.");
        try
        {
            // Packets arrive in decode order; some side data adds a trailing separator.
            return stdout.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Select(line => double.Parse(line.TrimEnd(','), CultureInfo.InvariantCulture)).Order().ToArray();
        }
        catch (FormatException) { throw new ExportException("Compression check found a frame without a time."); }
    }

    // Decodes both files completely and scores every pair of frames at the same time.
    private static async Task<double[]> CompareFramesAsync(string before, string after, CancellationToken ct)
    {
        if (Deps.FFmpeg == null) throw new ExportException("ffmpeg.exe was not found.");
        string[] Input(string path) => ["-protocol_whitelist", "file", "-format_whitelist", Formats, "-threads", "2", "-i", path];
        var (code, stdout, stderr) = await Proc.RunAsync(Deps.FFmpeg, ["-hide_banner", "-nostdin", "-v", "error", "-xerror",
            "-filter_complex_threads", "2", .. Input(after), .. Input(before), "-filter_complex",
            "[0:v:0]settb=AVTB[a];[1:v:0]settb=AVTB[b];[a][b]ssim=stats_file=-:shortest=1:repeatlast=0", "-an", "-f", "null", "-"], ct).ConfigureAwait(false);
        if (code != 0 || !string.IsNullOrWhiteSpace(stderr)) throw new ExportException("Compression check could not decode every frame.");
        return ParseSsim(stdout);
    }

    internal static double[] ParseSsim(string stats) => FrameScore().Matches(stats)
        .Select(m => double.Parse(m.Groups[1].ValueSpan, CultureInfo.InvariantCulture)).ToArray();

    [GeneratedRegex(@"\bAll:([01]\.\d+)", RegexOptions.CultureInvariant)]
    private static partial Regex FrameScore();
}
