using QuickClip.Media;
using QuickClip.Web;
using Xunit;

namespace QuickClip.Tests;

public sealed class WebLibraryImportTests : IDisposable
{
    private readonly string _fixture = Path.Combine(Path.GetTempPath(), "MuninnImport", Guid.NewGuid().ToString("N"));
    private string Root => Path.Combine(_fixture, "library");
    private string Source => Path.Combine(_fixture, "source.mp4");

    public WebLibraryImportTests()
    {
        Directory.CreateDirectory(Root);
        File.WriteAllBytes(Source, Enumerable.Range(0, 4096).Select(i => (byte)(i % 256)).ToArray());
    }

    public void Dispose()
    {
        try { Directory.Delete(_fixture, true); } catch (IOException) { }
    }

    private WebLibraryImport Importer(MediaJobs jobs, Func<string?> select,
        Func<string, CancellationToken, Task<MediaInfo>>? probe = null,
        Func<string, CancellationToken, Task>? index = null, Action? published = null) =>
        new(jobs, _ => Task.FromResult(select()), () => Root, () => [Root], (_, _) => true,
            index ?? ((_, _) => Task.CompletedTask), published ?? (() => { }),
            probe ?? ((p, _) => Task.FromResult(new MediaInfo { Path = p, Duration = 2, Video = new() })));

    private static async Task<MediaJobView> Settled(MediaJobs jobs)
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        while (true)
        {
            var view = Assert.Single(jobs.Snapshot());
            if (!view.Active) return view;
            await Task.Delay(20, deadline.Token);
        }
    }

    [Fact]
    public async Task VerifiedCopyPreservesSourceAndReconcilesOnlyAfterPublication()
    {
        var jobs = new MediaJobs(new MediaOwnership(), () => 1);
        byte[] expected = File.ReadAllBytes(Source);
        int notifications = 0;
        var importer = Importer(jobs, () => Source, index: (path, _) =>
        {
            Assert.Equal(expected, File.ReadAllBytes(path));
            return Task.CompletedTask;
        }, published: () => Interlocked.Increment(ref notifications));
        Assert.True(await importer.SubmitAsync(default));
        var result = await Settled(jobs);
        Assert.Equal(MediaJobState.Completed, result.State);
        Assert.True(result.Import);
        Assert.Equal(expected, File.ReadAllBytes(Source));
        Assert.Equal(expected, File.ReadAllBytes(Path.Combine(Root, "source.mp4")));
        Assert.Equal(1, notifications);
        Assert.Empty(Directory.GetFiles(Root, ".quickclip-tmp-*"));
    }

    [Fact]
    public async Task RejectsExistingDestinationAndNativePickerCancel()
    {
        var jobs = new MediaJobs(new MediaOwnership(), () => 1);
        string existing = Path.Combine(Root, "source.mp4");
        File.WriteAllBytes(existing, [99]);
        Assert.False(await Importer(jobs, () => null).SubmitAsync(default));
        await Assert.ThrowsAsync<BridgeException>(() => Importer(jobs, () => Source).SubmitAsync(default));
        Assert.Empty(jobs.Snapshot());
        Assert.Equal(new byte[] { 99 }, File.ReadAllBytes(existing));
    }

    [Fact]
    public async Task ForeignOccupantAppearingAfterQueueIsNeverOverwritten()
    {
        var jobs = new MediaJobs(new MediaOwnership(), () => 1);
        string destination = Path.Combine(Root, "source.mp4");
        var importer = Importer(jobs, () => Source, probe: (p, _) =>
        {
            File.WriteAllBytes(destination, [42]);
            return Task.FromResult(new MediaInfo { Path = p, Duration = 2, Video = new() });
        });
        Assert.True(await importer.SubmitAsync(default));
        Assert.Equal(MediaJobState.Failed, (await Settled(jobs)).State);
        Assert.Equal(new byte[] { 42 }, File.ReadAllBytes(destination));
        Assert.Equal(4096, new FileInfo(Source).Length);
        Assert.Empty(Directory.GetFiles(Root, ".quickclip-tmp-*"));
    }

    [Fact]
    public async Task IndexFailureRetainsCopiedFileAndReportsCommittedState()
    {
        var jobs = new MediaJobs(new MediaOwnership(), () => 1);
        int notifications = 0;
        var importer = Importer(jobs, () => Source, index: (_, _) => throw new IOException("Fixture index failure"),
            published: () => Interlocked.Increment(ref notifications));
        Assert.True(await importer.SubmitAsync(default));
        var result = await Settled(jobs);
        Assert.Equal(MediaJobState.Failed, result.State);
        Assert.Equal(WebLibraryImport.IndexIncomplete, result.Message);
        Assert.Equal(File.ReadAllBytes(Source), File.ReadAllBytes(Path.Combine(Root, "source.mp4")));
        Assert.Equal(1, notifications);
    }
}

[Collection("media")]
public sealed class WebLibraryImportMediaTests(MediaFixture media)
{
    [Fact]
    public async Task RealVideoIsProbedCopiedAndIndexed()
    {
        var fixture = Directory.CreateTempSubdirectory("muninn-real-import-");
        try
        {
            string source = Path.Combine(fixture.FullName, "source.mp4");
            File.Copy(media.TwoTracks, source);
            string root = fixture.CreateSubdirectory("library").FullName;
            var index = new QuickClip.Library.LibraryIndex(Path.Combine(fixture.FullName, "library.sqlite3"));
            var jobs = new MediaJobs(new MediaOwnership(), () => 1);
            var importer = new WebLibraryImport(jobs, _ => Task.FromResult<string?>(source),
                () => root, () => [root], (_, _) => true,
                async (path, token) =>
                {
                    var id = await index.RegisterRootAsync(root, cancellationToken: token);
                    var scan = await index.ReconcileAsync(id, cancellationToken: token);
                    Assert.True(scan.Complete);
                    Assert.Equal(path, Assert.Single(await index.ReadGalleryAsync(id, null, token)).Path);
                }, () => { });
            Assert.True(await importer.SubmitAsync(default));
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            while (Assert.Single(jobs.Snapshot()).Active) await Task.Delay(20, deadline.Token);
            var result = Assert.Single(jobs.Snapshot());
            Assert.True(result.State == MediaJobState.Completed, result.Message);
            string output = Path.Combine(root, "source.mp4");
            Assert.Equal(File.ReadAllBytes(source), File.ReadAllBytes(output));
            var info = await MediaInfo.ProbeAsync(output);
            Assert.Equal(2, info.Audio.Count);
            Assert.Equal(640, info.Video!.Width);
            Assert.Equal(6, info.Duration, 1);
        }
        finally { fixture.Delete(recursive: true); }
    }
}