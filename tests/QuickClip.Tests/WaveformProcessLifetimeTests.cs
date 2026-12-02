using System.Diagnostics;
using QuickClip.Media;

namespace QuickClip.Tests;

// Generated PCM only, no audio device, capture, UI or owner media.
// Slow producers make the cancellation / callback-exception paths exercise a
// genuinely running child rather than racing an already completed decode.
public sealed class WaveformProcessLifetimeTests
{
    private static Process Start(bool paced, bool invalidMap = false)
    {
        Assert.NotNull(Deps.FFmpeg);
        return Process.Start(Proc.StartInfo(Deps.FFmpeg!,
            ["-hide_banner", "-nostdin", "-v", "error",
             .. paced ? new[] { "-re" } : Array.Empty<string>(),
             "-f", "lavfi", "-i", "sine=frequency=440:sample_rate=16000",
             "-t", paced ? "20" : "0.5",
             .. invalidMap ? new[] { "-map", "0:a:99" } : Array.Empty<string>(),
             "-ac", "1", "-ar", "16000", "-c:a", "pcm_s16le", "-f", "s16le", "pipe:1"]))
             ?? throw new InvalidOperationException("Could not start fixture decoder.");
    }

    [Fact]
    public async Task Completed_pcm_is_published_after_decoder_exit()
    {
        using var p = Start(false);
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var data = new WaveformData(.5);
        try
        {
            await Waveform.ReadPeaksAsync(p, data, () => { }, deadline.Token);
            Assert.True(p.HasExited);
            Assert.Equal(0, p.ExitCode);
            Assert.True(data.IsComplete);
            var (peaks, count) = data.Snapshot();
            Assert.Equal(200, count);
            Assert.InRange(peaks.Take(count).Max(), .05f, .3f);
        }
        finally { Proc.KillQuietly(p); await p.WaitForExitAsync(); }
    }

    [Fact]
    public async Task Cancel_after_pcm_arrives_joins_decoder_without_completion()
    {
        using var p = Start(true);
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var data = new WaveformData(20);
        int notifications = 0;
        bool childWasRunning = false;
        try
        {
            await Waveform.ReadPeaksAsync(p, data, () =>
            {
                notifications++;
                childWasRunning = !p.HasExited;
                deadline.Cancel();
            }, deadline.Token);
            Assert.Equal(1, notifications);
            Assert.True(childWasRunning);
            Assert.True(p.HasExited);
            Assert.False(data.IsComplete);
            Assert.True(data.Snapshot().Count > 0);
        }
        finally { Proc.KillQuietly(p); await p.WaitForExitAsync(); }
    }

    [Fact]
    public async Task Progress_failure_joins_running_decoder_before_propagating()
    {
        using var p = Start(true);
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var data = new WaveformData(20);
        bool childWasRunning = false;
        var fault = new InvalidOperationException("fixture callback failed");
        try
        {
            var thrown = await Assert.ThrowsAsync<InvalidOperationException>(() =>
                Waveform.ReadPeaksAsync(p, data, () =>
                {
                    childWasRunning = !p.HasExited;
                    throw fault;
                }, deadline.Token));
            Assert.Same(fault, thrown);
            Assert.True(childWasRunning);
            Assert.True(p.HasExited);
            Assert.False(data.IsComplete);
        }
        finally { Proc.KillQuietly(p); await p.WaitForExitAsync(); }
    }

    [Fact]
    public async Task Failed_decoder_never_marks_waveform_complete()
    {
        using var p = Start(false, invalidMap: true);
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var data = new WaveformData(.5);
        try
        {
            await Waveform.ReadPeaksAsync(p, data, () => { }, deadline.Token);
            Assert.True(p.HasExited);
            Assert.NotEqual(0, p.ExitCode);
            Assert.False(data.IsComplete);
            Assert.Equal(0, data.Snapshot().Count);
        }
        finally { Proc.KillQuietly(p); await p.WaitForExitAsync(); }
    }
}
