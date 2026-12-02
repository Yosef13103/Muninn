using System.Runtime.InteropServices;
using QuickClip.Recording;
using PlanV1 = QuickClip.Recording.CaptureEngine.IsolatedAudioPlanV1;
using SourceV1 = QuickClip.Recording.CaptureEngine.IsolatedAudioSourceV1;

namespace QuickClip.Tests;

public sealed class IsolatedAudioPlanV1Tests
{
    private const uint Root = 123;
    private const long Started = 123456789;
    private static AudioRouting.Plan Route(bool chat = true) =>
        new(Root, [], chat ? [Root] : [], chat ? [] : [Root]);

    private static PlanV1? Describe(AudioRouting.Plan route, uint pid = Root, long started = Started,
        long graph = 71, long generation = 5, long tree = 9, bool endpoint = false, int mics = 0) =>
        CaptureEngine.DescribeIsolatedAudioPlan(route, new(pid, started), graph, generation, tree, endpoint, mics);

    private static PlanV1 Valid() => Describe(Route())!.Value;

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Managed_single_tree_description_round_trips_through_native_v1_parser(bool chat)
    {
        Assert.True(CaptureEngine.IsAvailable);
        var plan = Describe(Route(chat))!.Value;
        Assert.Equal(24, Marshal.SizeOf<SourceV1>());
        Assert.Equal(88, Marshal.SizeOf<PlanV1>());
        Assert.Equal(40, Marshal.OffsetOf<PlanV1>(nameof(PlanV1.Desktop)).ToInt32());
        Assert.Equal(64, Marshal.OffsetOf<PlanV1>(nameof(PlanV1.Application)).ToInt32());
        Assert.Equal(88u, plan.Size);
        Assert.Equal(1u, plan.Version);
        Assert.Equal(1u, plan.Desktop.Kind);
        Assert.Equal(0u, plan.Desktop.Track);
        Assert.Equal(0u, plan.Application.Kind);
        Assert.Equal(1u, plan.Application.Track);
        Assert.Equal(Root, plan.Desktop.Pid);
        Assert.Equal(plan.Desktop.Pid, plan.Application.Pid);
        Assert.Equal(Started, plan.Desktop.Started);
        Assert.Equal(plan.Desktop.Started, plan.Application.Started);
        Assert.True(CaptureEngine.ValidateIsolatedAudioPlan(plan));
        Assert.False(AudioRouting.SeparateTracks);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(5)]
    [InlineData(6)]
    [InlineData(7)]
    [InlineData(8)]
    [InlineData(9)]
    [InlineData(10)]
    [InlineData(11)]
    [InlineData(12)]
    [InlineData(13)]
    [InlineData(14)]
    [InlineData(15)]
    public void Legacy_pid_only_overlap_or_unbound_identity_cannot_describe_v1(int invalid)
    {
        var route = Route();
        var result = invalid switch
        {
            0 => Describe(route with { Desktop = [456] }),
            1 => Describe(route with { Subtract = [456] }),
            2 => Describe(route with { Missing = [456] }),
            3 => Describe(route with { Chat = [Root, 456] }),
            4 => Describe(route with { Music = [456] }),
            5 => Describe(route with { Chat = [] }),
            6 => Describe(route with { Chat = [456] }),
            7 => Describe(route with { Exclude = 456 }),
            8 => Describe(route, pid: 456),
            9 => Describe(route, started: 0),
            10 => Describe(route, endpoint: true),
            11 => Describe(route, mics: 1),
            12 => Describe(route, graph: 0),
            13 => Describe(route, generation: 0),
            14 => Describe(route, tree: 0),
            _ => Describe(new(4, [], [4], []), pid: 4)
        };
        Assert.Null(result);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(5)]
    [InlineData(6)]
    [InlineData(7)]
    [InlineData(8)]
    [InlineData(9)]
    [InlineData(10)]
    [InlineData(11)]
    [InlineData(12)]
    [InlineData(13)]
    [InlineData(14)]
    [InlineData(15)]
    [InlineData(16)]
    public void Native_parser_rejects_unknown_contract_and_noncomplementary_pair(int invalid)
    {
        Assert.True(CaptureEngine.IsAvailable);
        var plan = Valid();
        switch (invalid)
        {
            case 0: plan.Version = 2; break;
            case 1: plan.Size--; break;
            case 2: plan.Graph = 0; break;
            case 3: plan.Generation = -1; break;
            case 4: plan.TreeRevision = 0; break;
            case 5: plan.Flags = 1; break;
            case 6: plan.Reserved = 1; break;
            case 7: plan.Desktop.Kind = 3; break;
            case 8: plan.Application.Kind = 1; break;
            case 9: plan.Desktop.Track = 1; break;
            case 10: plan.Application.Track = 0; break;
            case 11: plan.Application.Pid++; break;
            case 12: plan.Desktop.Pid = plan.Application.Pid = 0; break;
            case 13: plan.Desktop.Pid = plan.Application.Pid = 4; break;
            case 14: plan.Application.Started++; break;
            case 15: plan.Desktop.Started = plan.Application.Started = 0; break;
            case 16: plan.Application.Reserved = 1; break;
        }
        Assert.False(CaptureEngine.ValidateIsolatedAudioPlan(plan));
    }

