using System.ComponentModel;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Media;
using QuickClip.Themes;
using Card = QuickClip.NativeUi.NativeThemeCardLayout;
using Button = System.Windows.Controls.Button;
using CheckBox = System.Windows.Controls.CheckBox;
using ComboBox = System.Windows.Controls.ComboBox;
using TextBox = System.Windows.Controls.TextBox;

namespace QuickClip.NativeUi;

internal sealed class NativeThemeInspector : StackPanel
{
    private static readonly (string Name, ThemeColor[] Roles)[] RoleGroups =
    [
        ("Surfaces", [ThemeColor.Background, ThemeColor.Surface, ThemeColor.ElevatedSurface, ThemeColor.Sidebar, ThemeColor.Header]),
        ("Text & edges", [ThemeColor.PrimaryText, ThemeColor.SecondaryText, ThemeColor.Disabled, ThemeColor.Border]),
        ("Interaction", [ThemeColor.Accent, ThemeColor.AccentHover, ThemeColor.Selection, ThemeColor.OverlayBackground]),
        ("Status", [ThemeColor.Success, ThemeColor.Warning, ThemeColor.Danger]),
    ];
    private static readonly string[] Descriptions =
    [
        "Workspace canvas, or the shared frame paint in older theme files.", "Clip cards and settings panels.",
        "Raised controls and secondary surfaces.", "The Library panel next to the navigation rail.",
        "The title band and the adjoining navigation rail use this paint.",
        "Main labels, titles and values.", "Supporting labels and metadata.", "Disabled controls and muted indicators.",
        "Dividers and outlines.", "Primary action fill.", "Accent interaction states.", "Selected rows and items.",
        "Menus and overlays.", "Saved and successful states.", "Warnings and cautions.", "Errors and destructive states.",
    ];
    private static readonly ThemeColor[] OrderedRoles = RoleGroups.SelectMany(group => group.Roles).ToArray();

    internal ComboBox Role { get; } = Select("ThemeColorRole", "Color to edit");
    internal CheckBox Link { get; } = Card.Id(Card.Style(new CheckBox { Content = "Link background & sidebar" }, "Check"), "ThemeLinkSurfaces");
    private readonly StackPanel linkGroup;
    internal ComboBox HeaderPaint { get; } = Select("ThemeHeaderPaint", "Header and rail paint source");
    private readonly StackPanel headerLink;
    private readonly TextBlock linkHint = Card.Text("", 11);
    private readonly TextBlock description = Card.Text("");
    private readonly TextBlock baseLabel = Card.Text("Color", 11);
    private readonly TextBlock baseHint = Card.Text("Stop opacity blends over this base color.", 11);
    internal Button Reset { get; } = Card.Button("Reset color", "ResetThemeColor", "Quiet");
    internal TextBox Hex { get; } = Input("ThemeColorHex", "Opaque hex color", 7);
    internal Button Pick { get; } = Card.Button("Choose color", "PickThemeColor");
    private readonly Border baseSwatch = Card.Id(Card.Swatch(27, 23), "ThemeColorSwatch");
    internal ToggleButton Solid { get; } = Mode("Solid", "RemoveThemeGradient");
    internal ToggleButton Gradient { get; } = Mode("Gradient", "AddThemeGradient");
    private readonly Border modes;
    private readonly Button undoSolid = Card.Button("Undo last color change", "UndoThemeSolidEdit");
    internal Button Undo { get; } = Card.Button("Undo", "UndoThemeGradientEdit", "Quiet");
    internal NativeThemeGradientSurface Surface { get; } = new();
    internal StackPanel GradientFields { get; }
    internal TextBox Angle { get; } = Input("ThemeGradientAngle", "Direction in degrees", 3);
    internal ComboBox Stop { get; } = Select("ThemeStopPicker", "Selected stop");
    internal ComboBox Interval { get; } = Select("ThemeIntervalPicker", "Transition interval");
    internal TextBox Position { get; } = Input("ThemeStopPosition", "Stop position percent", 3);
    internal TextBox Opacity { get; } = Input("ThemeStopOpacity", "Stop opacity percent", 3);
    internal TextBox StopHex { get; } = Input("ThemeStopColor", "Stop hex color", 7);
    internal TextBox Midpoint { get; } = Input("ThemeStopMidpoint", "Transition midpoint percent", 2);
    internal TextBox RawStops { get; } = Input("ThemeGradientStops", "Raw stops", 256);
    internal Button ApplyRaw { get; } = Card.Button("Apply raw stops", "UpdateThemeGradient");
    internal Button DiscardRaw { get; } = Card.Button("Discard raw edits", "DiscardThemeRawStops");
    internal Button PickStop { get; } = Card.Button("Choose color", "PickThemeStopColor");
    internal Button ResetMidpoint { get; } = Card.Button("Reset to 50%", "ResetThemeStopMidpoint");
    internal Button AddStop { get; } = Card.Button("+ Add stop", "AddThemeStop");
    internal Button RemoveStop { get; } = Card.Button("Remove", "RemoveThemeStop");
    private readonly Border stopSwatch = Card.Swatch(27, 23);
    private readonly List<(ThemeColor Role, ToggleButton Button, Border Swatch)> chips = [];
    internal event Action<ThemeColor, bool>? RoleRequested;
    internal event Action? UndoRequested;

