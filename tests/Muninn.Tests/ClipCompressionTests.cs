using System.Security.Cryptography;
using Muninn.Gallery;
using Muninn.Library;
using Muninn.Media;
using Outcome = Muninn.Library.LibraryIndex.CompressionOutcome;

namespace Muninn.Tests;

/// <summary>Idle compression on synthetic clips: a compressed clip is still the same library clip, its original stays
/// restorable until accepted, and anything unsuitable, busy or interrupted leaves the clip byte-for-byte unchanged.</summary>
[Collection("media")]
public sealed class ClipCompressionTests(MediaFixture media)
{
    private const string Wasteful = "-c:v libx264 -preset ultrafast -qp 2 -pix_fmt yuv420p";

    private sealed record Sample(string Root, string Clip, string Original, string Journal, LibraryIndex Index, Guid RootId, AppSettings Settings)
    {
        internal EditorReplacement Replacement(Func<string, bool>? halt = null) =>
            new(Journal, _ => EditorReplacement.PrepareStorage(Root)) { Halt = halt, Rebind = Index.RebindReplacedMediaAsync };
        internal Task Scan() => Index.ReconcileAsync(RootId);
        internal async Task<LibraryIndex.GalleryRow> Row() => Assert.Single(await Index.ReadGalleryAsync(RootId, null));
        internal string[] Stored() => Directory.GetFiles(EditorReplacement.PrepareStorage(Root));
    }

