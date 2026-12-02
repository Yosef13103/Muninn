using System.Windows.Threading;

namespace QuickClip.NativeUi;

public partial class NativeWindow
{
    private NativeGalleryWatcher? galleryWatcher;
    private readonly GalleryDiskChanges pendingDiskChanges=new();
    private readonly DispatcherTimer diskChangeTimer=new(){Interval=TimeSpan.FromMilliseconds(500)};
    private bool backgroundGalleryRefresh;
    private void StartGalleryWatcher()
    {
        if(closed||galleryWatcher!=null||(!LiveRecorderAllowed&&!NativePreviewGate.Allowed()))return;
        diskChangeTimer.Tick-=DrainGalleryChanges;
        diskChangeTimer.Tick+=DrainGalleryChanges;
        try
        {
            var settings=AppSettings.Current;
            galleryWatcher=new NativeGalleryWatcher(settings.ClipsFolder,()=>settings.LibraryExclusions??[],scopes=>
                Dispatcher.BeginInvoke(DispatcherPriority.Background,new Action(()=>{
                    if(closed)return;
                    pendingDiskChanges.Merge(scopes);ScheduleGalleryChanges();
                })));
        }
        catch(Exception ex){Log.Failure(DiagnosticCategory.Library,"Native library watcher unavailable",ex);Notify("Automatic refresh unavailable. Use Refresh to retry.");}
    }
    private void ScheduleGalleryChanges()
    {
        if(!closed&&IsGallery&&pendingDiskChanges.Pending&&!diskChangeTimer.IsEnabled)diskChangeTimer.Start();
    }
    private async void DrainGalleryChanges(object? sender,EventArgs e)
    {
        diskChangeTimer.Stop();
        if(closed||!IsGallery||!pendingDiskChanges.Pending)return;
        if(!libraryReady||loading||backgroundGalleryRefresh||libraryMutation||session.MutationActive||transition||modalDepth>0||diskRefresh is {IsCompleted:false})
        {ScheduleGalleryChanges();return;}
        var scopes=pendingDiskChanges.Drain();
        await ReloadLibraryAsync(scopes,background:true);
        ScheduleGalleryChanges();
    }
    private void StopGalleryWatcher()
    {
        diskChangeTimer.Stop();galleryWatcher?.Dispose();galleryWatcher=null;pendingDiskChanges.Drain();
    }
}
