using System.Collections.Specialized;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;

using System.Windows.Input;
using System.Windows.Media;

using System.Windows.Threading;

namespace QuickClip.NativeUi;

/// <summary>Previews an internal reorder without editing its draft until release.</summary>
internal static class NativeLiveReorder
{
    internal const string GripTag = "Muninn.LiveReorderGrip";

    internal enum EndReason { Drop, Cancel, Escape, CaptureLost }

    internal sealed class Grip : Button
    {
        private bool pressed;

        public Grip()
        {
            Width = 28;
            MinHeight = 22;
            Tag = GripTag;
            Cursor = Cursors.Hand;
            Focusable = true;
            IsTabStop = true;
            HorizontalContentAlignment = HorizontalAlignment.Center;
            VerticalContentAlignment = VerticalAlignment.Center;
            Padding = new Thickness(0);
            BorderThickness = new Thickness(1);
            SetResourceReference(FocusVisualStyleProperty,"FocusRing");
            SetResourceReference(ForegroundProperty,"Fg2");
            var frame = new FrameworkElementFactory(typeof(Border));
            frame.SetValue(Border.CornerRadiusProperty,new CornerRadius(4));
            frame.SetBinding(Border.BackgroundProperty,new Binding("Background"){RelativeSource=RelativeSource.TemplatedParent});
            frame.SetBinding(Border.BorderBrushProperty,new Binding("BorderBrush"){RelativeSource=RelativeSource.TemplatedParent});
            frame.SetBinding(Border.BorderThicknessProperty,new Binding("BorderThickness"){RelativeSource=RelativeSource.TemplatedParent});
            var presenter=new FrameworkElementFactory(typeof(ContentPresenter));
            presenter.SetValue(HorizontalAlignmentProperty,HorizontalAlignment.Center);
            presenter.SetValue(VerticalAlignmentProperty,VerticalAlignment.Center);
            frame.AppendChild(presenter);
            var hitSurface=new FrameworkElementFactory(typeof(Border));
            hitSurface.SetValue(Border.BackgroundProperty,Brushes.Transparent);
            hitSurface.AppendChild(frame);
            Template=new ControlTemplate(typeof(Button)){VisualTree=hitSurface};
            ToolTip = "Drag to reorder";
            AutomationProperties.SetName(this, "Drag to reorder");
            AutomationProperties.SetHelpText(this,"Hold and drag, or use the nearby move arrow buttons.");
            var dots=new UniformGrid{Rows=3,Columns=2,IsHitTestVisible=false};
            for(int i=0;i<6;i++)
            {
                var dot=new System.Windows.Shapes.Ellipse{Width=2.5,Height=2.5,Margin=new Thickness(1.5)};
                dot.SetResourceReference(System.Windows.Shapes.Shape.FillProperty,"Fg2");
                dots.Children.Add(dot);
            }
            Content=dots;
            MouseEnter += (_, _) => Refresh();
            MouseLeave += (_, _) => Refresh();
            Refresh();
        }

        internal void SetPressed(bool value)
        {
            pressed = value;
            Refresh();
        }

        private void Refresh()
        {
            Cursor=pressed?Cursors.SizeNS:Cursors.Hand;
            if (pressed) SetResourceReference(BackgroundProperty, "Press");
            else if (IsMouseOver) SetResourceReference(BackgroundProperty, "Raised2");
            else SetResourceReference(BackgroundProperty,"Raised");
            SetResourceReference(BorderBrushProperty,"Line2");
        }
    }

    internal static Button IconAction(Button button, string glyph, string label, bool destructive = false)
    {
        button.Content = glyph;
        button.MinWidth = 32;
        button.ToolTip = label;
        AutomationProperties.SetName(button, label);
        if (destructive)
        {
            var icon = new TextBlock { Text = glyph };
            icon.SetResourceReference(TextBlock.ForegroundProperty, "Err");
            button.Content = icon;
        }
        return button;
    }

    internal static void KeyboardMove(UIElement owner, Action<int> move)
    {
        owner.PreviewKeyDown += (_, e) =>
        {
            int delta = KeyboardDelta(e.Key == Key.System ? e.SystemKey : e.Key, Keyboard.Modifiers);
            if (delta == 0) return;
            e.Handled = true;
            if(owner is ListBox list && e.OriginalSource is DependencyObject source &&
                ItemsControl.ContainerFromElement(list,source) is ListBoxItem row) row.IsSelected=true;
            move(delta);
        };
    }

