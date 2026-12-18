using Microsoft.Win32.SafeHandles;
using System.Text.Json;
using QuickClip.Gallery;
using QuickClip.Media;
using QuickClip.Recording;

namespace QuickClip.Library;

// Application-managed reversible trash. No shell path-only deletion or pool
// cleanup; retained files stay on the source volume and receipts survive crashes.
// New deletions are retained in the library root's managed folder. Receipts written
// before that keep their sibling path: nothing already retained is relocated.
internal sealed partial class NativeTrashJournal(string directory,Func<string,string?> libraryRoot)
{
    internal const int ManagedVersion=2;
    internal sealed record Receipt(Guid Id,Guid BatchId,Guid IndexId,string Original,FileStamp Before,
        ClipDetails Details,DateTimeOffset TrashedAt,Guid? ReplayId)
    {
        // Zero is the original sibling-file receipt, which has none of these fields.
        public int Version { get; init; }
        public string? AreaRoot { get; init; }
        public string? AreaName { get; init; }
        public Guid? AreaId { get; init; }
        internal bool Managed=>Version==ManagedVersion;
        internal string Retained=>Managed
            ?Path.Combine(AreaRoot!,AreaName!,ManagedLibraryArea.DeletedFolder,Id.ToString("N")+".bak")
            :Path.Combine(Path.GetDirectoryName(Original)!,".muninn-trash-"+Id.ToString("N")+".bak");
    }
    internal sealed record Entry(Guid Id,Guid BatchId,string Title,string Original,DateTimeOffset TrashedAt,
        long RetainedBytes,bool CanRestore,bool IndexRepairPending,string? BlockReason)
    {
        internal DateTimeOffset? ExpiresAt { get; init; }
        internal bool ExpiryDue { get; init; }
        internal bool CanPurge { get; init; }
        internal string? PurgeBlockReason { get; init; }
        internal string? Game { get; init; }
        internal bool Favorite { get; init; }
        internal string[] Tags { get; init; } = [];
        internal double? DurationSeconds { get; init; }
        // A verified retained file exists and can be previewed without restoring it.
        internal bool CanPlay { get; init; }
        internal MediaSource? AccountingSource { get; init; }
    }
    private string ReceiptPath(Guid id)=>Path.Combine(directory,id.ToString("N")+".json");
    private string Marker(Receipt r,string phase)=>Path.Combine(directory,r.Id.ToString("N")+"."+phase);
    private bool Marked(Receipt r,string phase)=>LibraryFiles.InspectPath(Marker(r,phase),false)==ClipAvailability.Available;
    private void Mark(Receipt r,string phase)
    {
        if(Marked(r,phase))return;
        using var stream=new FileStream(Marker(r,phase),FileMode.CreateNew,FileAccess.Write,FileShare.Read);
        stream.WriteByte(1);stream.Flush(true);
    }
    private static bool Missing(string path)=>LibraryFiles.InspectPath(path,false)==ClipAvailability.Missing;
    private static FileStamp? Match(string path,FileStamp stamp)
    {
        try
        {
            if(LibraryFiles.InspectPath(path,false)!=ClipAvailability.Available)return null;
            var actual=MediaSource.Capture(path).Stamp;
            return stamp.MatchesPublishedRename(actual)?actual:null;
        }
        catch(Exception ex)when(LibraryFiles.IsAccessError(ex)||ex is ExportException){return null;}
    }
    private static bool Valid(Receipt r)=>
        r.Id!=Guid.Empty&&r.BatchId!=Guid.Empty&&r.IndexId!=Guid.Empty&&r.Before.Identity!=null&&r.Details!=null&&
        !string.IsNullOrWhiteSpace(r.Original)&&Path.IsPathFullyQualified(r.Original)&&
        string.Equals(Path.GetFullPath(r.Original),r.Original,StringComparison.OrdinalIgnoreCase)&&
        LibraryFiles.EligibleFile(r.Original)&&!ClipLibrary.IsMomentsPath(r.Original)&&
        !ClipLibrary.IsSourcePoolPath(r.Original)&&!ClipLibrary.IsSharedCopyPath(r.Original)&&ValidStorage(r);
    // An unknown future version is not interpreted, so it can never move or delete a file.
    private static bool ValidStorage(Receipt r)=>r.Version switch
    {
        0=>r.AreaRoot==null&&r.AreaName==null&&r.AreaId==null,
        ManagedVersion=>r.AreaId is Guid area&&area!=Guid.Empty&&ManagedLibraryArea.IsCandidateName(r.AreaName)&&
            !string.IsNullOrWhiteSpace(r.AreaRoot)&&Path.IsPathFullyQualified(r.AreaRoot)&&
            string.Equals(Path.GetFullPath(r.AreaRoot),r.AreaRoot,StringComparison.OrdinalIgnoreCase)&&
            LibraryFiles.Within(r.Original,r.AreaRoot),
        _=>false
    };
    private Receipt? Read(Guid id)
    {
        string path=ReceiptPath(id);
        if(LibraryFiles.InspectPath(path,false)!=ClipAvailability.Available)return null;
        try
        {
            using var handle=LibraryFiles.OpenMedia(path);
            using var stream=new FileStream(handle,FileAccess.Read);
            if(stream.Length>1024*1024)return null;
            var r=JsonSerializer.Deserialize<Receipt>(stream);
            if(r?.Id!=id||!Valid(r))return null;
            // Optional metadata can contain explicit JSON nulls even in a valid receipt.
            return r with{Details=r.Details.Normalize()};
        }
        catch(Exception ex)when(LibraryFiles.IsAccessError(ex)||ex is JsonException or ArgumentException or NotSupportedException)
        {return null;}
    }
    // Only apply, after reserving media ownership, may supply a stamp to finish empty attempts.
    internal bool HasFolderMoveDependency(Guid clipId, string source, string destination, FileStamp? finishUnmovedFor = null)
    {
        var state = LibraryFiles.InspectPath(directory, true);
        if (state == ClipAvailability.Missing) return false;
        if (state != ClipAvailability.Available) return true;
        foreach (string file in Directory.EnumerateFiles(directory, "*.json"))
        {
            if (!Guid.TryParseExact(Path.GetFileNameWithoutExtension(file), "N", out var id) || Read(id) is not { } receipt)
                return true;
            if (Marked(receipt, "done") || Marked(receipt, "purged")) continue;
            bool sameSource = SavedRecordingFolders.Paths.Equals(receipt.Original, source);
            if (receipt.IndexId != clipId && !sameSource && !SavedRecordingFolders.Paths.Equals(receipt.Original, destination))
                continue;
            if (!sameSource || receipt.IndexId != clipId || !receipt.Managed ||
                (finishUnmovedFor.HasValue && finishUnmovedFor.Value != receipt.Before) ||
                !TryResolveUnmoved(receipt, source, finishUnmovedFor.HasValue))
                return true;
        }
        return false;
    }