    [Fact]
    public void Native_parser_checks_buffer_length_and_null_before_decoding()
    {
        Assert.True(CaptureEngine.IsAvailable);
        CaptureEngine.Initialize();
        var plan = Valid();
        Assert.Equal(1, qc_validate_isolated_audio_plan_v1(ref plan, 88));
        Assert.Equal(0, qc_validate_isolated_audio_plan_v1(ref plan, 87));
        Assert.Equal(0, qc_validate_isolated_audio_plan_v1(ref plan, 89));
        Assert.Equal(0, ValidateNull(IntPtr.Zero, 88));
    }

    [Theory]
    [InlineData(0)]  // waiting -> ready -> another fresh operation -> explicit revoke
    [InlineData(1)]  // source loses readiness
    [InlineData(2)]  // source activation/read error
    [InlineData(3)]  // endpoint fallback
    [InlineData(4)]  // not a strict source
    [InlineData(5)]  // lifetime revoked
    [InlineData(6)]  // wrong creation stamp
    [InlineData(7)]  // different graph
    [InlineData(8)]  // different generation
    [InlineData(9)]  // different tree revision
    [InlineData(10)] // repeated observation
    [InlineData(11)] // consent lost
    [InlineData(12)] // tree evidence lost
    [InlineData(13)] // runtime qualification lost
    [InlineData(14)] // recorder's own playback no longer excluded
    [InlineData(15)] // wrong source role
    [InlineData(16)] // no packets after readiness
    [InlineData(17)] // actual own-process lease rejects wrong creation time
    [InlineData(18)] // initial failure cannot admit partial graph
    [InlineData(19)] // packet counter regresses without reaching zero
    [InlineData(20)] // failed ring operation after publication
    [InlineData(21)] // revoke while waiting
    public void Native_pair_gate_requires_both_streams_and_irreversibly_clears_actual_packet_ring(int fixture)
    {
        Assert.True(CaptureEngine.IsAvailable);
        CaptureEngine.Initialize();
        Assert.Equal(1, qc_test_isolated_audio_pair_v1(fixture));
    }

    [DllImport("QuickClipCapture.dll")]
    private static extern int qc_validate_isolated_audio_plan_v1(ref PlanV1 plan, uint length);
    [DllImport("QuickClipCapture.dll", EntryPoint = "qc_validate_isolated_audio_plan_v1")]
    private static extern int ValidateNull(IntPtr plan, uint length);
    [DllImport("QuickClipCapture.dll")]
    private static extern int qc_test_isolated_audio_pair_v1(int scenario);
}
