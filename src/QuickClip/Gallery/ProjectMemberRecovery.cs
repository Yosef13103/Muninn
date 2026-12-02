using System.Text.Json;
using QuickClip.Discovery;
using QuickClip.Library;
using QuickClip.Media;
using QuickClip.Recording;

namespace QuickClip.Gallery;

// One durable intent per project. The verified rename is the commit point for
// membership; project.json is a recoverable projection of that decision.
// No recovery ever renames media, guesses a historical backup's name, or
// overwrites metadata which differs from both recorded transaction states.
internal static class ProjectMemberRecovery
{
    internal enum Boundary { IntentPublished, Renamed, BeforeMetadataPublish, MetadataPublished }
    internal const string PendingName = ".project-member-operation.json";
    private const int MaxJournalBytes = 524288;
    // Serialize synchronous intent publication/rename/reconciliation, including
    // a second workspace trying to open while a member operation is running.
    private static readonly object Gate = new();
    private static readonly StringComparer Names = StringComparer.OrdinalIgnoreCase;
    private sealed record Member(string Name, FileStamp Stamp);
    private sealed record Intent(int Version, ProjectWorkspace.RemovedMember Receipt, bool Restore,
        Member[] Before, Member? Music, string? BeforeHash);

    private static string Pending(Project p) => Path.Combine(p.Folder, PendingName);
    private static string Retained(Project p, Guid id) => Path.Combine(p.Folder, ".project-removed-"+id.ToString("N")+".bak");
    private static string ReceiptFile(Project p, Guid id) => Path.Combine(p.Folder, ".project-removed-"+id.ToString("N")+".json");
    private static bool SafeClip(string? name) => name!=null && CatalogPaths.SafeLeaf(name) && ClipLibrary.IsClipFile(name);
    private static bool ValidStamp(FileStamp stamp) => !string.IsNullOrWhiteSpace(stamp.Identity) && stamp.Bytes>=0;
    private static Member Capture(string path)
    {
        var stamp=MediaSource.Capture(path).Stamp;
        if(!ValidStamp(stamp))throw new IOException("A project member has no stable identity.");
        return new(Path.GetFileName(path),stamp);
    }

    private static T Read<T>(string path,int limit,out FileStamp stamp) where T:class
    {
        if(LibraryFiles.InspectPath(path,false)!=ClipAvailability.Available)
            throw new IOException("Project recovery information is unavailable.");
        using var handle=LibraryFiles.OpenMedia(path);
        if(!LibraryFiles.HasSingleLink(handle))throw new IOException("Project recovery information is shared or linked.");
        stamp=LibraryFiles.ReadStamp(handle);
        if(!ValidStamp(stamp)||stamp.Bytes<1||stamp.Bytes>limit)throw new IOException("Invalid project recovery information size.");
        using var stream=new FileStream(handle,FileAccess.Read);
        try{return JsonSerializer.Deserialize<T>(stream)??throw new IOException("Empty project recovery information.");}
        catch(JsonException ex){throw new IOException("Invalid project recovery information.",ex);}
    }

    private static void Validate(Project p,Intent intent)
    {
        var r=intent.Receipt;
        if(intent.Version!=1||r==null||r.Id==Guid.Empty||r.DirectoryIdentity!=p.DirectoryIdentity||
           !SafeClip(r.Name)||!ValidStamp(r.Stamp)||r.Position<0||r.Position>=512||
           intent.Before==null||intent.Before.Length>512||
           intent.Before.Any(m=>m==null||!SafeClip(m.Name)||!ValidStamp(m.Stamp))||
           intent.Before.Select(m=>m.Name).Distinct(Names).Count()!=intent.Before.Length||
           (intent.Music is {} music&&(!CatalogPaths.SafeLeaf(music.Name)||!ValidStamp(music.Stamp)))||
           (intent.BeforeHash!=null&&(intent.BeforeHash.Length!=64||!intent.BeforeHash.All(Uri.IsHexDigit))))
            throw new IOException("Invalid project member operation; recovery information retained.");
        int position=Array.FindIndex(intent.Before,m=>Names.Equals(m.Name,r.Name));
        if(intent.Restore?(position>=0||intent.Before.Length>=512):
            (position!=r.Position||position<0||!r.Stamp.MatchesPublishedRename(intent.Before[position].Stamp)))
            throw new IOException("Project recovery order is inconsistent.");
        if(Read<ProjectWorkspace.RemovedMember>(ReceiptFile(p,r.Id),16384,out _)!=r)
            throw new IOException("The original member receipt changed; recovery information retained.");
    }

