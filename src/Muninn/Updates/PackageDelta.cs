using System.Buffers.Binary;
using System.Security.Cryptography;

namespace Muninn.Updates;

// scripts/make-update-delta.py writes a SHA-256-pinned base and a sequence of
// little-endian (offset, count) spans. Offset -1 means inline bytes. No paths or commands.
internal static class PackageDelta
{
    internal static async Task ApplyAsync(string basis, FileStream patch, FileStream output,
        ReleaseAsset target, CancellationToken ct)
    {
        byte[] buffer = new byte[65536];
        await patch.ReadExactlyAsync(buffer.AsMemory(0, 48), ct);
        long size = BinaryPrimitives.ReadInt64LittleEndian(buffer.AsSpan(8));
        if (!buffer.AsSpan(0, 8).SequenceEqual("MUNDEL01"u8) || size is <= 0 or > 2L * 1024 * 1024 * 1024)
            throw new InvalidDataException("Invalid Muninn delta header.");

        await using var input = File.OpenRead(basis);
        if (input.Length != size) throw new InvalidDataException("Unexpected Muninn base size.");
        byte[] hash = await SHA256.HashDataAsync(input, ct);
        if (!buffer.AsSpan(16, 32).SequenceEqual(hash))
            throw new InvalidDataException("Unexpected Muninn base hash.");

        // Cap record count independently from bytes to bound tiny random seeks.
        int records = 0;
        while (patch.Position < patch.Length)
        {
            await patch.ReadExactlyAsync(buffer.AsMemory(0, 8), ct);
            int offset = BinaryPrimitives.ReadInt32LittleEndian(buffer);
            int count = BinaryPrimitives.ReadInt32LittleEndian(buffer.AsSpan(4));
            if (++records > 131072 || count <= 0 || count > target.Size - output.Position ||
                offset < -1 || (offset >= 0 && offset > size - count))
                throw new InvalidDataException("Invalid Muninn delta span.");

            var source = offset == -1 ? patch : input;
            if (offset >= 0) input.Position = offset;
            while (count > 0)
            {
                var block = buffer.AsMemory(0, Math.Min(count, buffer.Length));
                await source.ReadExactlyAsync(block, ct);
                await output.WriteAsync(block, ct);
                count -= block.Length;
            }
        }
        await PackageCache.VerifyAsync(output, target, ct);
    }
}
