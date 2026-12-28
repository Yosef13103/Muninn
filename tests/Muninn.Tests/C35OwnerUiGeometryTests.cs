using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using Muninn.Media;
using Muninn.NativeUi;
using Muninn.Recording;

namespace Muninn.Tests;

public sealed class C35OwnerUiGeometryTests
{
    [Fact]
    public Task Reorder_grip_hit_uses_real_arranged_bounds() => OnSta(() =>
    {
        var list = new ListBox();
        NativeLiveReorder.Attach(list, () => { }, (_, _) => { }, _ => { });
        var row = new ContentPresenter { Content = new string('W', 240), ContentTemplate = list.ItemTemplate };
        // A detached WPF tree can arrange without rendering a hit-test surface.
        using var source = new HwndSource(new HwndSourceParameters("Reorder geometry fixture", 140, 25)
        {
            WindowStyle = 0
        });
        source.RootVisual = row;
        Layout(row, 140, 25);
        var grip = Descendants<NativeLiveReorder.Grip>(row).Single(item => Equals(item.Tag, NativeLiveReorder.GripTag));
        var label = Descendants<TextBlock>(row).Single(item => item.Text == row.Content as string);
        var gripBounds = Bounds(grip, row);
        Assert.Equal(28, gripBounds.Width);
        Assert.True(gripBounds.Right <= row.ActualWidth);
        Assert.True(Bounds(label, row).Right <= gripBounds.Left);
        Assert.Equal(row.ActualHeight, gripBounds.Height);
        foreach (double x in new[] { gripBounds.Left + 1, gripBounds.Left + gripBounds.Width / 2, gripBounds.Right - 1 })
            foreach (double y in new[] { gripBounds.Top + 1, gripBounds.Top + gripBounds.Height / 2, gripBounds.Bottom - 1 })
            {
                var inside = new Point(x, y);
                Assert.Same(grip, NativeLiveReorder.FindGrip(row.InputHitTest(inside) as DependencyObject, row));
                Assert.Same(grip, NativeLiveReorder.FindGrip(grip, row));
                Assert.Same(grip, NativeLiveReorder.GripAt(row, inside));
            }
        foreach (var outside in new[] { new Point(5, 10), new Point(gripBounds.Left - 1, 10) })
        {
            Assert.Null(NativeLiveReorder.FindGrip(row.InputHitTest(outside) as DependencyObject, row));
            Assert.Null(NativeLiveReorder.GripAt(row, outside));
        }
    });

    [Fact]
    public Task Advanced_transport_keeps_both_trim_buttons_inside_the_viewer() => OnSta(() =>
    {
        var parts = EditorParts.FromLegacy([new(1, 10)], null);
        var info = new EditSourceInfo(12, 640, 360, [new(1, "Game", 1)]);
        using var edit = new NativeEditView(info,
            parts.Project(new EditSelection(parts.Ranges, null, [], "mp4", "high", null)), null!, "fixture", default);
        var watch = new WatchView();
        watch.SetMode("Advanced", edit, animate: false);
        watch.Present("", 12, 2, true, 100, false, true, "", "100%", false, false, false);
        foreach (var width in new[] { 1440, 900, 820, 720, 640, 900, 1440 })
        {
            Layout(watch, width, 720);
            var transport = (FrameworkElement)watch.FindName("TransportHost");
            foreach (string id in new[] { "PlaybacksetIn", "PlaybacksetOut", "InspectorToggle" })
            {
                var button = Descendants<FrameworkElement>(transport).Single(element =>
                    System.Windows.Automation.AutomationProperties.GetAutomationId(element) == id);
                var bounds = Bounds(button, transport);
                Assert.True(bounds.Width > 0 && bounds.Left >= -1 && bounds.Right <= transport.ActualWidth + 1 &&
                    bounds.Top >= -1 && bounds.Bottom <= transport.ActualHeight + 1,
                    $"{id} at {width} was {bounds}, outside {transport.RenderSize}");
            }
        }
    });

