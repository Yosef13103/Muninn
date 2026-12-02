using System.Windows;
using System.Windows.Controls;
using QuickClip.Library;
using QuickClip.Media;
using QuickClip.Recording;
using QuickClip.Web;

namespace QuickClip.NativeUi;

public partial class NativeWindow
{
    private bool RecoveryAvailable=>IsGallery&&libraryReady&&!libraryMutation&&!session.MutationActive&&!transition&&!closed&&activeClip==null&&modalDepth==0;
    private CancellationTokenSource? recoveryCancellation;
    private bool RecoveryAllowsJobs => recoveryCancellation != null && session.ObservableGalleryJob;
    private Button? recoveryCancelButton;
    private bool recoveryBusyVisible,recoveryPublicationPending;
    private void AddRecoveryCancelAction()
    {
        // This existing hook runs before the persistent GalleryActions snapshot.
        recoveryCancelButton=Btn("Cancel",()=>recoveryCancellation?.Cancel(),null,"GhostButton",28,"CancelLibraryRecovery");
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
        if(!RecoveryAvailable)return;
        libraryMutation=true;CancelOverlapContext();UpdateMarkAllSeenAction();UpdateRemuxAction();
        using var cancel=CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
        recoveryCancellation=cancel;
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
            feedback.Cancel();await busy;
            recoveryCancellation=null;libraryMutation=false;SetRecoveryBusy(false);
            changed|=recoveryPublicationPending;recoveryPublicationPending=false;
            if(changed&&!closed&&IsGallery)await RefreshAsync(true,preserveScroll:true,background:true);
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
        if(AppSettings.Current.TrashRetentionDays==0){Notify("Recently Deleted is disabled. Enable retention in Settings.");return;}
        if(!await ConfirmLibraryOverlayAsync("Move to deleted",$"Move {ids.Length} selected clip(s) to Deleted? Original files remain retained and can be restored. This does not free disk space.","Move to deleted"))return;
        await RunGalleryRecoveryAsync("Moving clips",async ct=>{
            var result=await session.MoveToTrashAsync(ids,ct);if(result.Completed>0)selection.ExceptWith(ids);Notify(TrashResult(result,"moved to Recently deleted"));return result.Completed>0;
        });
    }
    private async Task UndoTrashAsync()=>await RunGalleryRecoveryAsync("Restoring last batch",async ct=>{var result=await session.UndoLastTrashAsync(ct);Notify(TrashResult(result,"restored"));return result.Completed>0;});

    private async Task ShowTrashAsync()
    {
        if(!RecoveryAvailable)return;
        if(AppSettings.Current.TrashRetentionDays==0){Notify("Recently Deleted is disabled. Enable retention in Settings.");return;}
        await ShowNativeWorkspaceAsync("Recently Deleted");
    }
    private NativeTrashWorkspace BuildTrashWorkspace()=>new(session.TrashInventoryAsync,session.RestoreTrashAsync,
        session.PurgeTrashAsync,RunTrashWorkspaceAsync,()=>Navigate("Clips"),()=>recoveryCancellation?.Cancel(),lifetime.Token,
        session.TrashThumbnailAsync,session.PlayTrashAsync);
    private async Task RunTrashWorkspaceAsync(Func<CancellationToken,Task> action)
    {
        if(closed||page!="Recently Deleted"||libraryMutation||session.MutationActive||transition||modalDepth>0)
            throw new ExportException("Another library operation is active. Try again.");
        libraryMutation=true;
        using var cancel=CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
        recoveryCancellation=cancel;
        try{await action(cancel.Token);}
        finally{recoveryCancellation=null;libraryMutation=false;}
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

    private async Task UndoCombinedAsync(ClipDto clip)
    {
        if(!RecoveryAvailable||!clip.Combined)return;
        if(!await ConfirmLibraryOverlayAsync("Undo combination","Restore the original clips in the library? The combined result remains retained for recovery.","Restore originals"))return;
        await RunGalleryRecoveryAsync("Restoring combined originals",async ct=>{bool changed=await session.UndoOverlapAsync(clip.Id,ct);Notify(changed?"Original clips restored.":"No active combination could be restored.");return changed;});
    }
}
