using System.Buffers.Binary;
using System.ComponentModel;
using System.Diagnostics;
using System.IO.Enumeration;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using System.Windows.Media;
using QuickClip.Media;
using QuickClip.Library;

namespace QuickClip.Gallery;

/// <summary>One clip file shown in the gallery.</summary>
public sealed class ClipItem : INotifyPropertyChanged
{
    private ImageSource? _thumbnail;
    private string _ago = "";
    private bool _selected;

    internal ClipItem(FileInfo file, ClipDetails details, ClipHeader header)
    {
        Path = file.FullName;
        Details = details;
        Header = header;
        Created = details.CapturedAt.LocalDateTime;
        FileCreatedAt = file.CreationTimeUtc;
        Size = file.Length;
        Duration = header.Duration;
        File = file;
        RefreshAgo();
    }

    public string Path { get; }
    public string Folder => Details.Game;
    public string Title => Details.Title ?? System.IO.Path.GetFileNameWithoutExtension(File.Name);
    public bool IsFavorite => Details.IsFavorite;
    public bool IsCombined => Header.IsCombined;
    public string TagText => string.Join("  \u00B7  ", Details.Collection is { } collection ? new[] { collection.Name }.Concat(Details.Tags) : Details.Tags);
    public sealed record TagBadge(string Name, Brush Fill, Brush Ink, string Tooltip, Guid? CollectionId = null, long? TagId = null);
    public TagBadge[] TagBadges
    {
        get
        {
            var tags = Details.Tags.Select(tag => MakeBadge(tag, Details.TagColors.GetValueOrDefault(LibraryFiles.TextKey(tag)), null, Details.TagDefinitions.FirstOrDefault(t => LibraryFiles.TextKey(t.Name) == LibraryFiles.TextKey(tag))?.Id));
            return Details.Collection is { } collection
                ? [MakeBadge(collection.Name, collection.Color, collection.Id), .. tags]
                : tags.ToArray();
        }
    }
    private static TagBadge MakeBadge(string tag, string? color, Guid? collectionId, long? tagId = null)
    {

        // Neutral tags remain visible on both light and dark cards. Palette fills
        // are intentionally light enough for a dark label, independent of theme.
        var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(TagPalette.Valid(color) && color != null ? color : "#CBD5E1"));
        brush.Freeze();
        return new TagBadge(tag, brush, Brushes.Black, collectionId == null ? $"Filter by {tag}" : $"Open folder {tag}", collectionId, tagId);
    }
    public DateTime Created { get; }
    public DateTime FileCreatedAt { get; }
    public string DateTooltip => $"Footage captured: {Created:F}\nFile created: {FileCreatedAt.ToLocalTime():F}\nRelative age uses the local file creation time.";
    public long Size { get; }
    public double? Duration { get; }
    internal FileInfo File { get; }
    internal ClipDetails Details { get; private set; }
    internal bool NewSeen { get; init; }
    internal Guid[] ReferenceCollectionIds { get; init; } = [];
    internal FileStamp? IndexedStamp { get; init; }
    internal ClipHeader Header { get; }
    internal int ThumbnailWidth { get; set; }
    internal int DecodedThumbnailWidth { get; set; }

    internal ClipDraftRange? EditRange { get; private set; }
    internal double? SelectedDuration => EditRange is { } range ? range.SelectedDuration : Duration;
    public string DurationText => SelectedDuration is double d ? Fmt.CompactDuration(d) : "";

    internal void ApplyEditRange(ClipDraftRange? range)
    {
        if (EditRange == range) return;
        EditRange = range;
        OnChanged(nameof(DurationText));
    }
    public string SizeText => Fmt.Size(Size);

    internal void ApplyDetails(ClipDetails details)
    {
        Details = details;
        OnChanged(nameof(Folder));
        OnChanged(nameof(Title));
        OnChanged(nameof(IsFavorite));
        OnChanged(nameof(TagText));
        OnChanged(nameof(TagBadges));
    }

    public string Ago
    {
        get => _ago;
        private set { if (_ago == value) return; _ago = value; OnChanged(); }
    }

    public ImageSource? Thumbnail
    {
        get => _thumbnail;
        set { _thumbnail = value; OnChanged(); }
    }

    /// <summary>Ticked in the gallery, for adding to a project or copying out.</summary>
    public bool IsSelected
    {
        get => _selected;
        set
        {
            if (_selected == value) return;
            _selected = value;
            OnChanged();
            SelectionChanged?.Invoke(this);
        }
    }

    public event Action<ClipItem>? SelectionChanged;

    public void RefreshAgo() => Ago = TimeAgo.Format(FileCreatedAt, DateTime.UtcNow);

    public event PropertyChangedEventHandler? PropertyChanged;
    private void OnChanged([CallerMemberName] string? name = null) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

