using QuickClip.Gallery;
using QuickClip.Library;
using QuickClip.Media;
using QuickClip.Recording;

namespace QuickClip.NativeUi;

internal sealed partial class NativeLibrarySession
{
    internal Task<NativeFileDropLease> OpenGalleryDragAsync(string[] ids,CancellationToken ct)
    {
        if(NativePreviewGate.Protected)throw new ExportException("External drag-out is unavailable in this contained preview.");
        if(ids.Length is <1 or >32||ids.Distinct(StringComparer.Ordinal).Count()!=ids.Length)
            throw new ExportException("Select 1–32 distinct clips to drag.");
        var frozen=ids.ToArray();
        return ReadAsync(async()=>{
            var sources=new List<MediaSource>();
            foreach(var id in frozen)
            {
                var (source,_)=await Library.ResolveEditAsync(id,ct);
                if(SharedReplayManifest.IsManifest(source.Path))
                    throw new ExportException("Shared recordings need a playable video. Choose Prepare video for dragging on the clip, then drag the completed file from Jobs.");
                sources.Add(source);
            }
            bool Allowed()=>!NativePreviewGate.Protected&&sources.All(s=>Library.CanEditPath(s.Path));
            return NativeFileDropLease.Open(sources.ToArray(),Allowed,ct);
        },ct);
    }

    // An explicit user action prepares a standalone, independently verified MP4.
    // The destination is fixed app-owned share storage, never an arbitrary folder.
    internal async Task<Guid> PrepareDragVideoAsync(string id,CancellationToken ct,MediaJobs? jobs=null)
    {
        if(NativePreviewGate.Protected)throw new ExportException("External drag-out is unavailable in this contained preview.");
        var (source,_)=await Library.ResolveEditAsync(id,ct);
        if(!SharedReplayManifest.IsManifest(source.Path))
            throw new ExportException("This clip is already a standalone video. Drag it directly from Clips.");
        var sources=MediaProcessing.Sources(source.Path,null);
        bool Allowed()=>!NativePreviewGate.Protected&&Library.CanEditPath(source.Path)&&Library.CanUseSharedSources(sources);
        if(!sources.Contains(source)||!Allowed())throw new ExportException("The selected recording changed.");
        using var held=MediaSource.HoldVerifiedReads(sources,ct);
        string folder=Path.Combine(ClipSharing.Folder,"share-"+Guid.NewGuid().ToString("N"));
        string destination=Path.Combine(folder,Path.GetFileNameWithoutExtension(source.Path)+".mp4");
        void Check()
        {
            if(!Allowed()||!NativePreviewGate.PermitsPath(folder,true,allowMissing:true)||
                !ClipSharing.OwnedSharePath(ClipSharing.Folder,destination,Path.GetFileName(folder)[6..]))
                throw new ExportException("The selected recording or prepared copy destination is unavailable.");
            SharedReplaySourceProtection.RequireMutableDirectory(folder);
        }
        Check();ct.ThrowIfCancellationRequested();
        return (jobs??MediaJobs.Current).Submit(new MediaJobRequest("Drag video · "+Path.GetFileNameWithoutExtension(source.Path),
            true,sources,destination,async(job,token)=>{
                Check();ClipSharing.ReserveShareFolder(folder);
                try
                {
                    using var directory=LibraryFiles.OpenSafeDirectory(folder);
                    string stable=LibraryFiles.StablePath(directory);
                    if(!stable.StartsWith(@"\\?\Volume{",StringComparison.OrdinalIgnoreCase))
                        throw new ExportException("Prepared video requires local share storage.");
                    string output=await CopySharedAsync(source,sources,destination,stable,job,token,Check);
                    if(!ClipSharing.RecordRetention(output,publishedByJob:true,expected:job.CommittedOutput))
                        job.WarnAfterPublication("Video saved, but its drag-out retention receipt could not be verified. Reveal the saved file instead.");
                    return output;
                }
                finally
                {
                    // Empty reservation only. Never recursively delete a prepared
                    // output or another occupant, including on cancel/failure.
                    try{Directory.Delete(folder);}catch(Exception ex)when(LibraryFiles.IsAccessError(ex)){}
                }
            }){ActivityName="Preparing drag video",AllowRetry=false}).Id;
    }

    internal static NativeFileDropLease OpenPreparedDrag(Guid id,CancellationToken ct,MediaJobs? jobs=null)
    {
        if(NativePreviewGate.Protected)throw new ExportException("External drag-out is unavailable in this contained preview.");
        jobs??=MediaJobs.Current;
        if(!jobs.Snapshot().Any(j=>j.Id==id&&j.Share&&j.CanReveal))
            throw new ExportException("The prepared video is unavailable.");
        NativeFileDropLease? result=null;
        try
        {
            if(!jobs.TryRevealOutput(id,path=>{
                // The job holds its original verified output identity during this
                // callback. A preexisting exact receipt is required, never adopted.
                var source=MediaSource.Capture(path);
                result=NativeFileDropLease.Open([source],()=>!NativePreviewGate.Protected,ct);
                if(!ClipSharing.RecordRetention(path,expected:source))
                    throw new ExportException("The prepared video receipt is missing or changed.");
            })||result==null)throw new ExportException("The prepared video is no longer available.");
            ct.ThrowIfCancellationRequested();
            var lease=result;result=null;return lease;
        }
        finally{result?.Dispose();}
    }
}
