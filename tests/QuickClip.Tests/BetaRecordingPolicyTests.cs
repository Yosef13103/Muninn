using System.Runtime.InteropServices;
using QuickClip.Recording;
using QuickClip.Recording.Obs;
using QuickClip.Shell;
using Backend = QuickClip.Recording.CaptureEngine.MonitorBackend;

namespace QuickClip.Tests;

public sealed class BetaRecordingPolicyTests
{
    [DllImport("QuickClipCapture.dll")]
    private static extern int qc_test_monitor_wgc_invalidation(int stall);

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public void Authorized_monitor_wgc_revokes_synthetic_replay_on_loss_or_stall(int stall)
    {
        Assert.True(CaptureEngine.IsAvailable);
        CaptureEngine.Initialize();
        Assert.Equal(1, qc_test_monitor_wgc_invalidation(stall));
    }

    [Theory]
    [InlineData(18361, false, false)]
    [InlineData(18362, true, false)]
    [InlineData(19045, true, false)]
    [InlineData(20348, true, true)]
    [InlineData(22631, true, true)]
    public void Monitor_and_border_capability_have_independent_minimums(int build, bool monitor, bool border)
    {
        Assert.Equal(monitor, CaptureSourcePolicy.SupportsMonitorWgc(build));
        Assert.Equal(border, CaptureSourcePolicy.SupportsWgcBorderConsent(build));
    }

    [Theory]
    [InlineData(0, true, true, 2)]
    [InlineData(0, true, false, 1)]
    [InlineData(0, false, false, 1)]
    [InlineData(1, true, true, 1)]
    [InlineData(2, true, true, 1)]
    [InlineData(2, false, false, 0)]
    public void Manual_routes_are_bounded_to_exact_requested_method(int method, bool available, bool refusal, int count)
    {
        var calls = new List<Backend>();
        var result = CaptureSourcePolicy.StartManualDesktop((Backend)method, () => null, backend =>
        {
            calls.Add(backend);
            return backend == Backend.MonitorOnlyGraphics ? new("refused", MonitorUnavailable: refusal) : default;
        }, monitorWgcAvailable: available);
        Assert.Equal(count, calls.Count);
        if (count == 2) Assert.Equal(new[] { Backend.MonitorOnlyGraphics, Backend.MonitorOnlyDuplication }, calls);
        if (count == 0) Assert.NotNull(result.Error);
        if (method == 2 && available) Assert.Equal(Backend.MonitorOnlyGraphics, Assert.Single(calls));
        if (method == 1) Assert.Equal(Backend.MonitorOnlyDuplication, Assert.Single(calls));
    }

    [Fact]
    public void Manual_fallback_revalidates_before_second_attempt()
    {
        int checks = 0, starts = 0;
        var result = CaptureSourcePolicy.StartManualDesktop(Backend.Automatic,
            () => ++checks == 1 ? null : "permission revoked",
            _ => { starts++; return new("monitor item refused", MonitorUnavailable: true); }, true);
        Assert.Equal(1, starts);
        Assert.Equal("permission revoked", result.Error);
    }

    [Theory]
    [InlineData(true, true, 2)]
    [InlineData(true, false, 1)]
    [InlineData(false, true, 1)]
    public void Ordinary_auto_skips_blocked_obs_and_only_uses_dxgi_after_definite_window_refusal(bool refused, bool grant, int count)
    {
        var calls = new List<Backend>();
        var result = ObsAutomaticAdmission.Start(true, () => null,
            () => new(ObsAutomaticDecisionKind.Unavailable, ObsAutomaticAdmission.TransportRefusal),
            _ => throw new InvalidOperationException("OBS must stay blocked"),
            () => grant ? null : "display not allowed",
            method =>
            {
                calls.Add(method);
                return method == Backend.GameWindowGraphics ? new("window failed", WindowUnavailable: refused) : default;
            });
        Assert.Equal(count, calls.Count);
        Assert.Equal(Backend.GameWindowGraphics, calls[0]);
        if (count == 2)
        {
            Assert.Equal(Backend.GameDisplayFallback, calls[1]);
            Assert.Null(result.Error);
        }
        else Assert.NotNull(result.Error);
        Assert.False(ObsAutomaticAdmission.OrdinaryTransportAvailable);
    }

    [Fact]
    public void Explicit_dxgi_requires_individual_permission_and_never_falls_back()
    {
        var settings = new AppSettings { AutomaticGameCaptureSource = AutomaticGameCaptureSource.DisplayDuplication,
            AllowRecordingDisplaysByDefault = true };
        Assert.False(CaptureSourcePolicy.AllowsGameDisplay(settings, "fixture", true));
        CaptureSourcePolicy.SetDisplayPermission(settings, "fixture", true);
        Assert.True(CaptureSourcePolicy.AllowsGameDisplay(settings, "fixture", true));
        var calls = new List<Backend>();
        var result = CaptureSourcePolicy.StartGame(settings.AutomaticGameCaptureSource, () => null,
            method => { calls.Add(method); return new("failed"); });
        Assert.Equal(Backend.MonitorOnlyDuplication, Assert.Single(calls));
        Assert.Equal("failed", result.Error);
        Assert.Equal(settings.AutomaticGameCaptureSource, AppSettings.Parse(settings.ToJson()).AutomaticGameCaptureSource);
    }

    [Fact]
    public void Quality_recommendation_is_capability_based_atomic_and_off_only()
    {
        var settings = new AppSettings { RecordingEnabled = false, RecordResolution = 2160, RecordFps = 60,
            RecordQuality = RecordingQuality.Ultra, RecordEncoder = "", CaptureCursor = false };
        var before = RecordingQualityPreferences.Read(settings);
        var encoder = RecordingEncoderPreferences.Read(settings);
        Assert.Null(RecordingQualityPreferences.Recommend(RecordingEncoderCapabilities.Create(encoder, null, null)));
        Assert.Null(RecordingQualityPreferences.Recommend(RecordingEncoderCapabilities.Create(encoder, new HashSet<string>(), null)));
        var caps = RecordingEncoderCapabilities.Create(encoder, new HashSet<string> { "h264_nvenc" }, null);
        var recommended = Assert.IsType<RecordingQualityPreferences>(RecordingQualityPreferences.Recommend(caps));
        Assert.Equal(new RecordingQualityPreferences(1080, 30, RecordingQuality.Medium, "h264_nvenc"), recommended);
        Assert.Equal(720, RecordingQualityPreferences.Recommend(RecordingEncoderCapabilities.Create(encoder, new HashSet<string> { "h264_mf" }, null))!.Resolution);
        bool Persist(RecordingQualityPreferences value) { value.Write(settings); return true; }
        Assert.False(Recorder.ChangeRecommendedQuality(settings, before, recommended, caps, true, Persist).Accepted);
        Assert.False(Recorder.ChangeRecommendedQuality(settings, before, recommended with { Fps = 60 }, caps, false, Persist).Accepted);
        Assert.False(Recorder.ChangeRecommendedQuality(settings, before, recommended, caps, false, _ => false).Accepted);
        Assert.Equal(before, RecordingQualityPreferences.Read(settings));
        Assert.True(Recorder.ChangeRecommendedQuality(settings, before, recommended, caps, false, Persist).Accepted);
        Assert.Equal(recommended, RecordingQualityPreferences.Read(AppSettings.Parse(settings.ToJson())));
        Assert.False(settings.CaptureCursor);
    }
}
