using System.Diagnostics;
using QuickClip.Recording;

namespace QuickClip.Tests;

public sealed class ReplayPublicationTimingTests
{
    [Fact]
    public void Durable_rename_is_recorded_before_optional_proof_work()
    {
        long clock = 10 * Stopwatch.Frequency;
        var timing = new StandardReplayPublication.Timing(() => clock);
        Assert.Null(timing.DurableRenameAtTick);

        clock += Stopwatch.Frequency;
        timing.ProofValidated();
        clock += 2 * Stopwatch.Frequency;
        timing.Flushed();
        clock += Stopwatch.Frequency;
        timing.Renamed();
        long rename = clock;
        clock += 5 * Stopwatch.Frequency;
        timing.Finished();

        Assert.Equal(rename, timing.DurableRenameAtTick);
        Assert.Equal(1000d, timing.ProofValidationMs);
        Assert.Equal(2000d, timing.StagingFlushMs);
        Assert.Equal(1000d, timing.RenameMs);
        Assert.Equal(5000d, timing.ProofRegistrationMs);
    }

    [Fact]
    public void Refused_publication_does_not_invent_a_durable_rename()
    {
        long clock = Stopwatch.Frequency;
        var timing = new StandardReplayPublication.Timing(() => clock);
        clock += Stopwatch.Frequency;
        timing.ProofValidated();
        clock += Stopwatch.Frequency;
        timing.Finished();
        Assert.Null(timing.DurableRenameAtTick);
    }
}
