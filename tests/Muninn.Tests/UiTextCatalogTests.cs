using System.Globalization;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Muninn.NativeUi;

namespace Muninn.Tests;

// The string catalog is the source of truth for migrated UI text: keys are stable and well formed, every key used in
// code exists, placeholders agree between English and any translation, and a missing key or culture degrades to
// English instead of failing.
[Collection("UiText culture")]
public sealed class UiTextCatalogTests
{
    private static string RepoRoot()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir != null; dir = dir.Parent)
            if (File.Exists(Path.Combine(dir.FullName, "Muninn.slnx"))) return dir.FullName;
        throw new InvalidOperationException("Muninn.slnx not found.");
    }

    private static Dictionary<string, string> Read(string file) =>
        XDocument.Load(file).Root!.Elements("data")
            .ToDictionary(e => (string)e.Attribute("name")!, e => (string?)e.Element("value") ?? "", StringComparer.Ordinal);

    private static string Catalog => Path.Combine(RepoRoot(), "src", "Muninn", "NativeUi", "Strings.resx");
    private static readonly Regex Placeholder = new(@"\{(\d+)(?:[:,][^}]*)?\}", RegexOptions.Compiled);
    private static readonly Regex KeyShape = new(@"^[a-z][a-z0-9]*(\.[a-z][a-z0-9]*)+$", RegexOptions.Compiled);

    private static int[] Slots(string text) => Placeholder.Matches(text).Select(m => int.Parse(m.Groups[1].Value)).Distinct().Order().ToArray();

    [Fact]
    public void Catalog_keys_are_unique_stable_and_well_formed()
    {
        var names = XDocument.Load(Catalog).Root!.Elements("data").Select(e => (string)e.Attribute("name")!).ToArray();
        Assert.NotEmpty(names);
        Assert.Equal(names.Length, names.Distinct(StringComparer.Ordinal).Count());
        Assert.All(names, n => Assert.Matches(KeyShape, n));
    }

    [Fact]
    public void Placeholders_are_contiguous_and_every_plural_family_has_an_other_form()
    {
        var catalog = Read(Catalog);
        foreach (var (key, text) in catalog)
        {
            var slots = Slots(text);
            Assert.True(slots.SequenceEqual(Enumerable.Range(0, slots.Length)), $"{key}: placeholders must be {{0}}..{{n}} with no gaps");
            if (key.EndsWith(".one")) Assert.True(catalog.ContainsKey(key[..^4] + ".other"), $"{key}: a plural family needs a .other form");
        }
    }

    [Fact]
    public void Every_key_used_in_code_exists_and_no_catalog_key_is_orphaned()
    {
        var catalog = Read(Catalog);
        var use = new Regex(@"UiText\.(Get|Format|Plural)\(\s*""([^""]+)""", RegexOptions.Compiled);
        var used = new HashSet<string>(StringComparer.Ordinal);
        // Audio choices and Hrimthur results pass keys through conditionals and
        // status methods. Validate each possible literal, including error paths.
        var indirect = new Regex(@"""((?:appaudio|borderlab|border)\.[\w.]+)""");
        var statusKeys = new HashSet<string>(StringComparer.Ordinal);
        foreach (var file in Directory.EnumerateFiles(Path.Combine(RepoRoot(), "src", "Muninn"), "*.cs", SearchOption.AllDirectories)
                     .Where(f => !f.Contains(Path.DirectorySeparatorChar + "obj" + Path.DirectorySeparatorChar) && !f.EndsWith("UiText.cs")))
        {
            var code = File.ReadAllText(file);
            foreach (Match match in indirect.Matches(code))
            {
                string key = match.Groups[1].Value;
                Assert.Contains(key, catalog.Keys);
                statusKeys.Add(key);
            }
            foreach (Match m in use.Matches(code))
            {
                string key = m.Groups[2].Value;
                if (m.Groups[1].Value == "Plural") { Assert.True(catalog.ContainsKey(key + ".other"), key + ".other is missing"); used.Add(key + ".other"); used.Add(key + ".one"); used.Add(key + ".few"); used.Add(key + ".many"); }
                else { used.Add(key); }
                // Keys built at the call site (prefix + variable) are checked by their literal prefix.
                if (!key.EndsWith('.') && m.Groups[1].Value != "Plural") Assert.True(catalog.ContainsKey(key) || catalog.Keys.Any(k => k.StartsWith(key)), key + " is not in the catalog");
            }
        }
        var orphans = catalog.Keys.Where(k => !statusKeys.Contains(k) && !used.Contains(k) && !used.Any(u => u.Length > 0 && k.StartsWith(u))).ToArray();
        // Keys assembled from a literal prefix at the call site ("trash.result.failed." + ...) count as used.
        orphans = orphans.Where(k => !k.StartsWith("trash.result.failed.")).ToArray();
        Assert.True(orphans.Length == 0, "Unused catalog keys: " + string.Join(", ", orphans));
    }

    [Fact]
    public void Translations_keep_the_same_keys_and_placeholders_as_english()
    {
        var english = Read(Catalog);
        foreach (var file in Directory.EnumerateFiles(Path.GetDirectoryName(Catalog)!, "Strings.*.resx"))
        {
            var translated = Read(file);
            Assert.Empty(translated.Keys.Except(english.Keys));
            foreach (var (key, text) in translated)
                Assert.True(Slots(text).SequenceEqual(Slots(english[key])), $"{Path.GetFileName(file)}: {key} changed its placeholders");
        }
    }

    [Fact]
    public void English_resolves_with_fallback_for_unknown_cultures_and_missing_keys_never_throw()
    {
        var before = UiText.Culture;
        try
        {
            foreach (var culture in new[] { "en-US", "fr-FR", "ja-JP", "ar-SA", "" })
            {
                UiText.Culture = CultureInfo.GetCultureInfo(culture);
                Assert.Equal("from the selected clips", UiText.Get("trash.scope.selected"));
            }
            UiText.Culture = CultureInfo.GetCultureInfo("en-US");
            Assert.Equal("no.such.key", UiText.Get("no.such.key"));
            Assert.Equal("no.such.key", UiText.Plural("no.such.key", 3));
        }
        finally { UiText.Culture = before; }
    }

    [Theory]
    [InlineData(0, "0 clips")]
    [InlineData(1, "1 clip")]
    [InlineData(2, "2 clips")]
    [InlineData(1000, "1,000 clips")]
    public void Plurals_select_the_form_and_format_the_count_in_the_current_culture(long count, string expected)
    {
        var before = UiText.Culture;
        try
        {
            UiText.Culture = CultureInfo.GetCultureInfo("en-US");
            Assert.Equal(expected, UiText.Plural("trash.target.clips", count));
        }
        finally { UiText.Culture = before; }
    }

    [Fact]
    public void Plural_categories_follow_the_language()
    {
        Assert.Equal("one", UiText.Category(CultureInfo.GetCultureInfo("en-US"), 1));
        Assert.Equal("other", UiText.Category(CultureInfo.GetCultureInfo("en-US"), 0));
        Assert.Equal("one", UiText.Category(CultureInfo.GetCultureInfo("fr-FR"), 0));   // French treats 0 as singular
        Assert.Equal("other", UiText.Category(CultureInfo.GetCultureInfo("ja-JP"), 1)); // no plural distinction
    }

    [Fact]
    public void Permanent_deletion_names_the_scope_size_and_irreversible_effect_in_english()
    {
        var before = UiText.Culture;
        try
        {
            UiText.Culture = CultureInfo.GetCultureInfo("en-US");
            Assert.Equal("Permanently delete 2 clips (300 bytes) from the selected clips? This skips the Recycle Bin and cannot be undone.",
                UiText.Format("trash.confirm.batch", UiText.Plural("trash.target.clips", 2), UiText.Get("trash.scope.selected"), "300 bytes", ""));
            Assert.Equal("Permanently delete 2 clips (300 bytes) from the 5 shown by the current filters (9 retained in total)? This skips the Recycle Bin and cannot be undone. 3 blocked clips are skipped.",
                UiText.Format("trash.confirm.batch", UiText.Plural("trash.target.clips", 2),
                    UiText.Format("trash.scope.filtered", "5", "9"), "300 bytes", UiText.Plural("trash.skipped", 3)));
            Assert.Equal(" 3 blocked clips are skipped.", UiText.Plural("trash.skipped", 3));
            Assert.Equal("Delete 4 clips permanently", UiText.Plural("trash.confirm.button", 4));
            Assert.Equal("Delete permanently", UiText.Plural("trash.confirm.button", 1));
        }
        finally { UiText.Culture = before; }
    }
}

[CollectionDefinition("UiText culture", DisableParallelization = true)]
public sealed class UiTextCultureCollection { }
