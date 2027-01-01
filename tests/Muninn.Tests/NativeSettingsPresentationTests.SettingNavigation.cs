using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Muninn.NativeUi;
using Muninn.Recording;
using Muninn.Shell;
using Button = System.Windows.Controls.Button;
using KeyEventArgs = System.Windows.Input.KeyEventArgs;
using RadioButton = System.Windows.Controls.RadioButton;
using TextBox = System.Windows.Controls.TextBox;

namespace Muninn.Tests;

// Searchable Settings (Concept A): everyday words resolve to stable setting IDs, ranked exact-first; results separate
// usable matches from unavailable ones; jumping reveals Advanced, waits for layout and focuses a real enabled control
// without invoking it or changing settings.
public sealed partial class NativeSettingsPresentationTests
{
    // The cross-workstream contract: guides, notifications and popovers call OpenSetting with these exact IDs.
    [Fact]
    public void Shared_stable_setting_ids_are_all_published()
    {
        string[] contract =
        [
            "recording.replay", "recording.capture.methods", "recording.capture.displays", "recording.capture.border",
            "recording.encoder", "recording.audio", "recording.hotkeys.save", "library.clips-folder",
            "library.replay-staging", "recording.overlaps", "diagnostics.logs",
        ];
        Assert.All(contract, id => Assert.Contains(id, NativeSettingsView.SettingIds));
        Assert.Equal(NativeSettingsView.SettingIds.Count, NativeSettingsView.SettingIds.Distinct(StringComparer.Ordinal).Count());
        Assert.False(NativeSettingsView.IsKnownSetting("recording.Replay"));
    }

    [Theory]
    [InlineData("keybind", "recording.hotkeys.save")]
    [InlineData("KEYBINDS", "recording.hotkeys.save")]
    [InlineData("yellow-border", "recording.capture.border")]
    [InlineData("where are my clips?", "library.clips-folder")]
    [InlineData("invalid argument", "recording.encoder")]
    [InlineData("Encoder", "recording.encoder")]
    [InlineData("lag", "recording.quality.preset")]
    [InlineData("update", "general.updates")]
    [InlineData("folder", "library.clips-folder")]
    [InlineData("ssd", "library.replay-staging")]
    [InlineData("desktop capture", "recording.capture.displays")]
    [InlineData("desktop recording", "recording.capture.displays")]
    [InlineData("obs", "recording.capture.methods")]
    [InlineData("keyb", "recording.hotkeys.save")]
    public void Everyday_words_rank_the_right_setting_first(string query, string id) =>
        Assert.Equal(id, NativeSettingsView.FindSettingIds(query)[0]);

    [Fact]
    public void Look_alike_settings_stay_distinct_and_ordered()
    {
        // Diagnostics vs encoder: an encoder start failure ranks the encoder first, logs second.
        Assert.Equal(new[] { "recording.encoder", "diagnostics.logs" }, NativeSettingsView.FindSettingIds("invalid argument"));
        // Lag: what the design names first (preset, frame rate), then the encoder.
        Assert.Equal(new[] { "recording.quality.preset", "recording.frame-rate", "recording.encoder" }, NativeSettingsView.FindSettingIds("lag"));
        // Consent vs source: the border never resolves to capture methods, and capture methods never to the border.
        Assert.DoesNotContain("recording.capture.methods", NativeSettingsView.FindSettingIds("yellow border"));
        Assert.DoesNotContain("recording.capture.border", NativeSettingsView.FindSettingIds("capture method"));
        // Final folder vs staging: "where are my clips" is the clip folder only.
        Assert.Equal(new[] { "library.clips-folder" }, NativeSettingsView.FindSettingIds("where are my clips"));
    }

    [Theory]
    [InlineData("")]
    [InlineData("-?")]
    [InlineData("my")]
    [InlineData("microscope")]
    [InlineData("this is not a known setting")]
    public void Nonmatching_queries_do_not_invent_settings(string query) =>
        Assert.Empty(NativeSettingsView.FindSettingIds(query));

