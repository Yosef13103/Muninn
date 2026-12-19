using Muninn.Library;

namespace Muninn.Tests;

/// <summary>Capacity snapshots are coherent for one volume through a refresh, and say when they are not.</summary>
public sealed class CapacitySnapshotTests
{
    private static ShellVolumeCapacity Volume(string id, long free) => new(@"E:\", id, 1_000_000_000_000, free, free);

    private static NativeStorageUsage Measure(string destination, Queue<ShellVolumeCapacity?> reads, DateTimeOffset now) =>
        NativeStorageAccounting.Measure([], [destination], () => 0, default, destination: destination,
            readVolume: _ => reads.Dequeue(), clock: () => now);

    [Fact]
    public void A_volume_swap_during_refresh_shows_no_capacity_from_either_volume()
    {
        string dest = Directory.CreateTempSubdirectory("muninn-capacity-").FullName;
        var now = DateTimeOffset.UtcNow;
        var first = Measure(dest, new([Volume("AAAA", 500_000_000_000), Volume("AAAA", 500_000_000_000)]), now);
        Assert.Equal(DiskValidity.Measured, first.DiskValidity);
        Assert.True(first.Disk!.Attributed);
        var swapped = Measure(dest, new([Volume("AAAA", 500_000_000_000), Volume("BBBB", 10)]), now.AddSeconds(5));
        Assert.Equal(DiskValidity.VolumeChanged, swapped.DiskValidity);
        Assert.Null(swapped.Disk);
        // The old volume's snapshot is not resurrected for the new one.
        var drift = Measure(dest, new([Volume("BBBB", 10), Volume("BBBB", 900_000_000_000)]), now.AddSeconds(10));
        Assert.Equal(DiskValidity.Changing, drift.DiskValidity);
        Assert.False(drift.Disk!.Attributed);
        Directory.Delete(dest);
    }

    [Fact]
    public void Free_space_moving_during_refresh_keeps_the_last_coherent_same_volume_snapshot()
    {
        string dest = Directory.CreateTempSubdirectory("muninn-capacity-").FullName;
        var now = DateTimeOffset.UtcNow;
        var stable = Measure(dest, new([Volume("AAAA", 400_000_000_000), Volume("AAAA", 400_000_010_000)]), now);
        Assert.Equal(DiskValidity.Measured, stable.DiskValidity);
        var recording = Measure(dest, new([Volume("AAAA", 400_000_000_000), Volume("AAAA", 398_000_000_000)]), now.AddSeconds(30));
        Assert.Equal(DiskValidity.Retained, recording.DiskValidity);
        Assert.Same(stable.Disk, recording.Disk);
        Assert.Equal(now, recording.DiskMeasuredAt);
        // Too old to stand in for the current state: report the incoherent refresh as such.
        var later = Measure(dest, new([Volume("AAAA", 400_000_000_000), Volume("AAAA", 390_000_000_000)]), now + CapacitySnapshots.MaxAge + TimeSpan.FromSeconds(1));
        Assert.Equal(DiskValidity.Changing, later.DiskValidity);
        Assert.False(later.Disk!.Attributed);
        Directory.Delete(dest);
    }

    [Fact]
    public void An_unreadable_volume_is_unavailable_not_zero()
    {
        string dest = Directory.CreateTempSubdirectory("muninn-capacity-").FullName;
        var usage = Measure(dest, new([null, Volume("AAAA", 1)]), DateTimeOffset.UtcNow);
        Assert.Equal(DiskValidity.Unavailable, usage.DiskValidity);
        Assert.Null(usage.Disk);
        Directory.Delete(dest);
    }
}
