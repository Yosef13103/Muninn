using QuickClip.Recording;

namespace QuickClip.Tests;

public sealed class LegacyMicrophoneStartupPlanTests
{
    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void Default_loss_reconnect_and_switch_preserve_explicit_input_order_title_and_track_count(
        bool explicitFirst, bool separateMics)
    {
        string[] selections = explicitFirst ? ["MIC-A", ""] : ["", "MIC-A"];
        var settings = new AppSettings
        {
            UseAudioEndpoints = false,
            RecordMic = true,
            SeparateMicTracks = separateMics,
            MicDeviceIds = [.. selections, "mic-a", ""]
        };

        // Beta is the default, disappears, then returns before the default switches to Alpha.
        foreach (string? defaultId in new string?[] { "mic-b", null, "mic-b", "mic-a" })
        {
            var devices = new List<CaptureEngine.AudioDevice>
            {
                new() { Id = "mic-a", Name = "Microphone (Alpha)", IsDefault = defaultId == "mic-a" ? 1 : 0 }
            };
            if (defaultId is not null)
                devices.Add(new() { Id = "mic-b", Name = "Microphone (Beta)", IsDefault = defaultId == "mic-b" ? 1 : 0 });

            var plan = AudioSourcePlan.Create(settings, () => devices);

            Assert.Null(plan.Endpoints);
            Assert.Equal(selections, plan.Mics.Select(mic => mic.DeviceId));
            Assert.Equal("Mic (Alpha)", Assert.Single(plan.Mics, mic => mic.DeviceId == "MIC-A").Title);
            Assert.Equal(defaultId == "mic-b" ? "Mic (Beta)" : explicitFirst ? "Mic 2" : "Mic 1",
                Assert.Single(plan.Mics, mic => mic.DeviceId == "").Title);
            Assert.Equal(separateMics, plan.SeparateMics);
            Assert.Equal(separateMics ? 3 : 2, plan.AudioTracks);
        }

        Assert.Equal([.. selections, "mic-a", ""], settings.MicDeviceIds);
    }
}
