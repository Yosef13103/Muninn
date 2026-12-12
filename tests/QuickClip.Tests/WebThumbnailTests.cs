using QuickClip.Gallery;
using QuickClip.Media;
using QuickClip.Recording;
using QuickClip.Web;

namespace QuickClip.Tests;

[Collection("media")]
public sealed class WebThumbnailTests(MediaFixture media)
{
    private static LibraryPageService Library(string path, string root, double duration,
        SessionMediaRegistry? registry = null, Func<string, bool>? eligible = null,
        Func<string, CancellationToken, Task<MediaInfo>>? probe = null)
    {
        var file = new FileInfo(path);
        var captured = new DateTimeOffset(file.CreationTimeUtc);
        var clip = new ClipItem(file, new ClipDetails(captured, "Fixture", "thumbnail"), new ClipHeader(duration, captured));
        return new LibraryPageService(_ => Task.FromResult(new LibrarySnapshot([clip], 1)), () => 1,
            c => MediaSource.Capture(c.Path), registry ?? new SessionMediaRegistry(), () => [root],
            probe: probe, isEligible: eligible, thumbnails: true);
    }

    private static async Task<ClipDto> Card(LibraryPageService library)
        => (await library.PageAsync(new(0, 10, "", true, false), 1, CancellationToken.None)).Items.Single();

    [Theory]
    [InlineData("https://muninn-media.invalid/media/thumbnail/m_0123456789abcdef0123456789abcdef/480.jpg", true)]
    [InlineData("https://muninn-media.invalid/media/thumbnail/m_0123456789abcdef0123456789abcdef/720.jpg", true)]
    [InlineData("https://muninn-media.invalid/media/thumbnail/m_0123456789abcdef0123456789abcdef/960.jpg", true)]
    [InlineData("https://muninn-media.invalid/media/thumbnail/m_0123456789abcdef0123456789abcdef/100000.jpg", false)]
    [InlineData("https://muninn-media.invalid/media/thumbnail/m_0123456789abcdef0123456789abcdef/480.jpg?x=1", false)]
    [InlineData("https://muninn-media.invalid/media/thumbnail/../480.jpg", false)]
    [InlineData("https://muninn-media.invalid/media/thumbnail/m_%2f23456789abcdef0123456789abcdef/480.jpg", false)]
    [InlineData("https://muninn-media.invalid.evil/media/thumbnail/m_0123456789abcdef0123456789abcdef/480.jpg", false)]
    [InlineData("file:///C:/private.jpg", false)]
    public void OnlyCanonicalOpaqueThumbnailRoutesAreAccepted(string url, bool accepted)
        => Assert.Equal(accepted, WebThumbnailRoute.TryParse(url, out _, out _));