internal static class TimeAgo
{
    public static string Format(DateTime then, DateTime now)
    {
        var d = now - then;
        if (d.TotalSeconds < 60) return "just now";
        if (d.TotalMinutes < 60) return Plural((int)d.TotalMinutes, "minute");
        if (d.TotalHours < 24) return Plural((int)d.TotalHours, "hour");
        if (d.TotalDays < 2) return "yesterday";
        if (d.TotalDays < 7) return Plural((int)d.TotalDays, "day");
        if (d.TotalDays < 31) return Plural((int)(d.TotalDays / 7), "week");
        if (d.TotalDays < 365) return Plural(Math.Max(1, (int)(d.TotalDays / 30.4)), "month");
        return Plural((int)(d.TotalDays / 365.25), "year");
    }

    private static string Plural(int n, string unit) => n == 1 ? $"1 {unit} ago" : $"{n} {unit}s ago";
}

/// <summary>
/// Finds clips in the clips folder: each subfolder is a game, files directly inside count as "Desktop".
/// The Projects folder holds montage projects, not more clips.
/// </summary>
internal static class ClipLibrary
{
    public const string AllClips = "All clips";
    private const string MomentsArchive = "SteelSeries Moments";
    private static readonly string[] Extensions = [".mp4", ".mkv", ".mov", ".webm", ".m4v"];

    public static bool IsClipFile(string path) =>
        (Extensions.Contains(System.IO.Path.GetExtension(path), StringComparer.OrdinalIgnoreCase) ||
         AppProfile.IsPersonal && Recording.SharedReplayManifest.IsManifest(path)) &&
        !path.Contains(".quickclip-tmp", StringComparison.OrdinalIgnoreCase) &&
        !IsSourcePoolPath(path) && !IsRetainedReplayPath(path);

    public static bool IsMomentsPath(string path) => ContainsMomentsDirectory(Path.GetFullPath(path));
    public static bool IsSharedCopyPath(string path) =>
        IsWithin(Path.GetFullPath(path), Path.TrimEndingDirectorySeparator(AppProfile.SharedDirectory));

    private static bool ContainsMomentsDirectory(string path) => path.Split('\\', '/')
        .Any(part => part.TrimEnd(' ', '.').Equals(MomentsArchive, StringComparison.OrdinalIgnoreCase));

    internal static bool IsSourcePoolPath(string path) => path.Split('\\', '/')
        .Any(part => part.TrimEnd(' ', '.').Equals(Recording.SharedReplayManifest.PoolFolder,
            StringComparison.OrdinalIgnoreCase));

    internal static bool IsRetainedReplayPath(string path) => path.Split('\\', '/')
        .Any(part => part.TrimEnd(' ', '.').Equals(Library.ReplayStorageJournal.Folder, StringComparison.OrdinalIgnoreCase));

    public static bool IsExcluded(string relative, IEnumerable<string>? exclusions)
    {
        relative = relative.Replace('/', '\\');
        return ContainsMomentsDirectory(relative) ||
            IsSourcePoolPath(relative) || IsRetainedReplayPath(relative) ||
            IsWithin(relative, "QuickClip") ||
            (exclusions ?? []).Any(excluded => IsWithin(relative, excluded.Trim().Replace('/', '\\').TrimEnd('\\')));
    }

    private static bool IsWithin(string path, string folder) => folder.Length > 0 &&
        (path.Equals(folder, StringComparison.OrdinalIgnoreCase) || path.StartsWith(folder + "\\", StringComparison.OrdinalIgnoreCase));