    internal static int KeyboardDelta(Key key, ModifierKeys modifiers) =>
        modifiers == ModifierKeys.Alt ? key == Key.Up ? -1 : key == Key.Down ? 1 : 0 : 0;

    internal static void Attach(ListBox list, Action begin, Action<int, int> move, Action<bool> finish,
        Func<bool>? canStart = null, bool installTemplate = true, Func<int,bool>? canMoveIndex = null)
    {
        if (installTemplate)
        {
            var root = new FrameworkElementFactory(typeof(DockPanel));
            var grip = new FrameworkElementFactory(typeof(Grip));
            grip.SetValue(DockPanel.DockProperty, Dock.Right);
            root.AppendChild(grip);
            var text = new FrameworkElementFactory(typeof(TextBlock));
            text.SetBinding(TextBlock.TextProperty, new Binding("."));
            text.SetValue(TextBlock.VerticalAlignmentProperty, VerticalAlignment.Center);
            text.SetValue(TextBlock.TextTrimmingProperty, TextTrimming.CharacterEllipsis);
            root.AppendChild(text);
            list.ItemTemplate = new DataTemplate { VisualTree = root };
        }
        list.HorizontalContentAlignment = HorizontalAlignment.Stretch;
        ScrollViewer.SetHorizontalScrollBarVisibility(list, ScrollBarVisibility.Disabled);
        // These reorder surfaces contain bounded settings rows or explicit project/montage items.
        // Physical scrolling keeps card geometry stable and avoids recycling a translated container.
        ScrollViewer.SetCanContentScroll(list,false);
        VirtualizingPanel.SetIsVirtualizing(list,false);
        FrameworkElement? Row(DependencyObject? source) => source == null ? null : ItemsControl.ContainerFromElement(list, source) as ListBoxItem;
        Hook(list, e =>
        {
            var source = e.OriginalSource as DependencyObject;
            var row = Row(source);
            if (row == null) return default;
            var grip = FindGrip(source, row) ?? GripAt(row, e.GetPosition(row));
            int index=list.ItemContainerGenerator.IndexFromContainer(row);
            return grip == null || canMoveIndex?.Invoke(index)==false ? default : (row, grip, index);
        }, () => ListRows(list).Where(slot=>canMoveIndex?.Invoke(slot.Index)!=false), () => FindDescendant<ScrollViewer>(list),
        () => canStart?.Invoke() != false, begin, move, finish);
    }

    // Rich audio cards retain their actual controls while their order previews.
    internal static void AttachCards(StackPanel panel, IReadOnlyDictionary<UIElement, FrameworkElement> grips,
        Func<bool> canStart, Action<int, int> commit, Action? begin = null, Action<bool>? finish = null)
    {
        Hook(panel, e =>
        {
            var source = e.OriginalSource as DependencyObject;
            foreach (var pair in grips)
                if (pair.Key is FrameworkElement row && FindGrip(source, row) is Grip grip && grip == pair.Value)
                    return (row, grip, panel.Children.IndexOf(row));
            return default;
        }, () => panel.Children.OfType<FrameworkElement>().Select((row, index) => (row, index)),
        () => FindAncestor<ScrollViewer>(panel), canStart, () => begin?.Invoke(),
        commit, accepted => finish?.Invoke(accepted));
    }

    private static IEnumerable<(FrameworkElement Row, int Index)> ListRows(ListBox list)
    {
        // Enumerate only realized containers, including after scrolling a virtualizing list.
        var host = FindDescendant<ItemsPresenter>(list);
        if (host == null || VisualTreeHelper.GetChildrenCount(host) == 0 ||
            VisualTreeHelper.GetChild(host, 0) is not Panel panel) yield break;
        foreach (var row in panel.Children.OfType<ListBoxItem>())
            yield return (row, list.ItemContainerGenerator.IndexFromContainer(row));
    }

