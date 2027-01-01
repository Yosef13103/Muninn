using System.Security.Cryptography;
using Muninn.Gallery;
using Muninn.Library;
using Muninn.Media;
using Muninn.Recording;

namespace Muninn.Tests;

[Collection("media")]
public sealed class MediaRemuxTests(MediaFixture media)
{
    private sealed class LargeBox(byte[] header, long length) : MemoryStream(header)
    {
        public override long Length => length;
    }

    [Theory]
    [InlineData(0x80000000L)]
    [InlineData(0xc0000000L)]
    [InlineData(0xffffffffL)]
    public void Large_mdat_uses_unsigned_length_without_reading_payload(long length)
    {
        byte[] header = [0,0,0,0,109,100,97,116];
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(header, (uint)length);
        using var valid = new LargeBox(header, length);
        Assert.Equal("mdat", MediaRemuxAacEdits.Header(valid).Type);
        Assert.Equal(8, valid.Position);
        using var truncated = new LargeBox(header, length - 1);
        Assert.Throws<ExportException>(() => MediaRemuxAacEdits.Header(truncated));
    }

    [Fact]
    public async Task Batched_pcm_hashes_follow_map_order_and_equal_independent_decodes()
    {
        int[] tracks = [2, 0];
        var hashes = await MediaRemuxVerification.DecodedAudioHashes(media.ThreeTracks, "matroska,webm", tracks, default);
        for (int i = 0; i < tracks.Length; i++)
        {
            var pcm = media.Out($"independent-{i}.pcm");
            await MediaFixture.Run(["-i", media.ThreeTracks, "-map", $"0:a:{tracks[i]}", "-c:a", "pcm_s32le", "-f", "s32le", pcm]);
            Assert.Equal(Hash(pcm), hashes[i], ignoreCase: true);
        }
    }

    [Fact]
    public void Per_stream_validation_rejects_missing_duplicate_malformed_or_extra_digests()
    {
        var row = "0,a,SHA256=" + new string('a', 64);
        foreach (var invalid in new[] { row, row + "\n" + row, row + "\n1,v,SHA256=" + new string('a',64),
            row + "\n1,a,SHA256=" + new string('g',64), row + "\n1,a,SHA256=" + new string('a',64) + "\nextra" })
            Assert.Throws<ExportException>(() => MediaRemuxVerification.ParseAudioHashes(invalid, 2));
    }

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
    [InlineData("0.019")]
    [InlineData("0.001")]
    [InlineData("0.021")]
    public async Task Delayed_untrimmed_tracks_keep_all_pcm_and_the_video_relative_clock(string offset)
    {
        string audio = media.Out($"late-{offset}.aac");
        string source = media.Out($"late-{offset}.mkv");
        await MediaFixture.Run(["-f", "lavfi", "-i", "sine=sample_rate=48000:duration=3.83",
            "-c:a", "aac", "-f", "adts", audio]);
        await MediaFixture.Run(["-f", "lavfi", "-i", "testsrc2=size=96x64:rate=60:duration=4",
            "-itsoffset", offset, "-i", audio, "-map", "0:v", "-map", "1:a", "-map", "1:a", "-map", "1:a", "-map", "1:a",
            "-c:v", "libx264", "-bf", "0", "-threads", "2", "-c:a", "copy", "-bsf:a", "aac_adtstoasc", source]);
        string original = Hash(source);
        var plan = await MediaRemux.PlanAsync([source], default);
        var input = Assert.Single(plan.Eligible).Info;
        var jobs = new MediaJobs(new MediaOwnership(), () => 1);
        try
        {
            int seen = 0;
            await foreach (var item in MediaRemux.StageBatchAsync(plan, jobs, default))
            {
                using var stage = item.Stage;
                Assert.True(stage != null, item.Message);
                await MediaRemuxVerification.VerifyAsync(input, stage.Output.Path, default, exactProofClock: true);
                Assert.Equal(await DecodedFrames(source), await DecodedFrames(stage.Output.Path));
                Assert.Equal(await MediaRemuxVerification.DecodedAudioHashes(source, "matroska,webm", [0,1,2,3], default),
                    await MediaRemuxVerification.DecodedAudioHashes(stage.Output.Path, "mov,mp4,m4a,3gp,3g2,mj2", [0,1,2,3], default));
                seen++;
            }
            Assert.Equal(1, seen);
            Assert.Equal(original, Hash(source));
        }
        finally { await jobs.StopAsync(); }
    }

