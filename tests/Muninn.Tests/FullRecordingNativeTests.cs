using System.Runtime.InteropServices;
using Muninn.Recording;

namespace Muninn.Tests;

// The native explicit-recording sink, driven with deterministic synthetic packets (no encoder, audio endpoint, desktop or
// user media). The container is read back with FFmpeg, so these assert what actually reached the file.
public sealed class FullRecordingNativeTests : IDisposable
{
    private const int Finished = 4, Failed = 5;
    private const int UserStop = 1, SourceChanged = 2, EngineStopped = 3, WriteFailed = 4, QueueOverflow = 5, OpenFailed = 6, NothingRecorded = 7;
    private readonly string directory = Path.Combine(Path.GetTempPath(), "muninn-fullrec-" + Guid.NewGuid().ToString("N"));

    public FullRecordingNativeTests()
    {
        Directory.CreateDirectory(directory);
        Assert.True(CaptureEngine.IsAvailable);
        CaptureEngine.Initialize();
    }

    public void Dispose()
    {
        try { Directory.Delete(directory, true); } catch (IOException) { }
    }

    private (int Ran, CaptureEngine.FullRecordingNativeStatus Status, long[] Extra, string Path) Run(int scenario)
    {
        var path = Path.Combine(directory, $"scenario-{scenario}.mkv");
        var extra = new long[16];
        int ran = qc_test_recording_sink_v1(path, scenario, out var status, extra, extra.Length);
        return (ran, status, extra, path);
    }

    [Fact]
    public void Manual_stop_drains_delayed_packets_without_extending_either_track()
    {
        var (ran, status, extra, _) = Run(15);
        Assert.Equal(1, ran);
        Assert.Equal(Finished, status.Phase);
        Assert.Equal(UserStop, status.Reason);
        Assert.Equal(3, extra[0]);
        Assert.Equal(4, extra[1]); // two packets on each audio stream
        Assert.InRange(extra[4], 40, 52);
    }

    [Fact]
    public void Normal_recording_publishes_a_verified_file_and_keeps_audio_and_video_in_sync()
    {
        var (ran, status, extra, path) = Run(1);
        Assert.Equal(1, ran);
        Assert.Equal(Finished, status.Phase);
        Assert.Equal(UserStop, status.Reason);
        Assert.Equal(1, extra[5]);               // the real name exists
        Assert.Equal(0, extra[6]);               // and no part file is left behind
        Assert.True(File.Exists(path) && !File.Exists(path + ".part"));
        // Frames before the first key frame are never recorded: exactly the 10 s (601 frames at 16.666 ms) that followed it.
        Assert.Equal(601, extra[0]);
        Assert.Equal(601, status.VideoPackets);
        // Two tracks, 20 ms packets, including the one packet that contains the video start. Audio heard while arming is dropped.
        Assert.Equal(1002, extra[1]);
        // First audio starts 20 ms before the first video frame in the source clock; the file preserves that offset (1 ms container resolution).
        Assert.InRange(extra[3] - extra[2], -22_000, -18_000);
        Assert.InRange(extra[4], 9_900, 10_200);  // container duration in ms
        Assert.True(extra[7] > 0 && status.BytesWritten == extra[7]);
        Assert.True(status.PeakQueuedBytes <= status.QueueLimitBytes);
    }

    [Fact]
    public void Three_hour_timeline_keeps_every_packet_with_bounded_queue_memory()
    {
        var (ran, status, extra, _) = Run(2);
        Assert.Equal(1, ran);
        Assert.Equal(Finished, status.Phase);
        Assert.Equal(UserStop, status.Reason);
        // 4 fps for 3 h and 8 audio packets/s: no rolling eviction, no silent drop.
        Assert.Equal(3L * 3600 * 4, extra[0]);
        Assert.Equal(3L * 3600 * 8, extra[1]);
        Assert.InRange(extra[4], 10_790_000, 10_810_000);
        Assert.True(status.PeakQueuedBytes <= status.QueueLimitBytes, $"peak {status.PeakQueuedBytes}");
        Assert.Equal(0, status.QueuedBytes);
    }