    internal NativeThemeInspector()
    {
        var view = new ListCollectionView(OrderedRoles);
        view.GroupDescriptions.Add(new RoleGroupDescription());
        Role.ItemsSource = view;
        Role.SetResourceReference(ItemsControl.ItemTemplateProperty, "ThemeCardRoleName");
        Role.Loaded += (_, _) =>
        {
            if (Role.GroupStyle.Count == 0 && TryFindResource("ThemeCardRoleGroup") is GroupStyle style)
                Role.GroupStyle.Add(style);
        };
        Role.FontWeight = FontWeights.SemiBold;
        Role.MinHeight = 34;
        Role.SetResourceReference(Control.BackgroundProperty, "ThemeCardInput");
        var picker = Card.Field("Color to edit", Role);
        var quick = Card.Columns(4,
            Chip(ThemeColor.Background, "Canvas", true), Chip(ThemeColor.Surface, "Panels", true),
            Chip(ThemeColor.Accent, "Accent", true), Chip(ThemeColor.PrimaryText, "Text", true));
        quick.Margin = new Thickness(0, 8, 0, 0);
        var roleControls = new NativeThemeWidthCap(440, Card.Stack(picker, quick));

        linkHint.Margin = new Thickness(21, 5, 0, 15);
        linkGroup = Card.Stack(Card.Divider(8, 10), Link, linkHint);
        HeaderPaint.ItemsSource = new[] { "Original theme layout", "Own color", "Use background paint", "Use sidebar paint" };
        HeaderPaint.MinHeight = 32;
        headerLink = Card.Field("Header and rail paint source", HeaderPaint);
        headerLink.Margin = new Thickness(0, 10, 0, 0);
        modes = new Border
        {
            CornerRadius = new CornerRadius(7), BorderThickness = new Thickness(1), Padding = new Thickness(3),
            Margin = new Thickness(0, 7, 0, 0), Child = Card.Columns(3, Solid, Gradient),
        };
        modes.SetResourceReference(Border.BackgroundProperty, "ThemeCardInput");
        modes.SetResourceReference(Border.BorderBrushProperty, "ThemeCardLine");
        undoSolid.HorizontalAlignment = HorizontalAlignment.Left;
        undoSolid.Margin = new Thickness(0, 8, 0, 0);
        undoSolid.Click += (_, _) => UndoRequested?.Invoke();
        Undo.Click += (_, _) => UndoRequested?.Invoke();

        var baseColor = Card.ColorField(baseLabel, Pick, Hex, baseSwatch);
        baseColor.Margin = new Thickness(0, 10, 0, 0);
        baseHint.Margin = new Thickness(0, 5, 0, 0);

        RawStops.AcceptsReturn = true;
        RawStops.Height = 94;
        RawStops.FontFamily = new FontFamily("Consolas");
        RawStops.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
        var raw = Card.Disclosure("Advanced · raw stops", "ThemeAdvancedStops",
            Card.Stack(Card.Field("Position, HEX, opacity · 2–6 unique stops", RawStops), Card.Buttons(ApplyRaw, DiscardRaw)));
        var stopColor = Card.ColorField(Card.Text("Stop color", 11), PickStop, StopHex, stopSwatch);
        stopColor.Margin = new Thickness(0, 5, 0, 0);
        var stopFields = Card.Stack(Card.Columns(6, Card.Field("Selected stop", Stop),
            Card.Columns(6, Card.Field("Position %", Position), Card.Field("Opacity %", Opacity))), stopColor);
        ResetMidpoint.VerticalAlignment = VerticalAlignment.Bottom;
        var middle = Card.Columns(6, Card.Field("Midpoint %", Midpoint), ResetMidpoint);
        middle.Margin = new Thickness(0, 5, 0, 0);
        var directionAndTransition = Card.Stack(Card.Columns(6, Card.Field("Direction (°)", Angle),
            Card.Field("Transition interval", Interval)), middle);
        var fields = new NativeThemeCardColumns(560, 16, width => width / 2 - 8)
        {
            Margin = new Thickness(0, 4, 0, 0),
            Children = { stopFields, directionAndTransition },
        };
        var actions = Card.Buttons(AddStop, RemoveStop, Undo);
        var heading = Card.Heading("Gradient");
        heading.Margin = new Thickness(0, 0, 12, 4);
        actions.HorizontalAlignment = HorizontalAlignment.Right;
        GradientFields = Card.Id(Card.Stack(Card.Divider(8, 6), Card.Trailing(heading, actions),
            Surface, fields, Card.Divider(5, 0), raw), "ThemeGradientFields");
        description.Margin = new Thickness(0, 3, 0, 0);
        foreach (var element in new UIElement[] { roleControls, linkGroup, headerLink, RoleDisclosure(), Card.Divider(0, 5),
            Card.Trailing(Card.Heading("Adjust color"), Reset), description, modes, undoSolid, baseColor, baseHint })
            Children.Add(element);
    }