    private static string Hash(string path) => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path)));

    private static Task Encode(string path, string video, string picture = "testsrc2=size=640x360:rate=30:duration=2", string sound = "-c:a aac") =>
        MediaFixture.Run(["-f", "lavfi", "-i", picture, "-f", "lavfi", "-i", "sine=frequency=300:sample_rate=48000:duration=2",
            "-f", "lavfi", "-i", "sine=frequency=2000:sample_rate=48000:duration=2", "-map", "0:v", "-map", "1:a", "-map", "2:a",
            .. video.Split(' '), "-colorspace", "bt709", .. sound.Split(' '), "-metadata", "MUNINN_TEST=kept",
            "-metadata:s:a:0", "title=Mic", "-metadata:s:a:0", "handler_name=Mic", "-metadata:s:a:1", "title=Desktop Audio",
            "-metadata:s:a:1", "handler_name=Desktop Audio", "-disposition:a:0", "default", "-disposition:a:1", "0",
            "-movflags", "+faststart+use_metadata_tags", path]);

    private async Task<Sample> Create(string video = Wasteful, string picture = "testsrc2=size=640x360:rate=30:duration=2")
    {
        string name = Guid.NewGuid().ToString("N")[..8];
        string root = Directory.CreateDirectory(media.Out("compress-" + name)).FullName;
        string clip = Path.Combine(root, "clip.mp4");
        await Encode(clip, video, picture);
        ClipDetailsStore.Write(clip, Details());
        var index = new LibraryIndex(media.Out(name + ".sqlite3"), Path.Combine(AppProfile.LocalDirectory, "clip-details"));
        var id = await index.RegisterRootAsync(root);
        await index.ReconcileAsync(id);
        return new(root, clip, Hash(clip), media.Out(name + "-replacements"), index, id, new() { ClipsFolder = root });
    }

    private static readonly Guid Session = Guid.NewGuid();
    private static ClipDetails Details(double offset = 0) => new(DateTimeOffset.UnixEpoch.AddDays(7).AddSeconds(offset), "Fixture", "Original")
        { GameId = "steam:220", RecordingSessionId = Session, RecordedDurationSeconds = 2 };

    private static async Task<(LibraryIndex.CompressionResult Result, MediaJobView[] Jobs)> Compress(Sample f,
        EditorReplacement? replacement = null, Func<bool>? mustStop = null, bool lastAttempt = false, bool cancel = false)
    {
        var jobs = new MediaJobs(MediaOwnership.Current, () => 1);
        using var stop = new CancellationTokenSource();
        try
        {
            var result = await f.Index.CompressRecordingAsync(MediaSource.Capture(f.Clip), () => f.Settings, replacement ?? f.Replacement(),
                jobs, lastAttempt, mustStop ?? (() => false), stop.Token, request =>
                {
                    var submitted = jobs.Submit(request);
                    if (cancel) stop.Cancel();
                    return submitted;
                });
            return (result, jobs.Snapshot());
        }
        finally { await jobs.StopAsync(); }
    }

    [Theory]
    [InlineData("h264", Wasteful)]
    [InlineData("hevc", "-c:v libx265 -preset ultrafast -x265-params qp=2:log-level=error -tag:v hvc1 -pix_fmt yuv420p")]
    public async Task Compressed_clip_keeps_its_library_identity_sound_and_tags_and_can_be_undone(string codec, string video)
    {
        var f = await Create(video);
        var row = await f.Row();
        await f.Index.SaveGalleryDetailsAsync(new(row.Path, row.Stamp, row.Details), row.Details with
            { Title = "Edited title", IsFavorite = true, Tags = ["Fixture tag"], Bookmarks = [new(.3, "Mark")] }, default);
        row = await f.Row();
        var collection = await f.Index.CreateCollectionAsync(new(Guid.NewGuid(), "Fixture collection", "steam:220", null, null));
        await f.Index.AssignCollectionAsync(new(row.Path, row.Stamp, row.Details) { Source = MediaSource.Capture(f.Clip).Stamp }, collection.Id);
        var original = MediaSource.Capture(f.Clip);
        var before = await MediaInfo.ProbeAsync(f.Clip);
        var sound = await MediaRemuxVerification.DecodedAudioHashes(f.Clip, ClipCompression.Formats, [0, 1], default);
        var replacement = f.Replacement();

        var (result, jobs) = await Compress(f, replacement);

        Assert.True(result.Outcome == Outcome.Completed, result.Reason);
        Assert.Equal(MediaJobState.Completed, Assert.Single(jobs).State);
        Assert.Equal(MediaSource.Capture(f.Clip), result.Output);
        Assert.InRange(result.Output!.Stamp.Bytes, 1, (long)(original.Stamp.Bytes * .8));
        var after = await MediaInfo.ProbeAsync(f.Clip);
        Assert.Equal(codec, after.Video!.Codec);
        Assert.Equal((before.Video!.Width, before.Video.Height, before.Video.ColorSpace), (after.Video.Width, after.Video.Height, after.Video.ColorSpace));
        Assert.Equal(["Mic", "Desktop Audio"], after.Audio.Select(a => a.Title));
        var keptSound = await MediaRemuxVerification.DecodedAudioHashes(f.Clip, ClipCompression.Formats, [0, 1], default);
        Assert.Equal(sound, keptSound);
        var (_, tags, _) = await Proc.RunAsync(Deps.FFprobe!, ["-v", "error", "-show_entries", "format_tags=MUNINN_TEST", "-of", "csv=p=0", f.Clip]);
        Assert.Equal("kept", tags.Trim());

        async Task SameClip()
        {
            await f.Scan();
            var now = await f.Row();
            Assert.Equal(row.Details.IndexId, now.Details.IndexId);
            Assert.Equal("Edited title", now.Details.Title);
            Assert.True(now.Details.IsFavorite);
            Assert.Equal(["Fixture tag"], now.Details.Tags);
            Assert.Equal(collection.Id, now.Details.Collection?.Id);
            Assert.Equal(row.Details.Bookmarks.Single(), Assert.Single(now.Details.Bookmarks));
        }
        await SameClip();
        Assert.Equal(f.Original, Hash(Assert.Single(f.Stored())));
        var kept = replacement.AutomaticOriginals();
        Assert.Equal((1, original.Stamp.Bytes, original.Stamp.Bytes - result.Output.Stamp.Bytes), (kept.Count, kept.Bytes, kept.Saved));
        // Compressing it again finds nothing worth doing.
        Assert.Equal(Outcome.Skipped, (await Compress(f, replacement)).Result.Outcome);

        var receipt = Assert.Single(replacement.Available(_ => true));
        replacement.Undo(receipt, default);
        await replacement.ReconcileIndexAsync(receipt, (_, _, _) => f.Scan(), default);
        Assert.Equal(f.Original, Hash(f.Clip));
        await SameClip();
        Assert.Equal(0, replacement.AutomaticOriginals().Count);
    }

    [Theory]
    [InlineData("codec", "-c:v libsvtav1 -preset 12 -crf 20 -pix_fmt yuv420p", "testsrc2=size=640x360:rate=30:duration=2")]
    [InlineData("color", "-c:v libx265 -preset ultrafast -x265-params qp=2:log-level=error -tag:v hvc1 -pix_fmt yuv420p10le", "testsrc2=size=640x360:rate=30:duration=2")]
    [InlineData("already-efficient", "-c:v libx264 -preset ultrafast -crf 30 -pix_fmt yuv420p", "color=c=navy:size=640x360:rate=30:duration=2")]
    public async Task Unsuitable_media_is_left_alone(string reason, string video, string picture)
    {
        var f = await Create(video, picture);
        var (result, jobs) = await Compress(f);
        Assert.Equal((Outcome.Skipped, reason), (result.Outcome, result.Reason));
        Assert.Empty(jobs);
        Assert.Equal(f.Original, Hash(f.Clip));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Edited_and_overlapping_clips_are_left_alone(bool edited)
    {
        var f = await Create();
        if (edited) await f.Index.SaveEditDraftAsync(f.Clip, MediaSource.Capture(f.Clip).Stamp, null, new ClipEditDraft(.1, .8, .4, true, [], null));
        else
        {
            string other = Path.Combine(f.Root, "overlap.mp4");
            File.Copy(f.Clip, other);
            ClipDetailsStore.Write(other, Details(offset: 1));
            await f.Scan();
        }
        var (result, jobs) = await Compress(f);
        Assert.Equal(Outcome.Skipped, result.Outcome);
        Assert.Empty(jobs);
        Assert.Equal(f.Original, Hash(f.Clip));
    }

    [Theory]
    [InlineData("activity")]
    [InlineData("playback")]
    [InlineData("cancel")]
    [InlineData("edit")]
    public async Task Interrupted_work_changes_nothing_and_adds_no_job_row(string cause)
    {
        var f = await Create();
        var source = MediaSource.Capture(f.Clip);
        using var playing = cause == "playback"
            ? Assert.IsAssignableFrom<IDisposable>(MediaOwnership.Current.TryAcquirePlayback(source, (await f.Row()).Details.IndexId!.Value)) : null;
        bool MustStop()
        {
            // Last check before the swap: an edit started during the encode must win.
            if (cause == "edit")
                f.Index.SaveEditDraftAsync(f.Clip, source.Stamp, null, new ClipEditDraft(.1, .8, .4, true, [], null)).GetAwaiter().GetResult();
            return cause == "activity";
        }
        var (result, jobs) = await Compress(f, mustStop: MustStop, lastAttempt: true, cancel: cause == "cancel");
        Assert.Equal(cause == "edit" ? Outcome.Skipped : Outcome.Interrupted, result.Outcome);
        Assert.Empty(jobs);
        Assert.Equal(f.Original, Hash(f.Clip));
        Assert.Equal(source, MediaSource.Capture(f.Clip));
        Assert.Empty(f.Stored());
    }

    [Theory]
    [InlineData("original-retired", false)]
    [InlineData("output-published", true)]
    public async Task Power_loss_during_the_swap_recovers_one_exact_version_as_the_same_clip(string phase, bool compressed)
    {
        var f = await Create();
        var id = (await f.Row()).Details.IndexId;
        var (result, _) = await Compress(f, f.Replacement(at => at == phase));
        Assert.Equal(Outcome.Failed, result.Outcome);

        var restarted = f.Replacement();
        if (phase == "output-published")
        {
            // Background indexing can run before the first window opens its recovery panel.
            await restarted.RebindBeforeScanAsync(path => path == f.Clip, default);
            await f.Scan();
            Assert.Equal(id, (await f.Row()).Details.IndexId);
        }
        restarted.RecoverAll(_ => true);
        await restarted.RecoverIndexAsync(_ => true, (_, _, _) => f.Scan(), default);

        Assert.Equal(id, (await f.Row()).Details.IndexId);
        Assert.Equal(compressed, Hash(f.Clip) != f.Original);
        if (compressed) Assert.Equal(f.Original, Hash(Assert.Single(f.Stored())));
        Assert.Equal(compressed ? 1 : 0, restarted.AutomaticOriginals().Count);
    }

    [Fact]
    public async Task Only_the_last_failure_is_shown_as_a_failed_job()
    {
        var f = await Create();
        EditorReplacement Broken() => f.Replacement(at => at == "receipt");
        Assert.Empty((await Compress(f, Broken())).Jobs);
        var (result, jobs) = await Compress(f, Broken(), lastAttempt: true);
        Assert.Equal(Outcome.Failed, result.Outcome);
        Assert.Equal(MediaJobState.Failed, Assert.Single(jobs).State);
        Assert.Equal(f.Original, Hash(f.Clip));
    }

    [Theory]
    [InlineData("-c:v libx264 -crf 24 -pix_fmt yuv420p", "-c:a aac -af volume=0.5", false)]
    [InlineData("-c:v libx264 -crf 24 -pix_fmt yuv420p -r 15", "-c:a aac", false)]
    [InlineData("-c:v libx264 -crf 24 -pix_fmt yuv420p -vf scale=320:180", "-c:a aac", false)]
    [InlineData("-c:v libx264 -crf 51 -pix_fmt yuv420p", "-c:a aac", true)]
    public async Task Verification_rejects_changed_sound_frames_size_and_visible_loss(string video, string sound, bool picture)
    {
        string name = Guid.NewGuid().ToString("N")[..8], source = media.Out(name + "-a.mp4"), output = media.Out(name + "-b.mp4");
        await Encode(source, Wasteful);
        await Encode(output, video, sound: sound);
        var before = await MediaInfo.ProbeAsync(source, default, localOnly: true, formatWhitelist: ClipCompression.Formats, verifyCodecData: true);
        var error = await Record.ExceptionAsync(() => ClipCompression.VerifyAsync(before, output, default));
        if (picture) Assert.Equal("visible-loss", Assert.IsType<ClipCompression.NotWorthwhileException>(error).Message);
        else Assert.IsType<ExportException>(error);
    }

    private sealed class Acceptance
    {
        internal readonly string Root;
        internal readonly EditorReplacement Replacement;
        internal Acceptance(string root)
        {
            Root = Directory.CreateDirectory(root).FullName;
            Replacement = new(Path.Combine(Root, "journal"), _ => EditorReplacement.PrepareStorage(Root));
        }
        internal async Task<EditorReplacement.Receipt> Replace(string name, bool automatic = true, bool indexed = true)
        {
            string clip = Path.Combine(Root, name), stage = Path.Combine(Replacement.StagingDirectory(clip), ".muninn-tmp-" + Guid.NewGuid().ToString("N") + ".mp4");
            File.WriteAllBytes(clip, RandomNumberGenerator.GetBytes(5000));
            File.WriteAllBytes(stage, RandomNumberGenerator.GetBytes(3000));
            var receipt = Replacement.Commit(MediaSource.Capture(clip), clip, stage, Details(), Details(), default, automatic: automatic);
            if (indexed) await Replacement.ReconcileIndexAsync(receipt, (_, _, _) => Task.CompletedTask, default);
            return receipt;
        }
    }
    private Acceptance Accepting() => new(media.Out("accept-" + Guid.NewGuid().ToString("N")[..8]));

    [Fact]
    public async Task Accepting_removes_only_the_receipts_that_were_shown()
    {
        var f = Accepting();
        var shownClip = await f.Replace("shown.mp4");
        var edited = await f.Replace("edited.mp4", automatic: false);
        var shown = f.Replacement.AutomaticOriginals();
        Assert.Equal([shownClip.Id], shown.Receipts);
        Assert.Equal((5000L, 2000L), (shown.Bytes, shown.Saved));
        // Finished while the confirmation was open.
        var later = await f.Replace("later.mp4");
        string result = Hash(shownClip.Output);

        Assert.Equal(1, f.Replacement.AcceptAutomatic(shown.Receipts));

        Assert.False(File.Exists(shownClip.Backup));
        Assert.Equal(result, Hash(shownClip.Output));
        Assert.True(File.Exists(later.Backup));
        Assert.True(File.Exists(edited.Backup));
        Assert.Equal([later.Id], f.Replacement.AutomaticOriginals().Receipts);
        Assert.Equal(new[] { edited.Id, later.Id }.Order(), f.Replacement.Available(_ => true).Select(r => r.Id).Order());
        Assert.False(f.Replacement.HasFolderMoveDependency(shownClip.Output, Path.Combine(f.Root, "moved.mp4")));
        Assert.Throws<ExportException>(() => f.Replacement.Undo(shownClip, default));
        Assert.Equal(result, Hash(shownClip.Output));
        // Repeating the same acceptance, or naming an editor receipt, deletes nothing more.
        Assert.Equal(0, f.Replacement.AcceptAutomatic([.. shown.Receipts, edited.Id]));
        Assert.True(File.Exists(edited.Backup));
    }

    [Theory]
    [InlineData("changed")]
    [InlineData("missing")]
    [InlineData("undone")]
    [InlineData("unindexed")]
    public async Task Accepting_keeps_the_original_unless_its_exact_compressed_clip_is_in_place(string state)
    {
        var f = Accepting();
        var receipt = await f.Replace("clip.mp4", indexed: state != "unindexed");
        string original = Hash(receipt.Backup);
        if (state == "changed") File.AppendAllText(receipt.Output, "changed after the prompt opened");
        if (state == "missing") File.Delete(receipt.Output);
        if (state == "undone") f.Replacement.Undo(receipt, default);

        Assert.Equal(0, f.Replacement.AcceptAutomatic([receipt.Id]));

        Assert.Equal(original, Hash(state == "undone" ? receipt.Original : receipt.Backup));
        Assert.Empty(f.Replacement.AutomaticOriginals().Receipts);
    }

    [Fact]
    public async Task An_acceptance_interrupted_by_a_locked_original_can_be_finished()
    {
        var f = Accepting();
        var receipt = await f.Replace("clip.mp4");
        using (File.Open(receipt.Backup, FileMode.Open, FileAccess.Read, FileShare.Read))
            Assert.Equal(0, f.Replacement.AcceptAutomatic([receipt.Id]));
        Assert.True(File.Exists(receipt.Backup));
        Assert.Equal(1, f.Replacement.AcceptAutomatic(f.Replacement.AutomaticOriginals().Receipts));
        Assert.False(File.Exists(receipt.Backup));
        Assert.Empty(f.Replacement.Inventory(_ => true));
    }

    [Fact]
    public void Frame_scores_come_only_from_the_overall_value() =>
        Assert.Equal([0.998524, 1.0], ClipCompression.ParseSsim(
            "n:1 Y:0.900000 U:0.910000 V:0.920000 All:0.998524 (28.309)\nn:2 Y:1.000000 U:1.000000 V:1.000000 All:1.000000 (inf)\n"));
}
