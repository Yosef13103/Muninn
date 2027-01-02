using System.Buffers.Binary;
using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace Muninn.Media;

internal static class MediaRemuxVerification
{
    private const string Mp4 = "mov,mp4,m4a,3gp,3g2,mj2";
    private const int PacketLimit = 2_000_000;
    // The source's typical 1 ms Matroska time base and MP4's video/sample
    // time bases can round in opposite directions. Compare the common
    // timeline, including relative audio offsets and preroll boundaries.
    private const double TimingTolerance = .003;

    internal static Task<SourceSnapshot> ReadSourceAsync(MediaInfo original, CancellationToken ct) =>
        SourceSnapshot.CreateAsync(original, ct);

    internal static async Task VerifyAsync(MediaInfo original, string path, CancellationToken ct, bool exactProofClock = false)
    {
        using var source = await ReadSourceAsync(original, ct).ConfigureAwait(false);
        await source.VerifyAsync(path, ct, exactProofClock).ConfigureAwait(false);
    }

    // Read the source once under the MediaJobs source pin. The same packet
    // evidence determines the restricted AAC edit and validates the result.
    internal sealed class SourceSnapshot : IDisposable
    {
        private readonly MediaInfo original;
        private readonly PacketStreams source;
        internal MediaRemuxAacEdits.Track[] PrimingEdits { get; }
        internal Dictionary<int, int> UntrimmedTails { get; } = [];
        internal int ReservedMoovBytes { get; }
        internal int MovieOffsetMs { get; }

        private SourceSnapshot(MediaInfo original, PacketStreams source)
        {
            this.original = original;
            this.source = source;
            var edits = new List<MediaRemuxAacEdits.Track>();
            for (int i = 0; i < original.Audio.Count; i++)
            {
                var track = source.Tracks[i + 1];
                if (track.InteriorTrim)
                    throw new ExportException("Remux cannot preserve interior AAC skip or discard padding.");
                var audio = original.Audio[i];
                if (audio is { Profile: "LC", SampleRate: 48000, TimeBase: "1/1000" } &&
                    track.Count >= 2 && track.FirstSkip == 0 && track.LastPadding == 0 &&
                    track.Times[0].Pts == 0 && track.Times[^1].Duration == .021)
                    UntrimmedTails.Add(i, track.Count);
                // Try the native MP4 edit list for negative preroll. Its exact
                // sample count still has to survive the container time base change.
                if (track.FirstSkip == 0) continue;
                if (track.Count > 0 && track.Times[0].Pts < 0)
                {
                    // A 1024-sample preroll rounds to -21 ms. Copying that
                    // timestamp literally skips only 1008 samples in MP4.
                    if (audio is { Profile: "LC", SampleRate: 48000, TimeBase: "1/1000" } &&
                        original.StartTime == 0 && IsExactPreroll(track))
                        edits.Add(new(i, track.Count, track.Times[0].Pts, -MediaRemuxAacEdits.FrameSamples));
                    continue;
                }
                if (audio.Profile != "LC" || audio.SampleRate != MediaRemuxAacEdits.SampleRate ||
                    track.FirstSkip != MediaRemuxAacEdits.FrameSamples || track.LastPadding != 0 ||
                    track.Count < 2 || !ContiguousAac(track))
                    throw new ExportException("Remux cannot safely represent this AAC priming or timeline in MP4. Keep the MKV or use Editor Export.");
                long firstSample = (long)Math.Round(track.Times[0].Pts * MediaRemuxAacEdits.SampleRate);
                bool recordingClock = audio.TimeBase == "1/1000" && original.StartTime == 0;
                if (recordingClock)
                    firstSample = ResolveMatroskaAacPhase(track, firstSample);
                bool leadGap = recordingClock && firstSample is > 0 and < MediaRemuxAacEdits.FrameSamples;
                edits.Add(new(i, track.Count, track.Times[0].Pts, firstSample, leadGap));
            }
            if (edits.Count == 0 && original.StartTime == 0 &&
                original.Audio.All(a => a is { Profile: "LC", SampleRate: 48000, TimeBase: "1/1000" }))
                MovieOffsetMs = PlanDelayedAudio(source.Tracks[1..], edits);
            PrimingEdits = edits.ToArray();
            ReservedMoovBytes = edits.Count == 0 ? 0 :
                MediaRemuxAacEdits.ReserveBytes(source.Tracks.Sum(t => t.Count));
        }

