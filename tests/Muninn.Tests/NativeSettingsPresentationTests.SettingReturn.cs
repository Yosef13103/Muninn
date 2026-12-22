using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using Muninn.NativeUi;
using Muninn.Recording;
using Muninn.Shell;
using Button = System.Windows.Controls.Button;
using TextBox = System.Windows.Controls.TextBox;

namespace Muninn.Tests;

// Ranked jump with context: the new targets are searchable by everyday words, and a jump leaves a way back to the
// results that opened it. Navigation only - no setting is changed or invoked.
public sealed partial class NativeSettingsPresentationTests
{
    [Theory]
    [InlineData("start recording", "recording.hotkeys.record")]
    [InlineData("record hotkey", "recording.hotkeys.record")]
    [InlineData("dark mode", "appearance.theme")]
    [InlineData("theme", "appearance.theme")]
    [InlineData("text too small", "appearance.scale")]
    [InlineData("interface scale", "appearance.scale")]
    public void New_targets_are_found_by_everyday_words(string query, string id)
    {
        Assert.Contains(id, NativeSettingsView.SettingIds);
        Assert.Equal(id, NativeSettingsView.FindSettingIds(query)[0]);
    }

    [Fact]
    public void Recording_hotkey_does_not_displace_the_save_clip_ranking()
    {
        var ids = NativeSettingsView.FindSettingIds("keybind");
        Assert.Equal("recording.hotkeys.save", ids[0]);
        Assert.Contains("recording.hotkeys.record", ids);
    }

    [Fact]
    public Task Return_is_unavailable_until_a_search_jump_has_happened() => WithSettings(settings =>
    {
        var view = View();
        Arrange(view, 1280);
        var before = Snapshot(settings);
        Assert.False(view.CanReturnToSearchResults);
        Assert.False(view.ReturnToSearchResults());
        Assert.False(VisibleLayout(Find<Border>(view, "SettingsReturnBar")));
        Assert.Equal(before, Snapshot(settings));
    });

    [OptInFact("MUNINN_TEST_FRONTEND_WINDOWS")]
    public Task Real_window_jump_offers_return_to_results_and_restores_the_query() => NativeOverlayTests.Sta(async () =>
    {
        var settings = AppSettings.Current;
        var before = Snapshot(settings);
        var view = View();
        var window = new Window
        {
            ShowInTaskbar = false, Width = 900, Height = 650, Left = -16000, Top = -16000,
            WindowStartupLocation = WindowStartupLocation.Manual, Content = view,
        };
        try
        {
            window.Show();
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            var search = Find<TextBox>(view, "SettingsSearch");
            search.Text = "keybind";
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            Assert.Equal(SettingNavigationResult.Focused, await view.OpenSetting("recording.hotkeys.save"));
            Assert.True(view.CanReturnToSearchResults);
            Assert.True(VisibleLayout(Find<Border>(view, "SettingsReturnBar")));
            Assert.Equal("", search.Text); // the page is the setting, not the list

            Assert.True(view.ReturnToSearchResults());
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            Assert.Equal("keybind", search.Text);
            Assert.Same(Find<Button>(view, "SettingsJump:recording.hotkeys.save"), Keyboard.FocusedElement);
            Assert.False(view.CanReturnToSearchResults);

            // Typing a new query forgets the old way back.
            await view.OpenSetting("recording.hotkeys.save");
            search.Text = "folder";
            Assert.False(view.CanReturnToSearchResults);
            Assert.Equal(before, Snapshot(settings));
        }
        finally { window.Close(); }
    });
}
