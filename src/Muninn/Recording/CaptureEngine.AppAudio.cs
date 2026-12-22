using System.Runtime.InteropServices;

namespace Muninn.Recording;

internal static partial class CaptureEngine
{
    [StructLayout(LayoutKind.Sequential)]
    internal readonly record struct AppSourceV1(uint Role, uint Pid, long Started);

    // Process identity, never a display name or a PID on its own, authorizes a tree.
    // The real native start revalidates and retains each process before opening audio.
    internal static AppSourceV1[] AppSources(AppAudioSelection selection)
    {
        if (!selection.Enabled || !selection.IsValid || selection.Mixer is { Enabled:true }) return [];
        var sources = new List<AppSourceV1>(3);
        if (selection.Game is { } game) sources.Add(new(1, (uint)game.Pid, game.Started));
        if (selection.Chat is { } chat) sources.Add(new(2, (uint)chat.Pid, chat.Started));
        if (selection.Music is { } music) sources.Add(new(3, (uint)music.Pid, music.Started));
        return sources.ToArray();
    }

    [DllImport(Dll, ExactSpelling = true)]
    internal static extern long qc_audio_session_v1();

    [DllImport(Dll, ExactSpelling = true)]
    private static extern AudioReplacement qc_replace_audio_v1(long session, AudioInputMode mode,
        [In] EndpointConfig[] endpoints, int count, [In] AppSourceV1[] apps, int appCount);

    internal static AudioReplacement ReplaceAudio(long session, AudioInputMode mode, AudioSourcePlan? plan)
    {
        var tracks = plan?.Endpoints ?? plan?.Mics.Select(m =>
            new EndpointTrack(EndpointFlow.Microphone, m.DeviceId, m.Title)).ToArray() ?? [];
        var endpoints = new EndpointConfig[tracks.Count];
        var apps = mode == AudioInputMode.Selected && plan?.Apps is { } selection ? AppSources(selection) : [];
        try
        {
            for (int i = 0; i < tracks.Count; i++)
            {
                endpoints[i].Flow = (int)tracks[i].Flow;
                endpoints[i].DeviceId = Marshal.StringToHGlobalUni(tracks[i].DeviceId);
                endpoints[i].Title = Marshal.StringToHGlobalUni(tracks[i].Label);
            }
            return qc_replace_audio_v1(session, mode, endpoints, endpoints.Length, apps, apps.Length);
        }
        finally
        {
            foreach (var endpoint in endpoints)
            {
                Marshal.FreeHGlobal(endpoint.DeviceId);
                Marshal.FreeHGlobal(endpoint.Title);
            }
        }
    }

    internal static bool AppAudioCurrent() => qc_app_audio_current_v1() == 1;

    [DllImport(Dll, ExactSpelling = true)]
    private static extern int qc_app_audio_current_v1();

    [DllImport(Dll, CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int qc_start_with_source_apps_v1(ref Config config,
        [In] EndpointConfig[] endpoints, int count, [In] AppSourceV1[] apps, int appCount,
        ref VideoOptions video, string? displayIdentity, in GameWindow game, [Out] char[] error, int errorLength);

    // The same entry point takes a null game for an authorized display.
    [DllImport(Dll, CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int qc_start_with_source_apps_v1(ref Config config,
        [In] EndpointConfig[] endpoints, int count, [In] AppSourceV1[] apps, int appCount,
        ref VideoOptions video, string? displayIdentity, IntPtr game, [Out] char[] error, int errorLength);

    [DllImport(Dll, CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int qc_start_discord_group_apps_v1(ref Config config,
        [In] EndpointConfig[] endpoints, int count, [In] AppSourceV1[] apps, int appCount,
        ref VideoOptions video, [In] GameWindow[] windows, int windowCount, IntPtr main,
        in DiscordConfig composition, [Out] char[] error, int errorLength);

    [DllImport(Dll, CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int qc_start_obs_nt_apps_v1(ref Config config, [In] EndpointConfig[] endpoints,
        int count, [In] AppSourceV1[] apps, int appCount, ref VideoOptions video,
        string displayIdentity, in GameWindow game, SafeHandle capability, [Out] char[] error, int errorLength);

    [DllImport(Dll, CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int qc_start_obs_game_apps_v1(ref Config config,
        [In] EndpointConfig[] endpoints, int count, [In] AppSourceV1[] apps, int appCount,
        ref VideoOptions video, string displayIdentity, in GameWindow game,
        uint texture, SafeHandle host, ulong hostCreated, SafeHandle revoked, IntPtr displays, int displayCount,
        [Out] char[] error, int errorLength);
}
