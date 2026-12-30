using System.Reflection;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using Muninn.NativeUi;
using Button = System.Windows.Controls.Button;

namespace Muninn.Tests;

// Library, Games and Jobs layout rules: a row's actions move below its content instead of squeezing it, and an empty
// view always offers a way out.
[Collection("WPF controls")]
public sealed class NativeInterfaceFlowTests
{
    private const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;

    private static IEnumerable<T> Tree<T>(DependencyObject node) where T : DependencyObject
    {
        if (node is T match) yield return match;
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(node); i++)
            foreach (var child in Tree<T>(VisualTreeHelper.GetChild(node, i))) yield return child;
    }

    private static T Find<T>(DependencyObject root, string id) where T : FrameworkElement =>
        Tree<T>(root).First(e => AutomationProperties.GetAutomationId(e) == id);

    private static Rect Bounds(FrameworkElement e, Visual root) =>
        e.TransformToAncestor(root).TransformBounds(new Rect(0, 0, e.ActualWidth, e.ActualHeight));

    private static void Arrange(FrameworkElement root, double width, double height)
    {
        root.Measure(new Size(width, height));
        root.Arrange(new Rect(0, 0, width, height));
        root.UpdateLayout();
    }

    private static void Click(ButtonBase button) => button.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));

    [Fact]
    public Task Reflow_row_moves_actions_below_content_without_reparenting() => NativeOverlayTests.Sta(() =>
    {
        var lead = new Border { Width = double.NaN, MinWidth = 0, Child = new Border { Width = 300, Height = 20 } };
        var trail = new Border { Width = 120, Height = 30 };
        var row = new NativeReflowRow { MinLead = 200, Gap = 10, RowGap = 6 };
        row.Children.Add(lead);
        row.Children.Add(trail);

        Arrange(row, 500, 100);
        Assert.False(row.Stacked);
        Assert.Equal(500, Bounds(trail, row).Right, 1);
        Assert.True(Bounds(lead, row).Right <= Bounds(trail, row).Left);

        Arrange(row, 260, 100);
        Assert.True(row.Stacked);
        Assert.Equal(26, Bounds(trail, row).Top, 1);
        Assert.Equal(new UIElement[] { lead, trail }, row.Children.Cast<UIElement>());

        Arrange(row, 500, 100);
        Assert.False(row.Stacked);

        // Short content stays on one line however low MinLead would push it, and a hidden trail reserves nothing.
        ((Border)lead.Child).Width = 60;
        Arrange(row, 200, 100);
        Assert.False(row.Stacked);
        trail.Visibility = Visibility.Collapsed;
        Arrange(row, 200, 100);
        Assert.False(row.Stacked);
        Assert.Equal(200, lead.ActualWidth, 1);
        return Task.CompletedTask;
    });

    [Fact]
    public Task Empty_games_list_offers_the_action_that_fits_the_cause() => NativeOverlayTests.Sta(() =>
    {
        var view = new NativeGamesView(() => { }, () => { }, () => { });
        foreach (var name in new[] { "Design", "SettingsControls", "GameStatusControls" })
            view.Resources.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri("/Muninn;component/NativeUi/" + name + ".xaml", UriKind.Relative) });
        view.Present([new("a", "Alpha", "Steam", "Steam · Ready to record", true, true, null)], "Fixture", false);
        Arrange(view, 1372, 860);
        var list = Find<ListBox>(view, "GameList");
        Button All() => Find<Button>(view, "GameEmptyShowAll");
        Button Add() => Find<Button>(view, "GameEmptyAdd");
        Assert.Equal(Visibility.Collapsed, All().Visibility);
        Assert.Equal(Visibility.Collapsed, Add().Visibility);

        // The search and the status filter are both cleared by one press.
        var search = Find<TextBox>(view, "GameSearch");
        Click(Find<Button>(view, "GameFilteroff"));
        search.Text = "no-such-game";
        Arrange(view, 1372, 860);
        Assert.Empty(list.Items);
        Assert.Equal(Visibility.Visible, All().Visibility);
        Assert.Equal(Visibility.Collapsed, Add().Visibility);
        Assert.True(Bounds(All(), view).Top >= Bounds(Find<StackPanel>(view, "GameEmptyState"), view).Bottom);
        Click(All());
        Arrange(view, 1372, 860);
        Assert.Single(list.Items);
        Assert.Equal("", search.Text);
        Assert.Equal(Visibility.Collapsed, All().Visibility);

        // An empty catalogue offers adding a game, which needs the bindings this fixture does not have.
        view.Present([], "Fixture", false);
        Arrange(view, 1372, 860);
        Assert.Equal(Visibility.Visible, Add().Visibility);
        Assert.False(Add().IsEnabled);
        Assert.Equal(Visibility.Collapsed, All().Visibility);
        return Task.CompletedTask;
    });

    [Theory]
    [InlineData(260)]
    [InlineData(900)]
    public Task Empty_gallery_actions_wrap_inside_the_row_and_lead_with_the_useful_one(int width) => NativeOverlayTests.Sta(() =>
    {
        var window = new NativeWindow();
        try
        {
            void Set(string field, object value) => typeof(NativeWindow).GetField(field, Private)!.SetValue(window, value);
            FrameworkElement Render()
            {
                var row = new NativeGalleryRow(window, "empty", "Title", "Explanation", [], width, 340, 1);
                var view = window.RenderRow(row);
                Arrange(view, width, 340);
                foreach (var button in Tree<Button>(view))
                {
                    var bounds = Bounds(button, view);
                    Assert.True(bounds.Left >= -1 && bounds.Right <= width + 1 && bounds.Bottom <= 341,
                        AutomationProperties.GetAutomationId(button) + " " + bounds);
                }
                return view;
            }
            string[] Ids(FrameworkElement view) => Tree<Button>(view).Select(AutomationProperties.GetAutomationId).ToArray();

            Assert.Equal(new[] { "GalleryEmptyImport", "GalleryRefresh" }, Ids(Render()));
            Set("favoritesOnly", true);
            Assert.Equal(new[] { "GalleryClearFilters", "GalleryRefresh" }, Ids(Render()));
            Set("favoritesOnly", false);
            Set("error", "Fixture failure");
            Assert.Equal("GalleryRefresh", Ids(Render())[0]);
        }
        finally { typeof(NativeWindow).GetMethod("DisposeWindow", Private)!.Invoke(window, null); }
        return Task.CompletedTask;
    });
}
