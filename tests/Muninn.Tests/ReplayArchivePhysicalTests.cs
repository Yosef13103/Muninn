using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using Muninn.Gallery;
using Muninn.Library;
using Muninn.Media;
using Muninn.Recording;
using Muninn.Mpv;
using Muninn.NativeUi;
using Muninn.Web;

namespace Muninn.Tests;

// Opt-in SSD-to-HDD acceptance with generated clips. The destination is a new muninn-scratch-*
// folder at a volume root, named by MUNINN_PHYSICAL_ARCHIVE_ROOT. Output is kept for review.
// MUNINN_PHYSICAL_ARCHIVE_CONTAINED=1 runs the same transfer, restart and decode checks against a
// muninn-scratch-* folder under the workspace fixtures. Only the SSD/HDD and two-volume
// preconditions are skipped, so such a run is not evidence about a hard drive.
public sealed partial class ReplayOverlapMediaTests
{
    private const int MasterSeconds = 80;
    private const long ClipUs = 59_983_333;
    private static readonly ReplayVideoOutput FullHd = new(1920, 1080, 60);

    private sealed class HeadlessGeometry : ISurfaceGeometry
    {
        public bool TryMap(PlaybackLayoutRequest layout, out DeviceRect rect) { rect = default; return false; }
    }