    public static string InitialGame(string root, string path)
    {
        string parent = Path.GetDirectoryName(path)!;
        string relative = Path.GetRelativePath(root, parent);
        return relative == "." ? "Desktop" : AppProfile.IsPersonal ? Path.GetFileName(parent)
            : relative.Split(Path.DirectorySeparatorChar)[0];
    }

    public static List<ClipItem> Scan(string root, string[]? exclusions = null, IReadOnlyDictionary<string, ClipItem>? previous = null)
    {
        var clips = new List<ClipItem>();
        if (IsMomentsPath(root) || IsSharedCopyPath(root) || IsRetainedReplayPath(root) || ManagedLibraryArea.Contains(root) ||
            !Directory.Exists(root)) return clips;
        var options = new EnumerationOptions
        {
            RecurseSubdirectories = true,
            MaxRecursionDepth = 16, // Supports validated nested per-game save paths (up to 12 levels).
            IgnoreInaccessible = true,
            AttributesToSkip = FileAttributes.Hidden | FileAttributes.System | FileAttributes.ReparsePoint,
        };
        var files = new FileSystemEnumerable<string>(root, (ref FileSystemEntry entry) => entry.ToFullPath(), options)
        {
            ShouldIncludePredicate = (ref FileSystemEntry entry) => !entry.IsDirectory,
            ShouldRecursePredicate = (ref FileSystemEntry entry) =>
            {
                string relative = Path.GetRelativePath(root, entry.ToFullPath());
                return !IsWithin(relative, ProjectLibrary.FolderName) && !IsExcluded(relative, exclusions) && !IsSharedCopyPath(entry.ToFullPath()) &&
                    !ManagedLibraryArea.Contains(entry.ToFullPath());
            },
        };
        foreach (var path in files)
        {
            if (!IsClipFile(path) || Recording.SharedReplayManifest.IsCombinedPath(path)) continue;
            try
            {
                var file = new FileInfo(path);
                string game = InitialGame(root, path);
                // Identity-stamped metadata from native Save Clip avoids one
                // FFprobe process per MKV on large Gallery scans.
                ClipDetails? cached = null;
                if (AppProfile.IsPersonal && Path.GetExtension(path).Equals(".mkv", StringComparison.OrdinalIgnoreCase))
                {
                    var details = ClipDetailsStore.Read(file, game, null);
                    if (details.RecordedDurationSeconds is > 0) cached = details;
                }
                var header = previous != null && previous.TryGetValue(path, out var old) &&
                    old.Size == file.Length && old.File.LastWriteTimeUtc == file.LastWriteTimeUtc &&
                    old.File.CreationTimeUtc == file.CreationTimeUtc ? old.Header :
                    cached != null ? new ClipHeader(cached.RecordedDurationSeconds, cached.CapturedAt) :
                    ReadHeader(path);
                if (header.IsCombined) continue;
                clips.Add(new ClipItem(file, cached ?? ClipDetailsStore.Read(file, game, header.CaptureTime), header));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or
                InvalidDataException or System.Text.Json.JsonException or NotSupportedException)
            {
                // A corrupt/unavailable shared manifest cannot abort the entire
                // Gallery scan or conceal other healthy saved recordings.
            }
        }
        return clips.Order(GalleryDayFeed.NewestSaved).ToList();
    }

    private static ClipHeader ReadHeader(string path)
    {
        if (AppProfile.IsPersonal && Recording.SharedReplayManifest.IsManifest(path))
        {
            var logical = Recording.SharedReplayManifest.Read(path);
            return new(logical.Duration, logical.CapturedAt) { IsCombined = logical.IsCombined };
        }
        if (!AppProfile.IsPersonal || Path.GetExtension(path).ToLowerInvariant() is not (".mkv" or ".webm"))
            return Mp4Info.Read(path);
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(2));
        try
        {
            var info = Task.Run(() => MediaInfo.ProbeAsync(path, deadline.Token, localOnly: true)).GetAwaiter().GetResult();
            return new ClipHeader(info.Duration, info.EmbeddedCreationTime);
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or OperationCanceledException or
            System.Text.Json.JsonException or System.ComponentModel.Win32Exception or UnauthorizedAccessException)
        {
            return default;
        }
    }
}

internal readonly record struct ClipHeader(double? Duration, DateTimeOffset? CaptureTime)
{
    internal bool IsCombined { get; init; }
}

