using System.Security.Cryptography;
using QuickClip.Gallery;
using QuickClip.Library;
using QuickClip.Media;
using QuickClip.Recording;

namespace QuickClip.Tests;

[Collection("media")]
public sealed class MediaRemuxTests(MediaFixture media)
{
    [Fact]
    public void Remux_plan_copies_all_compatible_streams_and_restores_audio_track_names()
    {
        var info = new MediaInfo
        {
            Path = @"C:\scratch\clip.mkv", Size = 100_000, Duration = 3,
            Video = new VideoStreamInfo { Codec = "hevc", Width = 1920, Height = 1080 }
        };
        info.Audio.Add(new AudioStreamInfo { Index = 1, Ordinal = 0, Codec = "aac", Title = "QuickClip Full Mix" });
        info.Audio.Add(new AudioStreamInfo { Index = 2, Ordinal = 1, Codec = "aac", Title = "Sonar - Gaming" });
        var args = MediaRemux.Args(info, @"C:\scratch\out.mp4");
        Assert.Contains("copy", args);
        Assert.Contains("0:a?", args);
        Assert.Contains("handler_name=QuickClip Full Mix", args);
        Assert.Contains("handler_name=Sonar - Gaming", args);
        Assert.Contains("+faststart", args);
        Assert.DoesNotContain("libx265", args);
        Assert.DoesNotContain("hevc_nvenc", args);
        Assert.Equal(@"C:\scratch\out.mp4", args.Last());
    }

    [Fact]
    public void Unsupported_video_and_audio_formats_do_not_trigger_hidden_reencodes()
    {
        var info = new MediaInfo
        {
            Path = @"C:\scratch\clip.mkv",
            Video = new VideoStreamInfo { Codec = "vp9", Width = 1920, Height = 1080 }
        };
        Assert.Throws<ExportException>(() => MediaRemux.Args(info, @"C:\scratch\out.mp4"));
        info = new MediaInfo
        {
            Path = @"C:\scratch\clip.mkv",
            Video = new VideoStreamInfo { Codec = "h264", Width = 1920, Height = 1080 }
        };
        info.Audio.Add(new AudioStreamInfo { Codec = "flac", Title = "Microphone" });
        Assert.Throws<ExportException>(() => MediaRemux.Args(info, @"C:\scratch\out.mp4"));
    }

