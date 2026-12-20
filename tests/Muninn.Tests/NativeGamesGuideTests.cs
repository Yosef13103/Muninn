using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Muninn.NativeUi;

namespace Muninn.Tests;

[Collection("WPF controls")]
public sealed class NativeGamesGuideTests
{
    private static IEnumerable<DependencyObject> Descendants(DependencyObject root)
    {
        yield return root;
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
            foreach (var child in Descendants(VisualTreeHelper.GetChild(root, i))) yield return child;
    }

    [Theory]
    [InlineData(420, 620, false)]
    [InlineData(1280, 800, true)]
    public Task Walkthrough_is_optional_keyboard_dismissible_and_read_only(int width, int height, bool select)
        => NativeOverlayTests.Sta(async () =>
    {
        int commands = 0;
        void Count() => commands++;
        var view = new NativeGamesView(Count, Count, Count);
        foreach (var name in new[] { "Design", "SettingsControls", "GameStatusControls" })
            view.Resources.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri("/Muninn;component/NativeUi/" + name + ".xaml", UriKind.Relative) });
        view.Bind(new NativeGameBindings(id => new(id, true, null, [], [], true),
            _ => { Count(); return Task.FromResult(new NativeGameActionResult(true, "")); },
            (_, _) => Task.FromResult<ImageSource?>(null), () => false));
        view.Present([new("fixture", "Half-Life", "Manual", "Excluded", false, false, null)], "Fixture", false);
        var window = new Window { Left = -20000, Top = -20000, Width = width, Height = height,
            ShowActivated = false, ShowInTaskbar = false, WindowStyle = WindowStyle.None, Content = view };
        T Find<T>(string id) where T : FrameworkElement => Descendants(view)
            .OfType<T>().Single(x => AutomationProperties.GetAutomationId(x) == id);
        void Click(string id) => Find<Button>(id).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        async Task Settle()
        {
            view.UpdateLayout();
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            view.UpdateLayout();
        }
        try
        {
            window.Show();
            await Settle();
            var list = Find<ListBox>("GameList");
            if (select) list.SelectedIndex = 0;
            await Settle();
            var start = Find<Button>("GamesGuideStart");
            Assert.True(start.IsVisible);
            Assert.DoesNotContain(Descendants(view).OfType<NativeTourCoach>(), c => c.IsVisible);
            var enter = new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(start), Environment.TickCount, Key.Enter)
                { RoutedEvent = Keyboard.KeyDownEvent };
            start.RaiseEvent(enter);
            Assert.True(enter.Handled);
            await Settle();
            var coach = Find<NativeTourCoach>("GamesGuide");
            Assert.Equal(KeyboardNavigationMode.Cycle, KeyboardNavigation.GetTabNavigation(coach));
            Assert.False(Find<Button>("GamesGuideBack").IsEnabled);
            var next = Find<Button>("GamesGuideNext");
            Assert.Same(next, FocusManager.GetFocusedElement(window));
            var escape = new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(next), Environment.TickCount, Key.Escape)
                { RoutedEvent = Keyboard.PreviewKeyDownEvent };
            next.RaiseEvent(escape);
            Assert.True(escape.Handled);
            Assert.False(coach.IsVisible);
            Assert.Same(start, FocusManager.GetFocusedElement(window));
            Click("GamesGuideStart");
            await Settle();
            Click("GamesGuideClose");
            Click("GamesGuideStart");
            await Settle();
            coach = Find<NativeTourCoach>("GamesGuide");
            Click("GamesGuideNext");
            Click("GamesGuideBack");
            foreach (var (example, anchor) in new[] {
                ("Exact executable or shortcut", "AddGame"),
                ("Custom root containing multiple games", "ScanGames"),
                ("Edit profile", select ? "EditProfile" : "GameTableHeader"),
                ("Half-Life", "GameSearch"),
                ("tModLoader", "AddGame") })
            {
                await Settle();
                Assert.Contains(example, Find<TextBlock>("GamesGuideText").Text);
                var target = Find<FrameworkElement>(anchor);
                bool Highlighted() => coach.Spotlight.Contains(target.TranslatePoint(
                    new Point(target.ActualWidth / 2, target.ActualHeight / 2), coach));
                for (int i = 0; i < 60 && !Highlighted(); i++) await Task.Delay(25);
                Assert.True(Highlighted(), anchor);
                var bounds = coach.Card.TransformToVisual(view).TransformBounds(new Rect(coach.Card.RenderSize));
                Assert.True(new Rect(view.RenderSize).Contains(bounds), bounds.ToString());
                Click("GamesGuideNext");
            }
            Assert.False(coach.IsVisible);
            Click("GamesGuideStart");
            view.SetupCoach.ShowPill();
            await Settle();
            Assert.False(start.IsVisible);
            Assert.Single(Descendants(view).OfType<NativeTourCoach>());
            view.SetupCoach.Hide();
            Assert.True(start.IsVisible);
            Assert.Equal(select ? 0 : -1, list.SelectedIndex);
            Assert.Equal(0, commands);
        }
        finally { window.Close(); }
    });
}
