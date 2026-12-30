using Muninn.Web;
using Muninn.Library;
using Muninn.Media;
using Muninn.Gallery;
using System.Windows.Media.Imaging;
namespace Muninn.NativeUi;

/// <summary>Native presentation adapter over the same authoritative index, verified source registry,
/// annotations and editor services as WebView2. No browser transport or independent database.</summary>
internal sealed partial class NativeLibrarySession : IDisposable
{
    private readonly SessionMediaRegistry registry = new();
    private readonly EditorReplacement replacement = new(Path.Combine(AppProfile.LocalDirectory,"editor-replacements"),
        _ => EditorReplacement.PrepareStorage(AppSettings.Current.ClipsFolder))
        { Rebind = PersonalLibrary.Current.RebindReplacedMediaAsync };
    private readonly NativeTrashJournal trash = new(Path.Combine(AppProfile.LocalDirectory,"native-trash"),
        path=>SavedRecordingFolders.RootFor(AppSettings.Current,path));
    private readonly SemaphoreSlim readAdmission=new(1,1),readSlots=new(4,4);
    private int mutationActive;
    internal bool MutationActive=>Volatile.Read(ref mutationActive)!=0;
    private async Task<T> ReadAsync<T>(Func<Task<T>> read,CancellationToken ct,ThumbnailReadLeases? holds=null)
    {
        await readAdmission.WaitAsync(ct).ConfigureAwait(false);
        try{await readSlots.WaitAsync(ct).ConfigureAwait(false);}finally{readAdmission.Release();}
        if(holds!=null)holds.Add(()=>readSlots.Release());
        try{return await read().ConfigureAwait(false);}finally{if(holds==null)readSlots.Release();}
    }
    // Drain presentation reads only for an actual mutation. Queued replacements
    // and the encode phase leave normal library navigation and previews available.
    private async Task<Action> AcquireMutationAsync(CancellationToken ct)
    {
        if(Interlocked.CompareExchange(ref mutationActive,1,0)!=0)
            throw new InvalidOperationException("Another library mutation is active.");
        int acquired=0;bool admission=false;
        void Release(){if(acquired>0)readSlots.Release(acquired);if(admission)readAdmission.Release();Volatile.Write(ref mutationActive,0);}
        try
        {
            await readAdmission.WaitAsync(ct).ConfigureAwait(false);admission=true;
            for(;acquired<4;acquired++)await readSlots.WaitAsync(ct).ConfigureAwait(false);
            return Release;
        }
        catch{Release();throw;}
    }
    private async Task<T> RunMutationAsync<T>(Func<Task<T>> action,CancellationToken ct)
    {
        var release=await AcquireMutationAsync(ct);
        try{return await action();}
        finally{release();}
    }
    // Ordinary Trash operations already verify/reserve their exact media identities.
    // Serialize their journal work separately; never wait for unrelated playback or heavy media jobs.
    private readonly SemaphoreSlim trashLane = new(1, 1);

    private async Task<T> RunTrashMutationAsync<T>(Func<Task<T>> work, CancellationToken ct)
    {
        await trashLane.WaitAsync(ct).ConfigureAwait(false);
        try { return await Task.Run(work, ct).ConfigureAwait(false); }
        finally { trashLane.Release(); }
    }

