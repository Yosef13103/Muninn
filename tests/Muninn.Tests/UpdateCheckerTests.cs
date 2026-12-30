using System.Net;
using System.Net.Http;
using System.Text.Json;
using Muninn.Updates;

namespace Muninn.Tests;

/// <summary>Detection, retry, caching and notification behavior of the update engine, with a fake feed and clock.</summary>
public sealed class UpdateCheckerTests : IDisposable
{
    private readonly string dir = Directory.CreateTempSubdirectory("muninn-checker-").FullName;
    private DateTime now = new(2026, 12, 18, 21, 0, 0, DateTimeKind.Utc);
    private AppVersion installed = new(0, 1, 1, null);

    public void Dispose()
    {
        try { Directory.Delete(dir, true); } catch (IOException) { }
    }

    // The public Yosef13103/Muninn releases as observed on 2026-12-18 (sizes and SHA-256 digests are the real ones).
    private sealed record Pin(string Tag, long SizeSetup, string Setup, long AssetSetup, long SizeZip, string Zip, long AssetZip);
    private static readonly Pin[] Public =
    [
        new("v0.1.2", 179369208, "81c16bbc708391792991a07751c2fb5bf6f111e08d39a5d8df9c93c760c58120", 902897813,
            248923186, "3c87037197fba252fff65c9afa4de9edede8825a12d263542facd17b41583f72", 902897809),
        new("v0.1.1", 179345168, "84ddd39c0f185ef8f6dc0319becf1d936a55f3c6722399ac3a7f7ed4e757abf2", 902417064,
            248916711, "dd7a66fbaef3ff089ec511902eb85e66de593e78f3e4497af3745000b025efac", 902417057),
        new("v0.1.0", 179337698, "194e123d4b99d62d846086e8eb28136c8c77c0e62e7753d889ab0e236ae74724", 901488804,
            248893668, "c3f0ed415504581da700b2210c90a0d90e64fb4c679691b072f1376833a025e3", 901478143),
        new("v0.0.1", 179335178, "70647e1712c29c9addf21beb6a6760aa43b9369369a8ad2f6ad331696908ebd4", 901164283,
            248872548, "8f472c1ab54392839f2df37703958c8747dbd89140ddc7f61117dc8695e22a43", 901158559)
    ];

    private static object Asset(string tag, bool setup, long size, string digest, long id, bool withDigest = true)
    {
        string name = $"Muninn-{tag[1..]}" + (setup ? "-setup.exe" : "-win-x64.zip");
        return new Dictionary<string, object?>
        {
            ["id"] = id, ["name"] = name, ["state"] = "uploaded", ["size"] = size,
            ["digest"] = withDigest ? "sha256:" + digest : null,
            ["url"] = $"https://api.github.com/repos/Yosef13103/Muninn/releases/assets/{id}",
            ["browser_download_url"] = $"https://github.com/Yosef13103/Muninn/releases/download/{tag}/{name}"
        };
    }

    private static string Feed(bool newestWithDigest = true, params Pin[] only) => JsonSerializer.Serialize(
        (only.Length == 0 ? Public : only).Select((pin, index) => new
        {
            tag_name = pin.Tag, html_url = $"https://github.com/Yosef13103/Muninn/releases/tag/{pin.Tag}", draft = false, prerelease = false,
            assets = new[]
            {
                Asset(pin.Tag, true, pin.SizeSetup, pin.Setup, pin.AssetSetup, newestWithDigest || index > 0),
                Asset(pin.Tag, false, pin.SizeZip, pin.Zip, pin.AssetZip, newestWithDigest || index > 0)
            }
        }));

    [Theory]
    [InlineData("0.0.1", "0.1.2")]
    [InlineData("0.1.0", "0.1.2")]
    [InlineData("0.1.1", "0.1.2")]
    [InlineData("0.1.1+2227d0344aad5d85ea1c9c66a88b3424c6663ad9", "0.1.2")]
    public void Every_older_release_updates_directly_to_the_latest_stable_with_no_intermediate(string from, string to)
    {
        Assert.True(AppVersion.TryParse(from, out var version));
        var release = Assert.IsType<ReleaseInfo>(MuninnReleaseFeed.Pick(Feed(), version));
        Assert.Equal(to, release.Version.ToString());
        Assert.Equal("v" + to, release.Tag);
        Assert.True(MuninnReleaseFeed.Pinned(release, true));
        Assert.True(MuninnReleaseFeed.Pinned(release, false));
        Assert.Equal(179369208, release.Setup!.Size);
    }