    private static void Hook(FrameworkElement owner,
        Func<MouseButtonEventArgs, (FrameworkElement? Row, Grip? Grip, int Index)> hit,
        Func<IEnumerable<(FrameworkElement Row, int Index)>> rows, Func<ScrollViewer?> findScroll,
        Func<bool> canStart, Action begin, Action<int, int> commit, Action<bool> finish)
    {
        var items = (owner as ListBox)?.Items as INotifyCollectionChanged;
        FrameworkElement? pending = null;
        Grip? pressed = null;
        ReorderPreview? preview = null;
        ScrollContentPresenter? viewport = null;
        var observedScrolls = new List<(ScrollViewer Viewer, ScrollContentPresenter Viewport)>();
        Point start = default;
        int from = -1;
        var timer = new DispatcherTimer(DispatcherPriority.Input, owner.Dispatcher)
        {
            Interval = TimeSpan.FromMilliseconds(16)
        };
        timer.Tick += (_, _) =>
        {
            if (!canStart()) { End(EndReason.Cancel); return; }
            if (!DropBounds().Contains(Mouse.GetPosition(owner))) return;
            foreach (var (viewer, presenter) in observedScrolls)
            {
                var point = Mouse.GetPosition(presenter);
                if (!new Rect(presenter.RenderSize).Contains(point)) continue;
                double edge = Math.Min(48, presenter.ActualHeight / 4);
                if (edge <= 0) continue;
                double step = point.Y < edge ? -Math.Clamp((edge - point.Y) / edge, 0, 1) * 14 :
                    point.Y > presenter.ActualHeight - edge ?
                        Math.Clamp((point.Y - (presenter.ActualHeight - edge)) / edge, 0, 1) * 14 : 0;
                double next = Math.Clamp(viewer.VerticalOffset + step, 0, viewer.ScrollableHeight);
                if (next == viewer.VerticalOffset) continue;
                viewer.ScrollToVerticalOffset(next);
                break;
            }
        };
        void End(EndReason reason)
        {
            if (pending == null) return;
            pending.SizeChanged -= GeometryChanged;
            pending.Unloaded -= RowUnloaded;
            pending = null;
            var completed = preview;
            preview = null;
            InputManager.Current.PreProcessInput -= DuringGesture;
            if (items != null) items.CollectionChanged -= ItemsChanged;
            foreach (var (viewer, presenter) in observedScrolls)
            {
                viewer.ScrollChanged -= Scrolled;
                presenter.SizeChanged -= GeometryChanged;
            }
            observedScrolls.Clear();
            viewport = null;
            timer.Stop();
            pressed?.SetPressed(false);
            pressed = null;
            if (owner.IsMouseCaptured) owner.ReleaseMouseCapture();
            Mouse.UpdateCursor();
            if (completed != null)
                completed.Complete(reason == EndReason.Drop && !canStart() ? EndReason.Cancel : reason, commit, finish);
        }

        void ItemsChanged(object? sender, NotifyCollectionChangedEventArgs e) => End(EndReason.Cancel);
        void RowUnloaded(object sender, RoutedEventArgs e) => End(EndReason.Cancel);
        // Cancel on a changed layout slot instead of resizing the held card.
        void GeometryChanged(object sender, SizeChangedEventArgs e)
        {
            if (preview != null) End(EndReason.Cancel);
        }
        owner.SizeChanged += GeometryChanged;

        void DuringGesture(object sender, PreProcessInputEventArgs e)
        {
            if (e.StagingItem.Input is not KeyEventArgs key || key.RoutedEvent != Keyboard.PreviewKeyDownEvent) return;
            key.Handled = true;
            e.Cancel();
            if (key.Key == Key.Escape) End(EndReason.Escape);
        }

        Rect DropBounds() => VisibleDropBounds(owner, viewport);

        void Update(Point point)
        {
            if (preview == null) return;
            if (!canStart()) { End(EndReason.Cancel); return; }
            if (!preview.Update(point, rows(), DropBounds())) End(EndReason.Cancel);
        }

        void Scrolled(object sender, ScrollChangedEventArgs e)
        {
            // ScrollChanged bubbles from nested viewers; react once to each
            // observed viewer, including a surrounding Settings page.
            if (e.OriginalSource == sender) Update(Mouse.GetPosition(owner));
        }

        void ObserveScroll(ScrollViewer viewer)
        {
            if (observedScrolls.Any(entry => entry.Viewer == viewer) ||
                FindDescendant<ScrollContentPresenter>(viewer) is not { } presenter) return;
            observedScrolls.Add((viewer, presenter));
            viewer.ScrollChanged += Scrolled;
            presenter.SizeChanged += GeometryChanged;
        }

        owner.QueryCursor += (_,e)=>{if(pending!=null){e.Cursor=Cursors.SizeNS;e.Handled=true;}};
        owner.PreviewMouseLeftButtonDown += (_, e) =>
        {
            if (pending != null || !canStart()) return;
            var (row, grip, index) = hit(e);
            if (row == null || grip == null || index < 0 ||
                !rows().Any(slot => slot.Index >= 0 && slot.Index != index && slot.Row != row) ||
                !owner.CaptureMouse()) return;
            pending = row;
            pending.SizeChanged += GeometryChanged;
            pending.Unloaded += RowUnloaded;
            pressed = grip;
            from = index;
            start = e.GetPosition(owner);
            pressed.SetPressed(true);Mouse.UpdateCursor();
            InputManager.Current.PreProcessInput += DuringGesture;
            if (items != null) items.CollectionChanged += ItemsChanged;
            e.Handled = true;
        };
        owner.PreviewMouseMove += (_, e) =>
        {
            if (pending == null) return;
            e.Handled = true;
            if (e.LeftButton != MouseButtonState.Pressed || !canStart()) { End(EndReason.Cancel); return; }
            var point = e.GetPosition(owner);
            if (preview == null)
            {
                if (Math.Abs(point.Y - start.Y) < SystemParameters.MinimumVerticalDragDistance &&
                    Math.Abs(point.X - start.X) < SystemParameters.MinimumHorizontalDragDistance) return;
                if (!rows().Any(slot => slot.Row == pending && slot.Index == from))
                {
                    End(EndReason.Cancel);
                    return;
                }
                try
                {
                    preview = new ReorderPreview(owner, pending, from, start);
                    begin();
                }
                catch { End(EndReason.Cancel); throw; }
                if (pending == null) return; // begin may synchronously replace the source.
                if (findScroll() is { } scroll)
                {
                    viewport = FindDescendant<ScrollContentPresenter>(scroll);
                    ObserveScroll(scroll);
                }
                for (var parent = Parent(owner); parent != null; parent = Parent(parent))
                    if (parent is ScrollViewer outer) ObserveScroll(outer);
                if (observedScrolls.Count > 0) timer.Start();
            }
            Update(point);
        };
        owner.PreviewMouseLeftButtonUp += (_, e) =>
        {
            if (pending == null) return;
            e.Handled = true;
            var point = e.GetPosition(owner);
            bool accept = DropBounds().Contains(point);
            if (accept) Update(point);
            End(accept ? EndReason.Drop : EndReason.Cancel);
        };
        owner.LostMouseCapture += (_, e) => { if (e.OriginalSource == owner) End(EndReason.CaptureLost); };
        owner.Unloaded += (_, _) => End(EndReason.Cancel);
        owner.IsVisibleChanged += (_, _) => { if (!owner.IsVisible) End(EndReason.Cancel); };
        owner.IsEnabledChanged += (_, _) => { if (!owner.IsEnabled) End(EndReason.Cancel); };
    }

