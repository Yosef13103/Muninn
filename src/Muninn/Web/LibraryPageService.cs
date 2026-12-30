using System.Collections.Immutable;
using System.Security.Cryptography;
using Muninn.Gallery;
using Muninn.Library;
using Muninn.Media;

namespace Muninn.Web;

/// <summary>
/// Session-scoped opaque media IDs. An ID is bound to one path and the
/// verified media stamp observed when it was issued; the path never leaves
/// the process. A changed stamp yields a new ID and retires the old one.
/// </summary>
internal sealed class SessionMediaRegistry
{
    public const int MaxEntries = 200_000;

    private sealed record Entry(string Id, string Path, object Stamp);

    private readonly Dictionary<string, Entry> _byId = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Entry> _byPath = new(StringComparer.OrdinalIgnoreCase);
    private readonly object _gate = new();

    public int Count { get { lock (_gate) return _byId.Count; } }

    /// <summary>Returns the stable ID for this path+stamp, or null when the registry is full.</summary>
    public string? Register(string path, object stamp)
    {
        lock (_gate)
        {
            if (_byPath.TryGetValue(path, out var existing))
            {
                if (Equals(existing.Stamp, stamp)) return existing.Id;
                _byId.Remove(existing.Id);
                _byPath.Remove(path);
            }
            if (_byId.Count >= MaxEntries) return null;
            string id = "m_" + Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(16));
            var entry = new Entry(id, path, stamp);
            _byId[id] = entry;
            _byPath[path] = entry;
            return id;
        }
    }

    /// <summary>
    /// Resolves an ID for in-process native use only. The caller supplies the
    /// current stamp reader; a mismatch or unknown ID resolves to nothing.
    /// </summary>
    public string? Resolve(string id, Func<string, object?> currentStamp)
    {
        Entry? entry;
        lock (_gate)
            if (!BridgeProtocol.IsValidId(id) || !_byId.TryGetValue(id, out entry)) return null;
        object? stamp;
        try { stamp = currentStamp(entry.Path); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
        return stamp != null && Equals(stamp, entry.Stamp) ? entry.Path : null;
    }

    /// <summary>The path and stamp bound at issue, for in-process native revalidation only.</summary>
    public bool TryGetBinding(string id, out string path, out object stamp)
    {
        path = "";
        stamp = null!;
        lock (_gate)
        {
            if (!BridgeProtocol.IsValidId(id) || !_byId.TryGetValue(id, out var entry)) return false;
            path = entry.Path;
            stamp = entry.Stamp;
            return true;
        }
    }

    // A successful owned move retires only that exact binding. Never evict
    // live IDs from an incomplete or filtered page, or a superseded path ID.
    internal void Retire(string id)
    {
        lock (_gate)
        {
            if (_byId.Remove(id, out var entry))
                _byPath.Remove(entry.Path);
        }
    }

    internal void Retire(MediaSource source)
    {
        lock (_gate)
        {
            if (_byPath.TryGetValue(source.Path, out var entry) && Equals(entry.Stamp, source))
            {
                _byPath.Remove(entry.Path);
                _byId.Remove(entry.Id);
            }
        }
    }

    public void Clear()
    {
        lock (_gate)
        {
            _byId.Clear();
            _byPath.Clear();
        }
    }
}

internal sealed record ClipDto(string Id, string Title, string Game, string CapturedAt, double? DurationSeconds,
    long SizeBytes, bool Favorite, bool Combined, string[] Tags, string? ThumbnailUrl)
{
    [System.Text.Json.Serialization.JsonIgnore]
    internal DateTime FileCreatedAtUtc { get; init; }
    [System.Text.Json.Serialization.JsonIgnore]
    internal DateTimeOffset? CaptureInstant { get; init; }
    [System.Text.Json.Serialization.JsonIgnore]
    internal Guid? IndexId { get; init; }
    [System.Text.Json.Serialization.JsonIgnore]
    internal string? GameId { get; init; }
    [System.Text.Json.Serialization.JsonIgnore]
    internal bool NewSeen { get; init; }
    [System.Text.Json.Serialization.JsonIgnore]
    internal bool IsMatroska { get; init; }
    [System.Text.Json.Serialization.JsonIgnore]
    internal bool RequiresDragPreparation { get; init; }
    [System.Text.Json.Serialization.JsonIgnore]
    internal IReadOnlyList<LibraryTagDefinition> TagDefinitions { get; init; } = [];
    [System.Text.Json.Serialization.JsonIgnore]
    internal LibraryCollection? FolderDefinition { get; init; }
}

internal sealed record LibraryPageDto(long Revision, int Total, ClipDto[] Items);

// An immutable, native-only cursor over one exact index snapshot. Keep the
// mapped prefix so loading older clips does not reopen every newer recording.
internal sealed record NativeGalleryWindow(LibrarySnapshot Snapshot, LibraryPageQuery Query,
    IReadOnlyList<string> Roots, ClipItem[] Ordered, int Scanned, ClipDto[] Items)
{
    internal int Total => Ordered.Length;
    internal (DateTime Day,int Start)[] Dates { get; init; } = [];

    internal static (DateTime Day,int Start)[] DateStops(ClipItem[] ordered)
    {
        var dates=new List<(DateTime Day,int Start)>();
        for(int i=0;i<ordered.Length;i++)
        {
            var day=ordered[i].Details.CapturedAt.LocalDateTime.Date;
            if(dates.Count==0||dates[^1].Day!=day)dates.Add((day,i));
        }
        return dates.ToArray();
    }
    internal bool Matches(LibrarySnapshot snapshot, LibraryPageQuery query, IReadOnlyList<string> roots)
    {
        if (!ReferenceEquals(Snapshot, snapshot) ||
            (Query with { NativeTagFilter = null }) != (query with { NativeTagFilter = null }) ||
            !Roots.SequenceEqual(roots,StringComparer.OrdinalIgnoreCase)) return false;
        var a=Query.NativeTagFilter;var b=query.NativeTagFilter;
        return a==null ? b==null : b!=null && a.MatchAllTags==b.MatchAllTags &&
            a.DefinitionFilters.SequenceEqual(b.DefinitionFilters) && a.ExactTags.SequenceEqual(b.ExactTags,StringComparer.OrdinalIgnoreCase);
    }
}

internal sealed record LibraryPageQuery(int Offset, int Limit, string Query, bool Newest, bool Favorite,
    string Filter = "all", string FilterValue = "")
{
    public const int MaxLimit = 100;
    public const int MaxQuery = 128;

    [System.Text.Json.Serialization.JsonIgnore]
    internal GalleryClipFilter? NativeTagFilter { get; init; }

    public static LibraryPageQuery Parse(System.Text.Json.JsonElement element)
    {
        var p = new BridgeParams(element, "offset", "limit", "query", "sort", "favorite", "filter", "filterValue");
        int offset = p.Int("offset", 0, int.MaxValue);
        int limit = p.Int("limit", 1, MaxLimit);
        string query = p.String("query", MaxQuery, "").Trim();
        string sort = p.String("sort", 16, "newest");
        if (sort is not ("newest" or "oldest")) throw new BridgeException(BridgeError.InvalidParams("Invalid sort."));
        bool favorite = p.Bool("favorite", false);
        string filter = p.String("filter", 16, "all");
        string value = p.String("filterValue", 256, "");
        if (filter is not ("all" or "combined" or "game" or "tag" or "folder") ||
            ((filter is "game" or "tag" or "folder") != (value.Length > 0)) || value.Any(char.IsControl) ||
            (filter == "folder" && (!Guid.TryParseExact(value, "D", out var folderId) || folderId == Guid.Empty)))
            throw new BridgeException(BridgeError.InvalidParams("Invalid library filter."));
        return new(offset, limit, query, sort == "newest", favorite, filter, value);
    }
}