    [OptInFact("MUNINN_TEST_PENDING_PLAYBACK")]
    public async Task First_pending_playback_and_editor_open_during_archive()
    {
        Assert.False(AppProfile.UsesDefaultDataRoot);
        bool physical = Environment.GetEnvironmentVariable("MUNINN_TEST_PENDING_HDD") == "1";
        string root = physical ? PhysicalRoot("pending") : Directory.CreateDirectory(media.Out("pending-gallery")).FullName;
        string master = await PhysicalMasterAsync(media.Out("pending-master.mp4"));
        var state = media.Out("pending-state");
        var fixture = new PhysicalStore(state, root);
        if (physical)
        {
            await ProbeMediaAsync(fixture.Store.MediaDirectory, RecordingDestinationMedia.BackingMedia.Ssd);
            await ProbeMediaAsync(root, RecordingDestinationMedia.BackingMedia.Hdd);
            Assert.NotEqual(LibraryFiles.RootVolume(fixture.Store.MediaDirectory), LibraryFiles.RootVolume(root));
        }
        var registry = new PendingReplays();
        var settings = new AppSettings { ClipsFolder = root };
        fixture.Store = new ReplayArchiveStore(fixture.Store.Root, fixture.Catalog, () => settings, _ => false)
            { Pending = registry };
        List<object> rows = [];
        List<string> warnings = [];
        var worker = new ReplayStagingRuntime(fixture.Store, _ => {}, warnings.Add);
        try
        {
            for (int n = 0; n < 4; n++)
            {
                var clock = Stopwatch.StartNew();
                long start = n * 2_000_000L;
                var clip = fixture.Snapshot(master, start, start + ClipUs);
                var job = fixture.Stage(clip, $"pending-{n}", (_, install) => install());
                double durable = clock.Elapsed.TotalMilliseconds;
                using var lease = Assert.IsType<PendingReplayLease>(registry.TryAcquire(job.Id));
                worker.Wake();
                var view = NativeLibrarySession.OpenPendingMedia(lease);
                var posts = new System.Collections.Concurrent.ConcurrentQueue<Action>();
                using (var playerHost = new PlaybackController(
                    () => new MpvPlaybackEngine(new MpvPlayer(IntPtr.Zero, new Dictionary<string, string>
                    {
                        ["vo"] = "null", ["hwdec"] = "no", ["force-window"] = "no", ["ao"] = "null", ["mute"] = "yes"
                    })),
                    (id, token) => Task.Run(() => view.Library.OpenPlaybackAsync(id, token), token),
                    new NativeSurfaceState(), new HeadlessGeometry(), posts.Enqueue))
                {
                    bool ready = false;
                    playerHost.NativeReady += () => ready = true;
                    bool parallel = Environment.GetEnvironmentVariable("MUNINN_SERIAL_PROBE") != "1";
                    var initialState = await playerHost.OpenAsync(view.Clip.Id, default, prepareDuringProbe: parallel);
                    Assert.NotEqual(PlaybackStateDto.Failed, initialState.Status);
                    while (!ready && clock.Elapsed.TotalSeconds < 15)
                    {
                        while (posts.TryDequeue(out var apply)) apply();
                        if (!ready) await Task.Delay(1);
                    }
                    Assert.True(ready);
                    Assert.Equal(PlaybackStateDto.Ready, playerHost.State(view.Clip.Id).Status);
                    double player = clock.Elapsed.TotalMilliseconds - durable;
                    var editor = await view.Editor.InspectAsync(view.Clip.Id, default);
                    Assert.NotEmpty(editor.Tracks);
                    double edit = clock.Elapsed.TotalMilliseconds - durable;
                    bool editingDuringTransfer = !lease.Placement.IsCompleted;
                    var requests = new List<WebExportJob>();
                    if (physical && n == 0)
                    {
                        foreach (int part in new[] { 1, 2 })
                        {
                            var selection = new EditSelection([new(part, part + 1)], null,
                                [new(editor.Tracks.First().Index, .8)], "mp4", "high", null);
                            requests.Add(await view.Editor.SubmitAsync(view.Clip.Id, selection, default, partNumber: part));
                        }
                        requests.Add(await view.Editor.SubmitSavedShareAsync(view.Clip.Id,
                            new SharingProfile(Guid.NewGuid(), "Fixture", 100), default));
                    }
                    bool submittedDuringTransfer = requests.Count != 0 && !lease.Placement.IsCompleted;
                    var final = await lease.Placement.WaitAsync(TimeSpan.FromMinutes(5));
                    Assert.NotNull(final);
                    double placementObserved = clock.Elapsed.TotalMilliseconds - durable;
                    var outputs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    foreach (var request in requests)
                    {
                        var done = await MediaJobs.Current.CompletionFor(Guid.ParseExact(request.Id, "N"))!
                            .WaitAsync(TimeSpan.FromMinutes(5));
                        Assert.True(done.State == MediaJobState.Completed, done.Message);
                        Assert.True(outputs.Add(Assert.IsType<string>(done.Output)));
                        var probe = await MediaInfo.ProbeAsync(done.Output!, localOnly: true);
                        Assert.NotNull(probe.Video);
                        Assert.NotEmpty(probe.Audio);
                        Assert.True(File.Exists(job.Original.Path));
                    }
                    rows.Add(new { n, parallel, clip.Bytes, durable, player, edit, editingDuringTransfer,
                        submittedDuringTransfer, completedOutputs = outputs.Count, placementObserved });
                }
                lease.Dispose();
                await worker.WhenIdle().WaitAsync(TimeSpan.FromMinutes(1));
                Assert.False(File.Exists(job.Original.Path));
                Assert.Empty(warnings);
            }
        }
        finally { await worker.StopAsync(); }
        WriteMetrics(".playback.json", [JsonSerializer.Serialize(rows)]);
    }

