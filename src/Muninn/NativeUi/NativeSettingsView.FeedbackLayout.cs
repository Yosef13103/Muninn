using System.Globalization;
using System.Resources;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using Muninn.Recording;
using Muninn.Shell;
using Orientation = System.Windows.Controls.Orientation;
using Panel = System.Windows.Controls.Panel;

namespace Muninn.NativeUi;

/// <summary>
/// Strings for the Settings &gt; Notifications layout, in <c>NotificationsLayout.resx</c>. Same contract as
/// <see cref="SettingsLayoutText"/>: stable keys, English fallback, and a missing key shows the key and never throws.
/// </summary>
internal static class NotificationsLayoutText
{
    private static readonly ResourceManager Manager = new("Muninn.NativeUi.NotificationsLayout", typeof(NotificationsLayoutText).Assembly);

    internal static string Get(string key)
    {
        try { return Manager.GetString(key, UiText.Culture ?? CultureInfo.CurrentUICulture) ?? key; }
        catch (MissingManifestResourceException) { return key; }
    }

    internal static string Format(string key, params object?[] args) =>
        string.Format(UiText.Culture ?? CultureInfo.CurrentCulture, Get(key), args);
}

// One row per kind of notice: its switch, a one-line summary and a chevron. One row is open at a time, and the
// single preview stage sits inside the open row. Searching opens every matching row and shows the stage on its own.
internal sealed partial class NativeSettingsView
{
    private sealed partial class NotificationsPage
    {
        private sealed record NoticeCard(StackPanel Root, StackPanel List)
        {
            internal List<NoticeRow> Rows { get; } = new();
        }

        private sealed record NoticeRow(GroupUi Group, Border Root)
        {
            // Null when the notice has no options.
            internal ToggleButton? Chevron { get; set; }
            internal ToggleButton? Title { get; set; }
            internal StackPanel? Body { get; set; }
            /// <summary>Where the preview stage goes while this row is open.</summary>
            internal Border Slot { get; } = new() { Visibility = Visibility.Collapsed };
            /// <summary>What the stage shows here; null when the row has no visual preview.</summary>
            internal FeedbackLayer? Layer { get; init; }
            /// <summary>Banner events offered as examples here. The first is the default.</summary>
            internal BannerKind[] Examples { get; init; } = [];
        }

        private readonly List<NoticeCard> cards = new();
        private NoticeRow? openRow;
        private bool expanding;
        private Border stageRoot = null!, stageHome = null!;

        private bool Searching => view.search.Text.Trim().Length > 0;
        private NoticeRow? StageRow => cards.SelectMany(c => c.Rows).FirstOrDefault(r => ReferenceEquals(r.Slot.Child, stageRoot));
        private bool StageShown => Searching || openRow?.Layer != null;

        private static string Say(string key, params object?[] args) =>
            args.Length == 0 ? NotificationsLayoutText.Get(key) : NotificationsLayoutText.Format(key, args);

        private NoticeCard AddCard(string heading)
        {
            var list = new StackPanel();
            var root = new StackPanel { Margin = new Thickness(0, 0, 0, 16) };
            root.Children.Add(GroupHeading(heading));
            root.Children.Add(Surface(list, 12, "Raised", "Line", new Thickness(0)));
            section.Root.Children.Add(root);
            var card = new NoticeCard(root, list);
            cards.Add(card);
            return card;
        }