    [Fact]
    public void A_new_capture_epoch_ends_the_file_instead_of_splicing_into_it()
    {
        var (ran, status, extra, path) = Run(3);
        Assert.Equal(1, ran);
        Assert.Equal(Finished, status.Phase);
        Assert.Equal(SourceChanged, status.Reason);
        Assert.Equal(181, extra[0]);             // only the first epoch's 3 s (181 frames at 16.666 ms)
        Assert.Equal(300, extra[1]);
        Assert.True(File.Exists(path));
    }

    [Theory]
    [InlineData(13)]
    [InlineData(14)]
    public void Queue_caps_pinned_video_and_audio_buffers_even_when_the_payload_is_tiny(int scenario)
    {
        var (ran, status, extra, _) = Run(scenario);
        Assert.Equal(1, ran);
        Assert.Equal(QueueOverflow, status.Reason);
        Assert.InRange(status.PeakQueuedBytes, 640 * 1024, status.QueueLimitBytes);
        Assert.Equal(0, status.QueuedBytes);
        Assert.Equal(1, extra[0]);
    }

    [Fact]
    public void A_slow_disk_refuses_at_the_queue_limit_and_finalizes_what_was_written()
    {
        var (ran, status, extra, path) = Run(4);
        Assert.Equal(1, ran);
        Assert.Equal(Finished, status.Phase);
        Assert.Equal(QueueOverflow, status.Reason);
        Assert.True(status.PeakQueuedBytes <= status.QueueLimitBytes, $"peak {status.PeakQueuedBytes} limit {status.QueueLimitBytes}");
        Assert.InRange(extra[0], 1, 399);        // some, not all: explicit stop, not silent loss
        Assert.True(File.Exists(path));
    }

    [Fact]
    public void A_failed_write_is_reported_and_the_partial_file_is_kept_under_its_part_name()
    {
        var (ran, status, extra, path) = Run(5);
        Assert.Equal(1, ran);
        Assert.Equal(Failed, status.Phase);
        Assert.Equal(WriteFailed, status.Reason);
        Assert.NotEqual(0, status.Error);
        Assert.False(File.Exists(path));         // never published under the real name
        Assert.True(File.Exists(path + ".part"));
        Assert.Equal(1, extra[6]);
    }

    [Fact]
    public void A_write_that_fails_after_the_stop_was_requested_is_still_reported_as_a_write_failure()
    {
        // The writer is held until the stop is queued, so the failure is certain to arrive after it. The first close
        // request used to win and report a user stop for a file that was never finalized.
        var (ran, status, extra, path) = Run(12);
        Assert.Equal(1, ran);
        Assert.Equal(Failed, status.Phase);
        Assert.Equal(WriteFailed, status.Reason);
        Assert.NotEqual(0, status.Error);
        Assert.False(File.Exists(path));
        Assert.True(File.Exists(path + ".part"));
        Assert.Equal(1, extra[6]);
    }

    [Fact]
    public void An_existing_part_or_final_file_is_refused_and_never_truncated_replaced_or_deleted()
    {
        var (ran, status, extra, path) = Run(9);
        Assert.Equal(1, ran);
        Assert.Equal(0, extra[0]);               // a second recording into a taken part name is refused
        Assert.Equal(1000, extra[1]);            // and its bytes are exactly as they were
        Assert.Equal(0, extra[2]);               // nothing was published under the real name
        Assert.Equal(0, extra[3]);               // an existing finished file is refused too
        Assert.Equal(777, extra[4]);
        Assert.Equal(0, extra[5]);               // and refusing it did not leave a part file behind
        Assert.NotEqual(Failed, status.Phase);
        Assert.False(File.Exists(path));
    }