    [OptInFact("MUNINN_TEST_PHYSICAL_ARCHIVE")]
    public async Task Physical_saves_reach_the_gallery_only_after_exact_placement()
    {
        string root = PhysicalRoot("transfer");
        string master = await PhysicalMasterAsync(media.Out("physical-master.mp4"));
        var fixture = new PhysicalStore(media.Out("physical-state"), root);
        int[] probes = [];
        if (!Contained)
        {
            probes = [await ProbeMediaAsync(fixture.Store.MediaDirectory, RecordingDestinationMedia.BackingMedia.Ssd),
                await ProbeMediaAsync(root, RecordingDestinationMedia.BackingMedia.Hdd)];
            Assert.NotEqual(LibraryFiles.RootVolume(fixture.Store.MediaDirectory), LibraryFiles.RootVolume(root));
        }
        var index = new LibraryIndex(media.Out("physical-library.sqlite3"),
            Path.Combine(AppProfile.LocalDirectory, "clip-details"));
        var rootId = await index.RegisterRootAsync(root);

        const int count = 10;
        var clock = Stopwatch.StartNew();
        var gate = new ReplaySaveGate();
        Dictionary<Guid, (ReplaySaveReceipt Saved, double At)> archived = [];
        List<string> warnings = [];
        var worker = new ReplayStagingRuntime(fixture.Store, saved =>
        {
            lock (archived) archived.Add(saved.SessionId, (saved, clock.Elapsed.TotalMilliseconds));
        }, warnings.Add);
        Dictionary<string, (long Bytes, double At)> seen = [];
        using var stop = new CancellationTokenSource();
        var observer = Task.Run(async () =>
        {
            while (!stop.IsCancellationRequested)
            {
                await ObserveAsync();
                await Task.Delay(100);
            }
        });

        List<(ReplayArchiveJob Job, byte[] Hash, double Requested, double Admission, double Snapshot, double Durable)> saves = [];
        for (int i = 0; i < count; i++)
        {
            double requested = clock.Elapsed.TotalMilliseconds, admission = 0;
            Assert.Equal(1, await gate.RunRetainedAsync<int>(async lease =>
            {
                using var diskSave = ReplayDiskAdmission.Current.BeginSave(fixture.Store.MediaDirectory);
                var clip = fixture.Snapshot(master, i * 2_000_000L, i * 2_000_000L + ClipUs);
                double snapshot = clock.Elapsed.TotalMilliseconds - requested;
                var hashing = Stopwatch.StartNew();
                byte[] hash = HashFile(clip.Temp);
                hashing.Stop();
                await lease.BeginPublicationAsync(new FileInfo(clip.Temp).Length);
                Task<MediaSource?>? placement = null;
                var job = fixture.Stage(clip, $"save-{i}", (id, publish) => placement = worker.TrackPlacement(id, publish));
                Assert.NotNull(placement);
                saves.Add((job, hash, requested, admission, snapshot,
                    clock.Elapsed.TotalMilliseconds - requested - hashing.Elapsed.TotalMilliseconds));
                return 1;
            }, default, () => admission = clock.Elapsed.TotalMilliseconds - requested,
                _ => throw new InvalidOperationException("Unexpected admission refusal.")));
            worker.Wake();
        }
        int archivedWhileSaving;
        lock (archived) archivedWhileSaving = archived.Count;
        await worker.WhenIdle().WaitAsync(TimeSpan.FromMinutes(10));
        stop.Cancel();
        await observer;
        await ObserveAsync();
        await worker.StopAsync();

        Assert.Empty(warnings);
        Assert.Empty(fixture.Store.Load(out int skipped));
        Assert.Equal(0, skipped);
        Assert.Equal(count, archived.Count);
        Assert.Equal(count, saves.Select(save => Convert.ToHexString(save.Hash)).Distinct().Count());
        Assert.Equal(archived.Values.Select(item => item.Saved.Path).Order(), seen.Keys.Order());
        Assert.Empty(Directory.GetFiles(root, "*.partial", SearchOption.AllDirectories));
        Assert.Empty(Directory.GetFiles(fixture.Store.MediaDirectory));
        List<object> rows = [];
        double previous = 0;
        foreach (var save in saves.OrderBy(save => archived[save.Job.Receipt.SessionId].At))
        {
            var (saved, at) = archived[save.Job.Receipt.SessionId];
            var first = seen[saved.Path];
            Assert.Equal(save.Job.Original.Stamp.Bytes, first.Bytes);
            Assert.Equal(saved.PublishedMedia, Recorder.VerifyAdmission(saved.Path, saved.SessionId));
            var read = Stopwatch.StartNew();
            Assert.Equal(save.Hash, HashUnbuffered(saved.Path));
            rows.Add(new { save.Job.Stem, save.Job.Original.Stamp.Bytes, save.Admission, save.Snapshot, save.Durable,
                placedAfterRequest = at - save.Requested, sincePreviousPlacement = at - Math.Max(previous, save.Requested),
                galleryAfterPlacement = first.At - at, unbufferedReadMs = read.Elapsed.TotalMilliseconds });
            previous = at;
        }

        // One transfer at a time splits copy, rename and commit; a direct save is the opt-out comparison.
        List<object> stages = [], direct = [];
        for (int i = 0; i < 3; i++)
        {
            var clip = fixture.Snapshot(master, i * 2_000_000L, i * 2_000_000L + ClipUs);
            var job = fixture.Stage(clip, $"staged-{i}", (_, install) => install());
            List<double> marks = [];
            var run = Stopwatch.StartNew();
            fixture.Store.Archive(job, default, _ => marks.Add(run.Elapsed.TotalMilliseconds));
            stages.Add(new { copyFlushVerify = marks[0], rename = marks[1] - marks[0], verifyCommit = marks[2] - marks[1],
                cleanup = run.Elapsed.TotalMilliseconds - marks[2], total = run.Elapsed.TotalMilliseconds });
        }
        for (int i = 0; i < 3; i++)
        {
            string directory = Path.Combine(root, "Game");
            var run = Stopwatch.StartNew();
            string temp = ClipNaming.ReserveStagingPath(directory, ".mkv");
            var clip = fixture.Snapshot(master, i * 2_000_000L, i * 2_000_000L + ClipUs, temp);
            double snapshot = run.Elapsed.TotalMilliseconds;
            var timing = new StandardReplayPublication.Timing();
            string path = StandardReplayPublication.Publish(clip.Receipt, directory, $"direct-{i}", () => true, new object(),
                fixture.Catalog, FixtureProofOwnership(temp, clip.Proof), clip.Proof, timing);
            direct.Add(new { snapshot, timing.StagingFlushMs, timing.RenameMs, timing.ProofRegistrationMs,
                total = run.Elapsed.TotalMilliseconds, new FileInfo(path).Length });
        }
        // "contained" is written only for the contained fixture mode, so its metrics are never read as HDD evidence.
        WriteMetrics(".physical.json", [JsonSerializer.Serialize(new { contained = Contained ? true : (bool?)null, probes, archivedWhileSaving, rows, stages, direct,
            destination = File.GetAttributes(root).ToString(), file = File.GetAttributes(seen.Keys.First()).ToString() },
            new JsonSerializerOptions { WriteIndented = true, DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull })]);
        foreach (int i in new[] { 0, count - 1 })
            await MatchDecodedAsync(master, archived[saves[i].Job.Receipt.SessionId].Saved.Path,
                i * 2_000_000L + ClipUs, i * 2_000_000L, titles: HybridRoles, fps: 60, frameCount: MasterSeconds * 60, standalone: true);

        async Task ObserveAsync()
        {
            await index.ReconcileAsync(rootId);
            foreach (var row in await index.ReadGalleryAsync(rootId, null))
            {
                Assert.Equal(".mkv", Path.GetExtension(row.Path));
                if (!seen.ContainsKey(row.Path))
                    seen.Add(row.Path, (new FileInfo(row.Path).Length, clock.Elapsed.TotalMilliseconds));
            }
        }
    }