        // For a positive gap shorter than one AAC frame the MOV reader can subtract
        // the gap from the last packet. Move the entire movie origin just far enough
        // to avoid that cut. Never slide audio relative to the picture.
        private static int PlanDelayedAudio(Track[] audio, List<MediaRemuxAacEdits.Track> edits)
        {
            const int samplesPerMs = MediaRemuxAacEdits.SampleRate / 1000;
            const int lastPartialMs = MediaRemuxAacEdits.FrameSamples / samplesPerMs;
            if (!audio.Any(t => t.Count > 0 && t.Times[0].ProofPts is > 0 and <= lastPartialMs) ||
                audio.Any(t => t.Count < 2 || t.FirstSkip != 0 || t.LastPadding != 0 ||
                    t.Times[0].ProofPts is null or < 0 || !ContiguousAac(t))) return 0;

            var starts = audio.Select(t => ResolveMatroskaAacPhase(t,
                checked(t.Times[0].ProofPts!.Value * samplesPerMs))).ToArray();
            int offset = checked((int)((MediaRemuxAacEdits.FrameSamples - starts.Min() + samplesPerMs - 1) / samplesPerMs));
            if (offset <= 0) return 0;
            for (int i = 0; i < audio.Length; i++)
                edits.Add(new(i, audio[i].Count, audio[i].Times[0].Pts + offset / 1000d,
                    starts[i] + offset * samplesPerMs, Untrimmed: true));
            return offset;
        }

        private static bool IsExactPreroll(Track track)
        {
            if (track.Count < 2 || track.FirstSkip != MediaRemuxAacEdits.FrameSamples || track.LastPadding != 0)
                return false;
            for (int i = 0; i < track.Count; i++)
            {
                var packet = track.Times[i];
                long tick = (long)Math.Round((i - 1L) * MediaRemuxAacEdits.FrameSamples * 1000d /
                    MediaRemuxAacEdits.SampleRate, MidpointRounding.AwayFromZero);
                if (packet.ProofPts != tick || packet.ProofDts != tick ||
                    !double.IsFinite(packet.Duration) || packet.Duration > .022 ||
                    packet.Duration < (i == track.Count - 1 ? .019 : .020))
                    return false;
            }
            return true;
        }

        private static bool ContiguousAac(Track track)
        {
            double first = track.Times[0].Pts;
            double frame = MediaRemuxAacEdits.FrameSamples / (double)MediaRemuxAacEdits.SampleRate;
            if (first < 0) return false;
            for (int i = 0; i < track.Times.Count; i++)
            {
                var packet = track.Times[i];
                if (!double.IsFinite(packet.Dts) || Math.Abs(packet.Dts - packet.Pts) > .000001 ||
                    Math.Abs(packet.Pts - (first + i * frame)) > .001 ||
                    !double.IsFinite(packet.Duration) || Math.Abs(packet.Duration - frame) > .001)
                    return false;
            }
            return true;
        }

        private static long ResolveMatroskaAacPhase(Track track, long firstSample)
        {
            // An MKV millisecond identifies 48 possible sample positions. Intersect
            // those intervals across the packets so the repaired exact AAC clock
            // rounds back to every original Matroska timestamp, including ties.
            const int samplesPerTick = MediaRemuxAacEdits.SampleRate / 1000;
            long lower = 0, upper = long.MaxValue;
            for (int i = 0; i < track.Times.Count; i++)
            {
                if (track.Times[i].ProofPts is not long timestamp)
                    throw new ExportException("Remux could not verify the AAC packet clock in MP4. Keep the MKV or use Editor Export.");
                long center = checked(timestamp * samplesPerTick -
                    (long)i * MediaRemuxAacEdits.FrameSamples);
                lower = Math.Max(lower, center - samplesPerTick / 2);
                upper = Math.Min(upper, center + samplesPerTick / 2 - 1);
            }
            if (lower > upper)
                throw new ExportException("Remux cannot preserve the AAC packet clock in MP4. Keep the MKV or use Editor Export.");
            return Math.Clamp(firstSample, lower, upper);
        }

        internal static async Task<SourceSnapshot> CreateAsync(MediaInfo original, CancellationToken ct)
        {
            var source = new PacketStreams(original);
            try
            {
                await ReadPacketsAsync(original.Path, "matroska,webm", source, ct).ConfigureAwait(false);
                return new(original, source);
            }
            catch { source.Dispose(); throw; }
        }

        internal Task VerifyAsync(string path, CancellationToken ct, bool exactProofClock = false) =>
            VerifyOutputAsync(original, path, source, PrimingEdits, UntrimmedTails, MovieOffsetMs, ct, exactProofClock);

