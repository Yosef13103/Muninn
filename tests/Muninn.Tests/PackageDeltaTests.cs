using System.Buffers.Binary;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;
using Muninn.Updates;

namespace Muninn.Tests;

public sealed class PackageDeltaTests : IDisposable
{
    private static readonly AppVersion Current = new(1, 2, 1, null), Next = new(1, 2, 2, null);
    private static readonly byte[] Basis = new byte[16384];
    private static readonly byte[] Target = [.. Basis, 9, 8, 7];
    private readonly string dir = Directory.CreateTempSubdirectory("muninn-delta-").FullName;
    private string Cache => Path.Combine(dir, "packages");
    private string Cached(AppVersion version, bool setup = true) => Path.Combine(Cache, MuninnReleaseFeed.Name(version, setup));
    private string Stage(bool setup = true) => Path.Combine(dir, MuninnReleaseFeed.Name(Next, setup));

    // Wire vector from scripts/make-update-delta.py for Basis and Target.
    private static byte[] Delta()
    {
        using var bytes = new MemoryStream();
        using var writer = new BinaryWriter(bytes);
        writer.Write("MUNDEL01"u8);
        writer.Write(Basis.LongLength);
        writer.Write(SHA256.HashData(Basis));
        writer.Write(0);
        writer.Write(Basis.Length);
        writer.Write(-1);
        writer.Write(3);
        writer.Write(Target.AsSpan(Basis.Length));
        return bytes.ToArray();
    }

    private static string Digest(byte[] data) => Convert.ToHexString(SHA256.HashData(data));

    private static ReleaseInfo Pick(byte[] delta, bool setup = true, string variant = "")
    {
        string name = MuninnReleaseFeed.Name(Next, setup);
        string deltaName = name + ".from-" + (variant == "version" ? "1.2.0" : Current.ToString()) + ".delta";
        string tag = $"v{Next}";
        object Asset(int id, string file, byte[] bytes) => new
        {
            id, name = file, state = "uploaded", size = bytes.Length,
            digest = "sha256:" + Digest(bytes), url = $"{MuninnReleaseFeed.Api}/releases/assets/{id}",
            browser_download_url = $"https://github.com/{MuninnReleaseFeed.Repository}/releases/download/{tag}/{file}"
        };
        var assets = new List<object> { Asset(2, deltaName, delta), Asset(1, name, Target) };
        if (variant == "duplicate") assets.Add(Asset(3, deltaName, delta));
        string json = JsonSerializer.Serialize(new[] { new
        {
            tag_name = tag, html_url = MuninnReleaseFeed.Page(tag), draft = false, prerelease = false, assets
        } });
        return Assert.IsType<ReleaseInfo>(MuninnReleaseFeed.Pick(json, Current));
    }