    [OptInFact("MUNINN_TEST_PHYSICAL_ARCHIVE")]
    public async Task Physical_archive_resumes_exactly_after_cancellation_and_each_checkpoint_fault()
    {
        string root = PhysicalRoot("interrupted");
        string master = await PhysicalMasterAsync(media.Out("physical-master.mp4"));
        List<object> rows = [];
        for (int interrupt = 0; interrupt <= 3; interrupt++)
        {
            string state = media.Out($"physical-interrupt-{interrupt}");
            var fixture = new PhysicalStore(state, root);
            var clip = fixture.Snapshot(master, 2_000_000, 2_000_000 + ClipUs);
            byte[] hash = HashFile(clip.Temp);
            var job = fixture.Stage(clip, $"interrupt-{interrupt}", (_, install) => install());
            using var cancel = new CancellationTokenSource();
            long stoppedAt = 0;
            var watcher = interrupt != 0 ? Task.CompletedTask : Task.Run(() =>
            {
                stoppedAt = WaitForPartial(job);
                cancel.Cancel();
            });
            int step = 0;
            Assert.ThrowsAny<OperationCanceledException>(() => fixture.Store.Archive(job, cancel.Token, _ =>
            {
                if (++step == interrupt) throw new OperationCanceledException();
            }));
            await watcher;
            Assert.True(File.Exists(job.Original.Path));
            var resumed = Assert.Single(new PhysicalStore(state, root).Store.Load(out int skipped));
            Assert.Equal(0, skipped);
            long partial = PartialLength(resumed);
            var run = Stopwatch.StartNew();
            var saved = new PhysicalStore(state, root).Store.Archive(resumed, default);
            double resumeMs = run.Elapsed.TotalMilliseconds;
            AssertPlaced(fixture, saved, hash, resumed);
            rows.Add(new { interrupt, stoppedAt, partial, resumeMs, clip.Bytes });
        }
        Assert.Equal(4, Directory.GetFiles(root, "*", SearchOption.AllDirectories).Length);
        WriteMetrics(".interrupted.json", [JsonSerializer.Serialize(rows)]);
    }