    [Fact]
    public async Task ActualThumbnailIsBoundToCurrentVerifiedMediaAndReusedAcrossSessions()
    {
        string path = media.Out("web-thumbnail-source.mp4");
        File.Copy(media.TwoTracks, path);
        bool eligible = true;
        var library = Library(path, media.Dir, 6, eligible: _ => eligible);
        var card = await Card(library);
        Assert.Equal(WebThumbnailRoute.Url(card.Id, 480), card.ThumbnailUrl);
        var bytes = await library.ThumbnailAsync(card.Id, 480, CancellationToken.None);
        Assert.NotNull(bytes);
        Assert.True(bytes.Length > 100);
        using (var stream = new MemoryStream(bytes))
        {
            var decoder = new System.Windows.Media.Imaging.JpegBitmapDecoder(stream,
                System.Windows.Media.Imaging.BitmapCreateOptions.None, System.Windows.Media.Imaging.BitmapCacheOption.OnLoad);
            Assert.InRange(decoder.Frames[0].PixelWidth, 1, 480);
            Assert.True(decoder.Frames[0].PixelHeight > 0);
        }

        // A distinct registry cannot use the other document's opaque ID. Cache reuse
        // depends on pinned physical identity rather than the session's random ID.
        var other = Library(path, media.Dir, 6);
        Assert.Null(await other.ThumbnailAsync(card.Id, 480, CancellationToken.None));
        var second = await Card(other);
        Assert.NotEqual(card.Id, second.Id);
        Assert.Equal(bytes, await other.ThumbnailAsync(second.Id, 480, CancellationToken.None));
        Assert.Null(await library.ThumbnailAsync(card.Id, 900, CancellationToken.None));
        eligible = false;
        Assert.Null(await library.ThumbnailAsync(card.Id, 480, CancellationToken.None));
        eligible = true;

        // Replace the physical occupant even when timestamp and length are restored.
        var original = new FileInfo(path);
        string replacement = media.Out("web-thumbnail-replacement.mp4");
        File.Copy(media.TwoTracks, replacement);
        File.SetCreationTimeUtc(replacement, original.CreationTimeUtc);
        File.SetLastWriteTimeUtc(replacement, original.LastWriteTimeUtc);
        File.Move(replacement, path, overwrite: true);
        Assert.Null(await library.ThumbnailAsync(card.Id, 480, CancellationToken.None));
        var fresh = await Card(library);
        Assert.NotEqual(card.Id, fresh.Id);
        Assert.NotNull(await library.ThumbnailAsync(fresh.Id, 480, CancellationToken.None));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Thumbnail_revoked_while_probe_runs_is_not_returned(bool retire)
    {
        string path=media.Out("revoked-thumbnail-"+retire+".mp4");
        File.Copy(media.TwoTracks,path);
        var registry=new SessionMediaRegistry();
        var entered=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        bool eligible=true;
        var library=Library(path,media.Dir,0,registry,eligible:_=>eligible,probe:async(input,token)=>
        {
            entered.TrySetResult();
            await release.Task.WaitAsync(token);
            return await MediaInfo.ProbeAsync(input,token,localOnly:true);
        });
        var card=await Card(library);
        var request=library.ThumbnailAsync(card.Id,480,default,sample:0);
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            if(retire)registry.Retire(card.Id);else eligible=false;
        }
        finally{release.TrySetResult();}
        Assert.Null(await request.WaitAsync(TimeSpan.FromSeconds(20)));
        eligible=true;
        var fresh=await Card(library);
        Assert.NotNull(await library.ThumbnailAsync(fresh.Id,480,default,sample:0));
    }

    [Fact]
    public async Task SharedThumbnailRevalidatesEverySourceEvenWhenCached()
    {
        using var fixture = new SharedPlaybackFixture();
        var shared = await fixture.CreateAsync("thumbnail");
        var first = SharedReplayManifest.Read(shared.Clip);
        string secondPath = Path.Combine(SharedReplayManifest.Pool(fixture.Root), "later.mkv");
        File.Copy(shared.Source, secondPath);
        var secondStamp = MediaSource.Capture(secondPath).Stamp;
        var second = new SharedReplayManifest.Slice(Guid.NewGuid(), Path.GetRelativePath(fixture.Root, secondPath),
            secondStamp.Identity!, secondStamp.Created, secondStamp.Modified, secondStamp.Bytes,
            1_500_000, 3_000_000, 1_500_000, 3_000_000, 160, 90);
        var joined = first with { Id = Guid.NewGuid(), LastUs = second.LastUs, Slices = [first.Slices[0], second] };
        string clip = joined.Publish(fixture.Root, "thumbnail-joined");
        var library = Library(clip, fixture.Root, joined.Duration);
        var card = await Card(library);
        var bytes = await library.ThumbnailAsync(card.Id, 480, CancellationToken.None);
        Assert.NotNull(bytes);
        Assert.Equal(bytes, await library.ThumbnailAsync(card.Id, 480, CancellationToken.None));

        // The poster seek falls in the first slice. The other source must still be verified on a cache hit.
        File.Move(secondPath, secondPath + ".parked");
        Assert.Null(await library.ThumbnailAsync(card.Id, 480, CancellationToken.None));
    }

