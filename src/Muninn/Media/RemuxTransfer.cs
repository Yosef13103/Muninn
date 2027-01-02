using System.Security.Cryptography;
using Muninn.Gallery;
using Muninn.Library;

namespace Muninn.Media;

/// <summary>
/// Copies a staged MP4 next to its destination while it is still being verified, without holding the
/// library. The copy is a receipt-owned staging file: nothing publishes it until the commit has matched
/// its hash, and a crash leaves it for <see cref="MediaStaging"/> recovery.
/// </summary>
internal sealed class RemuxTransfer : IDisposable
{
    private readonly CancellationTokenSource _stop;
    private MediaStaging? _staging;

    /// <summary>The flushed copy and the hash of the bytes written into it.</summary>
    internal Task<(MediaSource Copy, string Sha256)> Completion { get; }

    private RemuxTransfer(string source, long bytes, string directory, string journal, bool background,
        CancellationToken token)
    {
        _stop = CancellationTokenSource.CreateLinkedTokenSource(token);
        var stop = _stop.Token;
        Completion = Task.Run(() => CopyAsync(source, bytes, directory, journal, background, stop), stop);
    }

    /// <param name="journal">While this storage receipt exists, the copy belongs to it and is not swept.</param>
    /// <param name="background">Automatic work also steps aside for saves between blocks.</param>
    internal static RemuxTransfer Start(string source, long bytes, string directory, string journal,
        bool background, CancellationToken token) => new(source, bytes, directory, journal, background, token);

    private async Task<(MediaSource, string)> CopyAsync(string source, long bytes, string directory, string journal,
        bool background, CancellationToken token)
    {
        using var pinned = LibraryFiles.OpenSafeDirectory(directory);
        MediaProcessing.CheckFreeSpace(directory, bytes);
        using var input = new FileStream(LibraryFiles.OpenMedia(source, sequential: true), FileAccess.Read);
        var (staging, output) = MediaStaging.ReserveOpen(directory, ".mp4", journal);
        _staging = staging;
        FileStamp written;
        string hash;
        using (output)
        {
            MediaStagingCompression.PrepareNewFile(output);
            using var copied = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            byte[] buffer = new byte[1024 * 1024];
            int count;
            while ((count = input.Read(buffer)) != 0)
            {
                token.ThrowIfCancellationRequested();
                if (background)
                    await ReplayDiskAdmission.Current.WaitForBackgroundAsync(directory, "remux copy", token,
                        deferUntilIdle: true).ConfigureAwait(false);
                output.Write(buffer, 0, count);
                copied.AppendData(buffer, 0, count);
            }
            output.Flush(flushToDisk: true);
            written = LibraryFiles.ReadStamp(output.SafeFileHandle);
            hash = Convert.ToHexString(copied.GetHashAndReset());
        }
        // Capture the finalized write stamp after closing the output handle.
        var finished = MediaSource.Capture(staging.Path);
        if (!written.SameOccupant(finished.Stamp) || finished.Stamp.Bytes != bytes)
            throw new LibraryConflictException("The durable MP4 copy changed.");
        return (finished, hash);
    }

    // Removes the copy unless it was moved into place or a pending storage receipt owns it.
    public void Dispose()
    {
        _stop.Cancel();
        try { Completion.GetAwaiter().GetResult(); }
        catch (Exception) { /* The commit already observed a failed copy. */ }
        _staging?.Dispose();
        _stop.Dispose();
    }
}
