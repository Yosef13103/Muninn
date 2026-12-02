using System.Security.Cryptography;
using QuickClip.Gallery;
using QuickClip.Library;
using QuickClip.Media;
using QuickClip.Recording;
using QuickClip.Web;

namespace QuickClip.NativeUi;

internal sealed partial class NativeLibrarySession
{
    // The folder picker is the authority for an external copy destination.
    // Each item is a separately cancellable job with an exact source and
    // destination reservation. No project hardlinks, source edits or overwrites.
    internal async Task<(Guid[] Queued,string[] Errors)> CopyClipsToFolderAsync(string[] ids,string directory,CancellationToken token,MediaJobs? jobs=null)
    {
        if(ids.Length is <1 or >32||ids.Distinct(StringComparer.Ordinal).Count()!=ids.Length)
            throw new ArgumentException("Choose 1–32 distinct clips.");
        directory=LibraryFiles.RootPath(directory);
        void CheckDirectory()
        {
            if(!NativePreviewGate.PermitsPath(directory,true)||
                LibraryFiles.Within(directory,AppProfile.LocalDirectory)||
                SavedRecordingFolders.Additional(AppSettings.Current).Prepend(AppSettings.Current.ClipsFolder)
                    .Any(r=>!string.IsNullOrWhiteSpace(r)&&LibraryFiles.Within(directory,r)))
                throw new ExportException("Choose a copy destination outside the library and protected folders.");
            SharedReplaySourceProtection.RequireMutableDirectory(directory);
        }
        CheckDirectory();
        using var pin=LibraryFiles.OpenSafeDirectory(directory);
        string stable=LibraryFiles.StablePath(pin);
        if(!LibraryFiles.TryReadFileId(pin,out var volume,out var low,out var high))
            throw new ExportException("The destination identity is unavailable.");
        bool SameDirectory(Microsoft.Win32.SafeHandles.SafeFileHandle handle)=>
            LibraryFiles.StablePath(handle)==stable&&LibraryFiles.TryReadFileId(handle,out var v,out var l,out var h)&&
            (v,l,h)==(volume,low,high);
        if(!stable.StartsWith(@"\\?\Volume{",StringComparison.OrdinalIgnoreCase))
            throw new ExportException("Choose a stable local disk folder.");
        var queued=new List<Guid>();var errors=new List<string>();
        var reserved=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach(var id in ids)
        {
            if(token.IsCancellationRequested)break;
            try
            {
                var (source,_)=await Library.ResolveEditAsync(id,token);
                bool shared=SharedReplayManifest.IsManifest(source.Path);
                var sources=MediaProcessing.Sources(source.Path,null);
                if(!sources.Contains(source)||!Library.CanUseSharedSources(sources))
                    throw new ExportException("The selected recording changed.");
                using var reads=MediaSource.HoldVerifiedReads(sources,token);
                string extension=shared?".mp4":Path.GetExtension(source.Path);
                string destination;
                int ordinal=1;
                do{destination=ClipNaming.Candidate(directory,Path.GetFileNameWithoutExtension(source.Path),extension,ordinal++);}
                while(Path.Exists(destination)||!reserved.Add(destination));
                token.ThrowIfCancellationRequested();
                var submission=(jobs??MediaJobs.Current).Submit(new MediaJobRequest("Copy "+Path.GetFileName(destination),false,sources,destination,async(job,ct)=>{
                    CheckDirectory();
                    using var current=LibraryFiles.OpenSafeDirectory(directory);
                    if(!SameDirectory(current))
                        throw new ExportException("The selected destination changed.");
                    if(!Library.CanEditPath(source.Path)||!Library.CanUseSharedSources(sources))
                        throw new ExportException("The selected recording is no longer available.");
                    var physical=Path.Combine(stable,Path.GetFileName(destination));
                    if(Path.Exists(destination)||Path.Exists(physical))
                        throw new ExportException("The copy destination became occupied.");
                    void CheckPublication()
                    {
                        CheckDirectory();
                        if(!Library.CanEditPath(source.Path)||!Library.CanUseSharedSources(sources))
                            throw new ExportException("The source permission changed before publication.");
                    }
                    if(shared)
                        return await CopySharedAsync(source,sources,destination,stable,job,ct,CheckPublication);
                    return await CopyVerifiedAsync(source,destination,stable,job,ct,CheckPublication);
                }){ActivityName="Copying clip",AllowRetry=false});
                queued.Add(submission.Id);
            }
            catch(OperationCanceledException)when(token.IsCancellationRequested){break;}
            catch(Exception ex)when(ex is ExportException or IOException or UnauthorizedAccessException or ArgumentException or BridgeException)
            {errors.Add("A selected clip could not be queued. "+ex.Message);}
        }
        return (queued.ToArray(),errors.ToArray());
    }