    [Fact]
    public async Task Malformed_owned_media_reports_decoder_exit_code_without_private_paths_or_stderr()
    {
        bool prior = Log.Enabled; Log.SetEnabled(true);
        try
        {
            string path = media.Out("malformed-diagnostic-fixture.mp4"); File.WriteAllBytes(path, new byte[32]);
            var library = Library(path, media.Dir, 1); var card = await Card(library);
            Assert.Null(await library.ThumbnailAsync(card.Id, 480, CancellationToken.None));
            DiagnosticCursor cursor = default;
            var events = Log.Read(ref cursor)!.Entries;
            Assert.Contains(events, row => row.Message == "Thumbnail decoder did not produce an image" && row.Code is not (null or 0));
            Assert.DoesNotContain(events, row => row.Message.Contains(path, StringComparison.OrdinalIgnoreCase));
            Assert.DoesNotContain(events, row => row.Message.Contains("moov atom", StringComparison.OrdinalIgnoreCase));
        }
        finally { Log.SetEnabled(prior); }
    }

    [Fact]
    public async Task Caller_cancelled_thumbnail_is_not_reported_as_decode_failure()
    {
        bool prior = Log.Enabled; Log.SetEnabled(true);
        using var cancel = new CancellationTokenSource();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        try
        {
            string path = media.Out("diagnostic-cancel-fixture.mp4"); File.Copy(media.TwoTracks, path);
            var library = Library(path, media.Dir, 0, probe: async (_, token) =>
            {
                entered.TrySetResult(); await Task.Delay(Timeout.InfiniteTimeSpan, token);
                throw new InvalidOperationException("Unreachable fixture decoder");
            });
            var card = await Card(library);
            var request = library.ThumbnailAsync(card.Id, 480, cancel.Token, sample: 0);
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(10)); cancel.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => request.WaitAsync(TimeSpan.FromSeconds(10)));
            DiagnosticCursor cursor = default;
            var entries = Log.Read(ref cursor)!.Entries;
            var finished = entries.Where(e => e.Message.StartsWith("diagnostic-operation "))
                .Select(e => { using var row = System.Text.Json.JsonDocument.Parse(e.Message["diagnostic-operation ".Length..]); return row.RootElement.Clone(); })
                .Where(row => row.GetProperty("operation").GetString() == "Web thumbnail" && row.GetProperty("stage").GetString() == "execution-finished").ToArray();
            var cancelled = Assert.Single(finished, row => row.TryGetProperty("reason", out var reason) && reason.GetString() == "caller-token-cancelled");
            Assert.Equal("Cancelled", cancelled.GetProperty("outcome").GetString());
            long id = cancelled.GetProperty("id").GetInt64();
            Assert.DoesNotContain(entries, row => row.Message.Contains($"Web thumbnail id={id} Failed"));
        }
        finally { cancel.Cancel(); Log.SetEnabled(prior); }
    }

    [Fact]
    public async Task CachedAudioPlanNeverBypassesTheVerifiedHandle()
    {
        string path = media.Out("web-metadata-cache.mp4");
        File.Copy(media.TwoTracks, path);
        int probes = 0;
        var library = Library(path, media.Dir, 6, probe: async (input, token) =>
        {
            Interlocked.Increment(ref probes);
            return await MediaInfo.ProbeAsync(input, token, localOnly: true);
        });
        var card = await Card(library);
        var first = await library.OpenPlaybackAsync(card.Id, CancellationToken.None);
        Assert.Null(first.Error);
        Assert.NotNull(first.Audio);
        first.Reads?.Dispose();
        var second = await library.OpenPlaybackAsync(card.Id, CancellationToken.None);
        Assert.Null(second.Error);
        second.Reads?.Dispose();
        Assert.Equal(1, probes);
        File.Move(path, path + ".parked");
        var stale = await library.OpenPlaybackAsync(card.Id, CancellationToken.None);
        Assert.NotNull(stale.Error);
        Assert.Equal(1, probes);
    }
}