        public void Dispose() => source.Dispose();
    }

    private static async Task VerifyOutputAsync(MediaInfo original, string path, PacketStreams source,
        IReadOnlyList<MediaRemuxAacEdits.Track> primingEdits, IReadOnlyDictionary<int, int> untrimmedTails,
        int movieOffsetMs, CancellationToken ct, bool exactProofClock)
    {
        var output = await MediaInfo.ProbeAsync(path, ct, localOnly: true, formatWhitelist: Mp4, verifyCodecData: true, background: true).ConfigureAwait(false);
        if (original.Video is not { } before || output.Video is not { } after ||
            before.Codec != after.Codec || before.Width != after.Width || before.Height != after.Height ||
            KnownChanged(before.ColorSpace, after.ColorSpace) || KnownChanged(before.ColorTransfer, after.ColorTransfer) ||
            KnownChanged(before.ColorRange, after.ColorRange) || KnownChanged(before.ColorPrimaries, after.ColorPrimaries) ||
            KnownChanged(before.PixelFormat, after.PixelFormat) || KnownChanged(before.SampleAspectRatio, after.SampleAspectRatio) ||
            (before.RotationDegrees - after.RotationDegrees) % 360 != 0 ||
            before.CodecPrivateHash != after.CodecPrivateHash ||
            output.StreamCount != original.StreamCount || original.Audio.Count != output.Audio.Count ||
            original.EmbeddedCreationTime != output.EmbeddedCreationTime ||
            !(double.IsFinite(output.Duration) && output.Duration > 0) ||
            Math.Abs(original.Duration - output.Duration) > .05 || !HasFastStart(path))
            throw new ExportException("Remux verification failed: MP4 structure, video, capture time or duration changed.");

        for (int i = 0; i < original.Audio.Count; i++)
        {
            var a = original.Audio[i];
            var b = output.Audio[i];
            // Like native replay union, allow MP4 to select the first audio
            // track when Matroska has no explicit audio default.
            bool expectedDefault = a.IsDefault || i == 0 && !original.Audio.Any(track => track.IsDefault);
            if (a.Codec != b.Codec || a.Title != b.Title || a.Channels != b.Channels || a.SampleRate != b.SampleRate ||
                KnownChanged(a.ChannelLayout, b.ChannelLayout) || a.CodecPrivateHash != b.CodecPrivateHash ||
                Language(a) != Language(b) || expectedDefault != b.IsDefault)
                throw new ExportException("Remux verification failed: audio tracks, labels or default playback changed.");
        }

        if (movieOffsetMs != 0 && output.StartTime != movieOffsetMs / 1000d)
            throw new ExportException("Remux verification failed: unexpected MP4 timeline origin.");
        if (exactProofClock && (before.TimeBase != "1/1000" ||
            original.Audio.Any(a => a.TimeBase != "1/1000" || a.Profile != "LC" ||
                a.SampleRate != MediaRemuxAacEdits.SampleRate) ||
            original.StartTime != 0 || output.StartTime != movieOffsetMs / 1000d))
            throw new ExportException("This capture proof clock is not qualified for cross-container equivalence.");
        using var target = new PacketStreams(output, source, exactProofClock || movieOffsetMs != 0, primingEdits, movieOffsetMs);
        await ReadPacketsAsync(path, Mp4, target, ct).ConfigureAwait(false);
        for (int i = 0; i < source.Tracks.Length; i++)
        {
            var a = source.Tracks[i];
            var b = target.Tracks[i];
            if (a.Times.Count == 0 || a.Times.Count != b.Count ||
                !a.Hash.GetHashAndReset().AsSpan().SequenceEqual(b.Hash.GetHashAndReset()))
                throw new ExportException($"Remux verification failed: encoded packets changed in stream {i + 1}.");
            if (i > 0 && (Changed(a.FirstSample, b.FirstSample) || Changed(a.EndSample, b.EndSample)))
                throw new ExportException(FormattableString.Invariant(
                    $"Remux verification failed: audio track {i} boundaries changed ({a.FirstSample:0.000}–{a.EndSample:0.000}s to {b.FirstSample:0.000}–{b.EndSample:0.000}s)."));
        }
        // A container time base can round a packet clock without changing its
        // payload, but skip and discard padding are exact sample counts.
        List<int> verify = [];
        for (int ordinal = 0; ordinal < original.Audio.Count; ordinal++)
        {
            var a = source.Tracks[ordinal + 1];
            var b = target.Tracks[ordinal + 1];
            if (a.FirstSkip != b.FirstSkip || a.LastPadding != b.LastPadding || b.InteriorTrim)
                throw new ExportException("Remux verification failed: AAC priming or decoded samples changed.");
            if (exactProofClock || movieOffsetMs != 0 || a.FirstSkip != 0 || a.LastPadding != 0 || untrimmedTails.ContainsKey(ordinal))
                verify.Add(ordinal);
        }
        if (verify.Count == 0) return;
        // Two independent decodes of two different files: each file is still read once.
        var hashes = await Task.WhenAll(DecodedAudioHashes(original.Path, "matroska,webm", verify, ct),
            DecodedAudioHashes(path, Mp4, verify, ct)).ConfigureAwait(false);
        if (!hashes[0].SequenceEqual(hashes[1]))
            throw new ExportException("Remux verification failed: AAC priming or decoded samples changed.");
    }

