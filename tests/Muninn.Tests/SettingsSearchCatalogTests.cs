using System.Globalization;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Muninn.NativeUi;

namespace Muninn.Tests;

// The Settings search catalog follows the shared catalog rules (stable keys, whole sentences, contiguous placeholders,
// plural families) and covers every stable setting target with a name, a hint and per-language synonyms.
[Collection("UiText culture")]
public sealed class SettingsSearchCatalogTests
{
    [Fact]
    public void Typing_in_a_warm_catalog_does_not_rebuild_all_synonyms_per_key()
    {
        string[] queries = ["b", "ba", "ban", "banner", "clip", "lag", "capture method", "invalid argument"];
        foreach (var query in queries)
            NativeSettingsView.FindSettingIds(query);

        long start = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 10; i++)
            foreach (var query in queries)
                NativeSettingsView.FindSettingIds(query);
        long bytes = GC.GetAllocatedBytesForCurrentThread() - start;

        // Include result lists and query normalization. Rebuilding the English catalog used over 150 KiB per key.
        Assert.InRange(bytes / (10 * queries.Length), 0L, 32 * 1024L);
    }

    private static string RepoRoot()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir != null; dir = dir.Parent)
            if (File.Exists(Path.Combine(dir.FullName, "Muninn.slnx"))) return dir.FullName;
        throw new InvalidOperationException("Muninn.slnx not found.");
    }

    private static string Catalog => Path.Combine(RepoRoot(), "src", "Muninn", "NativeUi", "SettingsSearch.resx");
    private static Dictionary<string, string> Read(string file) =>
        XDocument.Load(file).Root!.Elements("data")
            .ToDictionary(e => (string)e.Attribute("name")!, e => (string?)e.Element("value") ?? "", StringComparer.Ordinal);
    private static readonly Regex Placeholder = new(@"\{(\d+)(?:[:,][^}]*)?\}", RegexOptions.Compiled);
    private static readonly Regex KeyShape = new(@"^[a-z][a-z0-9]*(\.[a-z][a-z0-9]*)+$", RegexOptions.Compiled);
    private static string TargetKey(string id, string part) => "settings.target." + id.Replace("-", "") + "." + part;

    [Fact]
    public void Keys_are_unique_well_formed_and_placeholders_contiguous()
    {
        var names = XDocument.Load(Catalog).Root!.Elements("data").Select(e => (string)e.Attribute("name")!).ToArray();
        Assert.Equal(names.Length, names.Distinct(StringComparer.Ordinal).Count());
        Assert.All(names, n => Assert.Matches(KeyShape, n));
        var catalog = Read(Catalog);
        foreach (var (key, text) in catalog)
        {
            var slots = Placeholder.Matches(text).Select(m => int.Parse(m.Groups[1].Value)).Distinct().Order().ToArray();
            Assert.True(slots.SequenceEqual(Enumerable.Range(0, slots.Length)), key + ": placeholders must be {0}..{n}");
            if (key.EndsWith(".one")) Assert.True(catalog.ContainsKey(key[..^4] + ".other"), key + ": needs .other");
        }
    }

    [Fact]
    public void Every_stable_target_has_a_name_hint_and_synonyms_and_nothing_is_orphaned()
    {
        var catalog = Read(Catalog);
        var used = new HashSet<string>(StringComparer.Ordinal);
        foreach (var id in NativeSettingsView.SettingIds)
            foreach (var part in new[] { "label", "hint", "aliases" })
            {
                var key = TargetKey(id, part);
                Assert.True(catalog.TryGetValue(key, out var value) && value.Trim().Length > 0, key + " is missing");
                used.Add(key);
            }
        var use = new Regex(@"SettingsSearchText\.(Get|Format|Plural|List)\(\s*""([^""]+)""", RegexOptions.Compiled);
        foreach (var file in Directory.EnumerateFiles(Path.Combine(RepoRoot(), "src", "Muninn"), "*.cs", SearchOption.AllDirectories)
                     .Where(f => !f.Contains(Path.DirectorySeparatorChar + "obj" + Path.DirectorySeparatorChar)))
            foreach (Match m in use.Matches(File.ReadAllText(file)))
            {
                var key = m.Groups[2].Value;
                if (m.Groups[1].Value == "Plural")
                {
                    Assert.True(catalog.ContainsKey(key + ".other"), key + ".other is missing");
                    used.UnionWith(new[] { key + ".one", key + ".other" });
                }
                else
                {
                    Assert.True(catalog.ContainsKey(key), key + " is not in the catalog");
                    used.Add(key);
                }
            }
        Assert.Empty(catalog.Keys.Where(k => !used.Contains(k)));
    }

    [Fact]
    public void Translations_keep_keys_and_placeholders_and_unknown_cultures_fall_back_to_english()
    {
        var english = Read(Catalog);
        foreach (var file in Directory.EnumerateFiles(Path.GetDirectoryName(Catalog)!, "SettingsSearch.*.resx"))
            Assert.Empty(Read(file).Keys.Except(english.Keys));
        var before = UiText.Culture;
        try
        {
            UiText.Culture = CultureInfo.GetCultureInfo("de-DE");
            Assert.Equal(english["settings.target.recording.encoder.label"], SettingsSearchText.Get("settings.target.recording.encoder.label"));
            Assert.Equal("1.234 settings", SettingsSearchText.Plural("settings.search.summary", 1234));
            Assert.Equal("no.such.key", SettingsSearchText.Get("no.such.key"));
            Assert.Empty(SettingsSearchText.List("no.such.key"));
        }
        finally { UiText.Culture = before; }
    }
}