    internal static Rect VisibleDropBounds(FrameworkElement owner, ScrollContentPresenter? viewport)
    {
        var bounds = new Rect(owner.RenderSize);
        if (viewport != null)
            bounds.Intersect(viewport.TransformToVisual(owner).TransformBounds(new Rect(viewport.RenderSize)));
        for (var parent = Parent(owner); parent != null; parent = Parent(parent))
            if (parent is ScrollContentPresenter outer)
                bounds.Intersect(outer.TransformToVisual(owner).TransformBounds(new Rect(outer.RenderSize)));
        return bounds;
    }

    // Move the actual row in its existing items panel. Render transforms retain
    // its layout slot and all live controls without a bitmap or opacity change.
    internal sealed class ReorderPreview : IDisposable
    {
        private readonly FrameworkElement owner;
        private readonly FrameworkElement lifted;
        private readonly int from;
        private readonly Rect initial;
        private readonly double grabOffset;
        private readonly double extent;
        private readonly int originalZ;
        private readonly bool hadLocalZ;
        private readonly Border? surface;
        private readonly Brush? originalBackground;
        private readonly bool hadLocalBackground;
        private sealed class ShiftState(Transform original, TranslateTransform offset, bool hadLocal)
        {
            internal Transform Original = original;
            internal TranslateTransform Offset = offset;
            internal bool HadLocal = hadLocal;
            internal double Target;
        }
        private readonly Dictionary<FrameworkElement, ShiftState> shifted = new();
        private readonly LayoutMotion motion = new();
        private readonly bool animate;
        private bool completed, disposed;

