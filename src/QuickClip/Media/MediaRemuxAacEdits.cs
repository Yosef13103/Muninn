using System.Buffers.Binary;

namespace QuickClip.Media;

/// <summary>
/// Repairs only the FFmpeg-created, reserved-moov MP4 of a verified AAC-LC
/// source with a single initial 1024-sample skip and contiguous 48 kHz packets.
/// No media bytes or chunk offsets move. The caller must subsequently verify
/// every encoded packet, timestamp, skip boundary and decoded PCM hash.
/// </summary>
internal static class MediaRemuxAacEdits
{
    internal const int SampleRate = 48_000, FrameSamples = 1024, MovieScale = 1_000_000;
    internal const int MaxMoovBytes = 96 * 1024 * 1024;
    internal sealed record Track(int Ordinal, int Packets, double FirstPts, long FirstSample, bool LeadGap = false);

    internal static int ReserveBytes(int packets) =>
        checked(Math.Max(64 * 1024, packets * 40 + 64 * 1024));

    private sealed record Box(string Type, byte[] Data);

    internal static void Apply(string path, IReadOnlyList<Track> edits, CancellationToken ct)
    {
        if (edits.Count == 0) return;
        using var file = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite);
        // FFmpeg -moov_size produces ftyp, moov, free, then mdat. Limit the
        // mutation to the explicitly reserved metadata region, never mdat.
        var (first, firstSize) = Header(file);
        Require(first == "ftyp" && firstSize >= 8);
        file.Position = firstSize;
        long moovStart = file.Position;
        var (type, size) = Header(file);
        Require(type == "moov" && size is >= 8 and <= MaxMoovBytes);
        byte[] original = new byte[size - 8];
        file.ReadExactly(original);
        var (padding, paddingSize) = Header(file);
        Require(padding == "free" && paddingSize >= 8 &&
            (long)size + paddingSize <= MaxMoovBytes);
        long reservedEnd = moovStart + size + paddingSize;
        Require(reservedEnd <= file.Length);
        // A free box may precede the actual mdat (FFmpeg's wide/mdat header).
        file.Position = reservedEnd;
        var (following, followingSize) = Header(file);
        if (following == "free")
        {
            file.Position += followingSize - 8;
            (following, followingSize) = Header(file);
        }
        Require(following == "mdat" && followingSize >= 8);
        ct.ThrowIfCancellationRequested();