    [Theory]
    [InlineData("0.1.2")]
    [InlineData("0.1.2+e2c849d8d6fe4eba62bf063ca76de3ebfcd6591c")]
    [InlineData("0.1.3")]
    public void The_latest_or_a_newer_build_is_not_offered_an_update(string from)
    {
        Assert.True(AppVersion.TryParse(from, out var version));
        Assert.Null(MuninnReleaseFeed.Pick(Feed(), version));
    }

    [Fact]
    public void A_newer_release_without_verifiable_packages_is_reported_not_silently_ignored()
    {
        var rejected = new List<string>();
        Assert.Null(MuninnReleaseFeed.Pick(Feed(newestWithDigest: false), installed, rejected.Add));
        Assert.Equal(["v0.1.2"], rejected);
    }

    private UpdateChecker Checker(Func<string?, CancellationToken, Task<FeedResponse>> fetch, bool persist = true) =>
        new(fetch, () => now, () => installed, persist ? Path.Combine(dir, "updates", "feed-cache.json") : null);

    private static Task<FeedResponse> Ok(string json, string etag = "W/\"a\"") =>
        Task.FromResult(new FeedResponse(HttpStatusCode.OK, json, etag));

    [Fact]
    public async Task A_transient_failure_never_discards_a_known_update_and_retries_with_backoff()
    {
        bool offline = false;
        var checker = Checker((_, _) => offline ? throw new HttpRequestException("no network") : Ok(Feed()));
        Assert.Equal("0.1.2", (await checker.CheckAsync(UpdateTrigger.Manual))!.Version.ToString());

        offline = true;
        now += TimeSpan.FromHours(7);
        Assert.Equal(UpdateTrigger.Scheduled, checker.DueTrigger(now));
        var kept = await checker.CheckAsync(UpdateTrigger.Scheduled);
        Assert.Equal("0.1.2", kept!.Version.ToString());
        Assert.Equal("0.1.2", checker.Available!.Version.ToString());
        Assert.Equal(UpdateFailure.Offline, checker.LastFailure);
        Assert.Equal("couldn't reach GitHub", checker.LastError);

        Assert.Null(checker.DueTrigger(now + TimeSpan.FromSeconds(119)));
        Assert.Equal(UpdateTrigger.Retry, checker.DueTrigger(now + TimeSpan.FromMinutes(2)));
        TimeSpan[] waits = [TimeSpan.FromMinutes(10), TimeSpan.FromMinutes(30), TimeSpan.FromHours(2), TimeSpan.FromHours(6), TimeSpan.FromHours(6)];
        foreach (var wait in waits)
        {
            now = checker.NextAutomaticUtc;
            await checker.CheckAsync(UpdateTrigger.Retry);
            Assert.Equal(now + wait, checker.NextAutomaticUtc);
        }

        offline = false;
        now = checker.NextAutomaticUtc;
        Assert.Equal("0.1.2", (await checker.CheckAsync(UpdateTrigger.Retry))!.Version.ToString());
        Assert.Equal(0, checker.ConsecutiveFailures);
        Assert.Null(checker.LastError);
        Assert.Equal(now + UpdateSchedule.SuccessInterval, checker.NextAutomaticUtc);
    }

    [Fact]
    public async Task A_startup_check_with_no_network_is_retried_in_minutes_not_a_day()
    {
        var checker = Checker((_, _) => throw new TaskCanceledException("timeout"));
        checker.RestoreCached();
        Assert.Null(checker.DueTrigger(now + TimeSpan.FromSeconds(19)));
        now += UpdateSchedule.StartupDelay;
        Assert.Equal(UpdateTrigger.Startup, checker.DueTrigger(now));
        await checker.CheckAsync(UpdateTrigger.Startup);
        Assert.Null(checker.Available);
        Assert.Equal(UpdateFailure.Offline, checker.LastFailure);
        Assert.Equal(now + TimeSpan.FromMinutes(2), checker.NextAutomaticUtc);
    }

    [Theory]
    [InlineData(HttpStatusCode.Forbidden, "RateLimited")]
    [InlineData(HttpStatusCode.TooManyRequests, "RateLimited")]
    [InlineData(HttpStatusCode.BadGateway, "Server")]
    [InlineData(HttpStatusCode.NotFound, "Refused")]
    public async Task Failures_are_classified_and_a_rate_limit_hint_is_honored_up_to_a_cap(HttpStatusCode status, string expected)
    {
        var kind = Enum.Parse<UpdateFailure>(expected);
        bool limited = kind == UpdateFailure.RateLimited;
        var checker = Checker((_, _) => Task.FromResult(new FeedResponse(status, RetryAtUtc: limited ? now + TimeSpan.FromMinutes(40) : null)));
        await checker.CheckAsync(UpdateTrigger.Manual);
        Assert.Equal(kind, checker.LastFailure);
        Assert.Equal(now + (limited ? TimeSpan.FromMinutes(40) : TimeSpan.FromMinutes(2)), checker.NextAutomaticUtc);
    }

