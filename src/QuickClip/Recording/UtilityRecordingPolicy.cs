using System.Text.Json;
using System.Text.Json.Serialization;
using QuickClip.Discovery;

namespace QuickClip.Recording;

internal enum UtilityCondition { WhileVisible, ForegroundOnly }
internal sealed record UtilityRule(Guid Id, string Name, string Executable, bool Enabled, UtilityCondition Condition)
{
    internal static UtilityRule Discord { get; } = new(Guid.Empty, "Discord", "", true, UtilityCondition.WhileVisible);
    public override string ToString() => Id == Guid.Empty ? "Discord (companion policy)" :
        $"{Name} - {(Enabled ? Condition == UtilityCondition.WhileVisible ? "While visible" : "Foreground only" : "Disabled")}";
}

internal sealed record UtilityTarget(UtilityRule Rule, WindowOwner Owner, CaptureDisplay Display);

// One bounded cooldown per configured rule, not per transient HWND. A second
// failing application must not erase the first application's retry deadline.
// Recorder serializes all access under its gate and clears on rule changes.
internal sealed class UtilityRetryCooldown(Func<long>? now = null)
{
    private readonly Func<long> _now = now ?? (() => Environment.TickCount64);
    private readonly Dictionary<Guid, long> _retryAfter = new();
    internal const long DelayMs = 5000;

    internal bool Allows(UtilityTarget target)
    {
        if (!_retryAfter.TryGetValue(target.Rule.Id, out long deadline)) return true;
        if (_now() < deadline) return false;
        _retryAfter.Remove(target.Rule.Id);
        return true;
    }

    internal void MarkFailed(UtilityTarget target) => _retryAfter[target.Rule.Id] = _now() + DelayMs;
    internal void Clear() => _retryAfter.Clear();
}

internal static class UtilityRecordingPolicy
{
    internal const int MaxRules = 32;

    internal static UtilityRule? Normalize(UtilityRule? rule)
    {
        if (rule == null) return null;
        if (rule.Id == Guid.Empty) return rule == UtilityRule.Discord ? rule : null;
        var path = CatalogPaths.LocalPath(rule.Executable);
        if (path == null || !CatalogPaths.IsExecutable(path) || CatalogPaths.IsProtectedExecutable(path) ||
            CatalogPaths.IsDiscordProcess(path) ||
            Path.GetFileNameWithoutExtension(path).Equals("Muninn", StringComparison.OrdinalIgnoreCase) ||
            string.IsNullOrWhiteSpace(rule.Name) || rule.Name.Length > 64 || rule.Name.Any(char.IsControl) ||
            !Enum.IsDefined(rule.Condition)) return null;
        return rule with { Name = rule.Name.Trim(), Executable = path };
    }