    // Read cannot open a receipt while MoveAsync still holds its write handle.
    // Pin the exact original through the absence checks. A rename-tolerant match
    // is insufficient here, as are inaccessible markers or unowned storage.
    private bool TryResolveUnmoved(Receipt r, string source, bool finish)
    {
        SafeFileHandle original;
        try { original = new MediaSource(source, r.Before).OpenVerified(); }
        catch (Exception ex) when (LibraryFiles.IsAccessError(ex) || ex is ExportException) { return false; }
        using (original)
        {
            if (!RetainedStorageValid(r) ||
                LibraryFiles.InspectPath(Path.GetDirectoryName(r.Retained)!, true) != ClipAvailability.Available ||
                !Missing(r.Retained) || !Missing(Marker(r, "trashed")) || !Missing(Marker(r, "restoring")) ||
                !Missing(Marker(r, "purging")) || !Missing(Marker(r, "done")) || !Missing(Marker(r, "purged")))
                return false;
            // Preview is read-only. Once apply owns the confirmed source, close
            // this empty attempt before its original path changes (including Undo).
            if (finish) Mark(r, "done");
            return true;
        }
    }

    private FileStream CreateReceipt(Receipt r)
    {
        if(!Valid(r))throw new ExportException("Invalid trash receipt.");
        Directory.CreateDirectory(directory);
        if(LibraryFiles.InspectPath(directory,true)!=ClipAvailability.Available)throw new IOException("Trash recovery storage unavailable.");
        return new FileStream(ReceiptPath(r.Id),FileMode.CreateNew,FileAccess.Write,FileShare.Read);
    }
    internal sealed record BatchResult(int Completed,string[] Errors,bool Cancelled);
    internal Task<BatchResult> RestoreBatchAsync(Guid[] ids,Func<string,bool> allowed,
        Func<Guid,string,FileStamp,FileStamp,CancellationToken,Task> rebind,CancellationToken token)=>
        ExecuteBatchAsync(ids,(id,ct)=>RestoreAsync(id,allowed,rebind,ct),"Trash restore incomplete",
            "Restore needs attention; retained media was not discarded.",token);
    internal Task<BatchResult> PurgeBatchAsync(Guid[] ids,bool confirmed,Func<string,bool> allowed,CancellationToken token)
    {
        if(!confirmed)throw new ExportException("Confirm irreversible Delete Permanently first.");
        return ExecuteBatchAsync(ids,(id,ct)=>{Purge(id,true,allowed,ct);return Task.CompletedTask;},
            "Permanent Trash deletion rejected","Permanent deletion could not be verified; review recovery inventory.",token);
    }
    // The same bounded, sequential batch implementation backs the native commands
    // and fixture tests. Each receipt is atomic; successful earlier entries survive
    // an occupied path, a rejected identity, or cancellation between entries.
    private static Task<BatchResult> ExecuteBatchAsync(Guid[] ids,Func<Guid,CancellationToken,Task> apply,
        string context,string failure,CancellationToken token)
    {
        // Freeze the confirmed selection before the asynchronous batch starts.
        var frozen=ids.ToArray();
        if(frozen.Length is <1 or >256||frozen.Any(id=>id==Guid.Empty)||frozen.Distinct().Count()!=frozen.Length)
            throw new ArgumentException("Select up to 256 distinct Trash entries.");
        return Task.Run(async()=>{
            int completed=0;var errors=new List<string>();bool cancelled=false;
            foreach(var id in frozen)
            {
                try{token.ThrowIfCancellationRequested();await apply(id,token).ConfigureAwait(false);completed++;}
                catch(OperationCanceledException)when(token.IsCancellationRequested){cancelled=true;break;}
                catch(Exception ex){Log.Failure(DiagnosticCategory.Library,context,ex);errors.Add(ex is ExportException or LibraryConflictException?ex.Message:failure);}
            }
            return new BatchResult(completed,errors.ToArray(),cancelled);
        });
    }
    internal async Task<Receipt> MoveAsync(Guid batch,MediaSource source,ClipDetails details,Func<string,bool> allowed,
        Func<Guid,long,MediaSource,CancellationToken,Task> validate,CancellationToken token,Func<bool>? retentionEnabled=null)
    {
        if(details.IndexId is not Guid indexId||details.IsHidden||!allowed(source.Path)||source.Stamp.Identity==null)
            throw new ExportException("This clip is not available for Trash.");
        Guid? replayId=null;
        ClipDetails recorded;
        using(var read=source.OpenVerified())
        {
            if(SharedReplayManifest.IsManifest(source.Path))
            {
                var manifest=SharedReplayManifest.Read(LibraryFiles.StablePath(read));
                if(manifest.IsCombined)throw new ExportException("Undo the combination first.");
                replayId=manifest.Id;
            }
            recorded=ClipDetailsStore.Read(new FileInfo(source.Path),details.Game,null);
        }
        using var ownership=MediaOwnership.Current.TryReserveVisibility([source],replayId is Guid replay?[replay]:[])
            ??throw new ExportException("Clip is in use by playback or another media operation.");
        await validate(indexId,details.IndexRevision,source,token).ConfigureAwait(false);
        void RequireRetention()
        {
            token.ThrowIfCancellationRequested();
            if(retentionEnabled?.Invoke()==false)
                throw new ExportException("Recently Deleted is disabled. Enable retention before moving clips to Trash.");
        }
        SharedReplaySourceProtection.RequireStableDestructivePath(source.Path);
        RequireRetention(); // A rejected request creates no folder either.
        var area=PrepareStorage(source);
        var r=new Receipt(Guid.NewGuid(),batch,indexId,source.Path,source.Stamp,
            details with{InitialAudioMix=recorded.InitialAudioMix},DateTimeOffset.UtcNow,replayId)
            {Version=ManagedVersion,AreaRoot=area.Root,AreaName=area.Name,AreaId=area.Id};
        SharedReplaySourceProtection.RequireStableDestructivePath(r.Retained);
        if(!Missing(r.Retained))throw new IOException("Trash destination occupied.");
        // Last admission check before the first durable receipt mutation.
        // A passing check admits this receipt/rename sequence; a later settings
        // change cannot revoke an already admitted item. Restore/purge keep
        // their independent identity and confirmation policies.
        RequireRetention();
        // Keep the writer through rename. LibraryFiles.OpenMedia shares only
        // reads, so even a separate journal cannot classify a live intent.
        using var stream=CreateReceipt(r);
        JsonSerializer.Serialize(stream,r);stream.Flush(true);
        token.ThrowIfCancellationRequested();
        ReplayAutoConsolidation.Current.Invalidate([r.Original]);
        if(!LibraryFiles.TryMoveVerifiedWithinVolume(r.Original,r.Before,r.Retained))
            throw new ExportException("Clip changed or is locked. Nothing was moved.");
        // The flushed receipt plus exact retained identity discovers a
        // successful move even if the process stops before returning.
        try{Mark(r,"trashed");}
        catch(Exception ex)when(LibraryFiles.IsAccessError(ex)){Log.Failure(DiagnosticCategory.Library,"Trash receipt marker incomplete",ex);}
        return r;
    }
    // Resolve the destination before any receipt exists. There is no sibling, profile
    // or other-volume fallback: unavailable managed storage means nothing moves.
    private ManagedLibraryArea PrepareStorage(MediaSource source)
    {
        const string unavailable="The Muninn folder in this library is unavailable. Nothing was moved.";
        if(ManagedLibraryArea.Contains(source.Path)||libraryRoot(source.Path) is not {} root||!LibraryFiles.Within(source.Path,root))
            throw new ExportException(unavailable);
        try
        {
            var area=ManagedLibraryArea.Ensure(root);
            var deleted=area.PrepareDirectory(ManagedLibraryArea.DeletedFolder);
            if(LibraryFiles.RootVolume(deleted) is not {} volume||
               source.Stamp.Identity?.StartsWith(volume+":",StringComparison.OrdinalIgnoreCase)!=true)
                throw new ExportException("This clip is on a different volume from its library folder. Nothing was moved.");
            return area;
        }
        catch(Exception ex)when(LibraryFiles.IsAccessError(ex)||ex is ArgumentException)
        {
            Log.Failure(DiagnosticCategory.Library,"Managed trash storage unavailable",ex);
            throw new ExportException(unavailable);
        }
    }
    // The managed folder no longer keeps an emptied game folder alive, so restore
    // recreates only the missing, unlinked folders between the root and the original.
    private static void PrepareOriginalFolder(Receipt r)
    {
        const string unavailable="The original folder is unavailable. Nothing was changed.";
        string current=r.AreaRoot!;
        if(LibraryFiles.InspectPath(current,true)!=ClipAvailability.Available)throw new ExportException(unavailable);
        foreach(var part in Path.GetRelativePath(current,Path.GetDirectoryName(r.Original)!).Split(Path.DirectorySeparatorChar))
        {
            if(part==".")continue;
            current=Path.Combine(current,part);
            var state=LibraryFiles.InspectPath(current,true);
            if(state==ClipAvailability.Unavailable)throw new ExportException(unavailable);
            if(state==ClipAvailability.Missing)Directory.CreateDirectory(current);
        }
    }
    /// <summary>The identity-verified retained file of one live receipt, for read-only preview.</summary>
    internal (MediaSource Source,Receipt Receipt) RetainedSource(Guid id,Func<string,bool> allowed)
    {
        var r=Read(id);
        if(r==null||Marked(r,"done")||Marked(r,"purged")||Marked(r,"purging")||Marked(r,"restoring")||!allowed(r.Original))
            throw new ExportException("Retained clip is unavailable.");
        if(r.ReplayId!=null||SharedReplayManifest.IsManifest(r.Original))
            RequireSharedPreviewRoot(r);
        if(!RetainedStorageValid(r)||Match(r.Retained,r.Before) is not {} stamp)
            throw new ExportException("Retained clip is unavailable.");
        return (new MediaSource(r.Retained,stamp),r);
    }
    private bool RetainedStorageValid(Receipt r)=>!r.Managed||
        (SavedRecordingFolders.Paths.Equals(libraryRoot(r.Original),r.AreaRoot)&&
        ManagedLibraryArea.Open(r.AreaRoot!,r.AreaName!)?.Id==r.AreaId);
    internal Entry[] Inventory(Func<string,bool> allowed,CancellationToken token,int retentionDays=TrashRetentionPolicy.DefaultDays,DateTimeOffset? now=null)
    {
        var state=LibraryFiles.InspectPath(directory,true);
        if(state==ClipAvailability.Missing)return [];
        if(state!=ClipAvailability.Available)
            throw new IOException("Trash recovery storage is unavailable; inventory cannot be verified.");
        var result=new List<Entry>();
        foreach(var file in Directory.EnumerateFiles(directory,"*.json",SearchOption.TopDirectoryOnly))
        {
            token.ThrowIfCancellationRequested();
            if(!Guid.TryParseExact(Path.GetFileNameWithoutExtension(file),"N",out var id)||Read(id) is not {} r||Marked(r,"done")||Marked(r,"purged"))continue;
            var retained=Match(r.Retained,r.Before);
            bool pending=retained==null&&Marked(r,"restoring")&&Missing(r.Retained)&&Match(r.Original,r.Before)!=null;
            if(retained==null&&!pending&&!Marked(r,"trashed")&&!Marked(r,"purging"))continue;
            bool eligible=allowed(r.Original);
            bool can=eligible&&(pending||retained!=null&&Missing(r.Original));
            var expiry=TrashRetentionPolicy.ExpiresAt(r.TrashedAt,retentionDays);
            string? purgeBlock=PurgeBlock(r,eligible,retained);
            result.Add(new(r.Id,r.BatchId,r.Details.Title??Path.GetFileNameWithoutExtension(r.Original),r.Original,
                r.TrashedAt,retained?.Bytes??0,can,pending,can?null:!eligible?"Original location is no longer allowed.":retained==null?"Retained media is unavailable or changed.":"Original location is occupied or unavailable.")
            {
                ExpiresAt=expiry,ExpiryDue=expiry is {} due&&due<=(now??DateTimeOffset.UtcNow),
                CanPurge=purgeBlock==null,PurgeBlockReason=purgeBlock,
                Game=r.Details.Game,Favorite=r.Details.IsFavorite,Tags=r.Details.Tags,DurationSeconds=r.Details.RecordedDurationSeconds,
                AccountingSource=eligible&&retained is {} verified?new MediaSource(r.Retained,verified):null,
                CanPlay=eligible&&retained!=null&&!Marked(r,"purging")&&!Marked(r,"restoring")&&RetainedStorageValid(r)&&
                    (r.ReplayId==null?!SharedReplayManifest.IsManifest(r.Original):CanPreviewRetainedReplay(r.Id,allowed,token))
            });
        }
        return result.OrderByDescending(x=>x.TrashedAt).ToArray();
    }
    // Shared manifests need a separately qualified reference-graph purge.
    // Never delete a shared source pool through a Trash receipt.
    private string? PurgeBlock(Receipt r,bool eligible,FileStamp? retained)
    {
        if(!eligible)return "Original location is no longer allowed.";
        if(Marked(r,"restoring"))return "Finish or resolve the interrupted restore first.";
        if(retained is not {} stamp)return Marked(r,"purging")
            ?"Deletion was interrupted; retained identity cannot be verified."
            :"Retained media is unavailable or changed.";
        if(r.ReplayId!=null||SharedReplayManifest.IsManifest(r.Original))
            return "Shared replay references require a separate safe deletion workflow.";
        if(r.Managed&&ManagedLibraryArea.Open(r.AreaRoot!,r.AreaName!)?.Id!=r.AreaId)
            return "Managed folder ownership cannot be verified.";
        try
        {
            using var read=new MediaSource(r.Retained,stamp).OpenVerified();
            if(!LibraryFiles.HasSingleLink(read))return "Retained media has shared or unverified file links.";
        }
        catch(Exception ex)when(LibraryFiles.IsAccessError(ex)||ex is ExportException)
        {return "Retained media identity cannot be verified.";}
        return null;
    }