/// <summary>Result of reading the authoritative index: null clips means the index is unavailable.</summary>
internal sealed record LibrarySnapshot(IReadOnlyList<ClipItem>? Clips, long Stamp, LibraryCollection[]? Collections = null, LibraryReferenceCollection[]? References = null)
{
    internal string? SourcePolicy { get; init; }
}

// Scoped to a single Watch open. Transfer only a freshly probed ordinary file,
// never a read handle, permissions, or metadata from a previous opening.
internal sealed class WatchInspection
{
    private sealed record Probe(LibraryPageService Library, string Id, MediaSource Source, MediaInfo Media);
    private Probe? fresh;

    internal void Supply(LibraryPageService library, string id, MediaSource source, MediaInfo media) =>
        fresh = new(library, id, source, media);

    internal MediaInfo? Take(LibraryPageService library, string id, MediaSource verified, string pinnedPath) =>
        Interlocked.Exchange(ref fresh, null) is { } value && value.Library == library && value.Id == id &&
        verified.Stamp.Identity != null && value.Source == verified && value.Media.Path == pinnedPath
            ? value.Media : null;
}

/// <summary>
/// Pages the authoritative Personal library index. Holds one materialized
/// snapshot until the library organization revision or configured folders
/// change, or until invalidated; never invents rows or falls back to fixtures.
/// </summary>
internal sealed class LibraryPageService
{
    private readonly Func<CancellationToken, Task<LibrarySnapshot>> _load;
    private readonly Func<long> _currentStamp;
    private readonly Func<string>? _sourcePolicy;
    private readonly Func<ClipItem, object?> _stamp;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private LibrarySnapshot? _cached;
    private sealed record StartupGallery(LibrarySnapshot Snapshot, long Epoch);
    private volatile StartupGallery? _startup;
    private long _storageEpoch,_storageSnapshotEpoch=-1;
    internal long StorageEpoch=>Interlocked.Read(ref _storageEpoch);
    internal bool HasCurrentStorageSnapshot=>Volatile.Read(ref _cached) is {Clips:not null} cached &&
        cached.Stamp==_currentStamp()&&cached.SourcePolicy==_sourcePolicy?.Invoke()&&Interlocked.Read(ref _storageSnapshotEpoch)==StorageEpoch;
    // Published as one immutable generation under the snapshot gate. Only the
    // native scheduler needs these paths. Never put them in a DTO or the log.
    internal sealed record GalleryRetry(string Policy, ImmutableDictionary<string, (int Failures, long At)> Scopes);
    internal sealed class IncompleteScanException() : IOException("Library reconciliation incomplete.");
    private volatile GalleryRetry? _galleryRetry;
    internal GalleryRetry? PendingGalleryRetry =>
        _galleryRetry is { } retry && retry.Policy == _sourcePolicy?.Invoke() ? retry : null;
    private readonly Func<string[]?, CancellationToken, GalleryRetry?, Task>? _reconcileFiles;

    private readonly Func<IReadOnlyList<string>?>? _eligibleRoots;
    private readonly Func<string[]>? _directoryExclusions;
    private readonly Func<IReadOnlyList<MediaSource>, CancellationToken, (string[] Paths, IDisposable Reads)> _hold;
    private readonly Func<string, CancellationToken, Task<MediaInfo>>? _probe;
    private readonly Func<string, bool>? _isEligible;
    private readonly bool _thumbnails;
    // Per host, bounded exact-identity metadata cache. Every hit still requires a verified open handle.
    private readonly System.Collections.Concurrent.ConcurrentDictionary<MediaSource, PlaybackAudioPlan> _audioPlans = new();
    private readonly SemaphoreSlim _thumbnailRequests = new(64, 64);

    /// <param name="eligibleRoots">Currently eligible configured roots; null disables playback resolution.</param>
    /// <param name="hold">Verified handle hold (production: <see cref="MediaSource.HoldVerifiedPaths"/>).</param>
    public LibraryPageService(Func<CancellationToken, Task<LibrarySnapshot>> load, Func<long> currentStamp,
        Func<ClipItem, object?> stamp, SessionMediaRegistry registry,
        Func<IReadOnlyList<string>?>? eligibleRoots = null,
        Func<IReadOnlyList<MediaSource>, CancellationToken, (string[] Paths, IDisposable Reads)>? hold = null,
        Func<string, CancellationToken, Task<MediaInfo>>? probe = null,
        Func<string, bool>? isEligible = null, bool thumbnails = false,
        Func<string[]?, CancellationToken, GalleryRetry?, Task>? reconcileFiles = null,Func<string[]>? directoryExclusions=null,
        Func<string>? sourcePolicy=null)
    {
        _load = load;
        _currentStamp = currentStamp;
        _sourcePolicy = sourcePolicy;
        _stamp = stamp;
        Registry = registry;
        _eligibleRoots = eligibleRoots;
        _directoryExclusions=directoryExclusions;
        _hold = hold ?? ((sources, token) => MediaSource.HoldVerifiedPaths(sources, token));
        _probe = probe;
        _isEligible = isEligible;
        _thumbnails = thumbnails;
        _reconcileFiles = reconcileFiles;
    }

    /// <summary>
    /// Resolves a current-session media id for native playback. Revalidates
    /// that the id is still in the current index snapshot and under a currently
    /// eligible root, that the bound source is a verified <see cref="MediaSource"/>
    /// captured at issue, and holds verified read handles (exact FileStamp,
    /// no reparse, no Moments) whose ownership passes to the player. The
    /// returned input is a stable volume path that never reaches the page.
    /// </summary>
    public Task<PlaybackSource> OpenPlaybackAsync(string id, CancellationToken token) =>
        OpenPlaybackAsync(id, token, null);

    // Opening Watch cancels the gallery query. Keep the displayed index usable for
    // playback so that the first click doesn't restart a full disk reconciliation.
    // Never seed the main cache, which must still discover new and missing files.
    internal void RememberStartupGallery(LibrarySnapshot snapshot, long epoch)
    {
        if (snapshot.Clips is { Count: > 0 } && epoch == StorageEpoch && Volatile.Read(ref _cached) == null)
            _startup = new(snapshot, epoch);
    }

