using Muninn.Shell;
using System.Runtime.InteropServices;
using System.Text.Json.Serialization;

namespace Muninn.Recording;

internal sealed record MixerRule(string Key, string Name, string Channel, int Volume = 100);
internal sealed record MixerApp(string Key, string Name, bool Background);

// These are classifications within an explicitly authorized all-app route.
// A name is never an authorization to attach in selected-app mode.
internal sealed record MixerConfig(bool Enabled = false, MixerRule[]? Rules = null,
    int Game = 100, int Chat = 100, int Media = 100, int Aux = 100)
{
    private static readonly string[] Groups = ["Game", "Chat", "Media", "Aux"];
    public bool Equals(MixerConfig? other) => ReferenceEquals(this,other) || other != null &&
        Enabled == other.Enabled && Game == other.Game && Chat == other.Chat && Media == other.Media &&
        Aux == other.Aux && (Rules ?? []).SequenceEqual(other.Rules ?? []);
    public override int GetHashCode() => HashCode.Combine(Enabled, Game, Chat, Media, Aux, Rules?.Length ?? 0);

    private static bool Gain(int n) => n is >= 0 and <= 150;
    [JsonIgnore]
    internal bool Valid => Gain(Game) && Gain(Chat) && Gain(Media) && Gain(Aux) &&
        (Rules == null || (Rules.Length <= 512 && Rules.All(r => r != null &&
            r.Key is {Length: >0 and <=260} && r.Key == KeyFor(r.Key) && !r.Key.Any(char.IsControl) &&
            r.Name is {Length: >0 and <=260} && r.Name.Trim().Length is >0 and <=240 && !r.Name.Any(char.IsControl) &&
            (Groups.Contains(r.Channel) || r.Channel is "Off" or "Solo") && Gain(r.Volume)) &&
            Rules.Select(r=>r.Key).Distinct().Count() == Rules.Length && Rules.Count(r=>r.Channel=="Solo") <= 3));

    internal static string KeyFor(string exe) => exe.ToLowerInvariant();
    internal static bool Helper(string key) => key is "applicationframehost" or "textinputhost" or "shellexperiencehost"
        or "startmenuexperiencehost" or "searchhost" or "runtimebroker" or "systemsettings" or "steamwebhelper"
        or "powertoys.quickaccess" or "video.ui" or "explorer" or "dwm" or "ctfmon" or "svchost";

    // Discovery only. A tray app can own no windows and have no session until it plays a sound.
    private static readonly HashSet<string> KnownApps = new(
        ChatApps.Executables.Concat(MusicApps.Executables).Concat([
            "steam", "epicgameslauncher", "battle.net", "riotclientservices", "eadesktop",
            "chrome", "msedge", "firefox", "brave", "opera", "vivaldi", "vlc", "obs64", "spotifast"
        ]), StringComparer.OrdinalIgnoreCase);

    internal static bool Prominent(AppAudioCandidate app) =>
        !Helper(KeyFor(app.Process.Name)) && (app.HasWindow || app.HasSession || KnownApps.Contains(app.Process.Name));

    internal static string Friendly(string name) => KeyFor(name) switch
    {
        "chrome"=>"Google Chrome", "msedge"=>"Microsoft Edge", "firefox"=>"Mozilla Firefox",
        "epicgameslauncher"=>"Epic Games Launcher", "battle.net"=>"Battle.net", "riotclientservices"=>"Riot Client",
        "eadesktop"=>"EA app", "spotifast"=>"Spotifast", "vlc"=>"VLC media player", "ms-teams" or "teams"=>"Microsoft Teams",
        "discordptb"=>"Discord PTB", "discordcanary"=>"Discord Canary", "applemusic"=>"Apple Music",
        "discord"=>"Discord", "spotify"=>"Spotify", "steam"=>"Steam", "brave"=>"Brave", "obs64"=>"OBS Studio",
        "applicationframehost"=>"Windows app host", "textinputhost"=>"Windows text input",
        "shellexperiencehost"=>"Windows shell", "startmenuexperiencehost"=>"Start menu",
        "searchhost"=>"Windows Search", "runtimebroker"=>"Windows app permissions",
        "systemsettings"=>"Windows Settings", "steamwebhelper"=>"Steam web content",
        "powertoys.quickaccess"=>"PowerToys Quick Access", "video.ui"=>"Movies & TV",
        "explorer"=>"File Explorer", "snippingtool"=>"Snipping Tool", "windowsterminal"=>"Windows Terminal",
        "dwm"=>"Desktop Window Manager", "ctfmon"=>"Windows language bar", "svchost"=>"Windows services",
        _=>name
    };

    internal static MixerApp[] Catalog(IEnumerable<AppAudioCandidate> candidates) =>
        candidates.Where(c=>c.Process.IsValid).GroupBy(c=>KeyFor(c.Process.Name))
            .Select(g=>new MixerApp(g.Key,Friendly(g.First().Process.Name),!g.Any(Prominent)))
            .OrderBy(a=>a.Background).ThenBy(a=>a.Name,StringComparer.CurrentCultureIgnoreCase).ToArray();

    internal (string Key,string Title)[] Layout()
    {
        if (!Valid) return [];
        var rules = Rules ?? [];
        var layout = Groups.Where(c=>c=="Game" || rules.Any(r=>r.Channel==c))
            .Select(c=>(Key:c,Title:c)).ToList();
        var used = new HashSet<string>(layout.Select(t=>t.Title),StringComparer.OrdinalIgnoreCase)
            { "Microphone", Muninn.Media.ExportBuilder.LegacyFullMixTitle, Muninn.Media.ExportBuilder.MuninnFullMixTitle };
        foreach (var solo in rules.Where(r=>r.Channel=="Solo").OrderBy(r=>r.Key,StringComparer.Ordinal))
        {
            string title = solo.Name.Trim();
            for(int i=2; !used.Add(title); i++) title = $"{solo.Name.Trim()} ({i})";
            layout.Add(("solo:"+solo.Key,title));
        }
        return layout.ToArray();
    }

    internal CaptureEngine.MixerSource[] Resolve(IReadOnlyList<ProcessScan.Entry> tree, IEnumerable<AppAudioProcess> sessions, (string Key,string Title)[]? outputs = null)
    {
        if (!Enabled || !Valid) return [];
        var layout = outputs ?? Layout();
        var rules = (Rules ?? []).ToDictionary(r=>r.Key);
        var parents = tree.ToDictionary(p=>p.Pid);
        var roots = sessions.Where(p=>p.IsValid && parents.TryGetValue((uint)p.Pid,out var entry) &&
            KeyFor(Path.GetFileNameWithoutExtension(entry.ExeName))==KeyFor(p.Name)).ToDictionary(p=>(uint)p.Pid);
        // A loopback stream includes descendants. Block a parent that would
        // absorb Muninn or another routed app. Keep eligible child sessions.
        var blocked = Ancestors((uint)Environment.ProcessId).ToHashSet();
        foreach (var child in tree)
        {
            string key = KeyFor(Path.GetFileNameWithoutExtension(child.ExeName));
            if (!rules.ContainsKey(key) && !roots.ContainsKey(child.Pid)) continue;
            foreach (uint ancestor in Ancestors(child.Pid))
                if (roots.TryGetValue(ancestor, out var parent) && KeyFor(parent.Name)!=key)
                    blocked.Add(ancestor);
        }
        var result = new List<CaptureEngine.MixerSource>();
        foreach (var (pid,app) in roots)
        {
            var key = KeyFor(app.Name);
            var rule = rules.GetValueOrDefault(key);
            var channel = rule?.Channel ?? "Game";
            if (channel=="Off") continue;
            int group = channel switch {"Game"=>Game,"Chat"=>Chat,"Media"=>Media,"Aux"=>Aux,_=>100};
            int gain = group * (rule?.Volume ?? 100);
            if (gain == 0) continue;
            if (blocked.Contains(pid) || Ancestors(pid).Any(a=>a==Environment.ProcessId ||
                (roots.ContainsKey(a) && !blocked.Contains(a)))) continue;
            int track = Array.FindIndex(layout,t=>t.Key==(channel=="Solo" ? "solo:"+key : channel));
            // A live file cannot grow new streams. Never send a missing role
            // to a different track (including Game) while its output is pending.
            if (track >= 0) result.Add(new(track,app.Pid,app.Started,gain));
        }
        return result.ToArray();

        IEnumerable<uint> Ancestors(uint pid)
        {
            for(int depth=0;depth<128 && parents.TryGetValue(pid,out var p) && p.ParentPid>4;depth++)
                yield return pid=p.ParentPid;
        }
    }

    internal CaptureEngine.MixerSource[] Discover((string Key,string Title)[]? outputs)
    {
        var sessions = CoreAudio.SessionProcessIds();
        using var self = System.Diagnostics.Process.GetCurrentProcess();
        int session = self.SessionId;
        return Resolve(ProcessScan.Snapshot(), sessions.Where(id=>id>4 && id!=Environment.ProcessId)
            .Select(id=>AppAudioProcess.Read((int)id,session)).OfType<AppAudioProcess>(), outputs);
    }
}

