using QuickClip.Library;
using QuickClip.Media;
using QuickClip.Recording;

namespace QuickClip.Gallery;

// Native Projects uses the original project.json and owned clip/music directory.
// It deliberately never treats the project directory as another indexed gallery.
internal sealed class ProjectWorkspace(string root, Func<bool> rootAllowed, Action<ProjectMemberRecovery.Boundary>? memberFault = null)
{
    internal string Root { get; } = Path.GetFullPath(root);
    private string ProjectsRoot => ProjectLibrary.Root(Root);

    private void CheckRoot()
    {
        if(!rootAllowed() || LibraryFiles.InspectPath(Root,true)!=ClipAvailability.Available)
            throw new ExportException("The selected library root is no longer available.");
        if(Directory.Exists(ProjectsRoot)&&LibraryFiles.InspectPath(ProjectsRoot,true)!=ClipAvailability.Available)
            throw new ExportException("The Projects folder is unavailable or linked.");
    }
    internal ProjectSummary[] List()
    {
        CheckRoot();
        if(!Directory.Exists(ProjectsRoot))return [];
        return Directory.EnumerateDirectories(ProjectsRoot)
            .Where(d=>LibraryFiles.InspectPath(d,true)==ClipAvailability.Available)
            .Select(d=>new ProjectSummary(Path.GetFileName(d),d,
                Directory.EnumerateFiles(d).Count(p=>ClipLibrary.IsClipFile(p)&&LibraryFiles.InspectPath(p,false)==ClipAvailability.Available)))
            .OrderBy(p=>p.Name,StringComparer.OrdinalIgnoreCase).ToArray();
    }
    internal Project Create(string name)
    {
        CheckRoot();CheckName(name);return ProjectLibrary.Create(Root,name);
    }
    internal Project Open(string folder)
    {
        CheckRoot();
        if(!string.Equals(Path.GetDirectoryName(Path.GetFullPath(folder)),ProjectsRoot,StringComparison.OrdinalIgnoreCase)||
            LibraryFiles.InspectPath(folder,true)!=ClipAvailability.Available)
            throw new ExportException("Choose an existing project in this library.");
        var project=new Project(folder);
        bool recovered=ProjectMemberRecovery.Recover(project);
        var p=ProjectLibrary.LoadVerified(project);
        p.RecoveredMemberOperation=recovered;
        foreach(var clip in p.Clips)CheckChild(p,clip,false);
        if(p.Music!=null)CheckChild(p,p.Music,true);
        return p;
    }
    private static void CheckName(string name)
    {
        if(name.Trim().Length is <1 or >80 || name.Any(char.IsControl))
            throw new ArgumentException("Enter a project name from 1 to 80 characters.");
    }
    private static void CheckChild(Project p,string path,bool music)
    {
        var parent=music?p.MusicFolder:p.Folder;
        if(!string.Equals(Path.GetDirectoryName(Path.GetFullPath(path)),parent,StringComparison.OrdinalIgnoreCase)||
            LibraryFiles.InspectPath(path,false)!=ClipAvailability.Available)
            throw new ExportException("A project member is unavailable or linked. Reopen the project.");
    }
    private void Verify(Project p)
    {
        var current=Open(p.Folder);
        if(current.DirectoryIdentity!=p.DirectoryIdentity||current.StableDirectory!=p.StableDirectory||
            !current.Clips.SequenceEqual(p.Clips,StringComparer.OrdinalIgnoreCase)||
            !string.Equals(current.Music,p.Music,StringComparison.OrdinalIgnoreCase))
            throw new ExportException("The project changed. Reopen it before editing.");
    }
    // Preview is read-only: do not reconcile a pending member operation on
    // the decoder worker. The normal Open command owns that recovery.
    internal (MediaSource[] Clips,MediaSource? Music) PreviewMembers(Project p)
    {
        CheckRoot();
        using var directory=PinProject(p);
        if(LibraryFiles.InspectPath(Path.Combine(p.Folder,ProjectMemberRecovery.PendingName),false)!=ClipAvailability.Missing)
            throw new ExportException("Reopen the project to resolve its pending member operation.");
        var current=ProjectLibrary.LoadVerified(new Project(p.Folder));
        if(current.DirectoryIdentity!=p.DirectoryIdentity||current.StableDirectory!=p.StableDirectory||
            !current.Clips.SequenceEqual(p.Clips,StringComparer.OrdinalIgnoreCase)||
            !string.Equals(current.Music,p.Music,StringComparison.OrdinalIgnoreCase))
            throw new ExportException("The project changed. Reopen it before previewing.");
        if(current.Clips.Count is <1 or >512)throw new ExportException("Open a project containing 1–512 clips.");
        var clips=current.Clips.Select(path=>{
            CheckChild(p,path,false);
            if(SharedReplayManifest.IsManifest(path))
                throw new ExportException("This legacy shared project member must be materialized before preview.");
            return MediaSource.Capture(path);
        }).ToArray();
        if(current.Music!=null)CheckChild(p,current.Music,true);
        return (clips,current.Music==null?null:MediaSource.Capture(current.Music));
    }