    // Run alone: it kills its own test host in the middle of a transfer, so a crashed host is the
    // expected outcome. The resume fact then runs in a new process with the same state folder.
    [OptInFact("MUNINN_TEST_PHYSICAL_ARCHIVE_KILL")]
    public async Task Physical_archive_is_killed_during_the_copy()
    {
        string root = PhysicalRoot("killed"), state = PhysicalState();
        Assert.False(Directory.Exists(state));
        Directory.CreateDirectory(state);
        string master = await PhysicalMasterAsync(Path.Combine(state, "master.mp4"));
        var fixture = new PhysicalStore(state, root);
        var clip = fixture.Snapshot(master, 2_000_000, 2_000_000 + ClipUs);
        File.WriteAllBytes(Path.Combine(state, "expected.sha256"), HashFile(clip.Temp));
        var job = fixture.Stage(clip, "killed", (_, install) => install());
        _ = Task.Run(() => fixture.Store.Archive(job, default));
        WaitForPartial(job);
        Process.GetCurrentProcess().Kill();
        await Task.Delay(Timeout.Infinite);
    }

    [OptInFact("MUNINN_TEST_PHYSICAL_ARCHIVE_RESUME")]
    public async Task Physical_archive_resumes_in_a_new_process()
    {
        string root = PhysicalRoot("killed", resume: true), state = PhysicalState();
        var fixture = new PhysicalStore(state, root);
        var job = Assert.Single(fixture.Store.Load(out int skipped));
        Assert.Equal(0, skipped);
        Assert.NotNull(job.Writing);
        Assert.Null(job.VerifiedCopy);
        long partial = PartialLength(job);
        Assert.InRange(partial, 1, job.Original.Stamp.Bytes);
        var index = new LibraryIndex(Path.Combine(state, "library.sqlite3"),
            Path.Combine(AppProfile.LocalDirectory, "clip-details"));
        var rootId = await index.RegisterRootAsync(root);
        await index.ReconcileAsync(rootId);
        Assert.Empty(await index.ReadGalleryAsync(rootId, null));

        List<ReplaySaveReceipt> archived = [];
        List<string> warnings = [];
        var worker = new ReplayStagingRuntime(fixture.Store, archived.Add, warnings.Add);
        var run = Stopwatch.StartNew();
        worker.Wake();
        await worker.WhenIdle().WaitAsync(TimeSpan.FromMinutes(5));
        double resumeMs = run.Elapsed.TotalMilliseconds;
        await worker.StopAsync();
        Assert.Empty(warnings);
        var saved = Assert.Single(archived);
        AssertPlaced(fixture, saved, File.ReadAllBytes(Path.Combine(state, "expected.sha256")), job);
        // Same file identity: the interrupted copy was continued, not started over.
        Assert.Equal(job.Writing!.Value.Identity, saved.PublishedMedia!.Stamp.Identity);
        await index.ReconcileAsync(rootId);
        Assert.Equal(saved.Path, Assert.Single(await index.ReadGalleryAsync(rootId, null)).Path);
        WriteMetrics(".killed.json", [JsonSerializer.Serialize(new { partial, job.Original.Stamp.Bytes, resumeMs })]);
        await MatchDecodedAsync(Path.Combine(state, "master.mp4"), saved.Path, 2_000_000 + ClipUs, 2_000_000,
            titles: HybridRoles, fps: 60, frameCount: MasterSeconds * 60, standalone: true);
    }

