using System.Windows;
using System.Windows.Controls;
using QuickClip.Library;
using QuickClip.Web;

namespace QuickClip.NativeUi;

public partial class NativeWindow
{
    private LibraryGameStatistics? gameStatistics;
    private LibrarySummaryDto? gameStatisticsSummary;
    private CancellationTokenSource? gameStatisticsCancellation;
    private (string Game,bool ById,bool LegacyOnly)? requestedStatisticsScope;
    private LibrarySummaryDto? requestedStatisticsSummary;
    private TextBlock? gameStatisticsText;
    private (string Game,bool ById,bool LegacyOnly)? StatisticsScope()
    {
        if(CurrentOrganizationGame() is {} game)
            return (game.GameId??game.Name,game.GameId!=null,game.GameId==null);
        return filter switch
        {
            "game-id" or "game-root" => (filterValue,true,false),
            "game-legacy" or "legacy-root" => (filterValue,false,true),
            "game" => (filterValue,false,false),
            _=>null
        };
    }
    private bool IsGameStatisticsFilter=>StatisticsScope()!=null;
    private static bool MatchesStatistics(LibraryGameStatistics? s,(string Game,bool ById,bool LegacyOnly) scope)=>
        s!=null&&s.Game==scope.Game&&s.ByGameId==scope.ById&&s.LegacyOnly==scope.LegacyOnly;
    private void QueueGameStatistics()
    {
        if(closed||!IsGallery||StatisticsScope() is not {} scope||!summary.Available)
        {
            gameStatisticsCancellation?.Cancel();requestedStatisticsScope=null;requestedStatisticsSummary=null;
            gameStatistics=null;gameStatisticsSummary=null;gameStatisticsText=null;return;
        }
        var snapshot=summary;
        if(MatchesStatistics(gameStatistics,scope)&&ReferenceEquals(gameStatisticsSummary,snapshot))return;
        if(requestedStatisticsScope==scope&&ReferenceEquals(requestedStatisticsSummary,snapshot)&&gameStatisticsCancellation is {IsCancellationRequested:false})return;
        gameStatisticsCancellation?.Cancel();
        requestedStatisticsScope=scope;requestedStatisticsSummary=snapshot;
        if(!MatchesStatistics(gameStatistics,scope)){gameStatistics=null;gameStatisticsSummary=null;}
        var cancel=CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
        gameStatisticsCancellation=cancel;
        _=ReadGameStatisticsAsync(scope,snapshot,cancel);
    }
    private async Task ReadGameStatisticsAsync((string Game,bool ById,bool LegacyOnly) scope,LibrarySummaryDto snapshot,CancellationTokenSource cancel)
    {
        try
        {
            var stats=await session.GameStatisticsAsync(scope.Game,scope.ById,cancel.Token,scope.LegacyOnly);
            if(!closed&&IsGallery&&StatisticsScope()==scope&&ReferenceEquals(summary,snapshot)&&!cancel.IsCancellationRequested)
            {gameStatistics=stats;gameStatisticsSummary=snapshot;}
        }
        catch(OperationCanceledException)when(cancel.IsCancellationRequested){}
        catch(Exception ex)
        {
            Log.Failure(DiagnosticCategory.Library,"Game statistics unavailable",ex);
            if(ReferenceEquals(gameStatisticsCancellation,cancel)){gameStatistics=null;gameStatisticsSummary=null;}
        }
        finally
        {
            if(ReferenceEquals(gameStatisticsCancellation,cancel))
            {
                gameStatisticsCancellation=null;
                if(!closed&&IsGallery&&StatisticsScope()==scope)
                {
                    if(gameStatisticsText!=null)
                    {
                        gameStatisticsText.Text=CompactGameStatisticsText()??"Game storage unavailable.";
                        gameStatisticsText.ToolTip=GameStatisticsText();
                    }
                    if(Heading.Children.OfType<TextBlock>().FirstOrDefault() is {} heading)
                        heading.ToolTip=GameStatisticsText()??filterLabel;
                }
            }
            cancel.Dispose();
        }
    }
    private string? GameStatisticsText()
    {
        if(StatisticsScope() is not {} scope||gameStatistics is not {} s||!MatchesStatistics(s,scope))return null;
        var prefix=(!ReferenceEquals(gameStatisticsSummary,summary)?"Last verified (updating):\n":"")+(s.Partial?"Verified subset: ":"");
        return $"{s.Count:N0} indexed clips\n{prefix}Logical: {Bytes(s.LogicalBytes)} referenced file lengths\nUnique: {Bytes(s.UniqueBytes)} backing bytes within this game\n"+
            $"This month: {s.ThisMonth:N0} / this year: {s.ThisYear:N0}\n"+
            (s.TopDay!=null?$"Top day: {s.TopDay} ({s.TopDayCount:N0})\nTop month: {s.TopMonth} ({s.TopMonthCount:N0})\n":"")+
            (s.Partial?$"{s.UnverifiedClips:N0} unavailable or changed; {(s.Truncated?"bounded scan incomplete":"partial measurement")}\n":"")+
            (s.ByGameId?"Counts cover this exact game identity, not the current page. ":s.LegacyOnly?"Counts cover unassociated recordings with this display name only. ":"Counts cover this game display name (may include multiple identities), not the current page. ")+
            "Full backing-file lengths; shared sources can appear in several games. Not reclaimable disk space.";
    }
    internal static string CompactGameStatistics(LibraryGameStatistics s,bool updating)
    {
        string state=s.Partial?" • partial":"";
        if(updating)state+=" • updating";
        return $"{s.Count:N0} indexed clips{state}\nLogical: {Bytes(s.LogicalBytes)}  •  Unique: {Bytes(s.UniqueBytes)}";
    }
    private string? CompactGameStatisticsText()
    {
        if(StatisticsScope() is not {} scope||gameStatistics is not {} s||!MatchesStatistics(s,scope))return null;
        return CompactGameStatistics(s,!ReferenceEquals(gameStatisticsSummary,summary));
    }
    private void PresentGameStatistics(StackPanel side)
    {
        if(!IsGameStatisticsFilter)return;
        var text=T(CompactGameStatisticsText()??(gameStatisticsCancellation!=null?"Measuring game storage...":"Game storage unavailable."),11,"Fg2");gameStatisticsText=text;
        text.ToolTip=GameStatisticsText();
        text.TextWrapping=TextWrapping.Wrap;text.TextTrimming=TextTrimming.None;
        text.Margin=new Thickness(0,4,0,8);Auto(text,"GameLibraryStatistics","Game library storage and activity");
        side.Children.Add(text);
    }
}