    internal Project Rename(Project p,string name)
    {
        CheckName(name);Verify(p);return Open(ProjectLibrary.RenameFolder(p,name));
    }
    internal void Move(Project p,int from,int to)
    {
        Verify(p);
        if(from<0||to<0||from>=p.Clips.Count||to>=p.Clips.Count)throw new ArgumentOutOfRangeException(nameof(from));
        if(from==to)return;
        var item=p.Clips[from];p.Clips.RemoveAt(from);p.Clips.Insert(to,item);
        try{ProjectLibrary.Save(p);}
        catch{p.Clips.RemoveAt(to);p.Clips.Insert(from,item);throw;}
    }

    // Ordinary clips use a hard link where possible; copies are staged and never
    // overwrite. Shared manifests are materialized into independent media instead
    // of copying a fragile reference to a private pooled recording.
    internal async Task<int> AddAsync(Project p,IReadOnlyList<MediaSource> sources,CancellationToken ct)
    {
        Verify(p);
        if(sources.Count is <1 or >256||p.Clips.Count+sources.Count>512)
            throw new ExportException("Select up to 256 clips; a project can contain up to 512.");
        int added=0;
        foreach(var source in sources)
        {
            ct.ThrowIfCancellationRequested();CheckRoot();
            SharedReplaySourceProtection.RequireMutable(source.Path);
            bool shared=SharedReplayManifest.IsManifest(source.Path);
            var all=shared?MediaProcessing.Sources(source.Path,null):[source];
            if(!all.Contains(source))throw new ExportException("The selected clip changed.");
            using var pinned=MediaSource.HoldVerifiedReads(all,ct);
            if(!shared&&p.Clips.Any(path=>MediaSource.Capture(path).Stamp.SameOccupant(source.Stamp)))continue;
            // Project-owned path only; existing original names never overwritten.
            var target=ClipNaming.AvailablePath(p.Folder,Path.GetFileNameWithoutExtension(source.Path),shared?".mkv":Path.GetExtension(source.Path));
            using var reservation=MediaOwnership.Current.TryAcquire(all,[target])??throw new ExportException("A source is busy.");
            using var directory=LibraryFiles.OpenSafeDirectory(p.Folder);
            if(LibraryFiles.ReadStamp(directory).Identity!=p.DirectoryIdentity)throw new IOException("Project folder changed.");
            if(shared)
            {
                await SharedReplayExporter.ExportAsync(source.Path,target,null,ct,all);
            }
            else if(!ProjectLibrary.TryLink(source.Path,target))
            {
                await CopyVerifiedAsync(source,target,ct);
            }
            // Each completed member is recoverable even if saving the order fails;
            // original loader appends unlisted project media on next open.
            p.Clips.Add(target);ProjectLibrary.Save(p);added++;
        }
        return added;
    }

    internal async Task SetMusicAsync(Project p,MediaSource? source,CancellationToken ct)
    {
        Verify(p);
        var old=p.Music;
        if(source==null){p.Music=null;try{ProjectLibrary.Save(p);}catch{p.Music=old;throw;}return;}
        using var read=source.OpenVerified();
        var info=await MediaInfo.ProbeAsync(source.Path,ct,localOnly:true);
        if(info.Audio.Count==0||info.Duration<=0)throw new ExportException("Choose a readable audio file.");
        if(old!=null&&MediaSource.Capture(old).Stamp.SameOccupant(source.Stamp))return;
        MediaProcessing.RequireSafeDirectory(p.MusicFolder);
        Directory.CreateDirectory(p.MusicFolder);
        var target=ClipNaming.AvailablePath(p.MusicFolder,Path.GetFileNameWithoutExtension(source.Path),Path.GetExtension(source.Path));
        using var lease=MediaOwnership.Current.TryAcquire([source],[target])??throw new ExportException("The music file is busy.");
        await CopyVerifiedAsync(source,target,ct);
        p.Music=target;
        try{ProjectLibrary.Save(p);}
        catch{p.Music=old;throw;}
        // Retain replaced music files; removing the soundtrack is a metadata operation.
    }
    private static async Task CopyVerifiedAsync(MediaSource source,string target,CancellationToken ct)
    {
        var stable=MediaSource.HoldVerifiedPaths([source],ct);
        using var held=stable.Reads;
        await MediaProcessing.PublishAsync(target,Path.GetExtension(target),null,async stage=>{
            await using var input=new FileStream(stable.Paths[0],FileMode.Open,FileAccess.Read,FileShare.Read,65536,true);
            await using var output=new FileStream(stage,FileMode.Truncate,FileAccess.Write,FileShare.None,65536,true);
            await input.CopyToAsync(output,ct);await output.FlushAsync(ct);
            if(output.Length!=source.Stamp.Bytes)throw new IOException("Incomplete project copy.");
        },ct);
    }

