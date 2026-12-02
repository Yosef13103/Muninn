using QuickClip.Library;
using QuickClip.Media;

namespace QuickClip.NativeUi;

internal sealed partial class NativeLibrarySession
{
    internal Task<LibraryIndex.RemuxPlan> PlanRemuxAsync(Guid[]? ids, CancellationToken token) =>
        ReadAsync(() => Task.Run(() => PersonalLibrary.Current.PlanRemuxAsync(ids, token), token), token);

    internal Task<int> CountRemuxEligibleAsync(Guid[]? ids,CancellationToken token) =>
        ReadAsync(()=>Task.Run(()=>PersonalLibrary.Current.CountRemuxEligibleAsync(ids,token),token),token);

    internal Task<LibraryIndex.RemuxRetained[]> RemuxInventoryAsync(CancellationToken token) =>
        ReadAsync(()=>PersonalLibrary.Current.RemuxInventoryAsync(token),token);
    internal async Task<bool> RestoreRemuxAsync(Guid operation,CancellationToken token)
    {
        var done=await RunMutationAsync(()=>PersonalLibrary.Current.RestoreRemuxAsync(operation,token),token).ConfigureAwait(false);
        if(done){Library.Invalidate();Published?.Invoke();}
        return done;
    }

    internal sealed record RemuxOutcome(int Published, string[] Errors, bool Cancelled, bool RecoveryPending);

    internal async Task<RemuxOutcome> RemuxAsync(LibraryIndex.RemuxPlan plan, CancellationToken token)
    {
        int published = 0;
        bool recovery = false, cancelled = false;
        var errors = new List<string>();
        try
        {
            await RunObservableGalleryJobAsync(() => Task.Run(async () =>
            {
                try
                {
                    await foreach (var result in PersonalLibrary.Current.RemuxBatchAsync(plan, token).ConfigureAwait(false))
                    {
                        if (result.Output != null)
                        {
                            published++;
                            var source = plan.Eligible.Single(item => item.ClipId == result.ClipId).Media.Source;
                            registry.Retire(source);
                        }
                        if (result.Error != null) errors.Add(result.Error);
                        if (result.RecoveryPending)
                        {
                            recovery = true;
                            break;
                        }
                    }
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested) { cancelled = true; }
                finally
                {
                    recovery |= PersonalLibrary.Current.RemuxRecoveryPending;
                    if (published > 0 || recovery) Library.Invalidate();
                }
                return true;
            }), token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { cancelled = true; }
        finally
        {
            if (published > 0 || recovery) Published?.Invoke();
        }
        return new(published, errors.ToArray(), cancelled, recovery);
    }
}