    [Fact]
    public void A_distant_rate_limit_reset_is_capped()
    {
        Assert.Equal(UpdateSchedule.MaxRateLimitWait, UpdateSchedule.AfterFailure(1, now, now + TimeSpan.FromHours(5)));
        Assert.Equal(TimeSpan.FromMinutes(2), UpdateSchedule.AfterFailure(1, now, now - TimeSpan.FromMinutes(5)));
        Assert.Equal(TimeSpan.FromHours(6), UpdateSchedule.AfterFailure(99, now, null));
        Assert.Equal(TimeSpan.FromHours(6), UpdateSchedule.AfterFailure(5, now, now.AddHours(7)));
    }

    [Fact]
    public async Task Unchanged_answers_use_the_cached_copy_and_a_restart_restores_it_without_the_network()
    {
        var etags = new List<string?>();
        var checker = Checker((etag, _) =>
        {
            etags.Add(etag);
            return etag == null ? Ok(Feed(), "W/\"v1\"") : Task.FromResult(new FeedResponse(HttpStatusCode.NotModified, ETag: etag));
        });
        Assert.NotNull(await checker.CheckAsync(UpdateTrigger.Startup));
        now += TimeSpan.FromHours(6);
        Assert.Equal("0.1.2", (await checker.CheckAsync(UpdateTrigger.Scheduled))!.Version.ToString());
        Assert.Equal([null, "W/\"v1\""], etags);
        var firstSeen = checker.FirstSeenUtc;

        // A restart soon after reuses the last good answer immediately and waits before calling GitHub again.
        now += TimeSpan.FromMinutes(5);
        var restarted = Checker((_, _) => throw new InvalidOperationException("must not call the network yet"));
        restarted.RestoreCached();
        Assert.Equal("0.1.2", restarted.Available!.Version.ToString());
        Assert.True(restarted.AvailableIsCached);
        Assert.Equal(firstSeen, restarted.FirstSeenUtc);
        Assert.Null(restarted.DueTrigger(now + TimeSpan.FromMinutes(30)));
        Assert.Equal(UpdateTrigger.Startup, restarted.DueTrigger(now + TimeSpan.FromMinutes(56)));
    }

    [Fact]
    public async Task A_response_without_a_body_cannot_authorize_a_persisted_offer_on_restart()
    {
        await Checker((_, _) => Ok(Feed())).CheckAsync(UpdateTrigger.Manual);
        var restarted = Checker((etag, _) =>
        {
            Assert.Null(etag);
            return Task.FromResult(new FeedResponse(HttpStatusCode.NotModified));
        });
        restarted.RestoreCached();
        await restarted.CheckAsync(UpdateTrigger.Manual);
        Assert.True(restarted.AvailableIsCached);
        Assert.NotNull(restarted.LastError);
    }

    [Fact]
    public async Task A_cached_update_disappears_once_it_is_installed_and_its_first_seen_time_is_pruned()
    {
        var checker = Checker((_, _) => Ok(Feed()));
        await checker.CheckAsync(UpdateTrigger.Manual);
        installed = new AppVersion(0, 1, 2, null);
        var after = Checker((_, _) => throw new HttpRequestException());
        after.RestoreCached();
        Assert.Null(after.Available);
        Assert.False(after.AvailableIsCached);
    }

    [Fact]
    public async Task A_release_whose_packages_are_not_verifiable_yet_is_rechecked_soon_without_an_error()
    {
        var checker = Checker((_, _) => Ok(Feed(newestWithDigest: false)));
        Assert.Null(await checker.CheckAsync(UpdateTrigger.Scheduled));
        Assert.Null(checker.LastError);
        Assert.Equal(now + UpdateSchedule.PendingPackagesInterval, checker.NextAutomaticUtc);
    }