    internal sealed record RemovedMember(Guid Id,string Name,int Position,FileStamp Stamp,string DirectoryIdentity)
    {
        public override string ToString()=>Name;
    }
    private static string RemovedStem(Guid id)=>".project-removed-"+id.ToString("N");
    private static string RemovedPath(Project p,Guid id)=>Path.Combine(p.Folder,RemovedStem(id)+".bak");
    private static string ReceiptPath(Project p,Guid id)=>Path.Combine(p.Folder,RemovedStem(id)+".json");
    private static Microsoft.Win32.SafeHandles.SafeFileHandle PinProject(Project p)
    {
        var handle=LibraryFiles.OpenSafeDirectory(p.Folder);
        if(LibraryFiles.ReadStamp(handle).Identity==p.DirectoryIdentity&&LibraryFiles.StablePath(handle)==p.StableDirectory)return handle;
        handle.Dispose();throw new IOException("Project folder changed.");
    }

    // Receipt is published before the rename. The original filename and ordinal
    // survive interruption and reopen; old opaque .bak files are left untouched.
    internal void Remove(Project p,int index)
    {
        Verify(p);
        using var directory=PinProject(p);
        var path=p.Clips[index];var source=MediaSource.Capture(path);
        SharedReplaySourceProtection.RequireMutable(path);
        using var lease=MediaOwnership.Current.TryReserveVisibility([source])??throw new ExportException("The project member is busy.");
        if(source.Stamp.Identity==null)throw new ExportException("The project member has no stable file identity.");
        var receipt=new RemovedMember(Guid.NewGuid(),Path.GetFileName(path),index,source.Stamp,p.DirectoryIdentity);
        ProjectMetadataWrite.Commit(ReceiptPath(p,receipt.Id),stream=>System.Text.Json.JsonSerializer.Serialize(stream,receipt),null,p.StableDirectory,p.DirectoryIdentity,overwrite:false);
        ProjectMemberRecovery.Execute(p,receipt,restore:false,memberFault);
    }