    [Fact]
    public Task Held_trim_updates_stage_badge_and_repacks_ruler_then_cancel_restores_layout() => OnSta(() =>
    {
        var parts = EditorParts.FromLegacy([new(1, 10), new(2, 9), new(3, 8), new(10, 11)], null).Select(3);
        var info = new EditSourceInfo(12, 640, 360, [new(1, "Game", 1)]);
        using var edit = new NativeEditView(info,
            parts.Project(new EditSelection(parts.Ranges, null, [], "mp4", "high", null)), null!, "fixture", default);
        var watch = new WatchView();
        watch.SetMode("Advanced", edit, animate: true);
        Assert.False(edit.AdvancedTimeline.IsMeasureValid);
        watch.Present("", 12, 10.5, true, 100, false, true, "", "100%", false, false, false);
        Layout(watch, 900, 720);
        var ruler = Descendants<NativeTimeline>(edit.AdvancedTimeline).Single();
        var badge = Assert.IsType<TextBlock>(watch.FindName("PartText"));
        var slot = Assert.IsAssignableFrom<FrameworkElement>(watch.FindName("VideoSlot"));
        string originalText = badge.Text;
        Rect originalVideo = Bounds(slot, watch);
        Rect originalRuler = Bounds(ruler, watch);
        Assert.True(originalVideo.Width > 0 && originalVideo.Height > 0);
        Assert.Contains("Part 4 of 4", originalText);
        edit.Timeline.Snap = false;
        double width = ruler.ActualWidth;
        var start = new Point(edit.Timeline.TimeToX(10, width), 25);
        Assert.True(ruler.BeginPointerGesture(start, width, ModifierKeys.None));
        ruler.UpdatePointerGesture(new Point(edit.Timeline.TimeToX(4, width), start.Y), width);
        Layout(watch, 900, 720);
        Assert.Equal(4, edit.Timeline.VisualRanges[3].Start, 8);
        Assert.Equal(11, edit.Timeline.VisualRanges[3].End, 8);
        Assert.Equal(parts.Ranges, edit.Selection.Ranges);
        Assert.NotEqual(originalText, badge.Text);
        Assert.Equal(NativeTimeline.HeightForRanges(4), ruler.Height);
        // Layout rounding at fractional DPI may differ by less than one DIP.
        Assert.InRange(Math.Abs(NativeTimeline.HeightForRanges(4)-ruler.ActualHeight),0,1);
        Assert.InRange(Math.Abs(originalRuler.Width-Bounds(ruler, watch).Width),0,1);
        Assert.InRange(Math.Abs(originalVideo.Width-Bounds(slot, watch).Width),0,1);
        ruler.CancelGesture();
        Layout(watch, 900, 720);
        Assert.Same(edit.Timeline.Ranges, edit.Timeline.VisualRanges);
        Assert.Equal(parts.Ranges, edit.Selection.Ranges);
        Assert.Equal(originalText, badge.Text);
        Assert.Equal(originalVideo, Bounds(slot, watch));
        Assert.Equal(originalRuler, Bounds(ruler, watch));
        watch.SetMode("Watch", null);
    });

    [Fact]
    public Task Display_schematic_and_sidebar_marquee_stay_inside_narrow_slots() => OnSta(() =>
    {
        var schematic = Assert.IsType<Viewbox>(NativeSettingsView.DisplayIllustration(
            new MonitorInfo("fixture", "Ultrawide", 0, 0, 3440, 1440), "7", true, out var face));
        Layout(schematic, 92, 76);
        var artwork = Bounds((FrameworkElement)schematic.Child, schematic);
        Assert.InRange(artwork.Width, 1, 92.01);
        Assert.InRange(artwork.Height, 1, 76.01);
        var screen = Bounds(face, schematic);
        Assert.InRange(Math.Abs(screen.Width / screen.Height - 3440d / 1440), 0, .001);

        var row = new Grid();
        row.ColumnDefinitions.Add(new ColumnDefinition());
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var marquee = new NativeWindow.SidebarMarquee(new string('W', 80), true);
        var count = new TextBlock { Text = "12,345" };
        Grid.SetColumn(count, 1);
        row.Children.Add(marquee);
        row.Children.Add(count);
        Layout(row, 140, 28);
        var viewport = Bounds(marquee, row);
        var trailing = Bounds(count, row);
        Assert.True(viewport.Width > 0);
        Assert.True(viewport.Right <= trailing.Left);
        Assert.True(marquee.ClipToBounds);
        Assert.True(marquee.Start());
        Layout(row, 140, 28);
        Assert.Equal(viewport, Bounds(marquee, row));
        Assert.Equal(trailing, Bounds(count, row));
        marquee.Stop();
        Layout(row, 140, 28);
        Assert.Equal(viewport, Bounds(marquee, row));
        Assert.Equal(trailing, Bounds(count, row));
    });

