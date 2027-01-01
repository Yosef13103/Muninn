using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Animation;
using Panel = System.Windows.Controls.Panel;
using ShapePath = System.Windows.Shapes.Path;

namespace Muninn.NativeUi;

// A2 layout: one card per setting, and at most one "Advanced" chevron per category. The chevron holds technical tuning
// only. A technical setting that was changed from its default, or that needs attention, is shown without opening it.
internal sealed partial class NativeSettingsView
{
    /// <summary>Why a technical group may be shown while Advanced is closed.</summary>
    private sealed record TechnicalState(Func<bool> Customized, Func<bool>? Problem, Border Chip, TextBlock ChipText)
    {
        /// <summary>Shown outside Advanced for the rest of this visit, so undoing a change never removes the control being used.</summary>
        public bool Surfaced { get; set; }
    }

    /// <summary>The Advanced area of one category: surfaced technical groups, the chevron, then the remaining ones.</summary>
    private sealed record AdvancedArea(
        StackPanel Root, StackPanel Surfaced, ToggleButton Toggle, TextBlock Summary, RotateTransform Chevron, StackPanel Body)
    {
        public List<GroupUi> Groups { get; } = new();
    }

    private static AppSettings? settingDefaults;
    private static AppSettings SettingDefaults => settingDefaults ??= new();

    private readonly List<(SectionUi Section, FrameworkElement Note)> overrideNotes = new();
    private bool filtering;
    private bool encoderNeedsAttention;

    /// <summary>Categories whose settings share one surface per group. Camera, audio and notifications keep composed cards.</summary>
    private static bool RowCards(string key) => key is "recording" or "quality" or "capture" or "hotkeys" or "storage"
        or "sharing" or "general" or "appearance" or "status" or "diagnostics" or "labs";

    /// <summary>
    /// A group of technical tuning, placed in the category's Advanced area. <paramref name="label"/> is the group name used
    /// by search and jump results; <paramref name="title"/> is the heading shown on the page.
    /// </summary>
    private GroupUi TechnicalGroup(SectionUi section, string label, string title, Func<bool> customized, Func<bool>? problem = null)
    {
        var area = section.Advanced ??= CreateAdvancedArea(section);
        var group = Group(section, label, showHeading: false);
        section.Root.Children.Remove(group.Root);
        area.Body.Children.Add(group.Root);
        area.Groups.Add(group);

        var heading = GroupHeading(title);
        heading.Margin = new Thickness(0);
        var chip = Chip("");
        var words = new WrapPanel { Margin = GroupHeadingMargin };
        words.Children.Add(heading);
        words.Children.Add(chip);
        ((Panel)group.Root).Children.Insert(0, words);

        group.Expansion = area.Toggle;
        group.Technical = new TechnicalState(customized, problem, chip, (TextBlock)chip.Child);
        return group;
    }

    private AdvancedArea CreateAdvancedArea(SectionUi section)
    {
        string name = SettingsLayoutText.Format("layout.advanced.name", section.Title);
        var turn = new RotateTransform();
        var chevron = new ShapePath
        {
            Data = Geometry.Parse("M5,2 L10,7 L5,12"), Width = 14, Height = 14, StrokeThickness = 1.6,
            StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round, StrokeLineJoin = PenLineJoin.Round,
            VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0),
            RenderTransform = turn, RenderTransformOrigin = new Point(.5, .5), IsHitTestVisible = false,
        };
        // Inherits the button foreground so hover and high-contrast colours apply.
        var title = new TextBlock
        {
            Text = SettingsLayoutText.Get("layout.advanced.title"), FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center,
        };
        var summary = Text("", "Fg3", 12, FontWeights.Normal);
        summary.TextWrapping = TextWrapping.NoWrap;
        summary.TextTrimming = TextTrimming.CharacterEllipsis;
        summary.VerticalAlignment = VerticalAlignment.Center;
        summary.Margin = new Thickness(12, 0, 0, 0);
        var content = new DockPanel();
        DockPanel.SetDock(chevron, Dock.Left);
        DockPanel.SetDock(title, Dock.Left);
        content.Children.Add(chevron);
        content.Children.Add(title);
        content.Children.Add(summary);

