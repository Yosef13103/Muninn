using QuickClip.Library;
using QuickClip.Media;
using QuickClip.Recording;
using QuickClip.Web;

namespace QuickClip.NativeUi;

internal sealed partial class NativeLibrarySession
{
    private int observableGalleryJob;
    internal bool ObservableGalleryJob => Volatile.Read(ref observableGalleryJob) != 0;

    // Called only after the Gallery confirmation has completed. Publish the
    // observation permission while holding exclusive session admission.
    private Task<T> RunObservableGalleryJobAsync<T>(Func<Task<T>> work, CancellationToken ct) =>
        RunMutationAsync(async () =>
        {
            Volatile.Write(ref observableGalleryJob, 1);
            try { return await work().ConfigureAwait(false); }
            finally { Volatile.Write(ref observableGalleryJob, 0); }
        }, ct);

    internal async Task<(MediaJobView Job, Guid? ResultId)> CombineOverlapAsync(
        ReplayOverlap.Group group, int limitSeconds, CancellationToken ct)
    {
        var result = await RunObservableGalleryJobAsync(
            () => OverlapWorkflow().CombineAsync(group, limitSeconds, MediaJobs.Current, ct), ct).ConfigureAwait(false);
        if (result.ResultId.HasValue) Published?.Invoke();
        else if (result.Job.State == MediaJobState.Failed && PersonalLibrary.Current.RemuxRecoveryPending)
        {
            Library.Invalidate();
            Published?.Invoke();
        }
        return result;
    }

    internal Task<NativeReplayOverlapWorkflow.Review> ReviewOverlapsAsync(string[]? ids,CancellationToken ct)=>
        ReadAsync(()=>OverlapWorkflow().ReviewAsync(ids,ct),ct);
    internal Task<LibraryIndex.OriginalCleanup> PurgeCombinedOriginalsAsync(Guid id,CancellationToken ct)=>
        RunMutationAsync(async ()=>{
            try{return await PersonalLibrary.Current.PurgeCombinedOriginalsAsync(id,ct).ConfigureAwait(false);}
            finally{Library.Invalidate();Published?.Invoke();}
        },ct);
    internal Task<LibraryIndex.CombinedSummary[]> CombinedSummariesAsync(CancellationToken ct)=>
        ReadAsync(()=>PersonalLibrary.Current.ReadCombinedSummariesAsync(ct),ct);
    /// <summary>The current opaque card of a combined result, or null once it is no longer visible.</summary>
    internal Task<ClipDto?> CombinedCardAsync(Guid resultId,CancellationToken ct)=>
        ReadAsync(async()=>{
            for(int offset=0;;offset+=LibraryPageQuery.MaxLimit)
            {
                var page=await Library.PageAsync(new(offset,LibraryPageQuery.MaxLimit,"",true,false,"combined"),0,ct).ConfigureAwait(false);
                if(page.Items.FirstOrDefault(c=>c.IndexId==resultId) is {} found)return found;
                if(offset+LibraryPageQuery.MaxLimit>=page.Total)return null;
            }
        },ct);
}
