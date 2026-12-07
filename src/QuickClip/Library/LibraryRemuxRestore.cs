using System.Text.Json;
using Microsoft.Data.Sqlite;
using QuickClip.Gallery;
using QuickClip.Media;
using QuickClip.NativeUi;
using QuickClip.Recording;
using static QuickClip.Library.LibraryDatabase;

namespace QuickClip.Library;

internal sealed partial class LibraryIndex
{
    internal sealed record RemuxRetained(string Id,string Name,string State,long RetainedBytes,bool CanUndo);
    private sealed record RemuxStored(Guid Operation,Guid ClipId,string Root,MediaSource Original,MediaSource Retained,
        string OriginalHash,MediaSource Output,string OutputHash,string? RestoredOutput,bool Current);

    private static RemuxStored[] ReadRemuxStored(SqliteConnection db,SqliteTransaction? tx,Guid? operation=null)
    {
        using var cmd=Command(db,tx,"""
            SELECT m.operation_id,m.clip_id,r.path,m.original_path,m.retained_path,m.original_stamp,m.original_sha256,
                m.output_path,m.output_stamp,m.output_sha256,s.output_retained_path,c.path,c.created_ticks,c.modified_ticks,c.bytes,c.file_id,
                c.hidden=0 AND c.availability=0 AND r.availability=0
                    AND NOT EXISTS(SELECT 1 FROM replay_retained_media k WHERE k.clip_id=c.id)
                    AND NOT EXISTS(SELECT 1 FROM replay_union_members p JOIN replay_unions u ON u.clip_id=p.union_id WHERE p.clip_id=c.id AND u.active=1)
            FROM remux_retained_media m JOIN clips c ON c.id=m.clip_id JOIN roots r ON r.id=c.root_id
            LEFT JOIN remux_restores s ON s.operation_id=m.operation_id
            WHERE ($op IS NULL OR m.operation_id=$op);
            """,("$op",operation?.ToString("N")));
        using var reader=cmd.ExecuteReader();
        var result=new List<RemuxStored>();
        while(reader.Read())
        {
            var original=new MediaSource(reader.GetString(3),JsonSerializer.Deserialize<FileStamp>(reader.GetString(5)));
            var output=new MediaSource(reader.GetString(7),JsonSerializer.Deserialize<FileStamp>(reader.GetString(8)));
            bool current=reader.GetBoolean(16)&&SavedRecordingFolders.Paths.Equals(reader.GetString(11),output.Path)&&
                output.Stamp==new FileStamp(reader.GetInt64(12),reader.GetInt64(13),reader.GetInt64(14),ReadText(reader,15));
            result.Add(new(Guid.ParseExact(reader.GetString(0),"N"),Guid.ParseExact(reader.GetString(1),"N"),reader.GetString(2),
                original,original with {Path=reader.GetString(4)},reader.GetString(6),output,reader.GetString(9),ReadText(reader,10),current));
        }
        return result.ToArray();
    }

    private static bool RemuxRestoreAllowed(RemuxStored item,AppSettings settings)
    {
        return settings.EnableLibraryIndex && item.Current && item.RestoredOutput==null &&
            SavedRecordingFolders.Paths.Equals(Path.ChangeExtension(item.Original.Path,".mp4"),item.Output.Path) &&
            LibraryFiles.Within(item.Original.Path,item.Root) &&
            ReplayStorageJournal.IsRecordedRetentionPath(item.Root,item.Retained.Path) &&
            SavedRecordingFolders.ContainsMedia(settings,item.Original.Path) && SavedRecordingFolders.ContainsMedia(settings,item.Output.Path) &&
            NativePreviewGate.PermitsPath(item.Original.Path,false,true) && NativePreviewGate.PermitsPath(item.Output.Path,false) &&
            NativePreviewGate.PermitsPath(item.Retained.Path,false) &&
            LibraryFiles.InspectPath(item.Original.Path,false)==ClipAvailability.Missing;
    }