    [Fact]
    public async Task Legacy_untrimmed_aac_preserves_final_decoded_samples_and_shorter_audio_end()
    {
        string audio = media.Out("legacy-no-skip.aac");
        string source = media.Out("legacy-short-audio.mkv");
        await MediaFixture.Run(["-f", "lavfi", "-i", "sine=sample_rate=48000:duration=3.83",
            "-c:a", "aac", "-f", "adts", audio]);
        await MediaFixture.Run(["-f", "lavfi", "-i", "testsrc2=size=96x64:rate=60:duration=4",
            "-i", audio, "-map", "0:v", "-map", "1:a", "-c:v", "libx264", "-threads", "2",
            "-c:a", "copy", "-bsf:a", "aac_adtstoasc", source]);
        string inputHash = Hash(source);
        var plan = await MediaRemux.PlanAsync([source], default);
        Assert.Single(plan.Eligible);
        var jobs = new MediaJobs(new MediaOwnership(), () => 1);
        try
        {
            await foreach (var item in MediaRemux.StageBatchAsync(plan, jobs, default))
            {
                using var staged = item.Stage;
                Assert.True(staged != null, item.Message);
                Assert.Equal(await DecodedFrames(source), await DecodedFrames(staged.Output.Path));
                string originalPcm = media.Out("legacy-original.pcm");
                string remuxedPcm = media.Out("legacy-remuxed.pcm");
                await MediaFixture.Run(["-i", source, "-map", "0:a", "-c:a", "pcm_s32le", "-f", "s32le", originalPcm]);
                await MediaFixture.Run(["-i", staged.Output.Path, "-map", "0:a", "-c:a", "pcm_s32le", "-f", "s32le", remuxedPcm]);
                Assert.Equal(Hash(originalPcm), Hash(remuxedPcm));
                AssertRestoredAudioTails(staged.Output.Path, [remuxedPcm]);
            }
            Assert.Equal(inputHash, Hash(source));
        }
        finally { await jobs.StopAsync(); }
    }

