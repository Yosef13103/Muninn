using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using QuickClip.Library;
using QuickClip.Web;

namespace QuickClip.NativeUi;

public partial class NativeWindow
{
    private readonly NewBadgeCohorts badgeCohorts=new();
    private readonly HashSet<Guid> seenThisWindow=new();
    private readonly HashSet<Guid> pendingViewedBadges=new();
    private int badgeWrites;
    private long? badgeWriteFailedAt;
    private bool HasPendingBadgeWrites=>pendingViewedBadges.Count!=0||badgeCohorts.HasPending;
    private static readonly TimeSpan BadgeRetryDelay=TimeSpan.FromSeconds(15);
    private bool markAllPending,badgeTickRunning;
    private DispatcherTimer? badgeDeadlineTimer;
    private Button? markAllSeenButton;
    // Clips is a workspace, not a keyboard-focus owner. Menus, pickers and
    // temporary deactivation must not restart the visit. A minimized/hidden
    // window or an actual workspace departure ends it.
    private bool ViewingClips=>!closed&&IsGallery&&IsVisible&&WindowState!=WindowState.Minimized;
    private void ObserveNewBadges()
    {
        long now=Stopwatch.GetTimestamp();
        if(!ViewingClips)badgeCohorts.EndVisit(now);
        else
        {
            if(summary.Available&&error.Length==0)
                badgeCohorts.Observe(summary.NewBadgeIds.Where(id=>!seenThisWindow.Contains(id)),now);
            // A transient unavailable summary must not erase an earned dwell.
            badgeCohorts.EarnDue(now);
        }
        ScheduleBadgeDeadline();
    }
    private void ScheduleBadgeDeadline()
    {
        UpdateMarkAllSeenAction();
        badgeDeadlineTimer?.Stop();
        if(closed||badgeTickRunning||badgeWrites!=0||markAllPending||libraryMutation||session.MutationActive)return;
        long now=Stopwatch.GetTimestamp();
        TimeSpan? remaining=ViewingClips?badgeCohorts.UntilNextDue(now):null;
        if(HasPendingBadgeWrites)
        {
            var retry=badgeWriteFailedAt is long failed?BadgeRetryDelay-Stopwatch.GetElapsedTime(failed,now):TimeSpan.Zero;
            if(remaining==null||retry<remaining.Value)remaining=retry;
        }
        if(remaining==null)return;
        if(badgeDeadlineTimer==null)
        {
            badgeDeadlineTimer=new DispatcherTimer(DispatcherPriority.Background);
            badgeDeadlineTimer.Tick+=async(_,_)=>{badgeDeadlineTimer.Stop();await TickNewBadgesAsync();};
            Closed+=(_,_)=>badgeDeadlineTimer.Stop();
        }
        // Schedule the actual monotonic deadline; the existing 15s age timer
        // remains a low-cost retry path after a busy or temporarily failed write.
        badgeDeadlineTimer.Interval=remaining.Value<TimeSpan.FromMilliseconds(50)?TimeSpan.FromMilliseconds(50):remaining.Value;
        badgeDeadlineTimer.Start();
    }
    private void AddMarkAllSeenAction()
    {
        // Created once by the sidebar's existing library-action hook, but mounted
        // in the persistent Clips toolbar (including the collapsed-sidebar layout).
        markAllSeenButton??=Btn("Mark all as seen",async()=>await MarkAllSeenAsync(),"check","StandardButton",28,"MarkAllNewSeen");
        UpdateMarkAllSeenAction();
    }
    private string MarkAllSeenLabel=>summary.Available?$"Mark all as seen ({summary.NewBadgeIds.Where(id=>!seenThisWindow.Contains(id)).Distinct().Count():N0})":"Mark all as seen";
    private const string MarkAllSeenScope="Clear New from all currently indexed new clips, across all games and pages. Future arrivals stay New.";
    private void UpdateMarkAllSeenAction()
    {
        if(markAllSeenButton==null)return;
        var reason=!libraryReady||loading?"Library is not ready.":markAllPending||badgeWrites!=0||libraryMutation||session.MutationActive?"Library operation in progress.":closed||!IsGallery?"Open Clips to use this action.":null;
        markAllSeenButton.IsEnabled=reason==null;
        int? count=summary.Available&&libraryReady&&!loading?summary.NewBadgeIds.Where(id=>!seenThisWindow.Contains(id)).Distinct().Count():null;
        SetGalleryCountBadge(markAllSeenButton,count,"MarkAllSeenBadge");
        System.Windows.Automation.AutomationProperties.SetName(markAllSeenButton,count is int n?$"Mark all as seen ({n:N0})":"Mark all as seen");
        System.Windows.Automation.AutomationProperties.SetItemStatus(markAllSeenButton,count is int remaining?$"{remaining:N0} unseen":"Unseen count unavailable");
        markAllSeenButton.ToolTip=reason==null?MarkAllSeenScope:reason+" "+MarkAllSeenScope;
        System.Windows.Controls.ToolTipService.SetShowOnDisabled(markAllSeenButton,true);
        System.Windows.Automation.AutomationProperties.SetHelpText(markAllSeenButton,markAllSeenButton.ToolTip.ToString()!);
    }
    private async Task MarkAllSeenAsync()
    {
        // An explicit command does not depend on the automatic visible-dwell
        // clock. Only the Clips workspace can invoke it; never acknowledge on navigation.
        if(closed||!IsGallery)return;
        if(!libraryReady||loading||markAllPending||badgeWrites!=0||libraryMutation||session.MutationActive)
        {
            if(!markAllPending)Notify("Library is busy or unavailable. Try again when it is ready.");
            UpdateMarkAllSeenAction();return;
        }
        markAllPending=true;UpdateMarkAllSeenAction();
        try
        {
            // Fresh authoritative summary, not the filtered/paginated card list.
            // Freeze the IDs before awaiting the write. No wildcard update.
            var snapshot=await session.SummaryAsync(lifetime.Token);
            if(!snapshot.Available){Notify("Library unavailable; no New badges changed.");return;}
            var ids=snapshot.NewBadgeIds.Where(id=>!seenThisWindow.Contains(id)).Distinct().ToArray();
            if(ids.Length==0){Notify("No new indexed clips to mark as seen.");return;}
            var count=await AcknowledgeNewAsync(ids);
            if(count is int n&&!closed)Notify($"{n:N0} indexed clips marked as seen.");
            else if(!closed)Notify("Could not save New acknowledgements. Try again.");
        }
        catch(OperationCanceledException)when(lifetime.IsCancellationRequested){}
        catch(Exception ex){Log.Failure(DiagnosticCategory.Library,"Mark all as seen failed",ex);if(!closed)Notify("Could not read indexed New clips.");}
        finally{markAllPending=false;ScheduleBadgeDeadline();}
    }
    private async Task TickNewBadgesAsync()
    {
        if(closed||badgeTickRunning)return;
        badgeTickRunning=true;
        try
        {
            ObserveNewBadges();
            // A real ready decoder is a second path to acknowledge an already
            // loaded Watch/Editor clip. Never use hover or navigation requests.
            if(activeClip is {} clip&&Ready)await MarkViewedClipAsync(clip);
            await FlushPendingBadgesAsync();
        }
        finally
        {
            badgeTickRunning=false;
            ScheduleBadgeDeadline();
        }
    }
    private async Task MarkViewedClipAsync(ClipDto clip)
    {
        // NativeReady is raised only for a verified decoder. The ready-state
        // fallback above also covers an already loaded player/editor.
        if(closed||activeClip?.Id!=clip.Id||clip.IndexId is not {} id||clip.NewSeen||seenThisWindow.Contains(id))return;
        pendingViewedBadges.Add(id);
        await FlushPendingBadgesAsync();
    }
    private async Task FlushPendingBadgesAsync()
    {
        if(closed||badgeWrites!=0||markAllPending||libraryMutation||session.MutationActive)return;
        if(badgeWriteFailedAt is long failed&&Stopwatch.GetElapsedTime(failed)<BadgeRetryDelay)return;
        var ids=pendingViewedBadges.Concat(badgeCohorts.Pending()).Where(id=>!seenThisWindow.Contains(id)).Distinct().ToArray();
        if(ids.Length!=0)await AcknowledgeNewAsync(ids);
    }
    private async Task<int?> AcknowledgeNewAsync(Guid[] ids)
    {
        badgeWrites++;UpdateMarkAllSeenAction();
        try
        {
            int count=await session.MarkNewSeenAsync(ids,lifetime.Token);
            badgeWriteFailedAt=null;
            if(!closed)ApplyCommittedBadgeAcknowledgement(ids);
            return count;
        }
        catch(OperationCanceledException)when(lifetime.IsCancellationRequested){return null;}
        catch(Exception ex){badgeWriteFailedAt=Stopwatch.GetTimestamp();Log.Failure(DiagnosticCategory.Library,"Could not persist viewed clip acknowledgement",ex);return null;}
        finally{badgeWrites--;if(!badgeTickRunning)ScheduleBadgeDeadline();}
    }
    private void ApplyCommittedBadgeAcknowledgement(Guid[] ids)
    {
        seenThisWindow.UnionWith(ids);pendingViewedBadges.ExceptWith(ids);badgeCohorts.Acknowledge(ids);
        // A stale in-flight projection or recycled card must not resurrect a committed badge.
        clips=clips.Select(c=>c.IndexId is {} id&&seenThisWindow.Contains(id)?c with{NewSeen=true}:c).ToArray();
        if(activeClip is {} active&&active.IndexId is {} opened&&seenThisWindow.Contains(opened))activeClip=active with{NewSeen=true};
        // The Watch queue is reused only while its records equal the current clips.
        // Keep them in step so an acknowledgement cannot rebuild an unchanged queue.
        if(watch is {} view)
            foreach(var item in view.Queue.Items.OfType<ListBoxItem>())
                if(item.Tag is ClipDto {NewSeen:false,IndexId:{} queued} queuedClip&&seenThisWindow.Contains(queued))
                    item.Tag=queuedClip with{NewSeen=true};
        RefreshVisibleGalleryAges();
        if(IsGallery)BuildSidebar();
    }
}
