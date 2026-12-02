using System.Security.Cryptography;
using QuickClip.Gallery;
using QuickClip.Library;
using QuickClip.Media;
using QuickClip.Recording;

namespace QuickClip.Web;

// Native selection is the authorization boundary. Browser requests never carry paths.
internal sealed class WebLibraryImport(MediaJobs jobs, Func<CancellationToken, Task<string?>> select,
    Func<string?> primaryRoot, Func<IReadOnlyList<string>> managedRoots, Func<string, string, bool> allowed,
    Func<string, CancellationToken, Task> indexPublished, Action published,
    Func<string, CancellationToken, Task<MediaInfo>>? probe = null)
{
    internal const string IndexIncomplete = "The clip was copied, but indexing did not complete. Reopen the library before retrying.";
    private int _selecting;

    internal async Task<bool> SubmitAsync(CancellationToken token)
    {
        if (Interlocked.Exchange(ref _selecting, 1) != 0)
            throw new BridgeException(BridgeError.Unavailable("A file picker is already open."));
        try
        {
            string? selected = await select(token);
            token.ThrowIfCancellationRequested();
            if (selected == null) return false;
            await Task.Run(() =>
            {
                string path = Path.GetFullPath(selected);
                string extension = Path.GetExtension(path);
                if (!LibraryFiles.EligibleFile(path) || SharedReplayManifest.IsManifest(path) ||
                    ClipLibrary.IsMomentsPath(path) || ClipLibrary.IsSharedCopyPath(path) ||
                    managedRoots().Any(root => LibraryFiles.Within(path, root)))
                    throw new ExportException("Choose a local video outside the managed library and archives.");
                var source = MediaSource.Capture(path);
                if (source.Stamp.Identity == null || source.Stamp.Bytes <= 0)
                    throw new ExportException("The selected file cannot be verified.");
                string root = LibraryFiles.RootPath(primaryRoot() ?? throw new ExportException("The library is unavailable."));
                string destination = ClipNaming.Candidate(root, Path.GetFileNameWithoutExtension(path), extension);
                using var pin = LibraryFiles.OpenSafeDirectory(root);
                var directory = Identity(pin);
                string stableRoot = LibraryFiles.StablePath(pin);
                CheckDestination(root, destination);
                if (Path.Exists(destination)) throw new ExportException("A clip with that filename already exists in the destination.");
                token.ThrowIfCancellationRequested();
                jobs.Submit(new MediaJobRequest("Import " + Path.GetFileName(destination), false, [source], destination,
                    async (job, ct) =>
                    {
                        CheckDestination(root, destination);
                        using var pinned = LibraryFiles.OpenSafeDirectory(root);
                        if (Identity(pinned) != directory || LibraryFiles.StablePath(pinned) != stableRoot)
                            throw new ExportException("The import directory changed.");
                        using var read = source.OpenVerified();
                        string physicalSource = LibraryFiles.StablePath(read);
                        if (ClipLibrary.IsMomentsPath(physicalSource) || ClipLibrary.IsSourcePoolPath(physicalSource))
                            throw new ExportException("Choose a video outside protected archives.");
                        SharedReplaySourceProtection.RequireMutable(path);
                        var info = await (probe ?? ((p, ct) => MediaInfo.ProbeAsync(p, ct, localOnly: true)))(physicalSource, ct);
                        if (info.Video == null || !double.IsFinite(info.Duration) || info.Duration <= 0)
                            throw new ExportException("The selected file does not contain a supported video.");
                        MediaProcessing.CheckFreeSpace(root, source.Stamp.Bytes);
                        var (stage, writer) = MediaStaging.ReserveOpen(stableRoot, extension);
                        using (stage)
                        {
                            byte[] digest;
                            using (writer)
                            using (var input = new FileStream(read, FileAccess.Read, 65536, isAsync: false))
                            using (var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256))
                            {
                                byte[] buffer = new byte[1024 * 1024];
                                long copied = 0;
                                int n;
                                while ((n = await input.ReadAsync(buffer, ct)) != 0)
                                {
                                    hash.AppendData(buffer, 0, n);
                                    await writer.WriteAsync(buffer.AsMemory(0, n), ct);
                                    copied += n;
                                    job.Progress(1, (double)copied / source.Stamp.Bytes);
                                }
                                if (copied != source.Stamp.Bytes) throw new ExportException("The source size changed.");
                                writer.Flush(flushToDisk: true);
                                digest = hash.GetHashAndReset();
                            }
                            job.Validating();
                            var stamp = stage.ReadCompletedStamp();
                            using (var verified = new MediaSource(stage.Path, stamp).OpenVerified())
                            using (var input = new FileStream(verified, FileAccess.Read, 65536, isAsync: false))
                            {
                                byte[] verifiedDigest = await SHA256.HashDataAsync(input, ct);
                                if (stamp.Bytes != source.Stamp.Bytes ||
                                    !CryptographicOperations.FixedTimeEquals(digest, verifiedDigest))
                                    throw new ExportException("The staged copy did not match the source.");
                            }
                            ct.ThrowIfCancellationRequested();
                            CheckDestination(root, destination);
                            using var current = LibraryFiles.OpenSafeDirectory(root);
                            if (Identity(current) != directory || LibraryFiles.StablePath(current) != stableRoot)
                                throw new ExportException("The import directory changed.");
                            // Publish exactly the validated stage, without replacing an occupant.
                            string physicalDestination = Path.Combine(stableRoot, Path.GetFileName(destination));
                            if (!LibraryFiles.TryRenameVerifiedSibling(stage.Path, stamp, physicalDestination))
                                throw new ExportException("The destination became occupied or the staged copy changed.");
                        }
                        // Commit has happened. Cancellation must not misreport the copied file as absent.
                        try
                        {
                            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(30));
                            await indexPublished(destination, deadline.Token);
                        }
                        catch (Exception ex)
                        {
                            Log.Failure(DiagnosticCategory.Library, "Import copied; index refresh incomplete", ex);
                            throw new ExportException(IndexIncomplete);
                        }
                        finally { try { published(); } catch (Exception ex) { Log.Failure(DiagnosticCategory.Library, "Import library notification failed", ex); } }
                        return destination;
                    }) { Import = true });
            }, token);
            return true;
        }
        catch (Exception ex) when (ex is ExportException or IOException or UnauthorizedAccessException or ArgumentException)
        {
            throw new BridgeException(BridgeError.Unavailable("Import could not be queued. Choose an available local video outside the library and a unique filename."));
        }
        finally { Volatile.Write(ref _selecting, 0); }
    }

    private void CheckDestination(string root, string destination)
    {
        if (primaryRoot() is not { } current || !string.Equals(LibraryFiles.RootPath(current), root, StringComparison.OrdinalIgnoreCase) ||
            !allowed(root, destination) || Path.Exists(destination))
            throw new ExportException("The import destination is no longer available.");
    }

    private static (ulong Volume, ulong Low, ulong High) Identity(Microsoft.Win32.SafeHandles.SafeFileHandle handle)
    {
        if (!LibraryFiles.TryReadFileId(handle, out var volume, out var low, out var high))
            throw new ExportException("The import directory identity is unavailable.");
        return (volume, low, high);
    }
}
