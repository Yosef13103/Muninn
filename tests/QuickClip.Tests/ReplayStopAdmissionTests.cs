using System.Runtime.InteropServices;
using System.Text.Json;
using QuickClip.Recording;

namespace QuickClip.Tests;

// Encoded video admission only. No source acquisition, audio, managed publication
// or physical stop-latency claim. The test DLL owns a separate API singleton.
public sealed class ReplayStopAdmissionTests
{
    private enum Scenario { Stop, Revoke, Restart, ChangeGeneration }

    [StructLayout(LayoutKind.Sequential)]
    private struct Result
    {
        public int Accepted, Closed, Saved, ProofStatus;
    }

    [DllImport("ReplayStopFixture.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern IntPtr qc_fixture_replay_stop(string input, string output, string proof,
        Scenario scenario, out Result result);

    [Fact]
    public async Task Stop_closes_video_admission_while_admitted_mux_is_paused()
    {
        var result = await Exercise(Scenario.Stop);
        Assert.True(result.Accepted == 0 && result.Closed == 1,
            $"At qc_stop with mux paused, PushVideoLocked accepted={result.Accepted}, stop={result.Closed}.");
    }

    [Fact]
    public async Task Ordinary_stop_preserves_only_the_admitted_snapshot()
        => await Exercise(Scenario.Stop);

    [Fact]
    public async Task Revocation_before_final_epoch_check_rejects_video_and_discards_media_and_proof()
    {
        var result = await Exercise(Scenario.Revoke);
        Assert.Equal(0, result.Accepted);
    }

    [Fact]
    public async Task Changed_generation_before_final_epoch_check_rejects_old_video_and_discards_media_and_proof()
    {
        var result = await Exercise(Scenario.ChangeGeneration);
        Assert.Equal(0, result.Accepted);
    }

    [Fact]
    public async Task Restart_rejects_old_session_source_and_generation_but_accepts_current_video()
        => await Exercise(Scenario.Restart);

    private static async Task<Result> Exercise(Scenario scenario)
    {
        CaptureEngine.Initialize(); // Resolve bundled FFmpeg libraries, never start acquisition.
        var dir = Directory.CreateTempSubdirectory("stop-");
        try
        {
            string input = Path.Combine(dir.FullName, "generated.mp4");
            string output = Path.Combine(dir.FullName, "snapshot.mkv");
            string proof = Path.Combine(dir.FullName, "snapshot.proof");
            await MediaFixture.Run(["-f", "lavfi", "-i", "testsrc2=size=320x180:rate=10:duration=1.1",
                "-c:v", "libx264", "-threads", "2", "-preset", "ultrafast", "-g", "2",
                "-keyint_min", "2", "-sc_threshold", "0", "-bf", "0", "-video_track_timescale", "10", input]);

            var failure = qc_fixture_replay_stop(input, output, proof, scenario, out var result);
            Assert.True(failure == IntPtr.Zero, Marshal.PtrToStringAnsi(failure));
            if (scenario is Scenario.Revoke or Scenario.ChangeGeneration)
            {
                // The native staging files existed before this check. Only cleanup is asserted.
                Assert.Equal(0, result.Saved);
                Assert.Equal(3, result.ProofStatus);
                Assert.False(File.Exists(output));
                Assert.False(File.Exists(proof));
            }
            else
            {
                Assert.Equal(1, result.Saved);
                Assert.Equal(1, result.ProofStatus);
                Assert.True(new FileInfo(proof).Length > 0);
                var generated = await VideoPackets(input);
                Assert.Equal(11, generated.Length);
                Assert.Equal(generated[..10], await VideoPackets(output));
            }
            return result;
        }
        finally { dir.Delete(recursive: true); }
    }

    private static async Task<string[]> VideoPackets(string path)
    {
        var (code, json, error) = await Proc.RunAsync(Deps.FFprobe!,
            ["-v", "error", "-select_streams", "v:0", "-show_packets", "-show_data_hash", "sha256",
             "-show_entries", "packet=data_hash", "-of", "json", path]);
        Assert.True(code == 0, error);
        using var document = JsonDocument.Parse(json);
        return document.RootElement.GetProperty("packets").EnumerateArray()
            .Select(packet => packet.GetProperty("data_hash").GetString()!).ToArray();
    }
}