    private async Task<IDisposable> EnterReplacementCommitAsync(CancellationToken ct)
    {
        // A retained preview can keep a read slot until the user closes it. Do not
        // indefinitely gate navigation while waiting for those reads to drain.
        using var deadline=CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(TimeSpan.FromSeconds(3));
        try{return new MutationLease(await AcquireMutationAsync(deadline.Token).ConfigureAwait(false));}
        catch(OperationCanceledException) when(!ct.IsCancellationRequested)
        {
            throw new ExportException("Clip reads are still active. Stop playback or close the preview, then try again.");
        }
    }
    private sealed class MutationLease(Action release):IDisposable
    {
        private Action? held=release;
        public void Dispose()=>Interlocked.Exchange(ref held,null)?.Invoke();
    }
    private NativeReplayOverlapWorkflow OverlapWorkflow()=>new(Library,()=>PersonalLibrary.Current.ReplayOverlaps,
        ()=>AppSettings.Current,(id,ct)=>PersonalLibrary.Current.UndoReplayUnionAsync(id,ct));
    internal Task<Muninn.Recording.ReplayOverlap.Group[]> FindOverlapsAsync(string[]? ids,CancellationToken ct)=>
        ReadAsync(()=>OverlapWorkflow().FindAsync(ids,ct),ct);
    internal async Task<bool> UndoOverlapAsync(string id,CancellationToken ct)
    {
        var result=await RunMutationAsync(()=>Task.Run(()=>OverlapWorkflow().UndoAsync(id,ct),ct),ct);
        if(result)Published?.Invoke();return result;
    }
    internal sealed record TrashOperation(Guid BatchId,int Completed,string[] Errors,bool Cancelled)
    {
        // Clips this operation actually moved, so a partial failure can keep only the rest selected.
        internal string[] MovedIds { get; init; }=[];
    }
    internal Task<NativeTrashJournal.Entry[]> TrashInventoryAsync(CancellationToken ct)=>
        ReadAsync(()=>Task.Run(()=>trash.Inventory(RecoveryAllowed,ct,AppSettings.Current.TrashRetentionDays),ct),ct);
    // Both previews hold a verified read of the retained file. Neither restores,
    // indexes nor extends the retention of the clip.
    internal Task<BitmapImage?> TrashThumbnailAsync(Guid id,CancellationToken ct)=>
        ReadAsync(()=>Task.Run(async()=>{
            var (source,receipt)=trash.RetainedSource(id,RecoveryAllowed);
            byte[]? bytes;
            if(receipt.ReplayId!=null)
            {
                using var preview=trash.OpenRetainedReplay(id,RecoveryAllowed,ct);
                bytes=await ThumbnailCache.GetVerifiedAsync([preview.Retained,..preview.Sources],preview.Manifest.Duration,480,
                    seek=>ThumbnailCache.SharedThumbnailInput(preview.Manifest,preview.Paths,seek),ct).ConfigureAwait(false);
            }
            else
            {
                if(Muninn.Recording.SharedReplayManifest.IsManifest(receipt.Original))return null;
                var (paths,reads)=MediaSource.HoldVerifiedPaths([source],ct);
                using var held=reads;
                bytes=await ThumbnailCache.GetVerifiedAsync([source],receipt.Details.RecordedDurationSeconds,480,
                    seek=>(paths[0],seek),ct).ConfigureAwait(false);
            }
            if(bytes==null)return null;
            using var stream=new MemoryStream(bytes,false);
            var image=new BitmapImage();
            image.BeginInit();image.CacheOption=BitmapCacheOption.OnLoad;image.StreamSource=stream;image.EndInit();image.Freeze();
            return (BitmapImage?)image;
        },ct),ct);
    // The playback lease makes Restore and Delete Permanently refuse this clip until
    // the decoder releases it; the read slot makes a library mutation wait for it.
    internal Task PlayTrashAsync(Guid id,Action<System.Windows.Media.Imaging.BitmapSource> publish,CancellationToken ct)=>
        PlayTrashAsync(id,publish,ct,null);
    internal Task PlayTrashAsync(Guid id,Action<System.Windows.Media.Imaging.BitmapSource> publish,CancellationToken ct,Muninn.Mpv.MpvRetainedControls? controls)=>
        ReadAsync(async()=>{
            var (source,receipt)=trash.RetainedSource(id,RecoveryAllowed);
            bool initiallyExpired=TrashRetentionPolicy.ExpiresAt(receipt.TrashedAt,AppSettings.Current.TrashRetentionDays) is {} initial&&initial<=DateTimeOffset.UtcNow;
            void Validate()
            {
                var (current,live)=trash.RetainedSource(id,RecoveryAllowed);
                if(current!=source||live.Id!=receipt.Id||live.Original!=receipt.Original||live.ReplayId!=receipt.ReplayId||live.IndexId!=receipt.IndexId||live.AreaId!=receipt.AreaId||live.AreaRoot!=receipt.AreaRoot||live.AreaName!=receipt.AreaName||live.TrashedAt!=receipt.TrashedAt||
                    AppSettings.Current.TrashRetentionDays==0||
                    (!initiallyExpired&&TrashRetentionPolicy.ExpiresAt(live.TrashedAt,AppSettings.Current.TrashRetentionDays) is {} due&&due<=DateTimeOffset.UtcNow))
                    throw new ExportException("Retained playback is no longer available. Refresh Recently Deleted.");
            }
            if(receipt.ReplayId!=null)
            {
                using var preview=trash.OpenRetainedReplay(id,RecoveryAllowed,ct);
                await Task.Run(()=>Muninn.Mpv.MpvSoftwarePreview.Run(new PlaybackSource(preview.Input,null,null),publish,ct,fullClip:true,controls:controls,validate:Validate)).ConfigureAwait(false);
                return true;
            }
            if(Muninn.Recording.SharedReplayManifest.IsManifest(receipt.Original))
                throw new ExportException("The retained replay receipt cannot be verified.");
            using var lease=MediaOwnership.Current.TryAcquirePlayback(source,receipt.Id)
                ??throw new ExportException("Clip is in use by another media operation.");
            await Task.Run(()=>{
                var (paths,reads)=MediaSource.HoldVerifiedPaths([source],ct);
                Muninn.Mpv.MpvSoftwarePreview.Run(new PlaybackSource(paths[0],reads,null),publish,ct,fullClip:true,controls:controls,validate:Validate);
            }).ConfigureAwait(false);
            return true;
        },ct);
    internal async Task<TrashOperation> MoveToTrashAsync(string[] ids,CancellationToken ct)
    {
        static bool RetentionEnabled()=>AppSettings.Current.TrashRetentionDays!=0;
        const string disabled="Recently Deleted is disabled. Enable retention before moving clips to Trash.";
        if(!RetentionEnabled())throw new ExportException(disabled);
        var frozen=ids.ToArray();
        if(!NativeTrashSelection.CanConfirm(frozen.Length))throw new ArgumentException(NativeTrashSelection.LimitMessage);
        if(frozen.Distinct(StringComparer.Ordinal).Count()!=frozen.Length)
            throw new ArgumentException("Select distinct clips.");
        var result=await RunTrashMutationAsync(async()=>{
            // Admission may have awaited another Trash write. Recheck live policy.
            if(!RetentionEnabled())throw new ExportException(disabled);
            Guid batch=Guid.NewGuid();int moved=0;var errors=new List<string>();var movedIds=new List<string>();bool cancelled=false;
            foreach(var id in frozen)
            {
                try
                {
                    ct.ThrowIfCancellationRequested();
                    if(!RetentionEnabled()){errors.Add(disabled);break;}
                    var (source,details)=await Library.ResolveEditAsync(id,ct).ConfigureAwait(false);
                    await Task.Run(()=>trash.MoveAsync(batch,source,details,RecoveryAllowed,
                        (index,revision,media,token)=>PersonalLibrary.Current.ValidateTrashAsync(index,revision,media,token),ct,
                        RetentionEnabled),ct).ConfigureAwait(false);
                    registry.Retire(id); // successful move, under exclusive mutation admission
                    moved++;movedIds.Add(id);
                }
                catch(OperationCanceledException)when(ct.IsCancellationRequested){cancelled=true;break;}
                catch(Exception ex){Log.Failure(DiagnosticCategory.Library,"Trash move rejected",ex);errors.Add(ex is ExportException or LibraryConflictException?ex.Message:"Clip could not be moved safely.");}
            }
            if(moved>0)Library.Invalidate();return new TrashOperation(batch,moved,errors.ToArray(),cancelled){MovedIds=movedIds.ToArray()};
        },ct);
        if(result.Completed>0)Published?.Invoke();return result;
    }
    internal async Task<TrashOperation> UndoLastTrashAsync(CancellationToken ct)
    {
        var entries=await TrashInventoryAsync(ct).ConfigureAwait(false);
        if(entries.Length==0)return new TrashOperation(Guid.Empty,0,[],false);
        var batch=entries[0].BatchId;
        var result=await RestoreTrashAsync(entries.Where(e=>e.BatchId==batch).Select(e=>e.Id).ToArray(),ct).ConfigureAwait(false);
        return result with{BatchId=batch};
    }
    internal async Task<TrashOperation> RestoreTrashAsync(Guid[] ids,CancellationToken ct)
    {
        if(ids.Length is <1 or >256||ids.Distinct().Count()!=ids.Length)
            throw new ArgumentException("Select up to 256 distinct Trash entries.");
        var result=await RunTrashMutationAsync(async()=>{
            var batch=await trash.RestoreBatchAsync(ids,RecoveryAllowed,
                (index,path,before,after,token)=>PersonalLibrary.Current.RebindTrashRestoreAsync(index,path,before,after,token),ct).ConfigureAwait(false);
            Library.Invalidate();return new TrashOperation(Guid.Empty,batch.Completed,batch.Errors,batch.Cancelled);
        },ct);
        Published?.Invoke();return result;
    }
    internal async Task<TrashOperation> PurgeTrashAsync(Guid[] ids,bool confirmed,CancellationToken ct)
    {
        if(!confirmed)throw new ExportException("Confirm irreversible Delete Permanently first.");
        if(ids.Length is <1 or >256||ids.Distinct().Count()!=ids.Length)
            throw new ArgumentException("Select up to 256 distinct Trash entries.");
        var result=await RunTrashMutationAsync(async()=>{
            var batch=await trash.PurgeBatchAsync(ids,confirmed,RecoveryAllowed,ct).ConfigureAwait(false);
            return new TrashOperation(Guid.Empty,batch.Completed,batch.Errors,batch.Cancelled);
        },ct);
        Published?.Invoke();return result;
    }
    internal async Task<TrashOperation> ForgetTrashAsync(Guid[] ids,CancellationToken ct)
    {
        if(ids.Length is <1 or >256||ids.Any(id=>id==Guid.Empty)||ids.Distinct().Count()!=ids.Length)
            throw new ArgumentException("Select up to 256 distinct Trash entries.");
        var frozen=ids.ToArray();
        return await RunTrashMutationAsync(async()=>{
            var report=await trash.ForgetAsync(frozen,RecoveryAllowed,ct).ConfigureAwait(false);
            return new TrashOperation(Guid.Empty,report.Completed,report.Items.Where(i=>i.Outcome is not ("forgotten" or "skipped"))
                .Select(i=>i.Reason??"The stale entry could not be cleared.").ToArray(),report.Cancelled);
        },ct);
    }
    internal Task<WebExportJob> ReplaceAsync(string id,EditSelection value,CancellationToken ct,ExportSizeChoice? sizeChoice=null)=>
        Editor.ReplaceAsync(id,value,ct,sizeChoice);
    internal Task<WebExportJob> UndoReplacementAsync(string id,CancellationToken ct)=>
        Editor.UndoReplacementAsync(id,ct);
    // Hold a presentation slot for the entire verified hover lifetime, not
    // just source resolution; replacement admission must drain this lease.
    internal async Task RunHoverAsync(string id,Action<System.Windows.Media.Imaging.BitmapSource> publish,CancellationToken ct,Action<double>? observePosition=null)
    {
        await Library.WaitForGalleryPreviewAdmissionAsync(id,ct).ConfigureAwait(false);
        await ReadAsync(async()=>{
            var source=await Library.OpenPlaybackAsync(id,ct).ConfigureAwait(false);
            // Do not pass ct to Task.Run: the renderer owns source.Reads even
            // if cancellation arrived after source acquisition.
            await Task.Run(()=>Muninn.Mpv.MpvSoftwarePreview.Run(source,publish,ct,observePosition)).ConfigureAwait(false);
            return true;
        },ct).ConfigureAwait(false);
    }
    internal Task<float[]> WaveformAsync(string id,int track,CancellationToken ct)=>
        ReadAsync(()=>Editor.WaveformAsync(id,track,ct),ct);
    internal LibraryIndexActivity IndexActivity { get; }=new(ShellActivityHistory.Current.RecordIndex);
    // A standalone admission is a separate one-file native scope. It never
    // changes configured roots, the production registry, or SQLite annotations.
    internal sealed record StandaloneMedia(ClipDto Clip,LibraryPageService Library,WebEditorService Editor,WebEditDraftService Drafts)
    {
        internal PendingReplayLease? Pending { get; init; }
    }