        internal int Target { get; private set; }
        internal Rect LiftedBounds { get; private set; }

        internal ReorderPreview(FrameworkElement owner, FrameworkElement row, int from, Point start, bool animate = true)
        {
            this.owner = owner;
            lifted = row;
            this.animate = animate;
            this.from = Target = from;
            initial = LiftedBounds = Bounds(row);
            grabOffset = start.Y - initial.Top;
            extent = Math.Max(row.ActualHeight, LayoutInformation.GetLayoutSlot(row).Height);
            originalZ = Panel.GetZIndex(row);
            hadLocalZ = row.ReadLocalValue(Panel.ZIndexProperty) != DependencyProperty.UnsetValue;
            row.SetCurrentValue(Panel.ZIndexProperty, int.MaxValue);

            // Transparent list templates need an opaque backing during overlap;
            // retain their tint, border and actual content template.
            if (row is ListBoxItem item)
            {
                surface = item.Template?.FindName("Surface", item) as Border
                    ?? item.Template?.FindName("Card", item) as Border
                    ?? (VisualTreeHelper.GetChildrenCount(item) > 0 ? VisualTreeHelper.GetChild(item, 0) as Border : null);
                if (surface != null)
                {
                    originalBackground = surface.Background;
                    hadLocalBackground = surface.ReadLocalValue(Border.BackgroundProperty) != DependencyProperty.UnsetValue;
                    var baseBrush = owner.TryFindResource("Raised") as Brush ?? SystemColors.WindowBrush;
                    var drawing = new DrawingGroup();
                    var unit = new RectangleGeometry(new Rect(0, 0, 1, 1));
                    drawing.Children.Add(new GeometryDrawing(baseBrush, null, unit));
                    if (originalBackground != null)
                        drawing.Children.Add(new GeometryDrawing(originalBackground, null, unit));
                    surface.SetCurrentValue(Border.BackgroundProperty, new DrawingBrush(drawing) { Stretch = Stretch.Fill });
                }
            }
        }

        internal bool Update(Point point, IEnumerable<(FrameworkElement Row, int Index)> rows, Rect? visibleBounds = null)
        {
            if (completed || disposed) return false;
            owner.UpdateLayout();
            if (disposed) return false;
            var slots = rows.Where(slot => slot.Index >= 0).Select(slot =>
                (slot.Row, slot.Index, Bounds(slot.Row))).ToArray();
            var source = slots.FirstOrDefault(slot => slot.Index == from && slot.Row == lifted);
            if (source.Row == null || !slots.Any(slot => slot.Index != from && slot.Row != lifted) ||
                Math.Abs(source.Item3.Width - initial.Width) > .01 ||
                Math.Abs(source.Item3.Height - initial.Height) > .01 ||
                Math.Abs(source.Item3.Left - initial.Left) > .01) return false;

            var visible = visibleBounds ?? new Rect(owner.RenderSize);
            if (visible.IsEmpty || visible.Width <= 0 || visible.Height <= 0) return false;

            Target = from;
            foreach (var (_, index, bounds) in slots)
            {
                double center = bounds.Top + bounds.Height / 2;
                if (index < from && point.Y <= center) Target = Math.Min(Target, index);
                if (index > from && point.Y >= center) Target = Math.Max(Target, index);
            }
            foreach (var row in shifted.Keys.Where(row => !slots.Any(slot => slot.Row == row)).ToArray())
                RestoreShift(row);
            foreach (var (row, index, _) in slots)
            {
                if (row == lifted) continue;
                double offset = index > from && index <= Target ? -extent :
                    index < from && index >= Target ? extent : 0;
                Shift(row, offset);
            }

            // Original x/width, vertical pointer grip offset, viewport bounds.
            // An oversized row retains its size rather than shrinking.
            // Subtract the heights first: (Top + Height) - Height can round below Top.
            // Ordering the actual computed endpoints also covers oversized rows.
            double otherEdge = visible.Top + (visible.Height - initial.Height);
            double top = Math.Clamp(point.Y - grabOffset,
                Math.Min(visible.Top, otherEdge), Math.Max(visible.Top, otherEdge));
            Shift(lifted, top - source.Item3.Top, immediate: true);
            LiftedBounds = new Rect(initial.Left, top, initial.Width, initial.Height);
            owner.UpdateLayout();
            return !disposed;
        }

