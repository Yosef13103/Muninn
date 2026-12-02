namespace QuickClip.Recording;

internal sealed partial class Recorder
{
    // This diagnostic must not arm replay, replace a graph or modify routing.
    // Native StartMicTest also holds its own engine lock and refuses a live graph.
    internal (int Result, long Token) StartSettingsMicrophoneSample(string endpointId, Func<bool> hostAdmitted)
    {
        const int Busy = unchecked((int)0x800700AA);
        const int Denied = unchecked((int)0x80070005);
        if (!Monitor.TryEnter(_gate)) return (Busy, 0);
        try
        {
            if (!hostAdmitted() || !AppProfile.IsPersonal || AppSettings.SaveDisabled ||
                AppSettings.Current.RecordingEnabled || IsRunning || !CaptureEngine.IsAvailable ||
                string.IsNullOrWhiteSpace(endpointId) || endpointId.Length >= 512)
                return (Denied, 0);
            int result = CaptureEngine.StartMicrophoneSample(endpointId, out long token);
            return (result, token);
        }
        finally { Monitor.Exit(_gate); }
    }
}