/// <summary>Reads MP4/MOV duration and creation time from the movie header without decoding media.</summary>
internal static class Mp4Info
{
    public static double? TryReadDuration(string path) => Read(path).Duration;

    public static ClipHeader Read(string path)
    {
        if (Path.GetExtension(path).ToLowerInvariant() is not (".mp4" or ".mov" or ".m4v")) return default;
        try
        {
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 4096, FileOptions.RandomAccess);
            return FindMvhd(fs, 0, fs.Length, insideMovie: false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return default;
        }
    }

    private static ClipHeader FindMvhd(FileStream fs, long start, long end, bool insideMovie)
    {
        Span<byte> header = stackalloc byte[16];
        long pos = start;
        while (pos + 8 <= end)
        {
            fs.Position = pos;
            if (fs.Read(header[..8]) < 8) return default;
            long size = BinaryPrimitives.ReadUInt32BigEndian(header);
            string type = Encoding.ASCII.GetString(header.Slice(4, 4));
            int headerSize = 8;
            if (size == 1)
            {
                if (fs.Read(header[8..16]) < 8) return default;
                size = (long)BinaryPrimitives.ReadUInt64BigEndian(header[8..16]);
                headerSize = 16;
            }
            else if (size == 0) size = end - pos;
            if (size < headerSize || size > end - pos) return default;

            if (type == "moov" && !insideMovie) return FindMvhd(fs, pos + headerSize, pos + size, insideMovie: true);
            if (type == "mvhd" && insideMovie)
            {
                Span<byte> body = stackalloc byte[32];
                if (size - headerSize < 32 || fs.Read(body) < 32 || body[0] > 1) return default;
                bool v1 = body[0] == 1;
                uint timescale = BinaryPrimitives.ReadUInt32BigEndian(v1 ? body.Slice(20, 4) : body.Slice(12, 4));
                ulong duration = v1 ? BinaryPrimitives.ReadUInt64BigEndian(body.Slice(24, 8)) : BinaryPrimitives.ReadUInt32BigEndian(body.Slice(16, 4));
                ulong created = v1 ? BinaryPrimitives.ReadUInt64BigEndian(body[4..]) : BinaryPrimitives.ReadUInt32BigEndian(body[4..]);
                const ulong unixEpochInMp4 = 2_082_844_800;
                DateTimeOffset? time = created >= unixEpochInMp4 &&
                    created - unixEpochInMp4 <= (ulong)DateTimeOffset.MaxValue.ToUnixTimeSeconds()
                    ? DateTimeOffset.FromUnixTimeSeconds((long)(created - unixEpochInMp4)) : null;
                return new ClipHeader(timescale > 0 ? duration / (double)timescale : null, time);
            }
            pos += size;
        }
        return default;
    }
}

/// <summary>Small JPEG previews of clips, made once with FFmpeg and cached in the library root's
/// managed Muninn folder.</summary>
internal static class ThumbnailCache
{
    private static readonly string ProfileDir = System.IO.Path.Combine(AppProfile.LocalDirectory, "thumbs");
    private static readonly SemaphoreSlim Gate = new(2, 2);
    private static readonly TimeSpan VerifiedDecodeBudget = TimeSpan.FromSeconds(20);
    private static readonly TimeSpan LegacyDecodeBudget = TimeSpan.FromSeconds(10);

    // A regenerable cache on the clips' own volume. Previews cached in the profile by
    // earlier builds are read where they are, never moved or deleted. New previews use
    // the profile only when the source has no available managed folder.
    private static string CachePath(string source, string name)
    {
        string profile = System.IO.Path.Combine(ProfileDir, name);
        if (File.Exists(profile)) return profile;
        try
        {
            if (SavedRecordingFolders.RootFor(AppSettings.Current, source) is { } root)
                return System.IO.Path.Combine(
                    ManagedLibraryArea.Ensure(root).PrepareDirectory(ManagedLibraryArea.ThumbnailFolder), name);
        }
        catch (Exception ex) when (LibraryFiles.IsAccessError(ex) || ex is ArgumentException) { }
        return profile;
    }

