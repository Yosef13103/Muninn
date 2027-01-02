using Muninn.Gallery;
using Muninn.Views;

namespace Muninn.Library;

/// <summary>Connection between the configured clips folders and the profile-local index.</summary>
internal sealed class PersonalLibrary : IClipAnnotationActions, ILibraryInventorySource
{
    public static PersonalLibrary Current { get; } = new();
    public static bool Enabled => AppProfile.IsPersonal && AppSettings.Current.EnableLibraryIndex;
    private long _organizationRevision;
    internal long OrganizationRevision => Interlocked.Read(ref _organizationRevision);
    private async Task<T> OrganizationChangedAsync<T>(Task<T> operation)
    {
        var result = await operation;
        Interlocked.Increment(ref _organizationRevision);
        return result;
    }

    internal Task<int> MarkNewSeenAsync(Guid[] ids,CancellationToken token) =>
        OrganizationChangedAsync(_index.Value.MarkNewSeenAsync(ids,token));

    private readonly SemaphoreSlim _scanGate = new(1);
    private string? _recoveredCompressionPolicy;
    private readonly Lazy<LibraryIndex> _index = new(() => LibraryIndex.ForCurrentProfile(
        () => GalleryReadScope.ForSettings(AppSettings.Current, () => AppSettings.Current)));
    internal Task<LibraryIndex.RemuxPlan> PlanRemuxAsync(IReadOnlyCollection<Guid>? selection, CancellationToken token) =>
        _index.Value.PlanRemuxAsync(Recording.ReplaySegmentCatalog.Current, () => AppSettings.Current, selection, token);
    internal Task<int> CountRemuxCandidatesAsync(Guid[]? ids, CancellationToken token) =>
        _index.Value.CountRemuxCandidatesAsync(() => AppSettings.Current, ids, token);

    internal async IAsyncEnumerable<LibraryIndex.RemuxResult> RemuxBatchAsync(LibraryIndex.RemuxPlan plan,
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken token)
    {
        await foreach (var result in _index.Value.RemuxBatchAsync(plan, Recording.ReplaySegmentCatalog.Current,
            () => AppSettings.Current, Media.MediaJobs.Current, token).ConfigureAwait(false))
        {
            if (result.IndexChanged) Interlocked.Increment(ref _organizationRevision);
            yield return result;
        }
    }
    internal bool RemuxRecoveryPending => _index.Value.RemuxRecoveryPending;
    internal Task<LibraryIndex.RemuxRetained[]> RemuxInventoryAsync(CancellationToken token) =>
        _index.Value.RemuxInventoryAsync(AppSettings.Current,token);
    internal Task<bool> RestoreRemuxAsync(Guid operation,CancellationToken token) =>
        OrganizationChangedAsync(_index.Value.RestoreRemuxAsync(operation,()=>AppSettings.Current,token));

    internal async Task<LibraryIndex.RemuxResult?> RemuxFreshRecordingAsync(
        Recording.ReplaySaveReceipt receipt, CancellationToken token,
        Action? beginAutomaticCommit = null, Func<CancellationToken, Task>? awaitSaves = null,
        Action? clipStillOpen = null)
    {
        if (!Enabled || receipt.PublishedMedia is not { } media || receipt.PublishedDetails is not { } details ||
            !SavedRecordingFolders.Paths.Equals(media.Path, receipt.Path) ||
            details.RecordingSessionId != receipt.SessionId ||
            !Path.GetExtension(media.Path).Equals(".mkv", StringComparison.OrdinalIgnoreCase))
            return null;

        var result = await _index.Value.RemuxFreshRecordingAsync(media, details,
            Recording.ReplaySegmentCatalog.Current, () => AppSettings.Current,
            Media.MediaJobs.Current, token, beginAutomaticCommit, awaitSaves, clipStillOpen).ConfigureAwait(false);
        if (result?.IndexChanged == true)
            Interlocked.Increment(ref _organizationRevision);
        // The clip has reached its final file. Ignored unless automatic compression is on.
        if (result?.VerifiedReplacement is { } replaced) Media.AutomaticCompression.Current.Offer(replaced.Output);
        return result;
    }

