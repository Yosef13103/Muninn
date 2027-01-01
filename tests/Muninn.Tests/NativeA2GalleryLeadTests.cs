using System.Reflection;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using Muninn.NativeUi;
using Muninn.Web;

namespace Muninn.Tests;

// The newest clip leads the plain library. The lead is the same card with more room, so order, identity and row reuse
// must be exactly what an even grid gives.
[Collection("WPF controls")]
public sealed class NativeA2GalleryLeadTests
{
    private const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;

    private static object? Call(NativeWindow window, string name, params object[] args) =>
        typeof(NativeWindow).GetMethod(name, Private)!.Invoke(window, args);

    private static void Set(NativeWindow window, string name, object? value) =>
        typeof(NativeWindow).GetField(name, Private)!.SetValue(window, value);

    private static ClipDto Clip(int index, int daysAgo = 0) => new($"lead-{index}", $"Fixture {index}", "Game",
        new DateTimeOffset(new DateTime(2026, 11, 30, 12, 0, 0, DateTimeKind.Local)).AddDays(-daysAgo).AddMinutes(-index).ToString("O"), 3, 10, false, false, ["tag"], null);

    private static NativeWindow Library(ClipDto[] clips)
    {
        var window = new NativeWindow();
        Set(window, "libraryReady", true);
        Set(window, "loading", false);
        Set(window, "gallerySkeletonVisible", false);
        Set(window, "customGalleryWidth", null); // a preset size, whatever this machine's settings hold
        Set(window, "size", "M");
        Set(window, "width", 1440d);
        Set(window, "clips", clips);
        Set(window, "total", clips.Length);
        Call(window, "BuildRows", false);
        return window;
    }

    private static NativeGalleryRow[] Cards(NativeWindow window) =>
        ((ListBox)window.FindName("GalleryList")).Items.Cast<NativeGalleryRow>().Where(r => r.Kind == "cards").ToArray();

    [Theory]
    [InlineData(2, 20, 0)] // too narrow for a double-width card beside another
    [InlineData(4, 2, 0)]
    [InlineData(3, 3, 3)]
    [InlineData(3, 20, 3)]
    [InlineData(4, 20, 5)]
    [InlineData(5, 4, 4)]
    public void Lead_row_takes_only_what_fits(int columns, int dayClips, int expected) =>
        Assert.Equal(expected, NativeWindow.LeadRowClips(columns, dayClips));

    [Fact]
    public Task Only_the_newest_day_leads_and_order_is_unchanged() => NativeOverlayTests.Sta(async () =>
    {
        var clips = Enumerable.Range(0, 14).Select(i => Clip(i)).Concat(Enumerable.Range(14, 9).Select(i => Clip(i, 2))).ToArray();
        var window = Library(clips);
        try
        {
            var rows = Cards(window);
            Assert.True(rows[0].Lead);
            Assert.Single(rows, r => r.Lead);
            Assert.Equal(clips.Select(c => c.Id), rows.SelectMany(r => r.Clips).Select(c => c.Id));
            Assert.True(rows[0].Height > rows[1].Height);

            Set(window, "clips", clips.Select(c => c with { Tags = c.Tags.ToArray() }).ToArray());
            Call(window, "BuildRowsCore", false, true);
            Assert.Same(rows[0], Cards(window)[0]); // an equal refresh keeps the rendered lead
            await Task.CompletedTask;
        }
        finally { Call(window, "DisposeWindow"); }
    });

    [Theory]
    [InlineData("newest", false)]
    [InlineData("favoritesOnly", true)]
    [InlineData("filter", "game")]
    [InlineData("customGalleryWidth", 250)]
    public Task Sorting_filtering_or_custom_zoom_keeps_an_even_grid(string field, object value) => NativeOverlayTests.Sta(async () =>
    {
        var window = Library(Enumerable.Range(0, 14).Select(i => Clip(i)).ToArray());
        try
        {
            Assert.True(Cards(window)[0].Lead);
            Set(window, field, value);
            Call(window, "BuildRows", false);
            Assert.DoesNotContain(Cards(window), r => r.Lead);
            await Task.CompletedTask;
        }
        finally { Call(window, "DisposeWindow"); }
    });

    [Fact]
    public Task Lead_card_keeps_every_card_control_and_stays_inside_its_row() => NativeOverlayTests.Sta(async () =>
    {
        var window = Library(Enumerable.Range(0, 14).Select(i => Clip(i)).ToArray());
        try
        {
            foreach (bool dense in new[] { false, true })
            {
                Set(window, "dense", dense);
                Call(window, "BuildRows", false);
                var row = Cards(window)[0];
                var grid = Assert.IsType<Grid>(window.RenderRow(row));
                grid.Resources.MergedDictionaries.Add(window.Resources);
                Assert.Equal(row.Clips.Length, grid.Children.Count);
                grid.Measure(new Size(1200, row.Height));
                grid.Arrange(new Rect(0, 0, 1200, row.Height));
                grid.UpdateLayout();

                var boxes = grid.Children.Cast<StackPanel>()
                    .Select(card => card.TransformToAncestor(grid).TransformBounds(new Rect(card.RenderSize))).ToArray();
                Assert.True(boxes[0].Width > row.Width * 2);
                for (int i = 0; i < boxes.Length; i++)
                {
                    Assert.True(boxes[i].Bottom <= row.Height + .5, $"dense {dense}: card {i} {boxes[i]} leaves a {row.Height} row");
                    for (int j = i + 1; j < boxes.Length; j++)
                    {
                        var shared = Rect.Intersect(boxes[i], boxes[j]);
                        Assert.True(shared.IsEmpty || shared.Width < 1 || shared.Height < 1, $"dense {dense}: {i} {boxes[i]} overlaps {j} {boxes[j]}");
                    }
                }

                var ids = Tree(grid.Children[0]).OfType<Button>().Select(AutomationProperties.GetAutomationId).ToArray();
                foreach (string prefix in new[] { "Clip", "Favorite", "Edit", "Select", "More", "LeadWatch", "LeadEdit", "LeadShare" })
                    Assert.Single(ids, id => id == prefix + row.Clips[0].Id);
            }
            await Task.CompletedTask;
        }
        finally { Call(window, "DisposeWindow"); }
    });

    [Fact]
    public Task Zoom_settles_a_led_gallery_into_an_even_grid_without_reordering() => NativeOverlayTests.Sta(async () =>
    {
        var clips = Enumerable.Range(0, 14).Select(i => Clip(i)).ToArray();
        var window = Library(clips);
        try
        {
            Set(window, "requestedGalleryWidth", 300);
            Call(window, "ApplyGalleryZoom");
            Assert.DoesNotContain(Cards(window), r => r.Lead);
            Assert.Equal(clips.Select(c => c.Id), Cards(window).SelectMany(r => r.Clips).Select(c => c.Id));
            await Task.CompletedTask;
        }
        finally { Call(window, "DisposeWindow"); }
    });

    private static IEnumerable<DependencyObject> Tree(DependencyObject node)
    {
        yield return node;
        foreach (var child in LogicalTreeHelper.GetChildren(node).OfType<DependencyObject>())
            foreach (var nested in Tree(child)) yield return nested;
    }
}