    // One sequential demux per file. streamhash keeps an independent PCM hash per mapped output.
    internal static async Task<string[]> DecodedAudioHashes(string path, string formats, IReadOnlyList<int> ordinals, CancellationToken ct)
    {
        List<string> args = ["-v", "error", "-nostdin", "-xerror", "-protocol_whitelist", "file",
            "-format_whitelist", formats, "-i", path];
        foreach (int ordinal in ordinals)
            args.AddRange(["-map", FormattableString.Invariant($"0:a:{ordinal}")]);
        args.AddRange(["-c:a", "pcm_s32le", "-f", "streamhash", "-hash", "sha256", "-"]);
        var (code, stdout, stderr) = await Proc.RunAsync(Deps.FFmpeg!, [.. args], ct, background: true).ConfigureAwait(false);
        if (code != 0 || !string.IsNullOrWhiteSpace(stderr))
            throw new ExportException(DecodeFailure);
        return ParseAudioHashes(stdout, ordinals.Count);
    }

    private const string DecodeFailure = "Remux verification could not decode the complete AAC sample stream.";

    internal static string[] ParseAudioHashes(string stdout, int count)
    {
        string[] rows = stdout.ReplaceLineEndings("\n").TrimEnd('\n').Split('\n');
        if (count < 1 || rows.Length != count) throw new ExportException(DecodeFailure);
        for (int i = 0; i < count; i++)
        {
            string prefix = FormattableString.Invariant($"{i},a,SHA256=");
            if (rows[i].Length != prefix.Length + 64 || !rows[i].StartsWith(prefix, StringComparison.Ordinal) ||
                rows[i].AsSpan(prefix.Length).ContainsAnyExcept("0123456789abcdefABCDEF"))
                throw new ExportException(DecodeFailure);
            rows[i] = rows[i][prefix.Length..];
        }
        return rows;
    }

    private static string Language(AudioStreamInfo audio) =>
        string.IsNullOrEmpty(audio.Language) ? "und" : audio.Language;

    private static bool KnownChanged(string? before, string? after) =>
        !string.IsNullOrEmpty(before) && before is not ("unknown" or "N/A" or "0:1") && before != after;

    private static bool Changed(double a, double b) => Math.Abs(a - b) > TimingTolerance;

    private static async Task ReadPacketsAsync(string path, string formats, PacketStreams streams, CancellationToken ct)
    {
        using var process = new Process
        {
            StartInfo = Proc.StartInfo(Deps.FFprobe!,
            [
                "-v", "error", "-protocol_whitelist", "file", "-format_whitelist", formats,
                "-show_packets", "-show_data_hash", "sha256",
                "-show_entries", "packet=stream_index,pts,dts,pts_time,dts_time,duration_time,flags,data_hash",
                "-of", "compact=p=0", path
            ])
        };
        ct.ThrowIfCancellationRequested();
        process.Start();
        using var owned=LiveOwnedProcesses.Track(process);
        Proc.LowerPriority(process);
        using var cancellation = ct.Register(() => Proc.KillQuietly(process));
        var errors = process.StandardError.ReadToEndAsync();
        try
        {
            int packets = 0;
            while (await process.StandardOutput.ReadLineAsync(ct).ConfigureAwait(false) is { } line)
            {
                if (++packets > PacketLimit)
                    throw new ExportException("This clip exceeds the packet limit for verified remuxing.");
                streams.Add(line);
            }
            await process.WaitForExitAsync(ct).ConfigureAwait(false);
            if (process.ExitCode != 0 || !string.IsNullOrWhiteSpace(await errors.ConfigureAwait(false)))
                throw new ExportException("Remux verification could not read the complete packet stream.");
        }
        finally
        {
            Proc.KillQuietly(process);
            await process.WaitForExitAsync().ConfigureAwait(false);
            await errors.ConfigureAwait(false);
        }
    }