    internal async Task<LibraryIndex.CompressionResult> CompressRecordingAsync(Media.MediaSource source,
        Media.EditorReplacement replacement, bool lastAttempt, Func<bool> mustStop, CancellationToken token,
        Func<Media.MediaJobRequest, (Guid Id, Task<Media.MediaJobView> Completion)> submit)
    {
        var result = await _index.Value.CompressRecordingAsync(source, () => AppSettings.Current, replacement,
            Media.MediaJobs.Current, lastAttempt, mustStop, token, submit).ConfigureAwait(false);
        if (result.Output != null) Interlocked.Increment(ref _organizationRevision);
        return result;
    }

    internal async Task RebindReplacedMediaAsync(string path, FileStamp before, FileStamp after, CancellationToken token)
    {
        if (Enabled && await _index.Value.RebindReplacedMediaAsync(path, before, after, token).ConfigureAwait(false))
            Interlocked.Increment(ref _organizationRevision);
    }

    internal bool IsReplayPathReserved(string path) => _index.Value.IsReplayPathReserved(path);
    internal Recording.ReplayOverlapService ReplayOverlaps => new(_index.Value, Recording.ReplaySegmentCatalog.Current);
    internal Task<bool> UndoReplayUnionAsync(Guid resultId, CancellationToken token) => _index.Value.UndoReplayUnionAsync(AppSettings.Current, token, resultId);
    internal Task<LibraryIndex.OriginalCleanup> PurgeCombinedOriginalsAsync(Guid id, CancellationToken token) =>
        OrganizationChangedAsync(_index.Value.PurgeCombinedOriginalsAsync(id, AppSettings.Current, true, token));
    internal Task CleanupDueReplayOriginalsAsync(CancellationToken token) =>
        _index.Value.CleanupDueReplayOriginalsAsync(AppSettings.Current, DateTime.UtcNow, token);
    internal Task<LibraryIndex.CombinedSummary[]> ReadCombinedSummariesAsync(CancellationToken token) => _index.Value.ReadCombinedSummariesAsync(token);

    internal async Task<(List<ClipItem> Clips, LibraryScanResult Scan)> LoadAsync(
        string root, string[] exclusions, string[]? scopes, CancellationToken token,
        Action<string, double?>? progress = null)
    {
        var (id, scan) = await ReconcileRootAsync(root, exclusions, scopes, token, progress).ConfigureAwait(false);
        progress?.Invoke("Reading indexed clips", null);
        var clips = await ReadIndexedClipsAsync(token, id, progress, [root], exclusions).ConfigureAwait(false);
        return (clips, scan);
    }

    // Native snapshot reconciliation does not consume a per-root Gallery list.
    // Avoid opening all its indexed files here only to discard them and then
    // materialize the complete authorized snapshot again.
    internal async Task<(Guid RootId, LibraryScanResult Scan)> ReconcileRootAsync(
        string root, string[] exclusions, string[]? scopes, CancellationToken token,
        Action<string, double?>? progress = null, Action<string, LibraryScanResult>? scanned = null,
        Func<bool>? current = null)
    {
        var index = _index.Value;
        progress?.Invoke("Waiting for library index", null);
        await _scanGate.WaitAsync(token);
        Guid id;
        LibraryScanResult scan;
        try
        {
            await ReplayDiskAdmission.Current.WaitForBackgroundAsync(root, "library indexing", token).ConfigureAwait(false);
            if (current?.Invoke() == false) throw new LibraryConflictException("Library sources changed during publication.");
            string policy = GalleryReadScope.PolicyKey(AppSettings.Current);
            if (_recoveredCompressionPolicy != policy)
            {
                var scope = GalleryReadScope.ForSettings(AppSettings.Current, () => AppSettings.Current);
                await Task.Run(() => Media.AutomaticCompression.Current.RebindBeforeScanAsync(path =>
                {
                    scope.RequireCurrent();
                    return scope.AllowsPublic(path) && !ClipLibrary.IsSourcePoolPath(path);
                }, token), token).ConfigureAwait(false);
                scope.RequireCurrent();
                _recoveredCompressionPolicy = policy;
            }
            id = await index.RegisterRootAsync(root, exclusions: exclusions, cancellationToken: token, updateExclusions: true);
            if (current?.Invoke() == false) throw new LibraryConflictException("Library sources changed during publication.");
            progress?.Invoke("Indexing Gallery", null);
            Action<int, int>? report = progress == null ? null : (visited, indexed) =>
                progress($"Indexing · {indexed:N0} clips found, {visited:N0} entries checked", null);
            bool IsFileScope(string relative)
            {
                var path = Path.Combine(root, LibraryFiles.RelativePath(relative));
                return LibraryFiles.EligibleFile(path) && !LibraryFiles.IsExcluded(root, path, [.. exclusions]) &&
                    LibraryFiles.InspectPath(path, directory: true) != ClipAvailability.Available;
            }
            LibraryScanOptions Scope(string path) => IsFileScope(path)
                ? new(RelativeFiles: [path]) : new(RelativeDirectory: path);
            if (scopes is { Length: > 0 and <= 16 } && scopes.All(IsFileScope))
            {
                scan = await index.ReconcileAsync(id, new(RelativeFiles: scopes), token, report);
                NoteRecordedRepairs(scan);
                foreach (var path in scopes) scanned?.Invoke(Path.Combine(root, path), scan);
                return (id, scan);
            }
            scan = await index.ReconcileAsync(id, scopes is { Length: > 0 } ? Scope(scopes[0]) : new(), token, report);
            NoteRecordedRepairs(scan);
            scanned?.Invoke(scopes is { Length: > 0 } ? Path.Combine(root, scopes[0]) : root, scan);
            if (scopes != null)
                foreach (string scope in scopes.Skip(1))
                {
                    await ReplayDiskAdmission.Current.WaitForBackgroundAsync(root, "library indexing", token).ConfigureAwait(false);
                    var next = await index.ReconcileAsync(id, Scope(scope), token, report);
                    NoteRecordedRepairs(next);
                    scanned?.Invoke(Path.Combine(root, scope), next);
                    if (!next.Complete) scan = next;
                }
        }
        finally { _scanGate.Release(); }

        return (id, scan);
    }

