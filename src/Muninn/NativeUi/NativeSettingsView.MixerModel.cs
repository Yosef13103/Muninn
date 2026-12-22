using Muninn.Recording;

namespace Muninn.NativeUi;

/// <summary>
/// Pure, immutable rules for the Settings app mixer. Every edit returns a new <see cref="MixerConfig"/>, or the same
/// instance when nothing changed, so the board writes only real changes. Levels are recording gain (0–150 %), never OS
/// volume. Apps without a rule record in <see cref="DefaultChannel"/> at 100 %.
/// </summary>
internal static class MixerBoardModel
{
    internal const int MinLevel = 0, MaxLevel = 150, DefaultLevel = 100, MaxSolo = 3, MaxRules = 512, MaxName = 240;
    internal const string Game = "Game", Chat = "Chat", Media = "Media", Aux = "Aux", Solo = "Solo", Off = "Off";
    internal const string DefaultChannel = Game;

    /// <summary>Display order. Exact channel names as persisted.</summary>
    internal static readonly string[] Channels = [Game, Chat, Media, Aux, Solo, Off];

    /// <summary>Channels mixed into a shared track with a group level.</summary>
    internal static readonly string[] Groups = [Game, Chat, Media, Aux];

    internal sealed record MixerRow(string Key, string Name, string Channel, int Volume, bool Background, bool Present, bool Ruled);

    private static readonly StringComparer Keys = StringComparer.OrdinalIgnoreCase;

    internal static int Clamp(int level) => Math.Clamp(level, MinLevel, MaxLevel);

    /// <summary>Exact channel name; unknown or missing values fall back to the default group.</summary>
    internal static string Channel(string? value) =>
        Channels.FirstOrDefault(c => string.Equals(c, value?.Trim(), StringComparison.OrdinalIgnoreCase)) ?? DefaultChannel;

    internal static bool IsGroup(string channel) => Array.IndexOf(Groups, channel) >= 0;

    // Matches MixerConfig.Valid: names are trimmed, printable and at most MaxName characters.
    private static string Display(string? name, string key)
    {
        string clean = new string((name ?? "").Where(c => !char.IsControl(c)).ToArray()).Trim();
        if (clean.Length == 0) clean = new string(key.Where(c => !char.IsControl(c)).ToArray()).Trim();
        return clean.Length <= MaxName ? clean : clean[..MaxName].TrimEnd();
    }

    private static string Key(string key) => MixerConfig.KeyFor(key);

    /// <summary>
    /// Valid rules: one per lowercase key (first wins), exact channels, clamped levels, at most <see cref="MaxSolo"/> Solo
    /// and <see cref="MaxRules"/> rules.
    /// </summary>
    internal static List<MixerRule> Rules(MixerConfig config)
    {
        var result = new List<MixerRule>();
        var seen = new HashSet<string>(Keys);
        int solo = 0;
        foreach (var rule in config.Rules ?? [])
        {
            if (result.Count == MaxRules) break;
            if (rule is null || string.IsNullOrWhiteSpace(rule.Key) || rule.Key.Any(char.IsControl)) continue;
            string key = Key(rule.Key);
            if (!seen.Add(key)) continue;
            string channel = Channel(rule.Channel);
            if (channel == Solo && ++solo > MaxSolo) channel = DefaultChannel;
            result.Add(new MixerRule(key, Display(rule.Name, key), channel, Clamp(rule.Volume)));
        }
        return result;
    }

    internal static MixerConfig Normalize(MixerConfig config) => config with
    {
        Rules = [.. Rules(config)],
        Game = Clamp(config.Game), Chat = Clamp(config.Chat), Media = Clamp(config.Media), Aux = Clamp(config.Aux),
    };

    /// <summary>One entry per key. A key is background only when every instance is.</summary>
    internal static MixerApp[] Unique(IEnumerable<MixerApp>? apps) =>
    [
        .. (apps ?? []).Where(a => a is not null && !string.IsNullOrWhiteSpace(a.Key))
            .GroupBy(a => a.Key, Keys)
            .Select(g => new MixerApp(Key(g.Key),
                Display(g.Select(a => a.Name).FirstOrDefault(n => !string.IsNullOrWhiteSpace(n)), g.Key),
                g.All(a => a.Background)))
    ];

