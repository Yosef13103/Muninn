using Muninn.Gallery;
using Muninn.Library;
using Muninn.Media;
using System.Text.Json;

namespace Muninn.Web;

internal sealed record WebExportJob(string Id, string Name, string State, double? Progress, string? Message, bool Share = false);
internal sealed class WebEditorService(LibraryPageService library, MediaJobs jobs, Action? published = null,
    Func<string, CancellationToken, Task>? indexPublished = null, EditorReplacement? replacement = null, Func<string,bool>? recoveryAllowed = null, Func<string,FileStamp?,CancellationToken,Task>? recoveryIndex = null)
{
    private static readonly SemaphoreSlim WaveformSlots = new(2, 2);
    private readonly VerifiedWaveformCache _waveforms = new();

    /// <summary>Optional: held only while a replacement or undo swaps files and refreshes the index,
    /// never during the encode. A host that drains its own readers before a swap supplies it.</summary>
    internal Func<CancellationToken, Task<IDisposable>>? CommitExclusivity { get; init; }
    internal Func<string, CancellationToken, Task<MediaInfo>>? PendingReplayProbe { get; init; }
    internal PendingReplayOutput? PendingOutput { get; init; }
    private bool CanPublish(MediaSource source, MediaSource[] sources) =>
        PendingOutput != null ? sources.Length == 1 && sources[0] == source && PendingOutput.Allows(source) :
        library.CanEditPath(source.Path) && library.CanUseSharedSources(sources);
    private void RequirePublishedSource()
    {
        if (PendingReplayProbe != null) throw new ExportException("A pending replay cannot be published from staging.");
    }

    internal async Task<float[]> WaveformAsync(string id, int index, CancellationToken token)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(TimeSpan.FromSeconds(45));
        var ct = deadline.Token;
        await WaveformSlots.WaitAsync(ct);
        try
        {
            var (source, _) = await library.ResolveEditAsync(id, ct);
            var sources = ResolveSources(source);
            using var reads = MediaSource.HoldVerifiedReads(sources, ct);
            // Resolve and hold current exact identity even on a cache hit.
            // Shared replays have a virtual timeline and are deliberately uncached.
            bool cacheable = sources.Length == 1 && !Muninn.Recording.SharedReplayManifest.IsManifest(source.Path);
            if (cacheable && _waveforms.Get(source, index) is { } cached)
            {
                ct.ThrowIfCancellationRequested();
                return cached;
            }
            var info = await ProbeAsync(source, sources, ct);
            if (!info.EditableAudio.Any(a => a.Index == index) || info.Duration is <= 0 or > 3600)
                throw new BridgeException(BridgeError.Unavailable("Waveform is unavailable for this track or duration."));
            var data = new WaveformData(info.Duration);
            await Waveform.ExtractAsync(source.Path, index, data, () => { }, ct, sources);
            ct.ThrowIfCancellationRequested();
            if (!data.IsComplete) throw new BridgeException(BridgeError.Unavailable("The audio could not be decoded."));
            var (peaks, count) = data.Snapshot();
            if (count == 0) throw new BridgeException(BridgeError.Unavailable("The audio has no decoded samples."));
            // Bound bridge payload and keep true peak maxima over source-time bins.
            int bins = Math.Min(768, count);
            var result = new float[bins];
            for (int i = 0; i < count; i++)
            {
                int bin = Math.Min(bins - 1, (int)((long)i * bins / count));
                result[bin] = Math.Max(result[bin], peaks[i]);
            }
            ct.ThrowIfCancellationRequested();
            if (cacheable) _waveforms.Put(source, index, result);
            return result;
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        {
            throw new BridgeException(BridgeError.Unavailable("Waveform generation timed out."));
        }
        finally { WaveformSlots.Release(); }
    }

    internal Task<EditSourceInfo> InspectAsync(string id, CancellationToken token) =>
        InspectAsync(id, token, null);

    internal async Task<EditSourceInfo> InspectAsync(string id, CancellationToken token, WatchInspection? inspection)
    {
        var (source, details) = await library.ResolveEditAsync(id, token, inspection);
        var sources = ResolveSources(source);
        using var reads = MediaSource.HoldVerifiedReads(sources, token);
        var media=await ProbeAsync(source,sources,token,inspection,id);
        // Sidecar defaults are bound to the currently verified media, not current
        // endpoint settings or a filename-only lookup. Indexed annotations win.
        var defaults=Muninn.Recording.RecordingAudioMix.WithSavedDefaults(details,
            ClipDetailsStore.Read(new FileInfo(source.Path),details.Game,details.CapturedAt));
        token.ThrowIfCancellationRequested();
        return EditorExportService.Describe(media,defaults);
    }

    internal async Task<AutomaticCropPlan> PreviewAutomaticCropAsync(string id, EditSelection selection,
        bool preserveOverlays, IProgress<double> progress, CancellationToken token)
    {
        var (source, _) = await library.ResolveEditAsync(id, token);
        return await Task.Run(() => AutomaticCropExport.AnalyzeAsync(source, selection, preserveOverlays, progress, token), token);
    }

    internal async Task<WebExportJob> SubmitAsync(string id, EditSelection selection, CancellationToken token, bool share = false, int? partNumber = null, SharingProfile? shareProfile = null, string? exportDestination = null,ExportSizeChoice? sizeChoice=null,bool mixAudio=true, MediaSource? previewSource=null)
    {
        if (PendingOutput == null) RequirePublishedSource();
        if(sizeChoice is {Valid:false}||share&&sizeChoice!=null)throw new ExportException("Invalid one-time export size.");
        if(shareProfile is {} selected && (!share || selected.Id==Guid.Empty || !SharingProfiles.ValidName(selected.Name) || !TargetSizeExport.IsValidLimit(selected.LimitMB)))
            throw new ExportException("Invalid share profile.");
        var (source, details) = await library.ResolveEditAsync(id, token);
        var sources = ResolveSources(source);
        using var reads = MediaSource.HoldVerifiedReads(sources, token);
        if (previewSource != null && previewSource != source)
            throw new ExportException("The video changed. Preview the crop again before exporting.");
        var media = await ProbeAsync(source, sources, token);
        if (PendingOutput != null && !CanPublish(source, sources))
            throw new ExportException("The transfer source changed.");
        string directory = PendingOutput?.Directory ?? Path.GetDirectoryName(source.Path)!;
        bool archiveOutput = PendingOutput != null && !share && exportDestination == null;
        using var outputPin = archiveOutput ? PendingOutput!.PinDirectory() : null;
        if (PendingOutput == null || archiveOutput) MediaProcessing.RequireSafeDirectory(directory);
        // Share is its own H.264 MP4 workflow, independent of local export format.
        // Reject unknown format/encoder choices before normalizing a valid share.
        var requested=EditorExportService.OutputContainer(selection.Format,Path.GetExtension(source.Path).ToLowerInvariant());
        _=EditorExportService.OutputEncoder(requested,selection.NativeEncoder);
        if(share)selection=selection with{Format="mp4",NativeEncoder=null};
        var container=share?Containers.Mp4:requested;
        string extension=container.Extension;
        if(!share&&container.HasVideo)
        {
            var encoder=EditorExportService.OutputEncoder(container,selection.NativeEncoder,selection.Format=="source"?media.Video?.Codec:null);
            var available=await VideoEncoders.GetAvailableAsync().WaitAsync(token);
            if(!available.Contains(encoder)&&selection.NativeEncoder==null)
                encoder=VideoEncoders.All.FirstOrDefault(e=>e.Export&&!e.Hardware&&available.Contains(e.Id)&&container.VideoFamilies.Contains(e.Family))?.Id??encoder;
            if(!available.Contains(encoder))throw new ExportException("The selected encoder is unavailable on this computer.");
            selection=selection with{NativeEncoder=encoder};
        }
        string stem = ClipNaming.Stem(AppSettings.Current.ClipFilenameTemplate, details.Game, details.CapturedAt.ToLocalTime(), details.Title);
        if (partNumber is int part && (part < 1 || part > MediaRanges.MaxCount || selection.Ranges.Length != 1 || share))
            throw new ExportException("Invalid separate-part export.");
        int ordinal = 0;
        string NextCandidate()
        {
            token.ThrowIfCancellationRequested();
            return ClipNaming.EditedCandidate(directory, stem, extension, ++ordinal, partNumber);
        }
        // Explicit native Save As uses the same verified source and transactional
        // publication. It never replaces an existing file or changes the edit/default.
        string destination = NextCandidate();
        if(exportDestination!=null)
        {
            if(share||partNumber!=null||!Path.IsPathFullyQualified(exportDestination))
                throw new ExportException("Choose a destination for one combined export.");
            destination=Path.GetFullPath(exportDestination);
            var target=Path.GetDirectoryName(destination)!;
            PendingOutput?.CheckDestination(destination);
            if(!string.Equals(Path.GetExtension(destination),extension,StringComparison.OrdinalIgnoreCase)||
                !Directory.Exists(target)||ManagedLibraryArea.Contains(destination)||
                Path.GetFileNameWithoutExtension(destination).EndsWith(".partial",StringComparison.OrdinalIgnoreCase)||
                Path.GetFileNameWithoutExtension(destination).EndsWith(".tmp",StringComparison.OrdinalIgnoreCase)||
                Path.GetFileNameWithoutExtension(destination).EndsWith(".part",StringComparison.OrdinalIgnoreCase)||
                Path.GetFileNameWithoutExtension(destination).EndsWith(".temp",StringComparison.OrdinalIgnoreCase)||
                ClipLibrary.IsMomentsPath(destination)||ClipLibrary.IsSourcePoolPath(destination)||ClipLibrary.IsRetainedReplayPath(destination)||ClipLibrary.IsSharedCopyPath(destination)||
                LibraryFiles.InspectPath(destination,directory:false)!=ClipAvailability.Missing||
                !NativeUi.NativePreviewGate.PermitsPath(destination,directory:false,allowMissing:true))
                throw new ExportException("Choose a new, available filename with the selected format.");
            MediaProcessing.RequireSafeDirectory(target);
            Muninn.Recording.SharedReplaySourceProtection.RequireMutable(destination);
        }
        var sounds=selection.ExternalSounds;
        if(!EditorSound.ValidCollection(sounds,media.Duration))throw new ExportException("Invalid added sound collection.");
        if(sounds.Count!=0&&(sounds.Any(sound=>sources.Any(s=>s.Stamp.Identity==sound.Source.Stamp.Identity))||Muninn.Recording.SharedReplayManifest.IsManifest(source.Path)))
            throw new ExportException("Added sound needs distinct local audio sources and an ordinary video clip.");
        var soundPin=MediaSource.HoldVerifiedPaths(sounds.Select(s=>s.Source).ToArray(),token);
        using var soundReads=soundPin.Reads;
        var verifiedSounds=new List<(string Path,AudioStreamInfo Info)>();
        for(int i=0;i<sounds.Count;i++)
            verifiedSounds.Add((soundPin.Paths[i],await sounds[i].VerifyAsync(soundPin.Paths[i],media.Duration,token)));
        var jobSources=sources.Concat(sounds.Select(s=>s.Source)).Distinct().ToArray();
        var plan = EditorExportService.Plan(media, details, selection, destination,verifiedSounds,sizeChoice,mixAudio:share||mixAudio);
        // Exported samples already contain the selected gains; do not reapply recording defaults on reopen.
        var exported = RangeExportDetails.ForExport(details, plan) with { InitialAudioMix = null };
        var (current, _) = await library.ResolveEditAsync(id, token);
        if (current != source) throw new BridgeException(BridgeError.NotFound());
        token.ThrowIfCancellationRequested();
        if (share)
        {
            var profile = shareProfile ?? SharingProfiles.Default(AppSettings.Current);
            var queued = ClipSharing.SubmitShare(source.Path, profile, plan, jobs, source,
                () => CanPublish(source, sources), sources, sounds.Count==0?null:sounds.Select(s=>s.Source).ToArray(), pending: PendingOutput);
            return Map(jobs.Snapshot().Single(j => j.Id == queued.Id));
        }
        // Separate Parts and repeated clicks can enter the queue before the first
        // file exists. Only generated names may advance on a reservation race.
        while (true)
        {
            if (exportDestination == null)
                while (jobs.DestinationTaken(destination)) destination = NextCandidate();
            try
            {
                var submission = jobs.Submit(ExportRequest(destination));
                return new(submission.Id.ToString("N"), Path.GetFileName(destination), "queued", null, null);
            }
            catch (ExportException) when (exportDestination == null)
            {
                // Check after Enqueue's finally releases our own lease. An exception
                // filter would mistake a full or closing queue for a name collision.
                if (!jobs.DestinationTaken(destination)) throw;
                destination = NextCandidate();
            }
        }

        MediaJobRequest ExportRequest(string path) => new(Path.GetFileName(path), false, jobSources, path, async (job, ct) =>
        {
            if (!CanPublish(source, sources))
                throw new ExportException("The source is no longer in the configured library.");
            using var destinationPin = archiveOutput ? PendingOutput!.PinDirectory() : null;
            using var pinned = MediaSource.HoldVerifiedReads(jobSources, ct);
            using var prepared = Muninn.Recording.SharedReplayManifest.IsManifest(source.Path)
                ? await Muninn.Recording.SharedReplayMaterializer.PrepareAsync(source.Path, job, ct, sources)
                : null;
            var physicalPlan = prepared != null
                ? EditorExportService.RemapMaterialized(plan, await MediaInfo.ProbeAsync(prepared.Path, ct, localOnly: true))
                : plan;
            var output = await EditorExportService.ProcessExportAsync(path, physicalPlan, exported, null, job, ct);
            // Publication is the commit point. Index failure cannot unpublish a video.
            try
            {
                if (indexPublished != null && LibraryFiles.EligibleFile(output) && (exportDestination == null ||
                    (PendingOutput != null ? recoveryAllowed?.Invoke(output) == true : library.CanEditPath(output))))
                {
                    using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(30));
                    await indexPublished(output, deadline.Token);
                }
            }
            catch (Exception ex) { Log.Failure(DiagnosticCategory.Library, "Export published; index refresh incomplete", ex); }
            try
            {
                library.Invalidate();
                published?.Invoke();
            }
            catch (Exception ex) { Log.Failure(DiagnosticCategory.Library, "Export published; notification failed", ex); }
            return output;
        }) { PendingSource = PendingOutput };
    }

    // Original Muninn offered a saved-source share independently of the draft.
    internal async Task<WebExportJob> SubmitSavedShareAsync(string id,SharingProfile profile,CancellationToken token)
    {
        var queued = await QueueSavedShareAsync(id, profile, token);
        return Map(jobs.Snapshot().Single(j=>j.Id==queued.Id));
    }

    internal async Task<(Guid Id, Task<MediaJobView> Completion)> QueueSavedShareAsync(
        string id, SharingProfile profile, CancellationToken token, bool phoneCompatible = false)
    {
        if (PendingOutput == null) RequirePublishedSource();
        if(profile.Id==Guid.Empty||!SharingProfiles.ValidName(profile.Name)||!TargetSizeExport.IsValidLimit(profile.LimitMB))
            throw new ExportException("Invalid share profile.");
        var (source,_)=await library.ResolveEditAsync(id,token);
        var sources=ResolveSources(source);
        using var reads=MediaSource.HoldVerifiedReads(sources,token);
        var (current,_)=await library.ResolveEditAsync(id,token);
        if(current!=source)throw new BridgeException(BridgeError.NotFound());
        token.ThrowIfCancellationRequested();
        return ClipSharing.SubmitShare(source.Path,profile,null,jobs,source,
            ()=>CanPublish(source,sources),sources,
            phoneCompatible: phoneCompatible, pending: PendingOutput);
    }

    // An external application cannot decode a logical replay manifest or inherit our read
    // lease. Hand it only an ordinary saved clip, verified and held through the launch call.
    // The external application owns its subsequent reads; no draft or association changes.
    internal async Task OpenSavedExternalAsync(string id,string? executable,CancellationToken token,Action<System.Diagnostics.ProcessStartInfo> launch)
    {
        RequirePublishedSource();
        var (source,_) = await library.ResolveEditAsync(id,token);
        if(Muninn.Recording.SharedReplayManifest.IsManifest(source.Path))
            throw new ExportException("Export this shared replay as a video before opening it in an external player.");
        using var held=MediaSource.HoldVerifiedReads([source],token);
        var (current,_) = await library.ResolveEditAsync(id,token);
        if(current!=source||!library.CanEditPath(source.Path))throw new BridgeException(BridgeError.NotFound());
        token.ThrowIfCancellationRequested();
        var start=Muninn.Shell.ExternalPlayer.BuildStartInfo(source.Path,executable);
        launch(start);
    }

    // Explicit ordered concatenation is distinct from recorder replay-overlap admission.
    internal async Task<WebExportJob> SubmitMontageAsync(IReadOnlyList<string> ids, string title, bool software, CancellationToken token)
    {
        RequirePublishedSource();
        title = title.Trim();
        if (ids.Count is < 2 or > 16 || ids.Distinct(StringComparer.Ordinal).Count() != ids.Count ||
            title.Length is < 1 or > 80 || title.Any(char.IsControl))
            throw new ExportException("Choose 2–16 different clips and a valid title.");
        var ordered = new List<(string Id, MediaSource Source, ClipDetails Details, MediaSource[] Sources)>();
        foreach (var id in ids)
        {
            var (source, details) = await library.ResolveEditAsync(id, token);
            ordered.Add((id, source, details, ResolveSources(source)));
        }
        if (ordered.Select(x => x.Source.Path).Distinct(StringComparer.OrdinalIgnoreCase).Count() != ids.Count)
            throw new ExportException("The same recording cannot appear twice.");
        var sources = ordered.SelectMany(x => x.Sources).Distinct().ToArray();
        if (sources.Select(x => x.Path).Distinct(StringComparer.OrdinalIgnoreCase).Count() != sources.Length)
            throw new ExportException("A source changed while preparing the montage.");
        using var verified = MediaSource.HoldVerifiedReads(sources, token);
        foreach (var item in ordered)
        {
            var (current, _) = await library.ResolveEditAsync(item.Id, token);
            if (current != item.Source) throw new BridgeException(BridgeError.NotFound());
        }
        var directory = Path.GetDirectoryName(ordered[0].Source.Path)!;
        MediaProcessing.RequireSafeDirectory(directory);
        var game = ordered.All(x => x.Details.Game == ordered[0].Details.Game) ? ordered[0].Details.Game : "Montage";
        var detailsOut = new ClipDetails(DateTimeOffset.UtcNow, game, title);
        var destination = ClipNaming.AvailablePath(directory,
            ClipNaming.Stem(AppSettings.Current.ClipFilenameTemplate, game, detailsOut.CapturedAt.ToLocalTime(), title), ".mp4");
        bool Allowed() => ordered.All(x => library.CanEditPath(x.Source.Path)) && library.CanUseSharedSources(sources);
        if (!Allowed()) throw new ExportException("A selected source is outside the configured library.");
        token.ThrowIfCancellationRequested();
        var submission = jobs.Submit(new(Path.GetFileName(destination), false, sources, destination, async (job, ct) =>
        {
            if (!Allowed()) throw new ExportException("A selected source is no longer available.");
            using var pinned = MediaSource.HoldVerifiedReads(sources, ct);
            var leases = new List<IDisposable>();
            string output;
            try
            {
                var media = new List<MediaInfo>();
                foreach (var item in ordered)
                {
                    string path;
                    if (Muninn.Recording.SharedReplayManifest.IsManifest(item.Source.Path))
                    {
                        var prepared = await Muninn.Recording.SharedReplayMaterializer.PrepareAsync(item.Source.Path, null, ct, item.Sources);
                        leases.Add(prepared);
                        path = prepared.Path;
                    }
                    else
                    {
                        var stable = MediaSource.HoldVerifiedPaths([item.Source], ct);
                        leases.Add(stable.Reads);
                        path = stable.Paths[0];
                    }
                    var info = await MediaInfo.ProbeAsync(path, ct, localOnly: true);
                    if (info.Video == null || !double.IsFinite(info.Duration) || info.Duration <= 0)
                        throw new ExportException("Every selected clip needs readable video.");
                    media.Add(info);
                }
                var names = Montage.TrackNames(media, hybridAudio: true);
                var duration = media.Sum(m => m.Duration);
                if (duration > 3600 || names.Count > 16 || names.Any(ExportBuilder.IsReservedMixTitle))
                    throw new ExportException("Montage duration or audio layout exceeds the supported limits.");
                MediaProcessing.RequireSafeDirectory(directory);
                MediaProcessing.CheckFreeSpace(directory, media.Sum(m => m.Size));
                var encoder = software ? VideoEncoders.Find("libx264")! :
                    Montage.ChooseEncoder(await VideoEncoders.GetAvailableAsync().WaitAsync(ct));
                output = await MontagePublication.PublishAsync(destination, detailsOut, async stage =>
                {
                    await job.EncodeAsync(encoder.Id, async () =>
                    {
                        await Montage.ExportAsync(media, null, encoder, stage, new ProgressCallback<double>(p => job.Progress(1, p)), ct, hybridAudio: true, deletePartial: false);
                        return true;
                    }, ct);
                    job.Validating();
                    var actual = await MediaInfo.ProbeAsync(stage, ct, localOnly: true);
                    var first = media[0].Video!;
                    if (actual.Video == null || actual.Video.Width != (first.Width & ~1) ||
                        actual.Video.Height != (first.Height & ~1) || Math.Abs(actual.Duration - duration) > 0.5 ||
                        !actual.EditableAudio.Select(a => a.DisplayName).SequenceEqual(names) ||
                        (names.Count > 1 && actual.PlaybackMix == null))
                        throw new ExportException("Montage validation failed before publication.");
                    if (!Allowed()) throw new ExportException("A selected source is no longer available.");
                    MediaProcessing.RequireSafeDirectory(directory);
                }, job, indexPublished, () => { library.Invalidate(); published?.Invoke(); }, ct);
            }
            finally
            {
                for (int i = leases.Count - 1; i >= 0; i--) leases[i].Dispose();
            }
            return output;
        }));
        return new(submission.Id.ToString("N"), Path.GetFileName(destination), "queued", null, null);
    }

    internal bool CanReplace => replacement != null;

    internal async Task<WebExportJob> ReplaceAsync(string id, EditSelection selection, CancellationToken token,ExportSizeChoice? sizeChoice=null)
    {
        if(sizeChoice is {Valid:false})throw new ExportException("Invalid one-time export size.");
        if(selection.HasSounds)throw new ExportException("Use Export as new clip when adding an external sound.");
        if (replacement == null) throw new BridgeException(BridgeError.UnsupportedMethod());
        var (source, details) = await library.ResolveEditAsync(id, token);
        var sources = ResolveSources(source);
        using var reads = MediaSource.HoldVerifiedReads(sources, token);
        // The index carries annotations, but the verified media sidecar owns the recorded mix.
        // Preserve it only in the reversible original receipt.
        var originalDetails = Muninn.Recording.RecordingAudioMix.WithSavedDefaults(details,
            ClipDetailsStore.Read(new FileInfo(source.Path), details.Game, details.CapturedAt));
        bool shared = Muninn.Recording.SharedReplayManifest.IsManifest(source.Path);
        string ext = shared ? (selection.Format == "mkv" ? ".mkv" : ".mp4") : Path.GetExtension(source.Path).ToLowerInvariant();
        // Reversible replacement retains the ordinary source container.
        if (ext is not (".mkv" or ".mp4" or ".mov" or ".webm" or ".m4v")) throw new ExportException("This container cannot be replaced.");
        var replacementFormat=ext==".m4v"?"mp4":ext[1..];
        var replacementContainer=EditorExportService.OutputContainer(replacementFormat);
        var replacementEncoder=selection.NativeEncoder;
        if(replacementEncoder!=null&&(VideoEncoders.Find(replacementEncoder) is not {} candidate||!replacementContainer.VideoFamilies.Contains(candidate.Family)))
            replacementEncoder=null;
        var actualEncoder=EditorExportService.OutputEncoder(replacementContainer,replacementEncoder);
        if(!(await VideoEncoders.GetAvailableAsync().WaitAsync(token)).Contains(actualEncoder))
            throw new ExportException("The replacement encoder is unavailable.");
        string destination = shared ? Path.ChangeExtension(source.Path,ext) : source.Path;
        if (shared && Path.Exists(destination)) throw new ExportException("A clip with that name already exists.");
        var media = await ProbeAsync(source,sources,token);
        // Calculate the adaptive budget after the final hybrid audio layout is known.
        var plan = EditorExportService.Plan(media,details,selection with { Format = replacementFormat,NativeEncoder=replacementEncoder },destination,sizeChoice:new ExportSizeChoice(null,false));
        plan = plan with { HybridAudio = plan.Tracks.Count > 1, MergeAudio = true };
        var limit=sizeChoice==null?selection.SizeMB:sizeChoice.LimitMB;
        if (limit is double cap) plan = TargetSizeExport.Plan(plan,cap,adaptive:sizeChoice?.Adaptive==true);
        var exported = RangeExportDetails.ForExport(details,plan) with { InitialAudioMix = null };
        var (current,_) = await library.ResolveEditAsync(id,token);
        if (current != source) throw new BridgeException(BridgeError.NotFound());
        token.ThrowIfCancellationRequested();
        MediaStaging? staging = null;
        var submission = jobs.Submit(new MediaJobRequest("Replace " + Path.GetFileName(source.Path),false,sources,destination,async (job,ct) =>
        {
            if (!library.CanEditPath(source.Path) || !library.CanUseSharedSources(sources)) throw new ExportException("The source is no longer available.");
            using var prepared = shared ? await Muninn.Recording.SharedReplayMaterializer.PrepareAsync(source.Path,job,ct,sources) : null;
            var physical = prepared == null ? plan : EditorExportService.RemapMaterialized(plan,await MediaInfo.ProbeAsync(prepared.Path,ct,localOnly:true));
            // Stage in Muninn storage, never beside the clip. A cross-volume replacement also
            // keeps a verified copy of the original there and writes the edit back to the clip's volume.
            long ceiling = physical.SizeCeilingBytes ?? physical.Media.Size;
            string storage = replacement.StagingDirectory(source.Path);
            bool sameVolume = Muninn.Library.LibraryFiles.RootVolume(storage) == Muninn.Library.LibraryFiles.RootVolume(Path.GetDirectoryName(destination)!);
            MediaProcessing.CheckFreeSpace(storage, sameVolume ? ceiling : ceiling + source.Stamp.Bytes);
            if (!sameVolume) MediaProcessing.CheckFreeSpace(Path.GetDirectoryName(destination)!, ceiling);
            staging = MediaStaging.Reserve(storage,ext);
            await EditorExportService.EncodeExportAsync(physical with { OutputPath = staging.Path },physical.SizeCeilingBytes ?? physical.Media.Size,null,job,ct);
            return staging.Path;
        })
        {
            AdditionalDestinations = shared ? [source.Path] : [],
            Cleanup = () => staging?.Dispose(),
            Replace = async (stage,ct) =>
            {
                using var exclusive = CommitExclusivity is { } gate ? await gate(ct) : null;
                if (!library.CanEditPath(source.Path) || !library.CanUseSharedSources(sources)) throw new ExportException("The source is no longer available.");
                var receipt = replacement.Commit(source,destination,stage,originalDetails,exported,ct);
                await RefreshReplacementAsync(destination,receipt);
                return destination;
            }
        });
        return new(submission.Id.ToString("N"),Path.GetFileName(destination),"queued",null,null);
    }

    internal async Task<object> ReplacementsAsync(CancellationToken token)
    {
        if (replacement == null) throw new BridgeException(BridgeError.UnsupportedMethod());
        return new { items = await Task.Run(() => replacement.Inventory(recoveryAllowed ?? library.CanEditPath).Take(64)
            .ToArray(),token) };
    }

    internal Task<WebExportJob> UndoReplacementAsync(string id,CancellationToken token)
    {
        if (replacement == null || !Guid.TryParseExact(id,"N",out var key) ||
            replacement.Available(library.CanEditPath).FirstOrDefault(r=>r.Id==key) is not { } r)
            throw new BridgeException(BridgeError.NotFound());
        token.ThrowIfCancellationRequested();
        var edited = MediaSource.Capture(r.Output);
        var backup = MediaSource.Capture(r.Backup);
        var submission = jobs.Submit(new MediaJobRequest("Undo " + Path.GetFileName(r.Output),false,[edited,backup],r.Original,
            (_,ct)=>{ct.ThrowIfCancellationRequested();return Task.FromResult(r.Output);})
        {
            AdditionalDestinations = [r.Output,r.Backup],
            Replace = async (_,ct) =>
            {
                using var exclusive = CommitExclusivity is { } gate ? await gate(ct) : null;
                if (!library.CanEditPath(r.Output)) throw new ExportException("The edited clip is no longer available.");
                replacement.Undo(r,ct);
                await RefreshReplacementAsync(r.Original,r);
                return r.Original;
            }
        });
        return Task.FromResult(new WebExportJob(submission.Id.ToString("N"),Path.GetFileName(r.Original),"queued",null,null));
    }

    private async Task RefreshReplacementAsync(string path, EditorReplacement.Receipt receipt)
    {
        try
        {
            if(recoveryIndex != null && replacement != null)
            {
                using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(30));
                await replacement.ReconcileIndexAsync(receipt,recoveryIndex,deadline.Token);
            }
            else if(indexPublished != null)
            {
                using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(30));
                await indexPublished(path,deadline.Token);
            }
        }
        catch(Exception ex) { Log.Failure(DiagnosticCategory.Library,"Replacement published; index refresh incomplete",ex); }
        try { library.Invalidate(); published?.Invoke(); }
        catch(Exception ex) { Log.Failure(DiagnosticCategory.Library,"Replacement notification incomplete",ex); }
    }

    private MediaSource[] ResolveSources(MediaSource source)
    {
        var sources = MediaProcessing.Sources(source.Path, null);
        if (sources[0] != source || !library.CanUseSharedSources(sources))
            throw new ExportException("The media or its referenced sources are no longer available.");
        return sources;
    }

    private async Task<MediaInfo> ProbeAsync(MediaSource source, MediaSource[] sources, CancellationToken token,
        WatchInspection? inspection = null, string? id = null)
    {
        if (!Muninn.Recording.SharedReplayManifest.IsManifest(source.Path))
        {
            var held = MediaSource.HoldVerifiedPaths([source], token);
            using var reads = held.Reads;
            if (id != null && inspection?.Take(library, id, source, held.Paths[0]) is { } fresh)
                return fresh;
            if (PendingReplayProbe != null) return await PendingReplayProbe(held.Paths[0], token);
            return await MediaInfo.ProbeAsync(held.Paths[0], token, localOnly: true);
        }
        var manifest = Muninn.Recording.SharedReplayManifest.Read(source.Path);
        var resolved = manifest.ResolveSources(source.Path, AppSettings.Current);
        if (resolved.Any(s => !sources.Contains(s))) throw new ExportException("Shared media changed.");
        var physical = MediaSource.HoldVerifiedPaths(resolved, token);
        using var heldReads = physical.Reads;
        var infos = new List<MediaInfo>();
        foreach (var path in physical.Paths)
            infos.Add(await MediaInfo.ProbeAsync(path, token, localOnly: true));
        return EditorExportService.DescribeShared(manifest, source.Path, physical.Paths, infos);
    }

    internal WebExportJob[] Snapshot() => jobs.Snapshot().Select(Map).ToArray();
    internal void Cancel(string id)
    {
        if (!Guid.TryParseExact(id, "N", out var job) || !jobs.Snapshot().Any(j => j.Id == job))
            throw new BridgeException(BridgeError.NotFound());
        jobs.Cancel(job);
    }

    internal async Task CopyShareAsync(string id, CancellationToken token)
    {
        if (!Guid.TryParseExact(id, "N", out var job) ||
            jobs.Snapshot().SingleOrDefault(j => j.Id == job && j.Share && j.State == MediaJobState.Completed)?.Output is not { } output)
            throw new BridgeException(BridgeError.NotFound());
        token.ThrowIfCancellationRequested();
        if (!await ClipSharing.CopyVerifiedShareAsync(output))
            throw new BridgeException(BridgeError.Unavailable("The prepared share is no longer available or could not be copied."));
    }

    private static WebExportJob Map(MediaJobView j) => new(j.Id.ToString("N"), j.Name,
        j.State.ToString().ToLowerInvariant(), j.Progress,
        j.State == MediaJobState.Failed ? (j.Import ? (j.Message == WebLibraryImport.IndexIncomplete ? j.Message : "Import failed. Check the source, filename, destination and free space.") : j.Share ? "Share preparation failed." : "Export failed. Check the source and export settings.") :
        j.State == MediaJobState.Completed ? j.Message : null, j.Share);

    internal static (string Id, EditSelection Selection) Parse(JsonElement p)
    {
        static BridgeException Invalid() => new(BridgeError.InvalidParams("Invalid edit selection."));
        static void Exact(JsonElement e, params string[] names)
        {
            if (e.ValueKind != JsonValueKind.Object) throw Invalid();
            var keys = e.EnumerateObject().Select(x => x.Name).ToArray();
            if (keys.Length != names.Length || keys.Distinct(StringComparer.Ordinal).Count() != keys.Length ||
                keys.Any(k => !names.Contains(k, StringComparer.Ordinal))) throw Invalid();
        }
        static double Number(JsonElement e)
        {
            if (e.ValueKind != JsonValueKind.Number || !e.TryGetDouble(out double d) || !double.IsFinite(d)) throw Invalid();
            return d;
        }
        static int Integer(JsonElement e)
        {
            if (e.ValueKind != JsonValueKind.Number || !e.TryGetInt32(out int n)) throw Invalid();
            return n;
        }
        static string Text(JsonElement e, int limit)
        {
            if (e.ValueKind != JsonValueKind.String || e.GetString() is not { Length: > 0 } s || s.Length > limit) throw Invalid();
            return s;
        }
        Exact(p, "id", "ranges", "crop", "tracks", "format", "quality", "sizeMB");
        var rs = p.GetProperty("ranges");
        var ts = p.GetProperty("tracks");
        if (rs.ValueKind != JsonValueKind.Array || rs.GetArrayLength() is < 1 or > 64 ||
            ts.ValueKind != JsonValueKind.Array || ts.GetArrayLength() > 64) throw Invalid();
        var ranges = rs.EnumerateArray().Select(r => { Exact(r, "start", "end"); return new MediaRange(Number(r.GetProperty("start")), Number(r.GetProperty("end"))); }).ToArray();
        var tracks = ts.EnumerateArray().Select(t => { Exact(t, "index", "gain"); return new EditTrack(Integer(t.GetProperty("index")), Number(t.GetProperty("gain"))); }).ToArray();
        var raw = p.GetProperty("crop");
        EditCrop? crop = null;
        if (raw.ValueKind != JsonValueKind.Null)
        {
            Exact(raw, "x", "y", "w", "h");
            crop = new(Integer(raw.GetProperty("x")), Integer(raw.GetProperty("y")), Integer(raw.GetProperty("w")), Integer(raw.GetProperty("h")));
        }
        var size = p.GetProperty("sizeMB");
        var format=Text(p.GetProperty("format"),16);
        if(format is not ("mp4" or "mkv"))throw Invalid();
        return (Text(p.GetProperty("id"), 256), new(ranges, crop, tracks, format,
            Text(p.GetProperty("quality"), 16), size.ValueKind == JsonValueKind.Null ? null : Number(size)));
    }
}