        /// <summary>Adds a row. <paramref name="label"/> is the group name search has always matched.</summary>
        private (NoticeRow Row, StackPanel Body) AddNotice(NoticeCard card, string id, string title, string label, string search,
            FeedbackIcons.Icon icon, ToggleButton? toggle, Func<string> summary, FeedbackLayer? layer = null,
            BannerKind[]? examples = null, bool options = true)
        {
            var tile = Surface(Glyph(icon, "Fg2", 16), 8, "Raised2", null, new Thickness(7));
            tile.Margin = new Thickness(0, 0, 12, 0);
            tile.VerticalAlignment = VerticalAlignment.Center;
            var name = Text(title, "Fg1", 13, FontWeights.SemiBold);
            AutomationProperties.SetHeadingLevel(name, AutomationHeadingLevel.Level4);
            // Wraps instead of trimming: some summaries carry safety text.
            var line = Text("", "Fg3", 12, FontWeights.Normal);
            AutomationProperties.SetAutomationId(line, options ? "NotificationSection:" + id + ":Summary" : "NotificationChannelStatus:" + id);
            updates.Add(() => line.Text = summary());
            var words = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            words.Children.Add(name);
            words.Children.Add(line);
            var content = new DockPanel();
            content.Children.Add(tile);
            content.Children.Add(words);

            var heading = new DockPanel { MinHeight = 44 };
            KeyboardNavigation.SetTabNavigation(heading, KeyboardNavigationMode.Local);
            var header = new Border { Child = heading, CornerRadius = new CornerRadius(8), Margin = new Thickness(4) };
            var body = new StackPanel { Margin = new Thickness(14, 2, 14, 14), Visibility = Visibility.Collapsed };
            var layout = new StackPanel();
            layout.Children.Add(header);
            layout.Children.Add(body);
            var root = new Border { Child = layout };
            root.SetResourceReference(Border.BorderBrushProperty, "Line");
            var row = new NoticeRow(NewGroup(label, root, body, card.List), root) { Layer = layer, Examples = examples ?? [] };
            card.Rows.Add(row);
            // Not in the tree: the header is shown whenever anything in its group matches a search.
            row.Group.Rows.Add(new RowUi(new Border(), $"{title} {search} {label} {section.Title}", true));

            if (options)
            {
                var chevron = Styled(new ToggleButton { VerticalAlignment = VerticalAlignment.Center, TabIndex = 1 }, "NtChevron");
                chevron.Margin = new Thickness(0, 0, 6, 0);
                AutomationProperties.SetAutomationId(chevron, "NotificationSection:" + id);
                AutomationProperties.SetName(chevron, Say("row.options", title));
                // The title is a larger pointer target for the same action, so it is not a second tab stop.
                var opener = Styled(new ToggleButton { Content = content, Padding = new Thickness(8, 4, 4, 4), IsTabStop = false }, "NtDisclosure");
                AutomationProperties.SetAutomationId(opener, "NotificationSection:" + id + ":Title");
                AutomationProperties.SetName(opener, title);
                foreach (var part in new[] { chevron, opener })
                {
                    // The whole header highlights, so the shared style's own hover fill stays clear.
                    part.Resources["Raised"] = System.Windows.Media.Brushes.Transparent;
                    part.Checked += (_, _) => Toggled(row, true);
                    part.Unchecked += (_, _) => Toggled(row, false);
                }
                (row.Chevron, row.Title, row.Body) = (chevron, opener, body);
                row.Group.Expansion = chevron;
                var hover = new Trigger { Property = UIElement.IsMouseOverProperty, Value = true };
                hover.Setters.Add(new Setter(Border.BackgroundProperty, new DynamicResourceExtension("Raised2")));
                var style = new Style(typeof(Border));
                style.Triggers.Add(hover);
                header.Style = style;
                DockPanel.SetDock(chevron, Dock.Right);
                heading.Children.Add(chevron);
            }
            else content.Margin = new Thickness(8, 4, 4, 4);

            if (toggle != null)
            {
                toggle.TabIndex = 0;
                var state = WithState(toggle);
                // Switches line up whether or not the row has a chevron.
                state.Margin = new Thickness(8, 0, options ? 8 : 46, 0);
                DockPanel.SetDock(state, Dock.Right);
                heading.Children.Add(state);
            }
            heading.Children.Add(options ? (UIElement)row.Title! : content);
            return (row, body);
        }

        private StackPanel WithState(ToggleButton toggle)
        {
            var word = Text("", "Fg3", 12, FontWeights.Normal);
            word.VerticalAlignment = VerticalAlignment.Center;
            word.Margin = new Thickness(0, 0, 8, 0);
            updates.Add(() => word.Text = Say(toggle.IsChecked == true ? "switch.on" : "switch.off"));
            var panel = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            panel.Children.Add(word);
            panel.Children.Add(toggle);
            return panel;
        }

        // The stage on the left and the row's own actual-size sample on the right; stacked when narrow.
        private static StackPanel Beside(Panel parent, NoticeRow row)
        {
            var split = new NativeFeedbackSplitPanel { Margin = new Thickness(0, 4, 0, 6) };
            var side = new StackPanel();
            split.Children.Add(row.Slot);
            split.Children.Add(side);
            parent.Children.Add(split);
            return side;
        }

