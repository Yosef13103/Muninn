using System.Globalization;
using System.Text;
using QuickClip.Media;
using QuickClip.Recording;

namespace QuickClip.Tests;

// The sampler deliberately reports unavailable when a tracked helper exits.
// Keep stable-inventory assertions independent of concurrent media collections.
[CollectionDefinition("Exclusive resource sampling", DisableParallelization = true)]
public sealed class ExclusiveResourceSamplingCollection;

[Collection("Exclusive resource sampling")]
public sealed class MemoryRetentionTests
{
    private static MediaInfo Info(string path) => new() { Path = path, Duration = 1 };

    [Fact]
    public void Trash_retirement_keeps_registry_count_flat_during_clip_churn()
    {
        var registry=new QuickClip.Web.SessionMediaRegistry();
        const string warmPath=@"C:\fixture\warm.mp4";
        string warmId=registry.Register(warmPath,1)!;
        var legacy=new QuickClip.Web.SessionMediaRegistry();
        legacy.Register(warmPath,1);
        for(int i=0;i<256;i++)
        {
            string path=$@"C:\fixture\clip-{i}.mp4";
            string id=registry.Register(path,1)!;legacy.Register(path,1);
            Assert.Equal(2,registry.Count);
            registry.Retire(id);
            Assert.False(registry.TryGetBinding(id,out _,out _));
            Assert.Equal(1,registry.Count);
            Assert.Equal(warmId,registry.Register(warmPath,1));
        }
        Assert.Equal(257,legacy.Count);Assert.Equal(1,registry.Count);
        const string changedPath=@"C:\fixture\changed.mp4";
        string oldId=registry.Register(changedPath,1)!;
        string newId=registry.Register(changedPath,2)!;
        registry.Retire(oldId);
        Assert.NotEqual(oldId,newId);
        Assert.False(registry.TryGetBinding(oldId,out _,out _));
        Assert.True(registry.TryGetBinding(newId,out _,out _));
        Assert.Equal(newId,registry.Register(changedPath,2));
        Assert.Equal(2,registry.Count);
    }

    [Fact]
    public void Probe_cache_keeps_one_revision_per_path_across_repeated_saves()
    {
        var cache = new MediaProbeCache(capacity: 8);
        const string path = @"C:\fixture\clip.mp4";
        for (int revision = 0; revision < 100; revision++)
            cache.Set(path, 1000 + revision, revision, Info(path));

        Assert.Equal(1, cache.Count);
        Assert.False(cache.TryGet(path, 1000, 0, out _)); // superseded revision is gone, not retained beside the new one
        Assert.True(cache.TryGet(path.ToUpperInvariant(), 1099, 99, out var latest));
        Assert.Equal(path, latest.Path);
    }

    [Fact]
    public void Probe_cache_evicts_the_least_recently_used_path_beyond_capacity()
    {
        var cache = new MediaProbeCache(capacity: 3);
        foreach (string name in new[] { "a", "b", "c" }) cache.Set(name, 1, 1, Info(name));
        Assert.True(cache.TryGet("a", 1, 1, out _)); // "a" becomes most recent; "b" is now the oldest
        cache.Set("d", 1, 1, Info("d"));

        Assert.Equal(3, cache.Count);
        Assert.False(cache.TryGet("b", 1, 1, out _));
        Assert.True(cache.TryGet("a", 1, 1, out _));
        Assert.True(cache.TryGet("c", 1, 1, out _));
        Assert.True(cache.TryGet("d", 1, 1, out _));
    }

    [Fact]
    public void Probe_cache_misses_a_changed_revision_without_dropping_other_paths()
    {
        var cache = new MediaProbeCache();
        cache.Set("one", 10, 5, Info("one"));
        cache.Set("two", 20, 6, Info("two"));
        Assert.False(cache.TryGet("one", 11, 5, out _));
        Assert.False(cache.TryGet("one", 10, 7, out _));
        Assert.True(cache.TryGet("two", 20, 6, out _));
        Assert.Equal(MediaProbeCache.DefaultCapacity, cache.Capacity);
        Assert.Throws<ArgumentOutOfRangeException>(() => new MediaProbeCache(0));
    }

    [Theory]
    [InlineData("0.000000,K__\n0.016667,___\n1.000000,K__\n", 0)]
    [InlineData("0.5,K_\r\n\r\n 1.5 , K_ \r\n2.5,__\r\n", 0.5)]
    [InlineData("3.0,K__,side\n1.0,K__\nN/A,K__\n2.0,_K_\nbad\n,K\n4.0\n", 0)]
    [InlineData("", 0)]
    [InlineData("1,_,K\n2,K,_\n", 0)]
    public void Keyframe_parser_matches_the_previous_split_parser(string csv, double start)
    {
        Assert.Equal(LegacyKeyframes(csv, start), MediaInfo.ParseKeyframes(csv, start));
    }

    [Fact]
    public void Keyframe_parser_allocates_for_keyframes_not_for_every_packet()
    {
        // About an hour at 60 fps, a keyframe each second.
        const int packets = 216_000;
        var csv = new StringBuilder(packets * 16);
        for (int i = 0; i < packets; i++)
            csv.Append((i / 60.0).ToString("0.000000", CultureInfo.InvariantCulture)).Append(i % 60 == 0 ? ",K__\n" : ",___\n");
        string text = csv.ToString();
        MediaInfo.ParseKeyframes("0,K\n", 0); // JIT outside the measured interval

        long before = GC.GetAllocatedBytesForCurrentThread();
        var keys = MediaInfo.ParseKeyframes(text, 0);
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.Equal(packets / 60, keys.Count);
        Assert.Equal(1.0, keys[1], 6);
        // 3,600 doubles plus List growth is well under 128 KiB; one string per packet line alone would be many MiB.
        Assert.InRange(allocated, 0, 128 * 1024);
    }