    private static Member[] After(Intent intent)
    {
        var order=intent.Before.ToList();
        var r=intent.Receipt;
        if(intent.Restore)order.Insert(Math.Min(r.Position,order.Count),new(r.Name,r.Stamp));
        else order.RemoveAt(r.Position);
        return order.ToArray();
    }

    private static bool Present(string path)
    {
        var state=LibraryFiles.InspectPath(path,false);
        if(state==ClipAvailability.Unavailable)throw new IOException("A project recovery path is unavailable or linked.");
        return state==ClipAvailability.Available;
    }

    private static MediaSource VerifiedOccupant(string path,FileStamp stamp)
    {
        var actual=MediaSource.Capture(path);
        if(!stamp.MatchesPublishedRename(actual.Stamp))
            throw new IOException("A project file changed during member recovery; no files were overwritten.");
        return actual;
    }

    private static IDisposable VerifyInventory(Project p,Intent intent,Member[] order)
    {
        var files=Directory.EnumerateFiles(p.Folder).Where(ClipLibrary.IsClipFile)
            .Select(Path.GetFileName).OfType<string>().ToArray();
        if(files.Length!=order.Length||!files.ToHashSet(Names).SetEquals(order.Select(m=>m.Name)))
            throw new IOException("Project membership changed independently; recovery information retained.");
        var sources=new List<MediaSource>();
        foreach(var m in order)
        {
            string path=Path.Combine(p.Folder,m.Name);
            var actual=MediaSource.Capture(path);
            if(Names.Equals(m.Name,intent.Receipt.Name)?!m.Stamp.MatchesPublishedRename(actual.Stamp):m.Stamp!=actual.Stamp)
                throw new IOException("A project member changed independently; recovery information retained.");
            sources.Add(actual);
        }
        if(intent.Music is {} music)
        {
            var actual=MediaSource.Capture(Path.Combine(p.MusicFolder,music.Name));
            if(actual.Stamp!=music.Stamp)throw new IOException("The project soundtrack changed independently; recovery information retained.");
            sources.Add(actual);
        }
        return MediaSource.HoldVerifiedReads(sources);
    }

    private static Project Projection(Project p,Intent intent,Member[] order)
    {
        var result=new Project(p.Folder);
        if(result.DirectoryIdentity!=p.DirectoryIdentity||result.StableDirectory!=p.StableDirectory)
            throw new IOException("Project directory changed.");
        result.Clips.AddRange(order.Select(m=>Path.Combine(p.Folder,m.Name)));
        result.Music=intent.Music is {} music?Path.Combine(p.MusicFolder,music.Name):null;
        return result;
    }

    private static void Retire(Project p,FileStamp journal)
    {
        string path=Pending(p);
        SharedReplaySourceProtection.RequireMutable(path);
        if(!LibraryFiles.TryDeleteVerified(path,journal,requireSingleLink:true))
            throw new IOException("Project operation is recoverable but its journal is busy. Reopen the project.");
    }

    // Called before tolerant project.json loading. Complete the exact order
    // only when the target occupant proves that the rename already happened.
    internal static bool Recover(Project p,Action<Boundary>? fault=null)
    {
        lock(Gate)return RecoverCore(p,fault);
    }