    [Theory]
    [InlineData(520)]
    [InlineData(1280)]
    public Task Search_lists_usable_matches_as_keyboard_jumps_and_clearing_restores_layout(int width) => WithSettings(settings =>
    {
        var view = View();
        Arrange(view, width);
        var search = Find<TextBox>(view, "SettingsSearch");
        var before = Snapshot(settings);

        search.Text = "keybind";
        Arrange(view, width);
        var jump = Find<Button>(view, "SettingsJump:recording.hotkeys.save");
        Assert.True(VisibleLayout(jump));
        Assert.True(jump.Focusable && jump.IsEnabled && KeyboardNavigation.GetIsTabStop(jump));
        Assert.True(jump.ActualHeight >= 44);
        Assert.Contains("Save clip shortcut", AutomationProperties.GetName(jump));
        Assert.False(string.IsNullOrWhiteSpace(AutomationProperties.GetHelpText(jump)));
        Assert.True(VisibleLayout(Find<Button>(view, "HotkeyAssign:SaveClip")));

        search.Clear();
        Arrange(view, width);
        Assert.False(VisibleLayout(Find<Border>(view, "SettingsJumpResults")));
        Assert.Equal(before, Snapshot(settings));
    });

    [Fact]
    public Task Unavailable_matches_are_listed_apart_and_search_only_opens_advanced_temporarily() => WithSettings(settings =>
    {
        var view = View();
        Arrange(view, 1280);
        var search = Find<TextBox>(view, "SettingsSearch");
        var advanced = Find<ToggleButton>(view, "AdvancedEncodingExpansion");
        var before = Snapshot(settings);
        Assert.False(advanced.IsChecked);

        // The protected preview cannot probe encoders: the encoder is a known match, but not a usable jump.
        search.Text = "invalid argument";
        Arrange(view, 1280);
        Assert.True(VisibleLayout(Find<TextBlock>(view, "SettingsJumpUnavailable:recording.encoder")));
        Assert.DoesNotContain(Walk(view).OfType<Button>(), b => AutomationProperties.GetAutomationId(b) == "SettingsJump:recording.encoder");
        Assert.True(advanced.IsChecked);

        search.Clear();
        Arrange(view, 1280);
        Assert.False(advanced.IsChecked);

        // A user's own expansion survives a search.
        advanced.IsChecked = true;
        search.Text = "nvenc";
        search.Clear();
        Assert.True(advanced.IsChecked);
        Assert.Equal(before, Snapshot(settings));
    });

    [Fact]
    public Task Search_strings_come_from_the_settings_catalog() => WithSettings(_ =>
    {
        var view = View();
        var search = Find<TextBox>(view, "SettingsSearch");
        Assert.Equal(SettingsSearchText.Get("settings.search.help"), AutomationProperties.GetHelpText(search));
        Assert.Equal("1 setting", SettingsSearchText.Plural("settings.search.summary", 1));
        Assert.Equal("2 settings · 1 not available here", SettingsSearchText.Plural("settings.search.summary.unavailable", 2, 1));
    });