    internal async Task<PlaybackSource> OpenPlaybackAsync(string id, CancellationToken token, WatchInspection? inspection)
    {
        if (!Registry.TryGetBinding(id, out string path, out object bound))
            throw new BridgeException(BridgeError.NotFound());
        var snapshot = await SnapshotAsync(token, inspection);
        if (snapshot.Clips is not { } clips)
            throw new BridgeException(BridgeError.Unavailable("The library index is unavailable."));
        if (!clips.Any(clip => string.Equals(clip.Path, path, StringComparison.OrdinalIgnoreCase)))
            throw new BridgeException(BridgeError.NotFound());
        if (bound is not MediaSource source || !SamePath(source.Path, path))
            return PlaybackSource.Unavailable(PlaybackStateDto.UnsupportedSource);
        if (_eligibleRoots?.Invoke() is not { Count: > 0 } roots || !IsUnderRoot(source.Path, roots) ||
            ClipLibrary.IsMomentsPath(source.Path) || (_isEligible != null && !_isEligible(source.Path)))
            throw new BridgeException(BridgeError.NotFound());
        if (Muninn.Recording.SharedReplayManifest.IsManifest(source.Path))
            return await OpenSharedPlaybackAsync(id, source, token);
        token.ThrowIfCancellationRequested();
        IDisposable? held = null;
        try
        {
            var (paths, reads) = await Task.Run(() => _hold([source], token), token);
            held = reads;
            if (paths.Length != 1 || string.IsNullOrEmpty(paths[0]))
                return PlaybackSource.Unavailable(PlaybackStateDto.Unavailable);
            // Probe the same pinned local-volume file that mpv will open.
            // Keep the verified handles alive through the probe and native load.
            PlaybackAudioPlan? audio = null;
            MediaInfo? probed = null;
            if (_probe != null)
            {
                if (source.Stamp.Identity == null || !_audioPlans.TryGetValue(source, out audio))
                {
                    using var probeTiming = Log.Begin(DiagnosticCategory.Editor, "Web playback probe");
                    var media = await _probe(paths[0], token);
                    probed = media;
                    audio = PlaybackAudioPlan.FromMedia(media);
                    if (audio == null)
                        return PlaybackSource.Unavailable(PlaybackStateDto.UnsupportedSource);
                    token.ThrowIfCancellationRequested();
                    if (source.Stamp.Identity != null)
                    {
                        if (_audioPlans.Count >= 256) _audioPlans.Clear();
                        _audioPlans.TryAdd(source, audio);
                    }
                    probeTiming?.Complete();
                }
                else Log.Event(DiagnosticCategory.Editor, "Web playback verified metadata cache hit");
            }
            token.ThrowIfCancellationRequested();
            if ((_isEligible != null && !_isEligible(source.Path)) ||
                !Registry.TryGetBinding(id, out string currentPath, out object current) ||
                !SamePath(currentPath, path) || !Equals(bound, current))
                throw new BridgeException(BridgeError.NotFound());
            var result = new PlaybackSource(paths[0], held, null, audio);
            if (probed != null) inspection?.Supply(this, id, source, probed);
            held = null;
            return result;
        }
        catch (Exception ex) when (ex is ExportException or IOException or UnauthorizedAccessException
            or InvalidOperationException or System.Text.Json.JsonException)
        {
            // Changed, linked or unreadable: no message or path reaches the page.
            return PlaybackSource.Unavailable(PlaybackStateDto.Unavailable);
        }
        finally { held?.Dispose(); }
    }

    private async Task<PlaybackSource> OpenSharedPlaybackAsync(string id, MediaSource source, CancellationToken token)
    {
        if (_probe == null || source.Stamp.Identity == null)
            return PlaybackSource.Unavailable(PlaybackStateDto.UnsupportedSource);
        IDisposable? manifestRead = null;
        IDisposable? sourceReads = null;
        try
        {
            var read = await Task.Run(source.OpenVerified, token);
            manifestRead = read;
            var manifest = Muninn.Recording.SharedReplayManifest.Read(source.Path);
            var sources = manifest.ResolveSources(source.Path, AppSettings.Current);
            bool Allowed() => CanEditPath(source.Path) &&
                _eligibleRoots?.Invoke() is { Count: > 0 } roots &&
                sources.All(s => IsUnderRoot(s.Path, roots) && !ClipLibrary.IsMomentsPath(s.Path));
            if (!Allowed()) return PlaybackSource.Unavailable(PlaybackStateDto.Unavailable);
            var opened = await Task.Run(() => manifest.OpenResolvedMpvEdl(source, sources, token), token);
            sourceReads = opened.Sources;
            PlaybackAudioPlan? audio = null;
            string[]? shape = null;
            foreach (string path in opened.Paths.Distinct(StringComparer.OrdinalIgnoreCase))
            {
                token.ThrowIfCancellationRequested();
                var media = await _probe(path, token);
                var next = PlaybackAudioPlan.FromMedia(media);
                var nextShape = media.Audio.Select(a => $"{a.Ordinal}:{a.Index}:{a.Channels}:{a.Title}:{a.Codec}").ToArray();
                if (next == null || media.Video == null || (audio != null &&
                    (!audio.Ids.SequenceEqual(next.Ids) || audio.MixId != next.MixId || !shape!.SequenceEqual(nextShape))))
                    return PlaybackSource.Unavailable(PlaybackStateDto.UnsupportedSource);
                if (audio != null && (audio.Width != next.Width || audio.Height != next.Height))
                    next = next with { Width = 0, Height = 0 };
                // The EDL owns its logical duration; do not inherit a physical segment endpoint correction.
                audio = next with { TimelineDurationOverride = null };
                shape = nextShape;
            }
            token.ThrowIfCancellationRequested();
            if (!Allowed() || !Registry.TryGetBinding(id, out var pathNow, out var bindingNow) ||
                !SamePath(source.Path, pathNow) || !Equals(source, bindingNow))
                throw new BridgeException(BridgeError.NotFound());
            var result = new PlaybackSource(opened.Input, new SharedPlaybackReads(sourceReads, manifestRead), null, audio);
            sourceReads = null;
            manifestRead = null;
            return result;
        }
        catch (Exception ex) when (ex is ExportException or IOException or UnauthorizedAccessException or
            InvalidOperationException or System.Text.Json.JsonException)
        {
            return PlaybackSource.Unavailable(PlaybackStateDto.Unavailable);
        }
        finally
        {
            sourceReads?.Dispose();
            manifestRead?.Dispose();
        }
    }

    private sealed class SharedPlaybackReads(IDisposable sources, IDisposable manifest) : IDisposable
    {
        public void Dispose()
        {
            try { sources.Dispose(); }
            finally { manifest.Dispose(); }
        }
    }

    internal bool CanUseSharedSources(IReadOnlyList<MediaSource> sources) =>
        _eligibleRoots?.Invoke() is { Count: > 0 } roots &&
        sources.All(s => s.Stamp.Identity != null && IsUnderRoot(s.Path, roots) && !ClipLibrary.IsMomentsPath(s.Path));

    // Native file picker may resolve only an existing eligible indexed row.
    internal async Task<ClipDto?> FindIndexedFileAsync(string path,CancellationToken token)
    {
        if(!CanEditPath(path))return null;
        var snapshot=await SnapshotAsync(token);
        var clip=snapshot.Clips?.FirstOrDefault(c=>SamePath(c.Path,path));
        if(clip==null||Map(clip) is not {} dto)return null;
        var (source,_)=await ResolveEditAsync(dto.Id,token);
        using var verified=source.OpenVerified();
        return dto;
    }

    internal bool CanEditPath(string path) =>
        _eligibleRoots?.Invoke() is { Count: > 0 } roots && IsUnderRoot(path, roots) &&
        !ClipLibrary.IsMomentsPath(path) && (_isEligible?.Invoke(path) ?? true);

    internal async Task<(MediaSource Source, ClipDetails Details)> ResolveEditAsync(string id, CancellationToken token,
        WatchInspection? inspection = null)
    {
        if (!Registry.TryGetBinding(id, out string path, out object bound) || bound is not MediaSource source ||
            source.Stamp.Identity == null || !SamePath(path, source.Path) || !CanEditPath(path))
            throw new BridgeException(BridgeError.Unavailable("The selected source is not available for editing."));
        var snapshot = await SnapshotAsync(token, inspection);
        var clip = snapshot.Clips?.FirstOrDefault(c => SamePath(c.Path, path));
        if (clip == null || !Registry.TryGetBinding(id, out string current, out object latest) ||
            !SamePath(path, current) || !Equals(bound, latest)) throw new BridgeException(BridgeError.NotFound());
        return (source, clip.Details);
    }

