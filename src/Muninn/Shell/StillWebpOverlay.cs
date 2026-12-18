using System.Buffers.Binary;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Muninn.Shell;

internal static class StillWebpOverlay
{
    internal static (int Width, int Height)? ReadSize(ReadOnlySpan<byte> data)
    {
        if (data.Length < 12 || !data.StartsWith("RIFF"u8) || !data.Slice(8, 4).SequenceEqual("WEBP"u8) ||
            BinaryPrimitives.ReadUInt32LittleEndian(data[4..]) != data.Length - 8)
            return null;

        (int Width, int Height)? image = null, canvas = null;
        var chunks = data[12..];
        while (!chunks.IsEmpty)
        {
            if (chunks.Length < 8) return null;
            var kind = chunks[..4];
            uint length = BinaryPrimitives.ReadUInt32LittleEndian(chunks[4..]);
            long paddedLength = (long)length + (length & 1);
            if (paddedLength > chunks.Length - 8) return null;
            var content = chunks.Slice(8, (int)length);
            chunks = chunks[(8 + (int)paddedLength)..];

            if (kind.SequenceEqual("ANIM"u8) || kind.SequenceEqual("ANMF"u8)) return null;
            if (kind.SequenceEqual("VP8X"u8))
            {
                if (canvas.HasValue || content.Length != 10 || (content[0] & 2) != 0) return null;
                canvas = (1 + Read24(content[4..]), 1 + Read24(content[7..]));
            }
            else if (kind.SequenceEqual("VP8 "u8))
            {
                if (image.HasValue || content.Length < 10 || content[3] != 0x9d || content[4] != 0x01 || content[5] != 0x2a)
                    return null;
                image = (BinaryPrimitives.ReadUInt16LittleEndian(content[6..]) & 0x3fff,
                    BinaryPrimitives.ReadUInt16LittleEndian(content[8..]) & 0x3fff);
            }
            else if (kind.SequenceEqual("VP8L"u8))
            {
                if (image.HasValue || content.Length < 5 || content[0] != 0x2f) return null;
                uint dimensions = BinaryPrimitives.ReadUInt32LittleEndian(content[1..]);
                image = (1 + (int)(dimensions & 0x3fff), 1 + (int)((dimensions >> 14) & 0x3fff));
            }
        }
        return image is { Width: >= 1 and <= ClipOverlayImage.MaxDimension, Height: >= 1 and <= ClipOverlayImage.MaxDimension } &&
            (canvas == null || canvas == image) ? image : null;
    }

    private static int Read24(ReadOnlySpan<byte> bytes) => bytes[0] | bytes[1] << 8 | bytes[2] << 16;

    internal static async Task<ClipOverlayImage.Asset?> DecodeAsync(byte[] input, int width, int height, CancellationToken token)
    {
        if (Deps.FFmpeg is not { } ffmpeg) return null;
        double scale = Math.Min(1, 128d / Math.Max(width, height));
        int w = Math.Max(1, (int)Math.Round(width * scale));
        int h = Math.Max(1, (int)Math.Round(height * scale));
        var pixels = new byte[w * h * 4];
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(5));
        var start = Proc.StartInfo(ffmpeg,
            ["-v", "error", "-xerror", "-protocol_whitelist", "pipe", "-f", "webp_pipe", "-c:v", "webp",
             "-threads", "1", "-i", "pipe:0", "-map", "0:v:0", "-frames:v", "1", "-filter_threads", "1",
             "-vf", FormattableString.Invariant($"scale={w}:{h}"), "-pix_fmt", "bgra", "-threads", "1", "-f", "rawvideo", "pipe:1"]);
        start.RedirectStandardInput = true;
        try
        {
            using var process = Process.Start(start);
            if (process == null) return null;
            using var owned = LiveOwnedProcesses.Track(process);
            using var stop = timeout.Token.Register(() => Proc.KillQuietly(process));

            await Task.WhenAll(
                FeedAsync(process.StandardInput, input, timeout.Token),
                process.StandardOutput.BaseStream.ReadExactlyAsync(pixels, timeout.Token).AsTask(),
                process.StandardError.BaseStream.CopyToAsync(Stream.Null, timeout.Token),
                process.WaitForExitAsync(timeout.Token)).ConfigureAwait(false);
            if (process.ExitCode != 0) return null;

            var frame = BitmapSource.Create(w, h, 96, 96, PixelFormats.Bgra32, null, pixels, w * 4);
            frame.Freeze();
            return new([new(frame, TimeSpan.Zero)]);
        }
        catch (Exception ex) when (ex is IOException or Win32Exception or InvalidOperationException ||
            ex is OperationCanceledException && !token.IsCancellationRequested)
        {
            return null;
        }
    }

    private static async Task FeedAsync(StreamWriter writer, byte[] data, CancellationToken token)
    {
        using (writer) await writer.BaseStream.WriteAsync(data, token).ConfigureAwait(false);
    }
}