    // A scan can win the race with the save callback, which then changes
    // nothing. Cached Gallery pages still have to see the recovered details.
    private void NoteRecordedRepairs(LibraryScanResult scan)
    {
        if (scan.RecordedRepairs > 0) Interlocked.Increment(ref _organizationRevision);
    }

    internal async Task<List<ClipItem>> ReadIndexedClipsAsync(CancellationToken token, Guid? id = null,
        Action<string, double?>? progress = null, IReadOnlyList<string>? folders = null, string[]? exclusions = null)
    {
        var scope = GalleryReadScope.ForSettings(AppSettings.Current, () => AppSettings.Current);
        var rows = await _index.Value.ReadGalleryAsync(id, null, token, readScope: scope);
        return await Task.Run(() => MaterializeIndexedClips(rows, token, progress, folders, exclusions, scope), token);
    }

    internal static List<ClipItem> MaterializeIndexedClips(IReadOnlyList<LibraryIndex.GalleryRow> rows,
        CancellationToken token, Action<string, double?>? progress, IReadOnlyList<string>? folders, string[]? exclusions,
        GalleryReadScope? readScope = null)
    {
        var items = new List<ClipItem>(rows.Count);
        int checkedRows = 0;
        foreach (var row in rows)
        {
            token.ThrowIfCancellationRequested();
            readScope?.RequireCurrent();
            if (progress != null && (++checkedRows % 128 == 0 || checkedRows == rows.Count))
                progress($"Loading clips · {checkedRows:N0}/{rows.Count:N0}", (double)checkedRows / rows.Count);
            if (ClipLibrary.IsMomentsPath(row.Path) ||
                (folders != null && !IsCachedPathEligible(row.Path, folders, exclusions ?? []))) continue;
            var file = new FileInfo(row.Path);
            try
            {
                if (file.Exists && ClipMediaStamp.Read(file) == row.Stamp)
                    items.Add(new(file, row.Details, new(row.Duration, row.Details.CapturedAt) { IsCombined = row.IsCombined }) {
                        NewSeen = row.NewSeen,
                        ReferenceCollectionIds = row.ReferenceCollectionIds,
                        IndexedStamp = new FileStamp(row.Stamp.Created.Ticks,row.Stamp.Modified.Ticks,row.Stamp.Length,row.Identity)
                    });
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
        readScope?.RequireCurrent();
        return items;
    }

    // Cached rows may predate the current source/exclusion settings. Never
    // resolve a path through a directory that has since become a junction.
    internal static bool IsCachedPathEligible(string path, IReadOnlyList<string> folders, string[] exclusions) =>
        folders.Any(folder => LibraryFiles.Within(path, folder) &&
            !LibraryFiles.IsExcluded(folder, path, [.. exclusions])) &&
        LibraryFiles.EligibleFile(path) &&
        LibraryFiles.InspectPath(path, directory: false) == ClipAvailability.Available;

    internal async Task<ClipDetails?> ReadAsync(string path, CancellationToken token = default)
    {
        if (!Enabled || !WithinConfiguredRoot(path)) return null;
        try
        {
            var row = (await _index.Value.ReadGalleryAsync(null, path, token)).SingleOrDefault();
            return await Task.Run(() =>
            {
                if (row == null) return null;
                using var file = LibraryFiles.OpenMedia(path);
                var stamp = LibraryFiles.ReadStamp(file);
                return stamp == new FileStamp(row.Stamp.Created.Ticks, row.Stamp.Modified.Ticks, row.Stamp.Length, row.Identity)
                    ? row.Details : null;
            }, token);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Log.Failure(DiagnosticCategory.Library, "Could not read indexed clip details", ex);
            return null;
        }
    }

    internal Task<StoredClipDraft?> ReadEditDraftAsync(string path, FileStamp stamp) =>
        _index.Value.ReadEditDraftAsync(path, stamp);
    internal void RebindPendingDraft(Media.MediaSource original, Media.MediaSource published, CancellationToken token) =>
        _index.Value.RebindPendingDraft(original, published, token);

    internal Task ValidateTrashAsync(Guid id,long revision,Muninn.Media.MediaSource source,CancellationToken token)=>
        _index.Value.ValidateTrashAsync(id,revision,source,token);
    internal Task RebindTrashRestoreAsync(Guid id,string path,FileStamp before,FileStamp restored,CancellationToken token)=>
        _index.Value.RebindTrashRestoreAsync(id,path,before,restored,token);

    internal Task RebindRestoredDraftAsync(string path, FileStamp original, FileStamp restored, CancellationToken token) =>
        _index.Value.RebindRestoredDraftAsync(path,original,restored,token);

    internal Task SaveEditDraftAsync(string path, FileStamp stamp, string? previous, ClipEditDraft? draft, CancellationToken token = default) =>
        _index.Value.SaveEditDraftAsync(path, stamp, previous, draft, token);

    internal Task<Dictionary<string, ClipDraftRange>> ReadDraftRangesAsync(IReadOnlyList<ClipItem> clips, CancellationToken token) =>
        _index.Value.ReadDraftRangesAsync(clips, token);

    private static bool WithinConfiguredRoot(string path) => SavedRecordingFolders.ContainsMedia(AppSettings.Current, path);

    public Task<ClipAnnotationResult> SaveDraftAsync(ClipAnnotationTarget target, ClipDetails draft, CancellationToken token) =>
        SaveDraftCoreAsync(target,draft,token,false);

    internal Task<ClipAnnotationResult> SaveIndexedDraftAsync(ClipAnnotationTarget target, ClipDetails draft, CancellationToken token) =>
        SaveDraftCoreAsync(target,draft,token,true);

    private async Task<ClipAnnotationResult> SaveDraftCoreAsync(ClipAnnotationTarget target, ClipDetails draft, CancellationToken token, bool indexedOnly)
    {
        if (!Enabled || !WithinConfiguredRoot(target.Path))
            return indexedOnly ? new(target.Path,null,"The library index is unavailable.") :
                await LegacyClipAnnotationActions.Instance.SaveDraftAsync(target, draft, token);
        if(indexedOnly && (target.Details.IndexId==null || target.Source?.Identity==null))
            return new(target.Path,null,"The clip must be indexed with a verified file identity.");
        try
        {
            if (target.Details.IndexId == null)
            {
                // A freshly recorded clip can open while Gallery is still indexing it.
                var indexed = await ReadAsync(target.Path, token);
                if (indexed == null)
                    return new(target.Path, null, "The clip is waiting to be indexed. Retry when Gallery has loaded it.");
                var original = target.Details;
                if (indexed.Title != original.Title || indexed.Game != original.Game ||
                    indexed.IsFavorite != original.IsFavorite || !indexed.Tags.SequenceEqual(original.Tags) ||
                    !indexed.Bookmarks.Select(mark => (mark.Seconds, mark.Label))
                        .SequenceEqual(original.Bookmarks.Select(mark => (mark.Seconds, mark.Label))))
                    return new(target.Path, null, "Clip details changed while it was being indexed. Revert and try again.");
                target = target with { Details = indexed };
                draft = draft with { Bookmarks = indexed.Bookmarks };
            }
            var revision = await OrganizationChangedAsync(_index.Value.SaveGalleryDetailsAsync(target, draft, token));
            var row = (await _index.Value.ReadGalleryAsync(null, target.Path)).SingleOrDefault();
            if (row == null || row.Details.IndexId != target.Details.IndexId)
                return new(target.Path, null, "Saved, but the media is no longer available.");
            if (row.Details.IndexRevision != revision)
                return new(target.Path, null, "Saved, but clip details changed again. Revert to load the latest revision.");
            return new(target.Path, row.Details, null);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Log.Failure(DiagnosticCategory.Library, "Could not save indexed clip details", ex);
            return new(target.Path, null, ex is LibraryConflictException or ArgumentException ? ex.Message :
                "Couldn’t save clip details to the index.");
        }
    }

    public async Task<IReadOnlyList<ClipAnnotationResult>> ApplyAsync(IReadOnlyList<ClipAnnotationTarget> targets,
        string? addTag, bool? favorite, CancellationToken token)
    {
        var results = new List<ClipAnnotationResult>(targets.Count);
        foreach (var target in targets)
        {
            token.ThrowIfCancellationRequested();
            if (!Enabled || !WithinConfiguredRoot(target.Path))
            {
                results.AddRange(await LegacyClipAnnotationActions.Instance.ApplyAsync([target], addTag, favorite, token));
                continue;
            }
            var details = target.Details;
            if (addTag != null && !details.Tags.Contains(addTag, StringComparer.OrdinalIgnoreCase))
            {
                if (!ClipDetails.IsValidTag(addTag) || details.Tags.Length >= ClipDetails.MaxTags)
                {
                    results.Add(new(target.Path, null, "Invalid tag or the clip is at the tag limit."));
                    continue;
                }
                details = details with { Tags = [.. details.Tags, addTag] };
            }
            results.Add(await SaveDraftAsync(target, details with { IsFavorite = favorite ?? details.IsFavorite }, token));
        }
        return results;
    }

    // Explicit available-index snapshot across configured folders, independent
    // of Gallery search/folder filters. Unavailable and excluded media are not edited.
    internal async Task<ClipAnnotationTarget[]> ReadTagTargetsAsync(string tag, CancellationToken token)
    {
        if (!Enabled || !ClipDetails.IsValidTag(tag))
            throw new ArgumentException("Choose a valid indexed tag.");
        var rows = await _index.Value.ReadGalleryAsync(null, null, token, exactTag: tag);
        var targets = rows.Where(row => WithinConfiguredRoot(row.Path)).Take(257).ToArray();
        if (targets.Length > 256)
            throw new LibraryConflictException("More than 256 indexed clips use this tag. Use smaller selections.");
        return targets.Select(row => new ClipAnnotationTarget(row.Path, row.Stamp, row.Details)
        {
            Source = new FileStamp(row.Stamp.Created.Ticks, row.Stamp.Modified.Ticks, row.Stamp.Length, row.Identity),
        }).ToArray();
    }

    internal Task<int> SetTagColorAsync(string tag, string? color, CancellationToken token)
    {
        if (!Enabled) throw new LibraryConflictException("Tag colors require the library index.");
        return OrganizationChangedAsync(_index.Value.SetTagColorAsync(tag, color, token));
    }

    internal async Task<bool> IndexPublishedRecordingAsync(string path, CancellationToken token)
    {
        if (!Enabled) return false;
        var settings = AppSettings.Current;
        string[] exclusions = settings.LibraryExclusions ?? [];
        var roots = Web.LibraryPageService.EligibleRoots(settings);
        string? root = roots?.Where(candidate => LibraryFiles.Within(path, candidate))
            .OrderByDescending(candidate => candidate.Length).FirstOrDefault();
        if (root == null || !IsCachedPathEligible(path, [root], exclusions)) return false;

        string policy = GalleryReadScope.PolicyKey(settings);
        var (_, scan) = await ReconcileRootAsync(root, exclusions, [Path.GetRelativePath(root, path)], token,
            current: () => Enabled && GalleryReadScope.PolicyKey(AppSettings.Current) == policy);
        if (!scan.Complete || scan.Indexed == 0) return false;

        // A watcher may have seen the media rename before the sidecar landed.
        await RepairRecordedCollectionAsync(path, token);
        Interlocked.Increment(ref _organizationRevision);
        return true;
    }

    internal async Task RepairRecordedCollectionAsync(string path, CancellationToken token)
    {
        if (!Enabled || !WithinConfiguredRoot(path)) return;
        await _scanGate.WaitAsync(token);
        try
        {
            // A scan or settings transaction may have run while we waited.
            // Use the current root/exclusion policy, including the indexed root
            // itself, not the root that happened to be enabled at event time.
            if (!Enabled || !WithinConfiguredRoot(path)) return;
            bool RootAllowed(string indexedRoot)
            {
                var settings=AppSettings.Current;
                return Enabled && SavedRecordingFolders.ContainsMedia(settings,path) &&
                    (Web.LibraryPageService.EligibleRoots(settings)??[]).Any(root=>
                        string.Equals(LibraryFiles.RootPath(root),indexedRoot,StringComparison.OrdinalIgnoreCase) &&
                        IsCachedPathEligible(path,[root],settings.LibraryExclusions??[]));
            }
            if(await _index.Value.RepairRecordedCollectionAsync(path,token,RootAllowed))
                Interlocked.Increment(ref _organizationRevision);
        }
        finally { _scanGate.Release(); }
    }

    internal Task<PhysicalFolderTagPlan[]> PlanPhysicalFolderTagsAsync(ClipAnnotationTarget[] targets, string? folder, CancellationToken token, bool undo = false)
    {
        if (!Enabled) throw new LibraryConflictException("Folder tags require the library index.");
        return _index.Value.PlanPhysicalFolderTagsAsync(targets, folder, AppSettings.Current, token, undo);
    }
    internal async Task<int> ApplyPhysicalFolderTagsAsync(ClipAnnotationTarget[] targets, string? folder,
        PhysicalFolderTagPlan[] confirmed, CancellationToken token, bool undo = false)
    {
        if (!Enabled) throw new LibraryConflictException("Folder tags require the library index.");
        await _scanGate.WaitAsync(token);
        try
        {
            return await OrganizationChangedAsync(_index.Value.ApplyPhysicalFolderTagsAsync(targets, folder, confirmed, () => AppSettings.Current, token, undo: undo));
        }
        finally { _scanGate.Release(); }
    }

    internal Task<LibraryTagDefinition[]> ReadTagDefinitionsAsync(CancellationToken token) =>
        Enabled ? _index.Value.ReadTagDefinitionsAsync(token) : Task.FromResult(Array.Empty<LibraryTagDefinition>());
    internal Task<LibraryTagDefinition> CreateTagDefinitionAsync(LibraryTagDefinition definition, CancellationToken token,
        IReadOnlyCollection<ClipAnnotationTarget>? targets=null)
    {
        if (!Enabled) throw new LibraryConflictException("Tags require the library index.");
        if(targets==null)return OrganizationChangedAsync(_index.Value.CreateTagDefinitionAsync(definition, token));
        if(targets.Any(t=>!WithinConfiguredRoot(t.Path)))throw new LibraryConflictException("Choose indexed clips within the library.");
        return OrganizationChangedAsync(_index.Value.CreateTagWithClipsAsync(definition,targets,token));
    }
    internal Task<int> UpdateTagDefinitionAsync(LibraryTagDefinition expected, LibraryTagDefinition replacement, CancellationToken token)
    {
        if (!Enabled) throw new LibraryConflictException("Tags require the library index.");
        return OrganizationChangedAsync(_index.Value.UpdateTagDefinitionAsync(expected, replacement, token));
    }
    internal Task<int> ConvertTagToCollectionAsync(LibraryTagDefinition expected, CancellationToken token)
    {
        if (!Enabled) throw new LibraryConflictException("Labels require the library index.");
        return OrganizationChangedAsync(_index.Value.ConvertTagToCollectionAsync(expected, token));
    }

    internal Task<int> DeleteTagDefinitionAsync(LibraryTagDefinition expected, CancellationToken token)
    {
        if (!Enabled) throw new LibraryConflictException("Tags require the library index.");
        return OrganizationChangedAsync(_index.Value.DeleteTagDefinitionAsync(expected, token));
    }

    // Read-only snapshot projection; do not create discovered folders on app.snapshot.
    internal Task<LibraryReferenceCollection[]> ReadReferenceCollectionsAsync(CancellationToken token) =>
        Enabled ? _index.Value.ReadReferenceCollectionsAsync(token) : Task.FromResult(Array.Empty<LibraryReferenceCollection>());
    internal Task<LibraryReferenceCollection> CreateReferenceCollectionAsync(string name,CancellationToken token,
        IReadOnlyCollection<ClipAnnotationTarget>? targets=null)
    {
        if(!Enabled)throw new LibraryConflictException("Collections require the library index.");
        if(targets==null)return OrganizationChangedAsync(_index.Value.CreateReferenceCollectionAsync(name,token));
        if(targets.Any(t=>!WithinConfiguredRoot(t.Path)))throw new LibraryConflictException("Choose indexed clips within the library.");
        return OrganizationChangedAsync(_index.Value.CreateWithClipsAsync(name,targets,token));
    }
    internal Task<int> EditReferenceCollectionAsync(LibraryReferenceCollection expected,string? name,CancellationToken token)
    {
        if(!Enabled)throw new LibraryConflictException("Collections require the library index.");
        return OrganizationChangedAsync(_index.Value.EditReferenceCollectionAsync(expected,name,token));
    }
    internal Task<int> AssignReferenceCollectionAsync(IReadOnlyCollection<ClipAnnotationTarget> targets,
        LibraryReferenceCollection expected,bool add,CancellationToken token)
    {
        if(!Enabled||targets.Any(t=>!WithinConfiguredRoot(t.Path)))throw new LibraryConflictException("Choose indexed clips within the library.");
        return OrganizationChangedAsync(_index.Value.AssignCollectionsAsync(targets,null,null,token,expected,add));
    }

    internal async Task<Guid?> ResolveDiscoveredRecordingFolderAsync(Muninn.Discovery.CatalogEntry game,
        string titleId, CancellationToken token)
    {
        if (!Enabled) return null;
        var existing = await _index.Value.ReadDiscoveredTitleFolderAsync(game.Id, titleId, token).ConfigureAwait(false);
        if (existing.HasValue) return existing;
        if (await _index.Value.EnsureDiscoveredTitleFoldersAsync([game], token).ConfigureAwait(false) > 0)
            Interlocked.Increment(ref _organizationRevision);
        return await _index.Value.ReadDiscoveredTitleFolderAsync(game.Id, titleId, token).ConfigureAwait(false);
    }

    internal Task<LibraryCollection[]> ReadExistingCollectionsAsync(CancellationToken token) =>
        Enabled ? _index.Value.ReadCollectionsAsync(token) : Task.FromResult(Array.Empty<LibraryCollection>());

    internal async Task<LibraryCollection[]> ReadCollectionsAsync(CancellationToken token)
    {
        if (!Enabled) throw new LibraryConflictException("Collections require the library index.");
        var state = AppSettings.Current.Games;
        if (state != null)
        {
            var rows = Muninn.Discovery.GameCatalogRuntime.Rows(state);
            if (await _index.Value.EnsureDiscoveredTitleFoldersAsync(rows, token) > 0)
                Interlocked.Increment(ref _organizationRevision);
        }
        return await _index.Value.ReadCollectionsAsync(token);
    }

    internal Task<LibraryCollection> CreateCollectionAsync(LibraryCollection definition, CancellationToken token)
    {
        if (!Enabled) throw new LibraryConflictException("Collections require the library index.");
        return OrganizationChangedAsync(_index.Value.CreateCollectionAsync(definition, token));
    }

    internal Task<int> UpdateCollectionAsync(LibraryCollection expected, LibraryCollection replacement, CancellationToken token)
    {
        if (!Enabled) throw new LibraryConflictException("Collections require the library index.");
        return OrganizationChangedAsync(_index.Value.UpdateCollectionAsync(expected, replacement, token));
    }

    internal Task<int> DeleteCollectionAsync(LibraryCollection expected, CancellationToken token)
    {
        if (!Enabled) throw new LibraryConflictException("Collections require the library index.");
        return OrganizationChangedAsync(_index.Value.DeleteCollectionAsync(expected, token));
    }

    internal Task<int> AssignCollectionsAsync(IReadOnlyCollection<ClipAnnotationTarget> targets,
        Guid? collectionId, string? associateGameId, CancellationToken token, LibraryCollection? expectedCollection=null)
    {
        if (!Enabled || targets.Any(t => !WithinConfiguredRoot(t.Path)))
            throw new LibraryConflictException("Select recordings within the configured library.");
        return OrganizationChangedAsync(_index.Value.AssignCollectionsAsync(targets, collectionId, associateGameId, token,expectedCollection:expectedCollection));
    }

    internal Task<long> AssignCollectionAsync(ClipAnnotationTarget target, Guid? collectionId, CancellationToken token)
    {
        if (!Enabled || !WithinConfiguredRoot(target.Path))
            throw new LibraryConflictException("The recording is outside the configured library.");
        return _index.Value.AssignCollectionAsync(target, collectionId, token);
    }

    internal Task<int> ApplyTagDeltaAsync(IReadOnlyCollection<ClipAnnotationTarget> targets,
        IReadOnlyCollection<string> add, IReadOnlyCollection<string> remove, CancellationToken token,
        bool replaceOnlyPresent = false, bool? hidden = null,
        IReadOnlyCollection<LibraryTagDefinition>? addDefinitions = null,
        IReadOnlyCollection<LibraryTagDefinition>? removeDefinitions = null, bool globalOnly = false)
    {
        if (!Enabled || targets.Any(target => !WithinConfiguredRoot(target.Path)))
            throw new LibraryConflictException("Tag management requires clips in configured indexed folders.");
        return OrganizationChangedAsync(_index.Value.ApplyTagDeltaAsync(targets, add, remove, token, replaceOnlyPresent, hidden, addDefinitions, removeDefinitions, globalOnly));
    }

    // This is a catalog estimate, not allocated disk usage. Only configured roots
    // on the destination volume count; do not scan the drive to answer a UI query.
    internal async Task<long?> DestinationTrackedBytesAsync(string destination, string[] sources)
    {
        if (!Enabled) return null;
        var index = _index.Value;
        var roots = await index.GetRootsAsync();
        var inventory = await index.GetStorageInventoryAsync();
        return await Task.Run<long?>(() =>
        {
            string? volume = LibraryFiles.RootVolume(destination);
            if (volume == null) return null;
            var configured = sources.Prepend(destination).ToHashSet(SavedRecordingFolders.Paths);
            var measured = roots.Where(root => configured.Contains(root.Directory) &&
                root.Availability == ClipAvailability.Available && root.LastScanAt != null &&
                string.Equals(LibraryFiles.RootVolume(root.Directory), volume, StringComparison.OrdinalIgnoreCase)).ToArray();
            if (!measured.Any(root => SavedRecordingFolders.Paths.Equals(root.Directory, destination))) return null;
            var ids = measured.Select(root => root.Id).ToHashSet();
            return inventory.AvailableGroups.Where(group => ids.Contains(group.RootId)).Sum(group => group.LogicalBytes);
        });
    }

    public async Task<LibraryInventorySnapshot> ReadAsync(CancellationToken token)
    {
        if (!Enabled) throw new InvalidOperationException("Enable indexing in Settings to see storage inventory.");
        var roots = await _index.Value.GetRootsAsync(token);
        var inventory = await _index.Value.GetStorageInventoryAsync(token);
        var space = inventory.RootSpace.ToDictionary(r => r.RootId);
        return new(roots.Select(r => new InventoryRoot(r.Directory, (InventoryRootState)r.Availability,
                space.GetValueOrDefault(r.Id)?.FreeBytes)).ToArray(),
            inventory.AvailableGroups.Select(g => new InventoryGroup(g.Category switch
            {
                MediaCategory.MuninnOriginal => InventoryCategory.Originals,
                MediaCategory.Export => InventoryCategory.Exports,
                _ => InventoryCategory.Finished,
            }, g.Game, g.Clips, g.LogicalBytes)).ToArray(),
            new HashSet<InventoryCategory> { InventoryCategory.Finished, InventoryCategory.Originals, InventoryCategory.Exports },
            inventory.MissingClips, inventory.UnavailableClips)
        { UniqueLogicalBytes = inventory.KnownUniqueLogicalBytes, UnknownIdentityBytes = inventory.UnidentifiedLogicalBytes };
    }
}