        private Rect Bounds(FrameworkElement row)
        {
            var rect = row.TransformToVisual(owner).TransformBounds(new Rect(row.RenderSize));
            if (shifted.TryGetValue(row, out var state)) rect.Offset(0, -state.Offset.Y);
            return rect;
        }

        private void Shift(FrameworkElement row, double offset, bool immediate = false)
        {
            if (!shifted.TryGetValue(row, out var state))
            {
                if (offset == 0) return;
                var translate = new TranslateTransform();
                state = new ShiftState(row.RenderTransform, translate, row.ReadLocalValue(UIElement.RenderTransformProperty) != DependencyProperty.UnsetValue);
                shifted.Add(row, state);
                var group = new TransformGroup();
                group.Children.Add(state.Original);
                group.Children.Add(translate);
                row.SetCurrentValue(UIElement.RenderTransformProperty, group);
            }
            if (state.Target == offset) return;
            state.Target = offset;
            motion.Animate(row, state.Offset.Y, offset, value => state.Offset.Y = value,
                ms: !immediate && animate ? 110 : 0);
        }

        private void RestoreShift(FrameworkElement row)
        {
            if (!shifted.Remove(row, out var state)) return;
            motion.Cancel(row);
            if (state.HadLocal) row.SetCurrentValue(UIElement.RenderTransformProperty, state.Original);
            else row.ClearValue(UIElement.RenderTransformProperty);
        }

        internal void Complete(EndReason reason, Action<int, int> commit, Action<bool> finish)
        {
            if (completed || disposed) return;
            completed = true;
            Dispose();
            bool committed = false;
            try
            {
                if (reason == EndReason.Drop && from != Target)
                {
                    commit(from, Target);
                    committed = true;
                }
            }
            finally { finish(committed); }
        }

        public void Dispose()
        {
            if (disposed) return;
            disposed = true;
            foreach (var row in shifted.Keys.ToArray()) RestoreShift(row);
            if (hadLocalZ) lifted.SetCurrentValue(Panel.ZIndexProperty, originalZ);
            else lifted.ClearValue(Panel.ZIndexProperty);
            if (surface != null)
            {
                if (hadLocalBackground) surface.SetCurrentValue(Border.BackgroundProperty, originalBackground);
                else surface.ClearValue(Border.BackgroundProperty);
            }
            owner.UpdateLayout();
        }
    }

    private static DependencyObject? Parent(DependencyObject element) => element is Visual
        ? VisualTreeHelper.GetParent(element) : (element as FrameworkContentElement)?.Parent;

    internal static Grip? FindGrip(DependencyObject? element, DependencyObject container)
    {
        while (element != null && element != container)
        {
            if (element is Grip { Tag: string tag } grip && tag == GripTag) return grip;
            element = Parent(element);
        }
        return null;
    }

    // Custom rows may have a transparent area around the grip glyph with no hit-test surface.
    internal static Grip? GripAt(FrameworkElement row, Point point)
    {
        var grip = FindDescendant<Grip>(row);
        return grip != null && grip.IsVisible && grip.IsHitTestVisible && new Rect(row.RenderSize).Contains(point) &&
            grip.TransformToAncestor(row).TransformBounds(new Rect(grip.RenderSize)).Contains(point) ? grip : null;
    }

    private static T? FindDescendant<T>(DependencyObject root) where T : DependencyObject
    {
        if (root is T match) return match;
        for (int index = 0; index < VisualTreeHelper.GetChildrenCount(root); index++)
            if (FindDescendant<T>(VisualTreeHelper.GetChild(root, index)) is T child) return child;
        return null;
    }

    private static T? FindAncestor<T>(DependencyObject root) where T : DependencyObject
    {
        for (var parent = Parent(root); parent != null; parent = Parent(parent))
            if (parent is T match) return match;
        return null;
    }
}
