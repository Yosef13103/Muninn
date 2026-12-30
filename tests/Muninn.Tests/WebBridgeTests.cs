using System.Text.Json;
using Muninn.Gallery;
using Muninn.Web;
using Xunit;
using MediaSource = Muninn.Media.MediaSource;

namespace Muninn.Tests;

public sealed class WebBridgeTests : IDisposable
{
    private const string Source = "https://muninn.local/index.html";
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "Muninn.Tests.WebBridge", Guid.NewGuid().ToString("N"));

    public WebBridgeTests() => Directory.CreateDirectory(_folder);

    public void Dispose()
    {
        try { Directory.Delete(_folder, recursive: true); } catch (IOException) { }
    }

    private sealed class Sink : IBridgeTransport
    {
        public List<string> Sent { get; } = [];
        public void Send(string json) { lock (Sent) Sent.Add(json); }
        public JsonElement Last() { lock (Sent) return JsonDocument.Parse(Sent[^1]).RootElement; }
        public JsonElement Reply(string id)
        {
            lock (Sent)
                return Sent.Select(s => JsonDocument.Parse(s).RootElement)
                    .Single(e => e.TryGetProperty("id", out var i) && i.GetString() == id);
        }
    }

    private static string Request(string id, string method, string parameters = "{}") =>
        $"{{\"v\":1,\"id\":\"{id}\",\"method\":\"{method}\",\"params\":{parameters}}}";

    private static (BridgeDispatcher Dispatcher, Sink Sink) Echo()
    {
        var sink = new Sink();
        var dispatcher = new BridgeDispatcher(sink);
        dispatcher.Register("test.echo", (p, _) => Task.FromResult<object>(new { value = 1 }));
        return (dispatcher, sink);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("https://muninn.local/other.html")]
    [InlineData("https://muninn.local/index.html?x=1")]
    [InlineData("http://muninn.local/index.html")]
    [InlineData("https://evil.example/index.html")]
    public async Task ForeignSourcesAreDroppedWithoutReply(string? source)
    {
        var (dispatcher, sink) = Echo();
        await dispatcher.HandleAsync(Request("a1", "test.echo"), source);
        Assert.Empty(sink.Sent);
    }

    [Fact]
    public async Task ValidRequestGetsCamelCaseSuccessEnvelope()
    {
        var (dispatcher, sink) = Echo();
        await dispatcher.HandleAsync(Request("a1", "test.echo"), Source);
        var reply = sink.Last();
        Assert.Equal(1, reply.GetProperty("v").GetInt32());
        Assert.Equal("a1", reply.GetProperty("id").GetString());
        Assert.True(reply.GetProperty("ok").GetBoolean());
        Assert.Equal(1, reply.GetProperty("result").GetProperty("value").GetInt32());
    }

    [Theory]
    [InlineData("{\"v\":1,\"id\":\"a1\",\"method\":\"test.echo\",\"params\":{},\"extra\":1}", "invalid_request")]
    [InlineData("{\"v\":2,\"id\":\"a1\",\"method\":\"test.echo\",\"params\":{}}", "invalid_request")]
    [InlineData("{\"v\":1,\"id\":\"a1\",\"method\":\"test.echo\",\"params\":[]}", "invalid_request")]
    [InlineData("{\"v\":1,\"id\":\"a1\",\"method\":\"test echo\",\"params\":{}}", "invalid_request")]
    [InlineData("{\"v\":1,\"id\":\"a1\",\"method\":\"test.echo\",\"params\":{\"a\":1,\"a\":2}}", "invalid_params")]
    [InlineData("{\"v\":1,\"id\":\"a1\",\"method\":\"playback.play\",\"params\":{}}", "unsupported_method")]
    [InlineData("{\"v\":1,\"id\":\"a1\",\"method\":\"settings.set\",\"params\":{}}", "unsupported_method")]
    public async Task InvalidSchemaAndUnknownMethodsAreRejected(string json, string code)
    {
        var (dispatcher, sink) = Echo();
        await dispatcher.HandleAsync(json, Source);
        var reply = sink.Last();
        Assert.False(reply.GetProperty("ok").GetBoolean());
        Assert.Equal(code, reply.GetProperty("error").GetProperty("code").GetString());
    }

    [Theory]
    [InlineData("{\"v\":1,\"id\":\"a1\",\"id\":\"a2\",\"method\":\"test.echo\",\"params\":{}}")]
    [InlineData("{\"v\":1,\"id\":\"bad id\",\"method\":\"test.echo\",\"params\":{}}")]
    [InlineData("{\"v\":1,\"id\":\"\",\"method\":\"test.echo\",\"params\":{}}")]
    [InlineData("not json")]
    [InlineData("[1,2]")]
    public async Task UnaddressableRequestsGetNoReply(string json)
    {
        var (dispatcher, sink) = Echo();
        await dispatcher.HandleAsync(json, Source);
        Assert.Empty(sink.Sent);
    }

    [Fact]
    public async Task OversizedAndOverlongIdsAreRejected()
    {
        var (dispatcher, sink) = Echo();
        await dispatcher.HandleAsync(Request(new string('a', 81), "test.echo"), Source);
        string padding = new('x', BridgeProtocol.MaxRequestBytes);
        await dispatcher.HandleAsync(Request("a1", "test.echo", $"{{\"p\":\"{padding}\"}}"), Source);
        Assert.Empty(sink.Sent);
        Assert.True(BridgeProtocol.IsValidId(new string('a', 80)));
    }

    [Fact]
    public async Task ReplayedIdIsRejected()
    {
        var (dispatcher, sink) = Echo();
        await dispatcher.HandleAsync(Request("a1", "test.echo"), Source);
        await dispatcher.HandleAsync(Request("a1", "test.echo"), Source);
        Assert.Equal("duplicate_id", sink.Last().GetProperty("error").GetProperty("code").GetString());
    }

    [Fact]
    public async Task CancelCancelsOwnPendingRequestOnly()
    {
        var sink = new Sink();
        using var dispatcher = new BridgeDispatcher(sink);
        var started = new TaskCompletionSource();
        dispatcher.Register("test.wait", async (_, token) =>
        {
            started.SetResult();
            await Task.Delay(Timeout.Infinite, token);
            return new { };
        });
        var pending = dispatcher.HandleAsync(Request("w1", "test.wait"), Source);
        await started.Task;
        Assert.Equal(1, dispatcher.PendingCount);

        await dispatcher.HandleAsync(Request("c0", "request.cancel", "{\"id\":\"nope\"}"), Source);
        Assert.Equal("not_found", sink.Reply("c0").GetProperty("error").GetProperty("code").GetString());

        await dispatcher.HandleAsync(Request("c1", "request.cancel", "{\"id\":\"w1\"}"), Source);
        await pending;
        Assert.True(sink.Reply("c1").GetProperty("ok").GetBoolean());
        Assert.Equal("cancelled", sink.Reply("w1").GetProperty("error").GetProperty("code").GetString());
        Assert.Equal(0, dispatcher.PendingCount);
    }

    [Fact]
    public async Task OutstandingRequestsAreBounded()
    {
        var sink = new Sink();
        using var dispatcher = new BridgeDispatcher(sink);
        var gate = new TaskCompletionSource<object>();
        dispatcher.Register("test.wait", (_, _) => gate.Task);
        var running = Enumerable.Range(0, BridgeDispatcher.MaxOutstanding)
            .Select(i => dispatcher.HandleAsync(Request($"w{i}", "test.wait"), Source)).ToArray();
        await dispatcher.HandleAsync(Request("over", "test.wait"), Source);
        Assert.Equal("too_many_requests", sink.Reply("over").GetProperty("error").GetProperty("code").GetString());
        gate.SetResult(new { });
        await Task.WhenAll(running);
    }

    [Fact]
    public async Task HandlerFailuresAreSanitized()
    {
        var sink = new Sink();
        using var dispatcher = new BridgeDispatcher(sink);
        dispatcher.Register("test.fail", (_, _) => throw new IOException(@"C:\private\clip.mp4 is locked"));
        await dispatcher.HandleAsync(Request("f1", "test.fail"), Source);
        string raw = sink.Sent.Single();
        Assert.DoesNotContain("private", raw);
        Assert.Equal("internal", sink.Last().GetProperty("error").GetProperty("code").GetString());
    }

    [Fact]
    public async Task CloseCancelsPendingAndStopsDelivery()
    {
        var sink = new Sink();
        var dispatcher = new BridgeDispatcher(sink);
        var started = new TaskCompletionSource();
        dispatcher.Register("test.wait", async (_, token) =>
        {
            started.SetResult();
            await Task.Delay(Timeout.Infinite, token);
            return new { };
        });
        var pending = dispatcher.HandleAsync(Request("w1", "test.wait"), Source);
        await started.Task;
        dispatcher.Dispose();
        await pending;
        dispatcher.Publish("recording.changed", () => new { });
        await dispatcher.HandleAsync(Request("a2", "test.wait"), Source);
        Assert.Empty(sink.Sent);
    }

    [Fact]
    public void EventsCoalesceAndRevisionsIncrease()
    {
        var sink = new Sink();
        var queued = new List<Action>();
        using var dispatcher = new BridgeDispatcher(sink, queued.Add);
        dispatcher.Publish("recording.changed", () => new { n = 1 });
        dispatcher.Publish("recording.changed", () => new { n = 2 });
        dispatcher.Publish("library.invalidated", () => new { });
        Assert.Single(queued);
        queued[0]();
        Assert.Equal(2, sink.Sent.Count);
        var first = JsonDocument.Parse(sink.Sent[0]).RootElement;
        var second = JsonDocument.Parse(sink.Sent[1]).RootElement;
        Assert.Equal("recording.changed", first.GetProperty("event").GetString());
        Assert.Equal(2, first.GetProperty("data").GetProperty("n").GetInt32());
        Assert.True(second.GetProperty("revision").GetInt64() > first.GetProperty("revision").GetInt64());
    }

    [Theory]
    [InlineData("{\"offset\":0,\"limit\":0}")]
    [InlineData("{\"offset\":0,\"limit\":101}")]
    [InlineData("{\"offset\":-1,\"limit\":10}")]
    [InlineData("{\"offset\":0,\"limit\":10,\"sort\":\"size\"}")]
    [InlineData("{\"offset\":0,\"limit\":10,\"favorite\":\"yes\"}")]
    [InlineData("{\"offset\":0,\"limit\":10,\"path\":\"C:/x\"}")]
    [InlineData("{\"limit\":10}")]
    public void LibraryPageParamsAreStrict(string json)
    {
        var element = JsonDocument.Parse(json).RootElement;
        var ex = Assert.Throws<BridgeException>(() => LibraryPageQuery.Parse(element));
        Assert.Equal("invalid_params", ex.Error.Code);
    }

    [Fact]
    public void LibraryQueryLengthIsBounded()
    {
        var ok = JsonDocument.Parse($"{{\"offset\":0,\"limit\":1,\"query\":\"{new string('q', 128)}\"}}").RootElement;
        Assert.Equal(128, LibraryPageQuery.Parse(ok).Query.Length);
        var tooLong = JsonDocument.Parse($"{{\"offset\":0,\"limit\":1,\"query\":\"{new string('q', 129)}\"}}").RootElement;
        Assert.Throws<BridgeException>(() => LibraryPageQuery.Parse(tooLong));
    }

    private ClipItem Clip(string name, DateTimeOffset captured, bool favorite = false, params string[] tags)
    {
        string path = Path.Combine(_folder, name + ".mp4");
        File.WriteAllBytes(path, [0, 1, 2, 3]);
        var details = new ClipDetails(captured, "Fixture Game", name) { IsFavorite = favorite, Tags = [.. tags] };
        return new ClipItem(new FileInfo(path), details, new ClipHeader(12.5, captured));
    }

    private static LibraryPageService Service(IReadOnlyList<ClipItem>? clips, SessionMediaRegistry registry,
        Func<ClipItem, object?>? stamp = null) =>
        new(_ => Task.FromResult(new LibrarySnapshot(clips, 1)), () => 1, stamp ?? (c => c.Size), registry);

    [Fact]
    public async Task UnavailableIndexIsAnErrorNotFixtureRows()
    {
        var service = Service(null, new());
        var ex = await Assert.ThrowsAsync<BridgeException>(() =>
            service.PageAsync(new(0, 10, "", true, false), 1, CancellationToken.None));
        Assert.Equal("unavailable", ex.Error.Code);
        Assert.False((await service.SummaryAsync(CancellationToken.None)).Available);
    }

    [Fact]
    public async Task LibraryPagesSortFilterAndNeverExposePaths()
    {
        var t = new DateTimeOffset(2026, 1, 1, 12, 0, 0, TimeSpan.Zero);
        var clips = new[] { Clip("old", t), Clip("mid", t.AddHours(1), true, "boss"), Clip("new", t.AddHours(2)) };
        var registry = new SessionMediaRegistry();
        var service = Service(clips, registry);

        var newest = await service.PageAsync(new(0, 2, "", true, false), 7, CancellationToken.None);
        Assert.Equal(3, newest.Total);
        Assert.Equal(7, newest.Revision);
        Assert.Equal(new[] { "new", "mid" }, newest.Items.Select(i => i.Title));
        Assert.Equal("2026-01-01T14:00:00.000Z", newest.Items[0].CapturedAt);
        Assert.Null(newest.Items[0].ThumbnailUrl);

        var oldest = await service.PageAsync(new(2, 2, "", false, false), 7, CancellationToken.None);
        Assert.Equal(new[] { "new" }, oldest.Items.Select(i => i.Title));

        var favorite = await service.PageAsync(new(0, 10, "BOSS", true, true), 7, CancellationToken.None);
        Assert.Equal(new[] { "mid" }, favorite.Items.Select(i => i.Title));
        Assert.Equal(1, favorite.Total);

        string json = JsonSerializer.Serialize(newest, BridgeProtocol.Json);
        Assert.DoesNotContain(_folder.Replace("\\", "\\\\"), json);
        Assert.DoesNotContain(".mp4", json);
        Assert.Contains("\"durationSeconds\":12.5", json);
    }

    [Fact]
    public async Task LibraryFacetsAndFiltersUseEntireIndexedSnapshot()
    {
        var now = DateTimeOffset.UtcNow;
        var clips = new[] { Clip("one", now, true, "Boss", "boss"), Clip("two", now, false, "Boss"), Clip("three", now, false, "Boss fight") };
        var service = Service(clips, new());
        var summary = await service.SummaryAsync(default);
        Assert.Equal(3, summary.Total);
        Assert.Equal(1, summary.Favorites);
        Assert.Equal(12, summary.IndexedBytes);
        Assert.Equal(2, summary.Tags.Single(t => t.Name == "Boss").Count);
        Assert.Equal(3, Assert.Single(summary.Games).Count);
        Assert.Equal(2, (await service.PageAsync(new(0, 1, "", true, false, "tag", "boss"), 1, default)).Total);
        Assert.Equal(1, (await service.PageAsync(new(0, 10, "", true, true, "tag", "boss"), 1, default)).Total);
        Assert.Equal(3, (await service.PageAsync(new(0, 10, "", true, false, "game", "fixture game"), 1, default)).Total);
        Assert.Empty((await service.PageAsync(new(0, 10, "", true, false, "game", "fixture"), 1, default)).Items);
        Assert.Empty((await service.PageAsync(new(0, 10, "", true, false, "combined"), 1, default)).Items);
    }

    [Fact]
    public async Task FolderFacetsKeepSameNameIdentitiesAndEmptyDefinitionsSeparate()
    {
        var now = DateTimeOffset.UtcNow;
        var a = new Muninn.Library.LibraryCollection(Guid.NewGuid(), "Favorites", null, null, null);
        var b = a with { Id = Guid.NewGuid(), GameId = "fixture-game" };
        var empty = a with { Id = Guid.NewGuid(), Name = "Empty" };
        var clipA = Clip("a", now);
        var clipB = Clip("b", now);
        var clips = new[] {
            new ClipItem(new FileInfo(clipA.Path), clipA.Details with { Collection = a }, new ClipHeader(12.5, now) { IsCombined = true }),
            new ClipItem(new FileInfo(clipB.Path), clipB.Details with { Collection = b }, new ClipHeader(12.5, now))
        };
        var service = new LibraryPageService(_ => Task.FromResult(new LibrarySnapshot(clips, 1, [a,b,empty])),
            () => 1, c => c.Size, new());
        var summary = await service.SummaryAsync(default);
        Assert.Equal(3, summary.Folders.Length);
        Assert.Equal(0, summary.Folders.Single(f => f.Id == empty.Id.ToString("D")).Count);
        Assert.Equal(1, summary.Combined);
        Assert.Equal("a", Assert.Single((await service.PageAsync(new(0, 10, "", true, false, "folder", a.Id.ToString("D")), 1, default)).Items).Title);
        Assert.Equal("b", Assert.Single((await service.PageAsync(new(0, 10, "", true, false, "folder", b.Id.ToString("D")), 1, default)).Items).Title);
        Assert.Equal("a", Assert.Single((await service.PageAsync(new(0, 10, "", true, false, "combined"), 1, default)).Items).Title);
    }

    [Fact]
    public async Task MediaIdsAreStableAndBoundToStamp()
    {
        var clip = Clip("one", DateTimeOffset.UtcNow);
        var registry = new SessionMediaRegistry();
        object stamp = "s1";
        var service = Service([clip], registry, _ => stamp);
        string first = (await service.PageAsync(new(0, 1, "", true, false), 1, default)).Items[0].Id;
        string again = (await service.PageAsync(new(0, 1, "", true, false), 1, default)).Items[0].Id;
        Assert.Equal(first, again);
        Assert.True(BridgeProtocol.IsValidId(first));
        Assert.Equal(clip.Path, registry.Resolve(first, _ => "s1"));
        Assert.Null(registry.Resolve(first, _ => "changed"));
        Assert.Null(registry.Resolve("m_unknown", _ => "s1"));

        stamp = "s2";
        string changed = (await service.PageAsync(new(0, 1, "", true, false), 1, default)).Items[0].Id;
        Assert.NotEqual(first, changed);
        Assert.Null(registry.Resolve(first, _ => "s1"));
        registry.Clear();
        Assert.Null(registry.Resolve(changed, _ => "s2"));
    }

    [Fact]
    public async Task PageCancellationIsObserved()
    {
        var service = Service([Clip("one", DateTimeOffset.UtcNow)], new());
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            service.PageAsync(new(0, 1, "", true, false), 1, cts.Token));
    }

    [Fact]
    public void Native_slot_clips_to_video_row_stage_and_client_without_relaxing_web_admission()
    {
        var state=new NativeSurfaceState();var reasons=new List<SurfaceHideReason>();
        state.Changed+=()=>reasons.Add(state.Reasons);
        for(int w=900;w>=320;w-=7)
        {
            Assert.True(NativeSurfaceLayout.TryClipNativeSlot(new(100,80,w,400),new(100,100,w,380),new(90,90,w+20,400),w,480,out var rect));
            Assert.Equal(new DeviceRect(100,100,w-100,380),rect);
            state.ApplyLayout(rect,[]);Assert.True(state.Visible);
        }
        Assert.All(reasons,r=>Assert.Equal(SurfaceHideReason.None,r));
        state.Hold(SurfaceHideReason.Modal|SurfaceHideReason.Minimized);
        state.ApplyLayout(new(100,100,220,380),[]);
        Assert.False(state.Visible);state.Release(SurfaceHideReason.Modal);Assert.False(state.Visible);
        state.Release(SurfaceHideReason.Minimized);Assert.True(state.Visible);
        Assert.False(NativeSurfaceLayout.TryClipNativeSlot(new(0,0,20,20),new(18,18,20,20),new(0,0,20,20),20,20,out _));
        Assert.False(NativeSurfaceLayout.TryConvert(100,80,900,400,1,1,900,480,out _));
    }

    [Fact]
    public void SurfaceRectConvertsAtCurrentDpiAndSnapsInward()
    {
        Assert.True(NativeSurfaceLayout.TryConvert(10.2, 20.5, 400, 225, 1.5, 1.0, 1920, 1080, out var rect));
        Assert.Equal(new DeviceRect(16, 31, 599, 337), rect);
        Assert.True(NativeSurfaceLayout.TryConvert(0, 0, 100, 100, 1.0, 1.0, 100, 100, out _));
    }

    [Theory]
    [InlineData(double.NaN, 0, 100, 100, 1.0)]
    [InlineData(0, 0, double.PositiveInfinity, 100, 1.0)]
    [InlineData(-1, 0, 100, 100, 1.0)]
    [InlineData(0, 0, 0, 100, 1.0)]
    [InlineData(0, 0, 5, 5, 1.0)]
    [InlineData(0, 0, 2000, 100, 1.0)]
    [InlineData(0, 0, 100, 100, 0.1)]
    [InlineData(0, 0, 100, 100, double.NaN)]
    public void InvalidSurfaceRectsAreRejected(double x, double y, double w, double h, double scale)
    {
        Assert.False(NativeSurfaceLayout.TryConvert(x, y, w, h, scale, 1.0, 1920, 1080, out _));
    }

    [Fact]
    public void SurfaceHidesForOverlapAndHeldReasons()
    {
        var state = new NativeSurfaceState();
        Assert.False(state.Visible);
        var surface = new DeviceRect(100, 100, 640, 360);
        state.ApplyLayout(surface, [new DeviceRect(0, 0, 50, 50)]);
        Assert.True(state.Visible);

        state.ApplyLayout(surface, [new DeviceRect(700, 400, 100, 40)]);
        Assert.Equal(SurfaceHideReason.OverlapsControls, state.Reasons);
        Assert.False(state.Visible);

        state.ApplyLayout(surface, [null]);
        Assert.Equal(SurfaceHideReason.InvalidLayout, state.Reasons);

        state.ApplyLayout(surface, []);
        state.Hold(SurfaceHideReason.Modal | SurfaceHideReason.Minimized);
        Assert.False(state.Visible);
        state.Release(SurfaceHideReason.Modal);
        Assert.False(state.Visible);
        state.ApplyLayout(surface, []);
        Assert.False(state.Visible); // a new layout does not clear minimize
        state.Release(SurfaceHideReason.Minimized);
        Assert.True(state.Visible);
    }

    [Fact]
    public void AspectFitPreservesOriginalRatio()
    {
        var fit = NativeSurfaceLayout.FitAspect(new DeviceRect(0, 0, 1000, 1000), 1920, 1080);
        Assert.Equal(new DeviceRect(0, 219, 1000, 562), fit);
        Assert.Equal(new DeviceRect(219, 0, 562, 1000),
            NativeSurfaceLayout.FitAspect(new DeviceRect(0, 0, 1000, 1000), 1080, 1920));
    }

    [Fact]
    public void LifecycleEnforcesOrderAndDetachesSubscriptionsOnce()
    {
        var lifecycle = new WebHostLifecycle();
        Assert.False(lifecycle.MarkReady());
        Assert.True(lifecycle.TryBeginCreate());
        Assert.False(lifecycle.TryBeginCreate());
        int attached = 0, detached = 0;
        Assert.True(lifecycle.Attach(() => attached++, () => detached++));
        Assert.True(lifecycle.BeginNavigate());
        Assert.True(lifecycle.MarkReady());
        Assert.True(lifecycle.Suspend());
        Assert.False(lifecycle.Suspend());
        Assert.True(lifecycle.Resume());
        Assert.True(lifecycle.Renavigate());
        Assert.True(lifecycle.MarkReady());

        Assert.True(lifecycle.Close());
        Assert.False(lifecycle.Close());
        Assert.Equal((1, 1), (attached, detached));
        Assert.Equal(0, lifecycle.SubscriptionCount);
        Assert.False(lifecycle.Attach(() => attached++, () => detached++));

        Assert.True(lifecycle.TryBeginCreate());
        Assert.Equal(2, lifecycle.Generation);
    }

    [Theory]
    [InlineData("https://muninn.local/index.html", true)]
    [InlineData("https://muninn.local/index.html#/library", true)]
    [InlineData("https://muninn.local/index.html?x=1", false)]
    [InlineData("https://muninn.local/other.html", false)]
    [InlineData("https://example.com/", false)]
    [InlineData("file:///C:/index.html", false)]
    public void OnlyTheBundledDocumentMayLoad(string uri, bool allowed)
    {
        Assert.Equal(allowed, WebPreview.IsAllowedDocument(uri));
    }

    private sealed class FakeWindow : IWebHostWindow
    {
        public List<string> Calls { get; } = [];
        public void Minimize() => Calls.Add("min");
        public void ToggleMaximize() => Calls.Add("max");
        public void CloseUi() => Calls.Add("close");
    }

    private static WebBridgeSession Session(Sink sink, FakeWindow window, WebHostLifecycle lifecycle, List<Action> posted,
        LibraryPageService? library = null)
    {
        library ??= Service(null, new());
        var snapshot = new AppSnapshotService(
            () => new RecordingDto("off", false, "", null),
            () => new SettingsDto(false, 60, null, "Separate"),
            () => new GamesDto([], false),
            library.SummaryAsync);
        return new WebBridgeSession(sink, lifecycle, snapshot, library, window, posted.Add);
    }

    [Fact]
    public async Task SessionExposesOnlyReadOnlySubsetAndExactCapabilities()
    {
        var sink = new Sink();
        var lifecycle = new WebHostLifecycle();
        lifecycle.TryBeginCreate();
        lifecycle.BeginNavigate();
        using var session = Session(sink, new FakeWindow(), lifecycle, []);

        await session.HandleAsync(Request("s1", "app.snapshot"), Source);
        var result = sink.Reply("s1").GetProperty("result");
        var capabilities = result.GetProperty("capabilities").EnumerateArray().Select(c => c.GetString()).ToArray();
        Assert.Equal(WebBridgeSession.Methods.Append("request.cancel").ToArray(), capabilities);
        Assert.DoesNotContain("media.thumbnail", capabilities);
        Assert.False(result.GetProperty("library").GetProperty("available").GetBoolean());
        Assert.False(result.GetProperty("games").GetProperty("complete").GetBoolean());
        Assert.Equal("off", result.GetProperty("recording").GetProperty("mode").GetString());

        await session.HandleAsync(Request("s2", "app.snapshot", "{\"x\":1}"), Source);
        Assert.Equal("invalid_params", sink.Reply("s2").GetProperty("error").GetProperty("code").GetString());

        await session.HandleAsync(Request("p1", "library.page", "{\"offset\":0,\"limit\":10}"), Source);
        Assert.Equal("unavailable", sink.Reply("p1").GetProperty("error").GetProperty("code").GetString());

        foreach (string method in new[] { "playback.load", "playback.play", "settings.update", "library.export" })
        {
            await session.HandleAsync(Request("u" + method.Replace('.', '_'), method), Source);
            Assert.Equal("unsupported_method", sink.Last().GetProperty("error").GetProperty("code").GetString());
        }

        await session.HandleAsync(Request("r1", "ui.ready"), Source);
        Assert.Equal(WebHostPhase.Ready, lifecycle.Phase);
    }

    [Fact]
    public async Task WindowCloseRepliesBeforeClosingUi()
    {
        var sink = new Sink();
        var window = new FakeWindow();
        var posted = new List<Action>();
        using var session = Session(sink, window, new WebHostLifecycle(), posted);

        await session.HandleAsync(Request("w1", "window.minimize"), Source);
        await session.HandleAsync(Request("w2", "window.toggleMaximize"), Source);
        await session.HandleAsync(Request("w3", "window.close"), Source);
        Assert.True(sink.Reply("w3").GetProperty("ok").GetBoolean());
        Assert.Equal(new[] { "min", "max" }, window.Calls);
        Assert.Single(posted);
        posted[0]();
        Assert.Equal(new[] { "min", "max", "close" }, window.Calls);
    }

    [Fact]
    public void RecordingModeMapsByNameAndUnknownIsUnavailable()
    {
        Assert.Equal("gameTriggered", AppSnapshotMapping.CamelEnum("GameTriggered"));
        var state = new Muninn.Recording.RecorderState(true, null, "Desktop recording", [], [])
        {
            Mode = Muninn.Recording.RecordingMode.ManualDesktop,
        };
        var dto = AppSnapshotMapping.Recording(state);
        Assert.Equal("manualDesktop", dto.Mode);
        Assert.True(dto.Running);
    }
}