    /// <summary>Decodes the clips an earlier run left on the destination. It writes nothing there.</summary>
    [OptInFact("MUNINN_TEST_PHYSICAL_ARCHIVE_VERIFY")]
    public async Task Physical_clips_decode_exactly()
    {
        string root = Path.GetFullPath(Environment.GetEnvironmentVariable("MUNINN_PHYSICAL_ARCHIVE_ROOT")!);
        string master = Path.Combine(PhysicalState(), "master.mp4");
        // Only the killed clip still has its own master. The other two runs encoded theirs again, and
        // rate-controlled x264 on several threads does not repeat itself, so their pictures are held
        // to each other: every clip of a run must show the same picture at the same source position.
        // The AAC encoder does repeat itself, so sound is compared with the master for every clip.
        (string Path, long Start)[][] runs =
        [
            [(Path.Combine(root, "killed", "Game", "killed.mkv"), 2_000_000)],
            [.. Enumerable.Range(0, 4)
                .Select(i => (Path.Combine(root, "interrupted", "Game", $"interrupt-{i}.mkv"), 2_000_000L))],
            [.. Enumerable.Range(0, 10)
                .Select(i => (Path.Combine(root, "transfer", "Game", $"save-{i}.mkv"), i * 2_000_000L))]
        ];
        List<string> matched = [];
        try
        {
            foreach (var run in runs)
            {
                var frames = run.Length == 1 ? await FrameHashesAsync(master) : await SharedFramesAsync(run);
                foreach (var (path, start) in run)
                {
                    await MatchDecodedAsync(master, path, start + ClipUs, start, titles: HybridRoles, fps: 60,
                        frameCount: MasterSeconds * 60, standalone: true, frames: frames);
                    matched.Add($"{Convert.ToHexString(HashFile(path))} {path}");
                }
            }
        }
        finally { WriteMetrics(".decoded.txt", matched); }
    }

    private static async Task<string[]> SharedFramesAsync((string Path, long Start)[] clips)
    {
        var frames = new string[MasterSeconds * 60];
        foreach (var (path, start) in clips)
        {
            var clip = await FrameHashesAsync(path);
            int first = (int)(start * 60 / 1_000_000);
            for (int i = 0; i < clip.Length; i++)
                Assert.Equal(frames[first + i] ??= clip[i], clip[i]);
        }
        return frames;
    }

    [OptInFact("MUNINN_TEST_PHYSICAL_ARCHIVE")]
    public async Task Physical_overlaps_join_without_losing_audio_or_duration()
    {
        string master = await PhysicalMasterAsync(media.Out("physical-master.mp4"));
        await CombineArchivedChainAsync("physical-chain", PhysicalRoot("joined"), master, FullHd, MasterSeconds * 60,
            [(2_000_000, 20_000_000), (14_000_000, 34_000_000), (28_000_000, 50_000_000)],
            TimeSpan.FromMinutes(5), ".physical-chain.json");
    }

    private static bool Contained =>
        Environment.GetEnvironmentVariable("MUNINN_PHYSICAL_ARCHIVE_CONTAINED") == "1";

