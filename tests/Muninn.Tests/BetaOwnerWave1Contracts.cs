using Muninn.Library;
using Muninn.Media;
using Muninn.NativeUi;
using Muninn.Recording;

namespace Muninn.Tests;

// Owner B29-30: mixed-source history filters are projections, not destructive
// actions. The native popup's focus/close behavior is a distinct UI contract.
public sealed class BetaOwnerWave1Contracts
{
    [Fact]
    public void Activity_filter_roundtrips_preserve_mixed_history_and_dismiss_only_matching_rows()
    {
        var history = new ShellActivityHistory(clock: () => DateTimeOffset.UnixEpoch);
        var completed = new MediaJobView(Guid.NewGuid(), "fixture", false,
            MediaJobState.Completed, 1, TimeSpan.Zero, null, null, null, false);
        var warning = new MediaJobView(Guid.NewGuid(), "fixture", false,
            MediaJobState.Completed, 1, TimeSpan.Zero, null, null, "fixture warning", false);
        history.ObserveJobs([completed, warning]);
        history.RecordSaveFailed(new("fixture recording failure", false));
        history.ObserveStorage(new("fixture", "fixture-volume", 1000, 30, 30));
        history.ObserveUpdate("99.0.0", null);
        history.RecordIndex(LibraryIndexOutcome.Completed); // routine passes are not recorded
        var original = history.Snapshot();
        Assert.Equal(5, original.Length);
        Assert.Equal(5, original.Select(e => e.Id).Distinct().Count());
        var filters = new (ShellEventFilter Filter, int Count)[]
        {
            (ShellEventFilter.All, 5), (ShellEventFilter.Recordings, 1),
            (ShellEventFilter.Jobs, 2), (ShellEventFilter.Failures, 2),
            (ShellEventFilter.Storage, 1), (ShellEventFilter.Updates, 1),
            (ShellEventFilter.Indexing, 0)
        };
        for (int pass = 0; pass < 8; pass++)
            foreach (var (filter, count) in filters.Reverse())
            {
                var shown = history.Snapshot(filter);
                Assert.Equal(count, shown.Length);
                Assert.Equal(original.Where(e => ShellActivityHistory.Matches(e, filter)), shown);
                Assert.Equal(original, history.Snapshot());
            }
        var matching = history.Snapshot(ShellEventFilter.Failures);
        Assert.Contains(matching, e => e.Source == ShellEventSource.Job && e.Outcome == ShellEventOutcome.Attention);
        Assert.Contains(matching, e => e.Source == ShellEventSource.Recording && e.Outcome == ShellEventOutcome.Failed);
        Assert.Equal(2, history.DismissAll(ShellEventFilter.Failures));
        history.ObserveJobs([completed, warning]); // same terminal observations must not resurrect
        Assert.Empty(history.Snapshot(ShellEventFilter.Failures));
        Assert.Equal(original.Where(e => !e.NeedsAttention), history.Snapshot());
        Assert.Equal(1, history.Snapshot(ShellEventFilter.Jobs).Length);
        Assert.Equal(1, history.Snapshot(ShellEventFilter.Storage).Length);
        Assert.Equal(1, history.Snapshot(ShellEventFilter.Updates).Length);
        Assert.Empty(history.Snapshot(ShellEventFilter.Indexing));
    }
}
