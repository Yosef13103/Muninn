namespace QuickClip.NativeUi;

// The display label is presentation only; an invalid or stale nonempty identity
// must never silently turn into a display-name aggregate.
internal sealed record NativeGameClipRoute
{
    internal string Filter { get; }
    internal string Value { get; }
    internal string Label { get; }
    private NativeGameClipRoute(string filter,string value,string label)
    {
        Filter=filter;Value=value;Label=label;
    }
    internal static NativeGameClipRoute Create(string? gameId,string label)
    {
        bool legacy=string.IsNullOrEmpty(gameId);
        string filter=legacy?"game":"game-id",value=legacy?label:gameId!;
        NativeLibrarySession.CreatePageQuery(0,"",true,false,filter,value);
        return new(filter,value,label);
    }
}

public partial class NativeWindow
{
    // Additive overload: existing method-group construction selects this typed
    // route instead of the legacy string method, without a shell/UI rewrite.
    private async Task<bool> ShowGameClipsAsync(NativeGameClipRoute route)
    {
        if(closed||!await LeaveMediaAsync()||closed)return false;
        filter=route.Filter;filterValue=route.Value;filterLabel=route.Label;
        ResetGalleryTagFilters();favoritesOnly=false;offset=0;selection.Clear();Search.Text="";searchTimer.Stop();
        await ReturnToLibraryAsync();
        return !closed;
    }
}