    internal static UtilityRule[] Get(AppSettings settings)
    {
        var rows = new List<UtilityRule>();
        var ids = new HashSet<Guid>();
        var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var raw in (settings.UtilityRecordingRules ?? []).Take(MaxRules))
        {
            var rule = Normalize(raw);
            if (rule == null || ids.Contains(rule.Id) || (rule.Id != Guid.Empty && !paths.Add(rule.Executable))) continue;
            ids.Add(rule.Id); rows.Add(rule);
        }
        if (!ids.Contains(Guid.Empty)) rows.Insert(0, UtilityRule.Discord);
        return rows.Take(MaxRules).ToArray();
    }

    internal static bool TryUpdate(AppSettings settings, IReadOnlyList<UtilityRule> expected,
        IReadOnlyList<UtilityRule> requested, Func<AppSettings,bool> save)
    {
        if (!Get(settings).SequenceEqual(expected) || requested.Count is < 1 or > MaxRules) return false;
        var rows = requested.Select(Normalize).ToArray();
        if (rows.Any(r => r == null) || rows.Count(r => r!.Id == Guid.Empty) != 1 ||
            rows.Select(r => r!.Id).Distinct().Count() != rows.Length ||
            rows.Where(r => r!.Id != Guid.Empty).Select(r => r!.Executable).Distinct(StringComparer.OrdinalIgnoreCase).Count() != rows.Length - 1) return false;
        var before = settings.UtilityRecordingRules;
        settings.UtilityRecordingRules = rows.Select(r => r!).ToArray();
        try { if (save(settings)) return true; }
        catch { settings.UtilityRecordingRules = before; throw; }
        settings.UtilityRecordingRules = before;
        return false;
    }

    internal static bool CanUse(CatalogMatchKind kind) =>
        kind is CatalogMatchKind.Unknown or CatalogMatchKind.Application or CatalogMatchKind.Companion or CatalogMatchKind.Launcher;

    internal static bool BeforeDiscord(IReadOnlyList<UtilityRule> rules, UtilityTarget? utility)
    {
        if (utility == null) return false;
        foreach (var rule in rules)
        {
            if (rule.Id == Guid.Empty) return false;
            if (rule.Id == utility.Rule.Id) return true;
        }
        return false;
    }

    internal static UtilityTarget? Select(IReadOnlyList<UtilityRule> rules, bool master, bool higherPriority, bool windowSupported,
        IReadOnlyList<PassiveGameWindow> windows, WindowOwner? retained, Func<WindowOwner,bool> current,
        Func<WindowOwner,bool> foreground, Func<string,bool,CatalogMatch> match,
        Func<WindowOwner,CaptureDisplay?> display, Func<UtilityTarget,bool>? retryAllowed = null)
    {
        if (!master || higherPriority || !windowSupported) return null;
        foreach (var rule in rules)
        {
            if (rule.Id == Guid.Empty || !rule.Enabled) continue;
            foreach (var window in windows.Where(w => w.ClientArea > 0 &&
                StringComparer.OrdinalIgnoreCase.Equals(w.Executable, rule.Executable))
                .OrderByDescending(w => w.Owner == retained).ThenByDescending(w => w.ClientArea)
                .ThenBy(w => w.Owner.ProcessId).ThenBy(w => w.Owner.Handle.ToInt64()))
            {
                if (!current(window.Owner)) continue;
                bool front = foreground(window.Owner);
                if (rule.Condition == UtilityCondition.ForegroundOnly && !front ||
                    !CanUse(match(window.Executable,front).Kind) || display(window.Owner) is not { } targetDisplay) continue;
                var target = new UtilityTarget(rule,window.Owner,targetDisplay);
                if (retryAllowed == null || retryAllowed(target)) return target;
            }
        }
        return null;
    }

    internal sealed class ListConverter : JsonConverter<UtilityRule[]>
    {
        public ListConverter() { }
        public override UtilityRule[] Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
        {
            using var document = JsonDocument.ParseValue(ref reader);
            if (document.RootElement.ValueKind != JsonValueKind.Array) return [];
            var rows = new List<UtilityRule>();
            foreach (var entry in document.RootElement.EnumerateArray().Take(MaxRules))
            {
                try
                {
                    if (entry.ValueKind == JsonValueKind.Object &&
                        entry.TryGetProperty("Id",out _) && entry.TryGetProperty("Name",out _) &&
                        entry.TryGetProperty("Executable",out _) && entry.TryGetProperty("Enabled",out _) &&
                        entry.TryGetProperty("Condition",out _) &&
                        Normalize(entry.Deserialize<UtilityRule>(options)) is { } rule) rows.Add(rule);
                }
                catch (JsonException) { }
            }
            return rows.ToArray();
        }
        public override void Write(Utf8JsonWriter writer, UtilityRule[] value, JsonSerializerOptions options)
        {
            writer.WriteStartArray();
            foreach (var row in value.Take(MaxRules)) JsonSerializer.Serialize(writer,row,options);
            writer.WriteEndArray();
        }
    }
}
