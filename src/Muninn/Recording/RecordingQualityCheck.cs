using System.Globalization;
using System.Text.RegularExpressions;
using Muninn.Media;

namespace Muninn.Recording;

internal sealed record RecordingQualityCheck(RecordingQualityPreferences? Recommendation, string Message)
{
    private static readonly string[] DirectEncoders = ["h264_nvenc", "h264_amf", "h264_qsv"];
    private const string WindowsEncoder = "h264_mf";
    private static readonly SemaphoreSlim Gate = new(1);
    private static ((int Adapter, string Display, CaptureEngine.NvencSpeed Preset) Key, RecordingQualityCheck Result)? verified;

    internal static async Task<RecordingQualityCheck> ReadAsync(bool refresh = false)
    {
        await Gate.WaitAsync().ConfigureAwait(false);
        try
        {
            if (Deps.FFmpeg is not { } ffmpeg || !CaptureEngine.IsAvailable)
                return new(null, "The recording engine is unavailable. Repair your Muninn installation.");
            var display = Monitors.List().FirstOrDefault(m => m.CaptureIdentity != null);
            if (display?.CaptureIdentity is not { } identity)
                return new(null, "Connect a display and check again.");
            int adapter = CaptureEngine.qc_obs_display_adapter(display.DeviceName);
            var preset = AppSettings.Current.NvencPreset;
            var key = (adapter, identity, preset);
            if (!refresh && verified is { } cached && cached.Key == key) return cached.Result;
            using var budget = new CancellationTokenSource(TimeSpan.FromSeconds(6));
            var result = await CheckAsync(adapter, (index, id, height, fps) =>
                ProbeAsync(ffmpeg, index, preset, id, height, fps, budget.Token)).ConfigureAwait(false);
            verified = result.Recommendation != null ? (key, result) : null;
            return result;
        }
        finally { Gate.Release(); }
    }

    internal static async Task<RecordingQualityCheck> CheckAsync(int adapter, Func<int, string, int, int, Task<bool>> probe)
    {
        if (adapter < 0) return new(null, "Could not verify the display's graphics adapter. Check your graphics driver.");
        foreach (var (height, fps) in new[] { (1080, 60), (720, 30) })
        {
            var results = await Task.WhenAll(DirectEncoders.Select(id => probe(adapter, id, height, fps))).ConfigureAwait(false);
            int first = Array.IndexOf(results, true);
            // A Media Foundation transform can use the same hardware engine as a direct encoder.
            // Measure it separately so the probes do not compete for that engine.
            string encoder;
            if (first >= 0) encoder = DirectEncoders[first];
            else if (await probe(adapter, WindowsEncoder, height, fps).ConfigureAwait(false)) encoder = WindowsEncoder;
            else continue;
            return new(new(height, fps, fps == 60 ? RecordingQuality.High : RecordingQuality.Medium, encoder),
                fps == 60 ? "Your hardware encoder passed a short 1080p60 test. Game performance may vary."
                          : "The check verified 720p30. It could not verify 1080p60.");
        }
        return new(null, "The check could not verify a hardware encoder. Update your graphics driver and check again.");
    }

    private static async Task<bool> ProbeAsync(string ffmpeg, int adapter, CaptureEngine.NvencSpeed preset,
        string id, int height, int fps, CancellationToken budget)
    {
        if (budget.IsCancellationRequested) return false;
        // Use the recorder's display adapter and D3D11 BGRA frame path.
        // Media Foundation uses hardware encoding after readback and conversion.
        bool windows = id == WindowsEncoder;
        string[] options = id switch
        {
            "h264_nvenc" => ["-preset", preset switch
            {
                CaptureEngine.NvencSpeed.FastestP2 => "p2",
                CaptureEngine.NvencSpeed.FasterP3 => "p3",
                _ => "p4"
            }, "-tune", "hq", "-rc", "vbr"],
            "h264_amf" => ["-usage", "transcoding", "-quality", "balanced", "-rc", "vbr_peak"],
            "h264_qsv" => ["-preset", "medium"],
            _ => ["-hw_encoding", "1", "-rate_control", "pc_vbr"]
        };
        int width = height * 16 / 9;
        var quality = fps == 60 ? RecordingQuality.High : RecordingQuality.Medium;
        int bitrate = RecordingPresets.VideoKbps(quality, width, height, fps, "h264");
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(budget);
        timeout.CancelAfter(TimeSpan.FromSeconds(2));
        try
        {
            var (code, progress, output) = await Proc.RunAsync(ffmpeg,
                ["-hide_banner", "-nostats", "-benchmark", "-progress", "pipe:1", "-filter_threads", "2",
                 "-init_hw_device", $"d3d11va=display:{adapter}", "-filter_hw_device", "display",
                 "-f", "lavfi", "-i", $"testsrc2=size={width}x{height}:rate={fps}",
                 "-frames:v", fps.ToString(CultureInfo.InvariantCulture), "-an",
                 "-vf", windows ? "format=bgra,hwupload,hwdownload,format=bgra,format=nv12" : "format=bgra,hwupload",
                 "-c:v", id, "-g", fps.ToString(CultureInfo.InvariantCulture), "-bf", "0",
                 "-b:v", $"{bitrate}k", "-maxrate", $"{bitrate * 3 / 2}k", "-bufsize", $"{bitrate * 2}k",
                 ..options, "-f", "null", "-"],
                timeout.Token).ConfigureAwait(false);
            var seconds = Regex.Match(output, @"\brtime=([0-9]+(?:\.[0-9]+)?)s").Groups[1].Value;
            bool encoded = code == 0 && Regex.IsMatch(progress, $@"(?m)^frame={fps}\s*$");
            bool measured = double.TryParse(seconds, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out double elapsed);
            Log.Structured(DiagnosticCategory.Capture, "quality probe", new { id, adapter, height, fps, code, encoded,
                elapsedMs = measured ? elapsed * 1000 : (double?)null });
            return encoded && measured && elapsed is > 0 and <= 1;
        }
        catch (Exception ex) when (ex is OperationCanceledException or System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            Log.Structured(DiagnosticCategory.Capture, "quality probe", new { id, adapter, height, fps,
                timedOut = ex is OperationCanceledException });
            return false;
        }
    }
}