    [OptInFact("MUNINN_TEST_FRONTEND_WINDOWS")]
    public Task Real_window_jump_reveals_advanced_awaits_layout_and_focuses_without_invoking() => NativeOverlayTests.Sta(async () =>
    {
        Assert.True(AppSettings.SaveDisabled);
        Assert.False(NativeWindow.LiveRecorderAllowed);
        var settings = AppSettings.Current;
        var before = Snapshot(settings);
        var binding = RecordingHotkeys.Read(settings, RecordingCommand.SaveClip);
        var view = View();
        var window = new Window
        {
            ShowInTaskbar = false, Width = 900, Height = 650, Left = -16000, Top = -16000,
            WindowStartupLocation = WindowStartupLocation.Manual, Content = view,
        };
        try
        {
            window.Show();
            window.Activate();
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            var search = Find<TextBox>(view, "SettingsSearch");
            var scroller = Find<ScrollViewer>(view, "SettingsContentScroll");
            Assert.Equal(SettingNavigationResult.Unknown, await view.OpenSetting("not-a-setting"));

            // "/" from an ordinary control jumps to search; Enter opens the top match.
            var category = Find<RadioButton>(view, "SettingsCategory:recording");
            if (!category.IsVisible)
            {
                var menu = Find<Button>(view, "SettingsCategories");
                Assert.Equal(SettingsLayoutText.Format("nav.drawer", SettingsLayoutText.Get("nav.essentials")), Assert.IsType<string>(menu.Content));
                Assert.Equal("Settings categories", AutomationProperties.GetName(menu));
                Click(view, "SettingsCategories");
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            }
            Assert.True(category.Focus());
            category.RaiseEvent(new TextCompositionEventArgs(Keyboard.PrimaryDevice, new TextComposition(InputManager.Current, category, "/"))
                { RoutedEvent = UIElement.PreviewTextInputEvent });
            Assert.True(search.IsKeyboardFocusWithin);
            search.Text = "keybind";
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            search.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(search)!, 0, Key.Enter)
                { RoutedEvent = UIElement.PreviewKeyDownEvent });
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            var assign = Find<Button>(view, "HotkeyAssign:SaveClip");
            Assert.Same(assign, Keyboard.FocusedElement);
            Assert.Null(assign.Tag); // focused, not listening for a new shortcut
            Assert.Equal("", search.Text);
            Assert.Equal(binding, RecordingHotkeys.Read(settings, RecordingCommand.SaveClip));
            AssertRingInside(assign, scroller);

            Assert.Equal(SettingNavigationResult.Focused, await view.OpenSetting("recording.capture.border"));
            Assert.Same(Find<Button>(view, "OpenDiscordRecordingSettings"), Keyboard.FocusedElement);
            AssertRingInside((Button)Keyboard.FocusedElement, scroller);

            // A target inside collapsed Advanced: revealed, laid out, then honestly reported as unavailable in the preview.
            var advanced = Find<ToggleButton>(view, "AdvancedEncodingExpansion");
            Assert.False(advanced.IsChecked);
            Assert.Equal(SettingNavigationResult.Unavailable, await view.OpenSetting("recording.encoder"));
            Assert.True(advanced.IsChecked);
            Assert.True(VisibleLayout(Find<TextBlock>(view, "SettingsStatus")));

            // A real enabled control in another category.
            Assert.Equal(SettingNavigationResult.Focused, await view.OpenSetting("recording.replay"));
            var focused = Assert.IsAssignableFrom<FrameworkElement>(Keyboard.FocusedElement);
            Assert.Same(Find<Slider>(view, "CliplengthSlider"), focused);
            Assert.True(focused.IsVisible && focused.IsEnabled);
            AssertRingInside(focused, scroller);
            Assert.False(VisibleLayout(Find<TextBlock>(view, "SettingsStatus")));

            Assert.Equal(SettingNavigationResult.Focused, await view.OpenSetting("recording.audio"));
            var selectedRoute = Assert.IsType<RadioButton>(Keyboard.FocusedElement);
            Assert.StartsWith("AudioRouteChoice:", AutomationProperties.GetAutomationId(selectedRoute));
            Assert.True(selectedRoute.IsChecked);
            AssertRingInside(selectedRoute, scroller);

            // A newer request wins; the older one reports Busy instead of stealing focus later.
            var first = view.OpenSetting("recording.capture.displays");
            var second = view.OpenSetting("recording.hotkeys.save");
            Assert.Equal(SettingNavigationResult.Busy, await first);
            Assert.Equal(SettingNavigationResult.Focused, await second);
            Assert.Same(assign, Keyboard.FocusedElement);
            Assert.Equal(before, Snapshot(settings));
        }
        finally { window.Close(); }
    });

    [Theory]
    [InlineData(1212)]
    [InlineData(740)]
    public Task First_category_ring_fits_viewport(int width) => WithSettings(_ =>
    {
        var view = View();
        Arrange(view, width);
        if (width == 740)
        {
            Click(view, "SettingsCategories");
            Arrange(view, width);
        }
        var first = Find<RadioButton>(view, "SettingsCategory:all");
        Assert.True(VisibleLayout(first));
        DependencyObject? parent = first;
        while (parent != null && parent is not ScrollContentPresenter)
            parent = VisualTreeHelper.GetParent(parent);
        var viewport = Assert.IsType<ScrollContentPresenter>(parent);
        var ring = Bounds(first, viewport);
        ring.Inflate(NativeFocusRing.Reach, NativeFocusRing.Reach);
        Assert.True(new Rect(viewport.RenderSize).Contains(ring), $"Ring {ring} exceeds {viewport.RenderSize}.");
    });

    private static void AssertRingInside(FrameworkElement element, ScrollViewer scroller)
    {
        var bounds = element.TransformToAncestor(scroller).TransformBounds(new Rect(element.RenderSize));
        bounds.Inflate(NativeFocusRing.Reach, NativeFocusRing.Reach);
        Assert.True(bounds.Top >= 0 && bounds.Bottom <= scroller.ViewportHeight + 0.5, $"Focus ring clipped: {bounds} in {scroller.ViewportHeight}");
    }

    private static (int, int, int, string, bool, bool, CaptureEngine.MonitorBackend, string) Snapshot(AppSettings s) =>
        (s.BufferSeconds, s.RecordFps, s.ClipStorageLimitGB, s.OverlapMode.ToString(), s.RecordingEnabled, s.DiscordShowCaptureBorder,
            s.CaptureBackend, RecordingHotkeys.Read(s, RecordingCommand.SaveClip).ToString());
}
