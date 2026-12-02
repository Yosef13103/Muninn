using QuickClip.Discovery;
using QuickClip.Recording;

namespace QuickClip.Tests;

[Collection("Exclusive routing settings file")]
public sealed class RecordingSettingsServiceTests
{
    private static readonly HashSet<string> Hardware = ["av1_nvenc", "h264_nvenc", "h264_amf", "libx264"];
    private static readonly CaptureEngine.CameraDevice[] Devices =
        [new("exact-a", "Fixture camera"), new("exact-b", "Fixture camera")];

    [Fact]
    public void Encoder_capabilities_keep_saved_unavailable_selection_and_distinguish_actual_encoder()
    {
        var saved = new RecordingEncoderPreferences("hevc_qsv", CaptureEngine.NvencSpeed.BalancedP4);
        var unknown = RecordingEncoderCapabilities.Create(saved, null, null);
        Assert.False(unknown.Probed);
        Assert.Null(unknown.ResolvedGlobalEncoder);
        Assert.False(unknown.Choices.Single(x => x.Id == saved.EncoderId).Available);
        var known = RecordingEncoderCapabilities.Create(saved, Hardware, "h264_amf");
        Assert.True(known.Probed);
        Assert.Equal("av1_nvenc", known.ResolvedGlobalEncoder);
        Assert.Equal("h264_amf", known.ActiveEncoder);
        Assert.False(known.NvencPresetAvailable);
        Assert.True(RecordingEncoderCapabilities.Create(saved with { EncoderId = "" }, Hardware, null).NvencPresetAvailable);
        Assert.DoesNotContain(known.Choices, x => x.Id == "libx264");
        Assert.Contains("fallback", known.Message);
        var unavailable = RecordingEncoderCapabilities.Create(saved, new HashSet<string> { "libx264" }, null);
        Assert.Null(unavailable.ResolvedGlobalEncoder);
        Assert.False(unavailable.Choices[0].Available);
    }