    /// <summary>Listed apps with their rule or the default, plus saved rules for apps that are not running.</summary>
    internal static MixerRow[] Merge(MixerConfig config, IEnumerable<MixerApp>? apps)
    {
        var rules = Rules(config);
        var byKey = rules.ToDictionary(r => r.Key, Keys);
        var rows = new List<MixerRow>();
        var present = new HashSet<string>(Keys);
        foreach (var app in Unique(apps))
        {
            present.Add(app.Key);
            byKey.TryGetValue(app.Key, out var rule);
            rows.Add(new MixerRow(app.Key, app.Name, rule?.Channel ?? DefaultChannel, rule?.Volume ?? DefaultLevel,
                app.Background, true, rule != null));
        }
        foreach (var rule in rules.Where(r => !present.Contains(r.Key)))
            rows.Add(new MixerRow(rule.Key, rule.Name, rule.Channel, rule.Volume, false, false, true));
        return
        [
            .. rows.OrderBy(r => r.Present ? r.Background ? 1 : 0 : 2)
                .ThenBy(r => r.Name, StringComparer.CurrentCultureIgnoreCase).ThenBy(r => r.Key, Keys)
        ];
    }

    internal static string CurrentChannel(MixerConfig config, string key) =>
        Rules(config).FirstOrDefault(r => Keys.Equals(r.Key, key))?.Channel ?? DefaultChannel;

    internal static int SoloCount(MixerConfig config) => Rules(config).Count(r => r.Channel == Solo);

    internal static bool CanMove(MixerConfig config, string key, string channel) =>
        Channel(channel) != Solo || CurrentChannel(config, key) == Solo || SoloCount(config) < MaxSolo;

    /// <summary>Moves an app, keeping its level. Returns <paramref name="config"/> unchanged when already there or Solo is full.</summary>
    internal static MixerConfig Move(MixerConfig config, string key, string name, string channel)
    {
        channel = Channel(channel);
        var rules = Rules(config);
        int index = rules.FindIndex(r => Keys.Equals(r.Key, key));
        string current = index >= 0 ? rules[index].Channel : DefaultChannel;
        if (current == channel || channel == Solo && rules.Count(r => r.Channel == Solo) >= MaxSolo ||
            index < 0 && rules.Count >= MaxRules) return config;
        var moved = new MixerRule(Key(key), Display(name, key), channel,
            index >= 0 ? rules[index].Volume : DefaultLevel);
        if (index >= 0) rules[index] = moved; else rules.Add(moved);
        return Normalize(config) with { Rules = [.. rules] };
    }

    /// <summary>Sets one app's recording level. An app without a rule gets one in its current (default) group.</summary>
    internal static MixerConfig SetLevel(MixerConfig config, string key, string name, int level)
    {
        level = Clamp(level);
        var rules = Rules(config);
        int index = rules.FindIndex(r => Keys.Equals(r.Key, key));
        if (index >= 0 ? rules[index].Volume == level : level == DefaultLevel || rules.Count >= MaxRules) return config;
        if (index >= 0) rules[index] = rules[index] with { Volume = level };
        else rules.Add(new MixerRule(Key(key), Display(name, key), DefaultChannel, level));
        return Normalize(config) with { Rules = [.. rules] };
    }

    internal static int GroupLevel(MixerConfig config, string channel) => Clamp(channel switch
    {
        Game => config.Game, Chat => config.Chat, Media => config.Media, Aux => config.Aux, _ => DefaultLevel,
    });

    internal static MixerConfig SetGroup(MixerConfig config, string channel, int level)
    {
        level = Clamp(level);
        if (!IsGroup(channel) || GroupLevel(config, channel) == level) return config;
        var next = Normalize(config);
        return channel switch
        {
            Game => next with { Game = level },
            Chat => next with { Chat = level },
            Media => next with { Media = level },
            _ => next with { Aux = level },
        };
    }

    /// <summary>Drops a saved rule. The app, if it plays again, returns to the default group.</summary>
    internal static MixerConfig Forget(MixerConfig config, string key)
    {
        var rules = Rules(config);
        return rules.RemoveAll(r => Keys.Equals(r.Key, key)) == 0 ? config : Normalize(config) with { Rules = [.. rules] };
    }

    internal static bool Matches(MixerRow row, string query) =>
        query.Length == 0 || row.Name.Contains(query, StringComparison.CurrentCultureIgnoreCase) ||
        row.Key.Contains(query, StringComparison.OrdinalIgnoreCase);

    /// <summary>Background apps stay hidden unless revealed, searched for, or deliberately configured.</summary>
    internal static bool Visible(MixerRow row, string query, bool showBackground) =>
        Matches(row, query) && (query.Length > 0 || showBackground || !row.Background || row.Ruled);
}
