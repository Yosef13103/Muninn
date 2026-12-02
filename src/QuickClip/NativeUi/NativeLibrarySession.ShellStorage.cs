using QuickClip.Library;

namespace QuickClip.NativeUi;

internal sealed partial class NativeLibrarySession
{
    // The visual host owns/disposes this feed. Reuse existing mutation/read admission.
    internal NativeShellStorageFeed CreateShellStorageFeed()=>new(this,
        (request,token)=>ReadAsync(()=>Task.FromResult(NativeShellStorage.Measure(request,Library.CachedStoragePaths,token)),token));
}

internal sealed class NativeShellStorageFeed : IDisposable
{
    private readonly NativeLibrarySession session;
    private readonly ShellStorageCache cache;
    private ShellStorageKey? previous;
    internal NativeShellStorageFeed(NativeLibrarySession session,
        Func<ShellStorageRequest,CancellationToken,Task<ShellStorageValue>> measure)
    {
        this.session=session;cache=new(measure);session.Published+=Invalidate;
    }
    internal ShellStorageSnapshot Poll()
    {
        var settings=AppSettings.Current;
        var sources=settings.AdditionalClipSources??[];
        var exclusions=settings.LibraryExclusions??[];
        var key=new ShellStorageKey(settings.ClipsFolder,string.Join('\0',sources),string.Join('\0',exclusions),
            session.Library.StorageEpoch,PersonalLibrary.Current.OrganizationRevision,
            session.Library.HasCurrentStorageSnapshot,PersonalLibrary.Enabled,session.MutationActive);
        if(previous is {} old && old.LibraryEpoch==key.LibraryEpoch &&
            (old.Destination!=key.Destination||old.Sources!=key.Sources||old.Exclusions!=key.Exclusions))
        {
            session.Library.Invalidate();
            key=key with{LibraryEpoch=session.Library.StorageEpoch,SnapshotReady=false};
        }
        previous=key;
        return cache.Poll(new(key,sources,exclusions));
    }
    internal void Invalidate(){session.Library.Invalidate();cache.Invalidate();}
    public void Dispose(){session.Published-=Invalidate;cache.Dispose();}
}
