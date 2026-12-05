using System.Runtime.InteropServices;
using QuickClip.Recording;

namespace QuickClip.Tests;

/// <summary>Native packet-ring source-range verification without a desktop/GPU.</summary>
public sealed class NativeSharedRangeTests
{
    [StructLayout(LayoutKind.Sequential)]
    private struct Frame(long timeUs, long source, int key, int clearBefore)
    {
        public long TimeUs = timeUs, Source = source;
        // Match QcTestReplayFrame's stride, including the memory fixture's audio offset.
        public int Key = key, ClearBefore = clearBefore, AudioOffsetUs = 0;
    }

    [DllImport("QuickClipCapture.dll")]
    private static extern int qc_test_replay_ring_range(
        [In] Frame[] frames, int frameCount, int bufferSeconds,
        long fromUs, long toUs, out CaptureEngine.ReplaySpan span, [Out] int[] streamCounts,
        long source, int roundStartForward, out long sourceStartUs);

    [DllImport("QuickClipCapture.dll")]
    private static extern int qc_test_retained_replay_position(
        [In] Frame[] frames, int count, int bufferSeconds, long eventUs, int retained,
        out CaptureEngine.ReplayPosition position, out long sourceStartUs);

    [DllImport("QuickClipCapture.dll")]
    private static extern int qc_test_replay_epoch_status(
        [In] Frame[] frames, int count, int bufferSeconds, long eventUs, int retained,
        out CaptureEngine.ReplayPosition position, out long sourceStartUs, out long retainedStartUs);

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public void Status_uses_retained_current_source_keyframe_not_evicted_epoch_start(int retained)
    {
        CaptureEngine.Initialize();
        Frame[] frames = [new(1_000_000,1,1,0),new(2_000_000,2,1,0),
            new(30_000_000,2,1,0),new(40_000_000,2,0,0)];
        Assert.Equal(1,qc_test_replay_epoch_status(frames,frames.Length,15,40_000_000,retained,
            out var position,out long epochStart,out long actualStart));
        Assert.Equal(2_000_000,epochStart);
        Assert.Equal(30_000_000,actualStart);
        var sample = Assert.IsType<RecordingBufferStatus>(RecordingBufferStatus.Create(7,position,actualStart,15));
        Assert.Equal(TimeSpan.FromSeconds(10),sample.Available);
        Assert.Equal(15,sample.TargetSeconds);
        Assert.Null(RecordingBufferStatus.Create(null,position,actualStart,15));
        Assert.Null(RecordingBufferStatus.Create(7,position,-1,15));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public void Sixty_second_target_keeps_true_keyframe_aligned_sixty_one_point_six_second_span(int retained)
    {
        CaptureEngine.Initialize();
        Frame[] frames=[new(1_000_000,1,1,0),new(2_000_000,1,1,0),new(4_000_000,1,1,0),new(63_600_000,1,0,0)];
        Assert.Equal(1,qc_test_replay_epoch_status(frames,frames.Length,60,63_600_000,retained,
            out var position,out long epochStart,out long actualStart));
        Assert.Equal(1_000_000,epochStart);
        Assert.Equal(2_000_000,actualStart);
        var status=Assert.IsType<RecordingBufferStatus>(RecordingBufferStatus.Create(7,position,actualStart,60));
        Assert.Equal(60,status.TargetSeconds);
        Assert.Equal(TimeSpan.FromSeconds(61.6),status.Available);
        var state=new RecorderState(true,null,"Fixture",[],[]){Mode=RecordingMode.ManualDesktop,ReadyEpoch=7};
        var facts=new QuickClip.NativeUi.NativeWindow.ReplayFacts(QuickClip.NativeUi.NativeWindow.ReplaySource.Desktop,status.Available.TotalSeconds,status.TargetSeconds);
        var chrome=QuickClip.NativeUi.NativeWindow.PresentReplay(true,true,state,false,facts);
        Assert.True(chrome.CanSave);
        Assert.Contains("60 s target",chrome.Label);
        var popup=QuickClip.NativeUi.NativeWindow.PresentReplayPopover(true,true,state,chrome,facts,null,null);
        Assert.Contains("61.6 s",popup.Description);
    }
    [Theory]
    [InlineData(250_001)]
    [InlineData(1_000_000)]
    [InlineData(15_000_000)]
    public void Obs_save_can_use_retained_frames_when_live_marker_is_too_stale(long lag)
    {
        CaptureEngine.Initialize();
        Frame[] frames = [new(1_000_000,1,1,0),new(2_000_000,1,0,0),new(3_000_000,1,1,0)];
        long now=3_000_000+lag;
        Assert.Equal(0,qc_test_retained_replay_position(frames,frames.Length,30,now,0,out var marker,out _));
        Assert.Equal(0,marker.Sequence);
        Assert.Equal(1,qc_test_retained_replay_position(frames,frames.Length,30,now,1,out var save,out long start));
        Assert.Equal(3_000_000,save.FrameUs);
        Assert.Equal(now,save.EventUs);
        Assert.Equal(3,save.Sequence);
        Assert.Equal(1,save.FirstSequence);
        Assert.Equal(1_000_000,start);
    }

    [Theory]
    [InlineData(0)] // no IDR for current epoch
    [InlineData(1)] // single retained IDR
    [InlineData(2)] // clear/revocation, no new decodable interval
    [InlineData(3)] // keyframe aged out
    public void Obs_save_does_not_use_an_old_epoch_or_undecodable_interval(int scenario)
    {
        CaptureEngine.Initialize();
        Frame[] frames=scenario switch
        {
            0 => [new(1_000_000,1,1,0),new(2_000_000,2,0,0),new(3_000_000,2,0,0)],
            1 => [new(1_000_000,1,1,0),new(3_000_000,2,1,0)],
            2 => [new(1_000_000,1,1,0),new(3_000_000,1,0,1)],
            _ => [new(1_000_000,1,1,0),new(40_000_000,1,0,0),new(41_000_000,1,0,0)]
        };
        Assert.Equal(0,qc_test_retained_replay_position(frames,frames.Length,30,45_000_000,1,out var save,out long start));
        Assert.Equal(-1,start);
        Assert.Equal(0,save.Sequence);
    }

    [Fact]
    public void Obs_save_ignores_future_packets_and_old_source_keyframes()
    {
        CaptureEngine.Initialize();
        Frame[] frames=[new(1_000_000,1,1,0),new(2_000_000,2,1,0),
            new(3_000_000,2,0,0),new(5_000_000,2,0,0)];
        Assert.Equal(1,qc_test_retained_replay_position(frames,frames.Length,30,4_000_000,1,out var save,out long start));
        Assert.Equal(2,save.Source);
        Assert.Equal(3_000_000,save.FrameUs);
        Assert.Equal(2,save.FirstSequence);
        Assert.Equal(2_000_000,start);
    }

    private static int Snapshot(Frame[] frames, int frameCount, int bufferSeconds,
        long fromUs, long toUs, out CaptureEngine.ReplaySpan span, int[] counts) =>
        qc_test_replay_ring_range(frames, frameCount, bufferSeconds, fromUs, toUs, out span, counts, 0, 0, out _);

    [Theory]
    [InlineData(100_000)]
    [InlineData(183_333)]
    public void Only_zero_origin_ranges_report_a_shortened_session_start(long firstUs)
    {
        Assert.True(CaptureEngine.IsAvailable);
        CaptureEngine.Initialize();
        Frame[] frames = [new(firstUs, 1, 1, 0), new(30_000_000, 1, 1, 0)];
        int[] counts = new int[4];
        Assert.Equal(2, Snapshot(frames, frames.Length, 60,
            0, 30_000_000, out var span, counts));
        Assert.Equal(firstUs, span.FirstUs);
        Assert.Equal([2, 2, 2, 2], counts);
        Assert.Equal(1, Snapshot(frames, frames.Length, 60,
            1, 30_000_000, out span, counts));
        Assert.Equal(firstUs, span.FirstUs);
    }

    [Theory]
    [InlineData(64_000_000, 1, 0, 1)] // eviction
    [InlineData(3_000_000, 1, 1, 1)] // clear without a change in source ID
    [InlineData(3_000_000, 2, 1, 1)] // new epoch after a clear
    [InlineData(3_000_000, 2, 0, 0)] // original epoch produced no video
    public void A_later_ring_start_cannot_prove_startup(long firstUs, long source, int clear, int earlier)
    {
        Assert.True(CaptureEngine.IsAvailable);
        CaptureEngine.Initialize();
        Frame[] frames = earlier != 0
            ? [new(100_000, 1, 1, 0), new(firstUs, source, 1, clear)]
            : [new(firstUs, source, 1, clear)];
        Assert.Equal(1, Snapshot(frames, frames.Length, 60,
            0, firstUs + 1_000_000, out var span, new int[4]));
        Assert.Equal(firstUs, span.FirstUs);
    }

    [Fact]
    public void Native_range_includes_previous_IDR_and_all_four_audio_video_stems()
    {
        if (!CaptureEngine.IsAvailable) return;
        CaptureEngine.Initialize();
        Frame[] frames =
        [
            new(0, 123, 1, 0),
            new(1_000_000, 123, 0, 0),
            new(2_000_000, 123, 1, 0),
            new(3_000_000, 123, 0, 0),
            new(4_000_000, 123, 0, 0),
            new(5_000_000, 123, 1, 0),
        ];
        int[] counts = new int[4];
        Assert.Equal(1, Snapshot(frames, frames.Length, 20,
            3_000_000, 4_000_000, out var span, counts));
        Assert.Equal(2_000_000, span.FirstUs); // previous IDR pre-roll is included
        Assert.Equal(4_000_000, span.LastUs);
        Assert.Equal(123, span.FirstSource);
        Assert.Equal(123, span.LastSource);
        Assert.Equal([3, 3, 3, 3], counts);
    }

    [Fact]
    public void Native_range_respects_exclusive_after_end_bound_and_source_clear()
    {
        if (!CaptureEngine.IsAvailable) return;
        CaptureEngine.Initialize();
        Frame[] frames =
        [
            new(0, 1, 1, 0),
            new(1_000_000, 1, 0, 0),
            new(2_000_000, 1, 1, 0),
            new(3_000_000, 2, 1, 1),
            new(4_000_000, 2, 0, 0),
            new(5_000_000, 2, 0, 0),
        ];
        int[] counts = new int[4];
        Assert.Equal(1, Snapshot(frames, frames.Length, 20,
            3_500_000, 4_000_000, out var span, counts));
        Assert.Equal(3_000_000, span.FirstUs);
        Assert.Equal(4_000_000, span.LastUs);
        Assert.Equal(2, span.FirstSource);
        Assert.Equal(2, span.LastSource);
        Assert.Equal([2, 2, 2, 2], counts);
    }

    [Fact]
    public void Native_empty_or_inverted_range_cannot_become_a_source()
    {
        if (!CaptureEngine.IsAvailable) return;
        CaptureEngine.Initialize();
        Frame[] frame = [new(1_000_000, 1, 1, 0)];
        Assert.Equal(0, Snapshot(frame, frame.Length, 10,
            2_000_000, 2_000_000, out _, new int[4]));
        Assert.Equal(0, Snapshot(frame, frame.Length, 10,
            -1, 1_000_000, out _, new int[4]));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public void Short_save_and_standalone_fallback_exclude_retained_old_epoch(int standalone)
    {
        Assert.True(CaptureEngine.IsAvailable);
        CaptureEngine.Initialize();
        Frame[] frames =
        [
            new(1_000_000, 1, 1, 0), new(2_000_000, 1, 0, 0),
            new(3_000_000, 2, 1, 0), new(4_000_000, 2, 0, 0),
            new(4_100_000, 2, 0, 0),
        ];
        var counts = new int[4];
        Assert.Equal(1, qc_test_replay_ring_range(frames, frames.Length, 20, 1_500_000, 4_000_000,
            out var span, counts, 2, standalone, out long startUs));
        Assert.Equal(3_000_000, startUs);
        Assert.Equal(3_000_000, span.FirstUs);
        Assert.Equal(4_000_000, span.LastUs);
        Assert.Equal(2, span.FirstSource);
        Assert.Equal(2, span.LastSource);
        Assert.Equal([2, 2, 2, 2], counts);
        Assert.Equal(0, qc_test_replay_ring_range(frames, frames.Length, 20, 1_500_000, 4_000_000,
            out _, counts, 1, standalone, out _));
        Assert.Equal([0, 0, 0, 0], counts);
    }

    [Fact]
    public void Epoch_start_remains_proven_after_eviction_but_a_range_needs_current_decodable_video()
    {
        Assert.True(CaptureEngine.IsAvailable);
        CaptureEngine.Initialize();
        Frame[] frames =
        [
            new(1_000_000, 1, 1, 0), new(3_000_000, 2, 1, 0),
            new(69_000_000, 2, 1, 0), new(70_000_000, 2, 0, 0),
        ];
        var counts = new int[4];
        Assert.Equal(1, qc_test_replay_ring_range(frames, frames.Length, 60, 3_000_000, 70_000_000,
            out var span, counts, 2, 1, out long startUs));
        Assert.Equal(3_000_000, startUs);
        Assert.Equal(69_000_000, span.FirstUs);
        Assert.Equal([2, 2, 2, 2], counts);
        Assert.Equal(0, qc_test_replay_ring_range(frames, frames.Length, 60, 3_000_000, 4_000_000,
            out _, counts, 2, 0, out _));
        Assert.Equal([0, 0, 0, 0], counts);
    }

    [Fact]
    public void An_interleaved_foreign_frame_invalidates_the_snapshot_even_with_matching_endpoints()
    {
        Assert.True(CaptureEngine.IsAvailable);
        CaptureEngine.Initialize();
        Frame[] frames =
        [
            new(1_000_000, 2, 1, 0), new(3_000_000, 1, 0, 0),
            new(4_000_000, 2, 1, 0),
        ];
        var counts = new int[4];
        Assert.Equal(0, qc_test_replay_ring_range(frames, frames.Length, 60, 1_500_000, 4_000_000,
            out _, counts, 2, 0, out _));
        Assert.Equal([0, 0, 0, 0], counts);
    }
}
