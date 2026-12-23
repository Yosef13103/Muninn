using System.Windows;
using System.Windows.Controls;
using Muninn.Library;
using Muninn.Media;
using Muninn.Recording;
using Muninn.Web;

namespace Muninn.NativeUi;

public partial class NativeWindow
{
    private bool RecoveryAvailable=>IsGallery&&libraryReady&&!libraryMutation&&!session.MutationActive&&!transition&&!closed&&activeClip==null&&modalDepth==0;
    private CancellationTokenSource? recoveryCancellation;
    private TaskCompletionSource? recoveryIdle;
    private bool RecoveryAllowsJobs => recoveryCancellation != null && session.ObservableGalleryJob;
    private Button? recoveryCancelButton;
    private bool recoveryBusyVisible,recoveryPublicationPending;
    private void AddRecoveryCancelAction()
    {
        // This existing hook runs before the persistent GalleryActions snapshot.
        recoveryCancelButton=Btn("Cancel",()=>(recoveryCancellation??trashWorkspaceCancellation)?.Cancel(),null,"GhostButton",28,"CancelLibraryRecovery");
        recoveryCancelButton.Visibility=recoveryBusyVisible?Visibility.Visible:Visibility.Collapsed;
        Append(GalleryActions,recoveryCancelButton,4);
    }
    private void SetRecoveryBusy(bool visible)
    {
        recoveryBusyVisible=visible;UpdateMarkAllSeenAction();UpdateRemuxAction();
        if(recoveryCancelButton!=null)recoveryCancelButton.Visibility=visible?Visibility.Visible:Visibility.Collapsed;
    }
    // Keep the toolbar and its children mounted during read-only discovery.
    // The delayed status is a local, non-layout toast; the selected command
    // remains guarded by libraryMutation. Only verified mutations reload rows.
    private async Task RunGalleryRecoveryAsync(string label,Func<CancellationToken,Task<bool>> work)
    {
        if(!RecoveryAvailable||trashWorkspaceCancellation!=null)return;
        libraryMutation=true;CancelOverlapContext();UpdateMarkAllSeenAction();UpdateRemuxAction();
        using var cancel=CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
        recoveryCancellation=cancel;
        var idle=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        recoveryIdle=idle;
        using var feedback=CancellationTokenSource.CreateLinkedTokenSource(cancel.Token);
        bool changed=false;
        var busy=PublishDelayedRecoveryFeedbackAsync(Task.Delay(400,feedback.Token),feedback.Token,()=>{
            if(!closed&&IsGallery&&modalDepth==0&&!recoveryBusyVisible&&ReferenceEquals(recoveryCancellation,cancel))
                {SetRecoveryBusy(true);Notify(label+"…");}
        });
        try{await DrainGalleryHoverAsync();changed=await work(cancel.Token);}
        catch(OperationCanceledException){if(!closed)Notify("Operation cancelled. Completed changes are retained.");}
        catch(Exception ex){Log.Failure(DiagnosticCategory.Library,"Native recovery rejected",ex);if(!closed)Notify(ex is ExportException or LibraryConflictException?ex.Message:"Operation could not be completed safely.");}
        finally
        {
            try
            {
                feedback.Cancel();await busy;
                recoveryCancellation=null;libraryMutation=false;SetRecoveryBusy(false);
                changed|=recoveryPublicationPending;recoveryPublicationPending=false;
                // Do not let a delayed publication supersede the read this
                // command awaits. Coalesce changes during it into one more pass.
                for(int pass=0;pass<2&&changed&&!closed&&IsGallery;pass++)
                {
                    await RefreshAsync(true,preserveScroll:true,background:true);
                    changed=recoveryPublicationPending;
                    recoveryPublicationPending=false;
                }
                // A continuous stream of new clips must not block command completion.
                if(changed&&!closed&&IsGallery)OnPublished();
            }
            finally
            {
                if(ReferenceEquals(recoveryIdle,idle))recoveryIdle=null;
                idle.TrySetResult();
            }
        }
    }
    // The delay can finish while its dispatcher continuation is still queued.
    // Recheck cancellation at publication, not merely when awaiting the delay.
    internal static async Task PublishDelayedRecoveryFeedbackAsync(Task delay,CancellationToken token,Action publish)
    {
        try{await delay;}
        catch(OperationCanceledException)when(token.IsCancellationRequested){return;}
        if(!token.IsCancellationRequested)publish();
    }

