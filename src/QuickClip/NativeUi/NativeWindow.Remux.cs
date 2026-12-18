using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using QuickClip.Library;

namespace QuickClip.NativeUi;

public partial class NativeWindow
{
    private Button? galleryRemux;
    private CancellationTokenSource? remuxCountWork;
    private string? remuxCountKey;
    private int? remuxCandidateCount;
    private string RemuxActionLabel => remuxCandidateCount is int count ? $"Remux to MP4 ({count:N0})" : "Remux to MP4";

    private bool SelectedMkv(QuickClip.Web.ClipDto clip) =>
        clip.IsMatroska && clip.IndexId.HasValue && selection.Contains(clip.Id);

    private void UpdateRemuxCount()
    {
        if (closed || !IsGallery || loading || !libraryReady || !PersonalLibrary.Enabled) return;
        if (libraryMutation || session.MutationActive) return;
        Guid[]? ids = selectMode ? clips.Where(SelectedMkv)
            .Select(c=>c.IndexId!.Value).Distinct().Order().ToArray() : null;
        string key = $"{session.Library.StorageEpoch}:{PersonalLibrary.Current.OrganizationRevision}:" +
            (ids == null ? "all" : string.Join(",",ids));
        if (key == remuxCountKey) return;
        remuxCountKey=key;
        remuxCandidateCount=null;
        remuxCountWork?.Cancel();
        var work=CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
        remuxCountWork=work;
        _=ReadRemuxCountAsync(ids,key,work);
    }

    private async Task ReadRemuxCountAsync(Guid[]? ids,string key,CancellationTokenSource work)
    {
        try
        {
            await Task.Delay(350,work.Token);
            var count=await session.CountRemuxCandidatesAsync(ids,work.Token);
            if (!closed && !work.IsCancellationRequested && key == remuxCountKey)
            {
                remuxCandidateCount=count;
                UpdateRemuxAction();
            }
        }
        catch (OperationCanceledException) when (work.IsCancellationRequested) { }
        catch (Exception)
        {
            Log.Event(DiagnosticCategory.Library,"Remux candidate count unavailable",DiagnosticSeverity.Warning);
            if(key==remuxCountKey)remuxCountKey=null;
        }
        finally
        {
            if (ReferenceEquals(remuxCountWork,work)) remuxCountWork=null;
            work.Dispose();
        }
    }

    private void UpdateRemuxAction()
    {
        if (galleryRemux == null) return;
        UpdateRemuxCount();
        int? count=!loading&&libraryReady&&!libraryMutation&&!session.MutationActive?remuxCandidateCount:null;
        SetGalleryCountBadge(galleryRemux,count,"RemuxEligibleBadge");
        AutomationProperties.SetName(galleryRemux,count is int n?$"Remux to MP4 ({n:N0})":"Remux to MP4");
        AutomationProperties.SetItemStatus(galleryRemux,count is int eligible?$"{eligible:N0} indexed MKV candidates":"Candidates not yet counted");
        galleryRemux.IsEnabled = RecoveryAvailable && !loading && PersonalLibrary.Enabled &&
            (selectMode ? clips.Any(SelectedMkv) : count != 0);
        string scope = selectMode ? "selected indexed MKV clips" : "all available indexed clips in configured library folders";
        galleryRemux.ToolTip = "Check " + scope + " for lossless MP4 conversion. Count shows indexed MKV candidates. Conversion eligibility is verified before confirmation. Originals are retained internally.";
        ToolTipService.SetShowOnDisabled(galleryRemux, true);
        AutomationProperties.SetHelpText(galleryRemux, galleryRemux.ToolTip.ToString()!);
    }

