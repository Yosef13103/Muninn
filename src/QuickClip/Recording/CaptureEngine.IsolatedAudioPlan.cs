using System.Runtime.InteropServices;

namespace QuickClip.Recording;

internal static partial class CaptureEngine
{
    // A versioned structural description, NOT a qualification or a new
    // recording mode. There is no production start path for this plan.
    [StructLayout(LayoutKind.Sequential, Pack = 8)]
    internal struct IsolatedAudioSourceV1
    {
        public uint Kind, Track, Pid, Reserved;
        public long Started;
    }

    [StructLayout(LayoutKind.Sequential, Pack = 8)]
    internal struct IsolatedAudioPlanV1
    {
        public uint Size, Version;
        public long Graph, Generation, TreeRevision;
        public uint Flags, Reserved;
        public IsolatedAudioSourceV1 Desktop, Application;
    }

    internal readonly record struct ObservedAudioRoot(uint Pid, long Started);

    // The root incarnation and tree revision must originate in the same
    // future trusted admission observation, not a later PID lookup.
    // Reject the historical planner's additive/subtractive/overlapping
    // routes. Only one exact tree + its complement can be described by V1.
    // Even this shape needs independent whole-tree and self-playback proof.
    internal static IsolatedAudioPlanV1? DescribeIsolatedAudioPlan(
        AudioRouting.Plan route, ObservedAudioRoot root, long graph, long generation,
        long treeRevision, bool endpointMode, int microphoneCount)
    {
        if (endpointMode || microphoneCount != 0 ||
            graph <= 0 || generation <= 0 || treeRevision <= 0 ||
            root.Pid is 0 or 4 || root.Started <= 0 || route.Exclude != root.Pid ||
            route.Desktop.Count != 0 || route.Subtract.Count != 0 || route.Missing.Count != 0)
            return null;
        bool chatOnly = route.Chat.Count == 1 && route.Chat[0] == root.Pid && route.Music.Count == 0;
        bool musicOnly = route.Music.Count == 1 && route.Music[0] == root.Pid && route.Chat.Count == 0;
        if (!chatOnly && !musicOnly) return null;
        return new IsolatedAudioPlanV1
        {
            Size = (uint)Marshal.SizeOf<IsolatedAudioPlanV1>(), Version = 1,
            Graph = graph, Generation = generation, TreeRevision = treeRevision,
            Desktop = new() { Kind = 1, Track = 0, Pid = root.Pid, Started = root.Started },
            Application = new() { Kind = 0, Track = 1, Pid = root.Pid, Started = root.Started },
        };
    }

    // Non-activating native compatibility check. A missing or older DLL
    // fails closed. A positive answer only means V1 structural validity.
    internal static bool ValidateIsolatedAudioPlan(IsolatedAudioPlanV1 plan)
    {
        if (!IsAvailable) return false;
        try
        {
            Initialize();
            return qc_validate_isolated_audio_plan_v1(ref plan, (uint)Marshal.SizeOf<IsolatedAudioPlanV1>()) == 1;
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException)
        {
            return false;
        }
    }

    [DllImport(Dll)]
    private static extern int qc_validate_isolated_audio_plan_v1(ref IsolatedAudioPlanV1 plan, uint length);
}