    private static string PhysicalRoot(string name, bool resume = false)
    {
        string root = Path.GetFullPath(Environment.GetEnvironmentVariable("MUNINN_PHYSICAL_ARCHIVE_ROOT")!);
        if (Contained)
            Assert.True(LibraryFiles.Within(root, @"F:\Projects\Codes\Muninn\5. Data\Fixtures"));
        else
            Assert.Equal(Path.GetPathRoot(root), Path.GetDirectoryName(root));
        Assert.StartsWith("muninn-scratch-", Path.GetFileName(root));
        Assert.False(File.GetAttributes(root).HasFlag(FileAttributes.ReparsePoint));
        string path = Path.Combine(root, name);
        Assert.Equal(resume, Directory.Exists(path));
        return Directory.CreateDirectory(path).FullName;
    }

    private static string PhysicalState() =>
        Path.GetFullPath(Environment.GetEnvironmentVariable("MUNINN_PHYSICAL_ARCHIVE_STATE")!);

    // A busy or slow probe reports Unknown, so retry and keep the number of tries.
    private static async Task<int> ProbeMediaAsync(string directory, RecordingDestinationMedia.BackingMedia expected)
    {
        for (int tries = 1; ; tries++)
        {
            var found = await RecordingDestinationMedia.ClassifyAsync(directory, default);
            if (found == RecordingDestinationMedia.BackingMedia.Unknown && tries < 3) continue;
            Assert.Equal(expected, found);
            return tries;
        }
    }

    private static async Task<string> PhysicalMasterAsync(string path)
    {
        if (File.Exists(path)) return path;
        List<string> args = ["-f", "lavfi", "-i", "testsrc2=size=1920x1080:rate=60"];
        for (int i = 0; i < HybridRoles.Length; i++)
            args.AddRange(["-f", "lavfi", "-i", $"sine=frequency={439 + 247 * i}:sample_rate=48000"]);
        args.AddRange(["-map", "0:v"]);
        for (int i = 0; i < HybridRoles.Length; i++)
            args.AddRange(["-map", $"{i + 1}:a", $"-metadata:s:a:{i}", $"handler_name={HybridRoles[i]}"]);
        args.AddRange(["-t", MasterSeconds.ToString(), "-c:v", "libx264", "-threads", "6", "-preset", "ultrafast",
            "-g", "120", "-sc_threshold", "0", "-bf", "0", "-pix_fmt", "yuv420p", "-b:v", "22M", "-minrate", "22M",
            "-maxrate", "22M", "-bufsize", "44M", "-x264-params", "nal-hrd=cbr", "-video_track_timescale", "60",
            "-c:a", "aac", "-b:a", "128k", "-aac_pns", "0", path]);
        await MediaFixture.Run(args.ToArray());
        return path;
    }

    private static string PartialPath(ReplayArchiveJob job) =>
        Path.Combine(job.Directory, $".muninn-{job.CopyId:N}.partial");

    private static long PartialLength(ReplayArchiveJob job) =>
        job.CopyId != default && new FileInfo(PartialPath(job)) is { Exists: true } file ? file.Length : 0;

    private static long WaitForPartial(ReplayArchiveJob job)
    {
        var limit = Stopwatch.StartNew();
        while (limit.Elapsed < TimeSpan.FromMinutes(1))
        {
            if (Directory.Exists(job.Directory))
                foreach (var file in new DirectoryInfo(job.Directory).GetFiles(".muninn-*.partial"))
                    if (new FileInfo(file.FullName) is { Exists: true, Length: > 40 << 20 } partial) return partial.Length;
            Thread.Sleep(1);
        }
        throw new TimeoutException("The archive copy never became observable.");
    }

