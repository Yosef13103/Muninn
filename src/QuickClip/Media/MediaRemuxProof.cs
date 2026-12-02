using System.Security.Cryptography;
using QuickClip.Recording;

namespace QuickClip.Media;

/// <summary>
/// Binds an equivalent staged MP4 to the authoritative retained MKV and proof.
/// Never a replacement native replay proof: overlap/extension must still use
/// the original MKV and proof through LIB's durable identity mapping.
/// </summary>
internal static class MediaRemuxProof
{
    internal sealed record Receipt(MediaSource Original, string OriginalSha256, MediaSource Proof, string ProofSha256,
        MediaSource Stage, string StageSha256, long Epoch, long FirstUs, long LastUs, int Streams);

    // Identities and bounds must come from the registered capture catalog,
    // never a guessed sibling name or a newly captured file stamp.
    internal static async Task<Receipt> VerifyRetainedSourceAsync(MediaRemux.StagedRemux stage,
        MediaSource original, MediaSource proof, long epoch, long firstUs, long lastUs, CancellationToken ct)
    {
        if (stage.Candidate.Source != original || original.Stamp.Identity == null ||
            proof.Stamp.Identity == null || original.Stamp.Identity == proof.Stamp.Identity ||
            stage.Output.Stamp.Identity == null || stage.Output.Stamp.Identity == original.Stamp.Identity ||
            stage.Output.Stamp.Identity == proof.Stamp.Identity)
            throw new ExportException("The staged MP4 does not match the registered capture identity.");
        ct.ThrowIfCancellationRequested();
        var pinned = MediaSource.HoldVerifiedPaths([original, proof], ct);
        using var reads = pinned.Reads;
        using var output = stage.OpenVerifiedOutput();
        using var originalBytes = new FileStream(original.OpenVerified(), FileAccess.Read);
        using var proofBytes = new FileStream(proof.OpenVerified(), FileAccess.Read);
        int streams = RequireFullProof(proofBytes, epoch, firstUs, lastUs, ct);
        var info = await MediaInfo.ProbeAsync(original.Path, ct, localOnly: true,
            formatWhitelist: "matroska,webm", verifyCodecData: true).ConfigureAwait(false);
        if (info.Video is null || info.StreamCount != streams || info.Audio.Count != streams - 1)
            throw new ExportException("The registered capture stream layout is not qualified.");
        await MediaRemuxVerification.VerifyAsync(info, stage.Output.Path, ct, exactProofClock: true)
            .ConfigureAwait(false);
        long decodeStart;
        if (streams == 1)
            decodeStart = await Task.Run(() => ReplayOverlapService.VerifyOrPack(
                [pinned.Paths[0]], [pinned.Paths[1]], epoch, firstUs, lastUs, null, ct), ct).ConfigureAwait(false);
        else
        {
            // Native AAC verification requires a real private packed output to
            // check decoder history. It is NOT the standalone remux output.
            string directory = Path.GetDirectoryName(stage.Output.Path)!;
            MediaProcessing.CheckFreeSpace(directory, original.Stamp.Bytes);
            using var scratch = MediaStaging.Reserve(directory, ".mp4");
            using (scratch.HoldForExternalWrite())
                decodeStart = await Task.Run(() => ReplayOverlapService.VerifyOrPack(
                    [pinned.Paths[0]], [pinned.Paths[1]], epoch, firstUs, lastUs, scratch.Path, ct), ct).ConfigureAwait(false);
            if (scratch.ReadCompletedStamp().Bytes <= 0)
                throw new ExportException("Native AAC proof validation produced no media.");
        }
        if (decodeStart != firstUs)
            throw new ExportException("The original proof does not cover the complete capture.");
        string stageHash = Convert.ToHexString(await SHA256.HashDataAsync(output, ct).ConfigureAwait(false));
        if (stageHash != stage.Sha256)
            throw new ExportException("The staged MP4 changed after media verification.");
        proofBytes.Position = 0;
        string proofHash = Convert.ToHexString(await SHA256.HashDataAsync(proofBytes, ct).ConfigureAwait(false));
        string originalHash = Convert.ToHexString(await SHA256.HashDataAsync(originalBytes, ct).ConfigureAwait(false));
        return new(original, originalHash, proof, proofHash, stage.Output, stageHash, epoch, firstUs, lastUs, streams);
    }

    // Scope check only; native remains responsible for full format, timing,
    // decoder history and packet coverage.
    private static int RequireFullProof(Stream stream, long epoch, long firstUs, long lastUs, CancellationToken ct)
    {
        try
        {
            using var reader = new BinaryReader(stream, System.Text.Encoding.UTF8, leaveOpen: true);
            ulong magic = reader.ReadUInt64();
            long session = reader.ReadInt64();
            long recordedEpoch = reader.ReadInt64(), start = reader.ReadInt64();
            int streams = reader.ReadInt32(), packets = reader.ReadInt32();
            if (magic is not (0x32304e554c504351UL or 0x33304e554c504351UL) ||
                session <= 0 || epoch <= 0 || recordedEpoch != epoch ||
                start != firstUs || firstUs < 0 || lastUs <= firstUs ||
                streams is <= 0 or > 32 || packets is <= 0 or > 1_000_000 ||
                streams > 1 && magic != 0x33304e554c504351UL)
                throw new ExportException("The registered capture proof does not match the full requested interval.");
            long regular = 40L + 8L * streams + 64L * packets;
            long extra = stream.Length - regular;
            if (magic == 0x32304e554c504351UL ? extra != 0 :
                extra < 4 || extra > 4L + 2L * (streams - 1) * (64 + 4 + 4096))
                throw new ExportException("The registered capture proof has an unsupported size.");
            long lastVideo = -1;
            stream.Position = 40L + 8L * streams;
            for (int i = 0; i < packets; i++)
            {
                if ((i & 255) == 0) ct.ThrowIfCancellationRequested();
                long time = reader.ReadInt64();
                stream.Position += 32;
                int index = reader.ReadInt32();
                stream.Position += 20;
                if (index == 0) lastVideo = Math.Max(lastVideo, time);
            }
            if (lastVideo != lastUs)
                throw new ExportException("The registered capture proof does not match the full requested interval.");
            return streams;
        }
        catch (EndOfStreamException)
        {
            throw new ExportException("The registered capture proof is incomplete.");
        }
    }
}