    [Fact]
    public async Task A_long_lived_app_sees_a_release_published_after_it_started_within_hours_not_a_day()
    {
        // Observed on Jambo: 0.1.1 started 20:08:56Z; 0.1.2 was published 20:39:12Z. The previous schedule checked at
        // +20 s and then only after 24 h, so an open app could not see it before the next evening without a manual check.
        now = new DateTime(2026, 12, 18, 20, 8, 56, DateTimeKind.Utc);
        bool published = false;
        var checker = Checker((_, _) => Ok(published ? Feed() : Feed(true, Public.Skip(1).ToArray())));
        checker.RestoreCached();
        now += UpdateSchedule.StartupDelay;
        Assert.Equal(UpdateTrigger.Startup, checker.DueTrigger(now));
        Assert.Null(await checker.CheckAsync(UpdateTrigger.Startup));

        published = true;
        now = new DateTime(2026, 12, 18, 20, 54, 0, DateTimeKind.Utc);          // the 23:54 Riyadh notice time
        Assert.Null(checker.DueTrigger(now));                                   // not due yet: no spam
        now = new DateTime(2026, 12, 18, 20, 9, 16, DateTimeKind.Utc) + UpdateSchedule.SuccessInterval;
        Assert.Equal(UpdateTrigger.Scheduled, checker.DueTrigger(now));
        Assert.Equal("0.1.2", (await checker.CheckAsync(UpdateTrigger.Scheduled))!.Version.ToString());
        Assert.True(now - new DateTime(2026, 12, 18, 20, 39, 12, DateTimeKind.Utc) < UpdateSchedule.SuccessInterval);
    }

    [Fact]
    public async Task A_clock_moved_backwards_does_not_postpone_checks_indefinitely()
    {
        var checker = Checker((_, _) => Ok(Feed()));
        await checker.CheckAsync(UpdateTrigger.Manual);
        Assert.Null(checker.DueTrigger(now + TimeSpan.FromHours(2)));
        Assert.Equal(UpdateTrigger.Scheduled, checker.DueTrigger(now + TimeSpan.FromHours(3)));
        Assert.Equal(UpdateTrigger.Scheduled, checker.DueTrigger(now - TimeSpan.FromDays(3)));
    }

    [Fact]
    public async Task Concurrent_checks_share_one_request()
    {
        int calls = 0;
        var gate = new TaskCompletionSource<FeedResponse>();
        var checker = Checker((_, _) => { calls++; return gate.Task; });
        var first = checker.CheckAsync(UpdateTrigger.Manual);
        var second = checker.CheckAsync(UpdateTrigger.Startup);
        Assert.True(checker.IsChecking);
        Assert.Null(checker.DueTrigger(now + TimeSpan.FromDays(1)));
        gate.SetResult(new FeedResponse(HttpStatusCode.OK, Feed(), "W/\"x\""));
        Assert.Same(await first, await second);
        Assert.Equal(1, calls);
        Assert.False(checker.IsChecking);
    }

    [Fact]
    public async Task Each_version_notifies_once_across_restarts()
    {
        var checker = Checker((_, _) => Ok(Feed()));
        var release = (await checker.CheckAsync(UpdateTrigger.Startup))!;
        Assert.True(checker.TryClaimNotification(release));
        Assert.False(checker.TryClaimNotification(release));
        var restarted = Checker((_, _) => Ok(Feed()));
        restarted.RestoreCached();
        Assert.False(restarted.TryClaimNotification(restarted.Available!));
        Assert.True(restarted.TryClaimNotification(release with { Version = new AppVersion(0, 1, 3, null) }));
    }

    [Theory]
    [InlineData("{\"FirstSeen\":null}")]
    [InlineData("{\"Feed\":\"[]\",\"LastSuccessUtc\":\"9999-12-31T23:59:59Z\"}")]
    public async Task Invalid_cached_fields_do_not_prevent_startup_or_a_successful_refresh(string json)
    {
        Directory.CreateDirectory(Path.Combine(dir, "updates"));
        File.WriteAllText(Path.Combine(dir, "updates", "feed-cache.json"), json);
        var checker = Checker((_, _) => Ok(Feed()));
        checker.RestoreCached();
        Assert.Equal(now + UpdateSchedule.StartupDelay, checker.NextAutomaticUtc);
        Assert.NotNull(await checker.CheckAsync(UpdateTrigger.Manual));
        Assert.Equal(now, checker.FirstSeenUtc);
    }

    [Fact]
    public async Task A_large_successful_feed_cannot_resurrect_an_obsolete_offer_on_restart()
    {
        var checker = Checker((etag, _) => etag == null ? Ok(Feed()) : Ok("[]" + new string(' ', 1024 * 1024)));
        Assert.NotNull(await checker.CheckAsync(UpdateTrigger.Manual));
        Assert.Null(await checker.CheckAsync(UpdateTrigger.Manual));
        var restarted = Checker((etag, _) => { Assert.Null(etag); return Ok("[]"); });
        restarted.RestoreCached();
        Assert.Null(restarted.Available);
        Assert.Equal(now + UpdateSchedule.StartupDelay, restarted.NextAutomaticUtc);
        Assert.Null(await restarted.CheckAsync(UpdateTrigger.Manual));
    }