    // The private SSD folder is never added to the library. This registry grants
    // playback and editing for exactly the file held by the archive lease.
    internal static StandaloneMedia OpenPendingMedia(PendingReplayLease lease, Action? published = null)
    {
        var replay = lease.Item;
        var source = replay.Source;
        bool Eligible(string path) => lease.IsActive && string.Equals(path, source.Path, StringComparison.OrdinalIgnoreCase);
        if (!Eligible(source.Path)) throw new ExportException("The pending recording is no longer available.");
        using var verified = source.OpenVerified();
        string stable = LibraryFiles.StablePath(verified);
        // The lease pins one immutable file. Both consumers still verify their
        // own handles, but Quick/Advanced and draft saves need no second probe.
        MediaInfo? cached = null;
        async Task<MediaInfo> Probe(string pinnedPath, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            if (!lease.IsActive || pinnedPath != stable) throw new BridgeException(BridgeError.NotFound());
            if (Volatile.Read(ref cached) is { } metadata) return metadata;
            var result = await MediaInfo.ProbeAsync(stable, token, localOnly: true).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            if (!lease.IsActive || result.Path != stable) throw new BridgeException(BridgeError.NotFound());
            return Interlocked.CompareExchange(ref cached, result, null) ?? result;
        }
        var details = replay.Details with
        {
            IndexId = null,
            Title = string.IsNullOrWhiteSpace(replay.Details.Title) ? replay.Stem : replay.Details.Title
        };
        var item = new ClipItem(new FileInfo(source.Path), details,
            new ClipHeader(replay.Receipt.ActualVideoDuration?.TotalSeconds, details.CapturedAt));
        var library = new LibraryPageService(_ => Task.FromResult(new LibrarySnapshot([item], 1)), () => 1,
            _ => source, new SessionMediaRegistry(), () => [Path.GetDirectoryName(source.Path)!],
            probe: Probe, isEligible: Eligible);
        var editor = new WebEditorService(library, MediaJobs.Current, published, published == null ? null : ReconcileAsync, recoveryAllowed: RecoveryAllowed)
            { PendingReplayProbe = Probe, PendingOutput = lease.Output };
        var clip = library.Map(item) ?? throw new ExportException("Unable to register this recording.");
        return new(clip, library, editor, PersistentDrafts(library, editor)) { Pending = lease };
    }
    internal StandaloneMedia OpenPending(PendingReplayLease lease) =>
        OpenPendingMedia(lease, () => { Library.Invalidate(); Published?.Invoke(); });
    internal async Task<(ClipDto Clip,StandaloneMedia? Standalone)> OpenSelectedFileAsync(string selected,CancellationToken token)
    {
        string path=Path.GetFullPath(selected);
        if(!Path.IsPathFullyQualified(selected)||!NativePreviewGate.PermitsPath(path,false)||
            ClipLibrary.IsMomentsPath(path)||ClipLibrary.IsSharedCopyPath(path)||ClipLibrary.IsSourcePoolPath(path)||
            ClipLibrary.IsRetainedReplayPath(path)||ManagedLibraryArea.Contains(path))
            throw new ExportException("Choose an available local media file outside protected archives.");
        if(SavedRecordingFolders.RootFor(AppSettings.Current,path)!=null)
        {
            var indexed=await Library.FindIndexedFileAsync(path,token);
            if(indexed==null)throw new ExportException("The file is not an eligible indexed clip. Refresh the Library.");
            return(indexed,null);
        }
        if(Muninn.Recording.SharedReplayManifest.IsManifest(path)||
            !Muninn.Shell.ShellIntegration.Extensions.Contains(Path.GetExtension(path),StringComparer.OrdinalIgnoreCase))
            throw new ExportException("Choose a supported ordinary local media file.");
        Muninn.Recording.SharedReplaySourceProtection.RequireMutable(path);
        var source=MediaSource.Capture(path);
        if(source.Stamp.Identity==null||source.Stamp.Bytes<=0)throw new ExportException("The selected file cannot be verified.");
        var pin=MediaSource.HoldVerifiedPaths([source],token);
        using var reads=pin.Reads;
        var media=await MediaInfo.ProbeAsync(pin.Paths[0],token,localOnly:true);
        _=EditorExportService.Describe(media);
        var file=new FileInfo(path);
        var captured=new DateTimeOffset(file.CreationTimeUtc);
        var details=new ClipDetails(captured,"Standalone file",Path.GetFileNameWithoutExtension(path));
        var item=new ClipItem(file,details,new ClipHeader(media.Duration,captured));
        bool Eligible(string candidate)=>string.Equals(path,candidate,StringComparison.OrdinalIgnoreCase)&&
            SavedRecordingFolders.RootFor(AppSettings.Current,path)==null&&NativePreviewGate.PermitsPath(path,false)&&
            !ClipLibrary.IsMomentsPath(path)&&!ClipLibrary.IsSharedCopyPath(path)&&!ManagedLibraryArea.Contains(path);
        var standaloneLibrary=new LibraryPageService(_=>Task.FromResult(new LibrarySnapshot([item],1)),()=>1,
            _=>source,new SessionMediaRegistry(),()=>[Path.GetDirectoryName(path)!],
            probe:(p,ct)=>MediaInfo.ProbeAsync(p,ct,localOnly:true),isEligible:Eligible);
        var editor=new WebEditorService(standaloneLibrary,MediaJobs.Current);
        StoredClipDraft? memory=null;
        var drafts=new WebEditDraftService(standaloneLibrary,editor,_=>Task.FromResult(memory),
            (_,previous,draft,ct)=>{
                ct.ThrowIfCancellationRequested();
                if(memory?.Payload!=previous)throw new LibraryConflictException("Standalone edits changed.");
                memory=draft==null?null:new(draft.Serialize(),draft);
                return Task.CompletedTask;
            });
        var clip=standaloneLibrary.Map(item)??throw new ExportException("Unable to register the selected source.");
        source.Verify();token.ThrowIfCancellationRequested();
        var standalone=new StandaloneMedia(clip,standaloneLibrary,editor,drafts);
        return(clip,standalone);
    }
    internal LibraryPageService Library { get; }
    internal WebEditorService Editor { get; }
    internal WebEditDraftService Drafts { get; }
    internal Guid ExportProject(ProjectWorkspace workspace,Project project,bool software,CancellationToken ct)=>
        workspace.Export(project,software,MediaJobs.Current,ReconcileAsync,()=>{Library.Invalidate();Published?.Invoke();},ct).Id;
    internal WebLibraryAnnotations Annotations { get; }
    internal event Action? Published;
    internal NativeLibrarySession()
    {
        Library = LibraryPageService.ForPersonalLibrary(registry, reconcileOnFirstLoad: true, indexActivity:IndexActivity);
        Editor = new WebEditorService(Library, MediaJobs.Current, () => Published?.Invoke(), ReconcileAsync, replacement, RecoveryAllowed, ReconcileReplacementAsync)
        {
            CommitExclusivity = EnterReplacementCommitAsync
        };
        Drafts = PersistentDrafts(Library, Editor);
        Annotations = new WebLibraryAnnotations(Library,(path,ct)=>PersonalLibrary.Current.ReadAsync(path,ct),
            (target,draft,ct)=>PersonalLibrary.Current.SaveIndexedDraftAsync(target,draft,ct));
    }
    private static WebEditDraftService PersistentDrafts(LibraryPageService library, WebEditorService editor) =>
        new(library, editor,
            source => PersonalLibrary.Enabled ? PersonalLibrary.Current.ReadEditDraftAsync(source.Path, source.Stamp)
                : throw new BridgeException(BridgeError.Unavailable("Library indexing is disabled.")),
            (source, previous, draft, token) => PersonalLibrary.Enabled
                ? PersonalLibrary.Current.SaveEditDraftAsync(source.Path, source.Stamp, previous, draft, token)
                : throw new BridgeException(BridgeError.Unavailable("Library indexing is disabled.")));
    private static async Task ReconcileAsync(string path, CancellationToken token)
    {
        var settings=AppSettings.Current;
        var root=LibraryPageService.EligibleRoots(settings)?.FirstOrDefault(r=>LibraryPageService.IsUnderRoot(path,[r]));
        if(root==null)throw new IOException("Export root unavailable.");
        var scope=Path.GetRelativePath(root,Path.GetDirectoryName(path)!);
        var loaded=await PersonalLibrary.Current.LoadAsync(root,settings.LibraryExclusions??[],scope=="."?null:[scope],token);
        if(!loaded.Scan.Complete || loaded.Scan.RootAvailability!=ClipAvailability.Available ||
            !loaded.Clips.Any(c=>string.Equals(c.Path,path,StringComparison.OrdinalIgnoreCase)))
            throw new IOException("Published clip index refresh incomplete.");
    }
    private static bool RecoveryAllowed(string path) =>
        LibraryPageService.EligibleRoots(AppSettings.Current) is {Length:>0} roots &&
        roots.Any(root=>LibraryPageService.IsUnderRoot(path,[root]) &&
            !LibraryFiles.IsExcluded(root,path,[..AppSettings.Current.LibraryExclusions??[]])) &&
        !Muninn.Gallery.ClipLibrary.IsSourcePoolPath(path);
    private static async Task ReconcileReplacementAsync(string path,FileStamp? original,CancellationToken token)
    {
        if(!RecoveryAllowed(path))throw new IOException("Replacement root unavailable.");
        await ReconcileAsync(path,token);
        if(original is {} stamp)
            await PersonalLibrary.Current.RebindRestoredDraftAsync(path,stamp,MediaSource.Capture(path).Stamp,token);
    }
    internal async Task<bool> RecoverAsync(CancellationToken token)
    {
        if(MediaJobs.Current.Busy)return false;
        token.ThrowIfCancellationRequested();
        // Once started, finish filesystem recovery; cancellation only controls the later index pass.
        await Task.Run(()=>replacement.RecoverAll(RecoveryAllowed));
        using var deadline=CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(TimeSpan.FromSeconds(30));
        await replacement.RecoverIndexAsync(RecoveryAllowed,ReconcileReplacementAsync,deadline.Token);
        Library.Invalidate();
        return true;
    }
    internal Task<NativeStorageUsage> StorageUsageAsync(CancellationToken token)=>
        ReadAsync(async()=>{
            var paths=await Library.StoragePathsAsync(token).ConfigureAwait(false);
            var settings=AppSettings.Current;
            if(LibraryPageService.EligibleRoots(settings) is not {Length:>0})throw new IOException("Library unavailable.");
            var roots=SavedRecordingFolders.Additional(settings).Prepend(LibraryFiles.RootPath(settings.ClipsFolder)).ToArray();
            return await Task.Run(()=>{
                var replaced=replacement.Inventory(RecoveryAllowed);
                var deleted=trash.Inventory(RecoveryAllowed,token,settings.TrashRetentionDays);
                return NativeStorageAccounting.Measure(paths,roots,()=>replaced.Sum(r=>r.RetainedBytes),token,
                    destination:settings.ClipsFolder,replacements:replaced.SelectMany(r=>r.AccountingSources).ToArray(),
                    deleted:deleted.Select(r=>r.AccountingSource).OfType<MediaSource>().ToArray()) with
                    {TrashRetainedBytes=deleted.Sum(r=>r.RetainedBytes)};
            },token).ConfigureAwait(false);
        },token);
    internal Task<EditorReplacement.Retained[]> RetainedAsync(CancellationToken token)=>
        Task.Run(()=>replacement.Inventory(RecoveryAllowed),token);
    internal WebLibraryImport CreateImporter(Func<CancellationToken,Task<string?>> select)=>
        new(MediaJobs.Current,select,
            ()=>PersonalLibrary.Enabled?AppSettings.Current.ClipsFolder:null,
            ()=>LibraryPageService.EligibleRoots(AppSettings.Current)??[],
            (root,path)=>LibraryFiles.EligibleFile(path) && LibraryPageService.IsUnderRoot(path,[root]) &&
                !LibraryFiles.IsExcluded(root,path,[..AppSettings.Current.LibraryExclusions??[]]),
            ReconcileAsync,()=>{Library.Invalidate();Published?.Invoke();});
    internal async Task<WebAnnotation> SaveAnnotationAsync(string id,WebAnnotation value,CancellationToken token)
    {
        var saved=await Annotations.SaveAsync(id,value,token);Library.Invalidate();return saved;
    }
    internal Task<bool> SetFavoriteAsync(string id,bool value,CancellationToken token)=>
        ReadAsync(async()=>{
            var result=await Annotations.ChangeFavoriteAsync(id,value,token);
            if(result.Changed)Library.Invalidate();return result.Changed;
        },token);
    internal Task<LibraryCollection[]> CollectionsAsync(CancellationToken ct)=>PersonalLibrary.Current.ReadCollectionsAsync(ct);
    internal Task<LibraryReferenceCollection[]> ReferenceCollectionsAsync(CancellationToken ct)=>PersonalLibrary.Current.ReadReferenceCollectionsAsync(ct);
    internal async Task<LibraryReferenceCollection> CreateReferenceCollectionAsync(string name,CancellationToken ct,string[]? ids=null)
    {
        var targets=ids==null?null:await ResolveAnnotationTargetsAsync(ids,ct);
        var result=await PersonalLibrary.Current.CreateReferenceCollectionAsync(name,ct,targets);Library.Invalidate();return result;
    }
    internal async Task EditReferenceCollectionAsync(LibraryReferenceCollection expected,string? name,CancellationToken ct)
    {
        await PersonalLibrary.Current.EditReferenceCollectionAsync(expected,name,ct);Library.Invalidate();
    }
    internal async Task<int> AssignReferenceCollectionAsync(string[] ids,LibraryReferenceCollection expected,bool add,CancellationToken ct)
    {
        var targets=await ResolveAnnotationTargetsAsync(ids,ct);
        var result=await PersonalLibrary.Current.AssignReferenceCollectionAsync(targets,expected,add,ct);
        Library.Invalidate();return result;
    }
    internal async Task<GameOrganizationSelection> OrganizationSelectionAsync(string[] ids,CancellationToken ct)
    {
        var targets=ids.Length==0?Array.Empty<ClipAnnotationTarget>():await ResolveAnnotationTargetsAsync(ids,ct);
        return GameOrganizationSelection.From(targets);
    }
    internal async Task<LibraryCollection> CreateCollectionAsync(string name,CancellationToken ct,string? gameId=null,string? color=null)
    {
        var created=await PersonalLibrary.Current.CreateCollectionAsync(new(Guid.NewGuid(),name,gameId,color,null),ct);
        Library.Invalidate();return created;
    }
    internal async Task RenameCollectionAsync(LibraryCollection expected,string name,CancellationToken ct)
    {
        await PersonalLibrary.Current.UpdateCollectionAsync(expected,expected with{Name=name},ct);Library.Invalidate();
    }
    internal async Task DeleteCollectionAsync(LibraryCollection expected,CancellationToken ct)
    {
        await PersonalLibrary.Current.DeleteCollectionAsync(expected,ct);Library.Invalidate();
    }
    private async Task<ClipAnnotationTarget[]> ResolveAnnotationTargetsAsync(string[] ids,CancellationToken ct)
    {
        if(ids.Length is <1 or >256||ids.Distinct(StringComparer.Ordinal).Count()!=ids.Length)
            throw new ArgumentException("Select up to 256 distinct clips.");
        var targets=new List<ClipAnnotationTarget>();
        foreach(var id in ids)
        {
            ct.ThrowIfCancellationRequested();
            var (source,_) = await Library.ResolveEditAsync(id,ct);
            using var held=source.OpenVerified();
            var current=await PersonalLibrary.Current.ReadAsync(source.Path,ct);
            if(current?.IndexId==null||!Library.CanEditPath(source.Path))throw new IOException("Clip changed; refresh.");
            targets.Add(new ClipAnnotationTarget(source.Path,new ClipMediaStamp(source.Stamp.Bytes,
                new DateTime(source.Stamp.Modified,DateTimeKind.Utc),new DateTime(source.Stamp.Created,DateTimeKind.Utc)),current){Source=source.Stamp});
        }
        return targets.ToArray();
    }
    internal async Task<int> AssignCollectionAsync(string[] ids,Guid? collection,CancellationToken ct)
    {
        var targets=await ResolveAnnotationTargetsAsync(ids,ct);
        int result=await PersonalLibrary.Current.AssignCollectionsAsync(targets,collection,null,ct);
        Library.Invalidate();return result;
    }
    internal async Task<int> AssignGameFolderAsync(string[] ids,LibraryCollection? expected,bool associateUnknown,CancellationToken ct)
    {
        var targets=await ResolveAnnotationTargetsAsync(ids,ct);
        string? associate=GameOrganizationSelection.From(targets).AssociationFor(expected,associateUnknown);
        int result=await PersonalLibrary.Current.AssignCollectionsAsync(targets,expected?.Id,associate,ct,expected);
        Library.Invalidate();return result;
    }
    internal Task<LibraryTagDefinition[]> TagsAsync(CancellationToken ct)=>PersonalLibrary.Current.ReadTagDefinitionsAsync(ct);
    internal async Task<LibraryTagDefinition> CreateTagAsync(string name,string? scope,CancellationToken ct,string? color=null,string[]? ids=null)
    {
        var targets=ids==null?null:await ResolveAnnotationTargetsAsync(ids,ct);
        var result=await PersonalLibrary.Current.CreateTagDefinitionAsync(new(0,name,scope,color),ct,targets);Library.Invalidate();return result;
    }
    internal async Task EditTagAsync(LibraryTagDefinition expected,string? name,CancellationToken ct)
    {
        if(name==null)await PersonalLibrary.Current.DeleteTagDefinitionAsync(expected,ct);
        else await PersonalLibrary.Current.UpdateTagDefinitionAsync(expected,expected with{Name=name},ct);
        Library.Invalidate();
    }
    internal async Task<int> ConvertTagToCollectionAsync(LibraryTagDefinition expected,CancellationToken ct)
    {
        int result=await PersonalLibrary.Current.ConvertTagToCollectionAsync(expected,ct);
        Library.Invalidate();return result;
    }
    internal async Task<int> ApplyTagDefinitionAsync(string[] ids,LibraryTagDefinition definition,bool add,CancellationToken ct)
    {
        var targets=await ResolveAnnotationTargetsAsync(ids,ct);
        int result=await PersonalLibrary.Current.ApplyTagDeltaAsync(targets,[],[],ct,
            addDefinitions:add?[definition]:[],removeDefinitions:add?[]:[definition]);
        Library.Invalidate();return result;
    }
    internal async Task<int> ApplyTagAsync(string[] ids,string tag,bool add,CancellationToken ct)
    {
        tag=tag.Trim();
        if(!ClipDetails.IsValidTag(tag))throw new ArgumentException("Invalid tag.");
        var targets=await ResolveAnnotationTargetsAsync(ids,ct);
        int result=await PersonalLibrary.Current.ApplyTagDeltaAsync(targets,add?[tag]:[],add?[]:[tag],ct,globalOnly:true);
        Library.Invalidate();return result;
    }
    internal Task RefreshFromDiskAsync(CancellationToken ct,string[]? changedDirectories=null,
        LibraryPageService.GalleryRetry? retry=null)=>ReadAsync(async()=>{
        await Library.RefreshFromDiskAsync(changedDirectories,ct,retry).ConfigureAwait(false);return true;},ct);
    internal Task<int> MarkNewSeenAsync(Guid[] ids,CancellationToken ct)=>
        ReadAsync(()=>PersonalLibrary.Current.MarkNewSeenAsync(ids,ct),ct);
    internal Task<LibraryGameStatistics> GameStatisticsAsync(string game,bool byGameId,CancellationToken ct,bool legacyOnly=false)=>
        ReadAsync(()=>Library.GameStatisticsAsync(game,AppSettings.Current,byGameId,ct,legacyOnly),ct);
    internal Task<LibraryGameStatistics> DiskFolderStatisticsAsync(string id,string kind,CancellationToken ct)=>
        ReadAsync(()=>Library.DiskFolderStatisticsAsync(id,kind,AppSettings.Current,ct),ct);
    // Use the persisted catalog before discovery. Reuse the session registry so
    // unchanged path + stamp pairs retain their capability when indexing finishes.
    internal Task<NativeGalleryWindow> ReadStartupGalleryAsync(CancellationToken ct) =>
        ReadAsync(async () =>
        {
            long epoch = Library.StorageEpoch;
            var window = await LibraryPageService.ForPersonalLibrary(registry).NativeWindowAsync(
                CreatePageQuery(0,"",true,false,"all",""),LibraryPageQuery.MaxLimit,null,ct);
            Library.RememberStartupGallery(window.Snapshot, epoch);
            return window;
        },ct);

