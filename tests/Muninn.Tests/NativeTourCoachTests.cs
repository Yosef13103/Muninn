using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Muninn.NativeUi;

namespace Muninn.Tests;

public sealed class NativeTourCoachTests
{
    private static (Window Window, Grid Root, NativeTourCoach Coach, StackPanel Legend) Host(double width, double height)
    {
        var root = new Grid();
        root.Resources.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri("/Muninn;component/NativeUi/Design.xaml", UriKind.Relative) });
        var coach = new NativeTourCoach();
        var legend = new StackPanel();
        var content = new StackPanel { Children = { new TextBlock { Text = "Step" }, legend, new Button { Content = "Next" } } };
        coach.Host(content, legend);
        var window = new Window { Width = width, Height = height, Content = root, ShowInTaskbar = false, WindowStyle = WindowStyle.None,
            Left = -20000, Top = -20000, ShowActivated = false };
        root.Children.Add(coach);
        return (window, root, coach, legend);
    }

    private static async Task Settle(FrameworkElement root)
    {
        for (int i = 0; i < 3; i++)
        {
            root.UpdateLayout();
            await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.ApplicationIdle);
        }
    }

    private static Rect Bounds(FrameworkElement element, Visual to) =>
        element.TransformToVisual(to).TransformBounds(new Rect(element.RenderSize));

    [Fact]
    public Task Coach_spotlights_target_numbers_callouts_and_never_covers_the_target() => NativeOverlayTests.Sta(async () =>
    {
        var (window, root, coach, legend) = Host(1200, 800);
        var target = new Border { Width = 600, Height = 160, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(100, 80, 0, 0), Background = Brushes.Gray };
        var row = new Border { Width = 200, Height = 40, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(120, 100, 0, 0), Background = Brushes.DimGray };
        root.Children.Insert(0, row);
        root.Children.Insert(0, target);
        try
        {
            window.Show();
            await Settle(root);
            coach.Show([target], [new TourCallout(row, "Row", "What it does."), new TourCallout(target, "Panel", "Its purpose.")]);
            await Settle(root);

            var spot = coach.Spotlight;
            Assert.Equal(100 - NativeTourCoach.Pad, spot.Left, 1);
            Assert.Equal(80 - NativeTourCoach.Pad, spot.Top, 1);
            Assert.Equal(600 + 2 * NativeTourCoach.Pad, spot.Width, 1);
            Assert.Equal(2, coach.MarkerCount);
            Assert.Equal(2, legend.Children.Count);
            Assert.Equal(Visibility.Visible, legend.Visibility);

            var card = Bounds(coach.Card, root);
            Assert.False(card.IntersectsWith(spot), $"card {card} covers spotlight {spot}");
            Assert.True(card.Top >= spot.Bottom, "card sits below a target with room beneath it");
            Assert.InRange(card.Right, 0, root.ActualWidth - NativeTourCoach.Edge + .5);

            // The overlay never takes input away from the page.
            var hit = root.InputHitTest(new Point(spot.Left + 400, spot.Top + 120)) as DependencyObject;
            Assert.True(hit is DependencyObject d && IsWithin(d, target), "the spotlighted target still receives the click");
            var outside = root.InputHitTest(new Point(1100, 30)) as DependencyObject;
            Assert.False(outside != null && IsWithin(outside, coach), "dimmed page stays clickable");

            coach.Hide();
            Assert.Equal(Visibility.Collapsed, coach.Visibility);
            Assert.Equal(0, coach.MarkerCount);
            Assert.Empty(legend.Children);
        }
        finally { window.Close(); }
    });

    [Fact]
    public Task Expanded_setup_steps_keep_navigation_reachable_in_a_short_window() => NativeOverlayTests.Sta(async () =>
    {
        var (window, root, coach, _) = Host(600, 410);
        var card = new NativeSettingsView.SetupGuideCard();
        coach.Host(card, card.Legend);
        try
        {
            window.Show();
            card.Show(new AppSettings(), 6, active: true, busy: false);
            coach.Show([], []);
            await Settle(root);
            card.StepsToggle.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await Settle(root);
            var bounds = Bounds(coach.Card, root);
            Assert.InRange(bounds.Top, 0, root.ActualHeight);
            Assert.InRange(bounds.Bottom, 0, root.ActualHeight);
            card.Next.BringIntoView();
            await Settle(root);
            var next = Bounds(card.Next, root);
            Assert.True(bounds.Contains(next), $"Next {next} outside card {bounds}");
        }
        finally { window.Close(); }
    });

    [Fact]
    public Task Coach_places_card_above_a_low_target_and_in_a_corner_for_a_full_view_target() => NativeOverlayTests.Sta(async () =>
    {
        var (window, root, coach, _) = Host(1000, 700);
        var low = new Border { Height = 120, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(40, 0, 40, 30) };
        var full = new Border { Margin = new Thickness(10) };
        root.Children.Insert(0, full);
        root.Children.Insert(0, low);
        try
        {
            window.Show();
            await Settle(root);
            coach.Show([low], []);
            await Settle(root);
            var card = Bounds(coach.Card, root);
            Assert.True(card.Bottom <= coach.Spotlight.Top + .5, $"card {card} above {coach.Spotlight}");

            coach.Show([full], []);
            await Task.Delay(500); // the card glides to its new place
            await Settle(root);
            card = Bounds(coach.Card, root);
            Assert.Equal(root.ActualWidth - NativeTourCoach.Edge, card.Right, 1);
            Assert.Equal(root.ActualHeight - NativeTourCoach.Edge, card.Bottom, 1);

            coach.ShowPill();
            await Settle(root);
            Assert.True(coach.IsPill);
            Assert.Equal(0, coach.MarkerCount);
            card = Bounds(coach.Card, root);
            Assert.Equal(root.ActualWidth - NativeTourCoach.Edge, card.Right, 1);
        }
        finally { window.Close(); }
    });

    private static bool IsWithin(DependencyObject node, DependencyObject ancestor)
    {
        for (var at = node; at != null; at = VisualTreeHelper.GetParent(at))
            if (ReferenceEquals(at, ancestor)) return true;
        return false;
    }
}
