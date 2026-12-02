using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;
using QuickClip.Gallery;
using QuickClip.Library;
using QuickClip.Media;
using QuickClip.Web;

namespace QuickClip.Tests;

[Collection("media")]
public sealed class VerifiedWaveformCacheTests(MediaFixture media)
{
    [Fact]
    public void Exact_identity_bounded_lru_and_copy_isolation()
    {
        var cache = new VerifiedWaveformCache();
        var source = new MediaSource("fixture.mp4", new FileStamp(1, 2, 3, "identity"));
        float[] peaks = [.1f, .5f];
        cache.Put(source, 1, peaks);
        peaks[0] = 0;
        var result = cache.Get(source, 1);
        Assert.Equal(new[] { .1f, .5f }, result);
        result![0] = 0;
        Assert.Equal(.1f, cache.Get(source, 1)![0]);
        Assert.Null(cache.Get(source, 2));
        Assert.Null(cache.Get(source with { Stamp = source.Stamp with { Identity = "other" } }, 1));
        Assert.Null(cache.Get(source with { Stamp = source.Stamp with { Modified = 99 } }, 1));
        Assert.Null(cache.Get(source with { Path = "different.mp4" }, 1));
        cache.Put(source with { Stamp = source.Stamp with { Identity = null } }, 1, peaks);
        cache.Put(source, 999, new float[VerifiedWaveformCache.MaxBins + 1]);
        Assert.Equal(1, cache.Count);
        for (int i = 2; i <= VerifiedWaveformCache.Capacity; i++) cache.Put(source, i, peaks);
        Assert.NotNull(cache.Get(source, 1)); // promote oldest
        cache.Put(source, VerifiedWaveformCache.Capacity + 1, peaks);
        Assert.Equal(VerifiedWaveformCache.Capacity, cache.Count);
        Assert.NotNull(cache.Get(source, 1));
        Assert.Null(cache.Get(source, 2));
    }

    [Fact]
    public async Task Actual_decoded_waveforms_reused_without_bypassing_source_verification()
    {
        string directory = media.Out("waveform-cache");
        Directory.CreateDirectory(directory);
        string path = Path.Combine(directory, "two-tracks.mp4");
        File.Copy(media.TwoTracks, path);
        string hash = Convert.ToHexString(SHA256.HashData(await File.ReadAllBytesAsync(path)));
        var file = new FileInfo(path);
        var created = new DateTimeOffset(file.CreationTimeUtc);
        var clip = new ClipItem(file, new ClipDetails(created, "Fixture", "Cache test"), new ClipHeader(6, created));
        var library = new LibraryPageService(_ => Task.FromResult(new LibrarySnapshot([clip], 1)), () => 1,
            c => MediaSource.Capture(c.Path), new SessionMediaRegistry(), () => [directory]);
        string id = (await library.PageAsync(new(0, 10, "", true, false), 1, default)).Items.Single().Id;
        var jobs = new MediaJobs(new MediaOwnership(), () => 1);
        try
        {
            var warm = new WebEditorService(library, jobs);
            var info = await warm.InspectAsync(id, default);
            int[] tracks = info.Tracks.Select(t => t.Index).ToArray();
            Assert.Equal(2, tracks.Length);
            var expected = new List<float[]>();
            foreach (int track in tracks)
            {
                var decoded = await warm.WaveformAsync(id, track, default);
                Assert.InRange(decoded.Length, 1, 768);
                Assert.Contains(decoded, p => p > .05f);
                expected.Add((float[])decoded.Clone());
                decoded[0] = 0; // not allowed to mutate cached envelope
            }
            var output = Environment.GetEnvironmentVariable("MUNINN_QA_WAVEFORM_TIMINGS");
            var timings = new List<object>();
            // Every cold-service round still executes real ffprobe/ffmpeg on
            // the identical file. Alternate order; OS cache is not flushed.
            // This measures the eliminated service work, not full UI latency.
            int rounds = string.IsNullOrWhiteSpace(output) ? 2 : 12;
            for (int i = 0; i < rounds; i++)
            {
                foreach (bool cached in i % 2 == 0 ? new[] { false, true } : new[] { true, false })
                {
                    var editor = cached ? warm : new WebEditorService(library, jobs);
                    var clock = Stopwatch.StartNew();
                    var actual = new List<float[]>();
                    foreach (int track in tracks) actual.Add(await editor.WaveformAsync(id, track, default));
                    clock.Stop();
                    for (int j = 0; j < tracks.Length; j++) Assert.Equal(expected[j], actual[j]);
                    timings.Add(new { round = i, cached, elapsedMs = clock.Elapsed.TotalMilliseconds });
                }
            }
            using var canceled = new CancellationTokenSource();
            canceled.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => warm.WaveformAsync(id, tracks[0], canceled.Token));
            await Assert.ThrowsAsync<BridgeException>(() => warm.WaveformAsync(id, 9999, default));
            Assert.Equal(hash, Convert.ToHexString(SHA256.HashData(await File.ReadAllBytesAsync(path))));
            // Keep the path but change its identity; the old binding must not
            // return the old cached envelope, even after a successful hit.
            File.Move(path, path + ".old");
            File.Copy(media.ThreeTracks, path);
            var failure = await Record.ExceptionAsync(() => warm.WaveformAsync(id, tracks[0], default));
            Assert.True(failure is ExportException or BridgeException, failure?.ToString());
            Assert.Equal(hash, Convert.ToHexString(SHA256.HashData(await File.ReadAllBytesAsync(path + ".old"))));
            if (!string.IsNullOrWhiteSpace(output))
            {
                string target = Path.GetFullPath(output);
                var root = new DirectoryInfo(AppContext.BaseDirectory);
                while (root != null && !File.Exists(Path.Combine(root.FullName, "WORKSPACE.md"))) root = root.Parent;
                Assert.NotNull(root);
                string evidence = Path.Combine(root!.FullName, "7. Evidence") + Path.DirectorySeparatorChar;
                Assert.StartsWith(evidence, target, StringComparison.OrdinalIgnoreCase);
                for (var p = new DirectoryInfo(Path.GetDirectoryName(target)!); p != null; p = p.Parent)
                    Assert.False((p.Attributes & FileAttributes.ReparsePoint) != 0);
                using var stream = File.Open(target, FileMode.CreateNew, FileAccess.Write, FileShare.Read);
                JsonSerializer.Serialize(stream, new { sourceSha256 = hash, tracks, rounds, timings, scope = "actual decode vs session-local verified cache; same generated source; no GC or trim" });
            }
        }
        finally { await jobs.StopAsync(); }
    }
}
