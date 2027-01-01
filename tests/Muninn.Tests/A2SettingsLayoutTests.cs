using System.Collections;
using System.Globalization;
using System.Resources;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using Muninn.NativeUi;
using Muninn.Recording;
using Muninn.Themes;
using Button = System.Windows.Controls.Button;
using RadioButton = System.Windows.Controls.RadioButton;
using TextBox = System.Windows.Controls.TextBox;

namespace Muninn.Tests;

// The A2 rule: a category shows its settings; only technical tuning waits behind one "Advanced" chevron, and it comes out
// by itself when it was changed, when it is searched, or when it needs attention.
[Collection("Exclusive routing settings file")]
public sealed class A2SettingsLayoutTests
{
    private const string Mix = "Mixenabledtracksintooneaudiostream";

    private static IEnumerable<DependencyObject> Walk(DependencyObject root)
    {
        yield return root;
        foreach (var child in LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>())
            foreach (var element in Walk(child)) yield return element;
    }

    private static T Find<T>(DependencyObject root, string id) where T : DependencyObject =>
        Walk(root).OfType<T>().Single(e => AutomationProperties.GetAutomationId(e) == id);

    // The view is never put in a window here, so IsVisible is always false. Visibility along the tree is what the filter sets.
    private static bool Shown(DependencyObject element)
    {
        for (DependencyObject? node = element; node != null; node = LogicalTreeHelper.GetParent(node))
            if (node is UIElement { Visibility: not Visibility.Visible }) return false;
        return true;
    }

    private static bool Shown(DependencyObject root, string id) => Shown(Find<FrameworkElement>(root, id));

    private static int Chips(DependencyObject root, string key) =>
        Walk(root).OfType<TextBlock>().Count(t => t.Text == SettingsLayoutText.Get(key) && Shown(t));

    private static void Open(DependencyObject view, string category)
    {
        var item = Find<RadioButton>(view, "SettingsCategory:" + category);
        item.IsChecked = false;
        item.IsChecked = true;
    }

