using Muninn.Library;
using Muninn.Media;

namespace Muninn.NativeUi;

internal sealed partial class NativeLibrarySession
{
    internal Task<LibraryIndex.RemuxPlan> PlanRemuxAsync(Guid[]? ids, CancellationToken token) =>
        ReadAsync(() => Task.Run(() => PersonalLibrary.Current.PlanRemuxAsync(ids, token), token), token);

    internal Task<int> CountRemuxCandidatesAsync(Guid[]? ids,CancellationToken token) =>
        ReadAsync(()=>Task.Run(()=>PersonalLibrary.Current.CountRemuxCandidatesAsync(ids,token),token),token);

    internal Task<LibraryIndex.RemuxRetained[]> RemuxInventoryAsync(CancellationToken token) =>
        ReadAsync(()=>PersonalLibrary.Current.RemuxInventoryAsync(token),token);
    internal async Task<bool> RestoreRemuxAsync(Guid operation,CancellationToken token)
    {
        var done=await RunMutationAsync(()=>PersonalLibrary.Current.RestoreRemuxAsync(operation,token),token).ConfigureAwait(false);
        if(done){Library.Invalidate();Published?.Invoke();}
        return done;
    }

    internal sealed record RemuxOutcome(LibraryIndex.RemuxResult[] Results, bool Cancelled, bool RecoveryPending)
    {
        internal int Published => Count(LibraryIndex.RemuxStatus.Completed);
        internal int Warnings => Results.Count(item => item.Warning != null);
        internal int Count(LibraryIndex.RemuxStatus status) => Results.Count(item => item.Status == status);
        internal bool IndexChanged => RecoveryPending || Results.Any(item => item.IndexChanged);
        internal string Summary => $"{Published:N0} completed · {Warnings:N0} with warnings · " +
            $"{Count(LibraryIndex.RemuxStatus.Failed):N0} failed · {Count(LibraryIndex.RemuxStatus.Blocked):N0} blocked · " +
            $"{Count(LibraryIndex.RemuxStatus.Rejected):N0} rejected · {Count(LibraryIndex.RemuxStatus.Cancelled):N0} cancelled · " +
            $"{Count(LibraryIndex.RemuxStatus.NotStarted):N0} not started · {Count(LibraryIndex.RemuxStatus.OutputUnavailable):N0} output unavailable." +
            (Cancelled ? " Batch cancelled; completed changes are retained." : "") +
            (RecoveryPending ? " Storage recovery is pending; review it before another conversion." : "");

        // Preserve exact source identity alongside the actual stage error.
        // Display locally; never send owner paths to external services.
        internal string Details => string.Join(Environment.NewLine + Environment.NewLine,
            Results.OrderBy(item => item.Status == LibraryIndex.RemuxStatus.Completed ? 1 : 0).Select(item =>
            $"{Label(item.Status)}{(item.RecoveryPending ? " · recovery pending" : "")}\nSource: {item.Source}\n" +
            (item.Output != null ? $"Output: {item.Output}" : $"Destination (not verified): {item.Destination}") +
            $"\nReason: {item.Error ?? "Verified MP4 published; original retained for recovery."}" +
            (item.Warning is { } warning ? $"\nWarning: {warning}" : "")));

        private static string Label(LibraryIndex.RemuxStatus status) => status switch
        {
            LibraryIndex.RemuxStatus.NotStarted => "Not started",
            LibraryIndex.RemuxStatus.Rejected => "Rejected during preflight",
            LibraryIndex.RemuxStatus.OutputUnavailable => "Committed output unavailable for verification",
            _ => status.ToString()
        };

        internal static RemuxOutcome Create(LibraryIndex.RemuxPlan plan, IReadOnlyCollection<LibraryIndex.RemuxResult> observed,
            bool cancelled, bool recovery)
        {
            cancelled |= observed.Any(item => item.Status == LibraryIndex.RemuxStatus.Cancelled);
            recovery |= observed.Any(item => item.RecoveryPending);
            var seen = observed.Select(item => item.ClipId).ToHashSet();
            string reason = recovery ? "Storage recovery is pending; this conversion was not started." :
                cancelled ? "Batch cancelled before this conversion started." : "The batch did not start this conversion.";
            var results = observed.Concat(plan.Eligible.Where(item => !seen.Contains(item.ClipId)).Select(item =>
                new LibraryIndex.RemuxResult(item.ClipId, item.Media.Source.Path, null, reason)
                { Destination = item.Media.Destination, Status = LibraryIndex.RemuxStatus.NotStarted }))
                .Concat(plan.Rejected.Select(item => new LibraryIndex.RemuxResult(Guid.Empty, item.Path, null, item.Reason)
                { Status = LibraryIndex.RemuxStatus.Rejected })).ToArray();
            return new(results, cancelled, recovery);
        }
    }

    internal async Task<RemuxOutcome> RemuxAsync(LibraryIndex.RemuxPlan plan, CancellationToken token)
    {
        bool changed = false, recovery = false, cancelled = false;
        var results = new List<LibraryIndex.RemuxResult>();
        try
        {
            // The media job and CommitRemuxAsync own exact source/destination reservations.
            // Do not drain unrelated native presentation reads for the batch lifetime.
            await Task.Run(async () =>
            {
                try
                {
                    await foreach (var result in PersonalLibrary.Current.RemuxBatchAsync(plan, token).ConfigureAwait(false))
                    {
                        results.Add(result);
                        if (result.IndexChanged)
                        {
                            changed = true;
                            var source = plan.Eligible.Single(item => item.ClipId == result.ClipId).Media.Source;
                            registry.Retire(source);
                        }
                        recovery |= result.RecoveryPending;
                        cancelled |= result.Status == LibraryIndex.RemuxStatus.Cancelled;
                    }
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested) { cancelled = true; }
                finally
                {
                    recovery |= PersonalLibrary.Current.RemuxRecoveryPending;
                    if (changed || recovery) Library.Invalidate();
                }
                return true;
            }, token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { cancelled = true; }
        finally
        {
            if (changed || recovery) Published?.Invoke();
        }
        return RemuxOutcome.Create(plan, results, cancelled || token.IsCancellationRequested, recovery);
    }
}