    [Fact]
    public async Task A_damaged_or_unwritable_state_file_is_ignored()
    {
        Directory.CreateDirectory(Path.Combine(dir, "updates"));
        File.WriteAllText(Path.Combine(dir, "updates", "feed-cache.json"), "{ not json");
        var checker = Checker((_, _) => Ok(Feed()));
        checker.RestoreCached();
        Assert.Null(checker.Available);
        Assert.NotNull(await checker.CheckAsync(UpdateTrigger.Manual));
        Assert.True(JsonDocument.Parse(File.ReadAllText(Path.Combine(dir, "updates", "feed-cache.json"))).RootElement.TryGetProperty("ETag", out _));
        Assert.NotNull(await Checker((_, _) => Ok(Feed()), persist: false).CheckAsync(UpdateTrigger.Manual));
    }

    [Fact]
    public async Task An_invalid_answer_keeps_the_previous_offer_and_is_not_cached()
    {
        bool bad = false;
        var checker = Checker((_, _) => Ok(bad ? "{\"not\":\"an array\"}" : Feed(), bad ? "W/\"bad\"" : "W/\"good\""));
        Assert.NotNull(await checker.CheckAsync(UpdateTrigger.Manual));
        bad = true;
        Assert.NotNull(await checker.CheckAsync(UpdateTrigger.Retry));
        Assert.Equal(UpdateFailure.Invalid, checker.LastFailure);
        var restarted = Checker((_, _) => throw new HttpRequestException());
        restarted.RestoreCached();
        Assert.Equal("0.1.2", restarted.Available!.Version.ToString());
    }

    private sealed class Handler(Func<HttpRequestMessage, HttpResponseMessage> send) : HttpMessageHandler
    {
        public List<string?> IfNoneMatch { get; } = [];
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            IfNoneMatch.Add(request.Headers.TryGetValues("If-None-Match", out var values) ? values.Single() : null);
            return Task.FromResult(send(request));
        }
    }

    [Fact]
    public async Task The_release_feed_is_conditional_and_reports_rate_limit_hints_without_throwing()
    {
        long reset = new DateTimeOffset(2026, 12, 18, 22, 0, 0, TimeSpan.Zero).ToUnixTimeSeconds();
        int call = 0;
        var handler = new Handler(request =>
        {
            Assert.Equal("https://api.github.com/repos/Yosef13103/Muninn/releases?per_page=30", request.RequestUri!.ToString());
            Assert.Null(request.Headers.Authorization);
            switch (call++)
            {
                case 0:
                    var ok = new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("[]") };
                    ok.Headers.ETag = new System.Net.Http.Headers.EntityTagHeaderValue("\"abc\"", true);
                    return ok;
                case 1: return new HttpResponseMessage(HttpStatusCode.NotModified);
                case 2:
                    var limited = new HttpResponseMessage(HttpStatusCode.Forbidden);
                    limited.Headers.Add("X-RateLimit-Remaining", "0");
                    limited.Headers.Add("X-RateLimit-Reset", reset.ToString());
                    return limited;
                default:
                    var retry = new HttpResponseMessage(HttpStatusCode.TooManyRequests);
                    retry.Headers.RetryAfter = new System.Net.Http.Headers.RetryConditionHeaderValue(TimeSpan.FromSeconds(90));
                    return retry;
            }
        });
        using var feed = new MuninnReleaseFeed(handler);
        var first = await feed.FetchConditionalAsync(null, null, default);
        Assert.Equal(("[]", "W/\"abc\""), (first.Json, first.ETag));
        var cached = await feed.FetchConditionalAsync(first.ETag, null, default);
        Assert.Equal(HttpStatusCode.NotModified, cached.Status);
        Assert.Equal(first.ETag, cached.ETag);
        var limited = await feed.FetchConditionalAsync(null, null, default);
        Assert.Equal(DateTimeOffset.FromUnixTimeSeconds(reset).UtcDateTime, limited.RetryAtUtc);
        var delayed = await feed.FetchConditionalAsync(null, null, default);
        Assert.InRange(delayed.RetryAtUtc!.Value - DateTime.UtcNow, TimeSpan.FromSeconds(60), TimeSpan.FromSeconds(91));
        Assert.Equal([null, "W/\"abc\"", null, null], handler.IfNoneMatch);
        await Assert.ThrowsAsync<InvalidOperationException>(() => feed.FetchAsync(null, default));
    }
}