    internal void Purge(Guid id,bool confirmed,Func<string,bool> allowed,CancellationToken token)
    {
        if(!confirmed)throw new ExportException("Confirm irreversible Delete Permanently first.");
        var r=Read(id)??throw new ExportException("Trash receipt is unavailable.");
        if(Marked(r,"done")||Marked(r,"purged"))throw new ExportException("Trash entry is no longer available.");
        var retained=Match(r.Retained,r.Before);
        if(PurgeBlock(r,allowed(r.Original),retained) is {} reason)throw new ExportException(reason);
        var stamp=retained!.Value;
        using var ownership=MediaOwnership.Current.TryReserveVisibility([new(r.Retained,stamp),new(r.Original,r.Before)])
            ??throw new ExportException("Clip is in use by another media operation.");
        SharedReplaySourceProtection.RequireStableDestructivePath(r.Retained);
        token.ThrowIfCancellationRequested();
        // Persist intent before irreversible unlink. A missing file after an
        // interruption is unresolved, not evidence that we reclaimed its bytes.
        Mark(r,"purging");
        if(!LibraryFiles.TryDeleteVerified(r.Retained,stamp,requireSingleLink:true))
            throw new ExportException("Retained clip changed, is shared or locked. Nothing was deleted.");
        try{Mark(r,"purged");}
        catch(Exception ex)when(LibraryFiles.IsAccessError(ex))
        {throw new ExportException("Retained file was deleted, but the recovery receipt update failed. Disk space reclaimed is unknown.");}
    }