    [Fact]
    public void Callers_racing_for_one_file_name_produce_exactly_one_complete_recording()
    {
        for (int round = 0; round < 5; round++)
        {
            var (ran, status, extra, path) = Run(10);
            Assert.Equal(1, ran);
            Assert.Equal(1, extra[12]);          // exactly one winner, never two writers on one file
            Assert.Equal(Finished, status.Phase);
            Assert.Equal(121, extra[0]);         // the winner's video is complete: 2 s from the first key frame
            Assert.Equal(0, extra[8]);
            Assert.True(File.Exists(path) && !File.Exists(path + ".part"));
        }
    }

    [Fact]
    public void Concurrent_replay_and_recording_survive_midpoint_audio_route_changes_and_probe_as_complete_media()
    {
        var (ran, status, extra, path) = Run(11);
        Assert.Equal(1, ran);
        Assert.Equal(Finished, status.Phase);
        Assert.Equal(UserStop, status.Reason);
        // The recording: every video frame, both audio tracks, forward-only timestamps, a key frame first, three streams.
        Assert.Equal(1200, extra[0]);
        Assert.Equal(2002, extra[1]);
        Assert.Equal(0, extra[8]);
        Assert.Equal(1, extra[10]);
        Assert.Equal(3, extra[11]);
        Assert.InRange(extra[4], 19_900, 20_200);
        Assert.True(File.Exists(path) && !File.Exists(path + ".part"));
        // The replay clip taken from the ring while the recording ran is complete as well and agrees on the video.
        Assert.Equal(1, extra[12]);
        Assert.Equal(1200, extra[13]);
        Assert.Equal(0, extra[14]);
        Assert.Equal(1, extra[15]);              // every concurrent snapshot started on a key frame
    }

    [Fact]
    public void An_uncreatable_file_never_starts()
    {
        var (ran, status, _, _) = Run(6);
        Assert.Equal(1, ran);
        Assert.Equal(Failed, status.Phase);
        Assert.Equal(OpenFailed, status.Reason);
    }

    [Fact]
    public void Stopping_before_any_key_frame_publishes_nothing_and_leaves_no_file()
    {
        var (ran, status, extra, path) = Run(7);
        Assert.Equal(1, ran);
        Assert.Equal(Failed, status.Phase);
        Assert.Equal(NothingRecorded, status.Reason);
        Assert.False(File.Exists(path));
        Assert.False(File.Exists(path + ".part"));
        Assert.Equal(0, extra[0]);
    }

    [Fact]
    public void The_engine_stopping_finalizes_the_recording_with_that_reason()
    {
        var (ran, status, extra, path) = Run(8);
        Assert.Equal(1, ran);
        Assert.Equal(Finished, status.Phase);
        Assert.Equal(EngineStopped, status.Reason);
        Assert.Equal(121, extra[0]);
        Assert.True(File.Exists(path));
    }

    [Fact]
    public void Idle_status_and_stop_without_a_recording_report_nothing_in_progress()
    {
        Assert.Equal(0, CaptureEngine.ReadFullRecording() is null ? 0 : 1);
        var (status, error) = CaptureEngine.StopFullRecording();
        Assert.Null(status);
        Assert.False(string.IsNullOrEmpty(error));
        // No engine is running: a start is refused rather than arming anything.
        var refusal = CaptureEngine.StartFullRecording(Path.Combine(directory, "none.mkv"),
            new CaptureEngine.ReplayPosition { Session = 1, Source = 1 }, 8 << 20, "t", out _);
        Assert.False(string.IsNullOrEmpty(refusal));
        Assert.False(File.Exists(Path.Combine(directory, "none.mkv")) || File.Exists(Path.Combine(directory, "none.mkv.part")));
    }

    [DllImport("MuninnCapture.dll", CharSet = CharSet.Unicode)]
    private static extern int qc_test_recording_sink_v1(string path, int scenario, out CaptureEngine.FullRecordingNativeStatus result,
        [Out] long[] extra, int extraCount);
}