internal static partial class CaptureEngine
{
    [StructLayout(LayoutKind.Sequential)]
    internal readonly record struct MixerSource(int Track, int Pid, long Started, int Gain);
    [DllImport(Dll, ExactSpelling=true, CharSet=CharSet.Unicode)]
    private static extern long qc_prepare_mixer_v1(string titles);
    [DllImport(Dll, ExactSpelling=true)]
    private static extern int qc_update_mixer_v1(long id, MixerSource[] sources, int count, int size);

    private static long mixerId;
    private static AppSourceV1[] PrepareMixer(MixerConfig mixer)
    {
        long id = qc_prepare_mixer_v1(string.Join("\n",mixer.Layout().Select(t=>t.Title)));
        if(id<=0) return [];
        Interlocked.Exchange(ref mixerId,id);
        return [new(uint.MaxValue,0,id)];
    }

    internal static void ClearMixer()
    {
        if (qc_update_mixer_v1(Interlocked.Read(ref mixerId), [], 0, Marshal.SizeOf<MixerSource>()) != 1)
            throw new InvalidOperationException("Could not clear mixer sources.");
    }

    internal static void RefreshMixer(MixerConfig mixer, (string Key,string Title)[]? outputs = null)
    {
        long id = Interlocked.Read(ref mixerId);
        var sources = mixer.Discover(outputs);
        if (qc_update_mixer_v1(id,sources,sources.Length,Marshal.SizeOf<MixerSource>())!=1)
            throw new InvalidOperationException("Application mixer route unavailable.");
    }
}
