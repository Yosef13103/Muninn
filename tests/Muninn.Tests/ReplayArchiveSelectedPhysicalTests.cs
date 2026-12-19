using System.Diagnostics;
using System.Text.Json;
using Muninn.Gallery;
using Muninn.Library;
using Muninn.Media;
using Muninn.Recording;

namespace Muninn.Tests;

// Opt-in (MUNINN_TEST_PHYSICAL_SELECTED=1): a selected SSD staging folder in front of an HDD library, on two real volumes.
// MUNINN_PHYSICAL_ARCHIVE_ROOT names a new muninn-scratch-* folder at an HDD volume root (destination);
// MUNINN_TEST_PHYSICAL_SELECTED_SSD names a muninn-scratch-* folder at an SSD volume root (selection).
// MUNINN_TEST_PHYSICAL_EVIDENCE names a folder for timings and the per-second disk counters.
public sealed partial class ReplayOverlapMediaTests
{
    [OptInFact("MUNINN_TEST_PHYSICAL_SELECTED")]
    public async Task Physical_selected_ssd_is_durable_first_and_moves_to_the_hdd_after_verification()
    {
        string root = PhysicalRoot("selected");
        string ssd = Path.GetFullPath(Environment.GetEnvironmentVariable("MUNINN_TEST_PHYSICAL_SELECTED_SSD")!);
        Assert.Equal(Path.GetPathRoot(ssd), Path.GetDirectoryName(ssd));
        Assert.StartsWith("muninn-scratch-", Path.GetFileName(ssd));
        string selected = Path.Combine(ssd, "selected");
        Assert.False(Directory.Exists(selected));
        Directory.CreateDirectory(selected);
        string evidence = Directory.CreateDirectory(Environment.GetEnvironmentVariable("MUNINN_TEST_PHYSICAL_EVIDENCE")!).FullName;
        int[] probes = [await ProbeMediaAsync(selected, RecordingDestinationMedia.BackingMedia.Ssd),
            await ProbeMediaAsync(root, RecordingDestinationMedia.BackingMedia.Hdd)];
        string master = await PhysicalMasterAsync(media.Out("physical-master.mp4"));
        var fixture = new PhysicalStore(media.Out("physical-selected-state"), root);

        Dictionary<Guid, (ReplaySaveReceipt Saved, DateTimeOffset At)> archived = [];
        List<string> warnings = [];
        var worker = new ReplayStagingRuntime(fixture.Store, saved =>
        {
            lock (archived) archived.Add(saved.SessionId, (saved, DateTimeOffset.Now));
        }, warnings.Add)
        {
            OptedIn = () => false,
            SelectedFolder = () => selected,
            LibraryRoots = () => [root],
            BufferBytes = () => 1L << 30,
        };
        Assert.True(await worker.WarmUpAsync(root));
        var bound = worker.Plan(new(Guid.NewGuid(), 1, ReplayOverlapMode.Separate, 2, root, 1, true), out string? physical);
        Assert.NotNull(bound);
        Assert.Equal(ReplayArchiveStore.Physical(root), physical);
        Assert.Equal(LibraryFiles.RootVolume(selected), LibraryFiles.RootVolume(bound.MediaDirectory));
        Assert.True(LibraryFiles.Within(bound.MediaDirectory, selected));
        fixture.Store = bound;

        string counters = Path.Combine(evidence, "disk-counters.csv");
        using var sampler = StartCounters(counters, Path.GetPathRoot(selected)!, Path.GetPathRoot(root)!);
        List<object> rows = [];
        List<(string Path, long Start)> decoded = [];
        try
        {
            const int count = 3;
            for (int i = 0; i < count; i++)
            {
                string stem = $"selected-{i}";
                var requested = DateTimeOffset.Now;
                var clock = Stopwatch.StartNew();
                var clip = fixture.Snapshot(master, i * 2_000_000L, i * 2_000_000L + ClipUs);
                double snapshot = clock.Elapsed.TotalMilliseconds;
                Assert.Equal(LibraryFiles.RootVolume(selected), LibraryFiles.RootVolume(clip.Temp));
                byte[] hash = HashFile(clip.Temp);
                Task<MediaSource?>? placement = null;
                var job = fixture.Stage(clip, stem, (id, publish) => placement = worker.TrackPlacement(id, publish));
                // The save's durable point (Recorder plays the saved sound here): verified media and
                // receipt on the SSD, and nothing written to the destination yet.
                double durable = clock.Elapsed.TotalMilliseconds;
                Assert.NotNull(placement);
                Assert.True(LibraryFiles.Within(job.Original.Path, bound.MediaDirectory));
                Assert.Equal(hash, HashUnbuffered(job.Original.Path));
                string destination = Path.Combine(root, "Game");
                Assert.Empty(Destination(destination, stem));

                // Background transfer: record whether the SSD original still existed whenever a
                // destination file (partial or final) was seen, and when it was released.
                double? firstPartial = null, firstFinal = null, released = null;
                bool retainedWhileDestinationPending = true;
                worker.Wake();
                var watch = Task.Run(async () =>
                {
                    while (released == null || firstFinal == null)
                    {
                        bool original = File.Exists(job.Original.Path);
                        bool partial = Directory.Exists(destination) && Directory.GetFiles(destination, ".muninn-*.partial").Length > 0;
                        bool final = Destination(destination, stem).Length > 0;
                        double now = clock.Elapsed.TotalMilliseconds;
                        if (partial) firstPartial ??= now;
                        if (final) firstFinal ??= now;
                        if (partial && !original) retainedWhileDestinationPending = false;
                        if (!original) released ??= now;
                        if (clock.Elapsed > TimeSpan.FromMinutes(5)) throw new TimeoutException("The transfer never finished.");
                        await Task.Delay(5);
                    }
                });
                var placed = await placement.WaitAsync(TimeSpan.FromMinutes(5));
                await watch;
                Assert.NotNull(placed);
                ReplaySaveReceipt saved;
                DateTimeOffset at;
                lock (archived) (saved, at) = archived[clip.Receipt.SessionId];
                Assert.True(LibraryFiles.Within(saved.Path, root));
                Assert.Equal(hash, HashUnbuffered(saved.Path));
                Assert.Equal(saved.PublishedMedia, Recorder.VerifyAdmission(saved.Path, saved.SessionId));
                Assert.False(File.Exists(job.Original.Path));
                Assert.True(retainedWhileDestinationPending);
                Assert.True(released >= firstFinal);
                rows.Add(new
                {
                    stem, bytes = job.Original.Stamp.Bytes, requested, snapshotMs = snapshot, durableMs = durable,
                    firstPartialMs = firstPartial, firstFinalMs = firstFinal, ssdReleasedMs = released,
                    archivedAt = at, placedMs = (at - requested).TotalMilliseconds,
                });
                decoded.Add((saved.Path, i * 2_000_000L));
            }
            await worker.WhenIdle().WaitAsync(TimeSpan.FromMinutes(5));
        }
        finally
        {
            await worker.StopAsync();
            try { sampler.Kill(); } catch (InvalidOperationException) { }
        }
        Assert.Empty(warnings);
        Assert.Empty(fixture.Store.Load(out int skipped));
        Assert.Equal(0, skipped);
        Assert.Empty(Directory.GetFiles(bound.MediaDirectory));
        Assert.Empty(Directory.GetFiles(root, "*.partial", SearchOption.AllDirectories));

        // Comparison: the same snapshot written straight to the HDD library.
        List<object> direct = [];
        for (int i = 0; i < 2; i++)
        {
            string directory = Path.Combine(root, "Game");
            var run = Stopwatch.StartNew();
            string temp = ClipNaming.ReserveStagingPath(directory, ".mkv");
            var clip = fixture.Snapshot(master, i * 2_000_000L, i * 2_000_000L + ClipUs, temp);
            double snapshot = run.Elapsed.TotalMilliseconds;
            var timing = new StandardReplayPublication.Timing();
            string path = StandardReplayPublication.Publish(clip.Receipt, directory, $"direct-{i}", () => true, new object(),
                fixture.Catalog, FixtureProofOwnership(temp, clip.Proof), clip.Proof, timing);
            direct.Add(new { requested = DateTimeOffset.Now, snapshotMs = snapshot, timing.StagingFlushMs, timing.RenameMs,
                durableMs = run.Elapsed.TotalMilliseconds, bytes = new FileInfo(path).Length });
        }
        File.WriteAllText(Path.Combine(evidence, "selected-ssd.json"), JsonSerializer.Serialize(new
        {
            ssd = Path.GetPathRoot(selected), hdd = Path.GetPathRoot(root), probes, rows, direct,
            ssdVolume = LibraryFiles.RootVolume(selected), hddVolume = LibraryFiles.RootVolume(root),
        }, new JsonSerializerOptions { WriteIndented = true }));
        foreach (var (path, start) in new[] { decoded[0], decoded[^1] })
            await MatchDecodedAsync(master, path, start + ClipUs, start, titles: HybridRoles, fps: 60,
                frameCount: MasterSeconds * 60, standalone: true);

        static string[] Destination(string directory, string stem) =>
            Directory.Exists(directory) ? Directory.GetFiles(directory, stem + "*.mkv") : [];
    }

    // Built-in per-second LogicalDisk counters; nothing is installed.
    private static Process StartCounters(string csv, string ssdRoot, string hddRoot)
    {
        var info = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "typeperf.exe"))
        {
            UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardOutput = true, RedirectStandardError = true,
        };
        foreach (string drive in new[] { ssdRoot, hddRoot }.Select(r => r.TrimEnd('\\')))
        {
            info.ArgumentList.Add($@"\LogicalDisk({drive})\Disk Read Bytes/sec");
            info.ArgumentList.Add($@"\LogicalDisk({drive})\Disk Write Bytes/sec");
        }
        foreach (string arg in new[] { "-si", "1", "-sc", "900", "-f", "CSV", "-o", csv, "-y" }) info.ArgumentList.Add(arg);
        var process = Process.Start(info)!;
        process.OutputDataReceived += (_, _) => { };
        process.ErrorDataReceived += (_, _) => { };
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();
        Thread.Sleep(1500);
        return process;
    }
}
