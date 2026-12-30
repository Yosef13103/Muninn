using Muninn.Web;
using Muninn.Library;

namespace Muninn.NativeUi;

internal enum TrashOrder { Newest, Oldest, Largest, Expiring }

internal static class BetaLibraryPresentation
{
    internal static bool MontageAvailable=>false; // Standalone gallery montage is intentionally unreleased; Projects has its own entry point.
    internal static readonly string[] GameSortLabels=["A–Z","Z–A","Last clipped","Earliest clipped","Most clips","Fewest clips"];
    internal static NativeGameFacet[] SortGames(IEnumerable<NativeGameFacet> games,int sort)
    {
        var ordered=sort switch
        {
            1=>games.OrderByDescending(g=>g.Name,StringComparer.OrdinalIgnoreCase),
            2=>games.OrderByDescending(g=>g.LatestClip),
            3=>games.OrderBy(g=>g.EarliestClip),
            4=>games.OrderByDescending(g=>g.Count),
            5=>games.OrderBy(g=>g.Count),
            _=>games.OrderBy(g=>g.Name,StringComparer.OrdinalIgnoreCase)
        };
        return ordered.ThenBy(g=>g.Name,StringComparer.OrdinalIgnoreCase).ThenBy(g=>g.Name,StringComparer.Ordinal)
            .ThenBy(g=>g.GameId,StringComparer.Ordinal).ToArray();
    }

    internal static string DateGames(IEnumerable<ClipDto> clips)
    {
        var names=clips.Select(c=>c.Game).Where(n=>!string.IsNullOrWhiteSpace(n))
            .Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase).ToArray();
        if(names.Length==0)return "Unknown game";
        return string.Join(", ",names.Take(3))+(names.Length>3?$" +{names.Length-3}":"");
    }

    internal static NativeTrashJournal.Entry[] FilterTrash(IEnumerable<NativeTrashJournal.Entry> entries,
        string query,string? game,string date,TrashOrder sort,bool favorite,DateTime today)
    {
        query=query.Trim();
        var matches=entries.Where(e=>
            (string.IsNullOrEmpty(game)||string.Equals(e.Game,game,StringComparison.OrdinalIgnoreCase))&&
            (!favorite||e.Favorite)&&
            (query.Length==0||e.Title.Contains(query,StringComparison.OrdinalIgnoreCase)||
                (e.Game?.Contains(query,StringComparison.OrdinalIgnoreCase)??false)||
                e.Tags.Any(t=>t.Contains(query,StringComparison.OrdinalIgnoreCase)))&&
            (date switch
            {
                "Today"=>e.TrashedAt.LocalDateTime.Date==today.Date,
                "Yesterday"=>e.TrashedAt.LocalDateTime.Date==today.Date.AddDays(-1),
                "Last 7 days"=>e.TrashedAt.LocalDateTime.Date>=today.Date.AddDays(-6)&&e.TrashedAt.LocalDateTime.Date<=today.Date,
                "Last 30 days"=>e.TrashedAt.LocalDateTime.Date>=today.Date.AddDays(-29)&&e.TrashedAt.LocalDateTime.Date<=today.Date,
                _=>true
            }));
        var ordered=sort switch
        {
            TrashOrder.Largest=>matches.OrderByDescending(e=>e.RetainedBytes).ThenByDescending(e=>e.TrashedAt),
            TrashOrder.Expiring=>matches.OrderBy(e=>e.ExpiresAt??DateTimeOffset.MaxValue).ThenBy(e=>e.TrashedAt),
            TrashOrder.Oldest=>matches.OrderBy(e=>e.TrashedAt),
            _=>matches.OrderByDescending(e=>e.TrashedAt)
        };
        return ordered.ThenBy(e=>e.Id).ToArray();
    }
}

public partial class NativeWindow
{
    private int gameSidebarSort;
    private bool sourceReconcilePending,sourceReconcileRunning;
    private void RequestSourceReconciliation()
    {
        sourceReconcilePending=true;
        sourceReconcileTimer??=new System.Windows.Threading.DispatcherTimer{Interval=TimeSpan.FromMilliseconds(300)};
        sourceReconcileTimer.Tick-=SourceReconcileTick;
        sourceReconcileTimer.Tick+=SourceReconcileTick;
        sourceReconcileTimer.Start();
        _=ReconcileSourcesNowAsync();
    }
    private System.Windows.Threading.DispatcherTimer? sourceReconcileTimer;
    private async void SourceReconcileTick(object? sender,EventArgs e)=>await ReconcileSourcesNowAsync();
    private async Task ReconcileSourcesNowAsync()
    {
        if(closed){sourceReconcileTimer?.Stop();return;}
        if(sourceReconcileRunning||!sourceReconcilePending||libraryMutation||session.MutationActive||transition||modalDepth>0||diskRefresh is {IsCompleted:false})return;
        sourceReconcileRunning=true;sourceReconcilePending=false;
        try
        {
            StopGalleryWatcher();StartGalleryWatcher();
            await DrainGalleryHoverAsync();
            var task=session.RefreshFromDiskAsync(lifetime.Token);
            diskRefresh=task;
            try
            {
                await task;
                if(!closed&&IsGallery)await RefreshAsync(true,preserveScroll:true,background:true);
                else if(!closed)await session.SummaryAsync(lifetime.Token);
                if(!closed)Notify("Library sources reconciled.");
            }
            finally{if(ReferenceEquals(diskRefresh,task))diskRefresh=null;}
        }
        catch(OperationCanceledException){}
        catch(Exception ex){Log.Failure(DiagnosticCategory.Library,"Source reconciliation failed",ex);if(!closed)Notify("Library reconciliation failed. Refresh to retry.");}
        finally
        {
            sourceReconcileRunning=false;
            if(!sourceReconcilePending)sourceReconcileTimer?.Stop();
        }
    }
}
