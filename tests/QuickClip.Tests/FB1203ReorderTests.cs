using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using QuickClip.NativeUi;

namespace QuickClip.Tests;

public sealed class FB1203ReorderTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task Lifted_row_preserves_width_and_visible_text_and_neighbors_reflow_both_ways(bool listRows) => OnSta(() =>
    {
        using var fixture = new GeometryFixture(listRows);
        var (above, dragged, below) = (fixture.Rows[0], fixture.Rows[1], fixture.Rows[2]);
        var original = fixture.Bounds(dragged);
        var aboveOriginal = fixture.Bounds(above);
        var belowOriginal = fixture.Bounds(below);
        var start = original.Location + new Vector(12, original.Height / 2);
        fixture.Capture("before",listRows);
        int labelPixels = fixture.LabelPixels(dragged);
        Assert.True(labelPixels > 10, $"Missing original text: {labelPixels}");
        using var preview = fixture.Lift(start);

        foreach (var delta in new[] { new Vector(900, 6), new Vector(-900, 12), new Vector(10, -5) })
        {
            preview.Update(start + delta, fixture.Slots);
            fixture.Layout();
            var expected = new Rect(original.Location + new Vector(0, delta.Y), original.Size);
            Assert.Equal(expected, preview.LiftedBounds);
            Assert.Equal(expected, fixture.Bounds(dragged));
            Assert.Equal(1d, dragged.Opacity);
            Assert.Equal(int.MaxValue, Panel.GetZIndex(dragged));
            Assert.True(fixture.LabelPixels(dragged) >= labelPixels * .8, "Lifted text disappeared");
            Assert.Equal(1, preview.Target);
            Assert.Equal(aboveOriginal, fixture.Bounds(above));
            Assert.Equal(belowOriginal, fixture.Bounds(below));
        }

        double slot = Math.Max(dragged.ActualHeight, LayoutInformation.GetLayoutSlot(dragged).Height);
        fixture.Capture("held-between",listRows);
        var down = new Point(start.X, belowOriginal.Top + belowOriginal.Height / 2 + 1);
        preview.Update(down, fixture.Slots);
        fixture.Layout();
        Assert.Equal(2, preview.Target);
        Assert.Equal(belowOriginal.Top - slot, fixture.Bounds(below).Top);

        preview.Update(down, fixture.Slots);
        fixture.Layout();
        Assert.Equal(2, preview.Target);
        Assert.Equal(belowOriginal.Top - slot, fixture.Bounds(below).Top);

        Assert.True(fixture.LabelPixels(dragged) >= labelPixels * .8, "Downward drag lost text");
        fixture.Capture("held-down",listRows);
        var up = new Point(start.X, aboveOriginal.Top + aboveOriginal.Height / 2 - 1);
        preview.Update(up, fixture.Slots);
        fixture.Layout();
        Assert.Equal(0, preview.Target);
        Assert.Equal(aboveOriginal.Top + slot, fixture.Bounds(above).Top);
        Assert.Equal(belowOriginal, fixture.Bounds(below));
        Assert.True(fixture.LabelPixels(dragged) >= labelPixels * .8, "Upward drag lost text");
        fixture.Capture("held-up",listRows);
    });

    [Theory]
    [InlineData(false, .8)]
    [InlineData(false, 1.25)]
    [InlineData(true, .8)]
    [InlineData(true, 1.25)]
    public Task Narrow_scaled_rows_keep_original_bounds_and_text(bool listRows, double scale) => OnSta(() =>
    {
        using var fixture = new GeometryFixture(listRows, width: 165, scale: scale);
        var row = fixture.Rows[1];
        var original = fixture.Bounds(row);
        var start = original.Location + new Vector(12, original.Height / 2);
        int pixels = fixture.LabelPixels(row);
        Assert.True(pixels > 10);
        using var preview = fixture.Lift(start);
        Assert.True(preview.Update(start + new Vector(1000, 4), fixture.Slots));
        fixture.Layout();
        Assert.Equal(original.Left, preview.LiftedBounds.Left, 5);
        Assert.Equal(original.Width, preview.LiftedBounds.Width, 5);
        Assert.Equal(preview.LiftedBounds.Top, fixture.Bounds(row).Top, 5);
        Assert.True(fixture.LabelPixels(row) >= pixels * .8, "Narrow/scaled label disappeared");
        fixture.Resize(100);
        Assert.False(preview.Update(start, fixture.Slots));
        preview.Complete(NativeLiveReorder.EndReason.Cancel, (_, _) => throw new InvalidOperationException("Resize committed"), _ => {});
        Assert.Equal(0, Panel.GetZIndex(row));
        Assert.Equal(1d, row.Opacity);
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task Scrolled_viewport_keeps_lifted_row_visible_and_cancels_outside_drop(bool listRows) => OnSta(() =>
    {
        using var fixture = new GeometryFixture(listRows, height: 100, scrollCards: true);
        var row = fixture.Rows[1];
        var original = fixture.Bounds(row);
        var start = original.Location + new Vector(12, original.Height / 2);
        int pixels = fixture.LabelPixels(row);
        Assert.True(pixels > 10);
        Assert.True(fixture.Scroll.ScrollableHeight > 0);
        using var preview = fixture.Lift(start);
        Assert.True(preview.Update(start, fixture.Slots, fixture.Viewport()));
        fixture.Scroll.ScrollToVerticalOffset(fixture.Scroll.ScrollableHeight);
        fixture.Layout();
        var viewport = fixture.Viewport();
        var pointer = new Point(viewport.Right + 100, viewport.Bottom - 4);
        Assert.False(viewport.Contains(pointer));
        Assert.True(preview.Update(pointer, fixture.Slots, viewport));
        fixture.Layout();
        Assert.Equal(original.Width, preview.LiftedBounds.Width, 5);
        Assert.Equal(original.Left, preview.LiftedBounds.Left, 5);
        Assert.True(viewport.Contains(preview.LiftedBounds), $"Held row {preview.LiftedBounds} escaped {viewport}");
        Assert.Equal(preview.LiftedBounds.Top, fixture.Bounds(row).Top, 5);
        Assert.True(fixture.LabelPixels(row) >= pixels * .8, "Scrolled held label disappeared");
        Assert.Equal(2, preview.Target);
        preview.Complete(NativeLiveReorder.EndReason.Cancel, (_, _) => throw new InvalidOperationException("Outside drop committed"), _ => {});
        Assert.Equal(0, Panel.GetZIndex(row));
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task Fractional_equal_height_viewport_never_inverts_drag_bounds(bool listRows) => OnSta(() =>
    {
        using var fixture = new GeometryFixture(listRows);
        var row = fixture.Rows[1];
        var original = fixture.Bounds(row);
        var start = original.Location + new Vector(12, original.Height / 2);
        // Top + Height - Height can round below Top.
        var viewport = new Rect(original.Left, .8, original.Width, original.Height);
        using var preview = fixture.Lift(start);
        Assert.True(preview.Update(start, fixture.Slots, viewport));
        Assert.Equal(viewport.Top, preview.LiftedBounds.Top, 8);
        Assert.Equal(original.Height, preview.LiftedBounds.Height, 8);
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task Sole_available_row_cannot_reorder_or_commit(bool listRows) => OnSta(() =>
    {
        using var fixture = new GeometryFixture(listRows);
        var original = fixture.Bounds(fixture.Rows[1]);
        var start = original.Location + new Vector(12, original.Height / 2);
        using var preview = fixture.Lift(start);
        Assert.False(preview.Update(start + new Vector(0, 30), fixture.Slots.Where(slot => slot.Index == 1)));
        var finishes = new List<bool>();
        preview.Complete(NativeLiveReorder.EndReason.Cancel, (_, _) => throw new InvalidOperationException("Single row committed"), finishes.Add);
        Assert.Equal(new[] { false }, finishes);
        Assert.Equal(original, fixture.Bounds(fixture.Rows[1]));
    });

    [Fact]
    public Task Cancel_escape_capture_loss_and_same_slot_drop_restore_geometry_without_commit() => OnSta(() =>
    {
        using var fixture = new GeometryFixture(false);
        var original = fixture.Rows.Select(fixture.Bounds).ToArray();
        var start = original[1].Location + new Vector(12, 12);
        var reasons = new[] { NativeLiveReorder.EndReason.Cancel, NativeLiveReorder.EndReason.Escape,
            NativeLiveReorder.EndReason.CaptureLost, NativeLiveReorder.EndReason.Drop };

        foreach (var reason in reasons)
        {
            var preview = fixture.Lift(start);
            var pointer = reason == NativeLiveReorder.EndReason.Drop
                ? start : new Point(start.X, original[2].Bottom - 1);
            preview.Update(pointer, fixture.Slots);
            Assert.Equal(reason == NativeLiveReorder.EndReason.Drop ? 1 : 2, preview.Target);
            var finishes = new List<bool>();
            preview.Complete(reason, (_, _) => throw new InvalidOperationException("Unexpected commit"), finishes.Add);
            preview.Complete(NativeLiveReorder.EndReason.Drop, (_, _) => throw new InvalidOperationException("Late commit"), finishes.Add);
            Assert.Equal(new[] { false }, finishes);
            Assert.Equal(original, fixture.Rows.Select(fixture.Bounds).ToArray());
            Assert.Equal(1d, fixture.Rows[1].Opacity);
            Assert.Equal(0, Panel.GetZIndex(fixture.Rows[1]));
            Assert.Null(fixture.Layer.GetAdorners(fixture.Owner));
        }
    });

    [Fact]
    public Task Drop_commits_original_and_final_indices_once_after_restoring_the_visual_tree() => OnSta(() =>
    {
        using var fixture = new GeometryFixture(false);
        var original = fixture.Rows.Select(fixture.Bounds).ToArray();
        var start = original[1].Location + new Vector(12, 12);
        var preview = fixture.Lift(start);
        preview.Update(new Point(start.X, original[2].Bottom - 1), fixture.Slots);
        preview.Update(new Point(start.X, original[0].Top + 1), fixture.Slots);
        var moves = new List<(int From, int To)>();
        var finishes = new List<bool>();
        void Commit(int from, int to)
        {
            Assert.Equal(original, fixture.Rows.Select(fixture.Bounds).ToArray());
            Assert.Null(fixture.Layer.GetAdorners(fixture.Owner));
            moves.Add((from, to));
        }
        preview.Complete(NativeLiveReorder.EndReason.Drop, Commit, finishes.Add);
        preview.Complete(NativeLiveReorder.EndReason.Drop, Commit, finishes.Add);
        Assert.Equal(new[] { (1, 0) }, moves);
        Assert.Equal(new[] { true }, finishes);
    });

    [Fact]
    public Task Keyboard_moves_use_alt_arrows_and_icon_buttons_keep_tab_and_automation_labels() => OnSta(() =>
    {
        Assert.Equal(-1, NativeLiveReorder.KeyboardDelta(Key.Up, ModifierKeys.Alt));
        Assert.Equal(1, NativeLiveReorder.KeyboardDelta(Key.Down, ModifierKeys.Alt));
        Assert.Equal(0, NativeLiveReorder.KeyboardDelta(Key.Up, ModifierKeys.None));
        Assert.Equal(0, NativeLiveReorder.KeyboardDelta(Key.Down, ModifierKeys.Alt | ModifierKeys.Control));
        Assert.Equal(0, NativeLiveReorder.KeyboardDelta(Key.Escape, ModifierKeys.Alt));
        var up = NativeLiveReorder.IconAction(new Button(), "↑", "Move selected item up");
        var remove = NativeLiveReorder.IconAction(new Button(), "✕", "Remove selected item", true);
        foreach (var button in new[] { up, remove })
        {
            Assert.True(button.Focusable);
            Assert.True(button.IsTabStop);
            Assert.Equal(AutomationProperties.GetName(button), Assert.IsType<string>(button.ToolTip));
        }
        Assert.Equal("✕", Assert.IsType<TextBlock>(remove.Content).Text);
    });

    [Fact]
    public Task Grip_pressed_treatment_clears_when_the_gesture_ends() => OnSta(() =>
    {
        var grip = new NativeLiveReorder.Grip();
        grip.Resources["Press"] = Brushes.SlateGray;
        grip.Resources["Raised"] = Brushes.DarkSlateGray;
        Assert.Same(Brushes.DarkSlateGray, grip.Background);
        grip.SetPressed(true);
        Assert.Same(Brushes.SlateGray, grip.Background);
        grip.SetPressed(false);
        Assert.Same(Brushes.DarkSlateGray, grip.Background);
    });

    [Fact]
    public void Native_priority_migration_preserves_ids_and_default_and_saves_once_with_rollback()
    {
        var a=new SharingProfile(Guid.NewGuid(),"A",10);
        var b=new SharingProfile(Guid.NewGuid(),"B",42.5);
        var c=new SharingProfile(Guid.NewGuid(),"C",100);
        var s=new AppSettings{ShareProfiles=[a,b,c],DefaultShareProfile=b.Id.ToString(),ShareSizeMB=b.LimitMB};
        var before=s.ToJson();
        Assert.Equal(new[]{b,a,c},SharingProfiles.GetPriorityOrder(s));
        Assert.Equal(before,s.ToJson());
        int saves=0;
        Assert.False(SharingProfiles.TrySavePriority(s,[c,b,a],_=>{saves++;return false;}));
        Assert.Equal(1,saves);Assert.Equal(before,s.ToJson());
        Assert.True(SharingProfiles.TrySavePriority(s,[c,b,a],_=>{saves++;return true;}));
        Assert.Equal(2,saves);
        var reopened=AppSettings.Parse(s.ToJson());
        Assert.Equal(new[]{c,b,a},SharingProfiles.Get(reopened));
        Assert.Equal(c,SharingProfiles.Default(reopened));
        Assert.Equal(c.LimitMB,reopened.ShareSizeMB);
        Assert.False(SharingProfiles.TrySavePriority(s,[a,a],_=>throw new InvalidOperationException()));
    }

    [Fact]
    public void Utility_game_warning_matches_exact_catalogue_identity_not_display_names()
    {
        const string executable=@"C:\Games\Fixture\game.exe";
        var row=new QuickClip.Discovery.CatalogEntry("manual:fixture","Ambiguous Name",
            QuickClip.Discovery.CatalogSource.Manual,[],[executable],new());
        Assert.True(NativeSettingsView.IsFlaggedGame(executable.ToUpperInvariant(),[row]));
        Assert.False(NativeSettingsView.IsFlaggedGame(@"C:\Utilities\game.exe",[row]));
        Assert.False(NativeSettingsView.IsFlaggedGame(@"C:\Other\Ambiguous Name.exe",[row]));
        Assert.False(NativeSettingsView.IsFlaggedGame(executable,[row with
        {Rules=new(Classification:QuickClip.Discovery.AppClassification.Application)}]));
        var alternate=@"C:\Games\Fixture\alternate.exe";
        Assert.True(NativeSettingsView.IsFlaggedGame(alternate,[row with
        {Rules=new(){AttachedExecutables=[alternate]}}]));
    }

    private sealed class GeometryFixture : IDisposable
    {
        private readonly HwndSource source = new(new HwndSourceParameters("Reorder geometry", 240, 200) { WindowStyle = 0 });
        private readonly AdornerDecorator root;

        internal FrameworkElement Owner { get; }
        internal AdornerLayer Layer => root.AdornerLayer;
        internal FrameworkElement[] Rows { get; }
        internal IEnumerable<(FrameworkElement Row, int Index)> Slots => Rows.Select((row, i) => (row, i));

        private readonly double width, height;
        internal ScrollViewer Scroll { get; }
        internal GeometryFixture(bool listRows, double width = 240, double height = 200, double scale = 1, bool scrollCards = false)
        {
            this.width = width;
            this.height = height;
            if (listRows)
            {
                var list = new ListBox();
                var rows = new[] { 32d, 46d, 60d }.Select((height,index) =>
                    new ListBoxItem { Height = height, Content = new TextBlock { Text = new[] {"Alpha","Bravo - grabbed","Charlie"}[index], Foreground = index == 1 ? Brushes.Magenta : Brushes.Black, VerticalAlignment = VerticalAlignment.Center } }).ToArray();
                foreach (var row in rows) list.Items.Add(row);
                NativeLiveReorder.Attach(list, () => { }, (_, _) => { }, _ => { }, installTemplate: false);
                Owner = list;
                Rows = rows;
            }
            else
            {
                var panel = new StackPanel();
                var grips = new Dictionary<UIElement, FrameworkElement>();
                Rows = new[] { 32d, 46d, 60d }.Select((height,index) =>
                {
                    var grip = new NativeLiveReorder.Grip { HorizontalAlignment = HorizontalAlignment.Right };
                    var row = new Border { Height = height, Margin = new Thickness(0, 0, 0, 2),
                        Background = new[]{Brushes.CadetBlue,Brushes.DarkSlateBlue,Brushes.DarkOliveGreen}[index] };
                    var content=new DockPanel();
                    DockPanel.SetDock(grip,Dock.Right);content.Children.Add(grip);
                    content.Children.Add(new TextBlock{Text=new[]{"Alpha","Bravo - grabbed","Charlie"}[index],Foreground=index==1?Brushes.Magenta:Brushes.White,VerticalAlignment=VerticalAlignment.Center,Margin=new Thickness(8,0,0,0)});
                    row.Child=content;
                    panel.Children.Add(row);
                    grips.Add(row, grip);
                    return (FrameworkElement)row;
                }).ToArray();
                NativeLiveReorder.AttachCards(panel, grips, () => true, (_, _) => { });
                Owner = panel;
            }
            Owner.LayoutTransform = new ScaleTransform(scale,scale);
            root = new AdornerDecorator
            {
                Child = scrollCards && !listRows ? new ScrollViewer
                {
                    Content = Owner, CanContentScroll = false,
                    HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                    VerticalScrollBarVisibility = ScrollBarVisibility.Auto
                } : Owner
            };
            // Real grip glyphs and surface colors, without loading the owner profile.
            root.Resources["Fg2"] = Brushes.Cyan;
            root.Resources["Raised"] = Brushes.DarkSlateGray;
            root.Resources["Raised2"] = Brushes.SlateGray;
            root.Resources["Press"] = Brushes.SlateGray;
            root.Resources["Line2"] = Brushes.Cyan;
            source.RootVisual = root;
            Layout();
            Scroll = FindVisual<ScrollViewer>(root)!;
        }

        internal int LabelPixels(FrameworkElement row)
        {
            Layout();
            var bounds = row.TransformToVisual(root).TransformBounds(new Rect(row.RenderSize));
            var bitmap = new RenderTargetBitmap(240, 200, 96, 96, PixelFormats.Pbgra32);
            bitmap.Render(root);
            var pixels = new byte[240 * 200 * 4];
            bitmap.CopyPixels(pixels, 240 * 4, 0);
            int count = 0;
            for (int y = Math.Max(0, (int)Math.Ceiling(bounds.Top)); y < Math.Min(200, (int)Math.Floor(bounds.Bottom)); y++)
                for (int x = Math.Max(0, (int)Math.Ceiling(bounds.Left)); x < Math.Min(240, (int)Math.Floor(bounds.Right)); x++)
                {
                    int i = (y * 240 + x) * 4;
                    if (pixels[i] > 150 && pixels[i + 2] > 150 && pixels[i + 1] < 100) count++;
                }
            return count;
        }

        internal void Capture(string phase,bool listRows)
        {
            string? dir=Environment.GetEnvironmentVariable("MUNINN_REORDER_EVIDENCE");
            if(string.IsNullOrEmpty(dir))return;
            Layout();
            var bitmap=new RenderTargetBitmap(240,200,96,96,PixelFormats.Pbgra32);
            bitmap.Render(root);
            var png=new PngBitmapEncoder();
            png.Frames.Add(BitmapFrame.Create(bitmap));
            using var file=File.Create(Path.Combine(dir,(listRows?"list-":"cards-")+phase+".png"));
            png.Save(file);
        }

        internal void Layout()
        {
            root.Measure(new Size(width, height));
            root.Arrange(new Rect(0, 0, width, height));
            root.UpdateLayout();
        }

        internal Rect Viewport()
        {
            var viewport = FindVisual<ScrollContentPresenter>(Scroll)!;
            return NativeLiveReorder.VisibleDropBounds(Owner,
                viewport);
        }

        internal void Resize(double newWidth)
        {
            // Explicit width changes force a new row slot without a physical drag.
            Owner.Width = newWidth;
            Layout();
        }

        private static T? FindVisual<T>(DependencyObject element) where T : DependencyObject
        {
            if (element is T match) return match;
            for (int i = 0; i < VisualTreeHelper.GetChildrenCount(element); i++)
                if (FindVisual<T>(VisualTreeHelper.GetChild(element, i)) is T child) return child;
            return null;
        }

        internal Rect Bounds(FrameworkElement row) =>
            row.TransformToVisual(Owner).TransformBounds(new Rect(row.RenderSize));

        internal NativeLiveReorder.ReorderPreview Lift(Point start) => new(Owner, Rows[1], 1, start, animate:false);

        public void Dispose() => source.Dispose();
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