    internal Task<LibrarySummaryDto> SummaryAsync(CancellationToken ct)=>ReadAsync(()=>Library.SummaryAsync(ct),ct);
    internal Task<LibraryPageDto> PageAsync(int offset,string query,bool newest,bool favorite,string filter,string value,CancellationToken ct)
    {
        return PageAsync(offset,query,newest,favorite,filter,value,[],true,ct);
    }
    internal static LibraryPageQuery CreatePageQuery(int offset,string query,bool newest,bool favorite,string filter,string value)
    {
        // Native-only identity filters do not alter the legacy web bridge contract.
        if(offset<0 || query.Length>LibraryPageQuery.MaxQuery || query.Any(char.IsControl) ||
           filter is not ("all" or "game" or "game-id" or "game-legacy" or "unfoldered-game-id" or "unfoldered-legacy" or "game-root" or "legacy-root" or "disk-folder" or "physical-folder" or "tag" or "tag-definition" or "folder" or "combined" or "reference") ||
           value.Length>256 || value.Any(char.IsControl) ||
           ((filter is "game" or "game-id" or "game-legacy" or "unfoldered-game-id" or "unfoldered-legacy" or "game-root" or "legacy-root" or "disk-folder" or "physical-folder" or "tag" or "tag-definition" or "folder" or "reference") != (value.Length>0)) ||
           ((filter is "game-id" or "game-root" or "unfoldered-game-id")&&!Muninn.Discovery.GameRecordingPolicy.IsId(value,256)) ||
           (filter is "disk-folder" or "physical-folder" &&
               (value.Length!=64||value.Any(c=>!char.IsAsciiHexDigit(c))||value!=value.ToUpperInvariant())) ||
           (filter=="tag-definition"&&(!long.TryParse(value,System.Globalization.NumberStyles.None,System.Globalization.CultureInfo.InvariantCulture,out var tagId)||tagId<=0)) ||
           ((filter=="folder"||filter=="reference") && (!Guid.TryParseExact(value,"D",out var folderId)||folderId==Guid.Empty)))
            throw new ArgumentException("Invalid library query.");
        return new(offset,LibraryPageQuery.MaxLimit,query.Trim(),newest,favorite,filter,value);
    }
    private readonly ThumbnailFlights<LibraryPageService.ThumbnailKey, BitmapImage?> nativeThumbnails = new();
    internal async Task<BitmapImage?> ThumbnailAsync(string id,int decode,CancellationToken token,int? sample=null,ThumbnailReadLeases? leases=null)
    {
        using var owned=leases==null?new ThumbnailReadLeases():null;
        var holds=leases??owned!;
        // Disk admission precedes native read-slot admission. A cancelled
        // origin's producer retains its actual slot until decoding drains.
        await Library.WaitForGalleryPreviewAdmissionAsync(id,token).ConfigureAwait(false);
        int pixels=Math.Clamp(decode,80,480);
        return await ReadAsync(()=>Library.ThumbnailAsync(id,480,token,sample,false,pixels,nativeThumbnails,bytes=>
        {
            using var stream=new MemoryStream(bytes,false);
            var image=new BitmapImage();
            image.BeginInit();image.CacheOption=BitmapCacheOption.OnLoad;image.DecodePixelWidth=pixels;
            image.StreamSource=stream;image.EndInit();image.Freeze();return image;
        },holds),token,holds).ConfigureAwait(false);
    }
    internal Task<WebAnnotation> ChangeFavoriteAsync(string id,CancellationToken token)=>
        ReadAsync(async()=>{
            var result=await Annotations.ChangeFavoriteAsync(id,null,token);
            if(result.Changed)Library.Invalidate();return result.Annotation;
        },token);
    internal async Task<WebAnnotation> RenameAsync(string id,string title,CancellationToken token)
    {
        var current=await Annotations.ReadAsync(id,token);
        var saved=await Annotations.SaveAsync(id,current with{Title=title},token);
        Library.Invalidate();return saved;
    }
    // Resolve the opaque Gallery ID through the current index, then hold the
    // verified local identity through the shell handoff. No arbitrary path or
    // fallback directory; an outdated card must not reveal a replacement file.
    internal Task RevealClipAsync(string id,CancellationToken ct,Action<string>? reveal=null)=>
        ReadAsync(async()=>{
            var (source,_)=await Library.ResolveEditAsync(id,ct).ConfigureAwait(false);
            return await Task.Run(()=>{
                ct.ThrowIfCancellationRequested();
                using var held=source.OpenVerified();
                if(!Library.CanEditPath(source.Path)||!TryBoundSource(id,out var current)||current!=source)
                    throw new IOException("The saved clip changed.");
                ct.ThrowIfCancellationRequested();
                (reveal??MediaJobReveal.Open)(source.Path);
                return true;
            },ct).ConfigureAwait(false);
        },ct);
    internal bool TryBoundSource(string id,out MediaSource? source)
    {
        source=null;if(!registry.TryGetBinding(id,out _,out var value)||value is not MediaSource bound)return false;source=bound;return true;
    }
    public void Dispose()=>registry.Clear();
}