    private async Task<bool> ConfirmRemuxPlanAsync(LibraryIndex.RemuxPlan plan, string scope)
    {
        return await ShowInWindowOverlayAsync("Remux to MP4",720,overlay=>{
            var heading=new StackPanel();
            heading.Children.Add(T("Remux MKV clips to MP4",18,"Fg1",true));
            var intro=T("Lossless: video and audio streams are copied, not re-encoded. Each clip is replaced only after its MP4 is validated.",13,"Fg2");
            intro.TextWrapping=TextWrapping.Wrap;intro.Margin=new Thickness(0,6,0,12);heading.Children.Add(intro);
            overlay.FixedHeader=heading;
            var body=new StackPanel();
            body.Children.Add(T($"{plan.Eligible.Length:N0} eligible \u00b7 {plan.Rejected.Length:N0} skipped \u00b7 {scope}",12,"Fg2",true));
            var list=new ListBox{MaxHeight=360,Margin=new Thickness(0,8,0,8),IsTabStop=false};
            Auto(list,"RemuxEligibility","Verified remux eligibility");
            foreach(var candidate in plan.Eligible)
                list.Items.Add(Row(System.IO.Path.GetFileName(candidate.Media.Source.Path),
                    candidate.Media.Source.Path+"\nDestination: "+candidate.Media.Destination+"\nStream copy · validated before replacement","→ MP4","Ok"));
            foreach(var rejected in plan.Rejected)
                list.Items.Add(Row(System.IO.Path.GetFileName(rejected.Path),rejected.Path+"\n"+rejected.Reason,"Skipped","Fg3"));
            body.Children.Add(list);
            var detail=T("Copy streams \u2192 validate duration, streams and packet counts \u2192 replace in place \u2192 retain the MKV for recovery. Titles, tags and bookmarks stay attached. No duplicate public files. Cancelling preserves completed changes.",12,"Fg2");
            detail.TextWrapping=TextWrapping.Wrap;detail.Margin=new Thickness(0,4,0,12);body.Children.Add(detail);
            var footer=new StackPanel();
            var note=T("New saves prefer MP4 when verified conversion is possible; otherwise the MKV is kept.",12,"Fg3");
            note.TextWrapping=TextWrapping.Wrap;footer.Children.Add(note);
            var actions=new WrapPanel{HorizontalAlignment=HorizontalAlignment.Right,Margin=new Thickness(0,8,0,0)};
            var cancel=Btn("Cancel",()=>overlay.RequestDismiss(false),null,"StandardButton",32,"CancelOperation");
            actions.Children.Add(cancel);
            var confirm=Btn($"Remux {plan.Eligible.Length:N0} {(plan.Eligible.Length==1?"clip":"clips")}",overlay.Complete,null,"PrimaryButton",32,"ConfirmRemux");
            confirm.Margin=new Thickness(8,0,0,0);confirm.IsEnabled=plan.Eligible.Length>0;actions.Children.Add(confirm);
            footer.Children.Add(actions);overlay.FixedActions=footer;overlay.InitialFocus=cancel;overlay.AllowOutsideDismiss=()=>true;
            return body;
            FrameworkElement Row(string name,string reason,string status,string color)
            {
                var row=new DockPanel{Margin=new Thickness(4,6,4,6)};
                var badge=T(status,12,color,true);badge.Margin=new Thickness(12,0,0,0);DockPanel.SetDock(badge,Dock.Right);row.Children.Add(badge);
                var text=new StackPanel();var title=T(name,13,"Fg1",true);title.TextWrapping=TextWrapping.Wrap;text.Children.Add(title);
                var description=T(reason,12,"Fg3");description.TextWrapping=TextWrapping.Wrap;text.Children.Add(description);
                row.Children.Add(text);return row;
            }
        })==true;
    }

    private async Task RemuxClipsAsync(bool selectedOnly=false)
    {
        if (!RecoveryAvailable || loading || !PersonalLibrary.Enabled) return;
        Guid[]? ids = (selectedOnly || selectMode) ? clips.Where(SelectedMkv)
            .Select(c => c.IndexId!.Value).Distinct().ToArray() : null;
        if (ids is { Length: 0 }) { Notify("Select an indexed MKV clip to remux."); return; }
        string scope = ids == null ? "all available indexed clips" : "selected indexed MKV clips";
        await RunGalleryRecoveryAsync("Checking MP4 compatibility", async token =>
        {
            var plan = await session.PlanRemuxAsync(ids, token);
            token.ThrowIfCancellationRequested();
            if (plan.Eligible.Length == 0)
            {
                Notify($"No eligible MKV clips found. {plan.Rejected.Length:N0} rejected during preflight.");
                if (plan.Rejected.Length > 0 && !closed)
                    await ShowRemuxResultsAsync(NativeLibrarySession.RemuxOutcome.Create(plan, [], false,
                        PersonalLibrary.Current.RemuxRecoveryPending));
                return false;
            }
            if (!await ConfirmRemuxPlanAsync(plan, scope)) return false;
            token.ThrowIfCancellationRequested();
            SetRecoveryBusy(true);
            Notify("Remuxing and verifying clips...");
            var result = await session.RemuxAsync(plan, token);
            Notify(result.Summary);
            if (!closed) await ShowRemuxResultsAsync(result);
            return result.IndexChanged;
        });
        UpdateRemuxAction();
    }

    private Task<bool?> ShowRemuxResultsAsync(NativeLibrarySession.RemuxOutcome result) =>
        ShowInWindowOverlayAsync("Remux results",720,overlay=>{
            var layout=new LibraryDialogLayout("RemuxResults");
            layout.Header.Children.Add(T("Remux results",18,"Fg1",true));
            var overview=T(result.Summary,13,"Fg2");overview.TextWrapping=TextWrapping.Wrap;
            layout.Body.Children.Add(overview);
            var details=new TextBox{Text=result.Details,IsReadOnly=true,TextWrapping=TextWrapping.Wrap,
                MinHeight=140,MaxHeight=360,AcceptsReturn=true,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,
                Margin=new Thickness(0,10,0,0)};
            Auto(details,"RemuxFailureDetails","Recording conversion results, paths and reasons");
            layout.Body.Children.Add(details);
            var status=T("Select and copy these local details. They contain recording paths. Review storage recovery before retrying a conversion whose output is unavailable.",12,"Fg2");
            status.TextWrapping=TextWrapping.Wrap;layout.Finish(status);
            layout.Actions.Children.Add(Btn("Close",overlay.Complete,null,"PrimaryButton",32,"CloseRemuxResults"));
            overlay.AllowOutsideDismiss=()=>true;
            overlay.InitialFocus=details;
            return layout.Root;
        },contentOwnsScroll:true);
}
