using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using QuickClip.Themes;

namespace QuickClip.NativeUi;

/// <summary>A native gallery sample with independently selectable paint targets.</summary>
internal sealed class NativeThemeSample : Border
{
    private readonly Dictionary<ThemeColor, RoleTarget> targets = [];
    private readonly List<(string Key, Action<Brush> Set)> paints = [];
    private RoleTarget? hoverTarget;
    private ThemeDocument? lastPaint;
    private bool lastHighContrast;
    private bool lastUsedLiveResources;

    internal event Action<ThemeColor, bool>? RoleActivated;
    internal IReadOnlyCollection<ThemeColor> SelectedRoles =>
        targets.Where(pair => pair.Value.Selected).Select(pair => pair.Key).ToArray();

    internal NativeThemeSample()
    {
        AutomationProperties.SetAutomationId(this, "ThemeDraftPreview");
        AutomationProperties.SetName(this, "Native gallery theme sample");
        ClipToBounds = true;
        UseLayoutRounding = true;
        SnapsToDevicePixels = true;
        CornerRadius = new CornerRadius(7);
        BorderThickness = new Thickness(1);
        paints.Add(("Frame", brush => Background = brush));
        paints.Add(("Line", brush => BorderBrush = brush));
        var layout = new Grid();
        layout.RowDefinitions.Add(new RowDefinition { Height = new GridLength(30) });
        layout.RowDefinitions.Add(new RowDefinition { Height = new GridLength(195) });
        Child = layout;

        var title = new DockPanel { Margin = new Thickness(7, 0, 6, 0) };
        var brand = Label("Muninn", "Fg1", 10, FontWeights.Bold);
        brand.Margin = new Thickness(0, 0, 8, 0);
        DockPanel.SetDock(brand, Dock.Left);
        title.Children.Add(brand);
        var caption = Label("−  □  ×", "Fg2", 10);
        DockPanel.SetDock(caption, Dock.Right);
        title.Children.Add(caption);
        var live = Ink(ThemeColor.Disabled, "Disabled", "Replay off", 9);
        live.VerticalAlignment = VerticalAlignment.Center;
        live.Margin = new Thickness(7, 0, 7, 0);
        DockPanel.SetDock(live, Dock.Right);
        title.Children.Add(live);
        var search = Paint(ThemeColor.ElevatedSurface, "Raised", Label("Search clips", "Fg3", 10), new Thickness(5, 0, 5, 0));
        search.Height = 21;
        search.VerticalAlignment = VerticalAlignment.Center;
        Edge(search, new Thickness(1), "Line2");
        title.Children.Add(search);
        layout.Children.Add(Target(ThemeColor.Header, title));

        var body = new Grid();
        body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(31) });
        body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(78) });
        body.ColumnDefinitions.Add(new ColumnDefinition());
        Grid.SetRow(body, 1);
        layout.Children.Add(body);

        var sharedPaint = new Border { CornerRadius = new CornerRadius(7, 0, 0, 0), IsHitTestVisible = false };
        Grid.SetColumn(sharedPaint, 1);
        Grid.SetColumnSpan(sharedPaint, 2);
        body.Children.Add(sharedPaint);
        paints.Add(("WorkspaceSharedPaint", brush => sharedPaint.Background = brush));

        var rail = new StackPanel { Margin = new Thickness(0, 5, 0, 0) };
        var railItem = new Grid { Height = 28 };
        var indicator = new Border { Width = 2, Height = 19, HorizontalAlignment = HorizontalAlignment.Left,
            CornerRadius = new CornerRadius(0, 2, 2, 0) };
        paints.Add(("Fg1", brush => indicator.Background = brush));
        railItem.Children.Add(indicator);
        railItem.Children.Add(RailIcon("M1,3 L12,3 12,12 1,12 Z M4,6 L8,8 4,10 Z", "Fg1"));
        rail.Children.Add(railItem);
        rail.Children.Add(RailIcon("M2,6 L11,6 11,12 2,12 Z M4,6 L4,3 9,3 9,6", "Fg3"));
        body.Children.Add(rail);

        var items = new StackPanel { Margin = new Thickness(4, 6, 4, 0) };
        var sideTitle = Ink(ThemeColor.PrimaryText, "Fg1", "Library", 11, FontWeights.SemiBold);
        sideTitle.Margin = new Thickness(4, 0, 0, 6);
        items.Children.Add(sideTitle);
        var selected = Paint(ThemeColor.Selection, "Raised2", Label("All clips", "Fg1", 10), new Thickness(5, 0, 2, 0));
        selected.Height = 23;
        items.Children.Add(selected);
        var inactive = Ink(ThemeColor.SecondaryText, "Fg2", "Favorites", 10);
        inactive.Height = 23;
        inactive.Margin = new Thickness(4, 0, 0, 0);
        items.Children.Add(inactive);
        var sidebar = Paint(ThemeColor.Sidebar, "WorkspaceSidebar", items);
        sidebar.ClipToBounds = true;
        sidebar.CornerRadius = new CornerRadius(7, 0, 0, 0);
        Edge(sidebar, new Thickness(1, 1, 0, 0));
        Grid.SetColumn(sidebar, 1);
        body.Children.Add(sidebar);

        var main = new StackPanel { Margin = new Thickness(7, 6, 7, 0) };
        var toolbar = new DockPanel { Margin = new Thickness(0, 0, 0, 5) };
        var select = Paint(ThemeColor.Accent, "Accent", Label("Select", "OnAccent", 10), new Thickness(6, 0, 6, 0));
        select.Height = 21;
        DockPanel.SetDock(select, Dock.Right);
        toolbar.Children.Add(select);
        toolbar.Children.Add(Label("Clips", "Fg1", 12, FontWeights.Bold));
        main.Children.Add(toolbar);

        var clip = new StackPanel();
        var thumbnail = new Grid();
        thumbnail.Children.Add(RailIcon("M1,0 L9,5 1,10 Z", "Fg3"));
        var duration = new Border
        {
            Background = ThemeResources.Frozen(Color.FromArgb(199, 10, 10, 12)),
            CornerRadius = new CornerRadius(3), Padding = new Thickness(4, 1, 4, 1),
            Margin = new Thickness(0, 0, 4, 4), HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Bottom,
            Child = new TextBlock { Text = "0:30", FontSize = 9, Foreground = Brushes.White },
        };
        thumbnail.Children.Add(duration);
        var poster = new Border { Height = 62, CornerRadius = new CornerRadius(6), Child = thumbnail };
        paints.Add(("Viewer", brush => poster.Background = brush));
        clip.Children.Add(poster);
        var clipTitle = Label("Example clip", "Fg1", 10, FontWeights.SemiBold);
        clipTitle.Margin = new Thickness(0, 4, 0, 0);
        clip.Children.Add(clipTitle);
        main.Children.Add(clip);

        var controls = new WrapPanel { Margin = new Thickness(0, 5, 0, 0) };
        var panel = Paint(ThemeColor.Surface, "Panel", Label("Panel", "Fg1", 10), new Thickness(5, 2, 5, 2));
        Edge(panel, new Thickness(1));
        panel.Margin = new Thickness(0, 0, 4, 0);
        controls.Children.Add(panel);
        var menu = Paint(ThemeColor.OverlayBackground, "OverlayBackground", Label("Overlay", "Fg1", 10), new Thickness(5, 2, 5, 2));
        Edge(menu, new Thickness(1));
        var hover = Paint(ThemeColor.AccentHover, "AccentHover", Label("Hover", "OnAccent", 10), new Thickness(5, 2, 5, 2));
        var edge = Target(ThemeColor.Border, Label("Edit", "Fg1", 10));
        edge.Padding = new Thickness(5, 2, 5, 2);
        Edge(edge, new Thickness(1));
        menu.Margin = hover.Margin = new Thickness(0, 0, 4, 0);
        controls.Children.Add(menu);
        controls.Children.Add(hover);
        controls.Children.Add(edge);
        main.Children.Add(controls);
        var status = new WrapPanel { Margin = new Thickness(0, 5, 0, 0) };
        foreach (var (role, key, label) in new[]
        {
            (ThemeColor.Success, "Ok", "Saved"), (ThemeColor.Warning, "Warn", "Warning"), (ThemeColor.Danger, "Err", "Error"),
        })
        {
            var ink = Ink(role, key, label, 9);
            ink.Margin = new Thickness(0, 0, 6, 0);
            status.Children.Add(ink);
        }
        main.Children.Add(status);
        var workspace = Paint(ThemeColor.Background, "WorkspaceCanvas", main);
        workspace.ClipToBounds = true;
        workspace.CornerRadius = new CornerRadius(0);
        Edge(workspace, new Thickness(1, 1, 0, 0));
        Grid.SetColumn(workspace, 2);
        body.Children.Add(workspace);
    }

    private void Edge(Border border, Thickness thickness, string key = "Line")
    {
        border.BorderThickness = thickness;
        paints.Add((key, brush => border.BorderBrush = brush));
    }

    private TextBlock Label(string text, string key, double size, FontWeight? weight = null)
    {
        var label = new TextBlock
        {
            Text = text, FontSize = size, FontWeight = weight ?? FontWeights.Normal,
            VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis,
        };
        paints.Add((key, brush => label.Foreground = brush));
        return label;
    }

    private System.Windows.Shapes.Path RailIcon(string geometry, string key)
    {
        var icon = new System.Windows.Shapes.Path
        {
            Data = Geometry.Parse(geometry), StrokeThickness = 1,
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
        };
        paints.Add((key, brush => icon.Stroke = brush));
        return icon;
    }

    private RoleTarget Target(ThemeColor role, UIElement child)
    {
        var target = new RoleTarget(role) { Child = child };
        target.Activated += control => Activate(role, control);
        targets.Add(role, target);
        return target;
    }

    private RoleTarget Paint(ThemeColor role, string key, UIElement child, Thickness padding = default)
    {
        var target = Target(role, child);
        target.Padding = padding;
        paints.Add((key, brush => target.Background = brush));
        return target;
    }

    private RoleTarget Ink(ThemeColor role, string key, string label, double size, FontWeight? weight = null) =>
        Target(role, Label(label, key, size, weight));

    internal void Activate(ThemeColor role, bool control) => RoleActivated?.Invoke(EditableRole(role), control);

    private bool LegacyCanvas => lastPaint is { HeaderPaint: ThemeHeaderPaint.Legacy, SharedBackgroundSidebar: false };

    private ThemeColor EditableRole(ThemeColor role) => role == ThemeColor.Background && LegacyCanvas ? ThemeColor.Surface : role;

    internal void Show(ThemeDocument document, ThemeColor? selection, bool highContrast, Func<string, Brush?>? live = null)
    {
        if (!ReferenceEquals(lastPaint, document) || lastHighContrast != highContrast ||
            live is not null || lastUsedLiveResources)
        {
            lastPaint = document;
            lastHighContrast = highContrast;
            lastUsedLiveResources = live is not null;
            var brushes = NativeThemePreferences.BrushesFor(document, highContrast);
            foreach (var (key, set) in paints)
            {
                var actual = !highContrast ? live?.Invoke(key switch
                {
                    "OverlayBackground" => "OverlayBackgroundBrush",
                    "Disabled" => "DisabledBrush",
                    _ => key,
                }) : null;
                set(actual ?? brushes[key]);
            }
            targets[ThemeColor.Background].SetLabel(EditableRole(ThemeColor.Background));
        }
        foreach (var (role, target) in targets)
            target.SetSelected(selection == EditableRole(role) || LegacyCanvas && selection == ThemeColor.Background && role == ThemeColor.Header ||
                document.SharedBackgroundSidebar && selection is { } selected &&
                    ThemeDocument.IsSharedSurface(selected) && ThemeDocument.OtherSharedSurface(selected) == role);
    }

    protected override void OnMouseMove(System.Windows.Input.MouseEventArgs e)
    {
        base.OnMouseMove(e);
        RoleTarget? target = null;
        for (var visual = e.OriginalSource as Visual; visual is not null && !ReferenceEquals(visual, this);
            visual = VisualTreeHelper.GetParent(visual) as Visual)
            if (visual is RoleTarget hit) { target = hit; break; }
        SetHover(target);
    }

    protected override void OnMouseLeave(System.Windows.Input.MouseEventArgs e)
    {
        base.OnMouseLeave(e);
        SetHover(null);
    }

    private void SetHover(RoleTarget? target)
    {
        if (ReferenceEquals(hoverTarget, target)) return;
        hoverTarget?.SetHovered(false);
        hoverTarget = target;
        hoverTarget?.SetHovered(true);
    }

    private sealed class RoleTarget : Border
    {
        internal event Action<bool>? Activated;
        internal bool Selected { get; private set; }
        private bool hovered;

        internal RoleTarget(ThemeColor role)
        {
            AutomationProperties.SetAutomationId(this, $"ThemePreviewRole:{role}");
            SetLabel(role);
            Focusable = true;
            Background = Brushes.Transparent;
            Cursor = System.Windows.Input.Cursors.Hand;
            CornerRadius = new CornerRadius(3);
        }

        internal void SetLabel(ThemeColor role)
        {
            var label = NativeThemeRoleLabel.Format(role);
            AutomationProperties.SetName(this, "Edit " + label);
            ToolTip = label;
        }

        internal void SetSelected(bool selected)
        {
            if (Selected == selected) return;
            Selected = selected;
            AutomationProperties.SetItemStatus(this, selected ? "Selected" : "");
            InvalidateVisual();
        }

        internal void SetHovered(bool value) { hovered = value; InvalidateVisual(); }

        protected override void OnIsKeyboardFocusedChanged(DependencyPropertyChangedEventArgs e)
        {
            base.OnIsKeyboardFocusedChanged(e);
            InvalidateVisual();
        }

        protected override AutomationPeer OnCreateAutomationPeer() => new RolePeer(this);

        private sealed class RolePeer(RoleTarget owner) : FrameworkElementAutomationPeer(owner), IInvokeProvider
        {
            protected override string GetClassNameCore() => "ThemeColorRole";
            protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.Button;
            public override object? GetPattern(PatternInterface pattern) => pattern == PatternInterface.Invoke ? this : base.GetPattern(pattern);

            public void Invoke()
            {
                if (!IsEnabled()) throw new ElementNotEnabledException();
                owner.Dispatcher.BeginInvoke((Action)(() => owner.Activated?.Invoke(false)));
            }
        }

        protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
        {
            base.OnMouseLeftButtonDown(e);
            Focus();
            e.Handled = true;
            Activated?.Invoke(Keyboard.Modifiers.HasFlag(ModifierKeys.Control));
        }

        protected override void OnKeyDown(System.Windows.Input.KeyEventArgs e)
        {
            base.OnKeyDown(e);
            if (!IsKeyboardFocused || e.Key is not (Key.Enter or Key.Space) || e.IsRepeat) return;
            e.Handled = true;
            Activated?.Invoke(e.KeyboardDevice.Modifiers.HasFlag(ModifierKeys.Control));
        }

        protected override void OnRender(DrawingContext dc)
        {
            base.OnRender(dc);
            if (!(Selected || hovered || IsKeyboardFocused) || ActualWidth <= 2 || ActualHeight <= 2) return;
            double weight = Selected || IsKeyboardFocused ? 2 : 1;
            var brush = TryFindResource("ThemeCardFocusBrush") as Brush ??
                (SystemParameters.HighContrast ? SystemColors.HighlightBrush : ThemeResources.Frozen(Color.FromRgb(166, 205, 255)));
            dc.DrawRectangle(null, new Pen(brush, weight) { DashStyle = Selected ? DashStyles.Solid : DashStyles.Dash },
                new Rect(1, 1, ActualWidth - 2, ActualHeight - 2));
        }
    }
}
