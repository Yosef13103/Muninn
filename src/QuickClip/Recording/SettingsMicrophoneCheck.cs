using static QuickClip.Recording.CaptureEngine;

namespace QuickClip.Recording;

// One explicit, ephemeral sample. The real backend and deterministic tests
// share this ownership/lifetime logic. No settings mutation or file output.
internal sealed class SettingsMicrophoneCheck(
    Func<bool> admitted,
    Func<string, (int Result, long Token)> start,
    Func<long, NativeAudioSignal?> read,
    Func<long, short[], int> sample,
    Func<long, bool> finish,
    Action<long> stop,
    Func<byte[], CancellationToken, bool> play,
    Func<long>? clock = null)
{
    private readonly Func<long> now = clock ?? (() => Environment.TickCount64);
    private long token, startedAt;
    private string? endpoint;
    private short[]? pcm;
    private CancellationTokenSource? playbackCancel;
    private Task<bool>? playback;
    private bool finishing, cancelled;
    internal bool Testing => token != 0;
    internal bool Playing => playback != null;
    internal bool CanFinish => Testing && !finishing;
    internal bool Busy => Testing || Playing;
    internal string Status { get; private set; } = "Choose a microphone to test.";
    internal double Level { get; private set; }
    internal bool CanStart(string? id) => !Busy && admitted() && !string.IsNullOrWhiteSpace(id) && id.Length < 512;

    internal bool Start(string? id)
    {
        if (!CanStart(id)) return false;
        // Allocate before admission so an allocation failure cannot strand a token.
        var buffer = new short[MicrophoneSampleCapacity];
        try
        {
            var result = start(id!);
            if (result.Result < 0 || result.Token == 0)
            {
                Status = result.Result == unchecked((int)0x800700AA)
                    ? "Recorder or another microphone test is busy."
                    : "Microphone test could not start.";
                if (result.Token != 0) stop(result.Token);
                return false;
            }
            token = result.Token;
            pcm = buffer;
            endpoint = id;
            startedAt = now();
            finishing = cancelled = false;
            Status = "Opening microphone...";
            Level = 0;
            if (!admitted()) { Cancel("Test stopped; recording or permission changed."); return false; }
            return true;
        }
        catch (Exception ex)
        {
            Log.Failure(DiagnosticCategory.Capture, "Settings microphone test start failed", ex);
            Cancel("Microphone test could not start.");
            return false;
        }
        finally { if (pcm != buffer) Array.Clear(buffer); }
    }

    // Only fresh streaming PCM can drive a nonzero meter. The native diagnostic
    // status still distinguishes no packets, silence, and actual endpoint failure.
    internal static bool MatchesExact(NativeAudioSignal signal, string id) =>
        signal.Flow == EndpointFlow.Microphone &&
        signal.ActualFlow == (int)EndpointFlow.Microphone &&
        StringComparer.OrdinalIgnoreCase.Equals(signal.ResolvedId, id) &&
        (string.IsNullOrEmpty(signal.SelectedId) || StringComparer.OrdinalIgnoreCase.Equals(signal.SelectedId, id));

    internal static double Meter(NativeAudioSignal signal) =>
        signal is { Stage: EndpointStage.Streaming, HResult: >= 0, MillisecondsSincePacket: >= 0 and <= 500 }
            ? MicrophoneSignal.MeterValue(signal.RecentPeak) : 0;

    internal void Finish()
    {
        if (!Testing || finishing) return;
        try
        {
            if (!finish(token)) { Cancel("No playable microphone sample."); return; }
            finishing = true;
            Status = "Finishing microphone sample...";
        }
        catch (Exception ex)
        {
            Log.Failure(DiagnosticCategory.Capture, "Settings microphone test finish failed", ex);
            Cancel("Microphone test could not finish.");
        }
    }

    internal void Tick(string? selected)
    {
        if (Busy && (!admitted() || !StringComparer.OrdinalIgnoreCase.Equals(endpoint, selected)))
            Cancel("Test stopped; microphone or recording permission changed.");
        if (playback is { IsCompleted: true } completed)
        {
            try
            {
                bool ok = completed.GetAwaiter().GetResult();
                if (!cancelled) Status = ok ? "Microphone sample played." : "Could not play the microphone sample.";
            }
            catch (Exception ex)
            {
                Log.Failure(DiagnosticCategory.Capture, "Settings microphone playback failed", ex);
                if (!cancelled) Status = "Could not play the microphone sample.";
            }
            finally
            {
                playback = null;
                // The playback worker disposes its own cancellation source.
                playbackCancel = null;
                endpoint = null;
            }
        }
        if (!Testing) return;
        try
        {
            long elapsed = now() - startedAt;
            if (elapsed >= 12000) { Cancel("Microphone test timed out."); return; }
            if (read(token) is not { } signal) { Cancel("Microphone test ended or was superseded."); return; }
            if (signal.HResult < 0) { Cancel(MicrophoneSignal.Describe(signal)); return; }
            if (signal.Stage is EndpointStage.Streaming or EndpointStage.Complete)
            {
                if (!MatchesExact(signal, endpoint!)) { Cancel("Microphone identity changed; sample discarded."); return; }
                Level = Meter(signal);
            }
            if (signal.Stage != EndpointStage.Complete)
            {
                if (elapsed >= MicrophoneSampleDurationMs) Finish();
                if (!finishing && Testing) Status = "Testing: " + MicrophoneSignal.Describe(signal);
                return;
            }

            int count = sample(token, pcm!);
            if (count == 0) return; // native worker has not published completion yet
            if (count < 0 || count > pcm!.Length || count % 2 != 0)
            { Cancel("No playable microphone sample."); return; }

            byte[] wave = MicrophoneSampleWave.Encode(pcm.AsSpan(0, count));
            try
            {
                ReleaseSample();
                if (!admitted()) { Status = "Test stopped; recording permission changed."; return; }
                var cancellation = new CancellationTokenSource();
                playbackCancel = cancellation;
                cancelled = false;
                Status = "Playing microphone sample...";
                var ownedWave = wave;
                playback = Task.Run(() =>
                {
                    try { return !cancellation.IsCancellationRequested && play(ownedWave, cancellation.Token); }
                    finally { Array.Clear(ownedWave); lock (cancellation) cancellation.Dispose(); }
                });
                wave = null!; // worker owns the original array
            }
            finally { if (wave != null) Array.Clear(wave); }
        }
        catch (Exception ex)
        {
            Log.Failure(DiagnosticCategory.Capture, "Settings microphone sample failed", ex);
            Cancel("Microphone sample unavailable.");
        }
    }

    internal void Cancel(string message = "Microphone test stopped.")
    {
        cancelled = true;
        if (playbackCancel != null)
        {
            try { lock (playbackCancel) playbackCancel.Cancel(); }
            catch (ObjectDisposedException) { }
        }
        ReleaseSample();
        if (playback == null) endpoint = null;
        Status = message;
    }

    private void ReleaseSample()
    {
        long owned = token;
        token = 0;
        try { if (owned != 0) stop(owned); }
        catch (Exception ex) { Log.Failure(DiagnosticCategory.Capture, "Settings microphone test cleanup failed", ex); }
        finally
        {
            if (pcm != null) Array.Clear(pcm);
            pcm = null;
            finishing = false;
            Level = 0;
        }
    }
}
