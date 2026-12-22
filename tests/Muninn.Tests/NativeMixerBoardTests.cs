using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Xml.Linq;
using Muninn.NativeUi;
using Muninn.Recording;
using M = Muninn.NativeUi.MixerBoardModel;
using TextBox = System.Windows.Controls.TextBox;
using ToggleButton = System.Windows.Controls.Primitives.ToggleButton;

namespace Muninn.Tests;

// The app mixer writes immutable configs: new apps record in Game at 100 %, saved rules survive while apps are absent,
// at most three apps get their own track, levels stay 0–150 and level edits never rebuild the board.
[Collection("UiText culture")]
public sealed class NativeMixerBoardTests
{
    private static MixerApp App(string key, string name, bool background = false) => new(key, name, background);

    [Fact]
    public void Merge_lists_unique_apps_defaults_new_ones_to_game_and_keeps_absent_rules()
    {
        var config = new MixerConfig(Rules: [new("discord", "Discord", "Chat", 80), new("obs64", "OBS Studio", "Off")]);
        var rows = M.Merge(config,
        [
            App("chrome", "Google Chrome"), App("CHROME", "Duplicate", true), App("discord", "Discord"),
            App(" ", "Blank key"), App("svc", "Updater", true),
        ]);

        Assert.Equal(["discord", "chrome", "svc", "obs64"], rows.Select(r => r.Key));
        var chrome = rows.Single(r => r.Key == "chrome");
        Assert.Equal(("Google Chrome", "Game", 100, false, true, false),
            (chrome.Name, chrome.Channel, chrome.Volume, chrome.Background, chrome.Present, chrome.Ruled));
        var discord = rows.Single(r => r.Key == "discord");
        Assert.Equal(("Chat", 80, true, true), (discord.Channel, discord.Volume, discord.Present, discord.Ruled));
        var obs = rows.Single(r => r.Key == "obs64");
        Assert.Equal(("OBS Studio", "Off", false, true), (obs.Name, obs.Channel, obs.Present, obs.Ruled));
        Assert.True(rows.Single(r => r.Key == "svc").Background);
    }

    [Fact]
    public void Normalize_dedupes_keys_uses_exact_channels_clamps_levels_and_caps_solo()
    {
        var config = new MixerConfig(Rules:
        [
            new("a", "A", "chat", 200), new("A", "Duplicate", "Game"), new("b", "", "Weird", -5),
            new("s1", "1", "Solo"), new("s2", "2", "Solo"), new("s3", "3", "Solo"), new("s4", "4", "Solo"),
        ], Game: 500, Aux: -1);

        var normal = M.Normalize(config);

        Assert.Equal(["a", "b", "s1", "s2", "s3", "s4"], normal.Rules!.Select(r => r.Key));
        Assert.Equal(new MixerRule("a", "A", "Chat", 150), normal.Rules![0]);
        Assert.Equal(new MixerRule("b", "b", "Game", 0), normal.Rules![1]);
        Assert.Equal("Game", normal.Rules![5].Channel);
        Assert.Equal(3, M.SoloCount(normal));
        Assert.Equal((150, 100, 100, 0), (normal.Game, normal.Chat, normal.Media, normal.Aux));
        Assert.Equal(7, config.Rules!.Length);
    }

    [Fact]
    public void Move_keeps_levels_returns_same_instance_for_no_ops_and_allows_three_solo_tracks()
    {
        var config = new MixerConfig(Rules: [new("s1", "1", "Solo"), new("s2", "2", "Solo"), new("c", "C", "Chat", 70)]);

        var moved = M.Move(config, "c", "C", "Solo");
        Assert.NotSame(config, moved);
        Assert.Equal(new MixerRule("c", "C", "Solo", 70), moved.Rules!.Single(r => r.Key == "c"));
        Assert.Equal("Chat", config.Rules![2].Channel);

        Assert.False(M.CanMove(moved, "x", "Solo"));
        Assert.True(M.CanMove(moved, "c", "Solo"));
        Assert.Same(moved, M.Move(moved, "x", "X", "Solo"));
        Assert.Same(moved, M.Move(moved, "c", "C", "Solo"));
        Assert.Same(config, M.Move(config, "new", "New", "Game"));

        var off = M.Move(moved, "new", "New App", "Off");
        Assert.Equal(new MixerRule("new", "New App", "Off", 100), off.Rules!.Single(r => r.Key == "new"));

        var freed = M.Move(moved, "S1", "1", "Media");
        Assert.True(M.CanMove(freed, "x", "Solo"));
        Assert.Equal("Media", freed.Rules!.Single(r => r.Key == "s1").Channel);
    }