    private static bool RemuxRestorePathClaimed(SqliteConnection db, SqliteTransaction? tx, RemuxStored item) =>
        Scalar(db, tx, """
            SELECT 1 FROM clips c WHERE c.id<>$id AND c.path_key=$key
                AND c.root_id=(SELECT root_id FROM clips WHERE id=$id)
                AND EXISTS(SELECT 1 FROM replay_retained_media k WHERE k.clip_id=c.id);
            """, ("$id", Id(item.ClipId)), ("$key", LibraryFiles.PathKey(item.Original.Path))) != null;

    internal Task<RemuxRetained[]> RemuxInventoryAsync(AppSettings settings,CancellationToken token) =>
        Run(token,cancellation=>
        {
            var journal=NewReplayJournal();
            // Report unresolved recovery, rather than hide the retained originals.
            var scope=CaptureGalleryReadScope() ?? GalleryReadScope.ForSettings(settings,()=>settings);
            try { journal.RecoverIfPending(scope); } catch(Exception ex) when(RemuxFailure(ex)) { }
            using var db=_database.Open();
            var result=new List<RemuxRetained>();
            foreach(var item in ReadRemuxStored(db,null))
            {
                cancellation.ThrowIfCancellationRequested();
                scope.RequireCurrent();
                if (!scope.AllowsPublic(item.Root,item.Original.Path) ||
                    !scope.AllowsPublic(item.Root,item.Output.Path) || !scope.AllowsDependency(item.Retained.Path) ||
                    (item.RestoredOutput != null && !scope.AllowsDependency(item.RestoredOutput))) continue;
                bool restored=item.RestoredOutput!=null;
                bool canUndo=false;
                string state=restored?"MP4 retained after restore":"Original MKV retained";
                try
                {
                    var kept=restored?item.Output with {Path=item.RestoredOutput!}:item.Retained;
                    kept.Verify();
                    if(!restored && !journal.Pending && RemuxRestoreAllowed(item,settings) &&
                        !RemuxRestorePathClaimed(db, null, item))
                    {
                        item.Output.Verify();
                        canUndo=true;
                    }
                    if(!restored&&!canUndo)state="Original retained; current clip unavailable or in use";
                }
                catch(Exception ex) when(RemuxFailure(ex)) {state="Needs attention; retained media could not be verified";}
                result.Add(new(item.Operation.ToString("N"),Path.GetFileName(item.Original.Path),state,
                    restored?item.Output.Stamp.Bytes:item.Original.Stamp.Bytes,canUndo));
            }
            return result.ToArray();
        });