    private static ToggleButton Mode(string label, string id) =>
        Card.Id(Card.Style(new ToggleButton { Content = label, MinHeight = 28 }, "Segment"), id);

    private static ComboBox Select(string id, string name) =>
        Card.Id(Card.Style(new ComboBox { MaxDropDownHeight = 330 }, "Combo"), id, name);

    internal static TextBox Input(string id, string name, int length) =>
        Card.Id(Card.Style(new TextBox { MaxLength = length, Height = 32 }, "Field"), id, name);

    private ToggleButton Chip(ThemeColor role, string label, bool quick)
    {
        var swatch = Card.Swatch(quick ? 14 : 20, quick ? 14 : 20);
        var item = Card.Id(Card.Style(new ToggleButton
        {
            Content = Card.SwatchLabel(swatch, label, quick ? 11 : 12, 6),
            HorizontalContentAlignment = HorizontalAlignment.Left, Padding = new Thickness(5, 0, 0, 0),
            MinHeight = quick ? 34 : 30,
        }, quick ? "Chip" : "Mode"), (quick ? "ThemeQuick:" : "ThemeRole:") + role, label);
        item.Click += (_, _) => RoleRequested?.Invoke(role, System.Windows.Input.Keyboard.Modifiers
            .HasFlag(System.Windows.Input.ModifierKeys.Control));
        chips.Add((role, item, swatch));
        return item;
    }