    private sealed class Handler(Func<bool, byte[]> bytes) : HttpMessageHandler
    {
        public readonly List<bool> Requests = [];
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Assert.Equal("github.com", request.RequestUri!.Host);
            bool delta = request.RequestUri.AbsolutePath.EndsWith(".delta", StringComparison.Ordinal);
            Requests.Add(delta);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(bytes(delta)) });
        }
    }

    private sealed class Sink : IProgress<double> { public void Report(double value) { } }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Delta_reconstructs_original_then_reuses_verified_target_without_network(bool setup)
    {
        var patch = Delta();
        Assert.Equal("59E6FA60B94CEF6F8D8AF454BAEF2ACC9D0C70176268D9AD23BC2D06F1092D74", Digest(patch));
        var release = Pick(patch, setup);
        var handler = new Handler(_ => patch);
        using var feed = new MuninnReleaseFeed(handler);
        Directory.CreateDirectory(Cache);
        File.WriteAllBytes(Cached(Current, setup), Basis);
        string old = Cached(new(1, 2, 0, null), setup);
        File.WriteAllBytes(old, Basis);
        string unrelated = Path.Combine(Cache, "Muninn-private.zip");
        File.WriteAllBytes(unrelated, Basis);

        string cached = await feed.CacheAsync(release, Current, setup, null, Cache, new Sink(), default);
        Assert.Equal(Cached(Next, setup), cached);
        Assert.Equal(Target, File.ReadAllBytes(cached));
        Assert.True(File.Exists(Cached(Current, setup)));
        Assert.True(File.Exists(unrelated));
        Assert.False(File.Exists(old));
        await feed.StageAsync(release, Current, setup, null, Stage(setup), new Sink(), default, Cache);
        Assert.Equal(Target, File.ReadAllBytes(Stage(setup)));
        Assert.True(Assert.Single(handler.Requests));
        Assert.Empty(Directory.EnumerateFiles(dir, "*.part", SearchOption.AllDirectories));
    }

    [Theory]
    [InlineData("version")]
    [InlineData("duplicate")]
    [InlineData("equal size")]
    [InlineData("larger")]
    public void Ignored_delta_does_not_disqualify_full_package(string variant)
    {
        var patch = variant switch { "equal size" => Target, "larger" => new byte[Target.Length + 1], _ => Delta() };
        var release = Pick(patch, variant: variant);
        Assert.True(MuninnReleaseFeed.Pinned(release, true));
        Assert.Null(release.Setup!.Delta);
    }

    [Theory]
    [InlineData("base hash")]
    [InlineData("delta hash")]
    [InlineData("delta length")]
    [InlineData("bounds")]
    [InlineData("output length")]
    [InlineData("output hash")]
    [InlineData("truncated")]
    [InlineData("trailing")]
    [InlineData("unavailable")]
    public async Task Failed_delta_falls_back_to_full_and_replaces_bad_cached_target(string fault)
    {
        var patch = Delta();
        var basis = Basis.ToArray();
        switch (fault)
        {
            case "base hash": basis[0]++; break;
            case "bounds": BinaryPrimitives.WriteInt32LittleEndian(patch.AsSpan(48), int.MaxValue); break;
            case "output length": BinaryPrimitives.WriteInt32LittleEndian(patch.AsSpan(60), int.MaxValue); break;
            case "output hash": patch[^1]++; break;
            case "truncated": patch = patch[..^1]; break;
            case "trailing": patch = [.. patch, 1]; break;
        }
        var release = Pick(patch);
        if (fault == "delta hash") patch[0]++;
        if (fault == "delta length") patch = patch[..^1];
        var handler = new Handler(delta => !delta ? Target :
            fault == "unavailable" ? throw new HttpRequestException() : patch);
        using var feed = new MuninnReleaseFeed(handler);
        Directory.CreateDirectory(Cache);
        File.WriteAllBytes(Cached(Current), basis);
        File.WriteAllBytes(Cached(Next), new byte[Target.Length]);
        await feed.StageAsync(release, Current, true, null, Stage(), new Sink(), default, Cache);
        Assert.Equal(new[] { true, false }, handler.Requests);
        Assert.Equal(Target, File.ReadAllBytes(Stage()));
        Assert.Equal(Target, File.ReadAllBytes(Cached(Next)));
        Assert.Empty(Directory.EnumerateFiles(dir, "*.part", SearchOption.AllDirectories));
    }

    [Fact]
    public async Task No_base_downloads_full_and_forged_delta_url_never_contacted()
    {
        var release = Pick(Delta());
        var handler = new Handler(_ => Target);
        using var feed = new MuninnReleaseFeed(handler);
        await feed.CacheAsync(release, Current, true, null, Cache, new Sink(), default);
        File.Delete(Cached(Next));
        File.WriteAllBytes(Cached(Current), Basis);
        var full = release.Setup!;
        var bad = full.Delta! with { Url = "https://example.test/bad" };
        await feed.CacheAsync(release with { Setup = full with { Delta = bad } }, Current, true, null, Cache, new Sink(), default);
        Assert.Equal(new[] { false, false }, handler.Requests);
    }

    [Fact]
    public async Task Corrupt_delta_and_full_download_never_replace_existing_bytes()
    {
        var handler = new Handler(delta => new byte[delta ? Delta().Length : Target.Length]);
        using var feed = new MuninnReleaseFeed(handler);
        Directory.CreateDirectory(Cache);
        File.WriteAllBytes(Cached(Current), Basis);
        File.WriteAllBytes(Cached(Next), Basis);
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            feed.CacheAsync(Pick(Delta()), Current, true, null, Cache, new Sink(), default));
        Assert.Equal(new[] { true, false }, handler.Requests);
        Assert.Equal(Basis, File.ReadAllBytes(Cached(Next)));
        Assert.Empty(Directory.EnumerateFiles(dir, "*.part", SearchOption.AllDirectories));
    }

    [Fact]
    public async Task Cancellation_does_not_retry_or_leave_partial_files()
    {
        using var cancellation = new CancellationTokenSource();
        var handler = new Handler(_ => { cancellation.Cancel(); return Delta(); });
        using var feed = new MuninnReleaseFeed(handler);
        Directory.CreateDirectory(Cache);
        File.WriteAllBytes(Cached(Current), Basis);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            feed.StageAsync(Pick(Delta()), Current, true, null, Stage(), new Sink(), cancellation.Token, Cache));
        Assert.True(Assert.Single(handler.Requests));
        Assert.False(File.Exists(Stage()));
        Assert.False(File.Exists(Cached(Next)));
        Assert.Empty(Directory.EnumerateFiles(dir, "*.part", SearchOption.AllDirectories));
    }

    public void Dispose() => Directory.Delete(dir, true);
}