        var toggle = new ToggleButton { Content = content, IsChecked = false };
        toggle.SetResourceReference(StyleProperty, "SidebarButton");
        toggle.Height = double.NaN; // large text must grow the row
        toggle.MinHeight = 40;
        toggle.Margin = new Thickness(0, 4, 0, 8);
        chevron.SetBinding(System.Windows.Shapes.Shape.StrokeProperty,
            new System.Windows.Data.Binding(nameof(Foreground)) { Source = toggle });
        // Video quality keeps the ID its Advanced area has always had.
        AutomationProperties.SetAutomationId(toggle, section.Key == "quality" ? "AdvancedEncodingExpansion" : "SettingsAdvanced:" + section.Key);
        AutomationProperties.SetName(toggle, name);

        var surfaced = new StackPanel();
        var body = new StackPanel();
        var root = new StackPanel();
        root.Children.Add(surfaced);
        root.Children.Add(toggle);
        root.Children.Add(body);
        section.Root.Children.Add(root);
        var area = new AdvancedArea(root, surfaced, toggle, summary, turn, body);

        void Changed(bool open)
        {
            TurnChevron(area, open);
            if (filtering) return; // the filter in progress places the rows itself
            RefreshTechnical(section);
            if (open) Reveal(body);
        }
        // An open area is a heading, not a selected category, so it takes the card colour instead of the selection colour.
        toggle.Checked += (_, _) => { toggle.SetResourceReference(BackgroundProperty, "Raised"); Changed(true); };
        toggle.Unchecked += (_, _) => { toggle.ClearValue(BackgroundProperty); Changed(false); };
        return area;
    }

    private static void TurnChevron(AdvancedArea area, bool open)
    {
        double angle = open ? 90 : 0;
        if (LayoutMotion.ReducedMotion || !area.Toggle.IsVisible)
        {
            area.Chevron.BeginAnimation(RotateTransform.AngleProperty, null);
            area.Chevron.Angle = angle;
        }
        else
            area.Chevron.BeginAnimation(RotateTransform.AngleProperty, new DoubleAnimation(angle, TimeSpan.FromMilliseconds(140))
                { EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut } });
    }

    private static void Reveal(FrameworkElement body)
    {
        if (LayoutMotion.ReducedMotion || !body.IsVisible) return;
        body.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(140)) { FillBehavior = FillBehavior.Stop });
    }

    /// <summary>The Advanced area and the per-game note close a category, whatever order its groups were built in.</summary>
    private void FinishSections()
    {
        foreach (var section in sections)
        {
            if (section.Advanced is { } area)
            {
                section.Root.Children.Remove(area.Root);
                section.Root.Children.Add(area.Root);
            }
            if (openGames != null && section.Key is "recording" or "quality" or "capture" or "audio") AddOverrideNote(section);
        }
    }

    // A game's own settings win over these pages. The note is navigation only; it reads no game profile.
    private void AddOverrideNote(SectionUi section)
    {
        if (openGames == null) return;
        var words = SubText(SettingsLayoutText.Get("layout.games.note"));
        words.VerticalAlignment = VerticalAlignment.Center;
        var open = new System.Windows.Controls.Button
        {
            Content = SettingsLayoutText.Get("layout.games.open"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 0, 0),
        };
        open.SetResourceReference(StyleProperty, "SmallTextActionButton");
        AutomationProperties.SetAutomationId(open, "SettingsGameOverrides:" + section.Key);
        AutomationProperties.SetName(open, SettingsLayoutText.Get("layout.games.open"));
        AutomationProperties.SetHelpText(open, SettingsLayoutText.Get("layout.games.note"));
        open.Click += (_, _) => openGames?.Invoke();
        var row = new DockPanel { Margin = new Thickness(2, 6, 2, 0) };
        DockPanel.SetDock(open, Dock.Right);
        row.Children.Add(open);
        row.Children.Add(words);
        section.Root.Children.Add(row);
        overrideNotes.Add((section, row));
    }

    /// <summary>Forgets what an earlier visit surfaced. Each visit starts from the values in effect.</summary>
    private void ResetSurfaced()
    {
        foreach (var section in sections)
            foreach (var group in section.Advanced?.Groups ?? [])
                group.Technical!.Surfaced = false;
    }

    /// <summary>Updates one group's state chip and whether it is shown with Advanced closed.</summary>
    private static void UpdateTechnicalState(GroupUi group)
    {
        if (group.Technical is not { } state) return;
        bool problem = state.Problem?.Invoke() == true;
        bool customized = state.Customized();
        state.Surfaced |= problem || customized;
        state.Chip.Visibility = problem || customized ? Visibility.Visible : Visibility.Collapsed;
        state.ChipText.Text = SettingsLayoutText.Get(problem ? "layout.chip.problem" : "layout.chip.changed");
        state.ChipText.SetResourceReference(TextBlock.ForegroundProperty, problem ? "Warn" : "Fg2");
    }

    private static bool TechnicalShown(GroupUi group) =>
        group.Technical is not { } state || state.Surfaced || group.Expansion?.IsChecked == true;

    /// <summary>Places surfaced groups above the chevron, lists what is still hidden, and hides an empty chevron.</summary>
    private void UpdateAdvancedArea(SectionUi section, bool searching, bool inCategory)
    {
        foreach (var (owner, note) in overrideNotes)
            if (ReferenceEquals(owner, section))
                note.Visibility = !searching && selected == section.Key ? Visibility.Visible : Visibility.Collapsed;
        if (section.Advanced is not { } area) return;
        foreach (var group in area.Groups)
        {
            var target = group.Technical!.Surfaced ? area.Surfaced : area.Body;
            // Moving a card would drop keyboard focus, so a card in use stays where it is until the next visit.
            if (ReferenceEquals(group.Root.Parent, target) || group.Root.IsKeyboardFocusWithin) continue;
            ((Panel)group.Root.Parent).Children.Remove(group.Root);
            target.Children.Insert(area.Groups.TakeWhile(g => !ReferenceEquals(g, group)).Count(g => ReferenceEquals(g.Root.Parent, target)), group.Root);
        }
        var hidden = area.Groups.Where(g => !g.Technical!.Surfaced).SelectMany(g => g.Rows)
            .Where(r => r.Available?.Invoke() != false).Select(r => DisplayLabel(r.Label ?? "")).Where(l => l.Length > 0).ToArray();
        area.Toggle.Visibility = !searching && inCategory && hidden.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        bool open = area.Toggle.IsChecked == true;
        string names = string.Join(" · ", hidden.Take(3));
        area.Summary.Text = open ? "" : names;
        AutomationProperties.SetHelpText(area.Toggle, names);
        AutomationProperties.SetItemStatus(area.Toggle, SettingsLayoutText.Get(open ? "layout.advanced.open" : "layout.advanced.closed"));
    }

    /// <summary>Re-evaluates technical rows after a change or a chevron click. Not a category transition: nothing else is filtered.</summary>
    private void RefreshTechnical(SectionUi section)
    {
        if (section.Advanced is not { } area || filtering || search.Text.Trim().Length > 0) return;
        bool inCategory = selected == AllKey || selected == section.Key;
        foreach (var group in area.Groups)
        {
            UpdateTechnicalState(group);
            bool any = false;
            foreach (var row in group.Rows)
            {
                bool show = inCategory && TechnicalShown(group) && row.Available?.Invoke() != false;
                row.Root.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
                any |= show;
            }
            group.Root.Visibility = any ? Visibility.Visible : Visibility.Collapsed;
        }
        UpdateAdvancedArea(section, searching: false, inCategory);
    }

    private void RefreshTechnical()
    {
        foreach (var section in sections) RefreshTechnical(section);
    }

    // ---------------------------------------------------------------- shared card pieces

    private static readonly Thickness GroupHeadingMargin = new(2, 8, 2, 8);

    private static TextBlock GroupHeading(string label)
    {
        var heading = Text(label, "Fg2", 12, FontWeights.SemiBold);
        heading.Margin = GroupHeadingMargin;
        heading.VerticalAlignment = VerticalAlignment.Center;
        AutomationProperties.SetHeadingLevel(heading, AutomationHeadingLevel.Level3);
        return heading;
    }

    private static FontWeight RowTitleWeight(GroupUi group) =>
        RowCards(group.Section.Key) ? FontWeights.SemiBold : FontWeights.Normal;
}