    private static NativeSettingsView View(Action? games = null)
    {
        var model = new NativeSettingsModel("Dark", false, 1, "Watch", 60, [30, 60], "Separate", ["Separate"]);
        var view = new NativeSettingsView(model, _ => {}, _ => {}, _ => {}, _ => {}, _ => {}, _ => {}, games);
        foreach (string file in new[] { "Design", "EditorControls", "SettingsControls" })
            view.Resources.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri($"/Muninn;component/NativeUi/{file}.xaml", UriKind.Relative) });
        var document = new ThemeDocument("Dark", ThemePalette.Get(ThemeResources.ThemeChoiceFrom("Dark")));
        var legacy = new ResourceDictionary();
        new ThemeResources().ApplyPreview(legacy, document, false);
        view.Resources.MergedDictionaries.Add(legacy);
        foreach (var (key, brush) in NativeThemePreferences.BrushesFor(document)) view.Resources[key] = brush;
        return view;
    }

    // Session-only: saves stay disabled, technical values start at their defaults and are put back.
    private static Task WithDefaults(Action<AppSettings> test)
    {
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try
            {
                Assert.True(AppSettings.SaveDisabled);
                Assert.False(NativeWindow.LiveRecorderAllowed);
                var settings = AppSettings.Current;
                var defaults = new AppSettings();
                var before = (settings.RecordEncoder, settings.NvencPreset, settings.LinkMinimizedTimeoutToReplay, settings.NativeExportMixAudio);
                try
                {
                    (settings.RecordEncoder, settings.NvencPreset, settings.LinkMinimizedTimeoutToReplay, settings.NativeExportMixAudio) =
                        (defaults.RecordEncoder, defaults.NvencPreset, defaults.LinkMinimizedTimeoutToReplay, defaults.NativeExportMixAudio);
                    test(settings);
                }
                finally
                {
                    (settings.RecordEncoder, settings.NvencPreset, settings.LinkMinimizedTimeoutToReplay, settings.NativeExportMixAudio) = before;
                }
                done.SetResult();
            }
            catch (Exception ex) { done.SetException(ex); }
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return done.Task.WaitAsync(TimeSpan.FromSeconds(60));
    }

    [Theory]
    [InlineData("recording", "SettingsAdvanced:recording", "LinkMinimizedTimeoutToReplay", "Timeout matches clip length")]
    [InlineData("quality", "AdvancedEncodingExpansion", "NVENCpreset", "NVENC speed")]
    [InlineData("sharing", "SettingsAdvanced:sharing", Mix, "Mix audio into one track")]
    [InlineData("diagnostics", "SettingsAdvanced:diagnostics", "DiagnosticsStatus:Protocol", "Protocol")]
    public Task Technical_rows_wait_behind_a_chevron_that_names_them(string category, string chevron, string control, string row) =>
        WithDefaults(_ =>
    {
        var view = View();
        Open(view, category);
        var toggle = Find<ToggleButton>(view, chevron);
        Assert.True(Shown(toggle));
        Assert.False(toggle.IsChecked);
        Assert.False(Shown(view, control));
        Assert.Contains(row, AutomationProperties.GetHelpText(toggle));
        Assert.Equal(SettingsLayoutText.Get("layout.advanced.closed"), AutomationProperties.GetItemStatus(toggle));

        toggle.IsChecked = true;
        Assert.True(Shown(view, control));
        Assert.Equal(SettingsLayoutText.Get("layout.advanced.open"), AutomationProperties.GetItemStatus(toggle));
        Assert.Equal(0, Chips(view, "layout.chip.changed"));

        toggle.IsChecked = false;
        Assert.False(Shown(view, control));
    });

    [Fact]
    public Task Essentials_keeps_one_live_control_per_setting_and_remembers_the_full_category() => WithDefaults(settings =>
    {
        var view = View();
        Assert.Equal("essentials", view.RememberLocation().Category);
        foreach (var id in new[] { "SettingsEssentials", "Instantreplay", "CliplengthSlider", "CheckRecommendedQuality",
            "SummaryOpenCapture", "SummaryOpenAudio", "HotkeyAssign:SaveClip" })
            Assert.True(Shown(view, id), id);
        Assert.False(Shown(view, "Cliplength"));
        Assert.False(Shown(view, "HotkeyAssign:ToggleMaster"));
        var slider = Find<Slider>(view, "CliplengthSlider");
        slider.Value = Array.IndexOf(RecordingPresets.BufferSteps, 120);
        Open(view, "recording");
        Assert.Same(slider, Find<Slider>(view, "CliplengthSlider"));
        Assert.True(Shown(slider));
        Assert.Equal(120, settings.BufferSeconds);
        Assert.Equal("recording", view.RememberLocation().Category);
        Open(view, "all");
        Assert.False(Shown(view, "SummaryOpenAudio"));
        Assert.False(Shown(view, "SettingsEssentials"));
        var search = Find<TextBox>(view, "SettingsSearch");
        search.Text = "Capture & displays";
        Assert.True(Shown(view, "Capturecursor"));
        search.Text = "Storage & library";
        Assert.True(Shown(view, "MeasureStorage"));
        search.Text = "Audio";
        Assert.False(Shown(view, "SummaryOpenAudio"));
        Assert.True(Shown(view, "AudioRouteChoice:Simple"));
    });

    [Theory]
    [InlineData("recording", "CliplengthSlider")]
    [InlineData("recording", "SuspendMinimizedGames")]
    [InlineData("recording", "OpenDiscordRecordingSettings")]
    [InlineData("capture", "Capturecursor")]
    [InlineData("hotkeys", "HotkeyAssign:SaveClip")]
    [InlineData("storage", "CombinedOriginalRetention")]
    [InlineData("storage", "ClipStorageLimitGB")]
    [InlineData("sharing", "Motionblurwhensharing")]
    [InlineData("general", "Autoplayeditorclips")]
    [InlineData("appearance", "Denselayout")]
    public Task Everyday_settings_never_wait_behind_advanced(string category, string control) => WithDefaults(_ =>
    {
        var view = View();
        Open(view, category);
        Assert.True(Shown(view, control));
    });

    [Fact]
    public Task Only_categories_with_technical_tuning_have_a_chevron() => WithDefaults(_ =>
    {
        var view = View();
        var chevrons = Walk(view).OfType<ToggleButton>().Select(AutomationProperties.GetAutomationId)
            .Where(id => id == "AdvancedEncodingExpansion" || id.StartsWith("SettingsAdvanced:", StringComparison.Ordinal));
        // Storage's technical rows need the live recorder, so this preview has none there.
        Assert.Equal(new[] { "AdvancedEncodingExpansion", "SettingsAdvanced:appearance", "SettingsAdvanced:capture", "SettingsAdvanced:diagnostics", "SettingsAdvanced:recording", "SettingsAdvanced:sharing" },
            chevrons.Order(StringComparer.Ordinal));
    });

    [Fact]
    public Task A_changed_technical_setting_is_shown_and_marked_without_opening_advanced() => WithDefaults(settings =>
    {
        settings.NativeExportMixAudio = false;
        settings.LinkMinimizedTimeoutToReplay = false;
        settings.RecordEncoder = "h264_nvenc";
        var view = View();

        Open(view, "sharing");
        Assert.True(Shown(view, Mix));
        Assert.Equal(1, Chips(view, "layout.chip.changed"));
        Assert.False(Shown(view, "SettingsAdvanced:sharing")); // nothing is left behind it

        Open(view, "recording");
        Assert.True(Shown(view, "LinkMinimizedTimeoutToReplay"));
        Assert.True(Shown(view, "MinimizedGameTimeoutSeconds"));
        Assert.Equal(1, Chips(view, "layout.chip.changed"));

        Open(view, "quality");
        Assert.True(Shown(view, "NVENCpreset"));
        Assert.Equal(1, Chips(view, "layout.chip.changed"));
        Assert.False(Find<ToggleButton>(view, "AdvancedEncodingExpansion").IsChecked);
    });

    [Fact]
    public Task Undoing_a_change_keeps_the_control_in_place_until_the_next_visit() => WithDefaults(settings =>
    {
        settings.NativeExportMixAudio = false;
        var view = View();
        Open(view, "sharing");
        Find<ToggleButton>(view, Mix).IsChecked = true;
        Assert.True(settings.NativeExportMixAudio);
        Assert.True(Shown(view, Mix));
        Assert.Equal(0, Chips(view, "layout.chip.changed"));

        Open(view, "storage");
        Open(view, "sharing");
        Assert.False(Shown(view, Mix));
        Assert.True(Shown(view, "SettingsAdvanced:sharing"));
    });

    [Fact]
    public Task Search_reaches_a_technical_setting_and_leaves_the_category_as_it_was() => WithDefaults(_ =>
    {
        var view = View();
        Open(view, "sharing");
        var search = Find<TextBox>(view, "SettingsSearch");
        search.Text = "Mix enabled tracks";
        Assert.True(Shown(view, Mix));
        Assert.False(Shown(view, "SettingsAdvanced:sharing"));
        search.Text = "";
        Assert.False(Shown(view, Mix));
        Assert.True(Shown(view, "SettingsAdvanced:sharing"));
        Assert.False(Find<ToggleButton>(view, "SettingsAdvanced:sharing").IsChecked);
    });

    [Fact]
    public Task Categories_a_game_can_override_say_so_and_lead_to_games() => WithDefaults(_ =>
    {
        int opened = 0;
        var view = View(() => opened++);
        foreach (string category in new[] { "recording", "quality", "capture", "audio" })
        {
            Open(view, category);
            var link = Find<Button>(view, "SettingsGameOverrides:" + category);
            Assert.True(Shown(link));
            link.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        }
        Assert.Equal(4, opened);
        Open(view, "appearance");
        Assert.DoesNotContain(Walk(view).OfType<Button>(), b => Shown(b) &&
            AutomationProperties.GetAutomationId(b).StartsWith("SettingsGameOverrides:", StringComparison.Ordinal));

        // Without a Games page there is nowhere to go, so there is no note.
        Assert.DoesNotContain(Walk(View()).OfType<Button>(),
            b => AutomationProperties.GetAutomationId(b).StartsWith("SettingsGameOverrides:", StringComparison.Ordinal));
    });

    [Fact]
    public void Layout_strings_resolve_and_keep_contiguous_placeholders()
    {
        var manager = new ResourceManager("Muninn.NativeUi.SettingsLayout", typeof(SettingsLayoutText).Assembly);
        var all = manager.GetResourceSet(CultureInfo.InvariantCulture, createIfNotExists: true, tryParents: false)!
            .Cast<DictionaryEntry>().ToDictionary(e => (string)e.Key, e => (string)e.Value!);
        Assert.NotEmpty(all);
        foreach (var (key, value) in all)
        {
            Assert.False(string.IsNullOrWhiteSpace(value), key);
            var used = Regex.Matches(value, @"\{(\d)\}").Select(m => int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture)).Distinct().Order();
            Assert.Equal(Enumerable.Range(0, used.Count()), used);
        }
        Assert.Equal("missing.key", SettingsLayoutText.Get("missing.key"));
    }
}