        private static string Summary(bool on, bool gated, string whenOn, string whenOff, AppSettings settings) =>
            !on ? whenOff : gated && !settings.ClipNotificationsEnabled ? Say("row.paused", whenOn) : whenOn;

        private void Toggled(NoticeRow row, bool open)
        {
            if (expanding) return;
            expanding = true;
            try
            {
                Mirror(row, open);
                // The shared filter is opening or closing matches; PlaceRows runs when it has finished.
                if (view.filtering) return;
                bool searching = Searching;
                double? top = Top(row);
                if (!open)
                {
                    if (ReferenceEquals(openRow, row)) openRow = null;
                    KeepFocus(row);
                }
                else
                {
                    if (!searching)
                        foreach (var other in cards.SelectMany(c => c.Rows).Where(r => !ReferenceEquals(r, row) && r.Chevron?.IsChecked == true))
                        {
                            KeepFocus(other);
                            Mirror(other, false);
                        }
                    // A row the search opened closes with it, so it does not become the open row.
                    if (!searching || !view.searchExpansions.Contains(row.Chevron!)) openRow = row;
                }
                PlaceRows();
                if (open) Reveal(row.Body!);
                // Closing a long row above would otherwise carry the clicked header out of view.
                if (top is { } before)
                {
                    view.scroller.UpdateLayout();
                    if (Top(row) is { } after) view.scroller.ScrollToVerticalOffset(view.scroller.VerticalOffset + after - before);
                }
            }
            finally { expanding = false; }
        }

        private static void Mirror(NoticeRow row, bool open) => row.Chevron!.IsChecked = row.Title!.IsChecked = open;

        // Keyboard focus never stays inside content that is about to be hidden or moved.
        private static void KeepFocus(NoticeRow row)
        {
            if (row.Body!.IsKeyboardFocusWithin) row.Chevron!.Focus();
        }

        private double? Top(NoticeRow row) => row.Root.IsVisible && view.scroller.IsAncestorOf(row.Root)
            ? row.Root.TranslatePoint(new Point(), view.scroller).Y : null;

        /// <summary>Shows what the filter and the open row call for. Runs after every filter pass and chevron click.</summary>
        private void PlaceRows()
        {
            PlaceStage();
            bool searching = Searching;
            stageHome.Visibility = ReferenceEquals(stageHome.Child, stageRoot) && stageRoot.Visibility == Visibility.Visible &&
                (searching || stageRoot.IsKeyboardFocusWithin) ? Visibility.Visible : Visibility.Collapsed;
            foreach (var card in cards)
            {
                bool any = false;
                foreach (var row in card.Rows)
                {
                    if (row.Body is { } body)
                    {
                        // A search can match only the header; there is then nothing to open.
                        bool details = !searching || row.Group.Rows.Skip(1).Any(r => r.Root.Visibility == Visibility.Visible);
                        body.Visibility = details && row.Chevron!.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
                        row.Chevron!.Visibility = details ? Visibility.Visible : Visibility.Hidden;
                        row.Title!.IsHitTestVisible = details;
                    }
                    bool shown = row.Root.Visibility == Visibility.Visible;
                    row.Root.BorderThickness = new Thickness(0, shown && any ? 1 : 0, 0, 0);
                    any |= shown;
                }
                card.Root.Visibility = any ? Visibility.Visible : Visibility.Collapsed;
            }
            RunFrames();
        }

        // Moves the one stage only on a chevron click or a search, and never while it holds keyboard focus.
        private void PlaceStage()
        {
            var target = Searching ? stageHome : openRow?.Layer != null ? openRow.Slot : null;
            bool moved = target != null && !ReferenceEquals(target.Child, stageRoot) && !stageRoot.IsKeyboardFocusWithin;
            if (moved)
            {
                var from = (Border)stageRoot.Parent;
                from.Child = null;
                from.Visibility = Visibility.Collapsed;
                target!.Child = stageRoot;
                target.Visibility = Visibility.Visible;
            }
            if (StageRow is not { Layer: { } wanted } row)
            {
                if (moved) Sync();
                return;
            }
            var example = row.Examples.Length == 0 || row.Examples.Contains(kind) ? kind : row.Examples[0];
            if (!moved && layer == wanted && kind == example) return;
            (layer, kind) = (wanted, example);
            Sync();
        }
    }
}