    private static bool RecoverCore(Project p,Action<Boundary>? fault,FileStamp? expectedJournal=null)
    {
        if(!Present(Pending(p)))return false;
        using var directory=LibraryFiles.OpenSafeDirectory(p.Folder);
        if(LibraryFiles.ReadStamp(directory).Identity!=p.DirectoryIdentity||
           LibraryFiles.StablePath(directory)!=p.StableDirectory)
            throw new IOException("Project directory changed.");
        var intent=Read<Intent>(Pending(p),MaxJournalBytes,out var journal);
        if(expectedJournal is {} expectedStamp&&journal!=expectedStamp)
            throw new IOException("Project operation journal changed; recovery information retained.");
        Validate(p,intent);
        var r=intent.Receipt;
        string original=Path.Combine(p.Folder,r.Name),retained=Retained(p,r.Id);
        bool originalExists=Present(original),retainedExists=Present(retained);
        if(originalExists==retainedExists)
            throw new IOException("Project member recovery is ambiguous; both paths or neither path exist. Files retained.");
        string occupant=originalExists?original:retained;
        var occupantSource=VerifiedOccupant(occupant,r.Stamp);
        SharedReplaySourceProtection.RequireMutable(occupant);
        bool renamed=intent.Restore?originalExists:retainedExists;
        var order=renamed?After(intent):intent.Before;
        using var reads=VerifyInventory(p,intent,order);
        // Removed or not-yet-restored occupant also stays pinned until metadata settles.
        using var parkedRead=retainedExists?occupantSource.OpenVerified():null;
        var current=ProjectLibrary.MetadataHash(p);
        if(!renamed)
        {
            if(current!=intent.BeforeHash)throw new IOException("Project metadata changed before member rename; recovery information retained.");
        }
        else
        {
            var target=Projection(p,intent,order);
            string expected=ProjectLibrary.ExpectedMetadataHash(target);
            if(current!=expected)
            {
                if(current!=intent.BeforeHash)throw new IOException("Project metadata changed independently; recovery information retained.");
                ProjectLibrary.Save(target,()=>{
                    fault?.Invoke(Boundary.BeforeMetadataPublish);
                    if(ProjectLibrary.MetadataHash(p)!=intent.BeforeHash)
                        throw new IOException("Project metadata changed before publication.");
                });
                fault?.Invoke(Boundary.MetadataPublished);
                if(ProjectLibrary.MetadataHash(p)!=expected)throw new IOException("Project metadata publication could not be verified.");
            }
        }
        Retire(p,journal);
        return true;
    }

    internal static void Execute(Project p,ProjectWorkspace.RemovedMember receipt,bool restore,Action<Boundary>? fault)
    {
        lock(Gate)ExecuteCore(p,receipt,restore,fault);
    }

    private static void ExecuteCore(Project p,ProjectWorkspace.RemovedMember receipt,bool restore,Action<Boundary>? fault)
    {
        if(Present(Pending(p)))throw new IOException("Reopen the project to resolve its pending member operation.");
        var beforeHash=ProjectLibrary.MetadataHash(p);
        var intent=new Intent(1,receipt,restore,p.Clips.Select(Capture).ToArray(),
            p.Music==null?null:Capture(p.Music),beforeHash);
        Validate(p,intent);
        byte[] payload=JsonSerializer.SerializeToUtf8Bytes(intent);
        if(payload.Length>MaxJournalBytes)throw new IOException("Project member recovery information exceeds its size limit.");
        // Snapshot and verify the current inventory before publishing intent.
        using(VerifyInventory(p,intent,intent.Before))
        {
            ProjectMetadataWrite.Commit(Pending(p),stream=>stream.Write(payload),()=>{
                if(ProjectLibrary.MetadataHash(p)!=beforeHash)
                    throw new IOException("Project metadata changed before the operation.");
            },p.StableDirectory,p.DirectoryIdentity,overwrite:false);
        }
        var written=Read<Intent>(Pending(p),MaxJournalBytes,out var journal);
        if(!payload.AsSpan().SequenceEqual(JsonSerializer.SerializeToUtf8Bytes(written)))
            throw new IOException("Project operation journal changed before rename.");
        fault?.Invoke(Boundary.IntentPublished);
        using var journalRead=new MediaSource(Pending(p),journal).OpenVerified();
        if(ProjectLibrary.MetadataHash(p)!=beforeHash)throw new IOException("Project metadata changed before member rename.");
        string original=Path.Combine(p.Folder,receipt.Name),retained=Retained(p,receipt.Id);
        string from=restore?retained:original,to=restore?original:retained;
        var source=MediaSource.Capture(from);
        if(!receipt.Stamp.MatchesPublishedRename(source.Stamp))throw new IOException("Project member changed.");
        SharedReplaySourceProtection.RequireMutable(from);
        SharedReplaySourceProtection.RequireMutable(to);
        if(!LibraryFiles.TryRenameVerifiedSibling(from,source.Stamp,to))
            throw new IOException("Project member changed, is busy, or its destination is occupied. Reopen the project.");
        fault?.Invoke(Boundary.Renamed);
        journalRead.Dispose();
        if(!RecoverCore(p,fault,journal))throw new IOException("Project operation journal disappeared; reopen the project.");
        var completed=Projection(p,intent,After(intent));
        p.Clips.Clear();p.Clips.AddRange(completed.Clips);
    }
}