    private readonly record struct Timing(double Pts, double Dts, double Duration, long? ProofPts, long? ProofDts);

    private sealed class Track(double sampleRate) : IDisposable
    {
        internal readonly List<Timing> Times = [];
        internal readonly IncrementalHash Hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        internal readonly double SampleRate = sampleRate;
        internal int Count;
        internal int FirstSkip, LastPadding;
        internal bool InteriorTrim;
        internal double FirstSample = double.PositiveInfinity;
        internal double EndSample = double.NegativeInfinity;
        public void Dispose() => Hash.Dispose();
    }

    private sealed class PacketStreams(MediaInfo info, PacketStreams? expected = null, bool exactProofClock = false,
        IReadOnlyList<MediaRemuxAacEdits.Track>? primingEdits = null, int movieOffsetMs = 0) : IDisposable
    {
        private readonly int[] indices = [info.Video!.Index, .. info.Audio.Select(a => a.Index)];
        private readonly Clock?[] clocks = [Clock.Parse(info.Video!.TimeBase), .. info.Audio.Select(a => Clock.Parse(a.TimeBase))];
        internal readonly Track[] Tracks = [new(0), .. info.Audio.Select(a => new Track(a.SampleRate))];
        private readonly Dictionary<int, MediaRemuxAacEdits.Track> leadingGaps =
            primingEdits?.Where(e => e.LeadGap).ToDictionary(e => e.Ordinal + 1) ?? [];

        internal void Add(ReadOnlySpan<char> line)
        {
            int index = -1, skip = 0, discard = 0;
            double pts = double.NaN, dts = double.NaN, duration = double.NaN;
            long? packetPts = null, packetDts = null;
            bool key = false;
            ReadOnlySpan<char> hash = default;
            foreach (var range in line.Split('|'))
            {
                ReadOnlySpan<char> field = line[range];
                int separator = field.IndexOf('=');
                if (separator < 0) continue;
                var value = field[(separator + 1)..];
                switch (field[..separator])
                {
                    case "stream_index" when int.TryParse(value, out int stream): index = Array.IndexOf(indices, stream); break;
                    case "pts" when long.TryParse(value, out long p): packetPts = p; break;
                    case "dts" when long.TryParse(value, out long d): packetDts = d; break;
                    case "pts_time": pts = Seconds(value); break;
                    case "dts_time": dts = Seconds(value); break;
                    case "duration_time": duration = Seconds(value); break;
                    case "flags": key = value.Contains('K'); break;
                    case "data_hash" when value.StartsWith("SHA256:"): hash = value[7..]; break;
                    case "side_datum/skip_samples:skip_samples":
                        if (!int.TryParse(value, out skip) || skip < 0) throw new ExportException("Invalid AAC skip samples.");
                        break;
                    case "side_datum/skip_samples:discard_padding":
                        if (!int.TryParse(value, out discard) || discard < 0) throw new ExportException("Invalid AAC discard padding.");
                        break;
                }
            }
            if (index < 0 || !double.IsFinite(pts) || hash.Length != 64)
                throw new ExportException("Remux verification found a packet without a stream, presentation time or payload hash.");

            var track = Tracks[index];
            Span<byte> bytes = stackalloc byte[65];
            Encoding.ASCII.GetBytes(hash, bytes);
            bytes[64] = index == 0 && key ? (byte)1 : (byte)0;
            track.Hash.AppendData(bytes);
            var timing = new Timing(pts - info.StartTime, dts - info.StartTime, duration,
                clocks[index]?.ToMatroskaTick(packetPts, movieOffsetMs), clocks[index]?.ToMatroskaTick(packetDts, movieOffsetMs));
            if (expected == null)
                track.Times.Add(timing);
            else
            {
                var before = expected.Tracks[index].Times;
                if (track.Count >= before.Count)
                    throw new ExportException("Remux verification failed: an extra packet was found.");
                if (leadingGaps.TryGetValue(index, out var gap) && track.Count == 0)
                {
                    // Only the completely skipped first AAC packet has a different
                    // container timestamp. Require the exact planned replacement,
                    // not a general timing exemption. Its bytes and skip count are
                    // still verified, and the complete decoded PCM must match.
                    if (expected.Tracks[index].FirstSkip != MediaRemuxAacEdits.FrameSamples ||
                        skip != MediaRemuxAacEdits.FrameSamples || discard != 0 ||
                        timing.Pts != 0 || timing.Dts != 0 ||
                        !double.IsFinite(duration) ||
                        Math.Abs(duration - (MediaRemuxAacEdits.FrameSamples + gap.FirstSample) /
                            (double)MediaRemuxAacEdits.SampleRate) > .000001)
                        throw new ExportException("Remux verification failed: AAC priming gap changed.");
                }
                else if (Changed(before[track.Count].Pts, timing.Pts) ||
                    double.IsFinite(before[track.Count].Dts) &&
                    (!double.IsFinite(timing.Dts) || Changed(before[track.Count].Dts, timing.Dts)) ||
                    (exactProofClock || leadingGaps.ContainsKey(index)) &&
                    (before[track.Count].ProofPts is null || timing.ProofPts is null ||
                        before[track.Count].ProofPts != timing.ProofPts ||
                        double.IsFinite(before[track.Count].Dts) &&
                        (before[track.Count].ProofDts is null || before[track.Count].ProofDts != timing.ProofDts)))
                    throw new ExportException("Remux verification failed: a packet timestamp changed.");
            }
            if (track.Count == 0) track.FirstSkip = skip;
            else if (skip != 0 || track.LastPadding != 0) track.InteriorTrim = true;
            track.LastPadding = discard;
            track.Count++;
            if (track.SampleRate > 0)
            {
                if (!double.IsFinite(duration))
                    throw new ExportException("Remux verification found an AAC packet without a duration.");
                // A fully skipped 1024-sample AAC-LC access unit contributes no
                // audible sample. The next packet determines the audible start.
                bool fullySkipped = track.Count == 1 && skip == MediaRemuxAacEdits.FrameSamples &&
                    track.SampleRate == MediaRemuxAacEdits.SampleRate && info.Audio[index - 1].Profile == "LC" &&
                    duration >= (MediaRemuxAacEdits.FrameSamples - 48) / track.SampleRate;
                if (!fullySkipped)
                    track.FirstSample = Math.Min(track.FirstSample, timing.Pts + skip / track.SampleRate);
                // The demuxer has already shortened the final packet duration
                // to its playable tail. The decode padding side data can repeat it.
                track.EndSample = Math.Max(track.EndSample, timing.Pts + duration);
            }
        }

        public void Dispose()
        {
            foreach (var track in Tracks) track.Dispose();
        }
    }

