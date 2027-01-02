using System.Buffers.Binary;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using Muninn.Gallery;
using Muninn.Library;
using Muninn.Media;
using Muninn.Recording;

namespace Muninn.Tests;

[Collection("media")]
public sealed partial class ReplayOverlapMediaTests(MediaFixture media)
{
    private static readonly string[] HybridRoles = ["QuickClip Full Mix", "Game", "Chat", "Mic"];

    [Theory]
    [InlineData("cancel")]
    [InlineData("locked")]
    [InlineData("changed")]
    [InlineData("replaced")]
    [InlineData("excluded")]
    [InlineData("old-root")]
    [InlineData("invalid-json")]
    [InlineData("volume")]
    public void Unsafe_archive_preserves_staging_and_never_adopts_an_unverified_file(string fault)
    {
        string root = Directory.CreateDirectory(media.Out($"negative-{fault}")).FullName;
        string dir = Directory.CreateDirectory(Path.Combine(root, "Game")).FullName;
        var settings = new AppSettings { ClipsFolder = root };
        var store = new ReplayArchiveStore(media.Out($"spool-{fault}"),
            new ReplaySegmentCatalog(media.Out($"negative-{fault}.sqlite3")), () => settings, _ => false);
        store.EnsureDirectories();
        string temp = ClipNaming.ReserveStagingPath(store.MediaDirectory, ".mkv");
        File.WriteAllBytes(temp, [1, 2, 3, 4]);
        var receipt = new ReplaySaveReceipt(temp, "Game", Guid.NewGuid(), 1, TimeSpan.FromSeconds(1),
            TimeSpan.FromSeconds(1), TimeSpan.Zero, TimeSpan.FromSeconds(1), 1, 1, DateTimeOffset.UnixEpoch, []);
        var job = store.Stage(receipt, new ClipDetails(DateTimeOffset.UnixEpoch, "Game")
            { RecordingSessionId = receipt.SessionId }, root, dir, "Game", null, (_, publish) => publish());
        string path = Path.Combine(dir, "Game.mkv");
        switch (fault)
        {
            case "cancel":
                Assert.Throws<OperationCanceledException>(() => store.Archive(job, new CancellationToken(true)));
                break;
            case "locked":
                using (File.OpenRead(job.Original.Path))
                    Assert.Throws<IOException>(() => store.Archive(job, default));
                Assert.True(Assert.Single(store.Load(out _)).Committed);
                break;
            case "changed":
                File.AppendAllText(job.Original.Path, "changed");
                Assert.Throws<ExportException>(() => store.Archive(job, default));
                break;
            case "replaced":
                int step = 0;
                Assert.Throws<IOException>(() => store.Archive(job, default, _ =>
                {
                    if (++step != 2) return;
                    File.Move(path, path + ".held");
                    File.WriteAllBytes(path, [1, 2, 3, 4]);
                }));
                break;
            case "excluded": settings.LibraryExclusions = ["Game"]; break;
            case "old-root":
                settings.AdditionalClipSources = [root];
                settings.ClipsFolder = media.Out("other-root");
                break;
            case "invalid-json":
                File.WriteAllText(Assert.Single(Directory.GetFiles(Path.Combine(store.Root, "jobs"))), "{");
                break;
            case "volume":
                Assert.Throws<IOException>(() => store.Archive(job with { PhysicalDirectory = "changed" }, default));
                break;
        }
        if (fault is "excluded" or "old-root" or "invalid-json")
        {
            Assert.Empty(store.Load(out int skipped));
            Assert.Equal(1, skipped);
        }
        Assert.True(File.Exists(job.Original.Path));
        if (fault is not ("locked" or "replaced")) Assert.False(File.Exists(path));
        if (fault == "locked")
        {
            Assert.Equal(path, store.Archive(Assert.Single(store.Load(out _)), default).Path);
            Assert.False(File.Exists(job.Original.Path));
        }
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public async Task Interrupted_archive_reopens_exact_proof_and_audio_after_collision(int interrupt)
    {
        string root = Directory.CreateDirectory(media.Out($"archive-{interrupt}-gallery")).FullName;
        string directory = Directory.CreateDirectory(Path.Combine(root, "Fixture")).FullName;
        var settings = new AppSettings { ClipsFolder = root };
        var catalog = new ReplaySegmentCatalog(media.Out($"archive-{interrupt}-sources.sqlite3"));
        string spool = media.Out($"archive-{interrupt}-private");
        ReplayArchiveStore Reopen() => new(spool, catalog, () => settings, path => path.EndsWith("(2).mkv", StringComparison.Ordinal));
        var store = Reopen();
        store.EnsureDirectories();
        var (master, _) = await GenerateAsync($"archive-{interrupt}-master", audio: true);
        string temp = ClipNaming.ReserveStagingPath(store.MediaDirectory, ".mkv");
        string proof = catalog.ReserveProofPath();
        var span = Snapshot(master, temp, 1, 4_043_000, proofPath: proof);
        var expected = SHA256.HashData(File.ReadAllBytes(temp));
        Guid session = Guid.NewGuid();
        var receipt = new ReplaySaveReceipt(temp, "Fixture", session, 15, null, TimeSpan.Zero,
            TimeSpan.FromTicks(span.First * 10), TimeSpan.FromTicks(span.Last * 10), 17, 17,
            DateTimeOffset.UnixEpoch.AddTicks(span.First * 10), []) { VideoOutput = new(96, 64, 30) };
        var details = new ClipDetails(DateTimeOffset.UnixEpoch, "Fixture")
        {
            RecordingSessionId = session, RecordedCollectionId = Guid.NewGuid(), Bookmarks = [new(1, "First")]
        };
        string occupied = Path.Combine(directory, "Game.mkv");
        File.WriteAllText(occupied, "foreign");
        var job = store.Stage(receipt, details, root, directory, "Game", MediaSource.Capture(proof), (_, publish) => publish());
        if (interrupt != 0)
        {
            int step = 0;
            Assert.Throws<OperationCanceledException>(() => store.Archive(job, default, _ =>
            {
                if (++step == interrupt) throw new OperationCanceledException();
            }));
        }
        Assert.True(File.Exists(job.Original.Path));
        store = Reopen();
        var recovered = Assert.Single(store.Load(out int skipped));
        Assert.Equal(0, skipped);
        if (interrupt == 3)
        {
            File.Move(proof, proof + ".held");
            try
            {
                Assert.Throws<IOException>(() => store.Archive(recovered, default));
                Assert.True(File.Exists(job.Original.Path));
                Assert.True(Assert.Single(store.Load(out _)).Committed);
            }
            finally { File.Move(proof + ".held", proof); }
        }
        var archived = store.Archive(recovered, default);
        Assert.Equal("foreign", File.ReadAllText(occupied));
        Assert.Equal(Path.Combine(directory, "Game (3).mkv"), archived.Path);
        Assert.Equal(expected, SHA256.HashData(File.ReadAllBytes(archived.Path)));
        Assert.False(File.Exists(job.Original.Path));
        Assert.Empty(store.Load(out _));
        Assert.Equal(archived.PublishedMedia, Recorder.VerifyAdmission(archived.Path, session));
        var stored = ClipDetailsStore.Read(new FileInfo(archived.Path), "", null);
        Assert.Equal(details.RecordedCollectionId, stored.RecordedCollectionId);
        Assert.Equal("First", Assert.Single(stored.Bookmarks).Label);
        var registered = catalog.ReadStandardUnionSources([archived.Path], default)[archived.Path];
        Assert.True(registered.Packets.HasAudio);
        Assert.Equal(proof, registered.Packets.Proof.Path);
        Assert.Equal(span.First, registered.Packets.Source.FirstUs);
        Assert.Equal(span.Last, registered.LastFrameUs);
    }

    [Theory]
    [InlineData("prefix")]
    [InlineData("damaged")]
    [InlineData("replaced")]
    [InlineData("receipt")]
    public void Interrupted_copy_only_resumes_an_exact_owned_prefix(string fault)
    {
        string root = Directory.CreateDirectory(media.Out($"prefix-{fault}")).FullName;
        string dir = Directory.CreateDirectory(Path.Combine(root, "Game")).FullName;
        var settings = new AppSettings { ClipsFolder = root };
        var store = new ReplayArchiveStore(media.Out($"prefix-private-{fault}"),
            new ReplaySegmentCatalog(media.Out($"prefix-{fault}.sqlite3")), () => settings, _ => false);
        store.EnsureDirectories();
        string temp = ClipNaming.ReserveStagingPath(store.MediaDirectory, ".mkv");
        byte[] bytes = [1, 2, 3, 4, 5, 6];
        File.WriteAllBytes(temp, bytes);
        var receipt = new ReplaySaveReceipt(temp, "Game", Guid.NewGuid(), 1, TimeSpan.FromSeconds(1),
            TimeSpan.FromSeconds(1), TimeSpan.Zero, TimeSpan.FromSeconds(1), 1, 1, DateTimeOffset.UnixEpoch, []);
        var job = store.Stage(receipt, new ClipDetails(DateTimeOffset.UnixEpoch, "Game")
            { RecordingSessionId = receipt.SessionId }, root, dir, "Game", null, (_, publish) => publish());
        var copy = Guid.NewGuid();
        string partial = Path.Combine(dir, $".muninn-{copy:N}.partial");
        File.WriteAllBytes(partial, []);
        var owner = MediaSource.Capture(partial).Stamp;
        string manifest = Assert.Single(Directory.GetFiles(Path.Combine(store.Root, "jobs")));
        File.WriteAllBytes(manifest, JsonSerializer.SerializeToUtf8Bytes(job with { CopyId = copy, Writing = owner }));
        if (fault == "replaced") File.Move(partial, partial + ".held");
        File.WriteAllBytes(partial, fault == "damaged" ? [3, 2, 1] : bytes[..3]);
        var recovered = Assert.Single(store.Load(out _));
        if (fault == "receipt") File.WriteAllText(manifest, "{}");
        if (fault == "prefix")
        {
            var archived = store.Archive(recovered, default);
            Assert.Equal(bytes, File.ReadAllBytes(archived.Path));
            Assert.Equal(owner.Identity, MediaSource.Capture(archived.Path).Stamp.Identity);
            Assert.False(File.Exists(partial));
        }
        else
        {
            Assert.Throws<IOException>(() => store.Archive(recovered, default));
            Assert.Equal(3, new FileInfo(partial).Length);
            Assert.Equal(bytes, File.ReadAllBytes(job.Original.Path));
            Assert.False(File.Exists(Path.Combine(dir, "Game.mkv")));
        }
    }

    [Fact]
    public async Task Blocked_archive_keeps_three_exact_snapshots_then_combines_and_undo_restores_identity()
    {
        var (master, _) = await GenerateAsync("archive-chain-master", audio: true, roles: HybridRoles);
        await CombineArchivedChainAsync("archive-chain", Directory.CreateDirectory(media.Out("archive-chain-gallery")).FullName,
            master, new(96, 64, 30), 270, [(1_000_000, 4_000_000), (3_000_000, 6_000_000), (5_000_000, 8_500_000)],
            TimeSpan.FromSeconds(15), ".chain.json");
    }

    private async Task CombineArchivedChainAsync(string name, string root, string master, ReplayVideoOutput video, int frames,
        (long First, long Last)[] windows, TimeSpan limit, string metrics)
    {
        string directory = Path.Combine(root, "Fixture");
        var settings = new AppSettings { ClipsFolder = root, EnableLibraryIndex = true,
            OverlapMode = ReplayOverlapMode.CombineAfterRecording, MaximumCombinedReplaySeconds = 60 };
        var catalog = new ReplaySegmentCatalog(media.Out($"{name}-sources.sqlite3"));
        var index = new LibraryIndex(media.Out($"{name}-library.sqlite3"),
            Path.Combine(AppProfile.LocalDirectory, "clip-details"));
        var rootId = await index.RegisterRootAsync(root);
        var service = new ReplayOverlapService(index, catalog);
        var queue = new ReplayAutoConsolidation(() => service, () => settings);
        var store = new ReplayArchiveStore(media.Out($"{name}-private"), catalog, () => settings, _ => false);
        store.EnsureDirectories();
        var session = Guid.NewGuid();
        List<ReplaySaveReceipt> results = [];
        List<string> warnings = [];
        var worker = new ReplayStagingRuntime(store, results.Add, warnings.Add);
        var order = new ReplayAdmissionOrder(queue);
        Dictionary<TimeSpan, byte[]> expected = [];
        string physical = ReplayArchiveStore.Physical(root);
        var clock = System.Diagnostics.Stopwatch.StartNew();
        List<double> staged = [];
        using (ReplayDiskAdmission.Current.BeginSave(store.MediaDirectory))
        {
            foreach (var (first, last) in windows)
            {
                string temp = ClipNaming.ReserveStagingPath(store.MediaDirectory, ".mkv");
                string proof = catalog.ReserveProofPath();
                var start = clock.Elapsed;
                var span = Snapshot(master, temp, first, last, audioEndUs: last, proofPath: proof);
                var receipt = new ReplaySaveReceipt(temp, "Fixture", session, 15, null, TimeSpan.Zero,
                    TimeSpan.FromTicks(span.First * 10), TimeSpan.FromTicks(span.Last * 10), 17, 17,
                    DateTimeOffset.UnixEpoch.AddTicks(span.First * 10), []) { VideoOutput = video };
                var details = new ClipDetails(receipt.CapturedAt!.Value, receipt.Game) { RecordingSessionId = session };
                Task<MediaSource?>? placement = null;
                var job = store.Stage(receipt, details, root, directory, "replay", MediaSource.Capture(proof),
                    (id, publish) => placement = worker.TrackPlacement(id, publish), Path.Combine(physical, "Fixture"));
                Assert.NotNull(placement);
                Assert.True(order.Saved(order.Capture(session, 1, settings, true), true, job.Original, details, placement));
                staged.Add((clock.Elapsed - start).TotalMilliseconds);
                expected.Add(receipt.FirstFrameTime, SHA256.HashData(File.ReadAllBytes(job.Original.Path)));
                worker.Wake();
                await index.ReconcileAsync(rootId);
                Assert.Empty(await index.ReadGalleryAsync(rootId, null));
            }
            Assert.Equal(3, store.Load(out int skipped).Count);
            Assert.Equal(0, skipped);
            Assert.False(Directory.Exists(directory));
            Assert.False(worker.WhenIdle().IsCompleted);
        }
        Assert.True(queue.BlocksRemux);
        var transfer = clock.Elapsed;
        await worker.WhenIdle().WaitAsync(limit);
        var archiveMs = (clock.Elapsed - transfer).TotalMilliseconds;
        Assert.Empty(warnings);
        Assert.Empty(store.Load(out _));
        Assert.Equal(3, results.Count);
        await index.ReconcileAsync(rootId);
        var originals = await index.ReadGalleryAsync(rootId, null);
        Assert.Equal(3, originals.Count);
        foreach (var item in results.OrderBy(item => item.FirstFrameTime))
        {
            Assert.Equal(expected[item.FirstFrameTime], SHA256.HashData(File.ReadAllBytes(item.Path)));
        }
        await queue.WhenIdle();
        Assert.Equal(3, (await index.ReadGalleryAsync(rootId, null)).Count);
        var group = Assert.Single(await service.FindAsync(results.Select(item => item.Path).ToArray(), default));
        Assert.Equal((windows[0].First, windows[^1].Last), (group.FirstUs, group.LastUs));
        var stop = clock.Elapsed;
        order.Ended(session, stopped: true);
        await queue.WhenIdle();
        Assert.False(queue.BlocksRemux);
        var joinMs = (clock.Elapsed - stop).TotalMilliseconds;
        var combined = Assert.Single(await index.ReadGalleryAsync(rootId, null));
        await MatchDecodedAsync(master, combined.Path, group.LastUs, group.FirstUs, titles: HybridRoles, pendingAudio: true,
            fps: (int)video.AverageFps!.Value, frameCount: frames);
        Assert.True(await index.UndoReplayUnionAsync(settings, default));
        await index.ReconcileAsync(rootId);
        var restored = await index.ReadGalleryAsync(rootId, null);
        Assert.Equal(originals.Select(row => (row.Path, row.Details.IndexId)).Order(),
            restored.Select(row => (row.Path, row.Details.IndexId)).Order());
        foreach (var item in results)
            Assert.Equal(expected[item.FirstFrameTime], SHA256.HashData(File.ReadAllBytes(item.Path)));
        await worker.StopAsync();
        WriteMetrics(metrics, [JsonSerializer.Serialize(new { staged, archiveMs, joinMs })]);
    }

    [Fact]
    public async Task Real_MKV_stages_while_the_destination_is_missing_and_recovers_when_it_returns()
    {
        bool profile = MetricsPath != null;
        int seconds = profile ? 60 : 2;
        string root = Directory.CreateDirectory(media.Out("unavailable-archive")).FullName;
        string directory = Path.Combine(root, "Game");
        var settings = new AppSettings { ClipsFolder = root };
        var catalog = new ReplaySegmentCatalog(media.Out("offline-originals.sqlite3"));
        var store = new ReplayArchiveStore(media.Out("offline-staging"), catalog, () => settings, _ => false);
        store.EnsureDirectories();
        string physicalDirectory = Path.Combine(ReplayArchiveStore.Physical(root), "Game");
        string input = media.Out("offline-source.mp4");
        await MediaFixture.Run(["-f", "lavfi", "-i", "testsrc2=size=1920x1080:rate=60",
            "-f", "lavfi", "-i", "sine=frequency=880:sample_rate=48000", "-t", seconds.ToString(),
            "-c:v", "libx264", "-threads", "6", "-preset", "ultrafast", "-g", "120", "-bf", "0",
            "-pix_fmt", "yuv420p", "-b:v", "22M", "-minrate", "22M", "-maxrate", "22M", "-bufsize", "44M",
            "-x264-params", "nal-hrd=cbr", "-c:a", "aac", "-b:a", "128k", input]);
        var clock = System.Diagnostics.Stopwatch.StartNew();
        var gate = new ReplaySaveGate();
        Directory.Move(root, root + "-offline");
        List<ReplayArchiveJob> pending = [];
        List<object> timings = [];
        int count = profile ? 10 : 1;
        for (int i = 0; i < count; i++)
        {
            var requested = clock.Elapsed;
            double admission = 0;
            Assert.Equal(1, await gate.RunRetainedAsync<int>(async lease =>
            {
                string temp = ClipNaming.ReserveStagingPath(store.MediaDirectory, ".mkv");
                string proof = catalog.ReserveProofPath();
                var span = Snapshot(input, temp, 0, seconds * 1_000_000L - 16_667, proofPath: proof);
                double snapshot = (clock.Elapsed - requested).TotalMilliseconds;
                await lease.BeginPublicationAsync(new FileInfo(temp).Length);
                var receipt = new ReplaySaveReceipt(temp, "Game", Guid.NewGuid(), seconds, null, TimeSpan.Zero,
                    TimeSpan.FromTicks(span.First * 10), TimeSpan.FromTicks(span.Last * 10), 17, 17,
                    DateTimeOffset.UnixEpoch, []) { VideoOutput = new(1920, 1080, 60) };
                var job = store.Stage(receipt, new ClipDetails(DateTimeOffset.UnixEpoch, "Game")
                    { RecordingSessionId = receipt.SessionId }, root, directory, $"save-{i}",
                    MediaSource.Capture(proof), (_, install) => install(), physicalDirectory);
                double durable = (clock.Elapsed - requested).TotalMilliseconds;
                pending.Add(job);
                timings.Add(new { admission, snapshot, durable, job.Original.Stamp.Bytes, span.First, span.Last });
                return 1;
            }, default, () => admission = (clock.Elapsed - requested).TotalMilliseconds,
                _ => throw new InvalidOperationException("Unexpected admission refusal.")));
        }
        Assert.Throws<IOException>(() => store.Archive(pending[0], default));
        Assert.False(Directory.Exists(root));
        Assert.Equal(count, store.Load(out _).Count);
        Directory.Move(root + "-offline", root);
        var transfers = new List<double>();
        foreach (var job in pending)
        {
            var start = clock.Elapsed;
            var saved = store.Archive(job, default);
            transfers.Add((clock.Elapsed - start).TotalMilliseconds);
            Assert.Equal(job.Original.Stamp.Bytes, new FileInfo(saved.Path).Length);
            Assert.False(File.Exists(job.Original.Path));
            Assert.Equal(saved.PublishedMedia, Recorder.VerifyAdmission(saved.Path, saved.SessionId));
        }
        Assert.Empty(store.Load(out _));
        if (profile)
            WriteMetrics(".storage.json", [JsonSerializer.Serialize(new { timings, transfers })]);
    }

    [Fact]
    public async Task Exit_stops_retrying_a_missing_destination_and_the_next_start_places_the_clip()
    {
        string root = Directory.CreateDirectory(media.Out("exit-archive")).FullName;
        string directory = Path.Combine(root, "Game");
        var settings = new AppSettings { ClipsFolder = root };
        var catalog = new ReplaySegmentCatalog(media.Out("exit-originals.sqlite3"));
        var store = new ReplayArchiveStore(media.Out("exit-staging"), catalog, () => settings, _ => false);
        store.EnsureDirectories();
        string physicalDirectory = Path.Combine(ReplayArchiveStore.Physical(root), "Game");
        var (input, _) = await GenerateAsync("exit-source", audio: true, roles: HybridRoles);
        Directory.Move(root, root + "-offline");

        var archived = new System.Collections.Concurrent.ConcurrentQueue<ReplaySaveReceipt>();
        var warned = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int warnings = 0;
        var worker = new ReplayStagingRuntime(store, archived.Enqueue, _ =>
        {
            Interlocked.Increment(ref warnings);
            warned.TrySetResult();
        });
        string temp = ClipNaming.ReserveStagingPath(store.MediaDirectory, ".mkv");
        string proof = catalog.ReserveProofPath();
        var span = Snapshot(input, temp, 0, 8_000_000, proofPath: proof);
        var receipt = new ReplaySaveReceipt(temp, "Game", Guid.NewGuid(), 8, null, TimeSpan.Zero,
            TimeSpan.FromTicks(span.First * 10), TimeSpan.FromTicks(span.Last * 10), 17, 17,
            DateTimeOffset.UnixEpoch, []) { VideoOutput = new(96, 64, 30) };
        Task<MediaSource?>? placement = null;
        var job = store.Stage(receipt, new ClipDetails(DateTimeOffset.UnixEpoch, "Game")
            { RecordingSessionId = receipt.SessionId }, root, directory, "exit-save", MediaSource.Capture(proof),
            (id, install) => placement = worker.TrackPlacement(id, install), physicalDirectory);
        byte[] expected = SHA256.HashData(File.ReadAllBytes(job.Original.Path));
        worker.Wake();
        await warned.Task.WaitAsync(TimeSpan.FromSeconds(20));

        worker.FinishRetries();
        // The full schedule is 75 seconds. Exit allows one prompt last attempt.
        await worker.WhenIdle().WaitAsync(TimeSpan.FromSeconds(20));
        Assert.Null(await placement!.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.Equal(1, warnings);
        Assert.Empty(archived);
        Assert.Single(store.Load(out _));
        Assert.Equal(expected, SHA256.HashData(File.ReadAllBytes(job.Original.Path)));
        await worker.StopAsync();

        Directory.Move(root + "-offline", root);
        var next = new ReplayStagingRuntime(store, archived.Enqueue, message => Assert.Fail(message));
        next.Wake();
        await next.WhenIdle().WaitAsync(TimeSpan.FromSeconds(20));
        Assert.True(archived.TryDequeue(out var placed));
        Assert.Empty(archived);
        Assert.Equal(receipt.SessionId, placed!.SessionId);
        Assert.Equal(expected, SHA256.HashData(File.ReadAllBytes(placed.Path)));
        Assert.Empty(store.Load(out _));
        await next.StopAsync();
        await MatchDecodedAsync(input, placed.Path, 8_000_000, standalone: true);
    }

    [Fact]
    public async Task Repeated_native_publications_keep_exact_clock_and_private_proof()
    {
        string directory = Directory.CreateDirectory(media.Out("repeat-gallery")).FullName;
        var catalog = new ReplaySegmentCatalog(media.Out("repeat-sources.sqlite3"));
        var (master, _) = await GenerateAsync("repeat-master", audio: true);
        var clock = System.Diagnostics.Stopwatch.StartNew();
        var lines = new List<string> { "iteration,bytes,snapshot_ms,flush_ms,rename_ms,register_ms,total_ms" };
        for (int i = 0; i < 25; i++)
        {
            clock.Restart();
            string staged = ClipNaming.ReserveStagingPath(directory, ".mkv");
            string proof = catalog.ReserveProofPath();
            var span = Snapshot(master, staged, 1, 4_043_000, proofPath: proof);
            double snapshot = clock.Elapsed.TotalMilliseconds;
            var ownership = FixtureProofOwnership(staged, proof);
            var receipt = new ReplaySaveReceipt(staged, "Fixture", Guid.NewGuid(), 15, null, TimeSpan.Zero,
                TimeSpan.FromTicks(span.First * 10), TimeSpan.FromTicks(span.Last * 10), 17, 17,
                DateTimeOffset.UnixEpoch.AddTicks(span.First * 10), []) { VideoOutput = new(96, 64, 30) };
            var timing = new StandardReplayPublication.Timing();
            var path = StandardReplayPublication.Publish(receipt, directory, $"Snapshot {i}", () => true,
                new object(), catalog, ownership, proof, timing);
            clock.Stop();
            var registered = catalog.ReadStandardUnionSources([path], default)[path];
            Assert.Equal(span.First, registered.Packets.Source.FirstUs);
            Assert.Equal(span.Last, registered.LastFrameUs);
            Assert.Equal(proof, registered.Packets.Proof.Path);
            lines.Add(FormattableString.Invariant($"{i},{new FileInfo(path).Length},{snapshot:F3},{timing.StagingFlushMs:F3},{timing.RenameMs:F3},{timing.ProofRegistrationMs:F3},{clock.Elapsed.TotalMilliseconds:F3}"));
        }
        WriteMetrics("", lines);
    }

    private static string? MetricsPath =>
        Environment.GetEnvironmentVariable("MUNINN_REPAIR_METRICS") is { Length: > 0 } path ? path : null;

    private static void WriteMetrics(string suffix, IEnumerable<string> lines)
    {
        if (MetricsPath is not { } output) return;
        string evidence = Path.GetFullPath(output + suffix);
        if (!Path.IsPathFullyQualified(output) ||
            !LibraryFiles.Within(evidence, @"F:\Projects\Codes\Muninn\7. Evidence\save-reliability-1214") ||
            LibraryFiles.InspectPath(Path.GetDirectoryName(evidence)!, true) != ClipAvailability.Available)
            throw new IOException("Expected a contained metrics path.");
        using var file = new StreamWriter(new FileStream(evidence, FileMode.CreateNew, FileAccess.Write));
        foreach (string line in lines) file.WriteLine(line);
    }

    [Fact]
    public async Task Native_generated_private_proof_is_bound_to_the_published_original_without_a_sidecar()
    {
        string directory = Directory.CreateDirectory(media.Out("private-proof-gallery")).FullName;
        var catalog = new ReplaySegmentCatalog(media.Out("private-proof-sources.sqlite3"));
        var (master, _) = await GenerateAsync("private-proof-master", audio: true);
        string staged = ClipNaming.ReserveStagingPath(directory, ".mkv");
        string proof = catalog.ReserveProofPath();
        var span = Snapshot(master, staged, 1, 4_043_000, proofPath: proof);
        var ownership = FixtureProofOwnership(staged, proof);
        Assert.True(ownership.Created);
        var proofStamp = MediaSource.Capture(proof).Stamp;
        var mediaStamp = MediaSource.Capture(staged).Stamp;
        var receipt = new ReplaySaveReceipt(staged, "Fixture", Guid.NewGuid(), 15, null, TimeSpan.Zero,
            TimeSpan.FromTicks(span.First * 10), TimeSpan.FromTicks(span.Last * 10), 17, 17,
            DateTimeOffset.UnixEpoch.AddTicks(span.First * 10), []) { VideoOutput = new(96, 64, 30) };

        string published = StandardReplayPublication.Publish(receipt, directory, "Private", () => true,
            new object(), catalog, ownership, proof);

        Assert.True(mediaStamp.MatchesPublishedRename(MediaSource.Capture(published).Stamp));
        Assert.False(File.Exists(SharedReplayStore.ProofPath(published)));
        Assert.False(File.Exists(SharedReplayStore.ProofPath(staged)));
        var registered = catalog.ReadStandardUnionSources([published], default)[published];
        Assert.Equal(proof, registered.Packets.Proof.Path);
        Assert.Equal(proofStamp, registered.Packets.Proof.Stamp);
        Assert.Equal(span.First, registered.Packets.Source.FirstUs);
        Assert.Equal(span.Last, registered.LastFrameUs);
        Assert.True(registered.Packets.HasAudio);
    }

    [Fact]
    public async Task Independent_short_saves_keep_their_own_proof_and_can_combine_afterwards()
    {
        string root = Directory.CreateDirectory(media.Out("independent-gallery")).FullName;
        string directory = Directory.CreateDirectory(Path.Combine(root, "Fixture")).FullName;
        var catalog = new ReplaySegmentCatalog(media.Out("independent-sources.sqlite3"));
        var (master, _) = await GenerateAsync("independent-master", audio: true);
        var session = Guid.NewGuid();
        var gate = new object();

        string Save(ReplaySegmentCatalog target, string name, long first, long last, bool proof = true,
            bool writeDetails = true)
        {
            string path = ClipNaming.ReserveStagingPath(directory, ".mkv");
            var span = Snapshot(master, path, first, last);
            var receipt = new ReplaySaveReceipt(path, "Fixture", session, 15, null, TimeSpan.Zero,
                TimeSpan.FromTicks(span.First * 10), TimeSpan.FromTicks(span.Last * 10), 17, 17,
                DateTimeOffset.UnixEpoch.AddTicks(span.First * 10), []) { VideoOutput = new(96, 64, 30) };
            if (!proof) File.Delete(SharedReplayStore.ProofPath(path));
            string published = StandardReplayPublication.Publish(receipt, directory, name, () => true, gate, target,
                FixtureProofOwnership(receipt.Path));
            if (writeDetails) ClipDetailsStore.Write(published, new(receipt.CapturedAt!.Value, receipt.Game));
            return published;
        }

        string a = Save(catalog, "replay", 1, 4_043_000);
        string b = Save(catalog, "replay", 2_043_000, 6_043_000, writeDetails: false);
        string c = Save(catalog, "replay", 3_043_000, 7_043_000);
        string[] originals = [a, b, c];
        Assert.Equal(3, originals.Distinct().Count());
        Assert.All(originals, path =>
        {
            Assert.EndsWith(".mkv", path);
            Assert.True(File.Exists(SharedReplayStore.ProofPath(path)));
        });
        Assert.False(Directory.Exists(SharedReplayManifest.Pool(root)));
        var occupants = originals.Select(MediaSource.Capture).ToArray();

        string badCatalog = media.Out("independent-unavailable.sqlite3");
        Directory.CreateDirectory(badCatalog);
        string fallback = Save(new(badCatalog), "fallback", 1, 4_043_000);
        string noProof = Save(catalog, "no proof", 1, 4_043_000, proof: false);
        Assert.EndsWith(".mkv", fallback);
        Assert.Equal((await FrameHashesAsync(master))[..122], await FrameHashesAsync(fallback));
        Assert.Equal(await FrameHashesAsync(fallback), await FrameHashesAsync(noProof));
        var fallbackInfo = await MediaInfo.ProbeAsync(fallback);
        Assert.Equal(new[] { "QuickClip Full Mix", "Game", "Chat", "Mic" }, fallbackInfo.Audio.Select(a => a.Title));

        var index = new LibraryIndex(media.Out("independent-library.sqlite3"),
            Path.Combine(AppProfile.LocalDirectory, "clip-details"));
        var settings = new AppSettings { ClipsFolder = root };
        var rootId = await index.RegisterRootAsync(root);
        await index.ReconcileAsync(rootId);
        var captured = DateTimeOffset.UnixEpoch.AddSeconds(2);
        ClipDetailsStore.Write(b, new(captured, "Fixture")
        {
            RecordingSessionId = session,
            RecordedDurationSeconds = 4,
            Bookmarks = [new(1, "Fixture marker") { SessionId = session }],
        });
        Assert.True(await index.RepairRecordedCollectionAsync(b));
        var repaired = Assert.Single(await index.ReadGalleryAsync(rootId, b));
        Assert.Equal(captured, repaired.Details.CapturedAt);
        Assert.Equal(session, repaired.Details.RecordingSessionId);
        // The index reads MKV lengths from the container, which outranks the sidecar's video span
        // (4s here): the audio tail makes the published file a little longer.
        var published = (await MediaInfo.ProbeAsync(b)).Duration;
        Assert.InRange(published, 4, 4.1);
        Assert.Equal(published, repaired.Duration!.Value, 3);
        Assert.Equal(1, Assert.Single(repaired.Details.Bookmarks).Seconds);
        var service = new ReplayOverlapService(index, catalog);
        var group = Assert.Single(await service.FindAsync([.. originals, fallback, noProof], default));
        Assert.Equal(originals, group.Clips.Select(clip => clip.Media.Path));
        using (MediaOwnership.Current.TryReserveVisibility([occupants[0]]))
            await Assert.ThrowsAsync<LibraryConflictException>(() => service.CombineAsync(group, settings, 60, default));
        var id = await service.CombineAsync(group, settings, 60, default);
        var combined = (await index.ReadGalleryAsync(rootId, null)).Single(row => row.Details.IndexId == id);
        Assert.EndsWith(".mp4", combined.Path);
        Assert.Equal(Path.GetFileNameWithoutExtension(c) + "__Combined.mp4", Path.GetFileName(combined.Path));
        Assert.Equal(Path.GetFileNameWithoutExtension(combined.Path), combined.Details.Title);
        Assert.True(combined.IsCombined);
        Assert.True(Assert.Single(PersonalLibrary.MaterializeIndexedClips([combined], default, null, null, null)).IsCombined);
        Assert.Equal(DateTimeOffset.UnixEpoch, combined.Details.CapturedAt);
        Assert.Equal(3, Assert.Single(combined.Details.Bookmarks).Seconds);
        await MatchDecodedAsync(master, combined.Path, group.LastUs);
        // A second independent result is newer; targeted Undo must not restore it.
        session = Guid.NewGuid();
        string d = Save(catalog, "other replay", 1, 4_043_000);
        string e = Save(catalog, "other replay", 2_043_000, 6_043_000);
        await index.ReconcileAsync(rootId);
        var otherGroup = Assert.Single(await service.FindAsync([d, e], default));
        var otherId = await service.CombineAsync(otherGroup, settings, 60, default);
        Assert.False(await index.UndoReplayUnionAsync(settings, default, Guid.NewGuid()));
        Assert.True(await index.UndoReplayUnionAsync(settings, default, id));
        var remaining = await index.ReadGalleryAsync(rootId, null);
        Assert.Contains(remaining, row => row.Details.IndexId == otherId && row.IsCombined);
        Assert.All(originals, path => Assert.Contains(remaining, row => row.Path == path));
        Assert.False(await index.UndoReplayUnionAsync(settings, default, id));
        Assert.True(await index.UndoReplayUnionAsync(settings, default, otherId));
        await index.ReconcileAsync(rootId);
        var restored = await index.ReadGalleryAsync(rootId, null);
        Assert.All(originals, path => Assert.Contains(restored, row => row.Path == path));
        Assert.All(restored, row => Assert.False(row.IsCombined));
        // Actual native UI adapter: opaque IDs, proof-only offers, invalid/stale
        // selection rejection, real output, targeted Undo and original preservation.
        var registry=new Muninn.Web.SessionMediaRegistry();
        var library=new Muninn.Web.LibraryPageService(async ct=>new Muninn.Web.LibrarySnapshot(
            PersonalLibrary.MaterializeIndexedClips(await index.ReadGalleryAsync(rootId,null,ct),ct,null,null,null),1),
            ()=>1,item=>MediaSource.Capture(item.Path),registry,()=>[root]);
        var workflow=new NativeReplayOverlapWorkflow(library,()=>service,()=>settings,(result,ct)=>index.UndoReplayUnionAsync(settings,ct,result));
        var cards=(await library.PageAsync(new(0,100,"",true,false),1,default)).Items;
        var ids=cards.Where(card=>registry.TryGetBinding(card.Id,out string path,out _)&&originals.Contains(path)).Select(card=>card.Id).ToArray();
        Assert.Equal(3,ids.Length);
        await Assert.ThrowsAsync<ArgumentException>(()=>workflow.FindAsync([ids[0],ids[0]],default));
        var offered=Assert.Single(await workflow.FindAsync(ids,default));
        Assert.Equal(originals,offered.Clips.Select(clip=>clip.Media.Path));
        var jobs=new MediaJobs(MediaOwnership.Current,()=>1);
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(()=>workflow.CombineAsync(offered,29,jobs,default));
        Assert.Empty(jobs.Snapshot());
        using(MediaOwnership.Current.TryReserveVisibility([occupants[0]]))
        {
            var (failed, resultId)=await workflow.CombineAsync(offered,60,jobs,default);
            Assert.Equal(MediaJobState.Failed,failed.State);
            Assert.False(failed.CanRetry||failed.CanReveal);
            Assert.Null(resultId);
            Assert.Null(failed.Output);
            Assert.False(string.IsNullOrWhiteSpace(failed.Message));
        }

        var queuedGate=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var blocker=jobs.Submit(new("Fixture queue gate",false,[],media.Out("union-queue-gate.mp4"),
            async (_,ct)=>{await queuedGate.Task.WaitAsync(ct);return "";}) { PublishesOutput=false });
        try
        {
            var pending=workflow.CombineAsync(offered,60,jobs,default);
            var queued=Assert.Single(jobs.Snapshot(),job=>job.Kind=="Combine"&&job.State==MediaJobState.Queued);
            Assert.Null(queued.Progress);
            Assert.False(jobs.DismissTerminal(queued.Id));
            jobs.Cancel(queued.Id);
            var (cancelled,resultId)=await pending.WaitAsync(TimeSpan.FromSeconds(10));
            Assert.Equal(MediaJobState.Cancelled,cancelled.State);
            Assert.Null(resultId);
            Assert.DoesNotContain(await index.ReadGalleryAsync(rootId,null),row=>row.IsCombined);
        }
        finally
        {
            queuedGate.TrySetResult();
            await blocker.Completion.WaitAsync(TimeSpan.FromSeconds(10));
        }

        var (done,nativeResult)=await workflow.CombineAsync(offered,60,jobs,default);
        Assert.Equal(MediaJobState.Completed,done.State);
        Assert.Null(done.Message);
        Assert.NotNull(nativeResult);
        var nativeRow=(await index.ReadGalleryAsync(rootId,null)).Single(row=>row.Details.IndexId==nativeResult);
        Assert.Equal(nativeRow.Path,done.Output);
        Assert.True(jobs.TryRevealOutput(done.Id,path=>Assert.Equal(nativeRow.Path,path)));
        Assert.Equal(2,jobs.ClearCompleted());
        Assert.True(File.Exists(nativeRow.Path));
        await MatchDecodedAsync(master,nativeRow.Path,offered.LastUs);
        var combinedCards=(await library.PageAsync(new(0,100,"",true,false),1,default)).Items;
        var nativeCard=Assert.Single(combinedCards,card=>registry.TryGetBinding(card.Id,out string path,out _)&&path==nativeRow.Path);
        Assert.True(nativeCard.Combined);
        Assert.True(await workflow.UndoAsync(nativeCard.Id,default));
        Assert.DoesNotContain((await library.PageAsync(new(0,100,"",true,false),1,default)).Items,card=>card.Id==nativeCard.Id);
        foreach(var occupant in occupants)occupant.Verify();
        File.Delete(SharedReplayStore.ProofPath(b));
        var (missingProof,missingResult)=await workflow.CombineAsync(offered,60,jobs,default);
        Assert.Equal(MediaJobState.Failed,missingProof.State);
        Assert.Null(missingResult);
        Assert.False(missingProof.CanReveal);
        Assert.DoesNotContain(await index.ReadGalleryAsync(rootId,null),row=>row.IsCombined);
        await Assert.ThrowsAsync<LibraryConflictException>(() => service.CombineAsync(group, settings, 60, default));
        foreach (var occupant in occupants) occupant.Verify();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Standard_union_rolls_back_a_failed_registration_and_repeats_after_undo(bool changeDestination)
    {
        string root = Directory.CreateDirectory(media.Out($"standard-rollback-gallery-{changeDestination}")).FullName;
        string directory = Directory.CreateDirectory(Path.Combine(root, "Fixture")).FullName;
        var catalog = new ReplaySegmentCatalog(media.Out($"standard-rollback-sources.sqlite3-{changeDestination}"));
        var (master, _) = await GenerateAsync($"standard-rollback-master-{changeDestination}", audio: true);
        var session = Guid.NewGuid();
        var gate = new object();
        string Save(string name, long first, long last)
        {
            string path = ClipNaming.ReserveStagingPath(directory, ".mkv");
            var span = Snapshot(master, path, first, last);
            var receipt = new ReplaySaveReceipt(path, "Fixture", session, 15, null, TimeSpan.Zero,
                TimeSpan.FromTicks(span.First * 10), TimeSpan.FromTicks(span.Last * 10), 17, 17,
                DateTimeOffset.UnixEpoch.AddTicks(span.First * 10), []) { VideoOutput = new(96, 64, 30) };
            string published = StandardReplayPublication.Publish(receipt, directory, name, () => true, gate, catalog,
                FixtureProofOwnership(receipt.Path));
            ClipDetailsStore.Write(published, new(receipt.CapturedAt!.Value, receipt.Game) { RecordingSessionId = session });
            return published;
        }

        string[] originals = [Save("replay", 1, 4_043_000), Save("replay", 2_043_000, 6_043_000)];
        if (!changeDestination) originals = [.. originals, Save("replay", 3_043_000, 7_043_000)];
        var stamps = originals.Select(MediaSource.Capture).ToArray();
        var hashes = originals.Select(path => SHA256.HashData(File.ReadAllBytes(path))).ToArray();
        string libraryPath = media.Out($"standard-rollback-library.sqlite3-{changeDestination}");
        LibraryIndex Reopen() => new(libraryPath, Path.Combine(AppProfile.LocalDirectory, "clip-details"));
        var index = Reopen();
        var settings = new AppSettings { ClipsFolder = root };
        var rootId = await index.RegisterRootAsync(root);
        await index.ReconcileAsync(rootId);
        if (changeDestination)
        {
            string active = Directory.CreateDirectory(media.Out($"standard-rollback-active-{changeDestination}")).FullName;
            var change = SavedRecordingFolders.PlanChange(settings, active);
            settings.ClipsFolder = change.Destination;
            settings.AdditionalClipSources = change.Sources;
            await index.RegisterRootAsync(active);
            Assert.Equal([root], SavedRecordingFolders.Additional(settings));
        }
        var service = new ReplayOverlapService(index, catalog);
        string[] Combined() => Directory.EnumerateFiles(directory, "*__Combined*.mp4").ToArray();
        string[] PublicMedia() => Directory.EnumerateFiles(directory).Where(ClipLibrary.IsClipFile).Order().ToArray();
        string storage = Path.Combine(root, ManagedLibraryArea.PreferredName, ReplayStorageJournal.Folder);
        string[] Retained() => Directory.Exists(storage) ? Directory.GetFiles(storage, "*.mkv") : [];

        // A metadata edit after Find changes the catalog revision. The native union is
        // written, registration refuses it, and only that fresh MP4 is rolled back.
        var group = Assert.Single(await service.FindAsync(originals, default));
        var edited = (await index.ReadGalleryAsync(rootId, originals[1])).Single();
        await index.SaveGalleryDetailsAsync(new(edited.Path, edited.Stamp, edited.Details),
            edited.Details with { Tags = ["Edited after find"] }, default);
        var failure = await Assert.ThrowsAsync<LibraryConflictException>(() => service.CombineAsync(group, settings, 60, default));
        Assert.Contains("Nothing changed", failure.Message);
        Assert.Empty(Combined());
        Assert.Equal(originals.Length, (await index.ReadGalleryAsync(rootId, null)).Count);
        foreach (var original in stamps) original.Verify();

        group = Assert.Single(await service.FindAsync(originals, default));
        var refused = await Assert.ThrowsAsync<LibraryConflictException>(() =>
            service.CombineRecordedAsync(group, null, settings, 60, _ =>
                throw new IOException("Fixture interrupts the commit after verified placement."), default));
        Assert.Contains("Nothing changed", refused.Message);
        Assert.Equal(originals.Order(), PublicMedia());
        Assert.Empty(Retained());
        Assert.False(index.ReplayStoragePending);

        // Interrupt after all renames and leave a foreign occupant in a return
        // path. A fresh index retries the real receipt once the path is clear.
        MediaSource? blockedBy = null;
        var interrupted = await Assert.ThrowsAsync<LibraryConflictException>(() =>
            service.CombineRecordedAsync(group, null, settings, 60, _ =>
            {
                File.Copy(master, originals[1]);
                blockedBy = MediaSource.Capture(originals[1]);
                throw new IOException("Fixture interrupts publication with an occupied recovery path.");
            }, default));
        Assert.Contains("recovery", interrupted.Message);
        Assert.True(index.ReplayStoragePending);
        Assert.Empty(Combined());
        var reopenedRecovery = Reopen();
        await Assert.ThrowsAsync<LibraryConflictException>(() => reopenedRecovery.ReadGalleryAsync(rootId, null));
        Assert.NotNull(blockedBy);
        blockedBy.Verify();
        File.Delete(blockedBy.Path);
        Assert.Equal(originals.Order(), (await reopenedRecovery.ReadGalleryAsync(rootId, null)).Select(row => row.Path).Order());
        Assert.False(reopenedRecovery.ReplayStoragePending);
        Assert.Empty(Retained());
        foreach (var original in stamps) original.Verify();

        // A publish callback can observe the renames before committing, just
        // as an external writer can reoccupy an original's now-vacant path.
        group = Assert.Single(await service.FindAsync(originals, default));
        MediaSource? reoccupied = null;
        var changedPlacement = await Assert.ThrowsAsync<LibraryConflictException>(() =>
            service.CombineRecordedAsync(group, null, settings, 60, commit =>
            {
                File.Copy(master, originals[1]);
                reoccupied = MediaSource.Capture(originals[1]);
                commit();
            }, default));
        Assert.Contains("recovery", changedPlacement.Message);
        Assert.True(index.ReplayStoragePending);
        Assert.Empty(Combined());
        reoccupied!.Verify();
        File.Delete(reoccupied.Path);
        Assert.Equal(originals.Order(), (await Reopen().ReadGalleryAsync(rootId, null)).Select(row => row.Path).Order());
        Assert.False(index.ReplayStoragePending);
        foreach (var original in stamps) original.Verify();

        // A changed original identity is rejected before any output is written.
        group = Assert.Single(await service.FindAsync(originals, default));
        File.SetLastWriteTimeUtc(originals[^1], File.GetLastWriteTimeUtc(originals[^1]).AddSeconds(1));
        await Assert.ThrowsAsync<LibraryConflictException>(() => service.CombineAsync(group, settings, 60, default));
        Assert.Empty(Combined());
        File.SetLastWriteTimeUtc(originals[^1], new DateTime(stamps[^1].Stamp.Modified, DateTimeKind.Utc));
        await index.ReconcileAsync(rootId);

        // Repeated combine after Undo preserves both exact originals and prior outputs.
        var retiredResults = new List<FileStamp>();
        for (int round = 0; round < 2; round++)
        {
            service = new ReplayOverlapService(index, catalog);
            group = Assert.Single(await service.FindAsync(originals, default));
            var id = await service.CombineAsync(group, settings, 60, default);
            index = Reopen();
            var combined = Assert.Single(await index.ReadGalleryAsync(rootId, null));
            Assert.Equal(id, combined.Details.IndexId);
            if (changeDestination && round == 0)
            {
                var visited = new List<string>();
                var allowed = GalleryReadScope.ForSettings(settings);
                var visible = Assert.Single(await index.ReadGalleryAsync(null, null,
                    readScope: allowed, beforeUnionVerification: visited.Add));
                Assert.Equal(id, visible.Details.IndexId);
                Assert.NotEmpty(visited);
                Assert.Single(await index.ReadCombinedSummariesAsync(default, allowed));
                var hash = SHA256.HashData(File.ReadAllBytes(combined.Path));
                settings.AdditionalClipSources = [];
                visited.Clear();
                var denied = GalleryReadScope.ForSettings(settings);
                using (var locked = new FileStream(combined.Path, FileMode.Open, FileAccess.Read, FileShare.None))
                {
                    Assert.Empty(await Reopen().ReadGalleryAsync(null, null,
                        readScope: denied, beforeUnionVerification: visited.Add));
                    Assert.Empty(visited);
                    Assert.Empty(await Reopen().ReadCombinedSummariesAsync(default, denied));
                }
                Assert.Equal(hash, SHA256.HashData(File.ReadAllBytes(combined.Path)));
                settings.AdditionalClipSources = [root];
                settings.LibraryExclusions = ["Fixture"];
                visited.Clear();
                var excluded = GalleryReadScope.ForSettings(settings);
                Assert.Empty(await Reopen().ReadGalleryAsync(null, null,
                    readScope: excluded, beforeUnionVerification: visited.Add));
                Assert.Empty(visited);
                Assert.Empty(await Reopen().ReadCombinedSummariesAsync(default, excluded));
                settings.LibraryExclusions = [];
                Assert.Equal(id, Assert.Single(await Reopen().ReadGalleryAsync(null, null,
                    readScope: GalleryReadScope.ForSettings(settings))).Details.IndexId);
            }
            Assert.Equal([combined.Path], PublicMedia());
            Assert.Equal([combined.Path], ClipLibrary.Scan(root).Select(clip => clip.Path));
            await Assert.ThrowsAsync<ArgumentException>(() => index.RegisterRootAsync(storage));
            Assert.NotNull(ManagedLibraryArea.Open(root, ManagedLibraryArea.PreferredName));
            Assert.False(Directory.Exists(Path.Combine(root, ReplayStorageJournal.Folder)));
            Assert.Equal(originals.Length, Retained().Length);
            for (int i = 0; i < stamps.Length; i++)
            {
                var retained = Assert.Single(Retained(), path => MediaSource.Capture(path).Stamp == stamps[i].Stamp);
                Assert.Equal(hashes[i], SHA256.HashData(File.ReadAllBytes(retained)));
            }
            Assert.Contains("Edited after find", combined.Details.Tags);
            if (round == 0)
            {
                // The recorder-style publisher cannot reuse the names still
                // reserved by proofs, even though Explorer no longer sees them.
                string next = Save("replay", 4_043_000, 8_043_000);
                Assert.DoesNotContain(next, originals);
                Assert.Contains(next, catalog.ReadStandardUnionSources([next], default).Keys);
                File.Delete(next);
            }
            var info = await MediaInfo.ProbeAsync(combined.Path);
            Assert.Equal(new[] { "QuickClip Full Mix", "Game", "Chat", "Mic" }, info.Audio.Select(a => a.Title));
            await MatchDecodedAsync(master, combined.Path, group.LastUs);
            var resultStamp = MediaSource.Capture(combined.Path).Stamp;
            var draft = new ClipEditDraft(1, 3, 2, false, [], null);
            await index.SaveEditDraftAsync(combined.Path, resultStamp, null, draft);
            await Assert.ThrowsAsync<LibraryConflictException>(() => index.UndoReplayUnionAsync(settings, default));
            await index.SaveEditDraftAsync(combined.Path, resultStamp, draft.Serialize(), null);
            // A different occupant must survive refusal and cannot inherit the old clip ID.
            File.Copy(master, originals[1]);
            var foreign = MediaSource.Capture(originals[1]);
            await Assert.ThrowsAsync<LibraryConflictException>(() => index.UndoReplayUnionAsync(settings, default));
            foreign.Verify();
            Assert.Equal(originals.Length, Retained().Length);
            File.Delete(foreign.Path);
            // A path-only lease on a vacant restore target still owns that path.
            using (Assert.IsAssignableFrom<IDisposable>(MediaOwnership.Current.TryAcquirePlayback(
                new MediaSource(originals[1], default), Guid.NewGuid())))
            {
                await Assert.ThrowsAsync<LibraryConflictException>(() => index.UndoReplayUnionAsync(settings, default));
                Assert.Equal([combined.Path], PublicMedia());
            }
            Assert.True(await index.UndoReplayUnionAsync(settings, default));
            Assert.False(File.Exists(combined.Path));
            Assert.Equal(originals.Order(), PublicMedia());
            Assert.Equal(originals.Order(), (await index.ReadGalleryAsync(rootId, null)).Select(row => row.Path).Order());
            await index.ReconcileAsync(rootId);
            Assert.Equal(originals.Order(), (await index.ReadGalleryAsync(rootId, null)).Select(row => row.Path).Order());
            retiredResults.Add(resultStamp);
        }
        Assert.Empty(Combined());
        Assert.Empty(Retained());
        Assert.True(retiredResults.ToHashSet().SetEquals(
            Directory.GetFiles(storage, "*.mp4").Select(path => MediaSource.Capture(path).Stamp)));
        foreach (var original in stamps) original.Verify();
        if (changeDestination) Assert.Empty(Directory.EnumerateFileSystemEntries(settings.ClipsFolder));
    }

    [Fact]
    public async Task Replay_storage_retries_locked_abandoned_pack_and_preserves_foreign_destination()
    {
        string root = Directory.CreateDirectory(media.Out("journal-retry")).FullName;
        var (master, _) = await GenerateAsync("journal-retry-master", audio: true);
        string originalPath = Path.Combine(root, "original.mkv");
        File.Copy(master, originalPath);
        var original = MediaSource.Capture(originalPath);
        string storage = ReplayStorageJournal.PrepareDirectory(root);
        string scratchPath = ClipNaming.ReserveStagingPath(storage, ".mp4");
        File.Copy(master, scratchPath, overwrite: true);
        var scratch = MediaSource.Capture(scratchPath);
        string outputPath = Path.Combine(root, "Combined replay.mp4");
        File.Copy(master, outputPath);
        var foreign = MediaSource.Capture(outputPath);
        string databasePath = media.Out("journal-retry.sqlite3");
        var journal = new ReplayStorageJournal(new LibraryDatabase(databasePath));
        string retained = ReplayStorageJournal.Allocate(root, originalPath);
        var intent = new ReplayStorageJournal.Intent(Guid.NewGuid(), true,
            [new(root, original, retained), new(root, scratch, outputPath)]);
        Assert.Throws<IOException>(() => journal.Apply(intent, default));
        Assert.True(journal.Pending);
        Assert.False(File.Exists(originalPath));

        using (scratch.OpenVerified())
        {
            Assert.Throws<IOException>(() => journal.RecoverIfPending());
            Assert.True(journal.Pending);
            original.Verify();
            foreign.Verify();
            scratch.Verify();
        }
        var reopened = new ReplayStorageJournal(new LibraryDatabase(databasePath));
        // Simulate interruption after cleanup but before receipt retirement.
        Assert.True(LibraryFiles.TryDeleteVerified(scratch.Path, scratch.Stamp, requireSingleLink: true));
        reopened.RecoverIfPending();
        Assert.False(reopened.Pending);
        Assert.Empty(Directory.GetFiles(storage));
        original.Verify();
        foreign.Verify();
    }

    [Fact]
    public async Task Independent_snapshot_starts_at_the_first_keyframe_in_a_nonaligned_epoch()
    {
        string root = Directory.CreateDirectory(media.Out("independent-epoch")).FullName;
        string directory = Directory.CreateDirectory(Path.Combine(root, "Fixture")).FullName;
        var catalog = new ReplaySegmentCatalog(media.Out("independent-epoch.sqlite3"));
        var (master, _) = await GenerateAsync("independent-epoch-master", audio: true);
        const long switchUs = 2_013_000;
        string staged = ClipNaming.ReserveStagingPath(directory, ".mkv");
        var span = Snapshot(master, staged, switchUs, 5_023_000, switchUs: switchUs);
        Assert.Equal(3_000_000, span.First);
        var receipt = new ReplaySaveReceipt(staged, "Fixture", Guid.NewGuid(), 15, null, TimeSpan.Zero,
            TimeSpan.FromTicks(span.First * 10), TimeSpan.FromTicks(span.Last * 10), 17, 17,
            DateTimeOffset.UnixEpoch.AddTicks(span.First * 10), []) { VideoOutput = new(96, 64, 30) };
        Assert.Throws<IOException>(() =>
            StandardReplayPublication.Publish(receipt, directory, "Revoked", () => false, new object(), catalog,
                FixtureProofOwnership(staged)));
        Assert.Empty(Directory.EnumerateFiles(directory, "Revoked*"));
        span = Snapshot(master, staged, switchUs, 5_023_000, switchUs: switchUs);
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        Assert.Throws<OperationCanceledException>(() =>
            StandardReplayPublication.Publish(receipt, directory, "Cancelled", () =>
            {
                cancelled.Token.ThrowIfCancellationRequested();
                return true;
            }, new object(), catalog, FixtureProofOwnership(staged)));
        Assert.Empty(Directory.EnumerateFiles(directory, "Cancelled*"));

        span = Snapshot(master, staged, switchUs, 5_023_000, switchUs: switchUs);
        string visible = StandardReplayPublication.Publish(receipt, directory, "After handoff", () => true, new object(), catalog,
            FixtureProofOwnership(staged));
        var source = catalog.ReadStandardUnionSources([visible], default)[visible];
        Assert.Equal(17, source.Packets.Source.FirstSourceId);
        Assert.Equal(span.First, source.Packets.Source.FirstUs);
        Assert.Equal(span.Last, source.LastFrameUs);
        Assert.Equal((await FrameHashesAsync(master))[90..151], await FrameHashesAsync(visible));

        // Registration refusal keeps the media but leaves no orphaned proof sidecar.
        Snapshot(master, staged, switchUs, 5_023_000, switchUs: switchUs);
        string unregistered = StandardReplayPublication.Publish(receipt with { VideoOutput = null }, directory,
            "Unregistered", () => true, new object(), catalog, FixtureProofOwnership(staged));
        Assert.True(File.Exists(unregistered));
        Assert.False(File.Exists(SharedReplayStore.ProofPath(unregistered)));
    }

    [Fact]
    public async Task Gallery_combines_three_clips_with_exact_frames_and_PCM_and_Undo_restores_original_IDs()
    {
        var root = Directory.CreateDirectory(media.Out("union-gallery")).FullName;
        string game = Path.Combine(root, "Fixture");
        string database = media.Out("union-library.sqlite3");
        var catalog = new ReplaySegmentCatalog(media.Out("union-sources.sqlite3"));
        var store = new SharedReplayStore(root, catalog);
        var (master, endUs) = await GenerateAsync("union-master", audio: true);
        var session = Guid.NewGuid();
        var settings = new AppSettings { ClipsFolder = root };
        var gate = new object();
        SharedReplayStore.Result Save(string name, long startUs, long lastUs) => store.Save(session, 17, startUs, lastUs,
            game, name, DateTimeOffset.UnixEpoch.AddTicks(startUs * 10), "Fixture", (path, interval) =>
            {
                var span = Snapshot(master, path, interval.FirstUs, interval.LastUs);
                return new(path, "Fixture", session, 6, null, TimeSpan.Zero, TimeSpan.FromTicks(span.First * 10),
                    TimeSpan.FromTicks(span.Last * 10), 17, 17, null, []) { VideoOutput = new(96, 64, 30) };
            }, () => true, gate);
        var a = Save("first", 0, 4_000_000);
        var b = Save("second", 2_000_000, 6_000_000);
        var c = Save("third", 4_000_000, endUs);
        var contained = Save("contained", 2_000_000, 3_000_000);
        var files = new[] { a.Path, b.Path, c.Path, contained.Path };
        var originals = files.Select(MediaSource.Capture).ToArray();
        var index = new LibraryIndex(database);
        var rootId = await index.RegisterRootAsync(root);
        await index.ReconcileAsync(rootId);
        var originalRows = (await index.ReadGalleryAsync(rootId, null)).ToDictionary(row => row.Path);

        // A copied manifest can remain in an included root while its actual
        // packet media and proof are still owned by a removed root.
        string copiedRoot = Directory.CreateDirectory(media.Out("union-copied-manifests")).FullName;
        string[] copies = [Path.Combine(copiedRoot, "first.qclip"), Path.Combine(copiedRoot, "second.qclip")];
        File.Copy(a.Path, copies[0]); File.Copy(b.Path, copies[1]);
        var copiedSettings = new AppSettings { ClipsFolder = copiedRoot, AdditionalClipSources = [root], EnableLibraryIndex = true };
        var copiedIndex = new LibraryIndex(media.Out("union-copied-index.sqlite3"),
            galleryReadScope: () => GalleryReadScope.ForSettings(copiedSettings, () => copiedSettings));
        var copiedId = await copiedIndex.RegisterRootAsync(copiedRoot);
        await copiedIndex.ReconcileAsync(copiedId);
        var copiedService = new ReplayOverlapService(copiedIndex, catalog);
        Assert.Single(await copiedService.FindAsync(copies, default));
        copiedSettings.AdditionalClipSources = [];
        Assert.Empty(await copiedService.FindAsync(copies, default));
        Assert.Empty(await copiedService.FindAsync(files, default));
        Assert.Equal(2, (await copiedIndex.ReadGalleryAsync(copiedId, null)).Count);
        copiedSettings.AdditionalClipSources = [root];
        Assert.Single(await copiedService.FindAsync(copies, default));

        var annotated = originalRows[b.Path];
        await index.SaveGalleryDetailsAsync(new(annotated.Path, annotated.Stamp, annotated.Details),
            annotated.Details with { Bookmarks = [new(1, "Keep me")], IsFavorite = true, Tags = ["Review"] }, default);
        var editDraft = new ClipEditDraft(1, 3, 2, false, [], null);
        await index.SaveEditDraftAsync(b.Path, originals[1].Stamp, null, editDraft);

        var service = new ReplayOverlapService(index, catalog);
        var group = Assert.Single(await service.FindAsync(files, default));
        Assert.Equal(endUs, group.LastUs);
        Assert.Equal(4, group.Clips.Length);
        var playback = SharedReplayManifest.Read(a.Path).OpenMpvEdl(a.Path, settings);
        using (playback.Sources)
            await Assert.ThrowsAsync<LibraryConflictException>(() => service.CombineAsync(group, settings, 600, default));
        var id = await service.CombineAsync(group, settings, 600, default);
        foreach (var file in originals) file.Verify();
        var combined = Assert.Single(await index.ReadGalleryAsync(rootId, null));
        Assert.Equal(id, combined.Details.IndexId);
        Assert.True(combined.Details.IsFavorite);
        Assert.Equal("Review", Assert.Single(combined.Details.Tags));
        Assert.Equal(3, Assert.Single(combined.Details.Bookmarks).Seconds);
        Assert.Equal(endUs / 1_000_000d, combined.Duration!.Value, 6);
        string packed = Assert.Single(SharedReplayManifest.Read(combined.Path).ResolveSources(combined.Path, settings)).Path;
        Assert.EndsWith(".mp4", packed, StringComparison.OrdinalIgnoreCase);
        await MatchDecodedAsync(master, packed, endUs);

        // If the result becomes unavailable outside Muninn, visibility
        // falls back to the original clips without moving either set of files.
        string parked = packed + ".parked";
        File.Move(packed, parked);
        Assert.Equal(4, (await index.ReadGalleryAsync(rootId, null)).Count);
        File.Move(parked, packed);

        // A fresh reader and reindex retain the same visibility and durable undo.
        index = new LibraryIndex(database);
        await index.ReconcileAsync(rootId);
        Assert.Equal(id, Assert.Single(await index.ReadGalleryAsync(rootId, null)).Details.IndexId);
        var combinedPlayback = SharedReplayManifest.Read(combined.Path).OpenMpvEdl(combined.Path, settings);
        using (combinedPlayback.Sources)
            await Assert.ThrowsAsync<LibraryConflictException>(() => index.UndoReplayUnionAsync(settings, default));
        Assert.Equal(id, Assert.Single(await index.ReadGalleryAsync(rootId, null)).Details.IndexId);
        // An edit draft on the visible result protects it from being hidden by Undo.
        var resultStamp = MediaSource.Capture(combined.Path).Stamp;
        await index.SaveEditDraftAsync(combined.Path, resultStamp, null, editDraft);
        await Assert.ThrowsAsync<LibraryConflictException>(() => index.UndoReplayUnionAsync(settings, default));
        Assert.Equal(id, Assert.Single(await index.ReadGalleryAsync(rootId, null)).Details.IndexId);
        await index.SaveEditDraftAsync(combined.Path, resultStamp, editDraft.Serialize(), null);
        Assert.True(await index.UndoReplayUnionAsync(settings, default));
        await index.ReconcileAsync(rootId);
        var restored = await index.ReadGalleryAsync(rootId, null);
        Assert.Equal(originalRows.Values.Select(row => row.Details.IndexId).Order(),
            restored.Select(row => row.Details.IndexId).Order());
        Assert.Equal(1, Assert.Single(restored.Single(row => row.Path == b.Path).Details.Bookmarks).Seconds);
        Assert.Equal(editDraft.Serialize(), (await index.ReadEditDraftAsync(b.Path, originals[1].Stamp))?.Payload);
        Assert.True(File.Exists(combined.Path) && File.Exists(packed));
        Assert.False(await index.UndoReplayUnionAsync(settings, default));

        // A single physical AAC source still needs its saved decoder history.
        var oneSource = Assert.Single(await service.FindAsync([a.Path, contained.Path], default));
        await service.CombineAsync(oneSource, settings, 600, default);
        var sharedResult = (await index.ReadGalleryAsync(rootId, null))
            .Single(row => SharedReplayManifest.IsCombinedPath(row.Path));
        Assert.EndsWith(".mp4", SharedReplayManifest.Read(sharedResult.Path).VerifiedPaths(root).Single());
        Assert.True(await index.UndoReplayUnionAsync(settings, default));

        // Failure after file publication rolls back the catalog. Reindex must
        // not surface the orphan or link it to any original clip.
        group = Assert.Single(await service.FindAsync(files, default));
        string orphanPath = Path.Combine(game, SharedReplayManifest.CombinedPrefix + Guid.NewGuid().ToString("N") + ".qclip");
        File.Copy(combined.Path, orphanPath);
        await Assert.ThrowsAsync<IOException>(() => index.PublishReplayUnionAsync(group,
            SharedReplayManifest.Read(orphanPath), MediaSource.Capture(orphanPath), MediaSource.Capture(packed),
            default, () => throw new IOException("Simulated exit before SQLite commit.")));
        index = new LibraryIndex(database);
        await index.ReconcileAsync(rootId);
        Assert.Equal(4, (await index.ReadGalleryAsync(rootId, null)).Count);
        Assert.Empty(await index.ReadGalleryAsync(rootId, orphanPath));
        foreach (var file in originals) file.Verify();

        // Missing proof and unregistered lookalikes cannot enter the group.
        string forged = (a.Manifest with { Id = Guid.NewGuid() }).Publish(game, "unregistered");
        string invalid = Path.Combine(game, "invalid.qclip");
        File.WriteAllText(invalid, "{}");
        File.Delete(a.Path);
        await index.ReconcileAsync(rootId);
        Assert.DoesNotContain((await service.FindAsync(files.Append(forged).Append(invalid), default)).SelectMany(g => g.Clips),
            clip => clip.Media.Path == a.Path || clip.Media.Path == forged || clip.Media.Path == invalid);
        File.Delete(SharedReplayStore.ProofPath(a.Manifest.VerifiedPaths(root).Single()));
        Assert.Empty(await service.FindAsync(files, default));
        var next = Save("later separate", 5_000_000, endUs);
        Assert.True(File.Exists(next.Path));
        Assert.False(next.Manifest.IsCombined);
        // Trash retains only the manifest; shared pool media is never renamed or discarded.
        var pool=next.Manifest.VerifiedPaths(root).Select(MediaSource.Capture).ToArray();
        await index.ReconcileAsync(rootId);
        var nextRow=Assert.Single(await index.ReadGalleryAsync(rootId,next.Path));
        var journal=new NativeTrashJournal(Path.Combine(root,"trash-journal"),_=>root);
        var receipt=await journal.MoveAsync(Guid.NewGuid(),MediaSource.Capture(next.Path),nextRow.Details,_=>true,index.ValidateTrashAsync,default);
        Assert.False(File.Exists(next.Path));Assert.True(File.Exists(receipt.Retained));
        foreach(var media in pool)using(media.OpenVerified()){}
        await index.ReconcileAsync(rootId);
        await journal.RestoreAsync(receipt.Id,_=>true,index.RebindTrashRestoreAsync,default);
        Assert.Equal(next.Manifest.Id,SharedReplayManifest.Read(next.Path).Id);
        Assert.Equal(nextRow.Details.IndexId,Assert.Single(await index.ReadGalleryAsync(rootId,next.Path)).Details.IndexId);
        foreach(var media in pool)using(media.OpenVerified()){}

    }

    [Theory]
    [InlineData(48, 1_600_000, 3_200_000, 4_800_000, 6_400_000)]
    [InlineData(48, 3_200_000, 4_800_000, 6_400_000, 8_000_000)]
    [InlineData(30, 1_000_000, 2_000_000, 3_000_000, 4_000_000)]
    [InlineData(30, 2_000_000, 3_000_000, 4_000_000, 5_000_000)]
    [InlineData(31, 1_033_333, 2_066_666, 3_100_000, 4_133_333)]
    public async Task Mid_session_union_matches_uninterrupted_decode(int gop, long start, long secondStart, long firstEnd, long end)
    {
        string name = $"mid-{start}";
        var (master, _) = await GenerateAsync(name, audio: true, gop: gop, stereoNoise: true);
        string[] clips = [media.Out($"{name}-first.mkv"), media.Out($"{name}-second.mkv")];
        Assert.Equal((start, firstEnd), Snapshot(master, clips[0], start, firstEnd));
        Assert.Equal((secondStart, end), Snapshot(master, clips[1], secondStart, end));
        string[] proofs = clips.Select(SharedReplayStore.ProofPath).ToArray();
        var originals = clips.Concat(proofs).Select(MediaSource.Capture).ToArray();
        var originalHashes = originals.Select(original => SHA256.HashData(File.ReadAllBytes(original.Path))).ToArray();
        string output = media.Out($"{name}-union.mp4");
        Assert.Equal(start, ReplayOverlapService.VerifyOrPack(clips, proofs, 17, start, end, output, default));
        await MatchDecodedAsync(master, output, end, start, channels: 2);
        await MatchPacketsAsync(master, output, start, end);

        string switched = media.Out($"{name}-switch.mkv");
        Snapshot(master, switched, secondStart, end, epoch: 18);
        var error = Assert.Throws<ExportException>(() => ReplayOverlapService.VerifyOrPack([clips[0], switched],
            [proofs[0], SharedReplayStore.ProofPath(switched)], 17, start, end, media.Out("mid-rejected.mp4"), default));
        Assert.Contains("source changed", error.Message);
        for (int i = 0; i < originals.Length; i++)
        {
            originals[i].Verify();
            Assert.Equal(originalHashes[i], SHA256.HashData(await File.ReadAllBytesAsync(originals[i].Path)));
        }
    }

    // Owner case: five warm-up saves from the session start end at successive
    // instants, then a later save overlaps only the last of them. Each save's
    // final AAC frame was still in the encoder, as in a real capture.
    [Theory]
    [InlineData("nested-desktop", new[] { "Desktop" })]
    [InlineData("nested-hybrid", null)]
    public async Task Nested_warmup_saves_and_a_later_overlap_union_with_pending_audio_tails(string name, string[]? roles)
    {
        roles ??= HybridRoles;
        var (master, _) = await GenerateAsync(name, audio: true, roles: roles);
        long[] ends = [1_000_000, 2_000_000, 3_000_000, 4_000_000, 5_600_000];
        var clips = ends.Select((end, i) => media.Out($"{name}-{i}.mkv")).ToList();
        for (int i = 0; i < ends.Length; i++) Snapshot(master, clips[i], 0, ends[i], audioEndUs: ends[i]);
        clips.Add(media.Out($"{name}-late.mkv"));
        Assert.Equal((4_000_000, 8_500_000), Snapshot(master, clips[^1], 4_000_000, 8_500_000, audioEndUs: 8_500_000));
        var proofs = clips.Select(SharedReplayStore.ProofPath).ToArray();
        var originals = clips.Concat(proofs).Select(MediaSource.Capture).ToArray();
        var hashes = originals.Select(original => SHA256.HashData(File.ReadAllBytes(original.Path))).ToArray();

        string output = media.Out($"{name}-union.mp4");
        Assert.Equal(0, ReplayOverlapService.VerifyOrPack([.. clips], proofs, 17, 0, 8_500_000, output, default));
        await MatchDecodedAsync(master, output, 8_500_000, titles: roles, pendingAudio: true);
        await MatchPacketsAsync(master, output, 0, 8_500_000, pendingAudio: true);

        // Disjoint saves still leave a gap; a shortfall of a whole frame is missing audio.
        var gap = Assert.Throws<ExportException>(() => ReplayOverlapService.VerifyOrPack([clips[0], clips[^1]],
            [proofs[0], proofs[^1]], 17, 0, 8_500_000, media.Out($"{name}-gap.mp4"), default));
        Assert.Equal("Original audio sample timeline is discontinuous. The MKV is preserved.", gap.Message);
        string shortClip = media.Out($"{name}-short.mkv");
        Snapshot(master, shortClip, 4_000_000, 8_500_000, audioEndUs: 8_500_000 - 21_334);
        var shortfall = Assert.Throws<ExportException>(() => ReplayOverlapService.VerifyOrPack([.. clips[..^1], shortClip],
            [.. proofs[..^1], SharedReplayStore.ProofPath(shortClip)], 17, 0, 8_500_000, media.Out($"{name}-short.mp4"), default));
        Assert.Contains("does not cover the selected end", shortfall.Message);
        for (int i = 0; i < originals.Length; i++)
        {
            originals[i].Verify();
            Assert.Equal(hashes[i], SHA256.HashData(await File.ReadAllBytesAsync(originals[i].Path)));
        }
    }

    // Owner case: two full-buffer saves about a second apart from one desktop or
    // Discord session, each with a single non-default stem, combine and undo.
    [Theory]
    [InlineData("stagger-desktop", new[] { "Desktop" })]
    [InlineData("stagger-discord", new[] { "Discord" })]
    [InlineData("stagger-hybrid", null)]
    public async Task Staggered_full_buffer_saves_combine_with_single_stem_identity_and_undo(string name, string[]? roles)
    {
        roles ??= HybridRoles;
        string root = Directory.CreateDirectory(media.Out($"{name}-gallery")).FullName;
        string directory = Directory.CreateDirectory(Path.Combine(root, "Fixture")).FullName;
        var catalog = new ReplaySegmentCatalog(media.Out($"{name}-sources.sqlite3"));
        var (master, _) = await GenerateAsync(name, audio: true, roles: roles);
        var session = Guid.NewGuid();
        var gate = new object();
        string Save(long first, long last)
        {
            string path = ClipNaming.ReserveStagingPath(directory, ".mkv");
            var span = Snapshot(master, path, first, last, audioEndUs: last);
            var receipt = new ReplaySaveReceipt(path, "Fixture", session, 15, null, TimeSpan.Zero,
                TimeSpan.FromTicks(span.First * 10), TimeSpan.FromTicks(span.Last * 10), 17, 17,
                DateTimeOffset.UnixEpoch.AddTicks(span.First * 10), []) { VideoOutput = new(96, 64, 30) };
            string published = StandardReplayPublication.Publish(receipt, directory, "replay", () => true, gate, catalog,
                FixtureProofOwnership(receipt.Path));
            ClipDetailsStore.Write(published, new(receipt.CapturedAt!.Value, receipt.Game) { RecordingSessionId = session });
            return published;
        }

        string[] originals = [Save(1_000_000, 7_000_000), Save(2_000_000, 8_500_000)];
        var stamps = originals.SelectMany(path => new[] { path, SharedReplayStore.ProofPath(path) })
            .Select(MediaSource.Capture).ToArray();
        var index = new LibraryIndex(media.Out($"{name}-library.sqlite3"),
            Path.Combine(AppProfile.LocalDirectory, "clip-details"));
        var settings = new AppSettings { ClipsFolder = root };
        var rootId = await index.RegisterRootAsync(root);
        await index.ReconcileAsync(rootId);
        var service = new ReplayOverlapService(index, catalog);
        for (int round = 0; round < 2; round++)
        {
            var group = Assert.Single(await service.FindAsync(originals, default));
            Assert.Equal((1_000_000, 8_500_000), (group.FirstUs, group.LastUs));
            var id = await service.CombineAsync(group, settings, 60, default);
            var combined = Assert.Single(await index.ReadGalleryAsync(rootId, null));
            Assert.Equal(id, combined.Details.IndexId);
            await MatchDecodedAsync(master, combined.Path, group.LastUs, group.FirstUs, titles: roles, pendingAudio: true);
            Assert.True(await index.UndoReplayUnionAsync(settings, default));
            await index.ReconcileAsync(rootId);
            Assert.Equal(originals.Order(), (await index.ReadGalleryAsync(rootId, null)).Select(row => row.Path).Order());
        }
        foreach (var original in stamps) original.Verify();
    }

    [Fact]
    public async Task Decoder_history_stays_inside_the_active_source_after_a_switch()
    {
        var (master, _) = await GenerateAsync("source-handoff", audio: true);
        var first = media.Out("handoff-first.mkv");
        var next = media.Out("handoff-next.mkv");
        const long switchUs = 2_000_000;
        Snapshot(master, first, switchUs, 4_000_000, switchUs: switchUs);
        Snapshot(master, next, 3_000_000, 5_000_000, switchUs: switchUs);
        var proofs = new[] { first, next }.Select(SharedReplayStore.ProofPath).ToArray();
        var error = Assert.Throws<ExportException>(() => ReplayOverlapService.VerifyOrPack([first, next], proofs,
            17, switchUs, 5_000_000, media.Out("handoff-rejected.mp4"), default));
        Assert.Contains("lacks decoder history", error.Message);

        var later = media.Out("handoff-later.mkv");
        Snapshot(master, later, 4_000_000, 6_000_000, switchUs: switchUs);
        string output = media.Out("handoff-joined.mp4");
        Assert.Equal(3_000_000, ReplayOverlapService.VerifyOrPack([next, later],
            [proofs[1], SharedReplayStore.ProofPath(later)], 17, 3_000_000, 6_000_000, output, default));
        await MatchDecodedAsync(master, output, 6_000_000, 3_000_000);
    }

    [Theory]
    [InlineData(1_000_000, 1_200_000_000L, true)]
    [InlineData(3_084_750, 3_600_000_000L, false)]
    public async Task Source_packet_budget_rejects_without_truncating(int packetCount, long durationUs, bool overlap)
    {
        var (master, _) = await GenerateAsync("budget-master", audio: false);
        string original = media.Out("budget-original.mkv");
        Snapshot(master, original, 0, 1_000_000);
        string proof = media.Out("budget-oversize.proof");
        // The count is at byte 36 in the fixed 40-byte native proof header.
        // Budget checks must reject the declaration before reading the payload.
        byte[] header = (await File.ReadAllBytesAsync(SharedReplayStore.ProofPath(original)))[..40];
        BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(36), packetCount);
        await File.WriteAllBytesAsync(proof, header);
        string destination = media.Out("budget-result.mp4");
        var error = Assert.Throws<ExportException>(() => ReplayOverlapService.VerifyOrPack(
            overlap ? [original, original] : [original],
            overlap ? [SharedReplayStore.ProofPath(original), proof] : [proof],
            17, 0, durationUs, destination, default));
        Assert.Contains("1,000,000 source packet limit (including overlap)", error.Message);
        Assert.False(File.Exists(destination));
    }

    [Fact]
    public async Task Same_epoch_with_incompatible_codec_configuration_is_rejected()
    {
        var (a, endUs) = await GenerateAsync("high-profile", audio: true);
        var (b, _) = await GenerateAsync("baseline-profile", audio: true, "baseline");
        var sources = new[] { media.Out("high-profile.mkv"), media.Out("baseline-profile.mkv") };
        Snapshot(a, sources[0], 0, 4_000_000);
        Snapshot(b, sources[1], 2_000_000, endUs);
        var error = Assert.Throws<ExportException>(() => ReplayOverlapService.VerifyOrPack(sources,
            sources.Select(SharedReplayStore.ProofPath).ToArray(), 17, 0, endUs, media.Out("mismatch.mp4"), default));
        Assert.Contains("configuration", error.Message);
    }

    [Fact]
    public async Task Full_mix_and_all_sixteen_endpoint_tracks_survive_native_union()
    {
        var (master, endUs) = await GenerateAsync("all-endpoints", audio: true, audioTracks: 17);
        var sources = new[] { media.Out("endpoint-first.mkv"), media.Out("endpoint-second.mkv") };
        Snapshot(master, sources[0], 0, 5_000_000);
        Snapshot(master, sources[1], 4_000_000, endUs);
        string result = media.Out("all-endpoints-union.mp4");
        ReplayOverlapService.VerifyOrPack(sources, sources.Select(SharedReplayStore.ProofPath).ToArray(),
            17, 0, endUs, result, default);
        var info = await MediaInfo.ProbeAsync(result);
        Assert.Equal(17, info.Audio.Count);
        Assert.Equal("QuickClip Full Mix", info.Audio[0].Title);
        Assert.Equal("Endpoint 16", info.Audio[^1].Title);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Standalone_original_proof_preserves_recorded_video_stall_but_union_and_incomplete_proofs_refuse(bool audio)
    {
        string name=audio?"stall-audio":"stall-video";
        string master=media.Out(name+"-master.mp4");
        var args=new List<string>{"-f","lavfi","-i","testsrc2=size=96x64:rate=30:duration=3"};
        if(audio)args.AddRange(["-f","lavfi","-i","sine=frequency=439:sample_rate=48000:duration=3"]);
        args.AddRange(["-map","0:v","-vf","select=not(between(t\\,0.9\\,1.5))","-fps_mode","vfr",
            "-c:v","libx264","-g","30","-sc_threshold","0","-bf","0","-threads","2","-video_track_timescale","30"]);
        if(audio)args.AddRange(["-map","1:a","-c:a","aac","-aac_pns","0","-metadata:s:a:0","handler_name=Desktop"]);
        args.Add(master);await MediaFixture.Run(args.ToArray());
        string source=media.Out(name+".mkv");var span=Snapshot(master,source,0,2_966_667);
        string proof=SharedReplayStore.ProofPath(source);
        string originalHash=Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(source)));
        byte[] proofBytes=File.ReadAllBytes(proof);
        string proofHash=Convert.ToHexString(SHA256.HashData(proofBytes));
        var union=Assert.Throws<ExportException>(()=>ReplayOverlapService.VerifyOrPack([source],[proof],17,
            span.First,span.Last,media.Out(name+"-union.mp4"),default));
        Assert.Contains("video timeline has a gap",union.Message);
        string packed=media.Out(name+"-standalone.mp4");
        Assert.Equal(span.First,ReplayOverlapService.VerifyCompleteOriginalForRemux(source,proof,17,
            span.First,span.Last,packed,default));
        // The dedicated native path validates exact packet timestamps and
        // payloads in the packed MP4. Also compare decoded video to the master.
        Assert.Equal(await FrameHashesAsync(master),await FrameHashesAsync(packed));
        Assert.Throws<ExportException>(()=>ReplayOverlapService.VerifyCompleteOriginalForRemux(source,proof,17,
            span.First,span.Last-1,media.Out(name+"-partial.mp4"),default));
        int streams=BinaryPrimitives.ReadInt32LittleEndian(proofBytes.AsSpan(32));
        int packets=BinaryPrimitives.ReadInt32LittleEndian(proofBytes.AsSpan(36));
        int ordinal=0;
        for(int i=0;i<packets;i++)
        {
            int at=40+8*streams+64*i;
            if(BinaryPrimitives.ReadInt32LittleEndian(proofBytes.AsSpan(at+40))!=0)continue;
            if(++ordinal!=2)continue;
            long sequence=BinaryPrimitives.ReadInt64LittleEndian(proofBytes.AsSpan(at+8));
            BinaryPrimitives.WriteInt64LittleEndian(proofBytes.AsSpan(at+8),sequence+1);
            break;
        }
        Assert.Equal(2,ordinal);
        string invalid=media.Out(name+"-invalid-proof.bin");File.WriteAllBytes(invalid,proofBytes);
        var missing=Assert.Throws<ExportException>(()=>ReplayOverlapService.VerifyCompleteOriginalForRemux(source,invalid,17,
            span.First,span.Last,media.Out(name+"-missing.mp4"),default));
        Assert.Contains("Video packet sequence is discontinuous",missing.Message);
        if(audio)
        {
            // An intact proof of an audio-short capture is not proof of full coverage.
            // Separately use the original complete proof against that same shortened
            // media to exercise missing original packet refusal.
            string shortSource=media.Out(name+"-short-audio.mkv");
            var shortSpan=Snapshot(master,shortSource,0,2_966_667,audioEndUs:1_900_000);
            Assert.Equal(span,shortSpan);
            string shortProof=SharedReplayStore.ProofPath(shortSource);
            var shortHash=SHA256.HashData(File.ReadAllBytes(shortSource));
            var shortProofHash=SHA256.HashData(File.ReadAllBytes(shortProof));
            // The audio ends early in both the media and its own proof. Whole-file
            // remux preserves that ending after checking every original packet.
            string shortPacked = media.Out(name + "-short-intact.mp4");
            Assert.Equal(span.First, ReplayOverlapService.VerifyCompleteOriginalForRemux(
                shortSource, shortProof, 17, span.First, span.Last, shortPacked, default));
            Assert.Equal(await FrameHashesAsync(shortSource), await FrameHashesAsync(shortPacked));
            var missingAudio=Assert.Throws<ExportException>(()=>ReplayOverlapService.VerifyCompleteOriginalForRemux(
                shortSource,proof,17,span.First,span.Last,media.Out(name+"-missing-audio-refused.mp4"),default));
            Assert.Contains("missing packets from the capture proof",missingAudio.Message);
            Assert.Equal(shortHash,SHA256.HashData(File.ReadAllBytes(shortSource)));
            Assert.Equal(shortProofHash,SHA256.HashData(File.ReadAllBytes(shortProof)));
        }
        Assert.Equal(originalHash,Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(source))));
        Assert.Equal(proofHash,Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(proof))));
    }

    [Fact]
    public async Task Dense_128_slice_native_union_matches_original_frame_order_and_rejects_gaps()
    {
        var (master, endUs) = await GenerateAsync("dense-master", audio: false);
        var paths = Enumerable.Range(0, 128).Select(i => media.Out($"dense-{i:D3}.mkv")).ToArray();
        for (int i = 0; i < paths.Length; i++)
        {
            long start = i * 2_300_000L;
            long end = i == paths.Length - 1 ? endUs : start + 2_400_000L;
            Snapshot(master, paths[i], start, end);
        }
        var proofs = paths.Select(SharedReplayStore.ProofPath).ToArray();
        string combined = media.Out("dense-result.mp4");
        ReplayOverlapService.VerifyOrPack(paths, proofs, 17, 0, endUs, combined, default);
        Assert.Equal(await FrameHashesAsync(master), await FrameHashesAsync(combined));
        var shorter = paths.Where((_, index) => index != 50).ToArray();
        Assert.Throws<ExportException>(() => ReplayOverlapService.VerifyOrPack(shorter,
            shorter.Select(SharedReplayStore.ProofPath).ToArray(), 17, 0, endUs, media.Out("dense-gap.mp4"), default));
        Assert.Throws<ExportException>(() => ReplayOverlapService.VerifyOrPack(paths, proofs, 18, 0, endUs,
            media.Out("dense-wrong-epoch.mp4"), default));
    }

    // Both exact names are supported readers, but they remain distinct proof
    // identities. Exercise real PacketRing snapshots and the native proof mux
    // from session start and a nonzero AAC sample origin, not metadata-only mocks.
    [Theory]
    [InlineData("Muninn Full Mix", 0L)]
    [InlineData("Muninn Full Mix", 1_600_000L)]
    [InlineData("QuickClip Full Mix", 0L)]
    [InlineData("QuickClip Full Mix", 1_600_000L)]
    public async Task Profile_marker_proof_union_preserves_exact_streams_and_originals(string marker, long start)
    {
        string name = $"marker-{marker.Split(' ')[0]}-{start}";
        string[] roles = [marker, "Game", "Chat", "Mic"];
        var (master, _) = await GenerateAsync(name, audio: true, gop: 48, stereoNoise: true, roles: roles);
        const long secondStart = 3_200_000, firstEnd = 4_800_000, end = 6_400_000;
        string[] clips = [media.Out(name + "-first.mkv"), media.Out(name + "-second.mkv")];
        Assert.Equal((start, firstEnd), Snapshot(master, clips[0], start, firstEnd));
        Assert.Equal((secondStart, end), Snapshot(master, clips[1], secondStart, end));
        string[] proofs = clips.Select(SharedReplayStore.ProofPath).ToArray();
        var originals = clips.Concat(proofs).Append(master).Select(MediaSource.Capture).ToArray();
        var hashes = originals.Select(source => SHA256.HashData(File.ReadAllBytes(source.Path))).ToArray();
        foreach (string clip in clips) await AssertHybridRolesAsync(clip, roles, matroska: true);

        string result = media.Out(name + "-union.mp4");
        Assert.Equal(start, ReplayOverlapService.VerifyOrPack(clips, proofs, 17, start, end, result, default));
        await AssertHybridRolesAsync(result, roles, matroska: false);
        await MatchDecodedAsync(master, result, end, start, channels: 2, titles: roles);
        var expected = await ReadExactPacketsAsync(master);
        var actual = await ReadExactPacketsAsync(result);
        Assert.Equal(expected.Keys.Order(), actual.Keys.Order());
        foreach (int stream in expected.Keys)
        {
            // ReadExactPacketsAsync normalizes to the exact original clock (30
            // ticks/s video; 48,000 ticks/s AAC). No floating-point comparison.
            long rate = stream == 0 ? 30 : 48_000;
            long origin = start * rate / 1_000_000;
            long first = stream == 0 ? origin : (origin / 1024 - 1) * 1024;
            long last = end * rate / 1_000_000;
            var selected = expected[stream].Where(p => p.Pts >= first && p.Pts <= last)
                .Select(p => p with { Pts = p.Pts - origin, Dts = p.Dts - origin }).ToArray();
            Assert.NotEmpty(selected);
            Assert.Equal(selected, actual[stream]);
        }
        AssertUnchanged(originals, hashes);
    }

    [Theory]
    [InlineData("QuickClip Full Mix", "Muninn Full Mix", "Game")]
    [InlineData("Muninn Full Mix", "QuickClip Full Mix", "Game")]
    [InlineData("Muninn Full Mix", "muninn Full Mix", "Game")]
    [InlineData("Muninn Full Mix", "Muninn Full Mix", "Renamed Game")]
    public async Task Profile_marker_proof_union_refuses_changed_track_identity_even_with_same_packets(
        string firstMarker, string secondMarker, string secondStem)
    {
        string name = $"marker-mismatch-{firstMarker}-{secondMarker}-{secondStem}".Replace(' ', '-');
        var (master, _) = await GenerateAsync(name, audio: true, roles: [firstMarker, "Game", "Chat", "Mic"]);
        string relabeled = media.Out(name + "-relabeled.mp4");
        // Change only names; no re-encode, trim, stream reorder or epoch change.
        await MediaFixture.Run(["-i", master, "-map", "0", "-c", "copy", "-video_track_timescale", "30",
            "-metadata:s:a:0", $"handler_name={secondMarker}",
            "-metadata:s:a:1", $"handler_name={secondStem}", relabeled]);
        var expected = await ReadExactPacketsAsync(master);
        var renamed = await ReadExactPacketsAsync(relabeled);
        Assert.Equal(expected.Keys.Order(), renamed.Keys.Order());
        foreach (int stream in expected.Keys) Assert.Equal(expected[stream], renamed[stream]);

        string[] clips = [media.Out(name + "-first.mkv"), media.Out(name + "-second.mkv")];
        Assert.Equal((0L, 4_000_000L), Snapshot(master, clips[0], 0, 4_000_000));
        Assert.Equal((2_000_000L, 6_000_000L), Snapshot(relabeled, clips[1], 2_000_000, 6_000_000));
        string[] proofs = clips.Select(SharedReplayStore.ProofPath).ToArray();
        var originals = clips.Concat(proofs).Concat([master, relabeled]).Select(MediaSource.Capture).ToArray();
        var hashes = originals.Select(source => SHA256.HashData(File.ReadAllBytes(source.Path))).ToArray();
        var first = await MediaInfo.ProbeAsync(clips[0]);
        var second = await MediaInfo.ProbeAsync(clips[1]);
        Assert.Equal(new[] { firstMarker, "Game", "Chat", "Mic" }, first.Audio.Select(a => a.Title));
        Assert.Equal(new[] { secondMarker, secondStem, "Chat", "Mic" }, second.Audio.Select(a => a.Title));
        Assert.NotNull(first.PlaybackMix);
        // Case variants are not composite roles even when Matroska chooses a
        // default track. The native union must reject title identity itself.
        Assert.Equal(secondMarker is "Muninn Full Mix" or "QuickClip Full Mix", second.PlaybackMix != null);
        string result = media.Out(name + "-refused.mp4");
        var error = Assert.Throws<ExportException>(() => ReplayOverlapService.VerifyOrPack(
            clips, proofs, 17, 0, 6_000_000, result, default));
        Assert.Contains("track identity changed", error.Message);
        // VerifyOrPack operates on an unpublished stage. The production caller
        // owns stage cleanup on failure; this fixture is not a publication test.
        AssertUnchanged(originals, hashes);
    }

    private static void AssertUnchanged(MediaSource[] originals, byte[][] hashes)
    {
        for (int i = 0; i < originals.Length; i++)
        {
            originals[i].Verify();
            Assert.Equal(hashes[i], SHA256.HashData(File.ReadAllBytes(originals[i].Path)));
        }
    }

    private static async Task AssertHybridRolesAsync(string path, string[] roles, bool matroska)
    {
        var info = await MediaInfo.ProbeAsync(path);
        Assert.Equal(5, info.StreamCount);
        Assert.Equal(roles, info.Audio.Select(a => a.Title));
        Assert.Equal(new[] { true, false, false, false }, info.Audio.Select(a => a.IsDefault));
        Assert.Same(info.Audio[0], info.PlaybackMix);
        Assert.Equal(roles[1..], info.EditableAudio.Select(a => a.Title));
        using var doc = JsonDocument.Parse(await WaveBContinuityFixture.RunAsync("ffprobe.exe", [
            "-v", "error", "-select_streams", "a", "-show_entries",
            "stream=index:stream_tags=title,handler_name:stream_disposition=default", "-of", "json", path]));
        var streams = doc.RootElement.GetProperty("streams").EnumerateArray().ToArray();
        Assert.Equal(4, streams.Length);
        for (int i = 0; i < streams.Length; i++)
        {
            Assert.Equal(i + 1, streams[i].GetProperty("index").GetInt32());
            var tags = streams[i].GetProperty("tags");
            Assert.Equal(roles[i], tags.GetProperty(matroska ? "title" : "handler_name").GetString());
            Assert.Equal(i == 0 ? 1 : 0, streams[i].GetProperty("disposition").GetProperty("default").GetInt32());
        }
    }

    private readonly record struct ExactPacket(long Pts, long Dts, string Hash);

    private static async Task<Dictionary<int, ExactPacket[]>> ReadExactPacketsAsync(string path)
    {
        using var doc = JsonDocument.Parse(await WaveBContinuityFixture.RunAsync("ffprobe.exe", [
            "-v", "error", "-show_streams", "-show_packets", "-show_data_hash", "sha256",
            "-show_entries", "stream=index,time_base:packet=stream_index,pts,dts,data_hash", "-of", "json", path]));
        var bases = doc.RootElement.GetProperty("streams").EnumerateArray().ToDictionary(
            s => s.GetProperty("index").GetInt32(),
            s => s.GetProperty("time_base").GetString()!.Split('/').Select(long.Parse).ToArray());
        return doc.RootElement.GetProperty("packets").EnumerateArray()
            .GroupBy(p => p.GetProperty("stream_index").GetInt32())
            .ToDictionary(g => g.Key, g => g.Select(p => new ExactPacket(
                Normalize(p.GetProperty("pts").GetInt64(), g.Key),
                Normalize(p.GetProperty("dts").GetInt64(), g.Key),
                p.GetProperty("data_hash").GetString()!)).ToArray());

        long Normalize(long ticks, int stream)
        {
            long[] timeBase = bases[stream];
            long numerator = checked(ticks * timeBase[0] * (stream == 0 ? 30 : 48_000));
            Assert.Equal(0L, numerator % timeBase[1]);
            return numerator / timeBase[1];
        }
    }
    private async Task<(string Path, long LastVideoUs)> GenerateAsync(string name, bool audio,
        string videoProfile = "high", int audioTracks = 4, int gop = 30, bool stereoNoise = false, string[]? roles = null)
    {
        string master = media.Out(name + ".mp4");
        var args = new List<string> { "-f", "lavfi", "-i", audio ?
            "testsrc2=size=96x64:rate=30:duration=9" : "testsrc2=size=64x48:rate=10:duration=300" };
        roles ??= audioTracks == 4 ? HybridRoles :
            ["QuickClip Full Mix", .. Enumerable.Range(1, audioTracks - 1).Select(i => $"Endpoint {i}")];
        if (audio)
            for (int i = 0; i < roles.Length; i++)
                args.AddRange(["-f", "lavfi", "-i", stereoNoise ?
                    $"anoisesrc=color=pink:sample_rate=48000:duration=9:seed={31 + i * 13}" :
                    $"sine=frequency={439 + 247 * i}:sample_rate=48000:duration=9"]);
        args.AddRange(["-map", "0:v"]);
        if (audio)
            for (int i = 0; i < roles.Length; i++)
                args.AddRange(["-map", $"{i + 1}:a", $"-metadata:s:a:{i}", $"handler_name={roles[i]}"]);
        if (stereoNoise) args.AddRange(["-af", "pan=stereo|c0=c0|c1=0.75*c0"]);
        if (audio) args.AddRange(["-c:a", "aac", "-aac_pns", "0"]);
        args.AddRange(["-c:v", "libx264", "-profile:v", videoProfile, "-g", audio ? gop.ToString() : "10", "-sc_threshold", "0", "-bf", "0",
            "-threads", "2", "-video_track_timescale", audio ? "30" : "10", master]);
        await MediaFixture.Run(args.ToArray());
        return (master, audio ? 8_966_666 : 299_900_000);
    }

    internal static (long First, long Last) Snapshot(string master, string path, long first, long last, long epoch = 17,
        long switchUs = -1, long audioEndUs = -1, string? proofPath = null)
    {
        CaptureEngine.Initialize();
        var error = new char[1024];
        string proof = proofPath ?? SharedReplayStore.ProofPath(path);
        int saved = audioEndUs >= 0
            ? qc_test_write_replay_slice_pending_audio(master, path, proof, first, last, epoch, out long start, out long end,
                error, error.Length, audioEndUs)
            : switchUs < 0
            ? qc_test_write_replay_slice(master, path, proof, first, last, epoch, out start, out end, error, error.Length)
            : qc_test_write_replay_slice_after_switch(master, path, proof, first, last, epoch, out start, out end, error, error.Length, switchUs);
        Assert.True(saved != 0, new string(error).TrimEnd('\0'));
        return (start, end);
    }

    // Scratch-fixture provenance only: these tests had the native writer create the staged proof
    // themselves. Production ownership comes from the native save, never from a path lookup.
    private static CaptureEngine.ProofOwnership FixtureProofOwnership(string staged, string? proofPath = null)
    {
        string proof = proofPath ?? SharedReplayStore.ProofPath(staged);
        if (!File.Exists(proof)) return default;
        using var handle = File.OpenHandle(proof, FileMode.Open, FileAccess.Read, FileShare.Read);
        Assert.True(StandardReplayPublication.TryDescribeCreatedProof(handle, out var ownership));
        return ownership;
    }

    internal static void RemoveHistory(string proof)
    {
        byte[] bytes = File.ReadAllBytes(proof);
        int streams = BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(32));
        int packets = BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(36));
        int offset = 40 + 8 * streams + 64 * packets;
        Assert.True(BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(offset)) > 0);
        bytes.AsSpan(offset, sizeof(int)).Clear();
        File.WriteAllBytes(proof, bytes[..(offset + sizeof(int))]);
    }

    private async Task MatchDecodedAsync(string reference, string result, long endUs, long startUs = 0, int channels = 1,
        string[]? titles = null, bool pendingAudio = false, int fps = 30, int frameCount = 270, bool standalone = false,
        string[]? frames = null)
    {
        frames ??= await FrameHashesAsync(reference);
        Assert.Equal(frameCount, frames.Length);
        int startFrame = (int)Math.Round(startUs * fps / 1_000_000d);
        int endFrame = (int)Math.Round(endUs * fps / 1_000_000d);
        Assert.Equal(frames[startFrame..(endFrame + 1)], await FrameHashesAsync(result));
        var info = await MediaInfo.ProbeAsync(result);
        Assert.Equal(0, info.StartTime);
        Assert.Equal(titles ?? HybridRoles, info.Audio.Select(a => a.Title));
        const int frameSamples = 1024;
        // A pending final AAC frame was never in the originals, so it is absent.
        long packets = endUs * 48_000 / (1_000_000L * frameSamples) + (pendingAudio ? 0 : 1);
        long startSample = (long)Math.Round(startUs * 48_000 / 1_000_000d);
        if (standalone)
        {
            // A single native clip starts at the first whole AAC packet in its window. That
            // packet only primes the decoder, so exact sound starts one packet later. Joined
            // output carries a pre-roll packet instead and must match from its first sample.
            long requested = startSample;
            startSample = (requested + frameSamples - 1) / frameSamples * frameSamples + frameSamples;
            double firstSound = Math.Round((startSample - requested) / 48d) / 1000;
            for (int i = 0; i < info.Audio.Count; i++)
                Assert.Equal(firstSound, await FirstAudioFrameAsync(result, i), 6);
        }
        int offset = checked((int)(startSample * channels * sizeof(int)));
        int bytes = checked((int)((packets * frameSamples - startSample) * channels * sizeof(int)));
        for (int i = 0; i < info.Audio.Count; i++)
        {
            var first = media.Out($"expected-{i}.pcm");
            var second = media.Out($"actual-{i}.pcm");
            await MediaFixture.Run(["-i", reference, "-map", $"0:a:{i}", "-c:a", "pcm_s32le", "-f", "s32le", first]);
            await MediaFixture.Run(["-i", result, "-map", $"0:a:{i}", "-c:a", "pcm_s32le", "-f", "s32le", second]);
            byte[] expected = await File.ReadAllBytesAsync(first);
            byte[] actual = await File.ReadAllBytesAsync(second);
            Assert.Equal(bytes, actual.Length);
            Assert.True(expected.AsSpan(offset, bytes).SequenceEqual(actual), $"Track {i} PCM differs from the continuous source.");
        }
    }

    private static async Task<double> FirstAudioFrameAsync(string path, int track)
    {
        using var frames = JsonDocument.Parse(await WaveBContinuityFixture.RunAsync("ffprobe.exe", [
            "-v", "error", "-select_streams", $"a:{track}", "-read_intervals", "%+#2",
            "-show_entries", "frame=pts_time", "-of", "json", path
        ]));
        return double.Parse(frames.RootElement.GetProperty("frames")[0].GetProperty("pts_time").GetString()!,
            System.Globalization.CultureInfo.InvariantCulture);
    }

    private static async Task<string[]> FrameHashesAsync(string path)
    {
        var (code, text, error) = await Proc.RunAsync(Deps.FFmpeg!,
            // Passthrough: the muxer's default VFR mode drops frames whose rounded
            // millisecond MKV clocks collide, hiding or inventing differences.
            ["-v", "error", "-i", path, "-map", "0:v", "-fps_mode", "passthrough", "-f", "framemd5", "-"]);
        Assert.True(code == 0, error);
        return text.Split('\n').Where(line => line.Length > 0 && line[0] != '#')
            .Select(line => line[(line.LastIndexOf(',') + 1)..].Trim()).ToArray();
    }

    private static async Task MatchPacketsAsync(string reference, string result, long startUs, long endUs,
        bool pendingAudio = false)
    {
        var expected = await ReadAsync(reference);
        var actual = await ReadAsync(result);
        Assert.Equal(expected.Keys.Order(), actual.Keys.Order());
        for (int stream = 0; stream < expected.Count; stream++)
        {
            // The master uses one tick per video frame and one per audio sample.
            long first = (long)Math.Round(startUs * (stream == 0 ? 30 : 48_000) / 1_000_000d);
            long last = (long)Math.Round(endUs * (stream == 0 ? 30 : 48_000) / 1_000_000d);
            if (stream != 0) first = (first / 1024 - 1) * 1024;
            long tail = stream != 0 && pendingAudio ? 1024 : 0;
            Assert.Equal(expected[stream].Where(packet => packet.Pts >= first && packet.Pts + tail <= last).Select(packet => packet.Hash),
                actual[stream].Select(packet => packet.Hash));
        }

        static async Task<Dictionary<int, (long Pts, string Hash)[]>> ReadAsync(string path)
        {
            using var list = JsonDocument.Parse(await WaveBContinuityFixture.RunAsync("ffprobe.exe", [
                "-v", "error", "-show_packets", "-show_data_hash", "sha256",
                "-show_entries", "packet=stream_index,pts,data_hash", "-of", "json", path
            ]));
            return list.RootElement.GetProperty("packets").EnumerateArray()
                .GroupBy(packet => packet.GetProperty("stream_index").GetInt32())
                .ToDictionary(track => track.Key, track => track.Select(packet =>
                    (packet.GetProperty("pts").GetInt64(), packet.GetProperty("data_hash").GetString()!)).ToArray());
        }
    }

    [DllImport("MuninnCapture.dll", CharSet = CharSet.Unicode)]
    private static extern int qc_test_write_replay_slice(string master, string path, string proof, long fromUs,
        long toUs, long epoch, out long startUs, out long endUs, [Out] char[] error, int errorLength);

    [DllImport("MuninnCapture.dll", CharSet = CharSet.Unicode)]
    private static extern int qc_test_write_replay_slice_after_switch(string master, string path, string proof, long fromUs,
        long toUs, long epoch, out long startUs, out long endUs, [Out] char[] error, int errorLength, long switchUs);

    [DllImport("MuninnCapture.dll", CharSet = CharSet.Unicode)]
    private static extern int qc_test_write_replay_slice_pending_audio(string master, string path, string proof, long fromUs,
        long toUs, long epoch, out long startUs, out long endUs, [Out] char[] error, int errorLength, long audioEndUs);
}