    private Expander RoleDisclosure()
    {
        var search = Input("ThemeRoleSearch", "Find a color", 80);
        var roleList = Card.Stack(Card.Field("Find a color", search));
        var groups = new List<(StackPanel Group, ToggleButton[] Items)>();
        foreach (var (name, roles) in RoleGroups)
        {
            var heading = Card.Heading(name, 11);
            heading.Margin = new Thickness(5, 8, 0, 3);
            var items = roles.Select(r => Chip(r, NativeThemeRoleLabel.Format(r), false)).ToArray();
            var group = Card.Stack(heading);
            foreach (var item in items) group.Children.Add(item);
            groups.Add((group, items));
            roleList.Children.Add(group);
        }
        search.TextChanged += (_, _) =>
        {
            foreach (var (group, items) in groups)
            {
                foreach (var item in items)
                    item.Visibility = System.Windows.Automation.AutomationProperties.GetName(item)
                        .Contains(search.Text.Trim(), StringComparison.OrdinalIgnoreCase) ? Visibility.Visible : Visibility.Collapsed;
                group.Visibility = items.Any(item => item.Visibility == Visibility.Visible) ? Visibility.Visible : Visibility.Collapsed;
            }
        };
        return Card.Disclosure("All 16 colors", "ThemeAllColors", roleList);
    }

    internal void Show(ThemeDocument document, ThemeColor role, bool undoAvailable)
    {
        bool hasGradient = document.Gradients.ContainsKey(role);
        bool canLink = ThemeDocument.IsSharedSurface(role);
        linkGroup.Visibility = canLink ? Visibility.Visible : Visibility.Collapsed;
        Link.IsChecked = document.SharedBackgroundSidebar;
        headerLink.Visibility = role == ThemeColor.Header ? Visibility.Visible : Visibility.Collapsed;
        HeaderPaint.SelectedIndex = (int)document.HeaderPaint;
        Hex.IsEnabled = Pick.IsEnabled = role != ThemeColor.Header ||
            document.HeaderPaint is ThemeHeaderPaint.Independent or ThemeHeaderPaint.Legacy;
        linkHint.Text = document.SharedBackgroundSidebar ? document.HeaderPaint == ThemeHeaderPaint.Independent
                ? "Workspace and sidebar share the same colors and gradient settings."
                : "One continuous paint across both surfaces. Ctrl-click again to unlink."
            : "Or Ctrl-click the other surface in the preview.";
        description.Text = Descriptions[Array.IndexOf(OrderedRoles, role)];
        modes.Visibility = ThemeGradient.Supports(role) ? Visibility.Visible : Visibility.Collapsed;
        Solid.IsChecked = !hasGradient;
        Gradient.IsChecked = hasGradient;
        baseLabel.Text = hasGradient ? "Base color" : "Color";
        baseHint.Visibility = GradientFields.Visibility = hasGradient ? Visibility.Visible : Visibility.Collapsed;
        Undo.IsEnabled = undoAvailable;
        undoSolid.Visibility = undoAvailable && !hasGradient ? Visibility.Visible : Visibility.Collapsed;
        baseSwatch.Background = ThemeResources.Frozen(document.ColorFor(role));
        foreach (var (key, item, swatch) in chips)
        {
            item.IsChecked = role == key;
            var source = key == ThemeColor.Header ? document.HeaderSource : key;
            swatch.Background = document.Gradients.TryGetValue(source, out var paint)
                ? paint.CreateBrush(document.ColorFor(key)) : ThemeResources.Frozen(document.ColorFor(key));
        }
    }

    internal void ShowStop(ThemeGradientStop stop) => stopSwatch.Background = ThemeResources.Frozen(stop.Color);

    private sealed class RoleGroupDescription : GroupDescription
    {
        public override object GroupNameFromItem(object item, int level, CultureInfo culture) =>
            RoleGroups.First(group => group.Roles.Contains((ThemeColor)item)).Name;
    }
}

internal sealed class NativeThemeRoleLabel : IValueConverter
{
    internal static string Format(ThemeColor role) => role switch
    {
        ThemeColor.Header => "Header and rail",
        ThemeColor.Sidebar => "Library sidebar",
        _ => System.Text.RegularExpressions.Regex.Replace(role.ToString(), "([a-z])([A-Z])", "$1 $2"),
    };

    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) =>
        value is ThemeColor role ? Format(role) : "";

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => Binding.DoNothing;
}
