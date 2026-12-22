using System.Runtime.InteropServices;

namespace Muninn.Recording;

// Explicit, open-ended recording sink of the native engine (ABI v1). It tees the already-encoded, already-authorized
// packets of ONE capture epoch to a Matroska file. It never starts capture and never widens it.
internal static partial class CaptureEngine
{
    /// <summary>Mirrors <c>QcRecordingStatus</c>. Values of <see cref="Phase"/> and <see cref="Reason"/> are the native enums.</summary>
    [StructLayout(LayoutKind.Sequential)]
    internal struct FullRecordingNativeStatus
    {
        public int Phase, Reason, Error, Streams;
        public long Id, Session, Source;
        public long VideoPackets, AudioPackets;
        public long BytesWritten, DurationUs;
        public long QueuedBytes, PeakQueuedBytes, QueueLimitBytes;
        public long MillisecondsSinceWrite;
        public long StartedUtcUs;
        public int Width, Height, FpsNumerator, FpsDenominator;
        public long AudioLeadUs, AudioLagUs;
    }

    internal static bool IsFullRecordingAvailable => IsAvailable;

    internal static string? StartFullRecording(string path, ReplayPosition epoch, long queueLimitBytes, string title, out long id)
    {
        var error = new char[1024];
        id = 0;
        return qc_recording_start_v1(path, epoch.Session, epoch.Source, queueLimitBytes, title, out id, error, error.Length) != 0
            ? null : new string(error).TrimEnd('\0') is { Length: > 0 } text ? text : "The recording could not start.";
    }

    internal static FullRecordingNativeStatus? ReadFullRecording() =>
        qc_recording_status_v1(out var status) != 0 ? status : null;

    internal static (FullRecordingNativeStatus? Status, string? Error) StopFullRecording()
    {
        var error = new char[1024];
        int ok = qc_recording_stop_v1(out var status, error, error.Length);
        var text = new string(error).TrimEnd('\0');
        return (status.Id != 0 ? status : null, ok != 0 ? null : text.Length > 0 ? text : null);
    }

    internal static void ClearFullRecording() => qc_recording_clear_v1();

    [DllImport(Dll, CharSet = CharSet.Unicode)]
    private static extern int qc_recording_start_v1(string path, long session, long source, long queueLimitBytes, string? title,
        out long id, [Out] char[] error, int errorLength);
    [DllImport(Dll)] private static extern int qc_recording_status_v1(out FullRecordingNativeStatus status);
    [DllImport(Dll, CharSet = CharSet.Unicode)]
    private static extern int qc_recording_stop_v1(out FullRecordingNativeStatus status, [Out] char[] error, int errorLength);
    [DllImport(Dll)] private static extern int qc_recording_clear_v1();
}

/// <summary>What the service needs from the native layer. The production adapter forwards to the engine; tests substitute a fixture.</summary>
internal interface IFullRecordingBackend
{
    bool Available { get; }
    /// <summary>Session and source of the running, authorized capture epoch, or null when none exists.</summary>
    CaptureEngine.ReplayPosition? CurrentEpoch();
    /// <summary>Null on success, otherwise the refusal text. Never starts capture.</summary>
    string? Start(string finalPath, CaptureEngine.ReplayPosition epoch, long queueLimitBytes, string title, out long id);
    CaptureEngine.FullRecordingNativeStatus? Status();
    /// <summary>Blocking user stop: audio tail, trailer, verification, rename.</summary>
    (CaptureEngine.FullRecordingNativeStatus? Status, string? Error) Stop();
    void Clear();
}

internal sealed class NativeFullRecordingBackend : IFullRecordingBackend
{
    public bool Available => CaptureEngine.IsFullRecordingAvailable;
    public CaptureEngine.ReplayPosition? CurrentEpoch() => CaptureEngine.GetReplayEpochPosition(out _);
    public string? Start(string finalPath, CaptureEngine.ReplayPosition epoch, long queueLimitBytes, string title, out long id) =>
        CaptureEngine.StartFullRecording(finalPath, epoch, queueLimitBytes, title, out id);
    public CaptureEngine.FullRecordingNativeStatus? Status() => CaptureEngine.ReadFullRecording();
    public (CaptureEngine.FullRecordingNativeStatus? Status, string? Error) Stop() => CaptureEngine.StopFullRecording();
    public void Clear() => CaptureEngine.ClearFullRecording();
}