    private static string TrashResult(NativeLibrarySession.TrashOperation result,string verb)=>
        $"{result.Completed} {verb}"+(result.Errors.Length>0?$"; {result.Errors.Length} blocked: {result.Errors[0]}":"")+(result.Cancelled?"; cancelled":"")+".";
    private async Task TrashClipsAsync(string[] ids)
    {
        if(!RecoveryAvailable||ids.Length==0)return;
        if(!NativeTrashSelection.CanConfirm(ids.Length)){Notify(NativeTrashSelection.LimitMessage);return;}
        if(AppSettings.Current.TrashRetentionDays==0){Notify("Recently Deleted is disabled. Enable retention in Settings.");return;}
        if(!await ConfirmLibraryOverlayAsync("Move to deleted",$"Move {ids.Length} selected clip(s) to Deleted? Original files remain retained and can be restored. This does not free disk space.","Move to deleted"))return;
        if (!RecoveryAvailable || trashWorkspaceCancellation != null) return;
        int generation=queryGeneration;
        try
        {
            await RunTrashOperationAsync(async ct =>
            {

                await DrainGalleryHoverAsync();
                var result=await session.MoveToTrashAsync(ids,ct);
                if(closed)return;
                // Navigation may already have established a new selection/view.
                if(result.Completed>0&&IsGallery&&generation==queryGeneration)
                {
                    SettleBulkSelection(ids,ids.Except(result.MovedIds).ToArray());
                    selection.ExceptWith(result.MovedIds);
                }
                Notify(TrashResult(result,"moved to Recently deleted"));
            });
        }
        catch(OperationCanceledException){if(!closed)Notify("Operation cancelled. Completed changes are retained.");}
        catch(Exception ex)
        {
            Log.Failure(DiagnosticCategory.Library,"Trash move rejected",ex);
            if(!closed)Notify(ex is ExportException or LibraryConflictException?ex.Message:"Clips could not be moved safely.");
        }

    }
    private async Task UndoTrashAsync()=>await RunGalleryRecoveryAsync("Restoring last batch",async ct=>{var result=await session.UndoLastTrashAsync(ct);Notify(TrashResult(result,"restored"));return result.Completed>0;});

    private async Task ShowTrashAsync()
    {
        if(!RecoveryAvailable)return;
        if(AppSettings.Current.TrashRetentionDays==0){Notify("Recently Deleted is disabled. Enable retention in Settings.");return;}
        await ShowNativeWorkspaceAsync("Recently Deleted");
    }
    private NativeTrashWorkspace BuildTrashWorkspace()=>new(session.TrashInventoryAsync,session.RestoreTrashAsync,
        session.PurgeTrashAsync,RunTrashWorkspaceAsync,()=>Navigate("Clips"),()=>trashWorkspaceCancellation?.Cancel(),lifetime.Token,
        session.TrashThumbnailAsync,(id,publish,ct,controls)=>session.PlayTrashAsync(id,publish,ct,controls),
        ()=>AppSettings.Current.TrashRetentionDays,days=>NativeSettingCommit.Change(
            ()=>AppSettings.Current.TrashRetentionDays,v=>AppSettings.Current.TrashRetentionDays=v,days),
        canForget:entry=>entry.CanForget,forget:session.ForgetTrashAsync);
    private CancellationTokenSource? trashWorkspaceCancellation;
    private TaskCompletionSource? trashWorkspaceIdle;
    private readonly List<Task> detachedTrashReaders = [];

    private void DetachTrashWorkspace()
    {
        detachedTrashReaders.RemoveAll(task => task.IsCompletedSuccessfully);
        if (OtherWorkspace.Content is not NativeTrashWorkspace trash) return;
        detachedTrashReaders.Add(trash.DrainAsync());
    }