    /// <summary>Reads a cached thumbnail, scaled down to <paramref name="width"/> pixels (call off the UI thread; the image is frozen).</summary>
    public static ImageSource LoadImage(string path, int width)
    {
        var image = new System.Windows.Media.Imaging.BitmapImage();
        image.BeginInit();
        image.CacheOption = System.Windows.Media.Imaging.BitmapCacheOption.OnLoad;
        image.DecodePixelWidth = width;
        image.UriSource = new Uri(path);
        image.EndInit();
        image.Freeze();
        return image;
    }

    internal static int WidthFor(double devicePixels) => devicePixels switch
    {
        <= 480 => 480,
        <= 720 => 720,
        _ => 960,
    };

    public static string PathFor(FileInfo file, int width = 480)
    {
        var key = $"v2|{WidthFor(width)}|{file.FullName.ToUpperInvariant()}|{file.Length}|{file.CreationTimeUtc.Ticks}|{file.LastWriteTimeUtc.Ticks}";
        var hash = Convert.ToHexString(SHA1.HashData(Encoding.UTF8.GetBytes(key)))[..20];
        return CachePath(file.FullName, hash + ".jpg");
    }

    public static async Task<string?> GetAsync(FileInfo file, double? duration, int width = 480, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        width = WidthFor(width);
        string thumb = PathFor(file, width);
        Recording.SharedReplayManifest? shared = null;
        string[]? sourcePaths = null;
        if (AppProfile.IsPersonal && Recording.SharedReplayManifest.IsManifest(file.FullName))
        {
            // Validate every referenced source before returning even a cached
            // thumbnail, so stale previews do not conceal missing shared media.
            shared = Recording.SharedReplayManifest.Read(file.FullName);
            sourcePaths = shared.ResolveSources(file.FullName, AppSettings.Current).Select(source => source.Path).ToArray();
        }
        return await GenerateAsync(thumb, width, duration, seek =>
        {
            if (shared == null || sourcePaths == null) return (file.FullName, seek);
            return SharedThumbnailInput(shared, sourcePaths, seek);
        }, verified: false, cancellationToken);
    }

    internal static (string Input, double Seek) SharedThumbnailInput(Recording.SharedReplayManifest shared, string[] paths, double seek)
    {
        long atUs = shared.FirstUs + (long)(seek * 1_000_000);
        int index = Array.FindIndex(shared.Slices, s => atUs >= s.FirstUs && atUs < s.LastUs);
        if (index < 0) index = shared.Slices.Length - 1;
        return (paths[index], Math.Max(0, (atUs - shared.Slices[index].SourceFirstUs) / 1_000_000d));
    }

    // Separate exact-identity keys from the older WPF timestamp-only cache.
    // Striped locks prevent concurrent requests for one key from decoding twice.
    private static readonly SemaphoreSlim[] VerifiedGates = Enumerable.Range(0, 32).Select(_ => new SemaphoreSlim(1, 1)).ToArray();

