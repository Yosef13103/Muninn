using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json;
using Muninn.Gallery;
using Muninn.Library;
using Muninn.Media;

namespace Muninn.Recording;

internal sealed class ReplayOverlapService(LibraryIndex index, ReplaySegmentCatalog catalog,
    Action<string, long>? checkFreeSpace = null, Func<Guid, bool>? isRecordingSession = null)
{
    internal sealed record Published(Guid Id, MediaSource Media, MediaSource Playback, SharedReplayManifest Manifest);

    internal async Task ResumeAsync(ReplayAutoConsolidation queue, AppSettings settings,
        IReadOnlyList<ReplayArchiveJob> jobs, Func<Guid, Task<MediaSource?>> placement,
        Action<ReplaySaveReceipt> remux, CancellationToken token)
    {
        if (!settings.EnableLibraryIndex) return;
        var waiting = jobs.Where(job => job.Receipt.FollowUp != null).ToDictionary(job => job.Id);
        var work = catalog.PendingReplays().Where(item => item.ArchiveId is not Guid id || !waiting.ContainsKey(id))
            .Concat(waiting.Values.Select(job => new ReplaySegmentCatalog.PendingReplay(
                job.Receipt.SessionId, job.Original, job.Receipt.FollowUp!, job.Id)));
        foreach (var session in work.Where(item => item.Policy.Process != ReplayPolicy.CurrentProcess)
            .GroupBy(item => item.Session))
        {
            if (Recorder.Instance.IsRecordingSession(session.Key)) continue;
            var ready = new List<ReplaySaveReceipt>();
            foreach (var item in session.OrderBy(entry => entry.Policy.FirstUs).ThenBy(entry => entry.Media.Stamp.Created))
            {
                token.ThrowIfCancellationRequested();
                var policy = item.Policy;
                if (!SavedRecordingFolders.Paths.Equals(settings.ClipsFolder, policy.Root)) continue;
                if (item.ArchiveId is Guid jobId && waiting.TryGetValue(jobId, out var job))
                {
                    if (policy.Limit > 0 && job.Proof != null)
                        queue.SavedStandard(item.Session, job.Original, job.Details, ReplayOverlapMode.CombineAfterRecording,
                            policy.Limit, policy.Root, queue.Version, desktop: policy.Desktop, diagnosticId: policy.SaveId,
                            placement: placement(jobId), discord: policy.Discord);
                    else queue.Break(item.Session, queue.Version);
                    continue;
                }
                var media = item.Media;
                if (!SavedRecordingFolders.ContainsMedia(settings, media.Path) || !LibraryFiles.Within(media.Path, policy.Root) ||
                    !LibraryFiles.EligibleFile(media.Path) || catalog.ArchivePending(media)) continue;
                if (await index.HasConsumedReplayAsync([media], token, includeRemux: true).ConfigureAwait(false))
                {
                    catalog.CompleteAutomatic([media]);
                    continue;
                }
                if (LibraryFiles.InspectPath(media.Path, false) != ClipAvailability.Available ||
                    Recorder.VerifyAdmission(media.Path, item.Session) != media) continue;
                var details = ClipDetailsStore.Read(new FileInfo(media.Path), "", null);
                if (details.RecordingSessionId != item.Session) continue;
                if (policy.Limit > 0)
                    queue.SavedStandard(item.Session, media, details, ReplayOverlapMode.CombineAfterRecording,
                        policy.Limit, policy.Root, queue.Version, desktop: policy.Desktop, diagnosticId: policy.SaveId,
                        discord: policy.Discord);
                else queue.Break(item.Session, queue.Version);
                if (policy.RemuxDismissed) continue;
                ready.Add(new(media.Path, details.Game, item.Session, 0, null, default, default, default,
                    0, 0, details.CapturedAt, []) { PublishedMedia = media, PublishedDetails = details, FollowUp = policy });
            }
            queue.End(session.Key);
            foreach (var receipt in ready) remux(receipt);
        }
    }

    internal bool ArchivePending(IEnumerable<MediaSource> sources) => sources.Any(catalog.ArchivePending);

    internal Task<bool> HasConsumedAsync(IEnumerable<MediaSource> sources, CancellationToken token) =>
        index.HasConsumedReplayAsync(sources, token);

    internal async Task<bool> IndexRecordedAsync(ReplayAutoConsolidation.Save save, AppSettings settings, CancellationToken token)
    {
        if (save.IsStandard)
        {
            if (ReadStandardTimeline(save.Media, save.Details, token) is not { } standard ||
                !SameTimeline(standard.Manifest, save.Manifest))
                return await IsIndexedRemuxAsync(save,settings,token).ConfigureAwait(false);
        }
        var root = await index.RegisterRootAsync(save.Root, exclusions: settings.LibraryExclusions,
            cancellationToken: token).ConfigureAwait(false);
        try
        {
            if (await index.IndexRecordedReplayAsync(root, save, token).ConfigureAwait(false)) return true;
            // A concurrent automatic remux may commit between proof admission and indexing.
            // A false result, like a stale path exception, must revalidate the exact committed alias.
            return save.IsStandard && await IsIndexedRemuxAsync(save, settings, token).ConfigureAwait(false);
        }
        catch (Exception ex) when (save.IsStandard && (LibraryFiles.IsAccessError(ex) || ex is ExportException))
        { return await IsIndexedRemuxAsync(save,settings,token).ConfigureAwait(false); }
    }

    private async Task<bool> IsIndexedRemuxAsync(ReplayAutoConsolidation.Save save,AppSettings settings,CancellationToken token)
    {
        var bindings=await ReadStandardBindingsAsync([save.Media.Path],null,null,token).ConfigureAwait(false);
        if(!bindings.Entries.TryGetValue(save.Media.Path,out var binding) || binding.Original!=save.Media ||
            binding.Public==save.Media || !SavedRecordingFolders.ContainsMedia(settings,binding.Public.Path))return false;
        var rows=await index.ReadReplayRowsAsync([binding.Public.Path],token).ConfigureAwait(false);
        return rows.TryGetValue(binding.Public.Path,out var row) && !row.Details.IsHidden &&
            row.Details.RecordingSessionId==save.Manifest.Session &&
            binding.Public.Stamp==new FileStamp(row.Stamp.Created.Ticks,row.Stamp.Modified.Ticks,row.Stamp.Length,row.Identity) &&
            SameTimeline(StandardTimeline(binding.Packets,binding.LastFrameUs,row.Details),save.Manifest);
    }

    // A durable save may have been remuxed after recorder publication but before its queued
    // overlap admission. Only the committed, reverified alias may rescue the exact old stamp.
    internal async Task<ReplayAutoConsolidation.Save?> AdmitStandardAsync(MediaSource media,ClipDetails details,
        ReplayOverlapMode mode,int limitSeconds,string root,CancellationToken token)
    {
        var ordinary=AdmitStandard(media,details,mode,limitSeconds,root,token);
        if(ordinary!=null)return ordinary;
        if(mode != ReplayOverlapMode.CombineAfterRecording ||
            details.IsHidden || details.RecordingSessionId is not Guid session || session==Guid.Empty)return null;
        var bindings=await ReadStandardBindingsAsync([media.Path],null,null,token).ConfigureAwait(false);
        if(!bindings.Entries.TryGetValue(media.Path,out var binding) || binding.Original!=media ||
            binding.Public==media || binding.Packets.Source.Session!=session)return null;
        return new(media,StandardTimeline(binding.Packets,binding.LastFrameUs,details),details,mode,limitSeconds,root,token){IsStandard=true};
    }

    internal async Task<ReplayOverlap.Group> ReadRecordedAsync(IReadOnlyList<ReplayAutoConsolidation.Save> saves,
        CancellationToken token, Published? previous = null)
    {
        var retained = previous == null ? null :
            await index.ReadRetainedReplayInputsAsync(previous.Id, token).ConfigureAwait(false);
        var paths = saves.Where(save=>save.IsStandard).Select(save => save.Media.Path).ToArray();
        var standards = await ReadStandardBindingsAsync(paths, previous?.Id, retained, token).ConfigureAwait(false);
        var rows = await index.ReadReplayRowsAsync(saves.Select(save => save.IsStandard &&
            standards.Entries.TryGetValue(save.Media.Path,out var entry) && entry.Original == save.Media
                ? entry.Public.Path : save.Media.Path), token).ConfigureAwait(false);
        var candidates = new List<ReplayOverlap.Candidate>(saves.Count);
        foreach (var save in saves)
        {
            token.ThrowIfCancellationRequested();
            if (save.IsStandard)
            {
                if (!standards.Entries.TryGetValue(save.Media.Path, out var entry) || entry.Original != save.Media ||
                    !rows.TryGetValue(entry.Public.Path,out var current) || current.Details.IsHidden ||
                    entry.Public.Stamp != new FileStamp(current.Stamp.Created.Ticks,current.Stamp.Modified.Ticks,current.Stamp.Length,current.Identity))
                    throw new LibraryConflictException("A pending replay is unavailable.");
                var standard = StandardTimeline(entry.Packets,entry.LastFrameUs,current.Details);
                if (!SameTimeline(standard, save.Manifest))
                    throw new LibraryConflictException("A pending replay was replaced.");
                candidates.Add(new(current,entry.Public,standard) { PacketSources = [entry.Packets] });
                continue;
            }
            if (!rows.TryGetValue(save.Media.Path, out var row) || row.Details.IsHidden ||
                save.Media.Stamp != new FileStamp(row.Stamp.Created.Ticks, row.Stamp.Modified.Ticks, row.Stamp.Length, row.Identity))
                throw new LibraryConflictException("A pending replay is unavailable.");
            using var handle = save.Media.OpenVerified();
            var manifest = SharedReplayManifest.Read(LibraryFiles.StablePath(handle));
            if (manifest != (save.Manifest with { Slices = manifest.Slices }) ||
                !manifest.Slices.SequenceEqual(save.Manifest.Slices))
                throw new LibraryConflictException("A pending replay was replaced.");
            candidates.Add(new(row, save.Media, manifest));
        }
        return ReplayOverlap.Select(candidates, saves[0].Limit);
    }

    /// <summary>
    /// Admits one durable standard MKV into the automatic queue only when the private catalog packet
    /// proof matches the exact media stamp and the recording session. Returns null for any other
    /// state, so the save stays independent. Explicit review and after-session combination both require this proof.
    /// </summary>
    internal ReplayAutoConsolidation.Save? AdmitStandard(MediaSource media, ClipDetails details,
        ReplayOverlapMode mode, int limitSeconds, string root, CancellationToken token = default)
    {
        ReplayAutoConsolidation.Save? Refuse(string reason, int? code = null)
        {
            Log.Structured(DiagnosticCategory.Library, "overlap", new { stage = "standard-proof-admission",
                reason, session = details.RecordingSessionId, bytes = media.Stamp.Bytes, code });
            return null;
        }
        if (mode != ReplayOverlapMode.CombineAfterRecording) return Refuse("mode-separate");
        if (details.RecordingSessionId is not Guid session || session == Guid.Empty) return Refuse("missing-session");
        if (media.Stamp.Identity == null) return Refuse("missing-file-identity");
        if (details.IsHidden) return Refuse("hidden-media");
        if (!Path.GetExtension(media.Path).Equals(".mkv", StringComparison.OrdinalIgnoreCase)) return Refuse("unsupported-format");
        if (SharedReplayManifest.IsManifest(media.Path)) return Refuse("manifest-input");
        if (ClipLibrary.IsMomentsPath(media.Path)) return Refuse("excluded-media");
        try
        {
            media.Verify();
            if (ReadStandardTimeline(media, details, token) is not { } standard) return Refuse("catalog-proof-or-media-stamp-unavailable");
            if (standard.Manifest.Session != session) return Refuse("proof-session-mismatch");
            return new(media, standard.Manifest, details, mode, limitSeconds, root, token) { IsStandard = true };
        }
        catch (Exception ex) when (LibraryFiles.IsAccessError(ex) || ex is ExportException) { return Refuse("access-or-proof-error", ex.HResult); }
    }

    private (SharedReplayManifest Manifest, ReplaySegmentCatalog.PacketSource Packets)? ReadStandardTimeline(MediaSource media,
        ClipDetails details, CancellationToken token, IReadOnlyDictionary<string, MediaSource>? retained = null)
    {
        var standard = catalog.ReadStandardUnionSources([media.Path], token, retained);
        if (!standard.TryGetValue(media.Path, out var registered) ||
            registered.Packets.Source.Media.Stamp != media.Stamp)
            return null;
        var source = registered.Packets.Source;
        // Timeline values for the existing selection/index logic. No manifest is written.
        return (new(SharedReplayManifest.CurrentVersion, source.Id, source.Session, source.FirstSourceId,
            details.CapturedAt, details.Game, source.FirstUs, registered.LastFrameUs, []), registered.Packets);
    }

    private sealed record StandardBinding(MediaSource Original,MediaSource Public,
        ReplaySegmentCatalog.PacketSource Packets,long LastFrameUs);
    private sealed record StandardBindings(Dictionary<string,StandardBinding> Entries,
        Dictionary<string,MediaSource> Retained,LibraryIndex.RemuxProofBinding[] Proofs);

    private static SharedReplayManifest StandardTimeline(ReplaySegmentCatalog.PacketSource packets,long last,ClipDetails details)
    {
        var source=packets.Source;
        return new(SharedReplayManifest.CurrentVersion,source.Id,source.Session,source.FirstSourceId,
            details.CapturedAt,details.Game,source.FirstUs,last,[]);
    }

    private async Task<StandardBindings> ReadStandardBindingsAsync(IEnumerable<string> paths,Guid? previous,
        IReadOnlyDictionary<string,MediaSource>? retained,CancellationToken token, bool deferRemuxHashes = false,
        GalleryReadScope? readScope = null)
    {
        var requested=paths.Distinct(SavedRecordingFolders.Paths).ToArray();
        if(requested.Length==0)return new(new(SavedRecordingFolders.Paths),new(SavedRecordingFolders.Paths),[]);
        readScope?.RequireCurrent();
        var bindings=await index.ReadRemuxProofBindingsAsync(requested,previous,token, deferRemuxHashes,
            readScope, catalog.IsPrivateProof).ConfigureAwait(false);
        readScope?.RequireCurrent();
        var physical=new Dictionary<string,MediaSource>(SavedRecordingFolders.Paths);
        if(retained!=null)foreach(var entry in retained)physical.Add(entry.Key,entry.Value);
        foreach(var binding in bindings)physical.Add(binding.Original.Path,binding.Retained);
        var registered=catalog.ReadStandardUnionSources(requested.Concat(bindings.Select(b=>b.Original.Path)),token,physical,readScope);
        var entries=new Dictionary<string,StandardBinding>(SavedRecordingFolders.Paths);
        foreach(var path in requested)
            if(registered.TryGetValue(path,out var original))
                entries.Add(path,new(original.Packets.Source.Media,original.Packets.Source.Media,original.Packets,original.LastFrameUs));
        foreach(var binding in bindings)
        {
            if(!registered.TryGetValue(binding.Original.Path,out var original) ||
                original.Packets.Source.Id!=binding.SourceId || original.Packets.Source.Media!=binding.Original ||
                original.Packets.Proof!=binding.Receipt.Proof || original.Packets.Source.FirstSourceId!=binding.Receipt.Epoch ||
                original.Packets.Source.FirstUs!=binding.Receipt.FirstUs || original.LastFrameUs!=binding.Receipt.LastUs)continue;
            var entry=new StandardBinding(binding.Original,binding.Output,original.Packets,original.LastFrameUs);
            entries[binding.Original.Path]=entry;
            entries[binding.Output.Path]=entry;
        }
        return new(entries,physical,bindings);
    }

    private static bool SameTimeline(SharedReplayManifest current, SharedReplayManifest admitted) =>
        current.Id == admitted.Id && current.Session == admitted.Session && current.Epoch == admitted.Epoch &&
        current.FirstUs == admitted.FirstUs && current.LastUs == admitted.LastUs;

    internal async Task<ReplayOverlap.Group[]> FindAsync(IEnumerable<string> paths, CancellationToken token) =>
        (await FindReviewAsync(paths, token).ConfigureAwait(false)).Groups;

    /// <summary>The same read-only search, also returning every timeline it read so a review can
    /// show same-time clips from another recording stream. Only Groups are combinable offers.</summary>
    internal async Task<(ReplayOverlap.Group[] Groups, ReplayOverlap.Candidate[] Candidates)> FindReviewAsync(
        IEnumerable<string> paths, CancellationToken token)
    {
        var scope = paths.Where(path =>
                (SharedReplayManifest.IsManifest(path) && !SharedReplayManifest.IsCombinedPath(path)) ||
                Path.GetExtension(path).Equals(".mkv", StringComparison.OrdinalIgnoreCase) ||
                Path.GetExtension(path).Equals(".mp4", StringComparison.OrdinalIgnoreCase))
            .ToHashSet(SavedRecordingFolders.Paths);
        if (scope.Count < 2) return ([], []);
        var readScope = index.CaptureGalleryReadScope();
        var rows = await index.ReadGalleryAsync(null, null, token, readScope: readScope).ConfigureAwait(false);
        // The caller's historical path list cannot authorize proof I/O.
        scope.IntersectWith(rows.Select(row => row.Path));
        if (scope.Count < 2) return ([], []);
        var standard = (await ReadStandardBindingsAsync(scope.Where(path=>!SharedReplayManifest.IsManifest(path)),
            null,null,token,readScope:readScope).ConfigureAwait(false)).Entries;
        return await Task.Run(() =>
        {
            var candidates = new List<ReplayOverlap.Candidate>();
            foreach (var row in rows)
            {
                token.ThrowIfCancellationRequested();
                readScope?.RequireCurrent();
                if (!scope.Contains(row.Path) || row.Details.IsHidden || row.Identity == null ||
                    ClipLibrary.IsMomentsPath(row.Path)) continue;
                var file = new MediaSource(row.Path, new(row.Stamp.Created.Ticks, row.Stamp.Modified.Ticks, row.Stamp.Length, row.Identity));
                if (!SharedReplayManifest.IsManifest(row.Path))
                {
                    if (standard.TryGetValue(row.Path, out var registered) && registered.Public == file)
                    {
                        var source = registered.Packets.Source;
                        // Timeline values for the existing selection/index logic. No manifest is written.
                        candidates.Add(new(row, file, new(SharedReplayManifest.CurrentVersion, source.Id,
                            source.Session, source.FirstSourceId, row.Details.CapturedAt, row.Details.Game,
                            source.FirstUs, registered.LastFrameUs, [])) { PacketSources = [registered.Packets] });
                    }
                    continue;
                }
                try
                {
                    using var handle = file.OpenVerified();
                    var manifest = SharedReplayManifest.Read(LibraryFiles.StablePath(handle));
                    if (!manifest.IsCombined) candidates.Add(new(row, file, manifest));
                }
                catch (Exception ex) when (LibraryFiles.IsAccessError(ex) ||
                    ex is InvalidDataException or JsonException or ExportException) { }
            }
            // Only open the packet proofs for clips in an actual interval component.
            var possible = ReplayOverlap.Find(candidates).SelectMany(group => group.Clips).ToArray();
            var sealedSelections = catalog.VerifyUnionSelections(possible.Where(clip => !clip.IsStandard)
                .Select(clip => clip.Manifest).ToArray(), token, readScope);
            readScope?.RequireCurrent();
            return (ReplayOverlap.Find(possible.Where(clip => clip.IsStandard || sealedSelections.ContainsKey(clip.Manifest))
                .Select(clip => clip.IsStandard ? clip : clip with { PacketSources = sealedSelections[clip.Manifest] })),
                candidates.ToArray());
        }, token).ConfigureAwait(false);
    }

    internal async Task<Guid> CombineAsync(ReplayOverlap.Group selection, AppSettings settings, int limitSeconds,
        CancellationToken token) =>
        (await CombineWithPublicationAsync(selection, settings, limitSeconds, token).ConfigureAwait(false)).Id;

    internal async Task<Published> CombineWithPublicationAsync(ReplayOverlap.Group selection, AppSettings settings,
        int limitSeconds, CancellationToken token)
    {
        // A library selection has no authenticated capture kind. Keep its sources for explicit cleanup.
        var result = await CombineCoreAsync(selection, null, settings, limitSeconds, null, token,
            preserveOriginals: true).ConfigureAwait(false);
        // Retire exact stale intents before Undo can restore the old paths. A queued
        // viewer callback must not join the same group again after manual review.
        ReplayAutoConsolidation.Current.Invalidate(selection.Clips.Select(clip => clip.Media.Path).ToArray());
        ReplayAutoConsolidation.Current.NotifyViewerReleased();
        // Publication has committed; cleanup failure must not report the combination as failed.
        await CleanupDueAsync(settings, CancellationToken.None, result: result.Id).ConfigureAwait(false);
        return result;
    }

    internal async Task CleanupDueAsync(AppSettings settings, CancellationToken token, Guid? session = null, Guid? result = null)
    {
        try { await index.CleanupDueReplayOriginalsAsync(settings, DateTime.UtcNow, token, session, result).ConfigureAwait(false); }
        catch (Exception ex) when (ex is OperationCanceledException or LibraryConflictException or ExportException or InvalidDataException or Microsoft.Data.Sqlite.SqliteException ||
            LibraryFiles.IsAccessError(ex))
        { Log.Failure(DiagnosticCategory.Library, "Combined original cleanup deferred", ex); }
    }

    internal Task<Published> CombineRecordedAsync(ReplayOverlap.Group selection, Published? previous,
        AppSettings settings, int limitSeconds, Action<Action> commit, CancellationToken token,
        DiscordReplayFrontier? discordClosure = null, bool preserveOriginals = false) =>
        CombineCoreAsync(selection, previous, settings, limitSeconds, commit, token, discordClosure, preserveOriginals);

    private Task<Published> CombineCoreAsync(ReplayOverlap.Group selection, Published? previous, AppSettings settings,
        int limitSeconds, Action<Action>? commit, CancellationToken token, DiscordReplayFrontier? discordClosure = null,
        bool preserveOriginals = false) =>
        Task.Run(async () =>
        {
            var group = ReplayOverlap.Select(selection.Clips, limitSeconds) with { CustomName = selection.CustomName };
            var first = group.Clips[0];
            bool closedDiscord = discordClosure is { } frontier && settings.OverlapMode == ReplayOverlapMode.CombineAfterRecording &&
                commit != null && group.Clips.All(clip => clip.IsStandard && frontier.Closes(clip.Manifest));
            if (!closedDiscord && (isRecordingSession?.Invoke(first.Manifest.Session) ??
                Recorder.Instance.IsRecordingSession(first.Manifest.Session)))
                throw new LibraryConflictException("Wait for this recording session to end before combining its clips.");
            var originals = group.Clips.Select(clip => clip.Media).ToArray();
            if (ArchivePending(originals))
                throw new LibraryConflictException("Wait for archive cleanup before combining these recordings.");
            var affected = previous == null ? originals : [.. originals, previous.Media];
            var replayIds = group.Clips.Select(clip => clip.Manifest.Id).ToList();
            if (previous != null) replayIds.Add(previous.Manifest.Id);
            using var ownership = await ReserveVisibilityAsync(affected, waitForPlayback: commit != null, token, replayIds)
                .ConfigureAwait(false);
            using var previousReads = previous == null || first.IsStandard ? null :
                MediaSource.HoldVerifiedReads([previous.Media, previous.Playback], token);
            // A draft on an earlier result has its own timeline. Keep that
            // result visible instead of hiding an edit we cannot rebase.
            if (previous != null && await index.ReadEditDraftAsync(previous.Media.Path, previous.Media.Stamp)
                    .ConfigureAwait(false) != null)
                throw new LibraryConflictException("The previous combined replay has an edit draft.");
            if (first.IsStandard)
            {
                // The combined MP4 does not carry the original Discord layout timeline.
                // Keep the source recordings available even when retention normally removes originals.
                var standardResult = await CombineStandardAsync(group, previous, commit, token,
                    !preserveOriginals && !closedDiscord && settings.CombinedOriginalRetentionDays >= 0).ConfigureAwait(false);
                catalog.CompleteAutomatic(originals);
                return standardResult;
            }
            var originalPaths = MediaSource.HoldVerifiedPaths(originals, token);
            using var originalReads = originalPaths.Reads;
            var sealedSelections = catalog.VerifyUnionSelections(group.Clips.Select(clip => clip.Manifest).ToArray(), token);
            var allSources = new List<ReplaySegmentCatalog.PacketSource>();
            foreach (var clip in group.Clips)
            {
                if (!sealedSelections.TryGetValue(clip.Manifest, out var registered) || clip.Manifest.IsCombined)
                    throw new LibraryConflictException("Original packet proof is missing or changed. Find overlapping clips again.");
                var playbackSources = clip.Manifest.ResolveSources(clip.Media.Path, settings);
                if (playbackSources.Length != registered.Length || !playbackSources.Zip(registered).All(pair =>
                    pair.First.Stamp == pair.Second.Source.Media.Stamp &&
                    SavedRecordingFolders.Paths.Equals(pair.First.Path, pair.Second.Source.Media.Path)))
                    throw new LibraryConflictException("Original footage moved. Find overlapping clips again.");
                allSources.AddRange(registered);
            }
            var packetSources = allSources.DistinctBy(source => source.Source.Id).ToArray();
            if (packetSources.Length > SharedReplayManifest.MaxSlices)
                throw new SharedTimelinePlanner.SliceLimitException();
            if (ReplayOverlap.CountSourcePackets(packetSources) > ReplayOverlap.MaxSourcePackets)
                throw new ExportException(ReplayOverlap.SourcePacketLimitMessage);

            var media = packetSources.Select(source => source.Source.Media).ToArray();
            var proofs = packetSources.Select(source => source.Proof).ToArray();
            var verified = MediaSource.HoldVerifiedPaths(media.Concat(proofs).ToArray(), token);
            using var verifiedReads = verified.Reads;
            var mediaPaths = verified.Paths[..media.Length];
            var proofPaths = verified.Paths[media.Length..];
            string sourceDirectory = Path.GetDirectoryName(media[0].Path)!;
            string poolRoot = FindPoolRoot(sourceDirectory);
            using var pinnedPool = LibraryFiles.OpenSafeDirectory(sourceDirectory);
            string stablePool = LibraryFiles.StablePath(pinnedPool);
            string resultFolder = Path.GetDirectoryName(first.Media.Path)!;
            using var pinnedFolder = LibraryFiles.OpenSafeDirectory(resultFolder);
            string stableFolder = LibraryFiles.StablePath(pinnedFolder);
            if (!SavedRecordingFolders.Paths.Equals(stablePool, Path.GetDirectoryName(mediaPaths[0])) ||
                !SavedRecordingFolders.Paths.Equals(stableFolder, Path.GetDirectoryName(originalPaths.Paths[0])) ||
                !ClipLibrary.IsSourcePoolPath(stablePool) ||
                ClipLibrary.IsMomentsPath(stablePool) || ClipLibrary.IsMomentsPath(stableFolder))
                throw new LibraryConflictException("The verified Gallery folder or original source pool changed.");

            var id = Guid.NewGuid();
            MediaSource playback = media[0];
            var original = first.Manifest.Slices[0];
            long sourceFirst = original.SourceFirstUs, sourceLast = original.SourceLastUs;
            string? staging = null;
            try
            {
                if (media.Length > 1 || packetSources[0].HasAudio)
                {
                    (checkFreeSpace ?? MediaProcessing.CheckFreeSpace)(sourceDirectory, media.Sum(source => source.Stamp.Bytes));
                    staging = ClipNaming.ReserveStagingPath(stablePool, ".mp4");
                }
                long decodeStart = VerifyOrPack(mediaPaths, proofPaths, first.Manifest.Epoch,
                    group.FirstUs, group.LastUs, staging, token, background: commit != null);
                if (staging != null)
                {
                    string name = $"union-{id:N}.mp4";
                    using var nativeWrite = new FileStream(staging, FileMode.Open, FileAccess.Write, FileShare.None);
                    nativeWrite.Flush(flushToDisk: true);
                    nativeWrite.Dispose();
                    File.Move(staging, Path.Combine(stablePool, name));
                    staging = null;
                    playback = MediaSource.Capture(Path.Combine(sourceDirectory, name));
                    using var packed = playback.OpenVerified();
                    if (!SavedRecordingFolders.Paths.Equals(LibraryFiles.StablePath(packed), Path.Combine(stablePool, name)))
                        throw new LibraryConflictException("The original pool changed while combining.");
                    sourceFirst = decodeStart;
                    sourceLast = group.LastUs;
                }
            }
            finally { if (staging != null) File.Delete(staging); }

            var stamp = playback.Stamp;
            var slice = new SharedReplayManifest.Slice(id, Path.GetRelativePath(poolRoot, playback.Path).Replace('\\', '/'),
                stamp.Identity ?? throw new ExportException("The playback media has no stable file identity."),
                stamp.Created, stamp.Modified, stamp.Bytes, sourceFirst, sourceLast,
                group.FirstUs, group.LastUs, original.Width, original.Height);
            var output = new SharedReplayManifest(SharedReplayManifest.CurrentVersion, id, first.Manifest.Session, first.Manifest.Epoch,
                first.Manifest.CapturedAt, first.Manifest.Game, group.FirstUs, group.LastUs, [slice]) { IsCombined = true };
            string resultName = SharedReplayManifest.CombinedPrefix + id.ToString("N") + SharedReplayManifest.Extension;
            string stablePath = Path.Combine(stableFolder, resultName);
            token.ThrowIfCancellationRequested();
            output.Publish(stableFolder, "", path =>
            {
                File.Move(path, stablePath);
                return stablePath;
            });
            var result = MediaSource.Capture(Path.Combine(resultFolder, resultName));
            using var resultRead = result.OpenVerified();
            if (!SavedRecordingFolders.Paths.Equals(LibraryFiles.StablePath(resultRead), stablePath))
                throw new LibraryConflictException("The Gallery folder changed while combining.");
            var audioMix = ClipDetailsStore.Read(new FileInfo(previous?.Media.Path ?? first.Media.Path),
                output.Game, null).InitialAudioMix;
            if (audioMix is { Length: > 0 })
                ClipDetailsStore.TryWrite(result.Path, new(output.CapturedAt, output.Game) { InitialAudioMix = audioMix });
            var published = await index.PublishReplayUnionAsync(group, output, result, playback, token,
                previous: previous, commit: commit).ConfigureAwait(false);
            return new Published(published, result, playback, output);
        }, token);

    private async Task<Published> CombineStandardAsync(ReplayOverlap.Group group, Published? previous,
        Action<Action>? commit, CancellationToken token, bool cleanupEligible)
    {
        long verificationStarted = Log.Enabled ? Stopwatch.GetTimestamp() : 0;
        var first = group.Clips[0];
        var retained = previous == null ? null :
            await index.ReadRetainedReplayInputsAsync(previous.Id, token).ConfigureAwait(false);
        // Hash remux bindings once here, under the same pins used for native packing.
        var bindings = await ReadStandardBindingsAsync(group.Clips.Select(clip=>clip.Media.Path),
            previous?.Id, retained, token, deferRemuxHashes: true).ConfigureAwait(false);
        var registered = bindings.Entries;
        // Contributing originals first, then the originals the plan claims they cover.
        var contributing = group.Contributing;
        var ordered = contributing.Concat(group.Covered).ToArray();
        var packets = new List<ReplaySegmentCatalog.PacketSource>(ordered.Length);
        foreach (var clip in ordered)
        {
            if (!registered.TryGetValue(clip.Media.Path, out var entry) ||
                entry.Packets != clip.PacketSources.SingleOrDefault() ||
                entry.Public != clip.Media ||
                entry.LastFrameUs != clip.Manifest.LastUs)
                throw new LibraryConflictException("Original packet proof is missing or changed. Find overlapping clips again.");
            packets.Add(entry.Packets);
        }
        int covered = packets.Count - contributing.Length;
        if (ReplayOverlap.CountSourcePackets(packets.Take(contributing.Length)) > ReplayOverlap.MaxSourcePackets)
            throw new ExportException(ReplayOverlap.SourcePacketLimitMessage);

        var verified = MediaSource.HoldVerifiedPaths(packets.Select(p => ReplaySegmentCatalog.PhysicalStandardMedia(p.Source.Media, bindings.Retained))
            .Concat(packets.Select(p => p.Proof)).ToArray(), token);
        using var reads = verified.Reads;
        // Pin public MP4 bytes (or a predecessor's retained MP4) separately from native packet inputs.
        var mapped = bindings.Proofs.Where(binding =>
            packets.Any(packet => packet.Source.Media == binding.Original) ||
            group.Clips.Any(clip => clip.Media == binding.Output)).ToArray();
        var publicReads = mapped.Select(b=>ReplaySegmentCatalog.PhysicalStandardMedia(b.Output,retained)).ToArray();
        using var heldOutputs = MediaSource.HoldVerifiedReads(publicReads,token);
        foreach(var binding in mapped)
        {
            using var kept=binding.Retained.OpenVerified(sequential: true);
            using var proof=binding.Receipt.Proof.OpenVerified(sequential: true);
            using var output=ReplaySegmentCatalog.PhysicalStandardMedia(binding.Output,retained).OpenVerified(sequential: true);
            if(LibraryFiles.HashMedia(kept,token)!=binding.Receipt.OriginalSha256 ||
                LibraryFiles.HashMedia(proof,token)!=binding.Receipt.ProofSha256 ||
                LibraryFiles.HashMedia(output,token)!=binding.Receipt.StageSha256)
                throw new LibraryConflictException("A remuxed replay or its original proof changed.");
        }
        string folder = Path.GetDirectoryName(first.Media.Path)!;
        using var pinned = LibraryFiles.OpenSafeDirectory(folder);
        string stableFolder = LibraryFiles.StablePath(pinned);
        if (ClipLibrary.IsMomentsPath(stableFolder) || ClipLibrary.IsSourcePoolPath(stableFolder) ||
            ClipLibrary.IsRetainedReplayPath(stableFolder))
            throw new LibraryConflictException("The verified Gallery folder changed.");
        string storage = await index.ReplayStorageDirectoryAsync(first.Row.Details.IndexId!.Value, token).ConfigureAwait(false);
        using var pinnedStorage = LibraryFiles.OpenSafeDirectory(storage);
        string stableStorage = LibraryFiles.StablePath(pinnedStorage);
        var freeSpace = checkFreeSpace ?? MediaProcessing.CheckFreeSpace;
        freeSpace(stableFolder, packets.Take(packets.Count - covered).Sum(p => p.Source.Media.Stamp.Bytes));
        string staging = ClipNaming.ReserveStagingPath(stableStorage, ".mp4");
        string stagingPath = Path.Combine(storage, Path.GetFileName(staging));
        var created = MediaSource.Capture(stagingPath);
        MediaSource? staged = null;
        try
        {
            int count = packets.Count;
            long decodeStart;
            long packStarted = verificationStarted != 0 ? Stopwatch.GetTimestamp() : 0;
            try
            {
                decodeStart = VerifyOrPack(verified.Paths[..count], verified.Paths[count..], first.Manifest.Epoch,
                    group.FirstUs, group.LastUs, staging, token, covered, background: commit != null);
            }
            catch (CoveredSourceNotRedundantException) when (covered > 0)
            {
                // A covered original had a packet the plan lacks (for example one more
                // AAC tail frame). Combine every selected original exactly as before.
                if (ReplayOverlap.CountSourcePackets(packets) > ReplayOverlap.MaxSourcePackets)
                    throw new ExportException(ReplayOverlap.SourcePacketLimitMessage);
                freeSpace(stableFolder, packets.Sum(p => p.Source.Media.Stamp.Bytes));
                decodeStart = VerifyOrPack(verified.Paths[..count], verified.Paths[count..], first.Manifest.Epoch,
                    group.FirstUs, group.LastUs, staging, token, background: commit != null);
            }
            if (decodeStart != group.FirstUs)
                throw new ExportException("The originals do not begin at the verified replay boundary.");
            long flushStarted = verificationStarted != 0 ? Stopwatch.GetTimestamp() : 0;
            using (var file = new FileStream(staging, FileMode.Open, FileAccess.Write, FileShare.None))
                file.Flush(flushToDisk: true);
            long flushFinished = verificationStarted != 0 ? Stopwatch.GetTimestamp() : 0;
            var packed = MediaSource.Capture(stagingPath);
            if (!created.Stamp.SameOccupant(packed.Stamp))
                throw new LibraryConflictException("The combined staging file changed.");
            staged = packed;
            string output = await index.NextCombinedReplayPathAsync(folder, group.OutputStem, token).ConfigureAwait(false);
            var result = staged with { Path = output };

            var timeline = first.Manifest with
            {
                Id = Guid.NewGuid(), LastUs = group.LastUs, IsCombined = true,
            };
            var mix = ClipDetailsStore.Read(new FileInfo(previous?.Media.Path ?? first.Media.Path), timeline.Game, null).InitialAudioMix;
            var details = new ClipDetails(timeline.CapturedAt, timeline.Game, Path.GetFileNameWithoutExtension(output))
            {
                InitialAudioMix = mix,
                GameId = first.Row.Details.GameId,
                RecordingSessionId = timeline.Session,
                Bookmarks = group.Clips.SelectMany(clip => clip.Row.Details.Bookmarks
                    .Where(mark => mark.Seconds < clip.Manifest.Duration)
                    .Select(mark => mark with { Seconds = mark.Seconds + (clip.Manifest.FirstUs - group.FirstUs) / 1_000_000d }))
                    .ToArray(),
            };
            Guid id;
            long registrationStarted = verificationStarted != 0 ? Stopwatch.GetTimestamp() : 0;
            try
            {
                // Native packing completed under exact read handles. The catalog
                // now rechecks those exact stamps under exclusive rename handles.
                reads.Dispose();
                heldOutputs.Dispose();
                id = await index.PublishReplayUnionAsync(group, timeline, result, result, token,
                    previous: previous, commit: commit, staged: staged, cleanupEligible: cleanupEligible).ConfigureAwait(false);
            }
            catch (Exception ex) when (LibraryFiles.IsAccessError(ex) || ex is Microsoft.Data.Sqlite.SqliteException or
                InvalidDataException or LibraryConflictException or ExportException)
            {
                bool pending = index.ReplayStoragePending;
                Log.OperationEvent(DiagnosticCategory.Library, $"Combined replay registration failed. Recovery pending: {pending}.",
                    DiagnosticSeverity.Error, ex.HResult);
                if (!pending)
                    throw new LibraryConflictException("Could not register the combined clip. Nothing changed; the original clips remain available.");
                throw new LibraryConflictException("Replay storage recovery needs attention. The media has been retained.");
            }
            if (verificationStarted != 0)
            {
                Log.OperationEvent(DiagnosticCategory.Library, FormattableString.Invariant(
                    $"Replay combination: verify and prepare {Stopwatch.GetElapsedTime(verificationStarted, packStarted).TotalMilliseconds:F0} ms, pack {Stopwatch.GetElapsedTime(packStarted, flushStarted).TotalMilliseconds:F0} ms, disk flush {Stopwatch.GetElapsedTime(flushStarted, flushFinished).TotalMilliseconds:F0} ms, registration and recovery {Stopwatch.GetElapsedTime(registrationStarted).TotalMilliseconds:F0} ms, result bytes {result.Stamp.Bytes}."));
                Log.Structured(DiagnosticCategory.Library, "overlap", new { stage = "union-timing", resultId = id,
                    session = timeline.Session, sourceIds = group.Clips.Select(c => c.Manifest.Id).ToArray(),
                    verifyPrepareMs = Stopwatch.GetElapsedTime(verificationStarted, packStarted).TotalMilliseconds,
                    packMs = Stopwatch.GetElapsedTime(packStarted, flushStarted).TotalMilliseconds,
                    stagingFlushMs = Stopwatch.GetElapsedTime(flushStarted, flushFinished).TotalMilliseconds,
                    registrationRecoveryMs = Stopwatch.GetElapsedTime(registrationStarted).TotalMilliseconds,
                    resultBytes = result.Stamp.Bytes });
            }
            // The index owns visibility. Never leave an orphan details sidecar on a refused commit.
            ClipDetailsStore.TryWrite(result.Path, details);
            return new Published(id, result, result, timeline);
        }
        finally
        {
            if (!index.ReplayStoragePending)
            {
                if (staged != null) RollBackUnregisteredResult(staged);
                else
                {
                    try
                    {
                        var scratch = MediaSource.Capture(stagingPath);
                        if (created.Stamp.SameOccupant(scratch.Stamp)) RollBackUnregisteredResult(scratch);
                    }
                    catch (Exception ex) when (LibraryFiles.IsAccessError(ex) || ex is ExportException) { }
                }
            }
        }
    }

    internal static bool RollBackUnregisteredResult(MediaSource result)
    {
        try
        {
            return LibraryFiles.TryDeleteVerified(result.Path, result.Stamp, requireSingleLink: true);
        }
        catch (Exception ex) when (LibraryFiles.IsAccessError(ex) || ex is ExportException) { return false; }
    }

    internal static async Task<IDisposable> ReserveVisibilityAsync(MediaSource[] sources, bool waitForPlayback,
        CancellationToken token, IReadOnlyList<Guid>? replayIds = null)
    {
        long started = System.Diagnostics.Stopwatch.GetTimestamp();
        do
        {
            token.ThrowIfCancellationRequested();
            if (MediaOwnership.Current.TryReserveVisibility(sources, replayIds) is { } lease) return lease;
            if (!waitForPlayback) break;
            await Task.Delay(40, token).ConfigureAwait(false);
        }
        while (System.Diagnostics.Stopwatch.GetElapsedTime(started) < TimeSpan.FromSeconds(1));
        throw new LibraryConflictException("Close the selected clips and let any media jobs finish before combining.");
    }

    internal static bool IsReplayAlias(MediaSource alias, IReadOnlyList<MediaSource> sources, CancellationToken token)
    {
        using var handle = alias.OpenVerified();
        var candidate = SharedReplayManifest.Read(LibraryFiles.StablePath(handle));
        foreach (var source in sources)
        {
            token.ThrowIfCancellationRequested();
            if (!SharedReplayManifest.IsManifest(source.Path)) continue;
            using var original = source.OpenVerified();
            var manifest = SharedReplayManifest.Read(LibraryFiles.StablePath(original));
            if (candidate.Id == manifest.Id && candidate.Session == manifest.Session && candidate.Epoch == manifest.Epoch)
                return true;
        }
        return false;
    }

    private static string FindPoolRoot(string directory)
    {
        for (string? folder = directory; folder != null; folder = Path.GetDirectoryName(folder))
            if (SharedReplayManifest.IsPoolFolder(Path.GetFileName(folder)))
                return Path.GetDirectoryName(folder)!;
        throw new InvalidDataException("The original source is outside the Muninn pool.");
    }

    [System.Runtime.InteropServices.DllImport("kernel32.dll")]
    private static extern IntPtr GetCurrentThread();

    [System.Runtime.InteropServices.DllImport("kernel32.dll")]
    [return: System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.Bool)]
    private static extern bool SetThreadPriority(IntPtr thread, int priority);

    /// <summary>The last <paramref name="covered"/> originals are only verified: each of their
    /// in-range packets must already be kept with identical timing and bytes.</summary>
    internal static long VerifyOrPack(string[] media, string[] proofs, long epoch, long firstUs, long lastUs,
        string? destination, CancellationToken token, int covered = 0, bool background = false)
    {
        CaptureEngine.Initialize();
        var error = new char[1024];
        int status;
        long decodeStart;
        // Windows background mode reduces CPU and disk I/O priority for this
        // synchronous native call only. Never carry thread priority across await.
        bool lowered = background && SetThreadPriority(GetCurrentThread(), 0x10000);
        try
        {
            status = qc_combine_shared_replay_with_covered(media, proofs, media.Length, covered, epoch, firstUs, lastUs, destination,
                out decodeStart, () => token.IsCancellationRequested ? 1 : 0, error, error.Length);
        }
        finally
        {
            if (lowered) SetThreadPriority(GetCurrentThread(), 0x20000);
        }
        token.ThrowIfCancellationRequested();
        string message = new string(error).TrimEnd('\0');
        if (status == 2) throw new CoveredSourceNotRedundantException(message);
        if (status != 1) throw new ExportException(message);
        return decodeStart;
    }

    // Only MediaRemuxProof should use this admission path in production:
    // full registered original, exact standalone stage verification and
    // retained proof identity. Replay union remains on VerifyOrPack.
    internal static long VerifyCompleteOriginalForRemux(string media,string proof,long epoch,long firstUs,long lastUs,
        string? destination,CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        CaptureEngine.Initialize();
        var error=new char[1024];
        int status=qc_verify_complete_replay_for_remux(media,proof,epoch,firstUs,lastUs,destination,
            out long decodeStart,()=>token.IsCancellationRequested?1:0,error,error.Length);
        token.ThrowIfCancellationRequested();
        if(status!=1)throw new ExportException(new string(error).TrimEnd('\0'));
        return decodeStart;
    }

    internal sealed class CoveredSourceNotRedundantException(string message) : Exception(message);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int Cancel();

    [DllImport("MuninnCapture.dll", CharSet = CharSet.Unicode)]
    private static extern int qc_verify_complete_replay_for_remux(
        string media,string proof,long epoch,long fromUs,long toUs,string? destination,
        out long decodeStartUs,Cancel cancelled,[Out] char[] error,int errorLength);

    [DllImport("MuninnCapture.dll", CharSet = CharSet.Unicode)]
    private static extern int qc_combine_shared_replay_with_covered(
        [MarshalAs(UnmanagedType.LPArray, ArraySubType = UnmanagedType.LPWStr)] string[] media,
        [MarshalAs(UnmanagedType.LPArray, ArraySubType = UnmanagedType.LPWStr)] string[] proofs,
        int count, int covered, long epoch, long fromUs, long toUs, string? destination, out long decodeStartUs, Cancel cancelled,
        [Out] char[] error, int errorLength);
}