    [Fact]
    public void Memory_line_preserves_replay_keys_and_adds_peak_and_managed_fields()
    {
        var sample = new ProcessMemorySample(100, 400, 200, 500, 30, 60, 5, 9000, 2);
        var ring = new CaptureEngine.ReplayMemoryStats
        {
            VideoPayloadBytes = 1, AudioPayloadBytes = 2, VideoPackets = 3, AudioPackets = 4,
            RetainedSpanUs = 5, VideoSpanUs = 6, ReferencedBufferBytes = 7, SideDataBytes = 8,
        };
        string replay = sample.ToLogLine(ring);
        Assert.StartsWith("replay-memory videoPayloadBytes=1 audioPayloadBytes=2 videoPackets=3 audioPackets=4 " +
            "retainedSpanUs=5 videoSpanUs=6 referencedBufferBytes=7 sideDataBytes=8 " +
            "workingSetBytes=100 privateBytes=200 gcCommittedBytesAtLastGc=60 ", replay, StringComparison.Ordinal);
        Assert.EndsWith("peakWorkingSetBytes=400 peakCommitBytes=500 gcHeapBytesAtLastGc=30 gcFragmentedBytesAtLastGc=5 " +
            "managedAllocatedBytes=9000 gen2Collections=2", replay, StringComparison.Ordinal);

        string process = sample.ToLogLine(null);
        Assert.StartsWith("process-memory workingSetBytes=100 ", process, StringComparison.Ordinal);
        Assert.DoesNotContain("videoPayloadBytes", process, StringComparison.Ordinal);
    }

    [Fact]
    public void Captured_process_sample_reports_settled_values_within_their_peaks()
    {
        var sample = ProcessMemorySample.Capture();
        Assert.InRange(sample.WorkingSetBytes, 1, sample.PeakWorkingSetBytes);
        Assert.True(sample.PrivateBytes > 0);
        Assert.True(sample.PeakCommitBytes > 0);
        Assert.True(sample.ManagedAllocatedBytes > 0);
        Assert.InRange(sample.GcFragmentedBytesAtLastGc, 0, long.MaxValue);
    }

    [Fact]
    public async Task Opt_in_memory_sampling_writes_a_process_line_without_a_recorder()
    {
        var scratch = Directory.CreateTempSubdirectory("qc-memory-diagnostics-");
        try
        {
            using var buffer = new DiagnosticBuffer();
            buffer.SetEnabled(true);
            var writer = new DevelopmentDiagnostics(buffer, scratch.FullName, replayMemory: true);
            string? line = null;
            for (int attempt = 0; attempt < 100 && line == null; attempt++)
            {
                DiagnosticCursor cursor = default;
                line = buffer.Read(ref cursor)?.Entries.Select(entry => entry.ToLine())
                    .FirstOrDefault(text => text.Contains("-memory ", StringComparison.Ordinal));
                if (line == null) await Task.Delay(100);
            }
            await writer.StopAsync().WaitAsync(TimeSpan.FromSeconds(10));
            // No capture engine runs in this fixture; a live opt-in capture test would produce the replay form.
            Assert.NotNull(line);
            Assert.Matches(@"(process|replay)-memory .*peakCommitBytes=\d+ .*gen2Collections=\d+", line);
            Assert.Contains(line, await ReadSharedAsync(Path.Combine(scratch.FullName, "development.log")));
        }
        finally { scratch.Delete(recursive: true); }
    }

    [Fact]
    public void Live_resource_sampler_distinguishes_commit_and_physical_memory()
    {
        using var process = System.Diagnostics.Process.GetCurrentProcess();
        var memory = LiveResourceSampler.ReadProcessMemory(process);
        Assert.True(memory.PrivateBytes > 0);
        Assert.True(memory.WorkingSetBytes > 0);
        if (memory.PrivateWorkingSetBytes is long resident)
            Assert.InRange(resident, 1, memory.WorkingSetBytes);

        using var sampler = new LiveResourceSampler();
        var sample = sampler.Read();
        Assert.True(sample.PrivateBytes > 0);
        Assert.True(sample.WorkingSetBytes > 0);
        var rows = Assert.IsAssignableFrom<IReadOnlyList<LiveResourceSampler.MemoryByProcess>>(sample.Processes);
        var parent = Assert.Single(rows.Where(row => row.IsParent));
        Assert.True(parent.PrivateBytes > 0);
        Assert.Equal(rows.Sum(row => row.PrivateBytes), sample.PrivateBytes);
        Assert.Equal(rows.Sum(row => row.WorkingSetBytes), sample.WorkingSetBytes);
        if (sample.PrivateWorkingSetBytes is long total)
        {
            Assert.All(rows, row => Assert.NotNull(row.PrivateWorkingSetBytes));
            Assert.Equal(rows.Sum(row => row.PrivateWorkingSetBytes!.Value), total);
        }
    }

    private static async Task<string> ReadSharedAsync(string path)
    {
        await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var reader = new StreamReader(stream);
        return await reader.ReadToEndAsync();
    }

    // The implementation before the allocation fix, kept as the behavioral reference.
    private static List<double> LegacyKeyframes(string stdout, double startTime)
    {
        var times = new List<double>();
        foreach (var line in stdout.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var parts = line.Split(',');
            if (parts.Length >= 2 && parts[1].Contains('K')
                && double.TryParse(parts[0], NumberStyles.Float, CultureInfo.InvariantCulture, out var t))
                times.Add(t - startTime);
        }
        times.Sort();
        return times;
    }
}