    // The native proof compares the original Matroska packet clock. Use
    // integer rational rescaling (nearest, halfway away from zero), not
    // ffprobe's six-decimal rendering, for this additional exact check.
    private readonly record struct Clock(int Num, int Den)
    {
        internal static Clock? Parse(string? value)
        {
            if (value == null) return null;
            string[] fields = value.Split('/');
            return fields.Length == 2 && int.TryParse(fields[0], out int num) && num > 0 &&
                int.TryParse(fields[1], out int den) && den > 0 ? new Clock(num, den) : null;
        }

        internal long? ToMatroskaTick(long? timestamp, int movieOffsetMs)
        {
            if (timestamp is not long ts) return null;
            Int128 scaled = (Int128)ts * Num * 1000 - (Int128)movieOffsetMs * Den;
            Int128 magnitude = (Int128.Abs(scaled) + Den / 2) / Den;
            Int128 result = scaled < 0 ? -magnitude : magnitude;
            return result < long.MinValue || result > long.MaxValue ? null : (long)result;
        }
    }

    private static double Seconds(ReadOnlySpan<char> text) =>
        double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out double value) ? value : double.NaN;

    private static bool HasFastStart(string path)
    {
        using var stream = File.OpenRead(path);
        Span<byte> box = stackalloc byte[8];
        bool movie = false;
        while (stream.Position <= stream.Length - box.Length)
        {
            long start = stream.Position;
            stream.ReadExactly(box);
            long size = BinaryPrimitives.ReadUInt32BigEndian(box);
            bool media = box[4..].SequenceEqual("mdat"u8);
            movie |= box[4..].SequenceEqual("moov"u8);
            if (size == 1)
            {
                stream.ReadExactly(box);
                size = BinaryPrimitives.ReadInt64BigEndian(box);
            }
            if (size == 0) size = stream.Length - start;
            if (size < stream.Position - start || size > stream.Length - start) return false;
            if (media) return movie;
            stream.Position = start + size;
        }
        return false;
    }
}