    private static async Task<string> CopySharedAsync(MediaSource source,MediaSource[] sources,string destination,string stable,
        MediaJobContext job,CancellationToken ct,Action checkDirectory)
    {
        // Use a unique app-owned stage for the validated standalone MP4, then
        // publish through the verified copy path (never copy the manifest).
        string temp=Path.Combine(AppProfile.TempDirectory,"shared-media");
        Directory.CreateDirectory(temp);
        string output=Path.Combine(temp,Guid.NewGuid().ToString("N")+".mp4");
        MediaSource? made=null;
        try
        {
            await SharedReplayExporter.ExportAsync(source.Path,output,job,ct,sources);
            made=MediaSource.Capture(output);
            return await CopyVerifiedAsync(made,destination,stable,job,ct,checkDirectory);
        }
        finally
        {
            if(made!=null)
                try{LibraryFiles.TryDeleteVerified(made.Path,made.Stamp,requireSingleLink:true);}
                catch(Exception ex)when(LibraryFiles.IsAccessError(ex)||ex is ExportException){}
        }
    }

    private static async Task<string> CopyVerifiedAsync(MediaSource source,string destination,string stable,MediaJobContext job,CancellationToken ct,Action checkDirectory)
    {
        MediaProcessing.CheckFreeSpace(Path.GetDirectoryName(destination)!,source.Stamp.Bytes);
        using var read=source.OpenVerified();
        var (stage,writer)=MediaStaging.ReserveOpen(stable,Path.GetExtension(destination));
        using(stage)
        {
            byte[] digest;
            using(writer)
            using(var input=new FileStream(read,FileAccess.Read,65536,false))
            using(var hash=IncrementalHash.CreateHash(HashAlgorithmName.SHA256))
            {
                byte[] buffer=new byte[1024*1024];long copied=0;int n;
                while((n=await input.ReadAsync(buffer,ct))!=0)
                {
                    hash.AppendData(buffer,0,n);await writer.WriteAsync(buffer.AsMemory(0,n),ct);
                    copied+=n;job.Progress(1,(double)copied/source.Stamp.Bytes);
                }
                if(copied!=source.Stamp.Bytes||copied<=0)throw new ExportException("The copy was incomplete.");
                writer.Flush(flushToDisk:true);digest=hash.GetHashAndReset();
            }
            job.Validating();
            var stamp=stage.ReadCompletedStamp();
            using(var checkedRead=new MediaSource(stage.Path,stamp).OpenVerified())
            using(var input=new FileStream(checkedRead,FileAccess.Read,65536,false))
            {
                byte[] actualDigest=await SHA256.HashDataAsync(input,ct);
                if(stamp.Bytes!=source.Stamp.Bytes||!CryptographicOperations.FixedTimeEquals(digest,actualDigest))
                    throw new ExportException("The copied file did not match the source.");
            }
            ct.ThrowIfCancellationRequested();
            checkDirectory();
            using var current=LibraryFiles.OpenSafeDirectory(Path.GetDirectoryName(destination)!);
            if(LibraryFiles.StablePath(current)!=stable||!LibraryFiles.TryRenameVerifiedSibling(stage.Path,stamp,Path.Combine(stable,Path.GetFileName(destination))))
                throw new ExportException("The copy destination changed or became occupied.");
            return job.Published(new MediaSource(destination,stamp));
        }
    }
}