        var movie = Children(original);
        var header = One(movie, "mvhd");
        Require(VersionZero(header) && Read(header.Data, 12) == MovieScale);
        uint oldMovieDuration = Read(header.Data, 16), oldMax = 0, newMax = 0;
        int audioOrdinal = 0, applied = 0;
        foreach (var track in movie.Where(b => b.Type == "trak").ToArray())
        {
            ct.ThrowIfCancellationRequested();
            var children = Children(track.Data);
            var tkhd = One(children, "tkhd");
            Require(VersionZero(tkhd));
            uint duration = Read(tkhd.Data, 20);
            oldMax = Math.Max(oldMax, duration);
            var mdia = Children(One(children, "mdia").Data);
            var handler = One(mdia, "hdlr");
            Require(handler.Data.Length >= 12);
            if (handler.Data.AsSpan(8, 4).SequenceEqual("soun"u8))
            {
                int ordinal = audioOrdinal++;
                var edit = edits.SingleOrDefault(e => e.Ordinal == ordinal);
                if (edit != null)
                {
                    var revised = RewriteTrack(track, children, mdia, edit, out duration);
                    Replace(movie, track, revised);
                    applied++;
                }
            }
            newMax = Math.Max(newMax, duration);
        }
        Require(applied == edits.Count && oldMovieDuration == oldMax &&
            Math.Abs((long)newMax - oldMax) <= 3_000);
        Write(header.Data, 16, newMax);
        byte[] revisedMoov = Encode(new Box("moov", Join(movie)));
        long freeSize = reservedEnd - moovStart - revisedMoov.Length;
        Require(freeSize is >= 8 and <= int.MaxValue);
        // Complete all validation before touching even the owned stage.
        ct.ThrowIfCancellationRequested();
        file.Position = moovStart;
        file.Write(revisedMoov);
        Span<byte> freeHeader = stackalloc byte[8];
        BinaryPrimitives.WriteUInt32BigEndian(freeHeader, (uint)freeSize);
        "free"u8.CopyTo(freeHeader[4..]);
        file.Write(freeHeader);
        file.Flush(flushToDisk: true);
    }

    private static Box RewriteTrack(Box track, List<Box> children, List<Box> mdia, Track edit, out uint duration)
    {
        Require(edit.Packets >= 2 && double.IsFinite(edit.FirstPts) && edit.FirstPts >= 0 && edit.FirstSample >= 0);
        var tkhd = One(children, "tkhd");
        var mdhd = One(mdia, "mdhd");
        Require(VersionZero(mdhd) && Read(mdhd.Data, 12) == SampleRate);
        var minf = Children(One(mdia, "minf").Data);
        var stbl = Children(One(minf, "stbl").Data);
        var stts = One(stbl, "stts");
        var stsz = One(stbl, "stsz");
        Require(VersionZero(stts) && VersionZero(stsz) && Read(stsz.Data, 8) == edit.Packets &&
            !stbl.Any(b => b.Type == "ctts"));
        var entries = Read(stts.Data, 4);
        Require(entries >= 1 && entries <= edit.Packets && stts.Data.Length == 8L + 8L * entries);
        long samples = 0, packets = 0;
        for (int i = 0; i < entries; i++)
        {
            uint count = Read(stts.Data, 8 + i * 8), delta = Read(stts.Data, 12 + i * 8);
            // Stream copy can carry the MKV clock's millisecond quantization
            // through to MP4 sample deltas. Bound both each delta and the
            // cumulative error, including the muxer's rounded final duration.
            Require(count > 0 && delta is >= FrameSamples - 48 and <= FrameSamples + 48);
            packets += count;
            samples += (long)count * delta;
            Require(packets <= edit.Packets && Math.Abs(samples - packets * FrameSamples) <= 96);
        }
        uint fullSamples = checked((uint)(edit.Packets * (long)FrameSamples));
        Require(packets == edit.Packets && samples == Read(mdhd.Data, 16));
        var edts = One(children, "edts");
        var editChildren = Children(edts.Data);
        var elst = One(editChildren, "elst");
        Require(VersionZero(elst));
        uint editCount = Read(elst.Data, 4);
        Require(editCount is 1 or 2 && elst.Data.Length == 8 + 12 * editCount);
        uint empty = 0;
        if (editCount == 2)
        {
            empty = Read(elst.Data, 8);
            Require(Read(elst.Data, 12) == uint.MaxValue && Read(elst.Data, 16) == 0x10000);
        }
        int last = checked(8 + (int)(editCount - 1) * 12);
        uint previousPlayable = Read(elst.Data, last);
        Require(Read(elst.Data, last + 4) == 0 && Read(elst.Data, last + 8) == 0x10000 &&
            Math.Abs((double)empty / MovieScale - edit.FirstPts) <= .001 &&
            Math.Abs((long)previousPlayable - ToMovieTicks(samples)) <= 1 &&
            Math.Abs(Read(tkhd.Data, 20) - ((long)empty + previousPlayable)) <= 1);

        // A positive empty edit followed by a priming edit makes the pinned
        // MOV demuxer discard the same positive offset from the AAC tail.
        // For a proven sub-frame recording phase, place the gap in the
        // duration of the entirely skipped first access unit instead. Its
        // coded 1024 samples remain skipped; every audible PTS is unchanged.
        Require(!edit.LeadGap || edit.FirstSample is > 0 and < FrameSamples);
        uint leadingGap = edit.LeadGap ? checked((uint)edit.FirstSample) : 0;
        uint newEmpty = ToMovieTicks(edit.FirstSample - leadingGap + FrameSamples);
        duration = ToMovieTicks(edit.FirstSample + fullSamples);
        Require(duration > newEmpty);
        byte[] revisedElst = new byte[32];
        Write(revisedElst, 4, 2);
        Write(revisedElst, 8, newEmpty);
        Write(revisedElst, 12, uint.MaxValue);
        Write(revisedElst, 16, 0x10000);
        Write(revisedElst, 20, duration - newEmpty);
        Write(revisedElst, 24, FrameSamples);
        Write(revisedElst, 28, 0x10000);
        Replace(editChildren, elst, new("elst", revisedElst));
        Replace(children, edts, new("edts", Join(editChildren)));
        Write(tkhd.Data, 20, duration);
        Write(mdhd.Data, 16, checked(fullSamples + leadingGap));
        byte[] revisedStts = new byte[leadingGap == 0 ? 16 : 24];
        Write(revisedStts, 4, leadingGap == 0 ? 1u : 2u);
        Write(revisedStts, 8, leadingGap == 0 ? (uint)edit.Packets : 1u);
        Write(revisedStts, 12, FrameSamples + leadingGap);
        if (leadingGap != 0)
        {
            Write(revisedStts, 16, (uint)edit.Packets - 1);
            Write(revisedStts, 20, FrameSamples);
        }
        Replace(stbl, stts, new("stts", revisedStts));
        Replace(minf, One(minf, "stbl"), new("stbl", Join(stbl)));
        Replace(mdia, One(mdia, "minf"), new("minf", Join(minf)));
        Replace(children, One(children, "mdia"), new("mdia", Join(mdia)));
        return new(track.Type, Join(children));
    }

    private static uint ToMovieTicks(long samples) =>
        checked((uint)((samples * MovieScale + SampleRate / 2) / SampleRate));

    private static (string Type, int Size) Header(Stream stream)
    {
        Span<byte> header = stackalloc byte[8];
        stream.ReadExactly(header);
        uint size = BinaryPrimitives.ReadUInt32BigEndian(header);
        // Only the small metadata and padding need 32-bit boxes. mdat may
        // use a 64-bit size (or extend to EOF); we never read its payload.
        string type = System.Text.Encoding.ASCII.GetString(header[4..]);
        if (type == "mdat" && size is 0 or 1) return (type, 8);
        Require(size is >= 8 and <= int.MaxValue && size - 8L <= stream.Length - stream.Position);
        return (type, (int)size);
    }

    private static List<Box> Children(byte[] data)
    {
        var boxes = new List<Box>();
        for (int pos = 0; pos < data.Length;)
        {
            Require(data.Length - pos >= 8);
            uint size = Read(data, pos);
            Require(size >= 8 && size <= data.Length - pos);
            string type = System.Text.Encoding.ASCII.GetString(data, pos + 4, 4);
            boxes.Add(new(type, data.AsSpan(pos + 8, (int)size - 8).ToArray()));
            pos += (int)size;
        }
        return boxes;
    }
    private static Box One(List<Box> boxes, string type)
    {
        var matches = boxes.Where(b => b.Type == type).ToArray();
        Require(matches.Length == 1);
        return matches[0];
    }
    private static void Replace(List<Box> boxes, Box old, Box replacement) =>
        boxes[boxes.IndexOf(old)] = replacement;
    private static bool VersionZero(Box b) => b.Data.Length >= 4 && b.Data[0] == 0;
    private static uint Read(byte[] bytes, int offset)
    {
        Require(offset >= 0 && offset <= bytes.Length - 4);
        return BinaryPrimitives.ReadUInt32BigEndian(bytes.AsSpan(offset));
    }
    private static void Write(byte[] bytes, int offset, uint value)
    {
        Require(offset >= 0 && offset <= bytes.Length - 4);
        BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(offset), value);
    }
    private static byte[] Encode(Box box)
    {
        byte[] bytes = new byte[checked(box.Data.Length + 8)];
        Write(bytes, 0, (uint)bytes.Length);
        System.Text.Encoding.ASCII.GetBytes(box.Type, bytes.AsSpan(4, 4));
        box.Data.CopyTo(bytes, 8);
        return bytes;
    }
    private static byte[] Join(List<Box> boxes)
    {
        using var result = new MemoryStream();
        foreach (var box in boxes) result.Write(Encode(box));
        return result.ToArray();
    }
    private static void Require(bool condition)
    {
        if (!condition)
            throw new ExportException("Remux cannot safely represent this AAC priming edit in MP4. Keep the MKV or use Editor Export.");
    }
}
