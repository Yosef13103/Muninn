using System.Windows.Threading;
using QuickClip.Web;

namespace QuickClip.NativeUi;

public partial class NativeWindow
{
    private NativeGalleryWatcher? galleryWatcher;
    private readonly GalleryDiskChanges pendingDiskChanges=new();
    private readonly DispatcherTimer diskChangeTimer=new(){Interval=TimeSpan.FromMilliseconds(500)};
    private bool backgroundGalleryRefresh;
    private LibraryPageService.GalleryRetry? galleryRetry;
    private CancellationTokenSource? galleryDrain;
    private long galleryDue;
    private int watcherGeneration;
    private int repairRoot;
    private readonly DispatcherTimer galleryRepairTimer = new() { Interval = TimeSpan.FromMinutes(30) };

    private void RepairMissedChanges(object? sender, EventArgs args)
    {
        if (closed || !IsGallery || !IsVisible || GalleryChangesBusy || pendingDiskChanges.Pending ||
            Recording.Recorder.Instance.IsRunning || !AppSettings.Current.EnableLibraryIndex) return;
        var settings = AppSettings.Current;
        var roots = (settings.AdditionalClipSources ?? []).Prepend(settings.ClipsFolder).ToArray();
        repairRoot %= roots.Length;
        pendingDiskChanges.Add(roots[repairRoot++]);
        ScheduleGalleryChanges();
    }

    private void StartGalleryWatcher()
    {
        if(closed||galleryWatcher!=null)return;
        // Initial scans can need a retry even without filesystem notifications.
        diskChangeTimer.Tick-=DrainGalleryChanges;
        diskChangeTimer.Tick+=DrainGalleryChanges;
        if(!LiveRecorderAllowed&&!NativePreviewGate.Allowed())return;
        galleryRepairTimer.Tick -= RepairMissedChanges;
        galleryRepairTimer.Tick += RepairMissedChanges;
        galleryRepairTimer.Start();
        try
        {
            var settings=AppSettings.Current;
            QuickClip.Library.SavedRecordingFolders.EnsureDefaultDestination(settings); // a fresh profile's first save must be watched
            int generation=watcherGeneration;
            galleryWatcher=new NativeGalleryWatcher(settings.ClipsFolder,()=>settings.LibraryExclusions??[],scopes=>
                Dispatcher.BeginInvoke(DispatcherPriority.Background,new Action(()=>{
                    if(closed||generation!=watcherGeneration)return;
                    pendingDiskChanges.Merge(scopes);ScheduleGalleryChanges();
                })));
        }
        catch(Exception ex){Log.Failure(DiagnosticCategory.Library,"Native library watcher unavailable",ex);Notify("Automatic refresh unavailable. Use Refresh to retry.");}
    }
    private static long RetryDue((int Failures,long At) failure) =>
        failure.At+Math.Min(60_000,1000 << Math.Min(6,failure.Failures-1));

    private bool GalleryChangesBusy => !libraryReady||loading||backgroundGalleryRefresh||galleryAppending||
        libraryMutation||session.MutationActive||transition||modalDepth>0||sourceReconcileRunning||
        sourceReconcilePending||diskRefresh is {IsCompleted:false};

    private void ScheduleGalleryChanges()
    {
        if(closed||!IsGallery||galleryDrain!=null)return;
        if(!ReferenceEquals(galleryRetry,session.Library.PendingGalleryRetry))galleryRetry=null;
        long now=Environment.TickCount64;
        long due=pendingDiskChanges.Pending?now+500:long.MaxValue;
        if(galleryRetry!=null)due=Math.Min(due,galleryRetry.Scopes.Values.Min(RetryDue));
        if(due==long.MaxValue){diskChangeTimer.Stop();return;}
        if(GalleryChangesBusy)due=Math.Max(due,now+500);
        if(diskChangeTimer.IsEnabled&&(galleryDue==due||pendingDiskChanges.Pending&&galleryDue<due))return;
        diskChangeTimer.Stop();
        galleryDue=due;
        diskChangeTimer.Interval=TimeSpan.FromMilliseconds(Math.Max(1,due-now));
        diskChangeTimer.Start();
    }
    private async void DrainGalleryChanges(object? sender,EventArgs e)
    {
        diskChangeTimer.Stop();
        if(closed||!IsGallery||galleryDrain!=null)return;
        if(GalleryChangesBusy){ScheduleGalleryChanges();return;}
        if(!ReferenceEquals(galleryRetry,session.Library.PendingGalleryRetry))galleryRetry=null;
        int generation=watcherGeneration;
        var receipts=pendingDiskChanges.Drain();
        var batch=new GalleryDiskChanges();
        batch.Merge(receipts);
        long now=Environment.TickCount64;
        LibraryPageService.GalleryRetry? retry=null;
        if(galleryRetry!=null)
            foreach(var entry in galleryRetry.Scopes.OrderBy(entry=>RetryDue(entry.Value)))
            {
                if(RetryDue(entry.Value)>now||!batch.TryAddRetry(entry.Key))break;
                retry=galleryRetry;
            }
        if(!batch.Pending){ScheduleGalleryChanges();return;}
        using var drain=CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
        galleryDrain=drain;
        try{await ReloadLibraryAsync(batch.Drain(),background:true,retry:retry);}
        finally
        {
            galleryDrain=null;
            // Navigation can interrupt indexing. Preserve actual receipts, never
            // turn failed scopes into new live events or revive a retired watcher.
            if(drain.IsCancellationRequested&&!closed&&generation==watcherGeneration)
                pendingDiskChanges.Merge(receipts);
            ScheduleGalleryChanges();
        }
    }
    private void PauseGalleryChanges()
    {
        diskChangeTimer.Stop();
        galleryDrain?.Cancel();
        galleryRetry=null;
    }
    private void StopGalleryWatcher()
    {
        watcherGeneration++;
        galleryRepairTimer.Stop();
        galleryRepairTimer.Tick -= RepairMissedChanges;
        PauseGalleryChanges();galleryWatcher?.Dispose();galleryWatcher=null;pendingDiskChanges.Drain();
    }
}
