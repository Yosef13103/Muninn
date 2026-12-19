using System.Text.RegularExpressions;

namespace Muninn.Tests;

// Scoped ratchet for hardcoded UI colors in the native shell. Styling must come from semantic tokens
// (DynamicResource / SetResourceReference). Literals remain only in token definitions and in lines that carry an
// explicit "theme-exempt: <reason>" marker (colors over media, user-chosen or content-derived colors, brand art).
// The baseline may only shrink: a file that gains a literal, or a new file that has one, fails here.
public sealed class NativeThemeLiteralGuardTests
{
    private static readonly Regex CodeLiteral = new(
        @"Color\.From(?:Rgb|Argb|ScRgb)\(|\bBrushes\.(?!Transparent\b)\w+|\(Color\)ColorConverter|""#[0-9A-Fa-f]{3,8}""", RegexOptions.Compiled);
    private static readonly Regex XamlLiteral = new(
        @"(?<![\w&])#[0-9A-Fa-f]{6,8}\b|(?:Foreground|Background|Fill|Stroke|BorderBrush|Color)=""(?:White|Black|Red|Green|Blue|Gray|Yellow|Orange|Purple)""", RegexOptions.Compiled);

    private static string RepoRoot()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir != null; dir = dir.Parent)
            if (File.Exists(Path.Combine(dir.FullName, "Muninn.slnx"))) return dir.FullName;
        throw new InvalidOperationException("Muninn.slnx not found above the test output directory.");
    }

    internal static int Count(string file)
    {
        var pattern = file.EndsWith(".xaml", StringComparison.OrdinalIgnoreCase) ? XamlLiteral : CodeLiteral;
        int count = 0;
        foreach (var line in File.ReadLines(file))
        {
            var text = line.TrimStart();
            if (text.StartsWith("//") || text.StartsWith("<!--") || line.Contains("theme-exempt")) continue;
            count += pattern.Matches(line).Count;
        }
        return count;
    }

    private static Dictionary<string, int> Baseline(string root) =>
        File.ReadAllLines(Path.Combine(root, "tests", "Muninn.Tests", "Baselines", "ThemeLiterals.txt"))
            .Where(l => l.Length > 0 && l[0] != '#').Select(l => l.Split('='))
            .ToDictionary(p => p[0], p => int.Parse(p[1]), StringComparer.OrdinalIgnoreCase);

    [Fact]
    public void Native_ui_gains_no_new_hardcoded_color_literals()
    {
        var root = RepoRoot();
        var baseline = Baseline(root);
        var folder = Path.Combine(root, "src", "Muninn", "NativeUi");
        var grew = new List<string>();
        foreach (var file in Directory.EnumerateFiles(folder).Where(f => f.EndsWith(".cs") || f.EndsWith(".xaml")))
        {
            string name = Path.GetFileName(file);
            int now = Count(file), allowed = baseline.GetValueOrDefault(name);
            if (now > allowed) grew.Add($"{name}: {now} literal color(s), baseline {allowed}. Use a semantic token, or mark a deliberate exception with \"theme-exempt: <reason>\".");
        }
        Assert.True(grew.Count == 0, string.Join(Environment.NewLine, grew));
    }

    [Fact]
    public void Baseline_names_only_existing_files_so_it_cannot_hide_a_rename()
    {
        var root = RepoRoot();
        var folder = Path.Combine(root, "src", "Muninn", "NativeUi");
        Assert.All(Baseline(root).Keys, name => Assert.True(File.Exists(Path.Combine(folder, name)), name + " no longer exists; update the baseline."));
    }

    [Fact]
    public void The_guard_counts_literals_and_honours_the_exemption_marker()
    {
        var path = Path.Combine(Path.GetTempPath(), "muninn-literals-" + Guid.NewGuid().ToString("N") + ".cs");
        try
        {
            File.WriteAllText(path, string.Join('\n',
                "var a = Color.FromRgb(1, 2, 3);",
                "var b = \"#FF00AA\";",
                "var c = Brushes.White;",
                "var d = Brushes.Transparent;",
                "var e = Brushes.Black; // theme-exempt: over media",
                "// Brushes.Red in a comment"));
            Assert.Equal(3, Count(path));
        }
        finally { File.Delete(path); }
    }
}