    [Fact]
    public Task Display_default_changes_keep_permission_controls_and_expand_real_schematics() => OnSta(() =>
    {
        var panel = new StackPanel();
        panel.Resources["Accent"] = Brushes.Purple;
        panel.Resources["AccentLine"] = Brushes.Purple;
        panel.Resources["Sunken"] = Brushes.Gray;
        panel.Resources["Line"] = Brushes.Black;
        panel.Resources["OnAccent"] = Brushes.White;
        panel.Resources["Fg1"] = Brushes.Black;
        var displays = new[] {
            new MonitorInfo("DISPLAY1", "Wide", 0, 0, 3440, 1440),
            new MonitorInfo("DISPLAY2", "Standard", 3440, 0, 1920, 1080),
            new MonitorInfo("DISPLAY3", "Portrait", 5360, 0, 1080, 1920)
        };
        foreach (var d in displays)
        {
            var view = NativeSettingsView.DisplayIllustration(d, "1", true, out var face);
            panel.Children.Add(view);
            Layout(view, 180, NativeSettingsView.DisplayIllustrationHeight(180));
            var narrow = Bounds(face, view);
            Layout(view, 420, NativeSettingsView.DisplayIllustrationHeight(420));
            var wide = Bounds(face, view);
            Assert.True(wide.Width > narrow.Width * 1.5);
            Assert.InRange(wide.Width, 1, 420.01);
            Assert.InRange(Math.Abs(wide.Width / wide.Height - d.Width / (double)d.Height), 0, .001);
        }
        var permission = new System.Windows.Controls.Primitives.ToggleButton { IsChecked = true };
        var target = new RadioButton();
        var screen = new Border { Child = new TextBlock() };
        var card = new Border();
        var illustration = new Button();
        panel.Children.Add(permission);
        panel.Children.Add(target);
        panel.Children.Add(screen);
        panel.Children.Add(card);
        panel.Children.Add(illustration);
        int checkedEvents = 0;
        permission.Checked += (_, _) => checkedEvents++;
        permission.Unchecked += (_, _) => checkedEvents++;
        for (int i = 0; i < 10; i++)
        {
            bool selected = i % 2 == 0;
            NativeSettingsView.ApplyDisplayCardState(permission, target, screen, card, illustration, true, true, selected);
            Assert.True(permission.IsChecked);
            Assert.Equal(selected, target.IsChecked);
            Assert.Same(selected ? Brushes.Purple : Brushes.Gray, screen.Background);
        }
        Assert.Equal(0, checkedEvents);
        Assert.Same(permission, panel.Children[3]);
    });

    private static Rect Bounds(FrameworkElement element, Visual ancestor) =>
        element.TransformToAncestor(ancestor).TransformBounds(new Rect(element.RenderSize));

    private static IEnumerable<T> Descendants<T>(DependencyObject root) where T : DependencyObject
    {
        if (root is T match) yield return match;
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
            foreach (var child in Descendants<T>(VisualTreeHelper.GetChild(root, i)))
                yield return child;
    }

    private static void Layout(FrameworkElement element, double width, double height)
    {
        element.Measure(new Size(width, height));
        element.Arrange(new Rect(0, 0, width, height));
        element.UpdateLayout();
    }

    private static Task OnSta(Action test)
    {
        var result = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try { test(); result.SetResult(); }
            catch (Exception error) { result.SetException(error); }
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return result.Task.WaitAsync(TimeSpan.FromSeconds(15));
    }
}