/// <summary>
/// Source-level seams for the opt-in native playback preview. No WebView2,
/// no libmpv, no HWND: a fake engine, fake geometry and scratch fixtures only.
/// </summary>
public sealed class WebPlaybackTests : IDisposable
{
    private const string Source = "https://muninn.local/index.html";
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "Muninn.Tests.WebPlayback", Guid.NewGuid().ToString("N"));

    public WebPlaybackTests() => Directory.CreateDirectory(_folder);

    public void Dispose()
    {
        try { Directory.Delete(_folder, recursive: true); } catch (IOException) { }
    }

    private sealed class Probe : IDisposable
    {
        public int Disposed;
        public void Dispose() => Disposed++;
    }

    private sealed class FakeEngine : IPlaybackEngine
    {
        private long _next;
        public event Action<long, int>? Ready;
        public Dictionary<string, string> Props { get; } = new(StringComparer.Ordinal)
        {
            ["pause"] = "yes", ["volume"] = "100", ["mute"] = "no", ["eof-reached"] = "no",
            ["duration"] = "10", ["time-pos"] = "0",
            ["track-list/count"] = "2", ["track-list/0/type"] = "video", ["track-list/1/type"] = "audio",
            ["track-list/1/id"] = "1",
        };
        public List<string> Calls { get; } = [];
        public List<string> Inputs { get; } = [];
        public bool RejectLoad, RejectCommands, Disposed;

        public long Load(string input, IDisposable? reads, CancellationToken token)
        {
            Inputs.Add(input);
            if (RejectLoad)
            {
                reads?.Dispose();
                return 0;
            }
            return ++_next;
        }

        public void Stop() => Calls.Add("stop");
        public bool Set(string name, string value)
        {
            Calls.Add($"set {name}={value}");
            if (RejectCommands) return false;
            Props[name] = value;
            return true;
        }
        public string? Get(string name) => Props.TryGetValue(name, out var v) ? v : null;
        public bool Command(params string[] args)
        {
            Calls.Add(string.Join(' ', args));
            return !RejectCommands;
        }
        public void Raise(long entry, int error) => Ready?.Invoke(entry, error);
        public void Dispose()
        {
            Disposed = true;
            Calls.Add("dispose");
        }
    }

    private sealed class FakeGeometry : ISurfaceGeometry
    {
        public bool Ok = true;
        public bool TryMap(PlaybackLayoutRequest layout, out DeviceRect rect)
        {
            rect = new(layout.X + 4, layout.Y + 4, layout.Width, layout.Height);
            return Ok;
        }
    }

    private sealed class Harness
    {
        public FakeEngine Engine { get; } = new();
        public FakeGeometry Geometry { get; } = new();
        public NativeSurfaceState Surface { get; } = new();
        public List<Action> Posted { get; } = [];
        public long Now;
        public int EnginesCreated;
        public Func<string, CancellationToken, Task<PlaybackSource>> Resolve { get; set; } =
            (id, _) => Task.FromResult(new PlaybackSource(@"\\?\Volume{fixture}\" + id, new Probe(), null));
        public PlaybackController Controller { get; }

        public Harness()
        {
            Controller = new PlaybackController(() => { EnginesCreated++; return Engine; }, (id, t) => Resolve(id, t),
                Surface, Geometry, Posted.Add, () => Now);
        }

        public void Pump()
        {
            var actions = Posted.ToArray();
            Posted.Clear();
            foreach (var action in actions) action();
        }

        public async Task<PlaybackStateDto> OpenReadyAsync(string id)
        {
            await Controller.OpenAsync(id, CancellationToken.None);
            Engine.Raise(Engine.Inputs.Count, 0);
            Pump();
            Now += PlaybackContract.MinPollIntervalMs;
            return Controller.State(id);
        }
    }

    [Fact]
    public async Task Pending_watch_prepares_an_empty_player_but_never_loads_a_cancelled_probe()
    {
        var h = new Harness();
        var pending = new TaskCompletionSource<PlaybackSource>(TaskCreationOptions.RunContinuationsAsynchronously);
        h.Resolve = (_, _) => pending.Task;
        using var cancel = new CancellationTokenSource();
        using var controller = h.Controller;
        var reads = new Probe();
        var open = controller.OpenAsync("pending", cancel.Token, prepareDuringProbe: true);
        Assert.Equal(1, h.EnginesCreated);
        Assert.Empty(h.Engine.Inputs);
        cancel.Cancel();
        pending.SetResult(new PlaybackSource("unused", reads, null));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => open);
        Assert.Empty(h.Engine.Inputs);
        Assert.Equal(1, reads.Disposed);
    }

    [Fact]
    public async Task Pending_watch_waits_for_the_probe_and_releases_reads_on_player_failure()
    {
        var pending = new TaskCompletionSource<PlaybackSource>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var controller = new PlaybackController(() => throw new InvalidOperationException(),
            (_, _) => pending.Task, new NativeSurfaceState(), new FakeGeometry(), action => action());
        var reads = new Probe();
        var open = controller.OpenAsync("pending", default, prepareDuringProbe: true);
        Assert.False(open.IsCompleted);
        pending.SetResult(new PlaybackSource("unused", reads, null));
        Assert.Equal(PlaybackStateDto.Failed, (await open).Status);
        Assert.Equal(1, reads.Disposed);
    }

    [Theory]
    [InlineData(0,5,.04)]
    [InlineData(2.6,5,.225)]
    [InlineData(4,30,.08)]
    [InlineData(4,60,.08)]
    [InlineData(4,0,.08)]
    public void NativeSeekToleranceRespectsDecodedFrameCadence(double target,double fps,double expected)
        => Assert.Equal(expected,Muninn.NativeUi.NativeWindow.SeekFrameTolerance(target,fps),6);

    [Theory]
    [InlineData("matroska,webm", "Lavf63.1.102", 6.521, 2.5, 0, 4.021)]
    [InlineData("matroska,webm", "Lavf63.1.102", 4.021, 0, 0, null)]
    [InlineData("matroska,webm", "Lavf63.1.102", 4, 5, 0, null)]
    [InlineData("matroska,webm", "Lavf63.1.102", 6.521, 2.5, 6, null)]
    [InlineData("mov,mp4,m4a", "Lavf63.1.102", 6.521, 2.5, 0, null)]
    [InlineData("matroska,webm", "unknown", 6.521, 2.5, 0, null)]
    public void RelativeDurationOnlyCorrectsKnownPositiveMatroskaOrigin(string format,string encoder,double duration,double start,double streamDuration,double? expected)
    {
        var actual=Muninn.Media.MediaInfo.NormalizeLavfMatroskaDuration(format,encoder,duration,start,streamDuration);
        if(expected is double e) Assert.Equal(e,actual!.Value,6); else Assert.Null(actual);
    }

    [Fact]
    public async Task NativeReady_observes_ready_even_with_recent_loading_snapshot()
    {
        var h=new Harness();using var controller=h.Controller;
        var opening=await controller.OpenAsync("m_a",default);
        Assert.Equal(PlaybackStateDto.Loading,opening.Status);
        PlaybackStateDto? observed=null;
        controller.NativeReady+=()=>{observed=controller.State("m_a");};
        h.Engine.Raise(1,0);h.Pump();
        Assert.NotNull(observed);Assert.Equal(PlaybackStateDto.Ready,observed.Status);
        Assert.Equal(0,observed.PositionSeconds);
    }

    [Fact]
    public async Task NativeScrubSettlementRequiresActualNonSeekingEngine()
    {
        var h = new Harness();
        using var controller=h.Controller;
        await h.OpenReadyAsync("m_a");
        h.Engine.Props["time-pos"]="2.5";
        h.Engine.Props["seeking"]="yes";
        Assert.False(controller.TryReadSettledPosition("m_a",out _));
        h.Engine.Props.Remove("seeking");
        Assert.False(controller.TryReadSettledPosition("m_a",out _));
        h.Engine.Props["seeking"]="no";
        h.Engine.Props["time-pos"]="NaN";
        Assert.False(controller.TryReadSettledPosition("m_a",out _));
        h.Engine.Props["time-pos"]="2.466667";
        Assert.True(controller.TryReadSettledPosition("m_a",out var position));
        Assert.Equal(2.466667,position,6);
        Assert.Throws<BridgeException>(()=>controller.TryReadSettledPosition("wrong",out _));
    }

    [Fact]
    public async Task NativeScopeSwitchAfterEndKeepsCursorWhileRestoreSeekIsPending()
    {
        var h = new Harness();
        using var controller=h.Controller;
        await h.OpenReadyAsync("m_a");
        var e=h.Engine.Props;
        double[] Seeks()=>h.Engine.Calls.Where(c=>c.StartsWith("seek ",StringComparison.Ordinal))
            .Select(c=>double.Parse(c.Split(' ')[1],System.Globalization.CultureInfo.InvariantCulture)).ToArray();
        void Poll(){h.Now+=PlaybackContract.MinPollIntervalMs;controller.State("m_a");}
        // Play the first part to its endpoint.
        controller.SetNativeScope("m_a",new Muninn.Media.MediaRange(1,2.5),false);
        controller.Command(new("m_a",PlaybackAction.Play,null));
        (e["time-pos"],e["eof-reached"],e["pause"])=("2.5","yes","yes");
        Poll();
        Assert.Equal(2.5,controller.NativeStoppedScopeEnd);
        // A new part containing the cursor: the restore seek is queued, but mpv still reports the old EOF.
        h.Engine.Calls.Clear();
        controller.SetNativeScope("m_a",new Muninn.Media.MediaRange(2,4),false);
        Assert.Equal([2.5],Seeks());
        Poll();
        Assert.Null(controller.NativeStoppedScopeEnd);
        controller.Command(new("m_a",PlaybackAction.Play,null));
        Assert.Equal([2.5],Seeks()); // never restarted at the new part's start
        // No poll needs to observe the seek landing: once playback reaches the new endpoint it is detected
        // and Play restarts the part.
        (e["time-pos"],e["eof-reached"],e["pause"])=("4","yes","yes");
        Poll();
        Assert.Equal(4,controller.NativeStoppedScopeEnd);
        controller.Command(new("m_a",PlaybackAction.Play,null));
        Assert.Equal([2.5,2],Seeks());
    }

    [Theory]
    [InlineData(3.1,true)]
    [InlineData(1.5,false)]
    [InlineData(4,false)]
    public async Task PlayAfterPausedSeekUsesTheRequestedPartPositionOnce(double target,bool inside)
    {
        var h=new Harness();
        using var controller=h.Controller;
        await h.OpenReadyAsync("m_a");
        var e=h.Engine.Props;
        controller.SetNativeScope("m_a",new Muninn.Media.MediaRange(2,4),false);
        controller.Command(new("m_a",PlaybackAction.Play,null));
        (e["time-pos"],e["eof-reached"],e["pause"])=("4","yes","yes");
        h.Now+=PlaybackContract.MinPollIntervalMs;
        controller.State("m_a");
        Assert.Equal(4,controller.NativeStoppedScopeEnd);
        h.Engine.Calls.Clear();
        // This engine accepts the seek but deliberately leaves the old EOF and time-pos visible.
        controller.Command(new("m_a",PlaybackAction.Seek,target));
        controller.Command(new("m_a",PlaybackAction.Play,null));
        double[] Seeks()=>h.Engine.Calls.Where(c=>c.StartsWith("seek ",StringComparison.Ordinal))
            .Select(c=>double.Parse(c.Split(' ')[1],System.Globalization.CultureInfo.InvariantCulture)).ToArray();
        Assert.Equal(inside?new[]{target}:new[]{target,2d},Seeks());
        (e["time-pos"],e["eof-reached"],e["pause"])=("4","yes","yes");
        controller.Command(new("m_a",PlaybackAction.Play,null));
        Assert.Equal(inside?new[]{target,2d}:new[]{target,2d,2d},Seeks());
    }

    [Fact]
    public async Task NativeDetachTransfersEngineWithoutDisposingAndRejectsQueuedReady()
    {
        var h = new Harness();
        await h.Controller.OpenAsync("m_a", CancellationToken.None);
        h.Engine.Raise(1, 0);
        Assert.Single(h.Posted);
        var detached=h.Controller.DetachEngineForDisposal();
        Assert.Same(h.Engine,detached);
        Assert.False(h.Engine.Disposed);
        Assert.Null(h.Controller.ActiveId);
        Assert.False(h.Surface.Visible);
        Assert.False(h.Controller.HasEngine);
        Assert.Null(h.Controller.DetachEngineForDisposal());
        h.Pump();
        h.Engine.Raise(1,0);
        Assert.Empty(h.Posted);
        h.Controller.Dispose();
        Assert.False(h.Engine.Disposed);
        await Task.Run(detached!.Dispose);
        Assert.True(h.Engine.Disposed);
        Assert.Single(h.Engine.Calls,c=>c=="dispose");
    }

    private static JsonElement Params(string json) => JsonDocument.Parse(json).RootElement;

    private static string Code(Action action) => Assert.Throws<BridgeException>(action).Error.Code;

    [Fact]
    public async Task OpenIsPausedLoadingUntilMarshalledReadyCallback()
    {
        var h = new Harness();
        var opened = await h.Controller.OpenAsync("m_a", CancellationToken.None);
        Assert.Equal("loading", opened.Status);
        Assert.True(opened.Paused);
        Assert.Null(opened.PositionSeconds);
        Assert.Null(opened.Error);

        h.Engine.Raise(1, 0); // mpv event thread
        Assert.Equal("loading", h.Controller.State("m_a").Status);
        Assert.Single(h.Posted);
        h.Pump();
        h.Now += PlaybackContract.MinPollIntervalMs;

        var ready = h.Controller.State("m_a");
        Assert.Equal("ready", ready.Status);
        Assert.True(ready.Paused);
        Assert.Equal(0, ready.PositionSeconds);
        Assert.Equal(10, ready.DurationSeconds);
        Assert.Equal(100, ready.Volume);
        Assert.False(ready.Muted);
        Assert.Contains("set pause=yes", h.Engine.Calls);
    }

    [Fact]
    public async Task OpenReplacesEarlierPlaybackAndStaleCallbacksAndIdsCannotAffectNewMedia()
    {
        var h = new Harness();
        await h.Controller.OpenAsync("m_a", CancellationToken.None);
        h.Engine.Raise(1, 0);
        await h.Controller.OpenAsync("m_b", CancellationToken.None);
        Assert.Contains("stop", h.Engine.Calls);
        h.Pump(); // stale ready for entry 1
        Assert.Equal("loading", h.Controller.State("m_b").Status);

        h.Engine.Raise(1, -2); // stale failure
        h.Pump();
        h.Now += PlaybackContract.MinPollIntervalMs;
        Assert.Equal("loading", h.Controller.State("m_b").Status);

        int calls = h.Engine.Calls.Count;
        Assert.Equal("not_found", Code(() => h.Controller.State("m_a")));
        Assert.Equal("not_found", Code(() => h.Controller.Close("m_a")));
        Assert.Equal("not_found", Code(() => h.Controller.Layout(new("m_a", 0, 0, 0, 0, 100, 100, true))));
        Assert.Equal("not_found", Code(() => h.Controller.Command(new("m_a", PlaybackAction.Play, null))));
        Assert.Equal(calls, h.Engine.Calls.Count);
        Assert.Equal("m_b", h.Controller.ActiveId);

        h.Engine.Raise(2, 0);
        h.Pump();
        h.Now += PlaybackContract.MinPollIntervalMs;
        Assert.Equal("ready", h.Controller.State("m_b").Status);
        Assert.Equal(1, h.EnginesCreated); // one player per host
    }

    [Fact]
    public async Task SupersededResolutionDisposesItsVerifiedReads()
    {
        var h = new Harness();
        var pending = new TaskCompletionSource<PlaybackSource>();
        h.Resolve = (_, _) => pending.Task;
        var first = h.Controller.OpenAsync("m_a", CancellationToken.None);

        h.Resolve = (id, _) => Task.FromResult(new PlaybackSource("in-" + id, new Probe(), null));
        await h.Controller.OpenAsync("m_b", CancellationToken.None);

        var late = new Probe();
        pending.SetResult(new PlaybackSource("in-a", late, null));
        var ex = await Assert.ThrowsAsync<BridgeException>(() => first);
        Assert.Equal("cancelled", ex.Error.Code);
        Assert.Equal(1, late.Disposed);
        Assert.Equal("m_b", h.Controller.ActiveId);
        Assert.Equal(["in-m_b"], h.Engine.Inputs);
    }

    [Fact]
    public async Task CloseDuringResolutionCancelsAndDisposesLateReads()
    {
        var h = new Harness();
        var pending = new TaskCompletionSource<PlaybackSource>();
        CancellationToken resolving = default;
        h.Resolve = (_, token) => { resolving = token; return pending.Task; };
        var open = h.Controller.OpenAsync("m_a", CancellationToken.None);
        h.Controller.Close("m_a");
        Assert.True(resolving.IsCancellationRequested);
        var late = new Probe();
        pending.SetResult(new PlaybackSource("in-a", late, null));
        var ex = await Assert.ThrowsAsync<BridgeException>(() => open);
        Assert.Equal("cancelled", ex.Error.Code);
        Assert.Equal(1, late.Disposed);
        Assert.Null(h.Controller.ActiveId);
        Assert.Empty(h.Engine.Inputs);
    }

    [Fact]
    public async Task CancelledOpenDisposesReadsAndNeverLoads()
    {
        var h = new Harness();
        var probe = new Probe();
        using var cts = new CancellationTokenSource();
        h.Resolve = (_, _) =>
        {
            cts.Cancel();
            return Task.FromResult(new PlaybackSource("in", probe, null));
        };
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => h.Controller.OpenAsync("m_a", cts.Token));
        Assert.Equal(1, probe.Disposed);
        Assert.Empty(h.Engine.Inputs);
    }

    [Fact]
    public async Task UnsupportedSourceIsExplicitAndCreatesNoPlayer()
    {
        var h = new Harness();
        var probe = new Probe();
        h.Resolve = (_, _) => Task.FromResult(new PlaybackSource(null, probe, PlaybackStateDto.UnsupportedSource));
        var state = await h.Controller.OpenAsync("m_a", CancellationToken.None);
        Assert.Equal("error", state.Status);
        Assert.Equal("unsupported_source", state.Error);
        Assert.Equal(1, probe.Disposed);
        Assert.Equal(0, h.EnginesCreated);
        Assert.Equal("unavailable", Code(() => h.Controller.Command(new("m_a", PlaybackAction.Play, null))));
        Assert.Equal("invalid_params", Code(() => h.Controller.Layout(new("m_a", 0, 0, 100, 100, 200, 200, false))));
        Assert.False(h.Surface.Visible);
    }

    [Fact]
    public async Task RejectedLoadAndFailedReadyReportErrorWithoutPaths()
    {
        var h = new Harness();
        h.Engine.RejectLoad = true;
        var rejected = await h.Controller.OpenAsync("m_a", CancellationToken.None);
        Assert.Equal("load_failed", rejected.Error);

        h.Engine.RejectLoad = false;
        await h.Controller.OpenAsync("m_b", CancellationToken.None);
        h.Engine.Raise(1, -13);
        h.Pump();
        h.Now += PlaybackContract.MinPollIntervalMs;
        var failed = h.Controller.State("m_b");
        Assert.Equal("error", failed.Status);
        Assert.Equal("load_failed", failed.Error);
        string json = BridgeProtocol.Success("r1", failed);
        Assert.DoesNotContain("Volume{", json, StringComparison.Ordinal);
        Assert.DoesNotContain(@"\\", json, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(1, null, true)]
    [InlineData(2, "QuickClip Full Mix", true)]
    [InlineData(2, "Game", false)]
    [InlineData(2, null, false)]
    public void AudioSelectionPlaysOnlyTheMixOrASingleTrack(int audioTracks, string? firstTitle, bool supported)
    {
        var engine = new FakeEngine();
        engine.Props.Clear();
        engine.Props["track-list/count"] = (audioTracks + 1).ToString(System.Globalization.CultureInfo.InvariantCulture);
        engine.Props["track-list/0/type"] = "video";
        for (int i = 1; i <= audioTracks; i++)
        {
            engine.Props[$"track-list/{i}/type"] = "audio";
            engine.Props[$"track-list/{i}/id"] = i == 1 ? "3" : "7";
        }
        if (firstTitle != null) engine.Props["track-list/1/title"] = firstTitle;
        Assert.Equal(supported, PlaybackController.SelectAudio(engine));
        Assert.Equal(supported && audioTracks > 1, engine.Calls.Contains("set aid=3"));
        Assert.DoesNotContain("set aid=7", engine.Calls);
    }

    [Fact]
    public async Task MultiTrackWithoutMixStopsAndReportsUnsupported()
    {
        var h = new Harness();
        h.Engine.Props["track-list/count"] = "3";
        h.Engine.Props["track-list/2/type"] = "audio";
        h.Engine.Props["track-list/2/id"] = "2";
        var state = await h.OpenReadyAsync("m_a");
        Assert.Equal("error", state.Status);
        Assert.Equal("unsupported_source", state.Error);
        Assert.Contains("stop", h.Engine.Calls);
        Assert.DoesNotContain(h.Engine.Calls, c => c.StartsWith("set aid", StringComparison.Ordinal));
        Assert.Equal("unavailable", Code(() => h.Controller.Command(new("m_a", PlaybackAction.Play, null))));
    }

    [Fact]
    public async Task CommandsUseActualEngineStateAndBoundedValues()
    {
        var h = new Harness();
        await h.Controller.OpenAsync("m_a", CancellationToken.None);
        Assert.Equal("unavailable", Code(() => h.Controller.Command(new("m_a", PlaybackAction.Play, null))));
        h.Engine.Raise(1, 0);
        h.Pump();

        Assert.False(h.Controller.Command(new("m_a", PlaybackAction.Play, null)).Paused);
        Assert.True(h.Controller.Command(new("m_a", PlaybackAction.Pause, null)).Paused);
        h.Controller.Command(new("m_a", PlaybackAction.Seek, 5));
        Assert.Contains("seek 5 absolute+exact", h.Engine.Calls);
        Assert.Equal("invalid_params", Code(() => h.Controller.Command(new("m_a", PlaybackAction.Seek, 10.5))));
        Assert.Equal(40, h.Controller.Command(new("m_a", PlaybackAction.Volume, 40)).Volume);
        Assert.True(h.Controller.Command(new("m_a", PlaybackAction.Mute, null)).Muted);
        Assert.False(h.Controller.Command(new("m_a", PlaybackAction.Unmute, null)).Muted);
        h.Controller.Command(new("m_a", PlaybackAction.StepForward, null));
        h.Controller.Command(new("m_a", PlaybackAction.StepBackward, null));
        Assert.Contains("frame-step", h.Engine.Calls);
        Assert.Contains("frame-back-step", h.Engine.Calls);

        h.Engine.Props["volume"] = "130"; // mpv allows boost; the bridge reports 0..100
        Assert.Equal(100, h.Controller.Command(new("m_a", PlaybackAction.Pause, null)).Volume);
        h.Engine.Props["eof-reached"] = "yes";
        Assert.Equal("ended", h.Controller.Command(new("m_a", PlaybackAction.Pause, null)).Status);
        h.Engine.Props["eof-reached"] = "no";
        Assert.Equal("ready", h.Controller.Command(new("m_a", PlaybackAction.Seek, 1)).Status);

        h.Engine.RejectCommands = true;
        Assert.Equal("unavailable", Code(() => h.Controller.Command(new("m_a", PlaybackAction.Play, null))));
    }

    [Fact]
    public async Task UnknownDurationRejectsSeek()
    {
        var h = new Harness();
        h.Engine.Props.Remove("duration");
        await h.OpenReadyAsync("m_a");
        Assert.Equal("invalid_params", Code(() => h.Controller.Command(new("m_a", PlaybackAction.Seek, 1))));
    }

    [Fact]
    public async Task StatePollingIsBoundedTo4Hz()
    {
        var h = new Harness();
        await h.OpenReadyAsync("m_a");
        h.Engine.Props["time-pos"] = "2.5";
        h.Now += PlaybackContract.MinPollIntervalMs - 1;
        Assert.Equal(0, h.Controller.State("m_a").PositionSeconds);
        h.Now += 1;
        Assert.Equal(2.5, h.Controller.State("m_a").PositionSeconds);
    }

    [Fact]
    public async Task LayoutHidesImmediatelyAndRejectsInvalidGeometry()
    {
        var h = new Harness();
        await h.OpenReadyAsync("m_a");
        h.Controller.Layout(new("m_a", 10, 20, 320, 180, 1000, 600, false));
        Assert.True(h.Surface.Visible);
        Assert.Equal(new DeviceRect(14, 24, 320, 180), h.Surface.Bounds);

        h.Controller.Layout(new("m_a", 0, 0, 0, 0, 1000, 600, true)); // zero rect allowed only hidden
        Assert.False(h.Surface.Visible);

        h.Controller.Layout(new("m_a", 10, 20, 320, 180, 1000, 600, false));
        Assert.Equal("invalid_params", Code(() => h.Controller.Layout(new("m_a", 0, 0, 0, 0, 1000, 600, false))));
        Assert.False(h.Surface.Visible);

        h.Controller.Layout(new("m_a", 10, 20, 320, 180, 1000, 600, false));
        Assert.Equal("invalid_params", Code(() => h.Controller.Layout(new("m_a", 900, 0, 320, 180, 1000, 600, false))));
        Assert.False(h.Surface.Visible);

        h.Controller.Layout(new("m_a", 10, 20, 320, 180, 1000, 600, false));
        h.Geometry.Ok = false; // native host disagrees with the page
        Assert.Equal("invalid_params", Code(() => h.Controller.Layout(new("m_a", 10, 20, 320, 180, 1000, 600, false))));
        Assert.False(h.Surface.Visible);

        h.Geometry.Ok = true;
        h.Controller.Layout(new("m_a", 10, 20, 320, 180, 1000, 600, false));
        h.Surface.Hold(SurfaceHideReason.Minimized);
        Assert.False(h.Surface.Visible);
        h.Surface.Release(SurfaceHideReason.Minimized);
        Assert.True(h.Surface.Visible);
        h.Controller.InvalidateLayout(); // resize / DPI / padding change
        Assert.False(h.Surface.Visible);
    }

    [Fact]
    public async Task CloseNavigationAndDisposeReleaseThePlayer()
    {
        var h = new Harness();
        await h.OpenReadyAsync("m_a");
        h.Controller.Layout(new("m_a", 10, 20, 320, 180, 1000, 600, false));
        h.Controller.Close("m_a");
        Assert.False(h.Surface.Visible);
        Assert.Null(h.Controller.ActiveId);
        Assert.Equal("not_found", Code(() => h.Controller.State("m_a")));

        await h.OpenReadyAsync("m_b");
        h.Controller.CloseAll(); // navigation
        Assert.Null(h.Controller.ActiveId);

        await h.Controller.OpenAsync("m_c", CancellationToken.None);
        h.Engine.Raise(3, 0); // callback queued, then the host closes
        h.Controller.Dispose();
        Assert.True(h.Engine.Disposed);
        h.Pump(); // late callback after dispose is ignored
        Assert.Equal("closed", Code(() => h.Controller.State("m_c")));
        await Assert.ThrowsAsync<BridgeException>(() => h.Controller.OpenAsync("m_d", CancellationToken.None));
    }

    [Theory]
    [InlineData("{\"id\":\"m_a\",\"action\":\"play\",\"value\":null}", true)]
    [InlineData("{\"id\":\"m_a\",\"action\":\"seek\",\"value\":1.5}", true)]
    [InlineData("{\"id\":\"m_a\",\"action\":\"volume\",\"value\":100}", true)]
    [InlineData("{\"id\":\"m_a\",\"action\":\"volume\",\"value\":100.5}", false)]
    [InlineData("{\"id\":\"m_a\",\"action\":\"volume\",\"value\":-1}", false)]
    [InlineData("{\"id\":\"m_a\",\"action\":\"seek\",\"value\":-1}", false)]
    [InlineData("{\"id\":\"m_a\",\"action\":\"seek\",\"value\":null}", false)]
    [InlineData("{\"id\":\"m_a\",\"action\":\"play\",\"value\":1}", false)]
    [InlineData("{\"id\":\"m_a\",\"action\":\"play\"}", false)]
    [InlineData("{\"id\":\"m_a\",\"action\":\"play\",\"value\":null,\"x\":1}", false)]
    [InlineData("{\"id\":\"m_a\",\"action\":\"rewind\",\"value\":null}", false)]
    [InlineData("{\"id\":\"m_a\",\"action\":\"seek\",\"value\":\"1\"}", false)]
    [InlineData("{\"id\":1,\"action\":\"play\",\"value\":null}", false)]
    [InlineData("{\"id\":\"bad id\",\"action\":\"play\",\"value\":null}", false)]
    public void CommandParamsAreStrict(string json, bool valid)
    {
        if (valid) PlaybackContract.ParseCommand(Params(json));
        else Assert.Equal("invalid_params", Code(() => PlaybackContract.ParseCommand(Params(json))));
    }

    [Theory]
    [InlineData("{\"id\":\"m_a\",\"x\":0,\"y\":0,\"width\":0,\"height\":0,\"viewportWidth\":0,\"viewportHeight\":0,\"hidden\":true}", true)]
    [InlineData("{\"id\":\"m_a\",\"x\":1,\"y\":2,\"width\":30,\"height\":40,\"viewportWidth\":800,\"viewportHeight\":600,\"hidden\":false}", true)]
    [InlineData("{\"id\":\"m_a\",\"x\":-1,\"y\":0,\"width\":30,\"height\":40,\"viewportWidth\":800,\"viewportHeight\":600,\"hidden\":false}", false)]
    [InlineData("{\"id\":\"m_a\",\"x\":1.5,\"y\":0,\"width\":30,\"height\":40,\"viewportWidth\":800,\"viewportHeight\":600,\"hidden\":false}", false)]
    [InlineData("{\"id\":\"m_a\",\"x\":0,\"y\":0,\"width\":30,\"height\":40,\"viewportWidth\":800,\"viewportHeight\":600,\"hidden\":\"no\"}", false)]
    [InlineData("{\"id\":\"m_a\",\"x\":0,\"y\":0,\"width\":30,\"height\":40,\"viewportWidth\":800,\"viewportHeight\":600}", false)]
    [InlineData("{\"id\":\"m_a\",\"x\":0,\"y\":0,\"width\":30,\"height\":40,\"viewportWidth\":800,\"viewportHeight\":600,\"hidden\":false,\"z\":1}", false)]
    [InlineData("{\"id\":\"m_a\",\"x\":0,\"y\":0,\"width\":99999,\"height\":40,\"viewportWidth\":800,\"viewportHeight\":600,\"hidden\":false}", false)]
    public void LayoutParamsAreStrict(string json, bool valid)
    {
        if (valid) PlaybackContract.ParseLayout(Params(json));
        else Assert.Equal("invalid_params", Code(() => PlaybackContract.ParseLayout(Params(json))));
    }

    [Fact]
    public void IdParamsRejectExtras()
    {
        Assert.Equal("m_a", PlaybackContract.ParseId(Params("{\"id\":\"m_a\"}")));
        Assert.Equal("invalid_params", Code(() => PlaybackContract.ParseId(Params("{\"id\":\"m_a\",\"x\":1}"))));
        Assert.Equal("invalid_params", Code(() => PlaybackContract.ParseId(Params("{}"))));
    }

    [Fact]
    public void CssRectMapsThroughContentOriginDpiAndZoom()
    {
        // 1.5 DPI, zoom 1, root padding 4 DIP => origin 6 device px; view 1500x900 device = 1000x600 CSS.
        var layout = new PlaybackLayoutRequest("m_a", 100, 50, 320, 180, 1000, 600, false);
        Assert.True(PlaybackContract.TryMapToClient(layout, (6, 6), (1500, 900), 1.5, 1.0, (1512, 912), out var rect));
        Assert.Equal(new DeviceRect(156, 81, 480, 270), rect);

        // Zoom 1.25 shrinks the CSS viewport the page must report (1500 / 1.875 = 800).
        var zoomed = new PlaybackLayoutRequest("m_a", 0, 0, 100, 100, 800, 480, false);
        Assert.True(PlaybackContract.TryMapToClient(zoomed, (6, 6), (1500, 900), 1.5, 1.25, (1512, 912), out var z));
        Assert.Equal(new DeviceRect(6, 6, 187, 187), z);

        // Reported viewport disagrees with the actual WebView2 viewport.
        Assert.False(PlaybackContract.TryMapToClient(layout with { ViewportWidth = 1200 }, (6, 6), (1500, 900), 1.5, 1.0, (1512, 912), out _));
        // Exceeds the viewport / client; hidden, zero or non-finite scale never maps.
        Assert.False(PlaybackContract.TryMapToClient(layout with { X = 900 }, (6, 6), (1500, 900), 1.5, 1.0, (1512, 912), out _));
        Assert.False(PlaybackContract.TryMapToClient(layout, (6, 6), (1500, 900), 1.5, 1.0, (600, 912), out _));
        Assert.False(PlaybackContract.TryMapToClient(layout with { Hidden = true }, (6, 6), (1500, 900), 1.5, 1.0, (1512, 912), out _));
        Assert.False(PlaybackContract.TryMapToClient(layout with { Width = 0 }, (6, 6), (1500, 900), 1.5, 1.0, (1512, 912), out _));
        Assert.False(PlaybackContract.TryMapToClient(layout, (6, 6), (1500, 900), double.NaN, 1.0, (1512, 912), out _));
    }

    [Theory]
    [InlineData(true, true, true, true, true)]
    [InlineData(false, true, true, true, false)]
    [InlineData(true, false, true, true, false)]
    [InlineData(true, true, false, true, false)]
    [InlineData(true, true, true, false, false)]
    public void NativePlaybackNeedsIsolatedPreviewFlagAndLibMpv(bool allowed, bool preview, bool native, bool mpv, bool expected)
    {
        var args = new List<string> { "QuickClip.exe" };
        if (preview) args.Add(WebPreview.Argument);
        if (native) args.Add(WebPreview.NativePlaybackArgument);
        Assert.Equal(expected, WebPreview.NativePlaybackAllowed(allowed, args, mpv));
    }

    [Fact]
    public void RootContainmentIsSegmentExact()
    {
        string root = Path.Combine(_folder, "clips");
        Assert.True(LibraryPageService.IsUnderRoot(Path.Combine(root, "a.mp4"), [root]));
        Assert.True(LibraryPageService.IsUnderRoot(Path.Combine(root, "sub", "a.mp4"), [root + Path.DirectorySeparatorChar]));
        Assert.False(LibraryPageService.IsUnderRoot(Path.Combine(_folder, "clips2", "a.mp4"), [root]));
        Assert.False(LibraryPageService.IsUnderRoot(Path.Combine(root, "..", "a.mp4"), [root]));
        Assert.False(LibraryPageService.IsUnderRoot(Path.Combine(root, "a.mp4"), []));
    }

    private ClipItem Clip(string name)
    {
        string path = Path.Combine(_folder, name + ".mp4");
        File.WriteAllBytes(path, [0, 1, 2, 3]);
        var captured = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
        return new ClipItem(new FileInfo(path), new ClipDetails(captured, "Fixture Game", name), new ClipHeader(12.5, captured));
    }

    private static LibraryPageService Library(IReadOnlyList<ClipItem> clips, SessionMediaRegistry registry,
        Func<ClipItem, object?>? stamp = null, IReadOnlyList<string>? roots = null,
        Func<IReadOnlyList<MediaSource>, CancellationToken, (string[] Paths, IDisposable Reads)>? hold = null) =>
        new(_ => Task.FromResult(new LibrarySnapshot(clips, 1)), () => 1, stamp ?? (c => MediaSource.Capture(c.Path)),
            registry, roots == null ? null : () => roots, hold);

    private static async Task<string> IdFor(LibraryPageService library) =>
        (await library.PageAsync(new(0, 10, "", true, false), 1, CancellationToken.None)).Items.Single().Id;

    [Fact]
    public async Task OpenPlaybackHoldsTheVerifiedSourceBoundAtIssue()
    {
        var registry = new SessionMediaRegistry();
        var clip = Clip("a");
        var held = new Probe();
        IReadOnlyList<MediaSource>? requested = null;
        var library = Library([clip], registry, roots: [_folder], hold: (sources, _) =>
        {
            requested = sources;
            return ([@"\\?\Volume{fixture}\a.mp4"], held);
        });
        string id = await IdFor(library);

        var source = await library.OpenPlaybackAsync(id, CancellationToken.None);
        Assert.Null(source.Error);
        Assert.Equal(@"\\?\Volume{fixture}\a.mp4", source.Input);
        Assert.Same(held, source.Reads);
        Assert.Equal(MediaSource.Capture(clip.Path), Assert.Single(requested!));
    }

    [Fact]
    public async Task OpenPlaybackRejectsUnknownOutsideRootStaleAndUnverifiedSources()
    {
        var registry = new SessionMediaRegistry();
        var clip = Clip("a");
        Assert.Equal("not_found", (await Assert.ThrowsAsync<BridgeException>(() =>
            Library([clip], registry, roots: [_folder]).OpenPlaybackAsync("m_unknown", CancellationToken.None))).Error.Code);

        // Playback is disabled when no eligible roots are supplied, or the file is outside them.
        var noRoots = Library([clip], registry);
        string id = await IdFor(noRoots);
        Assert.Equal("not_found", (await Assert.ThrowsAsync<BridgeException>(() =>
            noRoots.OpenPlaybackAsync(id, CancellationToken.None))).Error.Code);
        var elsewhere = Library([clip], registry, roots: [Path.Combine(_folder, "other")]);
        Assert.Equal("not_found", (await Assert.ThrowsAsync<BridgeException>(() =>
            elsewhere.OpenPlaybackAsync(id, CancellationToken.None))).Error.Code);

        // An id whose clip left the current index snapshot no longer resolves.
        var gone = new LibraryPageService(_ => Task.FromResult(new LibrarySnapshot([], 1)), () => 1,
            c => MediaSource.Capture(c.Path), registry, () => [_folder]);
        Assert.Equal("not_found", (await Assert.ThrowsAsync<BridgeException>(() =>
            gone.OpenPlaybackAsync(id, CancellationToken.None))).Error.Code);

        // Size/time stamps are not verified sources.
        var legacy = Library([clip], new SessionMediaRegistry(), stamp: c => c.Size, roots: [_folder]);
        var unsupported = await legacy.OpenPlaybackAsync(await IdFor(legacy), CancellationToken.None);
        Assert.Equal(PlaybackStateDto.UnsupportedSource, unsupported.Error);
        Assert.Null(unsupported.Input);
    }

    [Fact]
    public async Task ChangedFileAfterIssueIsUnavailable()
    {
        var registry = new SessionMediaRegistry();
        var clip = Clip("a");
        var library = Library([clip], registry, roots: [_folder]);
        string id = await IdFor(library);
        File.WriteAllBytes(clip.Path, [9, 9, 9, 9, 9, 9]);
        File.SetLastWriteTimeUtc(clip.Path, DateTime.UtcNow.AddMinutes(5));

        var source = await library.OpenPlaybackAsync(id, CancellationToken.None);
        Assert.Equal(PlaybackStateDto.Unavailable, source.Error);
        Assert.Null(source.Input);
        Assert.Null(source.Reads);
    }

    [Fact]
    public void PlaybackStateWireShapeIsExact()
    {
        var state = new PlaybackStateDto("m_a", "ready", true, null, 10, 50, false, null);
        var result = JsonDocument.Parse(BridgeProtocol.Success("r1", state)).RootElement.GetProperty("result");
        Assert.Equal(["id", "status", "paused", "positionSeconds", "durationSeconds", "volume", "muted", "error"],
            result.EnumerateObject().Select(p => p.Name).ToArray());
        Assert.Equal(JsonValueKind.Null, result.GetProperty("positionSeconds").ValueKind);
        Assert.Equal(JsonValueKind.Null, result.GetProperty("error").ValueKind);
    }

    private sealed class NullWindow : IWebHostWindow
    {
        public void Minimize() { }
        public void ToggleMaximize() { }
        public void CloseUi() { }
    }

    private sealed class Sink : IBridgeTransport
    {
        public List<string> Sent { get; } = [];
        public void Send(string json) { lock (Sent) Sent.Add(json); }
        public JsonElement Reply(string id)
        {
            lock (Sent)
                return Sent.Select(s => JsonDocument.Parse(s).RootElement)
                    .Single(e => e.TryGetProperty("id", out var i) && i.GetString() == id);
        }
    }

    private static WebBridgeSession Session(Sink sink, PlaybackController? playback)
    {
        var library = new LibraryPageService(_ => Task.FromResult(new LibrarySnapshot(null, 1)), () => 1, c => c.Size, new());
        var snapshot = new AppSnapshotService(
            () => new RecordingDto("off", false, "", null),
            () => new SettingsDto(false, 60, null, "Separate"),
            () => new GamesDto([], false),
            library.SummaryAsync);
        var lifecycle = new WebHostLifecycle();
        lifecycle.TryBeginCreate();
        lifecycle.BeginNavigate();
        return new WebBridgeSession(sink, lifecycle, snapshot, library, new NullWindow(), action => action(), playback);
    }

    private static string Request(string id, string method, string parameters = "{}") =>
        $"{{\"v\":1,\"id\":\"{id}\",\"method\":\"{method}\",\"params\":{parameters}}}";

    private static async Task<string[]> CapabilitiesAsync(WebBridgeSession session, Sink sink)
    {
        await session.HandleAsync(Request("c1", "app.snapshot"), Source);
        return sink.Reply("c1").GetProperty("result").GetProperty("capabilities").EnumerateArray()
            .Select(c => c.GetString()!).ToArray();
    }

    [Fact]
    public async Task PlaybackIsUnregisteredAndAbsentFromCapabilitiesWithoutController()
    {
        var sink = new Sink();
        using var session = Session(sink, null);
        Assert.DoesNotContain(await CapabilitiesAsync(session, sink), c => c.StartsWith("playback.", StringComparison.Ordinal));
        await session.HandleAsync(Request("o1", "playback.open", "{\"id\":\"m_a\"}"), Source);
        Assert.Equal("unsupported_method", sink.Reply("o1").GetProperty("error").GetProperty("code").GetString());
    }

    [Fact]
    public async Task PlaybackRoutesThroughStrictBridgeWithController()
    {
        var h = new Harness();
        var sink = new Sink();
        using var session = Session(sink, h.Controller);
        var capabilities = await CapabilitiesAsync(session, sink);
        foreach (string method in PlaybackContract.Methods) Assert.Contains(method, capabilities);

        await session.HandleAsync(Request("o1", "playback.open", "{\"id\":\"m_a\"}"), Source);
        var opened = sink.Reply("o1").GetProperty("result");
        Assert.Equal("loading", opened.GetProperty("status").GetString());
        Assert.True(opened.GetProperty("paused").GetBoolean());

        await session.HandleAsync(Request("o2", "playback.open", "{\"id\":\"m_a\",\"path\":\"x\"}"), Source);
        Assert.Equal("invalid_params", sink.Reply("o2").GetProperty("error").GetProperty("code").GetString());

        await session.HandleAsync(Request("l1", "playback.layout",
            "{\"id\":\"m_a\",\"x\":0,\"y\":0,\"width\":0,\"height\":0,\"viewportWidth\":0,\"viewportHeight\":0,\"hidden\":true}"), Source);
        Assert.True(sink.Reply("l1").GetProperty("ok").GetBoolean());

        await session.HandleAsync(Request("k1", "playback.command", "{\"id\":\"m_a\",\"action\":\"play\",\"value\":null}"), Source);
        Assert.Equal("unavailable", sink.Reply("k1").GetProperty("error").GetProperty("code").GetString());

        await session.HandleAsync(Request("x1", "playback.close", "{\"id\":\"m_other\"}"), Source);
        Assert.Equal("not_found", sink.Reply("x1").GetProperty("error").GetProperty("code").GetString());
        await session.HandleAsync(Request("x2", "playback.close", "{\"id\":\"m_a\"}"), Source);
        Assert.True(sink.Reply("x2").GetProperty("ok").GetBoolean());
        Assert.Null(h.Controller.ActiveId);
    }
}