    [Theory]
    [InlineData("h264", "libx264")]
    [InlineData("hevc", "libx265")]
    [InlineData("av1", "libaom-av1")]
    public async Task Native_batch_stages_verified_media_with_capture_time_and_editable_stems(string codec, string encoder)
    {
        string original = media.Out($"remux-{codec}.mkv");
        string destination = Path.ChangeExtension(original, ".mp4");
        const string captured = "2026-11-30T22:33:44.123456Z";
        string[] titles = [ExportBuilder.FullMixTitle, "Game", "Chat", "Mic"];
        int[] tones = [440, 660, 880, 1320];
        var args = new List<string> { "-f", "lavfi", "-i", "testsrc2=size=128x96:rate=30000/1001" };
        foreach (int tone in tones)
            args.AddRange(["-f", "lavfi", "-i", $"sine=frequency={tone}:sample_rate=48000"]);
        args.AddRange(["-t", "1.5", "-map", "0:v", "-c:v", encoder, "-threads", "2", "-c:a", "aac",
            // Use the exactly representable positive priming edit. The negative
            // Matroska clock rounds the 1024-sample offset and is tested separately.
            "-af", "asetpts=PTS+1024/SR/TB",
            "-output_ts_offset", "3", "-metadata", $"creation_time={captured}", "-metadata", "capture_fixture=retained"]);
        if (codec == "av1") args.AddRange(["-cpu-used", "8"]);
        if (codec == "hevc") args.AddRange(["-x265-params", "pools=1"]);
        for (int i = 0; i < titles.Length; i++)
            args.AddRange(["-map", $"{i + 1}:a", $"-metadata:s:a:{i}", $"title={titles[i]}",
                $"-disposition:a:{i}", i == 0 ? "default" : "0"]);
        args.Add(original);
        await MediaFixture.Run(args);
        string before = Hash(original);
        var plan = await MediaRemux.PlanAsync([original, original, media.TwoTracks, media.ThreeTracks], default);
        Assert.Equal(original, Assert.Single(plan.Eligible).Source.Path);
        Assert.Equal(media.ThreeTracks, Assert.Single(plan.Rejected).Path);
        var jobs = new MediaJobs(new MediaOwnership(), () => 1);
        try
        {
            string stagedPath = "";
            await foreach (var item in MediaRemux.StageBatchAsync(plan, jobs, default))
            {
                Assert.True(item.State == MediaJobState.Completed, item.Message);
                using var staged = Assert.IsType<MediaRemux.StagedRemux>(item.Stage);
                stagedPath = staged.Output.Path;
                staged.Output.Verify();
                using (var verified = staged.OpenVerifiedOutput())
                    Assert.Equal(staged.Sha256, Convert.ToHexString(await SHA256.HashDataAsync(verified)));
                Assert.False(ClipLibrary.IsClipFile(stagedPath));
                Assert.False(File.Exists(destination));
                Assert.Equal(before, Hash(original));
                var result = await MediaInfo.ProbeAsync(stagedPath);
                Assert.Equal(codec, result.Video!.Codec);
                Assert.Equal(DateTimeOffset.Parse(captured), result.EmbeddedCreationTime);
                Assert.Equal(titles, result.Audio.Select(a => a.Title));
                Assert.Equal(titles[1..], result.EditableAudio.Select(a => a.Title));
                Assert.Equal(0, result.PlaybackMix!.Ordinal);
                Assert.True(result.Audio[0].IsDefault);
                Assert.Equal(await DecodedFrames(original), await DecodedFrames(stagedPath));
                for (int i = 0; i < tones.Length; i++)
                    Assert.InRange(await MediaFixture.BandLevel(stagedPath, i, tones[i]), -33, -16);
                var tags = await Proc.RunAsync(Deps.FFprobe!, ["-v", "error", "-show_entries",
                    "format_tags=CAPTURE_FIXTURE", "-of", "default=nw=1", stagedPath]);
                Assert.Equal(0, tags.ExitCode);
                Assert.Contains("CAPTURE_FIXTURE=retained", tags.StdOut);
            }
            Assert.NotEmpty(stagedPath);
            Assert.False(File.Exists(stagedPath));
            Assert.False(File.Exists(destination));
            Assert.Equal(before, Hash(original));
            var job = Assert.Single(jobs.Snapshot());
            Assert.Equal(MediaJobState.Completed, job.State);
            Assert.Null(job.Message);
            Assert.Null(job.Output);
            Assert.False(job.CanReveal);
        }
        finally { await jobs.StopAsync(); }
    }

    [Fact]
    public async Task Destination_collision_after_plan_fails_one_item_and_batch_continues_without_touching_sources()
    {
        string collision = await CreateMkvAsync("remux-collision");
        string next = await CreateMkvAsync("remux-next");
        var jobs = new MediaJobs(new MediaOwnership(), () => 1);
        var plan = await MediaRemux.PlanAsync([collision, next], default);
        Assert.Equal(2, plan.Eligible.Length);
        string occupied = Path.ChangeExtension(collision, ".mp4");
        File.Copy(media.TwoTracks, occupied);
        var before = new[] { collision, next, occupied }.Select(Hash).ToArray();
        var states = new List<MediaJobState>();
        try
        {
            await foreach (var item in MediaRemux.StageBatchAsync(plan, jobs, default))
            {
                states.Add(item.State);
                using var staged = item.Stage;
                if (item.Candidate.Source.Path == collision)
                {
                    Assert.Null(staged);
                    Assert.Contains("already exists", item.Message);
                }
                else Assert.True(staged != null, item.Message);
            }
            Assert.Equal([MediaJobState.Failed, MediaJobState.Completed], states);
            Assert.Equal(before, new[] { collision, next, occupied }.Select(Hash));
            Assert.False(File.Exists(Path.ChangeExtension(next, ".mp4")));
        }
        finally { await jobs.StopAsync(); }
    }

