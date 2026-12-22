using Muninn.Media;

namespace Muninn.Tests;

[Collection("media")]
public sealed class EncoderAvailabilityDispatcherTests
{
    [Theory]
    [InlineData("hevc_qsv", "nv12")]
    [InlineData("h264_qsv", "nv12")]
    [InlineData("av1_qsv", "nv12")]
    [InlineData("hevc_mf", "nv12")]
    [InlineData("hevc_nvenc", "yuv420p")]
    public void Hardware_probe_uses_the_expected_input(string encoder, string format) =>
        Assert.Equal(format, VideoEncoders.ProbePixelFormat(encoder));

    [Theory]
    [InlineData("av1_mf")]
    [InlineData("hevc_mf")]
    [InlineData("h264_mf")]
    public void Windows_hardware_probe_checks_the_encoded_stream(string id)
    {
        var args = VideoEncoders.HardwareProbeArguments(id);
        Assert.Contains("-hw_encoding", args);
        Assert.Contains("-xerror", args);
        Assert.Contains("empty_output_stream", args);
        Assert.Contains("-dec", args);
        Assert.Contains("[dec:0]null[check]", args);
        Assert.DoesNotContain("-dec", VideoEncoders.HardwareProbeArguments("hevc_qsv"));
    }

    [Fact]
    public async Task Probe_fails_when_the_decoder_cannot_accept_the_encoded_picture()
    {
        // Exercise the same decoder without requiring a specific graphics driver.
        var args = VideoEncoders.HardwareProbeArguments("h264_mf").ToList();
        args[args.IndexOf("h264_mf")] = "libx264";
        args.RemoveRange(args.IndexOf("-hw_encoding"), 2);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var good = await Proc.RunAsync(Deps.FFmpeg!, args, timeout.Token);
        Assert.True(good.ExitCode == 0, good.StdErr);
        // Limit only the loopback decoder. Encoding the same 640x360 input still succeeds.
        args.InsertRange(args.IndexOf("-dec"), ["-max_pixels", "1000"]);
        var rejected = await Proc.RunAsync(Deps.FFmpeg!, args, timeout.Token);
        Assert.NotEqual(0, rejected.ExitCode);
        Assert.Contains("max pixel count", rejected.StdErr);
    }

    // A closed WPF view or terminated test dispatcher must not own the
    // continuation which releases the process-wide encoder discovery gate.
    private sealed class NonPumpingContext : SynchronizationContext
    {
        public override void Post(SendOrPostCallback callback, object? state) { }
    }

    [Fact]
    public async Task Encoder_discovery_does_not_depend_on_the_first_callers_dispatcher()
    {
        var started = new TaskCompletionSource<Task<HashSet<string>>>(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            SynchronizationContext.SetSynchronizationContext(new NonPumpingContext());
            try { started.TrySetResult(VideoEncoders.GetAvailableAsync()); }
            catch (Exception ex) { started.TrySetException(ex); }
        }) { IsBackground = true };
        thread.Start();
        var discovery = await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.True(thread.Join(TimeSpan.FromSeconds(5)));
        var secondCaller = Task.Run(VideoEncoders.GetAvailableAsync);
        var available = await discovery.WaitAsync(TimeSpan.FromSeconds(30));
        Assert.Contains("libx264", available);
        Assert.Same(available, await secondCaller.WaitAsync(TimeSpan.FromSeconds(5)));
    }
}