    private static bool SamePath(string a, string b)
    {
        try { return string.Equals(Path.GetFullPath(a), Path.GetFullPath(b), StringComparison.OrdinalIgnoreCase); }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException) { return false; }
    }

    internal static bool IsUnderRoot(string path, IReadOnlyList<string> roots)
    {
        string full;
        try { full = Path.GetFullPath(path); }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException) { return false; }
        foreach (string root in roots)
        {
            if (string.IsNullOrEmpty(root)) continue;
            string prefix;
            try { prefix = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root)) + Path.DirectorySeparatorChar; }
            catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException) { continue; }
            if (full.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) return true;
        }
        return false;
    }

    public SessionMediaRegistry Registry { get; }
    internal bool ThumbnailsAvailable => _thumbnails;

    // Volume and root checks can themselves involve a sleeping HDD. Keep them
    // off the dispatcher and, for native callers, outside the presentation slots.
    internal Task WaitForGalleryPreviewAdmissionAsync(string id, CancellationToken token) =>
        Task.Run(async () =>
        {
            token.ThrowIfCancellationRequested();
            if (!Registry.TryGetBinding(id, out string path, out _) ||
                _eligibleRoots?.Invoke() is not { Count: > 0 } roots || !IsUnderRoot(path, roots) ||
                ClipLibrary.IsMomentsPath(path)) return;
            await ReplayDiskAdmission.Current.WaitForBackgroundAsync(Path.GetDirectoryName(path)!,
                "gallery preview", token, deferUntilIdle: true).ConfigureAwait(false);
        }, token);

    internal readonly record struct ThumbnailKey(string Id, MediaSource Source, int Width,
        int Decode, int? Sample, double? Duration, string? Backing, string? Policy);
    private readonly ThumbnailFlights<ThumbnailKey, byte[]?> encodedThumbnails = new();

    internal Task<byte[]?> ThumbnailAsync(string id, int width, CancellationToken token, int? sample = null,
        bool waitForSave = true) => ThumbnailAsync(id, width, token, sample, waitForSave, 0, encodedThumbnails, static bytes => bytes);

    internal async Task<T?> ThumbnailAsync<T>(string id, int width, CancellationToken token, int? sample,
        bool waitForSave, int decode, ThumbnailFlights<ThumbnailKey, T?> flights,
        Func<byte[], T> project, ThumbnailReadLeases? leases = null) where T : class
    {
        using var owned = leases == null ? new ThumbnailReadLeases() : null;
        var holds = leases ?? owned!;
        token.ThrowIfCancellationRequested();
        if (!_thumbnails || !WebThumbnailRoute.IsWidth(width) || sample is < 0 or >= WebThumbnailRoute.FilmstripFrames || !_thumbnailRequests.Wait(0)) return null;
        holds.Add(() => _thumbnailRequests.Release());
        double? fraction = sample is int frame ? (frame + .5) / WebThumbnailRoute.FilmstripFrames : null;
        try
        {
            if (!Registry.TryGetBinding(id, out string path, out object bound) ||
                bound is not MediaSource source || source.Stamp.Identity == null || !SamePath(source.Path, path)) return null;
            // Keep disk admission before verified file leases and decoding.
            if (waitForSave) await WaitForGalleryPreviewAdmissionAsync(id, token).ConfigureAwait(false);
            var policy = _sourcePolicy?.Invoke();
            var snapshot = await SnapshotAsync(token).ConfigureAwait(false);
            var clip = snapshot.Clips?.FirstOrDefault(c => SamePath(c.Path, path));
            if (clip == null) return null;
            long diagnosticQueuedAt = System.Diagnostics.Stopwatch.GetTimestamp();
            return await Task.Run(async () =>
            {
                if (_eligibleRoots?.Invoke() is not { Count: > 0 } roots || !IsUnderRoot(path, roots) ||
                    ClipLibrary.IsMomentsPath(path) || (_isEligible != null && !_isEligible(path))) return null;
                using var timing = Log.Begin(DiagnosticCategory.Library, "Web thumbnail");
                timing?.ExecutionStarted(sample == null ? "gallery-thumbnail" : "filmstrip-thumbnail",
                    System.Diagnostics.Stopwatch.GetElapsedTime(diagnosticQueuedAt).TotalMilliseconds);
                timing?.Unavailable();
                try
                {
                var held = _hold([source], token);
                holds.Add(held.Reads.Dispose);
                if (held.Paths.Length != 1 || string.IsNullOrEmpty(held.Paths[0])) return null;

                MediaSource[] sources = [];
                MediaSource[] inputs = [source];
                double? duration = clip.Duration;
                string? backing = null;
                Func<double, (string Input, double Seek)> input = seek => (held.Paths[0], seek);
                if (Muninn.Recording.SharedReplayManifest.IsManifest(path))
                {
                    var manifest = Muninn.Recording.SharedReplayManifest.Read(held.Paths[0]);
                    sources = manifest.ResolveSources(path, AppSettings.Current).ToArray();
                    if (sources.Any(s => s.Stamp.Identity == null || !IsUnderRoot(s.Path, roots) || ClipLibrary.IsMomentsPath(s.Path))) return null;
                    var verified = _hold(sources, token);
                    holds.Add(verified.Reads.Dispose);
                    if (verified.Paths.Length != sources.Length || verified.Paths.Any(string.IsNullOrEmpty)) return null;
                    inputs = [source, .. sources];
                    duration = manifest.Duration;
                    backing = System.Text.Json.JsonSerializer.Serialize(sources);
                    input = seek => ThumbnailCache.SharedThumbnailInput(manifest, verified.Paths, seek);
                }

                bool Current() => Registry.TryGetBinding(id, out string currentPath, out object current) &&
                    SamePath(path, currentPath) && Equals(bound, current) && policy == _sourcePolicy?.Invoke() &&
                    _eligibleRoots?.Invoke() is { Count: > 0 } liveRoots && IsUnderRoot(path, liveRoots) &&
                    sources.All(s => IsUnderRoot(s.Path, liveRoots)) && (_isEligible == null || _isEligible(path));
                if (!Current()) return null;
                var key = new ThumbnailKey(id, source, width, decode, sample, duration, backing, policy);
                var result = await flights.JoinAsync(key, holds, async producerToken =>
                {
                    if (!Current()) return null;
                    double? seekDuration = duration;
                    if (backing == null && fraction != null && seekDuration is not > 0 && _probe != null)
                        seekDuration = (await _probe(held.Paths[0], producerToken).ConfigureAwait(false)).Duration;
                    var bytes = await ThumbnailCache.GetVerifiedAsync(inputs, seekDuration, width, input, producerToken, fraction).ConfigureAwait(false);
                    producerToken.ThrowIfCancellationRequested();
                    if (bytes == null || !Current()) return null;
                    return project(bytes);
                }, token).ConfigureAwait(false);
                token.ThrowIfCancellationRequested();
                if (!Current()) return null;
                if (result != null) timing?.Complete();
                return result;
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested) { timing?.Cancel(); throw; }
                catch (OperationCanceledException) { timing?.Cancel(expected: false); throw; }
                catch (Exception ex) { timing?.Fail(ex.HResult); throw; }
            }, token).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ExportException or
            InvalidDataException or System.Text.Json.JsonException or InvalidOperationException)
        {
            return null;
        }
    }

    /// <summary>Total and availability from the authoritative index (cached until invalidated).</summary>
    public async Task<LibrarySummaryDto> SummaryAsync(CancellationToken token)
    {
        var snapshot = await SnapshotAsync(token);
        if (snapshot.Clips is not { } clips) return new(0, false);
        return await Task.Run(() =>
        {
            token.ThrowIfCancellationRequested();
            var now=DateTime.UtcNow;
            var roots=_eligibleRoots?.Invoke()??[];
            var disk=NativeDiskOrganization.BuildWithDiscovery(clips,roots,token,_directoryExclusions?.Invoke(),utcNow:now);
            return new LibrarySummaryDto(clips.Count, true)
            {
                Favorites = clips.Count(c => c.IsFavorite),
                Combined = clips.Count(c => c.IsCombined),
                IndexedBytes = clips.Sum(c => c.Size),
                NewBadgeIds = clips.Where(c => LibraryNewBadgePolicy.IsNew(c.FileCreatedAt,c.NewSeen,now))
                    .Select(c=>c.Details.IndexId).OfType<Guid>().Distinct().ToArray(),
                Games = Facets(clips.Select(c => c.Folder)),
                Tags = Facets(clips.SelectMany(c => c.Details.Tags.Distinct(StringComparer.OrdinalIgnoreCase))),
                Folders = FolderFacets(clips, snapshot.Collections),
                ReferenceCollections = ReferenceFacets(clips,snapshot.References),
                NativeGames = NativeGameFacets(clips,snapshot.Collections,now),
                NativeTags = NativeTagFacets(clips),
                NativeDiskFolders = disk.Folders,
                NativeDiskDiscoveryLimited=disk.Limited,
                NativeDiskDiscoveryUnavailable=disk.Unavailable,
                NativeUnfolderedGames=NativeGameFacets(clips.Where(c=>NativeDiskOrganization.IsUnfoldered(c,roots)).ToArray(),snapshot.Collections,now),
                NativeGlobalFolders = FolderFacets(clips,(snapshot.Collections??clips.Select(c=>c.Details.Collection).OfType<LibraryCollection>().DistinctBy(c=>c.Id).ToArray()).Where(c=>c.GameId==null).ToArray())
            };
        }, token);
    }

    // Bounded transport; counts cover the index, not the displayed page.
    private static LibraryFacetDto[] Facets(IEnumerable<string> names) => names
        .Where(n => n.Length is > 0 and <= 256 && !n.Any(char.IsControl))
        .GroupBy(n => n, StringComparer.OrdinalIgnoreCase)
        .OrderByDescending(g => g.Count()).ThenBy(g => g.Key, StringComparer.OrdinalIgnoreCase)
        .Take(200).Select(g => new LibraryFacetDto(g.Key, g.Count())).ToArray();

    private static NativeTagFacet[] NativeTagFacets(IEnumerable<ClipItem> clips)=>
        clips.SelectMany(c=>c.Details.TagDefinitions.Where(t=>t.AppliesTo(c.Details.GameId)).DistinctBy(t=>t.Id))
            .GroupBy(t=>t.Id).Select(g=>new NativeTagFacet(g.Key,g.First().Name,g.Count(),g.First().GameId))
            .OrderBy(t=>t.Name,StringComparer.OrdinalIgnoreCase).ThenBy(t=>t.Id).ToArray();

    private static NativeGameFacet[] NativeGameFacets(IReadOnlyList<ClipItem> clips,LibraryCollection[]? definitions,DateTime now)
    {
        var folders=definitions??clips.Select(c=>c.Details.Collection).OfType<LibraryCollection>().DistinctBy(c=>c.Id).ToArray();
        // Known games group by catalog identity, never their mutable display name.
        // Unassociated legacy recordings group by name without absorbing known IDs.
        var known=clips.Where(c=>c.Details.GameId!=null).GroupBy(c=>c.Details.GameId!,StringComparer.Ordinal)
            .Select(g=>Build(g.Key,g.OrderByDescending(c=>c.Created).First().Folder,g.ToArray()));
        var legacy=clips.Where(c=>c.Details.GameId==null).GroupBy(c=>c.Folder,StringComparer.OrdinalIgnoreCase)
            .Select(g=>Build(null,g.Key,g.ToArray()));
        return known.Concat(legacy).OrderBy(g=>g.Name,StringComparer.OrdinalIgnoreCase)
            .ThenBy(g=>g.GameId,StringComparer.Ordinal).ToArray();

        NativeGameFacet Build(string? game,string name,ClipItem[] members)
        {
            var scoped=folders.Where(f=>game!=null&&f.GameId==game).ToArray();
            // Legacy global folders can be used by any game, but remain in the
            // global folder section rather than misleadingly becoming local definitions.
            return new(game,name,members.Length,members.Count(c=>c.Details.Collection==null),
                FolderFacets(members,scoped),NativeTagFacets(members).Where(t=>t.GameId!=null).ToArray())
            {
                EarliestClip=members.Min(c=>c.Details.CapturedAt),
                LatestClip=members.Max(c=>c.Details.CapturedAt),
                NewIds=members.Where(c=>LibraryNewBadgePolicy.IsNew(c.FileCreatedAt,c.NewSeen,now))
                    .Select(c=>c.Details.IndexId).OfType<Guid>().Distinct().ToArray()
            };
        }
    }

    private static LibraryFolderDto[] ReferenceFacets(IReadOnlyList<ClipItem> clips,LibraryReferenceCollection[]? definitions)
    {
        var counts=clips.SelectMany(c=>c.ReferenceCollectionIds.Distinct()).GroupBy(id=>id).ToDictionary(g=>g.Key,g=>g.Count());
        return (definitions??[]).Select(c=>new LibraryFolderDto(c.Id.ToString("D"),c.Name,counts.GetValueOrDefault(c.Id),null))
            .OrderBy(c=>c.Name,StringComparer.OrdinalIgnoreCase).ThenBy(c=>c.Id).ToArray();
    }

    private static LibraryFolderDto[] FolderFacets(IReadOnlyList<ClipItem> clips, LibraryCollection[]? definitions)
    {
        var assigned = clips.Where(c => c.Details.Collection != null)
            .GroupBy(c => c.Details.Collection!.Id).ToDictionary(g => g.Key, g => g.ToArray());
        return (definitions ?? assigned.Values.Select(g => g[0].Details.Collection!).ToArray())
            .Where(c => c.Id != Guid.Empty && ClipDetails.IsValidTag(c.Name))
            .Select(c =>
            {
                assigned.TryGetValue(c.Id, out var members);
                return new LibraryFolderDto(c.Id.ToString("D"), c.Name, members?.Length ?? 0,
                    c.GameId == null ? null : members?.FirstOrDefault()?.Folder ?? "Game-specific");
            })
            .OrderBy(c => c.Name, StringComparer.OrdinalIgnoreCase).ThenBy(c => c.Game).ThenBy(c => c.Id)
            .Take(200).ToArray();
    }

    public void Invalidate(){Interlocked.Increment(ref _storageEpoch);_startup=null;Volatile.Write(ref _cached,null);}

    // The footer consumes only the already-published index snapshot; never initiates a scan.
    internal (string[] Paths,bool Truncated)? CachedStoragePaths(int limit)
    {
        long epoch=StorageEpoch;
        var cached=Volatile.Read(ref _cached);
        if(cached?.Clips is not {} clips||cached.Stamp!=_currentStamp()||cached.SourcePolicy!=_sourcePolicy?.Invoke()||
            Interlocked.Read(ref _storageSnapshotEpoch)!=epoch)return null;
        var paths=clips.Take(limit).Select(c=>c.Path).ToArray();
        return epoch==StorageEpoch&&ReferenceEquals(cached,Volatile.Read(ref _cached))&&cached.Stamp==_currentStamp()&&cached.SourcePolicy==_sourcePolicy?.Invoke()
            ?(paths,clips.Count>limit):null;
    }

    // Explicit user reload differs from annotation/publication invalidation.
    // Serialize with snapshot loading and retain stable IDs for unchanged media.
    internal Task RefreshFromDiskAsync(CancellationToken token) => RefreshFromDiskAsync(null, token);

    internal async Task RefreshFromDiskAsync(string[]? changedDirectories, CancellationToken token, GalleryRetry? retry = null)
    {
        if (_reconcileFiles == null) throw new InvalidOperationException("Filesystem refresh is unavailable.");
        await _gate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            Invalidate();
            await _reconcileFiles(changedDirectories, token, retry).ConfigureAwait(false);
        }
        finally { Invalidate(); _gate.Release(); }
    }

    public async Task<LibraryPageDto> PageAsync(LibraryPageQuery query, long revision, CancellationToken token)
    {
        var snapshot = await SnapshotAsync(token);
        if (snapshot.Clips is not { } clips)
            throw new BridgeException(BridgeError.Unavailable("The library index is unavailable."));

        return await Task.Run(() => ProjectPage(clips, query, revision, token), token);
    }

    private IEnumerable<ClipItem> BaseGroup(IEnumerable<ClipItem> matching, LibraryPageQuery query,
        IReadOnlyList<string>? capturedRoots=null)
    {
        // Snapshot the source policy once for this projection, not once per
        // clip. Map/verified playback retain their separate live safety checks.
        var roots=capturedRoots??(query.Filter is "unfoldered-game-id" or "unfoldered-legacy" or "disk-folder" or "physical-folder"
            ?(_eligibleRoots?.Invoke()??[]).ToArray():[]);
        return query.Filter switch
        {
            "combined" => matching.Where(clip => clip.IsCombined),
            "game" => matching.Where(clip => string.Equals(clip.Folder, query.FilterValue, StringComparison.OrdinalIgnoreCase)),
            "game-id" when Muninn.Discovery.GameRecordingPolicy.IsId(query.FilterValue,256) =>
                matching.Where(clip => string.Equals(clip.Details.GameId,query.FilterValue,StringComparison.Ordinal)),
            "game-id" => matching.Where(_=>false),
            "unfoldered-game-id" => matching.Where(c=>c.Details.GameId==query.FilterValue&&NativeDiskOrganization.IsUnfoldered(c,roots)),
            "unfoldered-legacy" => matching.Where(c=>c.Details.GameId==null&&string.Equals(c.Folder,query.FilterValue,StringComparison.OrdinalIgnoreCase)&&NativeDiskOrganization.IsUnfoldered(c,roots)),
            "disk-folder" => NativeDiskOrganization.Select(matching,roots,query.FilterValue),
            "physical-folder" => NativeDiskOrganization.Select(matching, roots,
                query.FilterValue, includeSourceRoot: false),
            "game-legacy" => matching.Where(c=>c.Details.GameId==null&&string.Equals(c.Folder,query.FilterValue,StringComparison.OrdinalIgnoreCase)),
            "game-root" => matching.Where(c=>c.Details.GameId==query.FilterValue&&c.Details.Collection==null),
            "legacy-root" => matching.Where(c=>c.Details.GameId==null&&c.Details.Collection==null&&string.Equals(c.Folder,query.FilterValue,StringComparison.OrdinalIgnoreCase)),
            "tag" => matching.Where(clip => clip.Details.Tags.Contains(query.FilterValue, StringComparer.OrdinalIgnoreCase)),
            "tag-definition" when long.TryParse(query.FilterValue,System.Globalization.NumberStyles.None,
                System.Globalization.CultureInfo.InvariantCulture,out var tagDefinitionId)&&tagDefinitionId>0 =>
                matching.Where(clip => clip.Details.TagDefinitions.Any(definition=>
                    definition.Id==tagDefinitionId&&definition.AppliesTo(clip.Details.GameId))),
            "tag-definition" => matching.Where(_=>false),
            "reference" => matching.Where(clip => Guid.TryParseExact(query.FilterValue,"D",out var referenceId)&&clip.ReferenceCollectionIds.Contains(referenceId)),
            "folder" => matching.Where(clip => Guid.TryParseExact(query.FilterValue, "D", out var id) && clip.Details.Collection?.Id == id),
            _ => matching
        };
    }

    internal async Task<string[]> NativeTagGameScopesAsync(LibraryPageQuery query, CancellationToken token)
    {
        var snapshot = await SnapshotAsync(token).ConfigureAwait(false);
        if (snapshot.Clips is not { } clips)
            throw new BridgeException(BridgeError.Unavailable("The library index is unavailable."));
        return await Task.Run(() =>
        {
            var ids = new HashSet<string>(StringComparer.Ordinal);
            foreach (var clip in BaseGroup(clips, query))
            {
                token.ThrowIfCancellationRequested();
                if (clip.Details.GameId is { } id) ids.Add(id);
            }
            return ids.Order(StringComparer.Ordinal).ToArray();
        }, token).ConfigureAwait(false);
    }

    /// <summary>Opaque cards for exact indexed paths, for presentation only. Unknown paths are omitted.</summary>
    internal async Task<(string Path,ClipDto Card)[]> CardsForPathsAsync(IReadOnlyCollection<string> paths,CancellationToken token)
    {
        var snapshot=await SnapshotAsync(token).ConfigureAwait(false);
        if(snapshot.Clips is not {} clips)return [];
        var wanted=new HashSet<string>(paths,StringComparer.OrdinalIgnoreCase);
        return await Task.Run(()=>clips.Where(c=>wanted.Contains(c.Path)).Select(c=>(c.Path,Card:Map(c)))
            .Where(c=>c.Card!=null).Select(c=>(c.Path,c.Card!)).ToArray(),token).ConfigureAwait(false);
    }

    internal async Task<NativeGalleryWindow> NativeWindowAsync(LibraryPageQuery query, int requested,
        NativeGalleryWindow? previous,CancellationToken token)
    {
        if (query.Offset!=0 || requested<1) throw new ArgumentException("Invalid native Gallery window.");
        var snapshot=await SnapshotAsync(token).ConfigureAwait(false);
        if(snapshot.Clips is not {} clips)throw new BridgeException(BridgeError.Unavailable("The library index is unavailable."));
        string[] roots=(_eligibleRoots?.Invoke()??[]).ToArray();
        return await Task.Run(()=>{
            bool reuse=previous!=null&&previous.Matches(snapshot,query,roots)&&previous.Scanned<=requested;
            var ordered=reuse?previous!.Ordered:OrderPage(clips,query,token,roots);
            int end=Math.Min(requested,ordered.Length);
            int start=reuse?previous!.Scanned:0;
            var items=reuse?new List<ClipDto>(previous!.Items):new List<ClipDto>();
            for(int i=start;i<end;i++)
            {
                token.ThrowIfCancellationRequested();
                if(Map(ordered[i]) is {} dto)items.Add(dto);
            }
            return new NativeGalleryWindow(snapshot,query,roots,ordered,end,[..items])
            {
                Dates=reuse?previous!.Dates:NativeGalleryWindow.DateStops(ordered)
            };
        },token).ConfigureAwait(false);
    }

    // Tag previews need a count, never a sorted page or new media handles.
    internal async Task<int> NativeMatchCountAsync(LibraryPageQuery query,CancellationToken token)
    {
        var snapshot=await SnapshotAsync(token).ConfigureAwait(false);
        if(snapshot.Clips is not {} clips)throw new BridgeException(BridgeError.Unavailable("The library index is unavailable."));
        return await Task.Run(()=>{
            int count=0;
            foreach(var _ in MatchingClips(clips,query,null))
            {
                token.ThrowIfCancellationRequested();
                count++;
            }
            token.ThrowIfCancellationRequested();
            return count;
        },token).ConfigureAwait(false);
    }

    private IEnumerable<ClipItem> MatchingClips(IReadOnlyList<ClipItem> clips, LibraryPageQuery query,
        IReadOnlyList<string>? capturedRoots)
    {
        var matching = BaseGroup(clips, query,capturedRoots);
        if (query.Favorite) matching = matching.Where(clip => clip.IsFavorite);
        if (query.NativeTagFilter is { } tags)
            matching = matching.Where(clip => tags.MatchesTags(clip.Details));
        if (query.Query.Length > 0) matching = matching.Where(clip => Matches(clip, query.Query));
        return matching;
    }

    private ClipItem[] OrderPage(IReadOnlyList<ClipItem> clips, LibraryPageQuery query, CancellationToken token,
        IReadOnlyList<string>? capturedRoots=null)
    {
        var matching=MatchingClips(clips,query,capturedRoots);
        // Match SQLite's canonical N-format identity order. The opaque media
        // handle changes on remux; the indexed clip ID does not. Unindexed
        // compatibility fixtures have no catalog ID: hash their path as an
        // identity fallback only, never as a timestamp.
        static string Identity(ClipItem clip) => clip.Details.IndexId?.ToString("N") ??
            Convert.ToHexString(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(clip.Path.ToUpperInvariant())));
        // A saved replay is ordered by its captured endpoint, not its first
        // keyframe. A longer overlapping replay may start earlier yet end later.
        // Keep original capture-day grouping and a stable identity for exact ties.
        static long Endpoint(ClipItem clip)
        {
            long start = clip.Details.CapturedAt.UtcTicks;
            return clip.Details.RecordingSessionId != null && clip.Duration is > 0 and <= 86400 and var seconds
                ? Math.Min(DateTimeOffset.MaxValue.UtcTicks, start + TimeSpan.FromSeconds(seconds).Ticks)
                : start;
        }
        var ordered = query.Newest
            ? matching.OrderByDescending(clip => clip.Details.CapturedAt.LocalDateTime.Date).ThenByDescending(Endpoint).ThenByDescending(Identity, StringComparer.Ordinal)
            : matching.OrderBy(clip => clip.Details.CapturedAt.LocalDateTime.Date).ThenBy(Endpoint).ThenBy(Identity, StringComparer.Ordinal);
        var list = ordered.ToArray();
        token.ThrowIfCancellationRequested();
        return list;
    }

    private LibraryPageDto ProjectPage(IReadOnlyList<ClipItem> clips,LibraryPageQuery query,long revision,CancellationToken token)
    {
        var list=OrderPage(clips,query,token);
        var items = new List<ClipDto>(Math.Min(query.Limit, Math.Max(0, list.Length - query.Offset)));
        foreach (var clip in list.Skip(query.Offset).Take(query.Limit))
        {
            token.ThrowIfCancellationRequested();
            if (Map(clip) is { } dto) items.Add(dto);
        }
        return new(revision, list.Length, [.. items]);
    }

    internal async Task<LibraryGameStatistics> GameStatisticsAsync(string game,AppSettings settings,bool byGameId,CancellationToken token,bool legacyOnly=false)
    {
        var snapshot=await SnapshotAsync(token).ConfigureAwait(false);
        if(snapshot.Clips is not {} clips)throw new IOException("Library index unavailable.");
        return await Task.Run(()=>LibraryGameStatistics.Measure(game,clips,settings,CanEditPath,DateTime.Today,token,byGameId:byGameId,legacyOnly:legacyOnly),token).ConfigureAwait(false);
    }

    internal async Task<LibraryGameStatistics> DiskFolderStatisticsAsync(string id,string kind,AppSettings settings,CancellationToken token)
    {
        if(kind is not ("disk-folder" or "physical-folder"))throw new ArgumentException("Invalid physical folder scope.");
        var snapshot=await SnapshotAsync(token).ConfigureAwait(false);
        if(snapshot.Clips is not {} clips)throw new IOException("Library index unavailable.");
        var roots=(_eligibleRoots?.Invoke()??[]).ToArray();
        return await Task.Run(()=>{
            var members=NativeDiskOrganization.Select(clips,roots,id,includeSourceRoot:kind=="disk-folder").ToArray();
            token.ThrowIfCancellationRequested();
            return LibraryGameStatistics.MeasureMembers(id,members,settings,CanEditPath,DateTime.Today,token) with {FolderKind=kind};
        },token).ConfigureAwait(false);
    }

    internal async Task<string[]> StoragePathsAsync(CancellationToken token)
    {
        var snapshot=await SnapshotAsync(token).ConfigureAwait(false);
        if(snapshot.Clips is not {} clips)throw new IOException("Library index unavailable.");
        return await Task.Run(()=>clips.Select(c=>c.Path).Where(CanEditPath).ToArray(),token).ConfigureAwait(false);
    }

    private async Task<LibrarySnapshot> SnapshotAsync(CancellationToken token, WatchInspection? inspection = null)
    {
        token.ThrowIfCancellationRequested();
        var cached = Volatile.Read(ref _cached);
        bool MatchesIndex(LibrarySnapshot? snapshot) => snapshot != null &&
            snapshot.Stamp == _currentStamp() && snapshot.SourcePolicy == _sourcePolicy?.Invoke();
        bool Current(LibrarySnapshot? snapshot) => MatchesIndex(snapshot) &&
            Interlocked.Read(ref _storageSnapshotEpoch)==StorageEpoch;
        if (Current(cached)) return cached!;
        if (inspection != null && cached == null && _startup is { } startup &&
            MatchesIndex(startup.Snapshot) && startup.Epoch == StorageEpoch && ReferenceEquals(_startup, startup))
            return startup.Snapshot;
        await _gate.WaitAsync(token);
        try
        {
            cached = Volatile.Read(ref _cached);
            if (Current(cached)) return cached!;
            long epoch=StorageEpoch;
            string? policy=_sourcePolicy?.Invoke();
            var loaded = (await _load(token)) with { SourcePolicy=policy };
            if(policy!=_sourcePolicy?.Invoke())
                throw new LibraryConflictException("Library sources changed. Refresh and try again.");
            if(epoch==StorageEpoch){Volatile.Write(ref _cached,loaded);Interlocked.Exchange(ref _storageSnapshotEpoch,epoch);_startup=null;}
            return loaded;
        }
        finally { _gate.Release(); }
    }

    private static bool Matches(ClipItem clip, string text) =>
        clip.Title.Contains(text, StringComparison.CurrentCultureIgnoreCase) ||
        clip.Folder.Contains(text, StringComparison.CurrentCultureIgnoreCase) ||
        clip.Details.Tags.Any(tag => tag.Contains(text, StringComparison.CurrentCultureIgnoreCase));

    internal ClipDto? Map(ClipItem clip)
    {
        object? stamp;
        try { stamp = _stamp(clip); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
        if (stamp == null || Registry.Register(clip.Path, stamp) is not { } id) return null;
        return new(id, clip.Title, clip.Folder,
            clip.Details.CapturedAt.ToUniversalTime().ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", System.Globalization.CultureInfo.InvariantCulture),
            clip.Duration is double d && double.IsFinite(d) && d >= 0 ? d : null,
            clip.Size, clip.IsFavorite, clip.IsCombined, [.. clip.Details.Tags],
            ThumbnailUrl: _thumbnails && stamp is MediaSource { Stamp.Identity: not null } ? WebThumbnailRoute.Url(id, 480) : null)
        {
            FileCreatedAtUtc = clip.FileCreatedAt, CaptureInstant = clip.Details.CapturedAt, IndexId = clip.Details.IndexId, GameId = clip.Details.GameId, NewSeen = clip.NewSeen,
            TagDefinitions = clip.Details.TagDefinitions, FolderDefinition = clip.Details.Collection,
            IsMatroska = System.IO.Path.GetExtension(clip.Path).Equals(".mkv",StringComparison.OrdinalIgnoreCase),
            RequiresDragPreparation = Muninn.Recording.SharedReplayManifest.IsManifest(clip.Path)
        };
    }

    /// <summary>
    /// Production binding: reads the existing Personal library index across the
    /// configured, currently eligible roots, excluding the Moments archive. A
    /// disabled index or Moments root reports unavailable rather than scanning.
    /// </summary>
    public static LibraryPageService ForPersonalLibrary(SessionMediaRegistry registry, bool reconcileOnFirstLoad = false, LibraryIndexActivity? indexActivity = null)
    {
        LibraryPageService service = null!;
        bool reconcile = reconcileOnFirstLoad;
        // Configured sources and excluded folders as last reconciled. A changed policy
        // needs a full disk pass: newly included folders have no current index rows.
        string? reconciledPolicy = null;
        static string Policy(AppSettings settings) => GalleryReadScope.PolicyKey(settings);
        Task Reconcile(string[]? changedDirectories, CancellationToken token, GalleryRetry? retry = null) => indexActivity==null
            ? ReconcileCore(changedDirectories,token,null,retry)
            : indexActivity.RunAsync(progress=>ReconcileCore(changedDirectories,token,progress,retry));
        async Task ReconcileCore(string[]? changedDirectories, CancellationToken token, Action<string,double?>? progress, GalleryRetry? retry)
        {
            var settings = AppSettings.Current;
            string policy = Policy(settings);
            var previous = service.PendingGalleryRetry;
            bool scoped = !reconcile && policy == reconciledPolicy && changedDirectories is { Length: > 0 and <= 16 };
            if (retry != null && (!scoped || retry.Policy != policy || !ReferenceEquals(previous, retry)))
                throw new LibraryConflictException("Library sources changed. Refresh and try again.");
            var folders = await Task.Run(() => EligibleRoots(settings), token).ConfigureAwait(false);
            if (folders is not { Length: > 0 })
            {
                service._galleryRetry = null;
                throw new IOException("Library roots unavailable.");
            }
            // Watch events never authorize new roots. Revalidate scopes against
            // current configured roots; overflow/root/missing scope => full scan.
            var exclusions = settings.LibraryExclusions ?? [];
            bool Authorized(string path) => folders.Any(folder => LibraryFiles.Within(path, folder));
            var remaining = ImmutableDictionary.CreateBuilder<string, (int Failures, long At)>(StringComparer.OrdinalIgnoreCase);
            if (scoped && previous != null)
                foreach (var entry in previous.Scopes)
                    if (Authorized(entry.Key)) remaining.Add(entry.Key, entry.Value);
            // A delayed callback from a retired watcher is not an overflow.
            // Discard its scope without turning it into an all-root rescan.
            if (scoped) changedDirectories = changedDirectories!.Where(Authorized).ToArray();
            bool hasVerifiedResult = false;
            List<string> incomplete = [];
            void Scanned(string path, LibraryScanResult scan)
            {
                // A parent scan supersedes its descendants. A healthy sibling
                // or a narrower event must not retire a failed parent.
                foreach (var covered in remaining.Keys.Where(key => LibraryFiles.Within(key, path)).ToArray())
                    remaining.Remove(covered);
                if (scan.RootAvailability == ClipAvailability.Available && (scan.Complete || scan.Indexed > 0))
                    hasVerifiedResult = true;
                if (!scan.Complete || scan.RootAvailability != ClipAvailability.Available)
                    incomplete.Add(path);
            }
            foreach (string folder in folders)
            {
                token.ThrowIfCancellationRequested();
                if (policy != Policy(AppSettings.Current))
                    throw new LibraryConflictException("Library sources changed. Refresh and try again.");
                string[]? scopes = null;
                if (scoped)
                {
                    var relative = changedDirectories!.Where(path => LibraryFiles.Within(path, folder))
                        .Select(path => Path.GetRelativePath(folder, path)).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
                    if (relative.Length == 0) continue;
                    // The index checks the entire ancestor chain and handles a
                    // missing retry directory itself. Never widen that retry.
                    if (relative.All(path => path != "." && !ClipLibrary.IsExcluded(path, exclusions) &&
                        (LibraryFiles.EligibleFile(path) || retry?.Scopes.ContainsKey(Path.Combine(folder, path)) == true ||
                         LibraryFiles.InspectPath(Path.Combine(folder, path), directory: true) == ClipAvailability.Available)))
                        scopes = relative;
                }
                // Reconcile only. The snapshot loader below materializes all
                // authorized rows once, with the same per-file identity checks.
                await PersonalLibrary.Current.ReconcileRootAsync(folder, exclusions, scopes, token,
                    progress==null?null:(label,_)=>progress(label,null), Scanned).ConfigureAwait(false);
            }
            token.ThrowIfCancellationRequested();
            if (policy != Policy(AppSettings.Current))
                throw new LibraryConflictException("Library sources changed. Refresh and try again.");
            long now = Environment.TickCount64;
            foreach (string path in incomplete)
            {
                int failures = previous != null && previous.Scopes.TryGetValue(path, out var last) ? last.Failures : 0;
                remaining[path] = (Math.Min(failures + 1, 7), now);
            }
            service._galleryRetry = remaining.Count == 0 ? null : new(policy, remaining.ToImmutable());
            reconcile = false;
            reconciledPolicy = policy;
            if (incomplete.Count == 0) return;
            if (!hasVerifiedResult && folders.All(remaining.ContainsKey)) throw new IncompleteScanException();
            Log.Event(DiagnosticCategory.Library, "Gallery reconciliation partial; displaying verified clips only.");
        }
        return service = new(
            async token =>
            {
                long stamp = PersonalLibrary.Current.OrganizationRevision;
                var settings = AppSettings.Current;
                string[] exclusions = settings.LibraryExclusions ?? [];
                string[]? folders = await Task.Run(() => EligibleRoots(settings), token);
                if (folders is not { Length: > 0 })
                {
                    service._galleryRetry = null;
                    return new(null, stamp);
                }
                // A fresh isolated preview must discover actual files, not depend
                // on a previously opened WPF Gallery or synthetic fixture rows.
                if (reconcile || reconcileOnFirstLoad && Policy(settings) != reconciledPolicy) await Reconcile(null, token);
                var clips = await PersonalLibrary.Current.ReadIndexedClipsAsync(token, folders: folders, exclusions: exclusions);
                if (clips.Count == 0 && service.PendingGalleryRetry is { } pending && folders.All(pending.Scopes.ContainsKey))
                    throw new IncompleteScanException();
                var collections = await PersonalLibrary.Current.ReadExistingCollectionsAsync(token);
                var references=await PersonalLibrary.Current.ReadReferenceCollectionsAsync(token);
                return new(clips, stamp, collections,references); // Never stamp an older snapshot with a newer mutation.
            },
            () => PersonalLibrary.Current.OrganizationRevision,
            VerifiedSource,
            registry,
            () => EligibleRoots(AppSettings.Current),
            probe: (path, token) => MediaInfo.ProbeAsync(path, token, localOnly: true),
            isEligible: CurrentlyEligible, thumbnails: Deps.FFmpeg != null, reconcileFiles: Reconcile,
            directoryExclusions:indexActivity==null?null:()=>AppSettings.Current.LibraryExclusions??[],
            sourcePolicy:()=>Policy(AppSettings.Current));
    }

    private static bool CurrentlyEligible(string path)
    {
        var settings = AppSettings.Current;
        return EligibleRoots(settings) is { Length: > 0 } roots &&
            PersonalLibrary.IsCachedPathEligible(path, roots, settings.LibraryExclusions ?? []);
    }

    /// <summary>
    /// Currently eligible configured roots, or null when the index is disabled
    /// or the primary root is missing or the Moments archive. Moments roots are never eligible.
    /// </summary>
    internal static string[]? EligibleRoots(AppSettings settings)
    {
        string root = settings.ClipsFolder;
        if (!PersonalLibrary.Enabled || string.IsNullOrEmpty(root) || ClipLibrary.IsMomentsPath(root)) return null;
        SavedRecordingFolders.EnsureDefaultDestination(settings);
        return SavedRecordingFolders.Additional(settings).Prepend(root)
            .Where(folder => !ClipLibrary.IsMomentsPath(folder) && Directory.Exists(folder))
            .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
    }

    /// <summary>
    /// Registration stamp: the verified MediaSource (full path + exact
    /// FileStamp) captured at issue. Reparse, Moments, unavailable or
    /// outside-root files get no id.
    /// </summary>
    private static object? VerifiedSource(ClipItem clip)
    {
        if (!CurrentlyEligible(clip.Path)) return null;
        try { return MediaSource.Capture(clip.Path); }
        catch (ExportException) { return null; }
    }
}
