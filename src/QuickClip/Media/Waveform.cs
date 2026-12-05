using System.Diagnostics;
using System.Globalization;
using System.Text;
using QuickClip.Recording;

namespace QuickClip.Media;

/// <summary>Peak envelope of one audio stream, filled in progressively by Waveform.ExtractAsync.</summary>
public sealed class WaveformData
{
    public const int PeaksPerSecond = 400;
    private const int SampleRate = 16000;
    public const int SamplesPerPeak = SampleRate / PeaksPerSecond;
    public static int DecodeSampleRate => SampleRate;

    private volatile float[] _peaks;
    private volatile int _count;

    public WaveformData(double durationSeconds)
    {
        _peaks = new float[(int)Math.Ceiling((durationSeconds + 1) * PeaksPerSecond)];
    }

    public bool IsComplete { get; set; }

    public (float[] Peaks, int Count) Snapshot()
    {
        int n = _count;
        var p = _peaks;
        return (p, Math.Min(n, p.Length));
    }

    internal void Append(float peak)
    {
        var p = _peaks;
        if (_count >= p.Length)
        {
            var grown = new float[p.Length * 2 + PeaksPerSecond];
            Array.Copy(p, grown, p.Length);
            _peaks = p = grown;
        }
        p[_count] = peak;
        _count++;
    }
}