    internal async Task RestoreAsync(Guid id,Func<string,bool> allowed,
        Func<Guid,string,FileStamp,FileStamp,CancellationToken,Task> rebind,CancellationToken token)
    {
        var r=Read(id)??throw new ExportException("Trash receipt is unavailable.");
        if(Marked(r,"done")||Marked(r,"purged")||!allowed(r.Original))throw new ExportException("Trash restore is no longer available.");
        FileStamp? retained=Match(r.Retained,r.Before);
        if(retained is {} stamp)
        {
            if(!Missing(r.Original))throw new ExportException("Original location is occupied. Nothing was overwritten.");
            using var ownership=MediaOwnership.Current.TryReserveVisibility(
                [new(r.Retained,stamp),new(r.Original,r.Before)],r.ReplayId is Guid replay?[replay]:[])
                ??throw new ExportException("Clip is in use by another media operation.");
            SharedReplaySourceProtection.RequireStableDestructivePath(r.Retained);
            token.ThrowIfCancellationRequested();
            if(r.Managed)PrepareOriginalFolder(r);
            SharedReplaySourceProtection.RequireStableDestructivePath(r.Original);
            token.ThrowIfCancellationRequested();Mark(r,"restoring");
            if(!(r.Managed?LibraryFiles.TryMoveVerifiedWithinVolume(r.Retained,stamp,r.Original)
                :LibraryFiles.TryRenameVerifiedSibling(r.Retained,stamp,r.Original)))
                throw new ExportException("Retained clip changed or is locked. Nothing was overwritten.");
            await FinishAsync().ConfigureAwait(false);
        }
        else
        {
            if(!Marked(r,"restoring")||!Missing(r.Retained)||Match(r.Original,r.Before) is not {} restored)
                throw new ExportException("Retained clip is unavailable.");
            using var ownership=MediaOwnership.Current.TryReserveVisibility([new(r.Original,restored)],
                r.ReplayId is Guid replay?[replay]:[])??throw new ExportException("Restored clip is in use.");
            token.ThrowIfCancellationRequested();await FinishAsync().ConfigureAwait(false);
        }
        async Task FinishAsync()
        {
            var actual=Match(r.Original,r.Before)??throw new IOException("Restored clip identity changed.");
            using(var read=new MediaSource(r.Original,actual).OpenVerified())
                if(actual!=r.Before)ClipDetailsStore.Write(r.Original,r.Details);
            await rebind(r.IndexId,r.Original,r.Before,actual,CancellationToken.None).ConfigureAwait(false);
            Mark(r,"done");
        }
    }
}
