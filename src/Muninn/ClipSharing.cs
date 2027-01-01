using System.Collections.Specialized;
using System.Runtime.InteropServices;
using System.Text.Json;
using Muninn.Library;
using Muninn.Gallery;
using System.Windows;
using Muninn.Media;
using Muninn.Shell;
using Muninn.Views;

namespace Muninn;

internal static partial class ClipSharing
{
    private static readonly ClipboardRequests ClipboardOwner = new(GetClipboardSequenceNumber);
    private static uint _lastCopySequence;
    private const string CopiedMessage = "Video copied to clipboard. Paste it into another app.";
    private const string PreparedMessage = "Video prepared. In Media jobs, choose Copy again or Reveal for manual attachment.";

    internal static string Folder => AppSettings.Current.ShareFolder ?? AppProfile.SharedDirectory;
    internal static string? LastCopied { get; private set; }
    internal static bool IsLastCopyCurrent => LastCopied != null && GetClipboardSequenceNumber() == _lastCopySequence;
    internal static void IgnorePendingClipboardCopies() => ClipboardOwner.Invalidate();

    internal static async Task ShareAsync(string clip, SharingProfile? profile = null, ExportRequest? edits = null)
    {
        var settings = AppSettings.Current;
        profile ??= SharingProfiles.Default(settings);
        var stillRequested = ClipboardOwner.Begin();
        try
        {
            var submission = SubmitShare(clip, profile, edits, MediaJobs.Current);
            await ReportCompletionAsync(submission.Completion, Notify,
                async file => Application.Current != null && await TryCopyAsync(file, stillRequested) &&
                    IsLastCopyCurrent && LastCopied == file);
        }
        catch (Exception ex) when (ex is ExportException or IOException or UnauthorizedAccessException or
                                   InvalidDataException or JsonException)
        {
            ModalDialog.Show(Application.Current?.MainWindow, ex.Message, "Can't share clip", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    internal static (Guid Id, Task<MediaJobView> Completion) SubmitShare(string clip, SharingProfile profile,
        ExportRequest? edits, MediaJobs jobs, MediaSource? expected = null, Func<bool>? allowed = null, IReadOnlyList<MediaSource>? expectedSources = null, IReadOnlyList<MediaSource>? expectedSounds = null,
        bool phoneCompatible = false, PendingReplayOutput? pending = null)
    {
        phoneCompatible |= profile.Destination == ShareDestination.Phone;
        double limit = ShareDestinations.Limit(profile);
        bool motionBlur = AppSettings.Current.ShareMotionBlur;
            var physicalSources = MediaProcessing.Sources(clip, expectedSounds==null?edits?.Tracks:null);
            if ((expected != null && physicalSources[0] != expected) ||
                (expectedSources != null && !physicalSources.SequenceEqual(expectedSources))) throw new ExportException("The selected source changed.");
            if(expectedSounds!=null)
            {
                if(edits==null||Recording.SharedReplayManifest.IsManifest(clip)||
                    expectedSounds.Any(s=>physicalSources.Any(p=>p.Stamp.Identity==s.Stamp.Identity)))
                    throw new ExportException("Added sound share requires distinct verified sources and an ordinary clip.");
                var pin=MediaSource.HoldVerifiedPaths(expectedSounds);
                using var reads=pin.Reads;
                if(edits.Tracks.Any(t=>t.SoundPath!=null&&!pin.Paths.Contains(t.SoundPath,StringComparer.OrdinalIgnoreCase)))
                    throw new ExportException("The selected sound changed.");
            }
            var sources=physicalSources.Concat(expectedSounds??[]).Distinct().ToArray();
            string name = pending?.Name ?? Path.GetFileNameWithoutExtension(clip);
            string dir = Folder;
            string output = NewOutput(dir, name);
            pending?.CheckDestination(output);
            return jobs.Submit(new($"{name} · {profile.Name}", true, sources, output,
                async (job, ct) =>
                {
                    if (allowed != null && !allowed()) throw new ExportException("The selected source is no longer available.");
                    var soundPin=expectedSounds==null?((string[] Paths,IDisposable Reads)?)null:MediaSource.HoldVerifiedPaths(expectedSounds,ct);
                    using var soundReads=soundPin?.Reads;
                    if(soundPin!=null&&edits!.Tracks.Any(t=>t.SoundPath!=null&&!soundPin.Value.Paths.Contains(t.SoundPath,StringComparer.OrdinalIgnoreCase)))
                        throw new ExportException("The selected sound changed.");
                    ReserveShareFolder(dir);
                    using (LibraryFiles.OpenSafeDirectory(dir))
                    {
                        // A logical clip is not a video file. Flatten its verified
                        // sources only for this explicit share; all source leases
                        // remain held until the job completes.
                        using var prepared = Recording.SharedReplayManifest.IsManifest(clip)
                            ? await Recording.SharedReplayMaterializer.PrepareAsync(clip, job, ct, sources)
                            : null;
                        string encoder = ShareCopy.Encoder(await VideoEncoders.GetAvailableAsync().WaitAsync(ct));
                        MediaSource? preparedOutput = null;
                        string published = await MediaProcessing.PublishAsync(output, ".mp4", null, async staging =>
                        {
                            var physical = prepared != null || edits == null
                                ? await MediaInfo.ProbeAsync(prepared?.Path ?? clip, ct, localOnly: true)
                                : edits.Media;
                            var plan = edits == null
                                ? ShareCopy.Plan(physical, staging, encoder, limit, motionBlur: motionBlur,
                                    phoneCompatible: phoneCompatible)
                                : ShareCopy.Plan((expectedSources != null && prepared != null
                                    ? EditorExportService.RemapMaterialized(edits, physical) : edits) with { Media = physical, OutputPath = staging,
                                    VideoMode = prepared != null ? VideoMode.Encode : edits.VideoMode,
                                    PhoneCompatible = phoneCompatible },
                                    encoder, limit, allowCopy: true, motionBlur);
                            double effectiveLimit=profile.Destination==ShareDestination.X?Math.Min(limit,plan.Duration*24/8):limit;
                            if(effectiveLimit<limit)plan=TargetSizeExport.Plan(plan,effectiveLimit,adaptive:true);
                            bool browser = ShareDestinations.Get(profile.Destination) != null;
                            if (browser)
                            {
                                plan = ShareDestinations.Constrain(plan, profile);
                                plan = TargetSizeExport.Plan(plan, effectiveLimit, adaptive:true);
                            }
                            long ceiling = TargetSizeExport.Ceiling(plan, effectiveLimit);
                            MediaProcessing.CheckFreeSpace(dir, ceiling);
                            await TargetSizeExport.RunAsync(plan, ceiling, "libx264",
                                new ProgressCallback<(int Attempt, double Progress)>(p => job.Progress(p.Attempt, p.Progress)),
                                job.Validating, ct, job);
                            if (browser) ShareDestinations.Verify(await MediaInfo.ProbeAsync(staging,ct,localOnly:true),profile);
                            preparedOutput = new MediaSource(output, MediaSource.Capture(staging).Stamp);
                        }, ct);
                        job.Published(preparedOutput!);
                        if (!RecordRetention(published, publishedByJob: true, expected: preparedOutput, root: dir))
                            job.WarnAfterPublication("Share saved. Its identity could not be verified for clipboard copying or cleanup.");
                        return published;
                    }
                }) { PendingSource = pending });
    }

    internal static async Task ReportCompletionAsync(Task<MediaJobView> completion,
        Action<string, string, bool> notify, Func<string, Task<bool>>? autoCopy = null)
    {
        var result = await completion;
        if (!result.Share) return;
        if (result.State == MediaJobState.Failed)
        {
            notify("Share failed", "Could not prepare the video. Open Media jobs for details and retry options.", true);
        }
        else if (result.State == MediaJobState.Completed && result.Output is { } file)
        {
            bool copied = autoCopy != null && await autoCopy(file);
            string title = autoCopy == null ? "Share retry complete" : "Share ready";
            notify(title, copied ? CopiedMessage : PreparedMessage, false);
        }
    }

    internal static void Notify(string title, string message, bool warning) =>
        App.Host?.NotifyShare(title, message, warning);

    internal static async Task<bool> CopyAgainAsync(string path)
    {
        bool copied = await TryCopyAsync(path, ClipboardOwner.Begin());
        if (copied) Notify("Share ready", IsLastCopyCurrent && LastCopied == path ? CopiedMessage : PreparedMessage, false);
        return copied;
    }

    internal static Func<bool> BeginClipboardCopy() => ClipboardOwner.Begin();

    internal static bool TryCopyExport(string[] paths, Func<bool>? requested, Action<StringCollection> write)
    {
        var files = new StringCollection();
        files.AddRange(paths);
        if (requested?.Invoke() != true) return false;
        write(files);
        return true;
    }

    internal static async Task<bool> CopyVerifiedShareAsync(string path, Func<bool>? stillRequested = null)
    {
        try
        {
            if (ReceiptKey(Folder,path) is not {} key) return false;
            string receipt = Path.Combine(RetentionJournal, key + ".json");
            if (LibraryFiles.InspectPath(receipt, directory: false) != ClipAvailability.Available ||
                new FileInfo(receipt).Length > 16_384) return false;
            var previous = JsonSerializer.Deserialize<ShareReceipt>(File.ReadAllText(receipt));
            if (previous == null || previous.Stamp.Identity == null ||
                !string.Equals(previous.Path, path, StringComparison.OrdinalIgnoreCase)) return false;
            var source = new MediaSource(path, previous.Stamp);
            using var hold = source.OpenVerified();
            return stillRequested == null ? await CopyAgainAsync(path) : await TryCopyAsync(path, stillRequested);
        }
        catch (Exception ex) when (LibraryFiles.IsAccessError(ex) || ex is JsonException or ArgumentException or ExportException)
        { return false; }
    }

    internal sealed class ClipboardRequests(Func<uint> sequenceNumber)
    {
        private long _lastRequest;

        internal void Invalidate() => ++_lastRequest;

        internal Func<bool> Begin()
        {
            long ticket = ++_lastRequest;
            uint sequence = sequenceNumber();
            return () => ticket == _lastRequest && sequenceNumber() == sequence;
        }
    }

    private static async Task<bool> TryCopyAsync(string path, Func<bool> stillRequested)
    {
        if (!stillRequested() || !File.Exists(path)) return false;
        IDisposable? read;
        try { read = MediaOwnership.Current.TryAcquire([MediaSource.Capture(path)], []); }
        catch (Exception ex) when (LibraryFiles.IsAccessError(ex) || ex is ExportException) { return false; }
        if (read == null) return false;
        using var ownership = read;
        try
        {
            if (!ShellClipboard.TryCopyFile(path, stillRequested)) return false;
            LastCopied = path;
            _lastCopySequence = GetClipboardSequenceNumber();
            RecordRetention(path);
            return true;
        }
        catch (Exception ex)
        {
            Log.Failure(DiagnosticCategory.General, "Shell copy unavailable; trying file drop", ex);
        }

        var data = new DataObject();
        data.SetFileDropList(new StringCollection { path });
        data.SetData("Preferred DropEffect", new MemoryStream(BitConverter.GetBytes(1)));
        for (int attempt = 1; attempt <= 10 && stillRequested(); attempt++)
        {
            try
            {
                Clipboard.SetDataObject(data, copy: true);
                LastCopied = path;
                _lastCopySequence = GetClipboardSequenceNumber();
                RecordRetention(path);
                return true;
            }
            catch (ExternalException) { await Task.Delay(100); }
        }
        return false;
    }

    private static readonly object ShareStorage = new();
    private static string RetentionJournal => Path.Combine(AppProfile.LocalDirectory, "share-retention");
    private sealed record ShareReceipt(string Path, FileStamp Stamp, DateTimeOffset UsedAt);

    internal static bool RetentionExpired(DateTimeOffset lastUse, DateTimeOffset now) =>
        lastUse <= now && now - lastUse >= TimeSpan.FromDays(1);

    internal static bool OwnedSharePath(string root, string path, string key)
    {
        return ReceiptKey(root,path) is {} expected && expected.Equals(key,StringComparison.OrdinalIgnoreCase);
    }

    internal static bool RecordRetention(string path, bool publishedByJob = false, MediaSource? expected = null, string? root = null)
    {
        lock (ShareStorage)
        {
            try
            {
                if (ReceiptKey(root ?? Folder,path) is not {} key) return false;
                var source=MediaSource.Capture(path);
                var stamp=source.Stamp;
                if (stamp.Identity == null || expected!=null &&
                    (!SavedRecordingFolders.Paths.Equals(expected.Path,path)||!expected.Stamp.MatchesPublishedRename(stamp))) return false;
                using var read=source.OpenVerified();
                MediaProcessing.RequireSafeDirectory(RetentionJournal);
                Directory.CreateDirectory(RetentionJournal);
                string receipt = Path.Combine(RetentionJournal, key + ".json");
                // Recopy extends an existing receipt, but never adopts changed or untracked files.
                if (File.Exists(receipt))
                {
                    if (LibraryFiles.InspectPath(receipt, directory: false) != ClipAvailability.Available ||
                        new FileInfo(receipt).Length > 16_384) return false;
                    var previous = JsonSerializer.Deserialize<ShareReceipt>(File.ReadAllText(receipt));
                    if (previous == null || previous.Stamp != stamp ||
                        !string.Equals(previous.Path, path, StringComparison.OrdinalIgnoreCase)) return false;
                }
                else
                {
                    // Only publication creates a receipt. Recopying old untracked files is not authorization.
                    // The worker calls this before completing the job; UI copies only renew tracked receipts.
                    if (!publishedByJob) return false;
                }
                string staged = receipt + "." + Guid.NewGuid().ToString("N") + ".tmp";
                try
                {
                    using (var stream = new FileStream(staged, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                    {
                        JsonSerializer.Serialize(stream, new ShareReceipt(path, stamp, DateTimeOffset.UtcNow));
                        stream.Flush(true);
                    }
                    File.Move(staged, receipt, overwrite: true);
                }
                finally { if (File.Exists(staged)) File.Delete(staged); }
                return true;
            }
            catch (Exception ex) when (LibraryFiles.IsAccessError(ex) || ex is JsonException or ArgumentException or ExportException)
            { Log.Failure(DiagnosticCategory.General, "Could not track shared copy retention", ex); return false; }
        }
    }

    // Called on the UI dispatcher: don't invalidate files currently offered for paste.
    internal static void CleanupExpired()
    {
        if (!Directory.Exists(RetentionJournal)) return;
        try
        {
            uint sequence = GetClipboardSequenceNumber();
            var clipboard = Clipboard.GetDataObject();
            var protectedPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (clipboard?.GetDataPresent(DataFormats.FileDrop) == true)
            {
                if (clipboard.GetData(DataFormats.FileDrop) is not string[] paths) return;
                foreach (var path in paths) protectedPaths.Add(Path.GetFullPath(path));
            }
            else if (clipboard?.GetDataPresent("Shell IDList Array") == true) return;
            if (IsLastCopyCurrent && LastCopied != null) protectedPaths.Add(LastCopied);
            SweepExpired(Folder, RetentionJournal, protectedPaths,
                () => GetClipboardSequenceNumber() == sequence, DateTimeOffset.UtcNow);
        }
        catch (Exception ex) when (LibraryFiles.IsAccessError(ex) || ex is ExternalException or ArgumentException or ExportException)
        { Log.Failure(DiagnosticCategory.General, "Shared copy cleanup deferred", ex); }
    }

    internal static void SweepExpired(string folder, string journal, HashSet<string> protectedPaths,
        Func<bool> clipboardUnchanged, DateTimeOffset now)
    {
        try
        {
            lock (ShareStorage)
            {
                MediaProcessing.RequireSafeDirectory(journal);
                MediaProcessing.RequireSafeDirectory(folder);
                foreach (string receipt in Directory.EnumerateFiles(journal, "*.json"))
                {
                    if (!clipboardUnchanged()) return;
                    try
                    {
                        if (LibraryFiles.InspectPath(receipt, directory: false) != ClipAvailability.Available)continue;
                        var receiptSource=MediaSource.Capture(receipt);
                        ShareReceipt? entry;
                        using(var stream=new FileStream(receiptSource.OpenVerified(),FileAccess.Read))
                        {
                            if(stream.Length>16_384)continue;
                            entry=JsonSerializer.Deserialize<ShareReceipt>(stream);
                        }
                        if (entry == null || !OwnedSharePath(folder, entry.Path, Path.GetFileNameWithoutExtension(receipt)) ||
                            entry.Stamp.Identity == null || protectedPaths.Contains(entry.Path) ||
                            !RetentionExpired(entry.UsedAt, now)) continue;
                        var availability = LibraryFiles.InspectPath(entry.Path, directory: false);
                        if (availability == ClipAvailability.Missing) { LibraryFiles.TryDeleteVerified(receipt,receiptSource.Stamp,requireSingleLink:true); continue; }
                        if (availability != ClipAvailability.Available) continue;
                        using var lease = MediaOwnership.Current.TryMutate(entry.Path);
                        if (lease == null || MediaSource.Capture(entry.Path).Stamp != entry.Stamp) continue;
                        if (!clipboardUnchanged()) return;
                        if(!LibraryFiles.TryDeleteVerified(entry.Path,entry.Stamp,requireSingleLink:true))continue;
                        LibraryFiles.TryDeleteVerified(receipt,receiptSource.Stamp,requireSingleLink:true);
                        // Never recursively delete: preserve anything else a user put in the directory.
                        if (Guid.TryParseExact(Path.GetFileNameWithoutExtension(receipt),"N",out _))
                        {
                            try { Directory.Delete(Path.GetDirectoryName(entry.Path)!); }
                            catch (IOException) { }
                        }
                    }
                    catch (Exception ex) when (LibraryFiles.IsAccessError(ex) || ex is JsonException or ArgumentException or ExportException)
                    { Log.Failure(DiagnosticCategory.General, "Could not expire a shared copy", ex); }
                }
            }
        }
        catch (Exception ex) when (LibraryFiles.IsAccessError(ex) || ex is ExternalException or ArgumentException or ExportException)
        { Log.Failure(DiagnosticCategory.General, "Shared copy cleanup deferred", ex); }
    }

    internal static void ReserveShareFolder(string directory)
    {
        lock (ShareStorage)
        {
            ValidateFolder(directory,AppSettings.Current);
            MediaProcessing.RequireSafeDirectory(RetentionJournal);
            int legacy = Directory.Exists(directory) ? Directory.EnumerateDirectories(directory,"share-*")
                .Where(path=>Guid.TryParseExact(Path.GetFileName(path)[6..],"N",out _)).Take(128).Count() : 0;
            int flat = Directory.Exists(RetentionJournal) ? Directory.EnumerateFiles(RetentionJournal,
                JournalPrefix(directory)+"*.json").Take(128).Count() : 0;
            if (legacy + flat >= 128)
                throw new ExportException("Shared copies are retained for pasting. Free space in the shared copies folder before preparing more.");
            Directory.CreateDirectory(directory);
            MediaProcessing.RequireSafeDirectory(directory);
        }
    }

    [DllImport("user32.dll")]
    private static extern uint GetClipboardSequenceNumber();
}