    private static void AssertPlaced(PhysicalStore fixture, ReplaySaveReceipt saved, byte[] hash, ReplayArchiveJob job)
    {
        Assert.Equal(hash, HashUnbuffered(saved.Path));
        Assert.Equal(saved.PublishedMedia, Recorder.VerifyAdmission(saved.Path, saved.SessionId));
        Assert.Empty(fixture.Store.Load(out int skipped));
        Assert.Equal(0, skipped);
        Assert.False(File.Exists(job.Original.Path));
        Assert.Empty(Directory.GetFiles(job.Directory, "*.partial"));
        var source = fixture.Catalog.ReadStandardUnionSources([saved.Path], default)[saved.Path];
        Assert.True(source.Packets.HasAudio);
        Assert.Equal(job.Receipt.FirstFrameTime.Ticks / 10, source.Packets.Source.FirstUs);
        Assert.Equal(job.Receipt.LastFrameTime.Ticks / 10, source.LastFrameUs);
    }

    private static byte[] HashFile(string path)
    {
        using var file = File.OpenRead(path);
        return SHA256.HashData(file);
    }

    // Reads past the Windows file cache so the hash covers what the destination drive returns.
    private static byte[] HashUnbuffered(string path)
    {
        const int block = 1 << 20, sector = 4096;
        const FileOptions noBuffering = (FileOptions)0x20000000;
        using var file = File.OpenHandle(path, FileMode.Open, FileAccess.Read, FileShare.Read, noBuffering);
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        byte[] memory = GC.AllocateUninitializedArray<byte>(block + sector, pinned: true);
        long address = Marshal.UnsafeAddrOfPinnedArrayElement(memory, 0);
        var buffer = memory.AsSpan((int)((sector - address % sector) % sector), block);
        long length = RandomAccess.GetLength(file);
        for (long offset = 0; offset < length;)
        {
            int read = RandomAccess.Read(file, buffer, offset);
            Assert.True(read > 0);
            hash.AppendData(buffer[..read]);
            offset += read;
        }
        return hash.GetHashAndReset();
    }

    private sealed record PhysicalClip(string Temp, string Proof, ReplaySaveReceipt Receipt, long Bytes);

    private sealed class PhysicalStore
    {
        private readonly string _root;
        private readonly string _physicalDirectory;

        public PhysicalStore(string state, string root)
        {
            Directory.CreateDirectory(state);
            _root = root;
            _physicalDirectory = Path.Combine(ReplayArchiveStore.Physical(root), "Game");
            var settings = new AppSettings { ClipsFolder = root };
            Catalog = new ReplaySegmentCatalog(Path.Combine(state, "sources.sqlite3"));
            Store = new ReplayArchiveStore(Path.Combine(state, "private"), Catalog, () => settings, _ => false);
            Store.EnsureDirectories();
        }

        public ReplaySegmentCatalog Catalog { get; }
        // Replaced by a selected staging area's bound store; the receipt queue stays the same.
        public ReplayArchiveStore Store { get; set; }

        public PhysicalClip Snapshot(string master, long first, long last, string? temp = null)
        {
            temp ??= ClipNaming.ReserveStagingPath(Store.MediaDirectory, ".mkv");
            string proof = Catalog.ReserveProofPath();
            var span = ReplayOverlapMediaTests.Snapshot(master, temp, first, last, proofPath: proof);
            Assert.Equal((first, last), span);
            return new(temp, proof, new ReplaySaveReceipt(temp, "Game", Guid.NewGuid(), 60, null, TimeSpan.Zero,
                TimeSpan.FromTicks(span.First * 10), TimeSpan.FromTicks(span.Last * 10), 17, 17,
                DateTimeOffset.UnixEpoch, []) { VideoOutput = FullHd }, new FileInfo(temp).Length);
        }

        public ReplayArchiveJob Stage(PhysicalClip clip, string stem, Action<Guid, Action> admit) =>
            Store.Stage(clip.Receipt, new ClipDetails(DateTimeOffset.UnixEpoch, "Game")
                { RecordingSessionId = clip.Receipt.SessionId }, _root, Path.Combine(_root, "Game"), stem,
                MediaSource.Capture(clip.Proof), admit, _physicalDirectory);
    }
}