    internal RemovedMember[] RemovedMembers(Project p)
    {
        Verify(p);
        using var directory=PinProject(p);
        var result=new List<RemovedMember>();
        foreach(var path in Directory.EnumerateFiles(p.Folder,".project-removed-*.json"))
        {
            try
            {
                if(LibraryFiles.InspectPath(path,false)!=ClipAvailability.Available)continue;
                using var handle=LibraryFiles.OpenMedia(path);
                if(RandomAccess.GetLength(handle)>16384)continue;
                using var stream=new FileStream(handle,FileAccess.Read);
                var receipt=System.Text.Json.JsonSerializer.Deserialize<RemovedMember>(stream);
                if(receipt==null||receipt.Id==Guid.Empty||receipt.DirectoryIdentity!=p.DirectoryIdentity||
                    !string.Equals(path,ReceiptPath(p,receipt.Id),StringComparison.OrdinalIgnoreCase)||
                    !QuickClip.Discovery.CatalogPaths.SafeLeaf(receipt.Name)||receipt.Position<0||
                    !ClipLibrary.IsClipFile(Path.Combine(p.Folder,receipt.Name)))continue;
                var retained=RemovedPath(p,receipt.Id);
                if(LibraryFiles.InspectPath(retained,false)!=ClipAvailability.Available)continue;
                if(!receipt.Stamp.MatchesPublishedRename(MediaSource.Capture(retained).Stamp))continue;
                result.Add(receipt);
            }
            catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or System.Text.Json.JsonException or ExportException or ArgumentException)
            { Log.Failure(DiagnosticCategory.Library,"Project recovery receipt unavailable",ex); }
        }
        return result.OrderBy(r=>r.Position).ThenBy(r=>r.Name,StringComparer.OrdinalIgnoreCase).ToArray();
    }

    internal void RestoreRemoved(Project p,Guid id)
    {
        var receipt=RemovedMembers(p).SingleOrDefault(r=>r.Id==id)??throw new ExportException("The retained member changed or is unavailable.");
        using var directory=PinProject(p);
        var retained=RemovedPath(p,id);
        var destination=Path.Combine(p.Folder,receipt.Name);
        if(LibraryFiles.InspectPath(destination,false)!=ClipAvailability.Missing||Directory.Exists(destination))
            throw new ExportException("The original project filename is already occupied.");
        if(p.Clips.Count>=512)throw new ExportException("A project can contain up to 512 clips.");
        var source=MediaSource.Capture(retained);
        if(!receipt.Stamp.MatchesPublishedRename(source.Stamp))throw new ExportException("The retained member changed.");
        SharedReplaySourceProtection.RequireMutable(retained);
        SharedReplaySourceProtection.RequireMutable(destination);
        using var lease=MediaOwnership.Current.TryReserveVisibility([source])??throw new ExportException("The retained member is busy.");
        ProjectMemberRecovery.Execute(p,receipt,restore:true,memberFault);
    }

    internal (Guid Id,Task<MediaJobView> Completion) Export(Project p,bool software,MediaJobs jobs,
        Func<string,CancellationToken,Task> indexPublished,Action? published,CancellationToken ct)
    {
        Verify(p);ct.ThrowIfCancellationRequested();
        if(p.Clips.Count is <1 or >64)throw new ExportException("Export a project containing 1–64 clips.");
        var clips=p.Clips.Select(path=>MediaProcessing.Sources(path,null)).ToArray();
        var music=p.Music==null?null:MediaSource.Capture(p.Music);
        var all=clips.SelectMany(s=>s).Concat(music==null?[]:[music]).Distinct().ToArray();
        using var reads=MediaSource.HoldVerifiedReads(all,ct);
        var dir=Path.Combine(Root,"Montages");
        MediaProcessing.RequireSafeDirectory(dir);Directory.CreateDirectory(dir);
        var details=new ClipDetails(DateTimeOffset.UtcNow,"Montage",p.Name);
        var target=ClipNaming.AvailablePath(dir,ClipNaming.Stem(AppSettings.Current.ClipFilenameTemplate,"Montage",details.CapturedAt,p.Name),".mp4");
        return jobs.Submit(new(Path.GetFileName(target),false,all,target,async(job,token)=>{
            CheckRoot();
            using var pin=MediaSource.HoldVerifiedReads(all,token);
            var leases=new List<IDisposable>();
            try
            {
                var media=new List<MediaInfo>();
                foreach(var sources in clips)
                {
                    var source=sources[0];string path;
                    if(SharedReplayManifest.IsManifest(source.Path))
                    {
                        var prepared=await SharedReplayMaterializer.PrepareAsync(source.Path,null,token,sources);
                        leases.Add(prepared);path=prepared.Path;
                    }
                    else
                    {
                        var stable=MediaSource.HoldVerifiedPaths([source],token);leases.Add(stable.Reads);path=stable.Paths[0];
                    }
                    var info=await MediaInfo.ProbeAsync(path,token,localOnly:true);
                    if(info.Video==null||!double.IsFinite(info.Duration)||info.Duration<=0)throw new ExportException("A project clip has no readable video.");
                    media.Add(info);
                }
                MediaInfo? soundtrack=null;
                if(music!=null)
                {
                    var stable=MediaSource.HoldVerifiedPaths([music],token);leases.Add(stable.Reads);
                    soundtrack=await MediaInfo.ProbeAsync(stable.Paths[0],token,localOnly:true);
                    if(soundtrack.Audio.Count==0)throw new ExportException("The soundtrack is unreadable.");
                }
                var names=Montage.TrackNames(media,true);
                if(soundtrack!=null)names.Add(Montage.MusicTrackName);
                double duration=media.Sum(x=>x.Duration);
                if(duration>3600||names.Count>16||names.Distinct().Count()!=names.Count||names.Any(ExportBuilder.IsReservedMixTitle))
                    throw new ExportException("The project duration or audio layout exceeds export limits.");
                MediaProcessing.CheckFreeSpace(dir,media.Sum(x=>x.Size));
                var encoder=software?VideoEncoders.Find("libx264")!:Montage.ChooseEncoder(await VideoEncoders.GetAvailableAsync().WaitAsync(token));
                var output=await MontagePublication.PublishAsync(target,details,async stage=>{
                    await job.EncodeAsync(encoder.Id,async()=>{
                        await Montage.ExportAsync(media,soundtrack,encoder,stage,new ProgressCallback<double>(v=>job.Progress(1,v)),token,hybridAudio:true,deletePartial:false);
                        return true;
                    },token);
                    job.Validating();var actual=await MediaInfo.ProbeAsync(stage,token,localOnly:true);
                    var first=media[0].Video!;
                    if(actual.Video==null||actual.Video.Width!=(first.Width&~1)||actual.Video.Height!=(first.Height&~1)||
                       Math.Abs(actual.Duration-duration)>.5||!actual.EditableAudio.Select(a=>a.DisplayName).SequenceEqual(names)||
                       (names.Count>1&&actual.PlaybackMix==null))throw new ExportException("Project export validation failed.");
                    CheckRoot();MediaProcessing.RequireSafeDirectory(dir);
                },job,indexPublished,published,token);
                return output;
            }
            finally{for(int i=leases.Count-1;i>=0;i--)leases[i].Dispose();}
        }));
    }
}
