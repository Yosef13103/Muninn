using System.Windows;
using QuickClip.Gallery;
using QuickClip.Library;
using QuickClip.Media;
using QuickClip.Recording;

namespace QuickClip.NativeUi;

// Only verified standalone media can be advertised to another application.
// Ownership and non-delete-sharing handles last until the shell handoff returns.
internal sealed class NativeFileDropLease:IDisposable
{
    private readonly MediaSource[] sources;
    private readonly Func<bool> allowed;
    private IDisposable? ownership,reads;

    private NativeFileDropLease(MediaSource[] sources,Func<bool> allowed,IDisposable ownership,IDisposable reads)
    {this.sources=sources;this.allowed=allowed;this.ownership=ownership;this.reads=reads;}

    internal static NativeFileDropLease Open(MediaSource[] sources,Func<bool> allowed,CancellationToken ct)
    {
        sources=sources.ToArray();
        if(sources.Length is <1 or >32||sources.Select(s=>s.Path).Distinct(StringComparer.OrdinalIgnoreCase).Count()!=sources.Length||
            sources.Any(s=>s.Stamp.Identity==null||!LibraryFiles.EligibleFile(s.Path)||
                SharedReplayManifest.IsManifest(s.Path)||ClipLibrary.IsMomentsPath(s.Path)||
                ClipLibrary.IsSourcePoolPath(s.Path)||ManagedLibraryArea.Contains(s.Path)||
                !NativePreviewGate.PermitsPath(s.Path,false))||!allowed())
            throw new ExportException("Choose available standalone videos for drag-out.");
        var lease=MediaOwnership.Current.TryAcquire(sources,[])
            ??throw new ExportException("A selected clip is in use.");
        IDisposable? held=null;
        try
        {
            // Explorer accepts normal local paths. Reject remappable drive aliases;
            // verify the same handle-backed identities before handing them off.
            foreach(var source in sources)
            {
                ct.ThrowIfCancellationRequested();
                SharedReplaySourceProtection.RequireStableDestructivePath(source.Path);
            }
            var pinned=MediaSource.HoldVerifiedPaths(sources,ct);held=pinned.Reads;
            if(!allowed())throw new ExportException("The selected files are no longer available.");
            ct.ThrowIfCancellationRequested();
            var result=new NativeFileDropLease(sources,allowed,lease,held);
            held=null;lease=null!;
            return result;
        }
        finally{held?.Dispose();lease?.Dispose();}
    }

    // Synchronous shell callback: no delayed encode, no move/link effect.
    // The fake callback used in qualification reads the same WPF data object.
    internal DragDropEffects Offer(Func<IDataObject,DragDropEffects,DragDropEffects> handoff,CancellationToken ct)
    {
        if(reads==null)throw new ObjectDisposedException(nameof(NativeFileDropLease));
        ct.ThrowIfCancellationRequested();
        if(!allowed())throw new ExportException("The selected files are no longer available.");
        foreach(var source in sources)
        {
            SharedReplaySourceProtection.RequireStableDestructivePath(source.Path);
            source.Verify();
        }
        var data=new DataObject();
        data.SetData(DataFormats.FileDrop,sources.Select(s=>s.Path).ToArray(),false);
        data.SetData("Preferred DropEffect",new MemoryStream(BitConverter.GetBytes((int)DragDropEffects.Copy)));
        ct.ThrowIfCancellationRequested();
        var result=handoff(data,DragDropEffects.Copy);
        return result==DragDropEffects.Copy?DragDropEffects.Copy:DragDropEffects.None;
    }

    public void Dispose()
    {
        try{Interlocked.Exchange(ref reads,null)?.Dispose();}
        finally{Interlocked.Exchange(ref ownership,null)?.Dispose();}
    }
}
