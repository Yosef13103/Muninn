using Muninn.Recording;
using Muninn.Recording.Voice;

namespace Muninn.Shell;

internal sealed partial class AppHost
{
    private VoiceLab? _voiceLab;
    internal VoiceLab VoiceLab => _voiceLab ??= new(
        Path.Combine(AppProfile.LocalDirectory, "Voice"),
        () => RecorderCommandsAllowed && AppProfile.IsPersonal && !AppSettings.Current.LoadFailed,
        trigger => Recorder.Instance.CreateVoiceClipping(trigger),
        Recorder.Instance.AttachVoiceClipping);
}