internal static class Waveform
{
    /// <summary>
    /// Decodes an audio stem to 16 kHz mono PCM while collecting peaks. For a
    /// shared logical clip, concat only audio slices using the same virtual
    /// timeline boundaries—never decode/re-encode the original video.
    /// </summary>
    public static async Task ExtractAsync(string file, int streamIndex, WaveformData data, Action progress, CancellationToken ct, MediaSource[]? verifiedSources = null)
    {
        if (Deps.FFmpeg == null) return;
        var pinned = verifiedSources == null ? ((string[] Paths, IDisposable Reads)?)null : MediaSource.HoldVerifiedPaths(verifiedSources, ct);
        using var verifiedReads = pinned?.Reads;
        if (verifiedSources != null && (verifiedSources.Length == 0 || !string.Equals(verifiedSources[0].Path, file, StringComparison.OrdinalIgnoreCase)))
            throw new ExportException("Waveform source changed.");
        string? filterPath = null;
        string[] args;
        if (AppProfile.IsPersonal && SharedReplayManifest.IsManifest(file))
        {
            var manifest = SharedReplayManifest.Read(file);
            var resolved = manifest.ResolveSources(file, AppSettings.Current);
            if (verifiedSources != null && resolved.Any(s => !verifiedSources.Contains(s)))
                throw new ExportException("Waveform sources changed.");
            string[] sources = resolved.Select(s => pinned is { } held ? held.Paths[Array.IndexOf(verifiedSources!, s)] : s.Path).ToArray();
            var argsList = new List<string>
            {
                "-hide_banner", "-nostdin", "-v", "error", "-filter_complex_threads", "2",
            };
            var filters = new List<string>(sources.Length + 1);
            var labels = new StringBuilder();
            string? expectedTitle = null;
            int ordinal = -1;
            for (int i = 0; i < sources.Length; ++i)
            {
                ct.ThrowIfCancellationRequested();
                var info = await MediaInfo.ProbeAsync(sources[i], ct, localOnly: true);
                if (i == 0)
                {
                    ordinal = info.Audio.FindIndex(track => track.Index == streamIndex);
                    if (ordinal < 0) throw new ExportException("This shared audio stem no longer exists.");
                    expectedTitle = info.Audio[ordinal].Title;
                }
                if (ordinal >= info.Audio.Count ||
                    !string.Equals(expectedTitle, info.Audio[ordinal].Title,
                        StringComparison.OrdinalIgnoreCase))
                    throw new ExportException("A shared audio stem changed across recording segments.");
                argsList.AddRange(["-protocol_whitelist", "file", "-format_whitelist", "mov,mp4,m4a,3gp,3g2,mj2,matroska,webm,avi,mpegts,flv,mpeg,asf", "-i", sources[i]]);
                var part = manifest.Slices[i];
                double from = (part.FirstUs - part.SourceFirstUs) / 1_000_000d;
                double duration = (part.LastUs - part.FirstUs) / 1_000_000d;
                string label = $"[sound{i}]";
                filters.Add($"[{i}:{info.Audio[ordinal].Index}]atrim=start={Fmt.Num(from)}:duration={Fmt.Num(duration)}," +
                    "asetpts=PTS-STARTPTS,aresample=16000,aformat=channel_layouts=mono," +
                    $"apad,atrim=duration={Fmt.Num(duration)}{label}");
                labels.Append(label);
            }
            if (sources.Length == 1)
                filters.Add("[sound0]anull[wave]");
            else
                filters.Add($"{labels}concat=n={sources.Length}:v=0:a=1[wave]");
            Directory.CreateDirectory(AppProfile.TempDirectory);
            filterPath = Path.Combine(AppProfile.TempDirectory, "waveform-" + Guid.NewGuid().ToString("N") + ".txt");
            try
            {
                await File.WriteAllTextAsync(filterPath, string.Join(";\n", filters), ct);
            }
            catch
            {
                try { File.Delete(filterPath); } catch { }
                throw;
            }
            argsList.AddRange(["-/filter_complex", filterPath, "-map", "[wave]",
                "-ac", "1", "-ar", WaveformData.DecodeSampleRate.ToString(CultureInfo.InvariantCulture),
                "-c:a", "pcm_s16le", "-f", "s16le", "pipe:1"]);
            args = argsList.ToArray();
        }
        else
        {
            args =
            [
                "-hide_banner", "-nostdin", "-v", "error",
                .. verifiedSources != null ? new[] { "-protocol_whitelist", "file", "-format_whitelist", "mov,mp4,m4a,3gp,3g2,mj2,matroska,webm,avi,mpegts,flv,mpeg,asf", "-threads", "2" } : Array.Empty<string>(),
                "-i", pinned?.Paths[0] ?? file,
                "-map", $"0:{streamIndex}", "-ac", "1",
                "-ar", WaveformData.DecodeSampleRate.ToString(CultureInfo.InvariantCulture),
                "-c:a", "pcm_s16le", "-f", "s16le", "pipe:1",
            ];
        }

        try
        {
            using var p = Process.Start(Proc.StartInfo(Deps.FFmpeg, args));
            if (p == null) return;
            using var owned=LiveOwnedProcesses.Track(p);
            try { p.PriorityClass = ProcessPriorityClass.BelowNormal; } catch { }
            await ReadPeaksAsync(p, data, progress, ct);
        }
        finally
        {
            if (filterPath != null)
                try { File.Delete(filterPath); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }

    // The caller owns the Process wrapper and verified media leases. Do not
    // return the decode slot or release those leases until this child has
    // actually exited and its error pipe has drained, even on cancellation
    // or a failing progress callback.
    internal static async Task ReadPeaksAsync(Process p, WaveformData data, Action progress, CancellationToken ct)
    {
        using var reg = ct.Register(() => Proc.KillQuietly(p));
        var drainErrors = p.StandardError.BaseStream.CopyToAsync(Stream.Null);
        int carry = -1, inPeak = 0, peak = 0;
        try
        {
            var stream = p.StandardOutput.BaseStream;
            var buffer = new byte[64 * 1024];
            long lastReport = Environment.TickCount64;

            while (!ct.IsCancellationRequested)
            {
                int read;
                try { read = await stream.ReadAsync(buffer, ct); }
                catch (OperationCanceledException) when (ct.IsCancellationRequested) { break; }
                catch (IOException) when (ct.IsCancellationRequested) { break; }
                if (read <= 0) break;

                int i = 0;
                if (carry >= 0)
                {
                    Accumulate((short)(carry | (buffer[0] << 8)));
                    carry = -1;
                    i = 1;
                }
                for (; i + 1 < read; i += 2)
                    Accumulate((short)(buffer[i] | (buffer[i + 1] << 8)));
                if (i < read) carry = buffer[i];

                if (!ct.IsCancellationRequested && Environment.TickCount64 - lastReport > 250)
                {
                    lastReport = Environment.TickCount64;
                    progress();
                }
            }

            if (!ct.IsCancellationRequested)
            {
                if (inPeak > 0) data.Append(peak / 32768f);
                await p.WaitForExitAsync(CancellationToken.None);
                await drainErrors;
                if (ct.IsCancellationRequested) return;
                if (p.ExitCode != 0)
                    Log.Event(DiagnosticCategory.Editor, "Waveform decoding failed", DiagnosticSeverity.Error, p.ExitCode);
                data.IsComplete = p.ExitCode == 0;
                progress();
            }
        }
        finally
        {
            // Closing the wrapper alone does not terminate or join FFmpeg.
            // Kill only this owned child, and drain with no canceled token.
            if (!p.HasExited) Proc.KillQuietly(p);
            await p.WaitForExitAsync(CancellationToken.None);
            await drainErrors;
        }

        void Accumulate(short sample)
        {
            int a = sample == short.MinValue ? 32767 : Math.Abs((int)sample);
            if (a > peak) peak = a;
            if (++inPeak == WaveformData.SamplesPerPeak)
            {
                data.Append(peak / 32768f);
                peak = 0;
                inPeak = 0;
            }
        }
    }
}