    [Fact]
    public void Encoder_transaction_rejects_stale_invalid_and_failed_persistence_without_graph_effect()
    {
        var s = new AppSettings { RecordingEnabled = true, RecordEncoder = "h264_nvenc",
            NvencPreset = CaptureEngine.NvencSpeed.BalancedP4 };
        var before = RecordingEncoderPreferences.Read(s);
        int saves = 0, applies = 0, stops = 0;
        bool Save(RecordingEncoderPreferences _) { saves++; return false; }
        RecordingPreferenceResult Change(RecordingEncoderPreferences expected, RecordingEncoderPreferences next, IReadOnlySet<string>? available = null) =>
            Recorder.ChangeEncoderPreferences(s, expected, next, available ?? Hardware, Save,
                () => { applies++; return null; }, () => stops++, true);
        Assert.False(Change(before with { EncoderId = "" }, before).Accepted);
        Assert.False(Change(before, before with { EncoderId = "libx264" }).Accepted);
        Assert.False(Change(before, before with { EncoderId = "hevc_qsv" }).Accepted);
        Assert.False(Change(before, before with { EncoderId = "" }, new HashSet<string>()).Accepted);
        Assert.False(Change(before, before with { Preset = (CaptureEngine.NvencSpeed)99 }).Accepted);
        Assert.False(Change(before, before with { EncoderId = "h264_amf", Preset = CaptureEngine.NvencSpeed.FastestP2 }).Accepted);
        Assert.True(Change(before, before).Accepted);
        Assert.Equal(0, saves);
        Assert.False(Change(before, before with { EncoderId = "av1_nvenc" }).Accepted);
        Assert.Equal(1, saves);
        Assert.Equal(0, applies);
        Assert.Equal(0, stops);
        Assert.Equal(before, RecordingEncoderPreferences.Read(s));
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void Encoder_transaction_persists_off_armed_or_active_and_rolls_back_failed_apply(bool enabled, bool active)
    {
        var s = new AppSettings { RecordingEnabled = enabled, RecordEncoder = "h264_nvenc" };
        var before = RecordingEncoderPreferences.Read(s);
        var next = before with { EncoderId = "av1_nvenc" };
        var persisted = new List<RecordingEncoderPreferences>();
        int applies = 0;
        bool Save(RecordingEncoderPreferences value) { persisted.Add(value); value.Write(s); return true; }
        var result = Recorder.ChangeEncoderPreferences(s, before, next, Hardware, Save,
            () => ++applies == 1 ? "Synthetic startup failure" : null,
            () => throw new InvalidOperationException("Successful rollback must not stop polling"), active);
        Assert.Equal(!active, result.Accepted);
        Assert.Equal(active ? 2 : 0, applies);
        Assert.Equal(active ? before : next, RecordingEncoderPreferences.Read(s));
        Assert.Equal(active ? new[] { next, before } : new[] { next }, persisted);
    }

    [Fact]
    public void Encoder_failed_rollback_reports_committed_value_and_stops()
    {
        var s = new AppSettings { RecordingEnabled = true, RecordEncoder = "h264_nvenc" };
        var before = RecordingEncoderPreferences.Read(s);
        var next = before with { EncoderId = "av1_nvenc" };
        int saves = 0, stops = 0;
        var result = Recorder.ChangeEncoderPreferences(s, before, next, Hardware,
            v => { if (++saves != 1) return false; v.Write(s); return true; },
            () => "Synthetic startup failure", () => stops++, true);
        Assert.False(result.Accepted);
        Assert.Equal(next, RecordingEncoderPreferences.Read(s));
        Assert.Equal(1, stops);
        Assert.Contains("rollback could not be saved", result.Message);
    }

    [Fact]
    public void Encoder_restart_is_based_on_effective_profile_and_actual_encoder()
    {
        var s = new AppSettings { RecordEncoder = "h264_nvenc", NvencPreset = CaptureEngine.NvencSpeed.BalancedP4 };
        var policy = new GameRecordingPolicy { EncoderId = "h264_amf" };
        var active = RecordingVideoOptions.Resolve(s, policy);
        s.RecordEncoder = "av1_nvenc";
        Assert.False(Recorder.EncoderGraphNeedsRestart(active, "h264_amf",
            RecordingVideoOptions.Resolve(s, policy), Hardware, true));
        Assert.True(Recorder.EncoderGraphNeedsRestart(active, "h264_amf",
            RecordingVideoOptions.Resolve(s), Hardware, false));
        var nvenc = RecordingVideoOptions.Resolve(s);
        Assert.True(Recorder.EncoderGraphNeedsRestart(nvenc, "av1_nvenc",
            nvenc with { NvencPreset = CaptureEngine.NvencSpeed.FastestP2 }, Hardware, false));
        Assert.False(Recorder.EncoderGraphNeedsRestart(active, "h264_amf",
            active with { NvencPreset = CaptureEngine.NvencSpeed.FastestP2 }, Hardware, true));
    }

    [Fact]
    public void Camera_exact_selection_stale_device_layout_and_suspension_fail_closed()
    {
        var s = new AppSettings { Camera = new() { DeviceId = "missing", DeviceName = "Fixture camera" } };
        var before = s.Camera;
        int saves = 0;
        bool Save(CameraOptions value) { saves++; s.Camera = value; return true; }
        RecordingPreferenceResult Change(CameraOptions expected, CameraOptions next,
            IReadOnlyList<CaptureEngine.CameraDevice>? inventory = null, bool suspended = false) =>
            Recorder.ChangeCameraPreferences(s, expected, next, inventory, Save, suspended);
        Assert.False(Change(before with { Mirror = true }, before).Accepted);
        Assert.False(Change(before, before with { Enabled = true }, Devices).Accepted);
        Assert.False(Change(before, before with { DeviceId = "exact-a" }).Accepted);
        Assert.False(Change(before, before with { Width = double.NaN }).Accepted);
        Assert.False(Change(before, before with { DeviceId = "exact-a" },
            [new("exact-a", "One"), new("exact-a", "Two")]).Accepted);
        Assert.Equal(0, saves);
        Assert.True(Change(before, before with { Mirror = true }).Accepted);
        Assert.Equal("missing", s.Camera.DeviceId);
        Assert.True(Change(s.Camera, s.Camera with { DeviceId = "exact-b", DeviceName = "untrusted label", Enabled = true }, Devices).Accepted);
        Assert.Equal("Fixture camera", s.Camera.DeviceName);
        Assert.Equal(CameraStatus.Waiting, s.Camera.PreferenceStatus);
        Assert.False(Change(s.Camera, s.Camera with { Crop = true }, Devices, suspended: true).Accepted);
        Assert.True(Change(s.Camera, s.Camera with { Visible = false }, suspended: true).Accepted);
        Assert.Equal(CameraStatus.Hidden, s.Camera.PreferenceStatus);
    }

    [Fact]
    public void Failed_camera_revocation_cannot_be_acknowledged_by_legacy_same_value_save()
    {
        var recorder = Recorder.Instance;
        var settings = AppSettings.Current;
        var original = settings.Camera;
        bool saveDisabled = AppSettings.SaveDisabled;
        var visible = new CameraOptions { Enabled = true, DeviceId = "fixture-camera" };
        try
        {
            AppSettings.SaveDisabled = true;
            settings.Camera = visible;
            Assert.False(recorder.SaveCamera(visible with { Visible = false }, () => false));
            Assert.Equal(visible, settings.Camera);
            Assert.False(recorder.SaveCamera(visible, () => throw new InvalidOperationException("No implicit re-admission")));
            Assert.True(recorder.SaveCamera(visible with { Visible = false }, () => true));
            Assert.Equal(CameraStatus.Hidden, settings.Camera.PreferenceStatus);
        }
        finally
        {
            recorder.SaveCamera(visible with { Enabled = false }, () => true);
            settings.Camera = original;
            AppSettings.SaveDisabled = saveDisabled;
        }
    }

    [Fact]
    public void Camera_inventory_does_not_substitute_names_and_offline_edits_do_not_enable_capture()
    {
        var saved = new CameraOptions { Enabled = true, DeviceId = "missing", DeviceName = "Fixture camera" };
        var known = RecordingCameraCapabilities.Create(saved, Devices, CameraStatus.Waiting);
        Assert.True(known.Probed);
        Assert.Equal(CameraStatus.Unavailable, known.Status);
        Assert.False(known.Choices.Single(x => x.Id == "missing").Available);
        Assert.Equal(2, known.Choices.Count(x => x.Id != null && x.Available));
        Assert.False(RecordingCameraCapabilities.Create(saved, null, CameraStatus.Waiting).Probed);
        var settings = new AppSettings { Camera = saved };
        var result = Recorder.ChangeCameraPreferences(settings, saved, saved with { Visible = false }, null, _ => false);
        Assert.False(result.Accepted);
        Assert.Equal(saved, settings.Camera);
        Assert.False(Recorder.CameraNeedsInventory(saved, saved with { Visible = false }));
        Assert.True(Recorder.CameraNeedsInventory(saved with { Visible = false }, saved));
    }

    [Fact]
    public void Encoder_and_camera_commit_and_locked_file_failure_preserve_actual_disposable_disk_state()
    {
        string path = Path.GetFullPath(AppSettings.FilePath);
        Assert.StartsWith(Path.GetFullPath(Path.GetTempPath()), path, StringComparison.OrdinalIgnoreCase);
        var prior = File.Exists(path) ? File.ReadAllBytes(path) : null;
        bool saveDisabled = AppSettings.SaveDisabled;
        var settings = new AppSettings { RecordingEnabled = false, RecordEncoder = "h264_nvenc" };
        var before = RecordingEncoderPreferences.Read(settings);
        var selected = before with { EncoderId = "av1_nvenc", Preset = CaptureEngine.NvencSpeed.FastestP2 };
        var camera = new CameraOptions { DeviceId = "exact-a", Enabled = true, Visible = false, Mirror = true };
        try
        {
            AppSettings.SaveDisabled = false;
            Assert.True(settings.TrySave());
            Assert.True(Recorder.ChangeEncoderPreferences(settings, before, selected, Hardware,
                x => settings.TrySave(encoder: x), () => throw new Exception(), () => throw new Exception(), false).Accepted);
            Assert.True(Recorder.ChangeCameraPreferences(settings, settings.Camera, camera, Devices,
                x => settings.TrySave(camera: x)).Accepted);
            var loaded = AppSettings.Parse(File.ReadAllText(path));
            Assert.Equal(selected, RecordingEncoderPreferences.Read(loaded));
            Assert.Equal(settings.Camera, loaded.Camera);
            Assert.False(loaded.RecordingEnabled);
            var bytes = File.ReadAllBytes(path);
            using (File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                Assert.False(Recorder.ChangeEncoderPreferences(settings, selected, before, Hardware,
                    x => settings.TrySave(encoder: x), () => throw new Exception(), () => throw new Exception(), false).Accepted);
                Assert.False(Recorder.ChangeCameraPreferences(settings, settings.Camera, settings.Camera with { Crop = true }, null,
                    x => settings.TrySave(camera: x)).Accepted);
            }
            Assert.Equal(bytes, File.ReadAllBytes(path));
            Assert.Equal(selected, RecordingEncoderPreferences.Read(settings));
            Assert.Equal(loaded.Camera, settings.Camera);
        }
        finally
        {
            AppSettings.SaveDisabled = saveDisabled;
            if (prior == null) File.Delete(path);
            else File.WriteAllBytes(path, prior);
        }
    }
}