    [Fact]
    public async Task Legacy_untrimmed_aac_restores_every_audio_track_tail_with_consistent_mp4_durations()
    {
        string game = media.Out("legacy-multi-game.aac");
        string chat = media.Out("legacy-multi-chat.aac");
        string source = media.Out("legacy-multi-audio.mkv");
        await MediaFixture.Run(["-f", "lavfi", "-i", "sine=frequency=440:sample_rate=48000:duration=3.83",
            "-c:a", "aac", "-f", "adts", game]);
        await MediaFixture.Run(["-f", "lavfi", "-i", "sine=frequency=660:sample_rate=48000:duration=3.41",
            "-c:a", "aac", "-f", "adts", chat]);
        await MediaFixture.Run(["-f", "lavfi", "-i", "testsrc2=size=96x64:rate=60:duration=4",
            "-i", game, "-i", chat, "-map", "0:v", "-map", "1:a", "-map", "2:a", "-c:v", "libx264", "-threads", "2",
            "-c:a", "copy", "-bsf:a", "aac_adtstoasc", source]);
        string inputHash = Hash(source);
        var plan = await MediaRemux.PlanAsync([source], default);
        Assert.Single(plan.Eligible);
        var jobs = new MediaJobs(new MediaOwnership(), () => 1);
        try
        {
            int staged = 0;
            await foreach (var item in MediaRemux.StageBatchAsync(plan, jobs, default))
            {
                using var stage = item.Stage;
                Assert.True(stage != null, item.Message);
                staged++;
                Assert.Equal(await DecodedFrames(source), await DecodedFrames(stage.Output.Path));
                var pcm = new string[2];
                for (int track = 0; track < pcm.Length; track++)
                {
                    string original = media.Out($"legacy-multi-original-{track}.pcm");
                    pcm[track] = media.Out($"legacy-multi-remuxed-{track}.pcm");
                    await MediaFixture.Run(["-i", source, "-map", $"0:a:{track}", "-c:a", "pcm_s32le", "-f", "s32le", original]);
                    await MediaFixture.Run(["-i", stage.Output.Path, "-map", $"0:a:{track}", "-c:a", "pcm_s32le", "-f", "s32le", pcm[track]]);
                    Assert.Equal(Hash(original), Hash(pcm[track]));
                }
                Assert.NotEqual(new FileInfo(pcm[0]).Length, new FileInfo(pcm[1]).Length);
                AssertRestoredAudioTails(stage.Output.Path, pcm);
            }
            Assert.Equal(1, staged);
            Assert.Equal(inputHash, Hash(source));
        }
        finally { await jobs.StopAsync(); }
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

    [Theory]
    [InlineData("1", true)]
    [InlineData("1.023", true)]
    [InlineData("0.99", false)]
    public async Task Negative_aac_preroll_preserves_exact_samples_or_keeps_the_original(string duration, bool repairable)
    {
        string root = Directory.CreateDirectory(media.Out("negative-aac-" + duration)).FullName;
        string source = Path.Combine(root, "remux-negative-aac-preroll.mkv");
        await MediaFixture.Run(["-f", "lavfi", "-i", "testsrc2=size=96x64:rate=30",
            "-f", "lavfi", "-i", "sine=frequency=300:sample_rate=48000",
            "-f", "lavfi", "-i", "sine=frequency=1700:sample_rate=48000:duration=1", "-t", duration,
            "-map", "0:v", "-map", "1:a", "-map", "2:a", "-c:v", "libx264", "-c:a", "aac",
            "-metadata:s:a:0", "title=Mic", "-metadata:s:a:1", "title=Game", source]);
        string originalHash = Hash(source);
        var plan = await MediaRemux.PlanAsync([source], default);
        var item = Assert.Single(plan.Eligible);
        string raw = media.Out($"unrepaired-{duration}.mp4");
        await MediaFixture.Run(["-copyts", "-start_at_zero", "-i", source, "-map", "0", "-c", "copy",
            "-movflags", "+faststart+use_metadata_tags+write_colr", "-avoid_negative_ts", "disabled",
            "-use_editlist", "1", "-movie_timescale", "1000000", "-metadata:s:a:0", "handler_name=Mic",
            "-metadata:s:a:1", "handler_name=Game", raw]);
        var rejected = await Assert.ThrowsAsync<ExportException>(() =>
            MediaRemuxVerification.VerifyAsync(item.Info, raw, default));
        Assert.Contains("AAC priming or decoded samples changed", rejected.Message);
        var jobs = new MediaJobs(new MediaOwnership(), () => 1);
        try
        {
            await foreach (var result in MediaRemux.StageBatchAsync(plan, jobs, default))
            {
                using var stage = result.Stage;
                // The pinned FFmpeg translates -21 ms to 1008 samples in MP4.
                // The MKV carries a 1024-sample skip, which must survive stream copy.
                if (repairable)
                {
                    Assert.True(result.State == MediaJobState.Completed, result.Message);
                    Assert.NotNull(stage);
                    await MediaRemuxVerification.VerifyAsync(item.Info, stage.Output.Path, default, exactProofClock: true);
                    Assert.Equal(await DecodedFrames(source), await DecodedFrames(stage.Output.Path));
                    continue;
                }
                Assert.Equal(MediaJobState.Failed, result.State);
                Assert.Contains("AAC priming or decoded samples changed", result.Message);
                Assert.Null(stage);
            }
            Assert.Equal(originalHash, Hash(source));
            Assert.False(File.Exists(item.Destination));

            var details = new ClipDetails(DateTimeOffset.UnixEpoch, "AAC fixture")
                { RecordingSessionId = Guid.NewGuid(), RecordedDurationSeconds = 1 };
            ClipDetailsStore.Write(source, details);
            string db = media.Out($"negative-aac-{duration}.sqlite3");
            var index = new LibraryIndex(db, Path.Combine(AppProfile.LocalDirectory, "clip-details"));
            var catalog = new ReplaySegmentCatalog(media.Out($"negative-aac-proof-{duration}.sqlite3"));
            var settings = new AppSettings { ClipsFolder = root };
            var resultOfAutoRemux = await index.RemuxFreshRecordingAsync(item.Source, details, catalog,
                () => settings, jobs, default);
            Assert.NotNull(resultOfAutoRemux);
            if (repairable)
            {
                Assert.True(resultOfAutoRemux.Output == item.Destination, resultOfAutoRemux.Error);
                Assert.Equal(item.Destination, Assert.Single(await new LibraryIndex(db).ReadGalleryAsync(null, null)).Path);
                return;
            }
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
        Assert.Throws<ExportException>(() => MediaRemuxAacEdits.Apply(unrepaired, [new(0, 141, 0, 0)], default));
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
            Assert.Empty(Directory.EnumerateFiles(staging, ".muninn-tmp-*.mp4"));
            Assert.False(File.Exists(Path.ChangeExtension(source, ".mp4")));
            Assert.Equal(before, Hash(source));
            Assert.Equal(proofBefore, Hash(proof));
        }
        finally { await jobs.StopAsync(); }
    }

    [Theory]
    [InlineData("libx264", 1_000_000L)]
    [InlineData("libx265", 1_000_000L)]
    [InlineData("libx264", 2_000_000L)]
    [InlineData("libx264", 7_000_000L)]
    public async Task Native_aac_offset_preserves_packet_clock_stems_and_pcm(string encoder, long firstUs)
    {
        string key = $"{encoder}-{firstUs}";
        string master = media.Out($"remux-offset-master-{key}.mp4");
        string root = Directory.CreateDirectory(media.Out($"remux-offset-library-{key}")).FullName;
        string source = Path.Combine(root, "original.mkv");
        string db = media.Out($"remux-offset-{key}.sqlite3");
        var catalog = new ReplaySegmentCatalog(db + ".sources.sqlite3");
        string proof = catalog.ReserveProofPath();
        await MediaFixture.Run(["-f", "lavfi", "-i", "testsrc2=size=96x64:rate=30:duration=10",
            "-f", "lavfi", "-i", "sine=frequency=300:sample_rate=48000:duration=10",
            "-f", "lavfi", "-i", "sine=frequency=2000:sample_rate=48000:duration=10",
            "-map", "0:v", "-map", "1:a", "-map", "2:a",
            "-c:v", encoder, "-preset", "ultrafast", "-g", "30", "-bf", "0", "-force_key_frames", "1,2,3,4,5,6,7,8,9",
            "-c:a", "aac", "-aac_pns", "0", "-ac:a:0", "2",
            "-metadata:s:a:0", "handler_name=QuickClip Full Mix", "-metadata:s:a:1", "handler_name=Game",
            master]);
        // At the 1 s keyframe, the first AAC packet is 128 samples late.
        // Other keyframes exercise larger positive sub-frame recording phases.
        var span = ReplayOverlapMediaTests.Snapshot(master, source, firstUs, firstUs + 2_000_000,
            proofPath: proof);
        Assert.Equal(firstUs, span.First);
        var original = MediaSource.Capture(source);
        var session = Guid.NewGuid();
        var receipt = new ReplaySaveReceipt(source, "Fixture", session, 2, null, TimeSpan.Zero,
            TimeSpan.FromTicks(span.First * 10), TimeSpan.FromTicks(span.Last * 10), 17, 17,
            DateTimeOffset.UnixEpoch.AddTicks(span.First * 10), []) { VideoOutput = new(96, 64, 30) };
        Assert.NotNull(catalog.Register(receipt, MediaSource.Capture(proof), original.Stamp, standard: true));
        ClipDetailsStore.Write(source, new(receipt.CapturedAt!.Value, "Fixture") { RecordingSessionId = session });
        string before = Hash(source), proofBefore = Hash(proof);
        var plan = await MediaRemux.PlanAsync([source], default);
        Assert.True(plan.Rejected.Length == 0, string.Join("; ", plan.Rejected.Select(r => r.Reason)));
        var candidate = Assert.Single(plan.Eligible);
        using (var verification = await MediaRemuxVerification.ReadSourceAsync(candidate.Info, default))
        {
            Assert.Equal(2, verification.PrimingEdits.Length);
            Assert.All(verification.PrimingEdits, edit => Assert.True(edit.FirstPts > 0 && edit.LeadGap));
        }
        var jobs = new MediaJobs(new MediaOwnership(), () => 1);
        try
        {
            int completed = 0;
            await foreach (var item in MediaRemux.StageBatchAsync(plan, jobs, default))
            {
                Assert.True(item.State == MediaJobState.Completed, item.Message);
                using var staged = Assert.IsType<MediaRemux.StagedRemux>(item.Stage);
                var output = await MediaInfo.ProbeAsync(staged.Output.Path);
                Assert.Equal(["QuickClip Full Mix", "Game"], output.Audio.Select(track => track.Title));
                Assert.Equal([true, false], output.Audio.Select(track => track.IsDefault));
                // Exact proof-clock verification checks compressed packet hashes,
                // projected timestamps, skip counts and decoded PCM for both stems.
                await MediaRemuxVerification.VerifyAsync(candidate.Info, staged.Output.Path, default, exactProofClock: true);
                Assert.Equal(await DecodedFrames(source), await DecodedFrames(staged.Output.Path));
                for (int ordinal = 0; ordinal < 2; ordinal++)
                    Assert.Equal(await DecodedAudioClock(source, ordinal, 1000),
                        await DecodedAudioClock(staged.Output.Path, ordinal, 48000));
                foreach (string seek in new[] { "0.275", "1.275" })
                {
                    async Task<string> SeekFrame(string path)
                    {
                        var (code, stdout, stderr) = await Proc.RunAsync(Deps.FFmpeg!,
                            ["-v", "error", "-ss", seek, "-i", path, "-map", "0:v:0",
                                "-frames:v", "1", "-f", "hash", "-hash", "sha256", "-"]);
                        Assert.True(code == 0, stderr);
                        Assert.StartsWith("SHA256=", stdout);
                        return stdout.Trim();
                    }
                    Assert.Equal(await SeekFrame(source), await SeekFrame(staged.Output.Path));
                }
                var binding = await MediaRemuxProof.VerifyRetainedSourceAsync(staged, candidate.Source,
                    MediaSource.Capture(proof), 17, span.First, span.Last, default);
                Assert.Equal(before, binding.OriginalSha256);
                Assert.Equal(proofBefore, binding.ProofSha256);
                Assert.Equal(staged.Sha256, binding.StageSha256);
                completed++;
            }
            Assert.Equal(1, completed);
            Assert.Empty(Directory.EnumerateFiles(Path.Combine(AppProfile.LocalDirectory, "media-staging", "remux"), ".muninn-tmp-*.mp4"));
            Assert.False(File.Exists(Path.ChangeExtension(source, ".mp4")));
            Assert.Equal(before, Hash(source));
            Assert.Equal(proofBefore, Hash(proof));
            if (encoder == "libx264" && firstUs == 1_000_000)
            {
                // Actual publication and safe retry of a failed replacement:
                // use a fresh indexed plan rather than replaying a stale job closure.
                var settings = new AppSettings { ClipsFolder = root, EnableLibraryIndex = true };
                var index = new LibraryIndex(db, Path.Combine(AppProfile.LocalDirectory, "clip-details"));
                var rootId = await index.RegisterRootAsync(root);
                await index.ReconcileAsync(rootId);
                var row = Assert.Single(await index.ReadGalleryAsync(rootId, null));
                var firstPlan = await index.PlanRemuxAsync(catalog, () => settings, [row.Details.IndexId!.Value], default);
                Assert.Empty(firstPlan.Rejected);
                var item = Assert.Single(firstPlan.Eligible);
                var failed = await MediaRemux.ReplaceOneAsync(item.Media, item.SourceSha256, jobs,
                    (_, _, _) => throw new LibraryConflictException("Injected publication failure."), default);
                Assert.Equal(MediaJobState.Failed, failed.State);
                Assert.False(failed.CanReveal);
                Assert.False(failed.CanRetry);
                original.Verify();
                Assert.Equal(before, Hash(source));
                Assert.False(File.Exists(item.Media.Destination));
                Assert.Equal(source, Assert.Single(await index.ReadGalleryAsync(rootId, null)).Path);
                var reopened = new LibraryIndex(db);
                var retry = await reopened.PlanRemuxAsync(catalog, () => settings, [row.Details.IndexId!.Value], default);
                Assert.Empty(retry.Rejected);
                Assert.Single(retry.Eligible);
                var results = new List<LibraryIndex.RemuxResult>();
                await foreach (var result in reopened.RemuxBatchAsync(retry, catalog, () => settings, jobs, default))
                    results.Add(result);
                var done = Assert.Single(results);
                Assert.True(done.Output != null, done.Error);
                var success = Assert.Single(jobs.Snapshot(), j => j.State == MediaJobState.Completed && j.CanReveal);
                Assert.Equal(done.Output, success.Output);
                Assert.False(File.Exists(source));
                var after = Assert.Single(await reopened.ReadGalleryAsync(rootId, null));
                Assert.Equal(row.Details.IndexId, after.Details.IndexId);
                Assert.Equal(done.Output, after.Path);
                var retained = Assert.Single(await reopened.ReadRemuxProofBindingsAsync([done.Output!], null, default));
                Assert.Equal(before, Hash(retained.Retained.Path));
                Assert.Equal(proofBefore, Hash(proof));
                Assert.Equal(await DecodedFrames(retained.Retained.Path), await DecodedFrames(done.Output!));
            }
        }
        finally { await jobs.StopAsync(); }
    }

    private static async Task<(long Millisecond, int Samples)[]> DecodedAudioClock(string path, int ordinal, int clock)
    {
        var (code, stdout, stderr) = await Proc.RunAsync(Deps.FFprobe!,
            ["-v", "error", "-select_streams", $"a:{ordinal}", "-show_frames",
                "-show_entries", "frame=pts,nb_samples", "-of", "compact=p=0", path]);
        Assert.True(code == 0, stderr);
        return stdout.Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(line =>
        {
            var fields = line.Trim().Split('|').Select(f => f.Split('=', 2)).ToDictionary(f => f[0], f => f[1]);
            long pts = long.Parse(fields["pts"], System.Globalization.CultureInfo.InvariantCulture);
            int samples = int.Parse(fields["nb_samples"], System.Globalization.CultureInfo.InvariantCulture);
            Assert.True(pts >= 0);
            return ((pts * 1000 + clock / 2) / clock, samples);
        }).ToArray();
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

    private sealed record Mp4Track(string Handler, long Duration, uint MediaScale, long MediaDuration,
        (uint Count, uint Delta)[] Stts, uint Samples, (long Duration, long MediaTime, uint Rate)[] Edits);

    // Independent atom reader: each restored mono AAC track must end on a whole 1024-sample frame and keep
    // mdhd/stts/stsz, the single edit, tkhd and mvhd mutually consistent with the decoded sample count.
    private static void AssertRestoredAudioTails(string mp4, string[] monoPcm)
    {
        byte[] data = File.ReadAllBytes(mp4);
        var top = Mp4Boxes(data, 0, data.Length).ToArray();
        Assert.Equal("ftyp", top[0].Type);
        var moov = Assert.Single(top, box => box.Type == "moov");
        var mvhd = Mp4Child(data, moov, "mvhd");
        bool movieV1 = data[mvhd.Body] == 1;
        uint movieScale = Mp4U32(data, mvhd.Body + (movieV1 ? 20 : 12));
        long movieDuration = movieV1 ? (long)Mp4U64(data, mvhd.Body + 24) : Mp4U32(data, mvhd.Body + 16);
        var tracks = Mp4Boxes(data, moov.Body, moov.End).Where(box => box.Type == "trak").Select(trak =>
        {
            var tkhd = Mp4Child(data, trak, "tkhd");
            bool trackV1 = data[tkhd.Body] == 1;
            long duration = trackV1 ? (long)Mp4U64(data, tkhd.Body + 28) : Mp4U32(data, tkhd.Body + 20);
            var mdia = Mp4Child(data, trak, "mdia");
            var mdhd = Mp4Child(data, mdia, "mdhd");
            bool mediaV1 = data[mdhd.Body] == 1;
            uint scale = Mp4U32(data, mdhd.Body + (mediaV1 ? 20 : 12));
            long mediaDuration = mediaV1 ? (long)Mp4U64(data, mdhd.Body + 24) : Mp4U32(data, mdhd.Body + 16);
            string handler = System.Text.Encoding.ASCII.GetString(data, Mp4Child(data, mdia, "hdlr").Body + 8, 4);
            var stbl = Mp4Child(data, Mp4Child(data, mdia, "minf"), "stbl");
            var stts = Mp4Child(data, stbl, "stts");
            var entries = Enumerable.Range(0, (int)Mp4U32(data, stts.Body + 4))
                .Select(i => (Mp4U32(data, stts.Body + 8 + i * 8), Mp4U32(data, stts.Body + 12 + i * 8))).ToArray();
            uint samples = Mp4U32(data, Mp4Child(data, stbl, "stsz").Body + 8);
            var edits = Array.Empty<(long, long, uint)>();
            var edts = Mp4Boxes(data, trak.Body, trak.End).Where(box => box.Type == "edts").ToArray();
            if (edts.Length == 1)
            {
                var elst = Mp4Child(data, edts[0], "elst");
                bool editV1 = data[elst.Body] == 1;
                int size = editV1 ? 20 : 12;
                edits = Enumerable.Range(0, (int)Mp4U32(data, elst.Body + 4)).Select(i =>
                {
                    int p = elst.Body + 8 + i * size;
                    return editV1
                        ? ((long)Mp4U64(data, p), (long)Mp4U64(data, p + 8), Mp4U32(data, p + 16))
                        : ((long)Mp4U32(data, p), (long)(int)Mp4U32(data, p + 4), Mp4U32(data, p + 8));
                }).ToArray();
            }
            return new Mp4Track(handler, duration, scale, mediaDuration, entries, samples, edits);
        }).ToArray();

        Assert.Equal(tracks.Max(track => track.Duration), movieDuration);
        var audio = tracks.Where(track => track.Handler == "soun").ToArray();
        Assert.Equal(monoPcm.Length, audio.Length);
        for (int i = 0; i < audio.Length; i++)
        {
            var track = audio[i];
            Assert.Equal(48000u, track.MediaScale);
            Assert.Equal(track.Samples, (uint)track.Stts.Sum(entry => (long)entry.Count));
            Assert.Equal(track.MediaDuration, track.Stts.Sum(entry => (long)entry.Count * entry.Delta));
            // Legacy millisecond packet clocks give 1008/1056-sample deltas; only the final frame is restored.
            Assert.All(track.Stts, entry => Assert.InRange(entry.Delta, 1024u - 48, 1024u + 48));
            Assert.Equal((1u, 1024u), track.Stts[^1]);
            Assert.Equal(track.Samples * 1024L, new FileInfo(monoPcm[i]).Length / sizeof(int));
            var edit = Assert.Single(track.Edits);
            Assert.Equal(0, edit.MediaTime);
            Assert.Equal(0x10000u, edit.Rate);
            Assert.Equal(track.Duration, edit.Duration);
            long expected = track.MediaDuration * movieScale;
            long floor = expected / 48000;
            Assert.InRange(track.Duration, floor, floor + (expected % 48000 == 0 ? 0 : 1));
        }
    }

    private static IEnumerable<(string Type, int Body, int End)> Mp4Boxes(byte[] data, int start, int end)
    {
        for (int p = start; p + 8 <= end;)
        {
            long size = Mp4U32(data, p);
            int header = 8;
            if (size == 1) { size = (long)Mp4U64(data, p + 8); header = 16; }
            else if (size == 0) size = end - p;
            Assert.InRange(size, header, end - p);
            yield return (System.Text.Encoding.ASCII.GetString(data, p + 4, 4), p + header, (int)(p + size));
            p += (int)size;
        }
    }

    private static (string Type, int Body, int End) Mp4Child(byte[] data, (string Type, int Body, int End) parent, string type) =>
        Assert.Single(Mp4Boxes(data, parent.Body, parent.End), box => box.Type == type);

    private static uint Mp4U32(byte[] data, int offset) => System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(offset, 4));

    private static ulong Mp4U64(byte[] data, int offset) => System.Buffers.Binary.BinaryPrimitives.ReadUInt64BigEndian(data.AsSpan(offset, 8));

    private static async Task<string[]> DecodedFrames(string path)
    {
        var (code, output, error) = await Proc.RunAsync(Deps.FFmpeg!,
            // Passthrough keeps every decoded frame; default VFR drops colliding millisecond clocks.
            ["-v", "error", "-i", path, "-map", "0:v", "-fps_mode", "passthrough", "-f", "framemd5", "-"]);
        Assert.True(code == 0, error);
        return output.Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Where(line => !line.StartsWith('#')).Select(line => line[(line.LastIndexOf(',') + 1)..].Trim()).ToArray();
    }
}
