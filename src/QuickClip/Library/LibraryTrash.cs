using QuickClip.Media;
using static QuickClip.Library.LibraryDatabase;

namespace QuickClip.Library;

internal sealed partial class LibraryIndex
{
    // Active union results and their originals require the union workflow.
    internal Task ValidateTrashAsync(Guid id,long revision,MediaSource source,CancellationToken token)=>
        Run(token,ct=>{
            using var read=source.OpenVerified();
            using var db=_database.Open();
            if(Convert.ToInt64(Scalar(db,null,"""
                SELECT COUNT(*) FROM clips c JOIN roots r ON r.id=c.root_id
                WHERE c.id=$id AND c.revision=$revision AND c.path_key=$path
                  AND c.file_id=$identity AND c.created_ticks=$created AND c.modified_ticks=$modified AND c.bytes=$bytes
                  AND c.hidden=0 AND c.availability=0 AND r.availability=0
                  AND NOT EXISTS(SELECT 1 FROM replay_unions u WHERE u.clip_id=c.id)
                  AND NOT EXISTS(SELECT 1 FROM replay_union_members m JOIN replay_unions u ON u.clip_id=m.union_id
                    WHERE u.active=1 AND m.clip_id=c.id AND m.file_id=c.file_id AND m.created_ticks=c.created_ticks
                      AND m.modified_ticks=c.modified_ticks AND m.bytes=c.bytes);
                """,("$id",Id(id)),("$revision",revision),("$path",LibraryFiles.PathKey(source.Path)),
                ("$identity",source.Stamp.Identity),("$created",source.Stamp.Created),("$modified",source.Stamp.Modified),
                ("$bytes",source.Stamp.Bytes)))!=1)
                throw new LibraryConflictException("Clip changed or belongs to a combination. Refresh or undo the combination first.");
            ct.ThrowIfCancellationRequested();return true;
        });

    // Rename tunnelling can change creation time. Rebind only the original
    // index row and draft, never a different occupant or another clip's metadata.
    internal Task RebindTrashRestoreAsync(Guid id,string path,FileStamp before,FileStamp restored,CancellationToken token)=>
        Run(token,ct=>{
            if(!before.MatchesPublishedRename(restored))throw new IOException("Restored media identity changed.");
            using var read=new MediaSource(path,restored).OpenVerified();
            using var db=_database.Open();using var tx=db.BeginTransaction(deferred:false);
            // The restored handle proves which file now occupies this path. A scan may
            // have indexed a different occupant that was subsequently removed. Retire
            // only its stale path binding, preserving the row and all annotations.
            // Never detach reserved replay/remux identities or ambiguous same-file rows.
            Execute(db,tx,"""
                UPDATE clips SET path_key=NULL,availability=1
                WHERE id<>$id AND path_key=$key AND file_id IS NOT NULL AND file_id<>$identity
                  AND root_id=(SELECT root_id FROM clips WHERE id=$id)
                  AND NOT EXISTS(SELECT 1 FROM replay_retained_media WHERE clip_id=clips.id)
                  AND NOT EXISTS(SELECT 1 FROM replay_unions WHERE clip_id=clips.id)
                  AND NOT EXISTS(SELECT 1 FROM replay_union_members m JOIN replay_unions u ON u.clip_id=m.union_id
                      WHERE m.clip_id=clips.id AND u.active=1)
                  AND NOT EXISTS(SELECT 1 FROM remux_retained_media WHERE clip_id=clips.id);
                """,("$id",Id(id)),("$key",LibraryFiles.PathKey(path)),("$identity",before.Identity));
            int changed=Execute(db,tx,"""
                UPDATE clips SET path_key=$key,created_ticks=$newCreated,availability=0
                WHERE id=$id AND path=$path COLLATE NOCASE AND file_id=$identity
                  AND created_ticks IN ($created,$newCreated) AND modified_ticks=$modified AND bytes=$bytes
                  AND hidden=0 AND NOT EXISTS(SELECT 1 FROM clips other
                    WHERE other.root_id=clips.root_id AND other.id<>clips.id AND other.path_key=$key);
                """,("$id",Id(id)),("$path",path),("$key",LibraryFiles.PathKey(path)),("$identity",before.Identity),
                ("$created",before.Created),("$newCreated",restored.Created),("$modified",before.Modified),("$bytes",before.Bytes));
            if(changed!=1)throw new LibraryConflictException("Original index identity cannot be restored automatically. Media is retained.");
            if(before!=restored)
                Execute(db,tx,$"""
                    INSERT INTO edit_drafts(file_id,created_ticks,modified_ticks,bytes,version,start,end,payload)
                    SELECT $id,$newCreated,$modified,$bytes,version,start,end,payload FROM edit_drafts
                    WHERE {MatchDraft} AND version IN ($v1,$v2,$v3,$v4,$v5) ON CONFLICT DO NOTHING;
                    """,[..DraftKey(before),("$newCreated",restored.Created),("$v1",ClipEditDraft.Version),("$v2",ClipEditDraft.MultiRangeVersion),("$v3",ClipEditDraft.NativePartsVersion),("$v4",ClipEditDraft.NativeSoundVersion),("$v5",ClipEditDraft.NativeSoundsVersion)]);
            ct.ThrowIfCancellationRequested();tx.Commit();return true;
        });
}
