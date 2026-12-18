using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;
using Muninn.Recording;
using Muninn.Shell;
using Muninn.Updates;

namespace Muninn.Tests;

public sealed class OptionalSetupAndPublicOtaTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Explicit_master_arms_without_guide_and_does_not_change_capture_permissions(bool migrated)
    {
        var s = AppSettings.Parse(new AppSettings
        {
            LegacyMigrationReview = migrated, ReplayOnboardingCompleted = false,
            GuidedSetupStep = 4, RecordingEnabled = false, EnableReplayOnStartup = migrated,
            AllowedRecordingDisplays = ["allowed-display"], ExcludedGameDisplays = ["excluded-display"]
        }.ToJson());
        if (migrated)
        {
            s.ApplyReplayStartupPreference(true);
            Assert.False(s.RecordingEnabled);
        }
        string? saved = null;
        int applies = 0;
        Assert.True(RecordingHotkeys.CanDispatch(RecordingCommand.ToggleMaster, s, true, false));
        Assert.True(Recorder.TryChangeMaster(s, true, value =>
        {
            s.RecordingEnabled = value; saved = s.ToJson(); return true;
        }, () => applies++));
        var restored = AppSettings.Parse(saved!);
        Assert.True(restored.RecordingEnabled);
        Assert.False(restored.LegacyMigrationReview);
        Assert.False(restored.ReplayOnboardingCompleted);
        Assert.Equal(4, restored.GuidedSetupStep);
        Assert.Equal(new[] { "allowed-display" }, restored.AllowedRecordingDisplays);
        Assert.Equal(new[] { "excluded-display" }, restored.ExcludedGameDisplays);
        Assert.Equal(1, applies);
    }

    [Fact]
    public void Failed_migration_acknowledgement_save_does_not_arm_or_remove_guard()
    {
        var s = new AppSettings { LegacyMigrationReview = true, RecordingEnabled = false };
        Assert.False(Recorder.TryChangeMaster(s, true, _ => false, () => throw new Exception("must not apply")));
        Assert.True(s.LegacyMigrationReview);
        Assert.False(s.RecordingEnabled);
        Assert.False(AppSettings.Parse(s.ToJson()).RecordingEnabled);
    }

    private sealed class Handler(Func<HttpRequestMessage, HttpResponseMessage> send) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
            => Task.FromResult(send(request));
    }

    [Fact]
    public async Task Public_metadata_and_pinned_download_require_no_credentials()
    {
        byte[] bytes = [1, 2, 3];
        const string url = "https://github.com/Yosef13103/Muninn/releases/download/v0.0.2/Muninn-0.0.2-setup.exe";
        string json = JsonSerializer.Serialize(new[] { new { tag_name = "v0.0.2", draft = false, prerelease = false,
            html_url = MuninnReleaseFeed.Page("v0.0.2"), assets = new[] { new { id = 123L, name = "Muninn-0.0.2-setup.exe", state = "uploaded",
                size = bytes.LongLength, digest = "sha256:" + Convert.ToHexString(SHA256.HashData(bytes)),
                url = MuninnReleaseFeed.Api + "/releases/assets/123", browser_download_url = url } } } });
        int requests = 0;
        using var feed = new MuninnReleaseFeed(new Handler(request =>
        {
            Assert.Null(request.Headers.Authorization);
            requests++;
            switch (requests)
            {
                case 1:
                    Assert.Equal(MuninnReleaseFeed.Api + "/releases?per_page=30", request.RequestUri!.AbsoluteUri);
                    return new(HttpStatusCode.OK) { Content = new StringContent(json) };
                case 2:
                    Assert.Equal(url, request.RequestUri!.AbsoluteUri);
                    var response = new HttpResponseMessage(HttpStatusCode.Found);
                    response.Headers.Location = new Uri("https://release-assets.githubusercontent.com/fixture");
                    return response;
                default:
                    Assert.Equal("release-assets.githubusercontent.com", request.RequestUri!.Host);
                    return new(HttpStatusCode.OK) { Content = new ByteArrayContent(bytes) };
            }
        }));
        var current = new AppVersion(0, 0, 1, null);
        var release = Assert.IsType<ReleaseInfo>(await feed.CheckAsync(current, null, default));
        var dir = Directory.CreateTempSubdirectory("muninn-public-ota-").FullName;
        try
        {
            var file = Path.Combine(dir, "Muninn-0.0.2-setup.exe");
            Assert.Equal(file, await feed.StageAsync(release, current, true, null, file, new Progress<double>(), default));
            Assert.Equal(bytes, File.ReadAllBytes(file));
            Assert.Equal(3, requests);
        }
        finally { Directory.Delete(dir, true); }
    }
}