    internal static async Task<byte[]?> GetVerifiedAsync(IReadOnlyList<MediaSource> sources,
        double? duration, int width, Func<double, (string Input, double Seek)> input, CancellationToken token, double? sampleFraction = null)
    {
        if (sources.Count == 0 || sources.Any(s => s.Stamp.Identity == null)) return null;
        width = WidthFor(width);
        if (sampleFraction is double fraction && (!double.IsFinite(fraction) || fraction < 0 || fraction >= 1 || duration is not > 0)) return null;
        string key = sampleFraction == null
            ? System.Text.Json.JsonSerializer.Serialize(new { Version = 3, Width = width, Sources = sources })
            : System.Text.Json.JsonSerializer.Serialize(new { Version = 4, Width = width, Sources = sources, Duration = duration, Sample = sampleFraction });
        byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes(key));
        string thumb = CachePath(sources[0].Path, Convert.ToHexString(hash) + ".jpg");
        string directory = Path.GetDirectoryName(thumb)!;
        var gate = VerifiedGates[hash[0] % VerifiedGates.Length];
        await gate.WaitAsync(token);
        try
        {
            if (LibraryFiles.InspectPath(directory, directory: true) == ClipAvailability.Unavailable) return null;
            var path = await GenerateAsync(thumb, width, duration, input, verified: true, token, sampleFraction);
            if (path == null || LibraryFiles.InspectPath(path, directory: false) != ClipAvailability.Available) return null;
            using var handle = LibraryFiles.OpenMedia(path);
            using var stream = new FileStream(handle, FileAccess.Read);
            if (stream.Length is < 4 or > 2 * 1024 * 1024) return null;
            byte[] bytes = new byte[(int)stream.Length];
            await stream.ReadExactlyAsync(bytes, token);
            return bytes[0] == 0xff && bytes[1] == 0xd8 && bytes[^2] == 0xff && bytes[^1] == 0xd9 ? bytes : null;
        }
        finally { gate.Release(); }
    }

    private static async Task<string?> GenerateAsync(string thumb, int width, double? duration,
        Func<double, (string Input, double Seek)> inputFor, bool verified, CancellationToken cancellationToken, double? sampleFraction = null)
    {
        if (File.Exists(thumb)) return thumb;
        if (Deps.FFmpeg == null) return null;
        await Gate.WaitAsync(cancellationToken);
        string staging = Path.ChangeExtension(thumb, $".{Guid.NewGuid():N}.jpg");
        try
        {
            if (File.Exists(thumb)) return thumb;
            string directory = Path.GetDirectoryName(thumb)!;
            Directory.CreateDirectory(directory);
            if (verified && LibraryFiles.InspectPath(directory, directory: true) != ClipAvailability.Available) return null;
            // A third of the way in tends to show the action rather than the lead-up.
            double at = sampleFraction is double sample && duration is double length ? length * sample : duration is > 0.5 ? duration.Value * 0.33 : 0;
            int? lastExitCode = null;
            foreach (double seek in sampleFraction != null ? new[] { at } : at > 0 ? new[] { at, 0 } : [0])
            {
                cancellationToken.ThrowIfCancellationRequested();
                var (input, inputSeek) = inputFor(seek);
                using var p = Process.Start(Proc.StartInfo(Deps.FFmpeg,
                [
                    "-hide_banner", "-nostdin", "-v", "error",
                    .. verified ? new[] { "-protocol_whitelist", "file", "-format_whitelist", "mov,mp4,m4a,3gp,3g2,mj2,matroska,webm,avi,mpegts,flv,mpeg,asf", "-threads", "2" } : Array.Empty<string>(),
                    "-ss", Fmt.Num(inputSeek), "-i", input,
                    "-frames:v", "1", "-vf", $"scale='min({width},iw)':-2:flags=lanczos",
                    .. verified ? new[] { "-threads", "1", "-filter_threads", "1" } : Array.Empty<string>(),
                    "-q:v", "3", "-y", staging,
                ]));
                if (p == null) return null;
                // Verified requests are waiting on this result and already bound decoder,
                // encoder and filter threads. Avoid starving them under normal CPU load.
                if (!verified)
                {
                    try { p.PriorityClass = ProcessPriorityClass.BelowNormal; } catch { }
                }
                var drain = p.StandardError.ReadToEndAsync();
                using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                deadline.CancelAfter(verified ? VerifiedDecodeBudget : LegacyDecodeBudget);
                try { await p.WaitForExitAsync(deadline.Token); }
                catch (OperationCanceledException) when (deadline.IsCancellationRequested)
                {
                    try { p.Kill(entireProcessTree: true); }
                    catch (InvalidOperationException) { } // Exited after the deadline.
                    await p.WaitForExitAsync();
                    await drain;
                    cancellationToken.ThrowIfCancellationRequested();
                    Log.Event(DiagnosticCategory.Library, "Thumbnail decode deadline reached", DiagnosticSeverity.Warning);
                    return null;
                }
                await drain;
                lastExitCode = p.ExitCode;
                if (p.ExitCode == 0 && File.Exists(staging) && new FileInfo(staging).Length > 0)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    File.Move(staging, thumb, overwrite: true);
                    return thumb;
                }
            }
            Log.Event(DiagnosticCategory.Library, "Thumbnail decoder did not produce an image", DiagnosticSeverity.Warning, lastExitCode);
            return null;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch (Exception ex)
        {
            Log.Failure(DiagnosticCategory.Library, "Thumbnail generation failed", ex);
            return null;
        }
        finally
        {
            try { File.Delete(staging); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            Gate.Release();
        }
    }
}