    [Fact]
    public void Levels_are_recording_gain_from_zero_to_150_and_forget_drops_the_rule()
    {
        var config = new MixerConfig();
        Assert.Same(config, M.SetLevel(config, "a", "A", 100));

        var louder = M.SetLevel(config, "a", "A", 999);
        Assert.Equal(new MixerRule("a", "A", "Game", 150), Assert.Single(louder.Rules!));
        Assert.Same(louder, M.SetLevel(louder, "a", "A", 150));

        var chat = M.SetGroup(louder, "Chat", -20);
        Assert.Equal(0, chat.Chat);
        Assert.Same(chat, M.SetGroup(chat, "Chat", 0));
        Assert.Same(chat, M.SetGroup(chat, "Solo", 50));
        Assert.Equal((100, 100), (config.Game, config.Chat));

        var forgot = M.Forget(chat, "A");
        Assert.Empty(forgot.Rules!);
        Assert.Same(forgot, M.Forget(forgot, "a"));
    }

    [Fact]
    public void Background_apps_are_hidden_until_revealed_searched_or_configured()
    {
        var row = new M.MixerRow("svc", "Updater", "Game", 100, true, true, false);
        Assert.False(M.Visible(row, "", false));
        Assert.True(M.Visible(row, "", true));
        Assert.True(M.Visible(row, "upd", false));
        Assert.True(M.Visible(row, "SVC", false));
        Assert.True(M.Visible(row with { Ruled = true }, "", false));
        Assert.False(M.Visible(row, "zzz", true));
    }