    // Window shutdown must still release verified readers and wait for exact
    // journal settlement. Ordinary navigation only detaches the old view.
    private async Task DrainTrashWorkspaceAsync()
    {
        DetachTrashWorkspace();
        trashWorkspaceCancellation?.Cancel();
        if (trashWorkspaceIdle is { } pending) await pending.Task;
        await Task.WhenAll(detachedTrashReaders);
    }

    private Task RunTrashWorkspaceAsync(Func<CancellationToken,Task> action)
    {
        if(closed||page!="Recently Deleted"||libraryMutation||session.MutationActive||transition||modalDepth>0)
            throw new ExportException("Another library operation is active. Try again.");
        return RunTrashOperationAsync(action);
    }

    private async Task RunTrashOperationAsync(Func<CancellationToken,Task> action)
    {
        if (trashWorkspaceCancellation!=null)
            throw new ExportException("Another Trash operation is active. Try again.");
        using var cancel=CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
        var idle=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        trashWorkspaceCancellation=cancel;
        trashWorkspaceIdle=idle;
        try
        {
            SetRecoveryBusy(true);
            await action(cancel.Token);
        }
        finally
        {
            trashWorkspaceCancellation=null;
            trashWorkspaceIdle=null;
            idle.TrySetResult();
            if(!closed)SetRecoveryBusy(false);
        }
    }

    internal async Task<bool> ConfirmLibraryOverlayAsync(string title,string message,string accept)
    {
        return await ShowInWindowOverlayAsync(title,480,overlay=>{
            var body=new StackPanel();
            body.Children.Add(T(title,20,"Fg1",true));
            var text=T(message,13,"Fg2");text.TextWrapping=TextWrapping.Wrap;text.Margin=new Thickness(0,12,0,16);body.Children.Add(text);
            var actions=H();actions.HorizontalAlignment=HorizontalAlignment.Right;
            var cancel=Btn("Cancel",()=>overlay.RequestDismiss(false));Append(actions,cancel);
            Append(actions,Btn(accept,overlay.Complete,null,"PrimaryButton",32,"ConfirmLibraryOperation"),8);
            overlay.InitialFocus=cancel;overlay.AllowOutsideDismiss=()=>true;body.Children.Add(actions);
            return body;
        })==true;
    }

    private async Task DeleteCombinedOriginalsAsync(Guid id)
    {
        if(!RecoveryAvailable)return;
        if(!await ConfirmLibraryOverlayAsync("Delete retained originals permanently",
            "Keep the combined clip, but permanently remove its redundant retained originals and earlier combined versions. Undo combination will no longer be available. Referenced or locked files are protected.",
            "Delete originals permanently"))return;
        await RunGalleryRecoveryAsync("Deleting redundant originals",async ct=>{
            var result=await session.PurgeCombinedOriginalsAsync(id,ct);
            Notify($"{result.Deleted} files deleted; {result.FileBytes:N0} file bytes, {result.AllocatedBytes:N0} allocated bytes reclaimed."
                +(result.Complete?"":" Some originals could not be removed. Retry from Review.")
                +(result.AlreadyMissing>0?$" {result.AlreadyMissing} already missing; not credited.":""));
            return true;
        });
    }

    private async Task UndoCombinedAsync(ClipDto clip)
    {
        if(!RecoveryAvailable||!clip.Combined)return;
        if((await session.CombinedSummariesAsync(lifetime.Token)).FirstOrDefault(s=>s.ResultId==clip.IndexId)?.UndoAvailable!=true)
        {Notify("Undo combination is no longer available.");return;}
        if(!await ConfirmLibraryOverlayAsync("Undo combination","Restore the original clips in the library? The combined result remains retained for recovery.","Restore originals"))return;
        await RunGalleryRecoveryAsync("Restoring combined originals",async ct=>{bool changed=await session.UndoOverlapAsync(clip.Id,ct);Notify(changed?"Original clips restored.":"No active combination could be restored.");return changed;});
    }
}
