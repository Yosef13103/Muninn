using System.Text.Json;
using QuickClip.Gallery;
using QuickClip.Media;
using QuickClip.NativeUi;
using QuickClip.Recording;

namespace QuickClip.Library;

internal sealed partial class NativeTrashJournal
{
    // Only a live receipt may authorize a retained .bak as a shared manifest.
    // The ordinary .qclip parser and cross-root resolver are unchanged.
    internal sealed record RetainedReplayPreview(SharedReplayManifest Manifest,MediaSource Retained,
        MediaSource[] Sources,string Input,string[] Paths,IDisposable Reads):IDisposable
    {
        public void Dispose()=>Reads.Dispose();
    }

    private sealed class PreviewReads(params IDisposable[] leases):IDisposable
    {
        public void Dispose()
        {
            foreach(var lease in leases)lease.Dispose();
        }
    }

    private string RequireSharedPreviewRoot(Receipt r)
    {
        if(r.ReplayId is not Guid replay||replay==Guid.Empty||
            !SharedReplayManifest.IsManifest(r.Original)||Marked(r,"restoring")||
            libraryRoot(r.Original) is not {} root||!LibraryFiles.Within(r.Original,root)||
            ClipLibrary.IsMomentsPath(root)||!NativePreviewGate.PermitsPath(root,true)||
            !NativePreviewGate.PermitsPath(r.Retained,false))
            throw new ExportException("Retained shared replay is unavailable.");
        if(r.Managed&&(!SavedRecordingFolders.Paths.Equals(root,r.AreaRoot)||
            ManagedLibraryArea.Open(r.AreaRoot!,r.AreaName!)?.Id!=r.AreaId))
            throw new ExportException("Managed folder ownership cannot be verified.");
        return root;
    }

    internal RetainedReplayPreview OpenRetainedReplay(Guid id,Func<string,bool> allowed,CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var (retained,r)=RetainedSource(id,allowed);
        var root=RequireSharedPreviewRoot(r);
        var replay=r.ReplayId!.Value;

        IDisposable? manifestRead=null,sourceLease=null,playback=null;
        try
        {
            var handle=retained.OpenVerified();
            // FileStream owns this handle. Keep it until thumbnail/decoder teardown.
            var stream=new FileStream(handle,FileAccess.Read);
            manifestRead=stream;
            if(stream.Length is <2 or >SharedReplayManifest.MaxBytes)
                throw new InvalidDataException("Invalid retained replay manifest size.");
            var manifest=JsonSerializer.Deserialize<SharedReplayManifest>(stream)
                ??throw new InvalidDataException("Invalid retained replay manifest.");
            manifest.Validate();
            if(manifest.Id!=replay||manifest.IsCombined)
                throw new ExportException("The retained manifest does not match its receipt.");
            // Resolve only within the original configured root. Never search other
            // configured libraries or ancestors of the managed Deleted directory.
            var pool=SharedReplayManifest.Pool(root);
            if(LibraryFiles.InspectPath(pool,true)!=ClipAvailability.Available||
                !NativePreviewGate.PermitsPath(pool,true))
                throw new ExportException("The original shared source pool is unavailable.");
            foreach(var slice in manifest.Slices)
            {
                token.ThrowIfCancellationRequested();
                var path=SharedReplayManifest.ResolveSource(root,slice.RelativePath);
                if(!NativePreviewGate.PermitsPath(path,false)||!LibraryFiles.Within(path,pool))
                    throw new ExportException("The retained shared source is outside its authorized pool.");
            }
            // VerifiedPaths checks all four recorded stamp fields; the EDL opener
            // independently checks the captured stamps and pins exact local handles.
            var sources=manifest.VerifiedPaths(root).Select(MediaSource.Capture).ToArray();
            sourceLease=MediaOwnership.Current.TryAcquire(sources,[])
                ??throw new ExportException("A shared source is in use by another media operation.");
            var opened=manifest.OpenResolvedMpvEdl(retained,sources,token);
            playback=opened.Sources;
            var (current,receipt)=RetainedSource(id,allowed);
            if(current!=retained||receipt.ReplayId!=replay||receipt.Original!=r.Original||
                receipt.AreaId!=r.AreaId||receipt.AreaRoot!=r.AreaRoot||receipt.AreaName!=r.AreaName||
                !SavedRecordingFolders.Paths.Equals(RequireSharedPreviewRoot(receipt),root))
                throw new ExportException("The retained replay receipt changed.");
            token.ThrowIfCancellationRequested();
            var result=new RetainedReplayPreview(manifest,retained,sources,opened.Input,opened.Paths,
                new PreviewReads(playback,sourceLease,manifestRead));
            playback=sourceLease=manifestRead=null;
            return result;
        }
        finally
        {
            playback?.Dispose();sourceLease?.Dispose();manifestRead?.Dispose();
        }
    }

    private bool CanPreviewRetainedReplay(Guid id,Func<string,bool> allowed,CancellationToken token)
    {
        try{using var preview=OpenRetainedReplay(id,allowed,token);return true;}
        catch(Exception ex)when(LibraryFiles.IsAccessError(ex)||ex is ExportException or InvalidDataException or JsonException or ArgumentException or InvalidOperationException)
        {return false;}
    }
}