    private static string RepoRoot()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir != null; dir = dir.Parent)
            if (File.Exists(Path.Combine(dir.FullName, "Muninn.slnx"))) return dir.FullName;
        throw new InvalidOperationException("Muninn.slnx not found.");
    }

    [Fact]
    public void Catalog_has_every_used_key_no_orphans_and_contiguous_placeholders()
    {
        string folder = Path.Combine(RepoRoot(), "src", "Muninn", "NativeUi");
        var catalog = XDocument.Load(Path.Combine(folder, "MixerStrings.resx")).Root!.Elements("data")
            .ToDictionary(e => (string)e.Attribute("name")!, e => (string?)e.Element("value") ?? "", StringComparer.Ordinal);
        var used = new HashSet<string>(M.Channels.Select(c => "mixer.channel." + c.ToLowerInvariant()), StringComparer.Ordinal) { "mixer.level.value" };
        var call = new Regex(@"MixerText\.(Get|Format|Plural)\(\s*""([^""]+)""");
        foreach (var file in Directory.EnumerateFiles(folder, "NativeSettingsView.Mixer*.cs"))
            foreach (Match m in call.Matches(File.ReadAllText(file)))
            {
                if (m.Groups[1].Value == "Plural") { used.Add(m.Groups[2].Value + ".one"); used.Add(m.Groups[2].Value + ".other"); }
                else used.Add(m.Groups[2].Value);
            }

        Assert.Empty(used.Where(k => !catalog.ContainsKey(k)));
        Assert.Empty(catalog.Keys.Where(k => !used.Contains(k)));
        var slot = new Regex(@"\{(\d+)\}");
        foreach (var (key, text) in catalog)
        {
            var slots = slot.Matches(text).Select(m => int.Parse(m.Groups[1].Value)).Distinct().Order().ToArray();
            Assert.True(slots.SequenceEqual(Enumerable.Range(0, slots.Length)), key);
        }
        Assert.NotEqual("mixer.title", MixerText.Get("mixer.title"));
        Assert.Equal("missing.key", MixerText.Get("missing.key"));
    }

    private static IEnumerable<DependencyObject> Walk(DependencyObject root)
    {
        yield return root;
        foreach (var child in LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>())
            foreach (var descendant in Walk(child)) yield return descendant;
    }

    private static T Find<T>(DependencyObject root, string id) where T : DependencyObject =>
        Walk(root).OfType<T>().Single(e => AutomationProperties.GetAutomationId(e) == id);

    private static Task Sta(Action action)
    {
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try { action(); done.SetResult(); }
            catch (Exception ex) { done.SetException(ex); }
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return done.Task.WaitAsync(TimeSpan.FromSeconds(40));
    }

    private static NativeSettingsView View()
    {
        var model = new NativeSettingsModel("Dark", false, 1, "Watch", 60, [30, 60], "Separate", ["Separate"]);
        return new NativeSettingsView(model, _ => {}, _ => {}, _ => {}, _ => {}, _ => {}, _ => {});
    }

    [Fact]
    public Task Board_opts_in_lists_once_filters_in_place_and_commits_levels_without_rebuilding() => Sta(() =>
    {
        var current = new MixerConfig(Rules: [new("discord", "Discord", "Chat")]);
        var writes = new List<MixerConfig>();
        int lists = 0;
        var root = View().MixerBoard(() => current, c => { current = c; writes.Add(c); }, () =>
        {
            lists++;
            return Task.FromResult<IReadOnlyList<MixerApp>>([App("game", "Game App"), App("discord", "Discord"), App("svc", "Updater", true)]);
        });
        var board = (FrameworkElement)Find<StackPanel>(root, "MixerGroups").Parent;
        Assert.Equal(Visibility.Collapsed, board.Visibility);
        Assert.Equal(0, lists);

        Find<ToggleButton>(root, "MixerEnabled").IsChecked = true;
        Assert.True(current.Enabled);
        Assert.Equal(1, lists);
        Assert.Equal(Visibility.Visible, board.Visibility);

        var game = Find<Border>(root, "MixerApp:game");
        var svc = Find<Border>(root, "MixerApp:svc");
        Assert.Contains(game, Walk(Find<Border>(root, "MixerGroup:Game")));
        Assert.Contains(Find<Border>(root, "MixerApp:discord"), Walk(Find<Border>(root, "MixerGroup:Chat")));
        Assert.Equal(Visibility.Visible, game.Visibility);
        Assert.Equal(Visibility.Collapsed, svc.Visibility);
        Assert.Null(svc.Child);

        var reveal = Find<ToggleButton>(root, "MixerBackground");
        reveal.IsChecked = true;
        Assert.Equal(Visibility.Visible, svc.Visibility);
        var revealed = Find<Slider>(svc, "MixerAppLevel:svc");
        reveal.IsChecked = false;
        var search = Find<TextBox>(root, "MixerSearch");
        search.Text = "upd";
        Assert.Same(revealed, Find<Slider>(svc, "MixerAppLevel:svc"));
        Assert.Equal((Visibility.Visible, Visibility.Collapsed), (svc.Visibility, game.Visibility));
        search.Text = "";
        Assert.Equal(Visibility.Visible, game.Visibility);

        int before = writes.Count;
        Find<Slider>(root, "MixerAppLevel:game").Value = 130;
        Assert.Equal(before + 1, writes.Count);
        Assert.Equal(new MixerRule("game", "Game App", "Game", 130), current.Rules!.Single(r => r.Key == "game"));
        Assert.Same(game, Find<Border>(root, "MixerApp:game"));

        Find<Slider>(root, "MixerGroupLevel:Chat").Value = 60;
        Assert.Equal(60, current.Chat);
        Assert.Same(game, Find<Border>(root, "MixerApp:game"));

        Find<ToggleButton>(root, "MixerEnabled").IsChecked = false;
        Assert.False(current.Enabled);
        Assert.Equal(Visibility.Collapsed, board.Visibility);
        Assert.Equal(1, lists);
    });
}