    internal Task<bool> RestoreRemuxAsync(Guid operation,Func<AppSettings> settings,CancellationToken token,Action? beforeCommit=null) =>
        RunReplayStorageChange(token,(journal,cancellation)=>
        {
            using var db=_database.Open();
            using var tx=db.BeginTransaction(deferred:false);
            var scope=CaptureGalleryReadScope() ?? GalleryReadScope.ForSettings(settings(),settings);
            journal.Recover(db,tx,scope);
            var item=ReadRemuxStored(db,tx,operation).SingleOrDefault();
            scope.RequireCurrent();
            if(item==null||!scope.AllowsPublic(item.Root,item.Original.Path)||!scope.AllowsPublic(item.Root,item.Output.Path)||
                !scope.AllowsDependency(item.Retained.Path)||!RemuxRestoreAllowed(item,settings())||RemuxRestorePathClaimed(db,tx,item))
                throw new LibraryConflictException("The remux receipt is no longer eligible for restore.");
            using var ownership=MediaOwnership.Current.TryReserveVisibility([item.Output,item.Retained,item.Original],[item.ClipId])
                ?? throw new LibraryConflictException("The clip or retained original is in use.");
            using var pinned=LibraryFiles.OpenSafeDirectory(Path.GetDirectoryName(item.Original.Path)!);
            using var storage=LibraryFiles.OpenSafeDirectory(Path.GetDirectoryName(item.Retained.Path)!);
            SharedReplaySourceProtection.RequireStableDestructivePath(item.Original.Path);
            SharedReplaySourceProtection.RequireStableDestructivePath(item.Output.Path);
            var details=ReadRemuxDetails(db,tx,Id(item.ClipId),item.Output.Path);
            string keep=ReplayStorageJournal.AllocateManaged(item.Root,item.Output.Path);
            using(var original=item.Retained.OpenVerified())
            using(var output=item.Output.OpenVerified())
            {
                if(LibraryFiles.HashMedia(original,cancellation)!=item.OriginalHash||
                    LibraryFiles.HashMedia(output,cancellation)!=item.OutputHash)
                    throw new LibraryConflictException("The remuxed clip or retained original changed.");
            }
            journal.Apply(new(item.ClipId,false,
                [new(item.Root,item.Output,keep,item.OutputHash),new(item.Root,item.Retained,item.Original.Path,item.OriginalHash)],
                new(operation,details,Restore:true)),cancellation,scope:scope);
            var stamp=item.Original.Stamp;
            // Placement proved the name was vacant. Release a stale catalog
            // binding while retaining the former occupant's identity and annotations.
            Execute(db,tx,"""
                UPDATE clips SET path_key=NULL,availability=$missing WHERE id<>$id AND path_key=$key
                    AND root_id=(SELECT root_id FROM clips WHERE id=$id);
                INSERT INTO remux_restores(operation_id,output_retained_path) VALUES($op,$keep);
                UPDATE clips SET path=$path,path_key=$key,file_id=$identity,created_ticks=$created,
                    modified_ticks=$modified,bytes=$bytes,revision=revision+1 WHERE id=$id;
                UPDATE roots SET scan_revision=scan_revision+1 WHERE id=(SELECT root_id FROM clips WHERE id=$id);
                """,("$op",Id(operation)),("$keep",keep),("$path",item.Original.Path),("$key",LibraryFiles.PathKey(item.Original.Path)),
                ("$missing", (int)ClipAvailability.Missing),
                ("$identity",stamp.Identity),("$created",stamp.Created),("$modified",stamp.Modified),("$bytes",stamp.Bytes),("$id",Id(item.ClipId)));
            Execute(db, tx, "UPDATE physical_folder_tags SET current_path=$new WHERE clip_id=$id AND current_path=$old;",
                ("$new", item.Original.Path), ("$id", Id(item.ClipId)), ("$old", item.Output.Path));
            // Keep the latest draft (including an explicit clear), while retaining the MP4 draft too.
            Execute(db,tx,$"DELETE FROM edit_drafts WHERE {MatchDraft};",DraftKey(stamp));
            Execute(db,tx,$"""
                INSERT INTO edit_drafts(file_id,created_ticks,modified_ticks,bytes,version,start,end,payload)
                SELECT $newId,$newCreated,$newModified,$newBytes,version,start,end,payload FROM edit_drafts WHERE {MatchDraft};
                """,[..DraftKey(item.Output.Stamp),("$newId",stamp.Identity),("$newCreated",stamp.Created),
                    ("$newModified",stamp.Modified),("$newBytes",stamp.Bytes)]);
            beforeCommit?.Invoke();
            cancellation.ThrowIfCancellationRequested();
            using var publicRead=item.Original.OpenVerified();
            using var kept=(item.Output with {Path=keep}).OpenVerified();
            if(LibraryFiles.HashMedia(publicRead,cancellation)!=item.OriginalHash||LibraryFiles.HashMedia(kept,cancellation)!=item.OutputHash||
                LibraryFiles.InspectPath(item.Output.Path,false)!=ClipAvailability.Missing ||
                !settings().EnableLibraryIndex || !SavedRecordingFolders.ContainsMedia(settings(),item.Original.Path))
                throw new LibraryConflictException("Restored media or folder policy changed before commit.");
            tx.Commit();
            return true;
        });
}