    [Fact]
    public async Task Queued_batch_cancel_preserves_source_and_staging_never_runs()
    {
        string source = await CreateMkvAsync("remux-cancel");
        string before = Hash(source);
        var plan = await MediaRemux.PlanAsync([source], default);
        var jobs = new MediaJobs(new MediaOwnership(), () => 1);
        var blocker = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var cancellation = new CancellationTokenSource();
        try
        {
            jobs.Submit(new("Queue blocker", false, [], media.Out("remux-test-blocker.mp4"),
                async (_, token) => { await blocker.Task.WaitAsync(token); return ""; }));
            await using var batch = MediaRemux.StageBatchAsync(plan, jobs, cancellation.Token).GetAsyncEnumerator();
            var first = batch.MoveNextAsync().AsTask();
            var remux = Assert.Single(jobs.Snapshot(), job => job.Name.StartsWith("Stage MP4 for "));
            Assert.Equal(MediaJobState.Queued, remux.State);
            cancellation.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => first);
            var cancelled = await jobs.CompletionFor(remux.Id)!;
            Assert.Equal(MediaJobState.Cancelled, cancelled.State);
            Assert.False(cancelled.CanRetry);
            Assert.Null(cancelled.Output);
            Assert.Equal(before, Hash(source));
            Assert.False(File.Exists(Path.ChangeExtension(source, ".mp4")));
        }
        finally
        {
            blocker.TrySetResult();
            await jobs.StopAsync();
        }
    }

    [Fact]
    public async Task Native_packet_proof_accepts_originals_and_remains_bound_to_recorded_mkv()
    {
        string master = media.Out("remux-proof-video-only.mp4");
        await MediaFixture.Run(["-i", media.TwoTracks, "-map", "0:v:0", "-c", "copy", master]);
        string first = media.Out("remux-proof-first.mkv");
        string second = media.Out("remux-proof-second.mkv");
        var start = ReplayOverlapMediaTests.Snapshot(master, first, 1_000_000, 3_000_000);
        var end = ReplayOverlapMediaTests.Snapshot(master, second, 2_000_000, 5_000_000);
        string[] proofs = [SharedReplayStore.ProofPath(first), SharedReplayStore.ProofPath(second)];
        string[] originalHashes = new[] { first, second }.Concat(proofs).Select(Hash).ToArray();
        string originalUnion = media.Out("remux-original-union.mp4");
        ReplayOverlapService.VerifyOrPack([first, second], proofs, 17, start.First, end.Last,
            originalUnion, default);
        var plan = await MediaRemux.PlanAsync([first], default);
        Assert.Single(plan.Eligible);
        var jobs = new MediaJobs(new MediaOwnership(), () => 1);
        try
        {
            await foreach (var item in MediaRemux.StageBatchAsync(plan, jobs, default))
            {
                Assert.True(item.State == MediaJobState.Completed, item.Message);
                using var staged = Assert.IsType<MediaRemux.StagedRemux>(item.Stage);
                var original = MediaSource.Capture(first);
                var proof = MediaSource.Capture(proofs[0]);
                var receipt = await MediaRemuxProof.VerifyRetainedSourceAsync(staged, original, proof, 17, start.First, start.Last, default);
                Assert.Equal(original, receipt.Original);
                Assert.Equal(proof, receipt.Proof);
                Assert.Equal(Hash(proofs[0]), receipt.ProofSha256);
                Assert.Equal(staged.Sha256, receipt.StageSha256);
                Assert.Equal(staged.Output, receipt.Stage);
                await Assert.ThrowsAsync<ExportException>(() => MediaRemuxProof.VerifyRetainedSourceAsync(
                    staged, original, proof, 18, start.First, start.Last, default));
                await Assert.ThrowsAsync<ExportException>(() => MediaRemuxProof.VerifyRetainedSourceAsync(
                    staged, original, proof, 17, start.First, start.Last - 1, default));
                await Assert.ThrowsAsync<ExportException>(() => MediaRemuxProof.VerifyRetainedSourceAsync(
                    staged, MediaSource.Capture(second), proof, 17, start.First, start.Last, default));
                // The native verifier uses exact capture timestamps and codec descriptors.
                // Even an equivalence receipt never authorizes reassigning this proof.
                var failure = Assert.Throws<ExportException>(() =>
                    ReplayOverlapService.VerifyOrPack([staged.Output.Path, second], proofs, 17, start.First, end.Last,
                        media.Out("remux-mixed-container-union.mp4"), default));
                Assert.Equal("The original replay media could not be opened.", failure.Message);
                Assert.False(File.Exists(media.Out("remux-mixed-container-union.mp4")));
                string afterUnion = media.Out("remux-original-after.mp4");
                ReplayOverlapService.VerifyOrPack([first, second], proofs, 17, start.First, end.Last,
                    afterUnion, default);
                Assert.Equal(originalHashes, new[] { first, second }.Concat(proofs).Select(Hash));
                Assert.Equal(await DecodedFrames(originalUnion), await DecodedFrames(afterUnion));
            }
        }
        finally { await jobs.StopAsync(); }
    }

    [Fact]
    public async Task Negative_aac_preroll_that_changes_by_sixteen_samples_is_rejected()
    {
        string root = Directory.CreateDirectory(media.Out("negative-aac")).FullName;
        string source = Path.Combine(root, "remux-negative-aac-preroll.mkv");
        await MediaFixture.Run(["-f", "lavfi", "-i", "testsrc2=size=96x64:rate=30",
            "-f", "lavfi", "-i", "sine=frequency=300:sample_rate=48000", "-t", "1",
            "-map", "0:v", "-map", "1:a", "-c:v", "libx264", "-c:a", "aac",
            "-metadata:s:a:0", "title=Mic", source]);
        string originalHash = Hash(source);
        var plan = await MediaRemux.PlanAsync([source], default);
        var item = Assert.Single(plan.Eligible);
        var jobs = new MediaJobs(new MediaOwnership(), () => 1);
        try
        {
            await foreach (var result in MediaRemux.StageBatchAsync(plan, jobs, default))
            {
                using var stage = result.Stage;
                // The pinned FFmpeg translates -21 ms to 1008 samples in MP4.
                // The MKV carries a 1024-sample skip, which must survive stream copy.
                Assert.Equal(MediaJobState.Failed, result.State);
                Assert.Contains("AAC priming or decoded samples changed", result.Message);
                Assert.Null(stage);
            }
            Assert.Equal(originalHash, Hash(source));
            Assert.False(File.Exists(item.Destination));

            var details = new ClipDetails(DateTimeOffset.UnixEpoch, "AAC fixture")
                { RecordingSessionId = Guid.NewGuid(), RecordedDurationSeconds = 1 };
            ClipDetailsStore.Write(source, details);
            string db = media.Out("negative-aac.sqlite3");
            var index = new LibraryIndex(db, Path.Combine(AppProfile.LocalDirectory, "clip-details"));
            var catalog = new ReplaySegmentCatalog(media.Out("negative-aac-proof.sqlite3"));
            var settings = new AppSettings { ClipsFolder = root };
            var resultOfAutoRemux = await index.RemuxFreshRecordingAsync(item.Source, details, catalog,
                () => settings, jobs, default);
            Assert.NotNull(resultOfAutoRemux);
            Assert.Null(resultOfAutoRemux.Output);
            Assert.Contains("AAC priming or decoded samples changed", resultOfAutoRemux.Error);
            var reopened = new LibraryIndex(db);
            Assert.Equal(source, Assert.Single(await reopened.ReadGalleryAsync(null, null)).Path);
            Assert.Equal(originalHash, Hash(source));
            Assert.Equal([source], Directory.GetFiles(root));
            Assert.Empty(await reopened.RemuxInventoryAsync(settings, default));
        }
        finally { await jobs.StopAsync(); }
    }

    [Fact]
    public async Task Native_slice_with_positive_aac_skip_preserves_exact_pcm_after_verified_edit()
    {
        string source = media.Out("remux-positive-aac-skip.mkv");
        var span = ReplayOverlapMediaTests.Snapshot(media.TwoTracks, source, 0, 3_000_000);
        string proof = SharedReplayStore.ProofPath(source);
        string before = Hash(source), proofBefore = Hash(proof);
        var plan = await MediaRemux.PlanAsync([source], default);
        var candidate = Assert.Single(plan.Eligible);
        // Independently create the former unsafe stream-copy output. The
        // verifier still refuses the loss of the positive AAC priming skip.
        string unrepaired = media.Out("remux-unrepaired-aac.mp4");
        await MediaFixture.Run(["-copyts", "-start_at_zero", "-i", source, "-map", "0:v:0", "-map", "0:a?",
            "-c", "copy", "-movflags", "+faststart+use_metadata_tags+write_colr", "-avoid_negative_ts", "disabled",
            "-use_editlist", "1", "-movie_timescale", "1000000", "-metadata:s:a:0", "handler_name=Mic",
            "-metadata:s:a:1", "handler_name=Desktop Audio", unrepaired]);
        var rejected = await Assert.ThrowsAsync<ExportException>(() =>
            MediaRemuxVerification.VerifyAsync(candidate.Info, unrepaired, default));
        Assert.Contains("audio track 1 boundaries changed", rejected.Message);
        string unrepairedHash = Hash(unrepaired);
        Assert.Throws<ExportException>(() => MediaRemuxAacEdits.Apply(unrepaired, [new(0, 141, 0)], default));
        Assert.Equal(unrepairedHash, Hash(unrepaired));

        var jobs = new MediaJobs(new MediaOwnership(), () => 1);
        string staging = Path.Combine(AppProfile.LocalDirectory, "media-staging", "remux");
        try
        {
            await foreach (var item in MediaRemux.StageBatchAsync(plan, jobs, default))
            {
                Assert.True(item.State == MediaJobState.Completed, item.Message);
                using var staged = Assert.IsType<MediaRemux.StagedRemux>(item.Stage);
                Assert.Equal(await DecodedFrames(source), await DecodedFrames(staged.Output.Path));
                for (int i = 0; i < candidate.Info.Audio.Count; i++)
                {
                    string inputPcm = media.Out($"remux-priming-source-{i}.pcm");
                    string outputPcm = media.Out($"remux-priming-output-{i}.pcm");
                    await MediaFixture.Run(["-i", source, "-map", $"0:a:{i}", "-c:a", "pcm_s32le", "-f", "s32le", inputPcm]);
                    await MediaFixture.Run(["-i", staged.Output.Path, "-map", $"0:a:{i}", "-c:a", "pcm_s32le", "-f", "s32le", outputPcm]);
                    Assert.Equal(new FileInfo(inputPcm).Length, new FileInfo(outputPcm).Length);
                    Assert.Equal(Hash(inputPcm), Hash(outputPcm));
                }
                var receipt = await MediaRemuxProof.VerifyRetainedSourceAsync(
                    staged, candidate.Source, MediaSource.Capture(proof), 17, span.First, span.Last, default);
                Assert.Equal(3, receipt.Streams);
                Assert.Equal(before, receipt.OriginalSha256);
                Assert.Equal(proofBefore, receipt.ProofSha256);
                Assert.Equal(staged.Sha256, receipt.StageSha256);
            }
            Assert.Empty(Directory.EnumerateFiles(staging, ".quickclip-tmp-*.mp4"));
            Assert.False(File.Exists(Path.ChangeExtension(source, ".mp4")));
            Assert.Equal(before, Hash(source));
            Assert.Equal(proofBefore, Hash(proof));
        }
        finally { await jobs.StopAsync(); }
    }

    [Fact]
    public async Task Native_aac_offset_outside_supported_edit_fails_without_publication()
    {
        string source = media.Out("remux-offset-aac.mkv");
        var span = ReplayOverlapMediaTests.Snapshot(media.TwoTracks, source, 1_000_000, 3_000_000);
        string proof = SharedReplayStore.ProofPath(source);
        string before = Hash(source), proofBefore = Hash(proof);
        var plan = await MediaRemux.PlanAsync([source], default);
        Assert.Single(plan.Eligible);
        var jobs = new MediaJobs(new MediaOwnership(), () => 1);
        try
        {
            await foreach (var item in MediaRemux.StageBatchAsync(plan, jobs, default))
            {
                Assert.Equal(MediaJobState.Failed, item.State);
                Assert.Null(item.Stage);
                Assert.Equal("Remux cannot safely represent this AAC priming edit in MP4.", item.Message);
            }
            Assert.Empty(Directory.EnumerateFiles(Path.Combine(AppProfile.LocalDirectory, "media-staging", "remux"), ".quickclip-tmp-*.mp4"));
            Assert.False(File.Exists(Path.ChangeExtension(source, ".mp4")));
            Assert.Equal(before, Hash(source));
            Assert.Equal(proofBefore, Hash(proof));
        }
        finally { await jobs.StopAsync(); }
    }
    [Fact]
    public async Task Stage_handoff_rejects_changed_identity_and_preserves_foreign_occupant()
    {
        string source = await CreateMkvAsync("remux-handoff");
        string before = Hash(source);
        var plan = await MediaRemux.PlanAsync([source], default);
        Assert.Single(plan.Eligible);
        var jobs = new MediaJobs(new MediaOwnership(), () => 1);
        try
        {
            await foreach (var item in MediaRemux.StageBatchAsync(plan, jobs, default))
            {
                Assert.True(item.State == MediaJobState.Completed, item.Message);
                using var staged = Assert.IsType<MediaRemux.StagedRemux>(item.Stage);
                string path = staged.Output.Path;
                string moved = media.Out("remux-handoff-moved.mp4");
                using (var verified = staged.OpenVerifiedOutput())
                {
                    Assert.Equal(staged.Sha256, Convert.ToHexString(await SHA256.HashDataAsync(verified)));
                    Assert.ThrowsAny<IOException>(() => File.Move(path, moved));
                }
                File.Move(path, moved);
                File.Copy(media.TwoTracks, path);
                string foreign = Hash(path);
                Assert.Throws<ExportException>(() => staged.OpenVerifiedOutput());
                staged.Dispose();
                Assert.Equal(foreign, Hash(path));
                Assert.Equal(staged.Sha256, Hash(moved));
                Assert.Equal(before, Hash(source));
                Assert.False(File.Exists(item.Candidate.Destination));
                // This is our disposable fixture occupant, not the stage's file.
                File.Delete(path);
            }
        }
        finally { await jobs.StopAsync(); }
    }

    [Fact]
    public async Task Source_replaced_after_plan_fails_without_creating_public_or_private_output()
    {
        string source = await CreateMkvAsync("remux-stale-source");
        var plan = await MediaRemux.PlanAsync([source], default);
        Assert.Single(plan.Eligible);
        string moved = media.Out("remux-stale-original.mkv");
        File.Move(source, moved);
        File.Copy(media.ThreeTracks, source);
        string[] hashes = new[] { source, moved }.Select(Hash).ToArray();
        var jobs = new MediaJobs(new MediaOwnership(), () => 1);
        try
        {
            await foreach (var item in MediaRemux.StageBatchAsync(plan, jobs, default))
            {
                Assert.Equal(MediaJobState.Failed, item.State);
                Assert.Null(item.Stage);
                Assert.Contains("source file changed", item.Message);
                Assert.False(File.Exists(item.Candidate.Destination));
            }
            Assert.Equal(hashes, new[] { source, moved }.Select(Hash));
        }
        finally { await jobs.StopAsync(); }
    }

    private async Task<string> CreateMkvAsync(string name)
    {
        string path = media.Out(name + ".mkv");
        await MediaFixture.WriteRemuxMkvAsync(path);
        return path;
    }

    private static string Hash(string file) => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(file)));

    private static async Task<string[]> DecodedFrames(string path)
    {
        var (code, output, error) = await Proc.RunAsync(Deps.FFmpeg!,
            ["-v", "error", "-i", path, "-map", "0:v", "-f", "framemd5", "-"]);
        Assert.True(code == 0, error);
        return output.Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Where(line => !line.StartsWith('#')).Select(line => line[(line.LastIndexOf(',') + 1)..].Trim()).ToArray();
    }
}
