using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using QuickClip.Library;
using QuickClip.Shell;
using ComboBox = System.Windows.Controls.ComboBox;
using HorizontalAlignment = System.Windows.HorizontalAlignment;
using Orientation = System.Windows.Controls.Orientation;
using RadioButton = System.Windows.Controls.RadioButton;
using ShapePath = System.Windows.Shapes.Path;

namespace QuickClip.NativeUi;

// Building blocks for the Audio, Hotkeys, Storage, Sharing, Appearance, General and
// Diagnostics cards. They only present or drive existing selectors.
internal sealed partial class NativeSettingsView
{
    private const string MicrophoneIcon =
        "M12,3 A3,3 0 0 1 15,6 V11 A3,3 0 0 1 9,11 V6 A3,3 0 0 1 12,3 Z M5,11 A7,7 0 0 0 19,11 M12,18 V21 M8,21 H16";

    // The group keeps its search and visibility role; its content supplies its own cards.
    private void Unframe(GroupUi group)
    {
        if (group.Body.Parent is not StackPanel content || content.Parent is not Border card) return;
        content.Children[0].Visibility = Visibility.Collapsed;
        card.BorderThickness = new Thickness(0);
        card.Background = System.Windows.Media.Brushes.Transparent;
        foreach (var row in group.Rows)
        {
            rowBorders.Remove(row.Root);
            row.Root.MinHeight = 0;
        }
    }

    private static Border CardSurface(UIElement child)
    {
        var card = new Border
        {
            Child = child, CornerRadius = new CornerRadius(12), BorderThickness = new Thickness(1),
            Padding = new Thickness(16, 12, 16, 12), Margin = new Thickness(0, 0, 0, 12),
        };
        card.SetResourceReference(Border.BackgroundProperty, "Raised");
        card.SetResourceReference(Border.BorderBrushProperty, "Line");
        return card;
    }

    private static DockPanel CardHeader(string title, string detail, FrameworkElement? action)
    {
        var header = new DockPanel();
        if (action is not null)
        {
            action.VerticalAlignment = VerticalAlignment.Center;
            action.Margin = new Thickness(16, 0, 0, 0);
            DockPanel.SetDock(action, Dock.Right);
            header.Children.Add(action);
        }
        var words = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        var heading = Text(title, "Fg1", null, FontWeights.SemiBold);
        AutomationProperties.SetHeadingLevel(heading, AutomationHeadingLevel.Level3);
        words.Children.Add(heading);
        if (detail.Length > 0) words.Children.Add(SubText(detail));
        header.Children.Add(words);
        return header;
    }

    // Icon, wording and trailing controls of one real device or source.
    private static DockPanel DeviceLine(string icon, FrameworkElement words, params FrameworkElement[] trailing)
    {
        var glyph = new ShapePath
        {
            Data = System.Windows.Media.Geometry.Parse(icon), Width = 16, Height = 16,
            Stretch = System.Windows.Media.Stretch.Uniform, StrokeThickness = 1.4,
            StrokeLineJoin = System.Windows.Media.PenLineJoin.Round,
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
        };
        glyph.SetResourceReference(System.Windows.Shapes.Shape.StrokeProperty, "AccentFg");
        var chip = new Border
        {
            Width = 34, Height = 34, CornerRadius = new CornerRadius(8), Child = glyph,
            Margin = new Thickness(0, 0, 12, 0), VerticalAlignment = VerticalAlignment.Center,
        };
        chip.SetResourceReference(Border.BackgroundProperty, "AccentTint");
        var line = new DockPanel();
        DockPanel.SetDock(chip, Dock.Left);
        line.Children.Add(chip);
        foreach (var element in Enumerable.Reverse<FrameworkElement>(trailing))
        {
            element.VerticalAlignment = VerticalAlignment.Center;
            DockPanel.SetDock(element, Dock.Right);
            line.Children.Add(element);
        }
        words.VerticalAlignment = VerticalAlignment.Center;
        line.Children.Add(words);
        return line;
    }

    // Common values of a longer selector. The selector stays the only write path.
    private FrameworkElement QuickChoices(
        ComboBox selector, string id, string name, IReadOnlyList<(int Index, string Key, string Label)> options)
    {
        var panel = new WrapPanel();
        KeyboardNavigation.SetDirectionalNavigation(panel, KeyboardNavigationMode.Contained);
        var buttons = new List<(int Index, RadioButton Button)>();
        bool refreshing = false;
        void Refresh()
        {
            refreshing = true;
            try { foreach (var (index, button) in buttons) button.IsChecked = selector.SelectedIndex == index; }
            finally { refreshing = false; }
        }
        foreach (var (index, key, label) in options)
        {
            var button = SegmentButton(label);
            AutomationProperties.SetAutomationId(button, id + ":" + key);
            AutomationProperties.SetName(button, $"{name}: {label}");
            button.Checked += (_, _) =>
            {
                if (refreshing) return;
                selector.SelectedIndex = index;
                Refresh();
            };
            buttons.Add((index, button));
            panel.Children.Add(button);
        }
        selector.SelectionChanged += (_, _) => Refresh();
        Refresh();
        var host = SegmentHost(panel);
        host.HorizontalAlignment = HorizontalAlignment.Left;
        return host;
    }

    private static Border Keycap(string key, string? border = null)
    {
        var text = new TextBlock { Text = key };
        text.SetResourceReference(StyleProperty, "ShellKeycapText");
        var cap = new Border { Child = text, Height = 24, MinWidth = 28, Padding = new Thickness(8, 0, 8, 0) };
        cap.SetResourceReference(StyleProperty, "ShellKeycap");
        if (border is not null) cap.SetResourceReference(Border.BorderBrushProperty, border);
        return cap;
    }

    private static StackPanel Keycaps(Hotkey hotkey)
    {
        var panel = new StackPanel { Orientation = Orientation.Horizontal };
        if (hotkey.IsEmpty)
        {
            panel.Children.Add(Keycap("Not assigned"));
            return panel;
        }
        foreach (string part in hotkey.ToString().Split(" + "))
        {
            if (panel.Children.Count > 0)
            {
                var plus = Text("+", "Fg3", 12, FontWeights.Normal);
                plus.Margin = new Thickness(4, 0, 4, 0);
                plus.VerticalAlignment = VerticalAlignment.Center;
                panel.Children.Add(plus);
            }
            panel.Children.Add(Keycap(part));
        }
        return panel;
    }

    private static Border StatusPill(string id, string name, out TextBlock value)
    {
        value = Text("", "Fg2", 12, FontWeights.SemiBold);
        AutomationProperties.SetAutomationId(value, id);
        AutomationProperties.SetHelpText(value, name);
        var pill = new Border { Child = value, CornerRadius = new CornerRadius(10), Padding = new Thickness(8, 2, 8, 3) };
        pill.SetResourceReference(Border.BackgroundProperty, "Panel");
        return pill;
    }

    private void StatusRow(GroupUi group, string label, string description, Func<string> read)
    {
        var pill = StatusPill("DiagnosticsStatus:" + label.Replace(" ", ""), label, out var value);
        Present(() => value.Text = read());
        Row(group, label, description, pill);
    }

    /// <summary>
    /// Measured lengths as independent cards. Index and pool sets overlap, so no card is a share of another
    /// and no capacity is drawn; each bar is only scaled to the largest length.
    /// </summary>
    internal sealed class StorageUsageCards : StackPanel
    {
        private readonly List<(TextBlock Value, TextBlock Detail, ColumnDefinition Filled, ColumnDefinition Remainder)> cards = new();
        private readonly TextBlock incomplete = Text("Partial measurement. Some files could not be verified.", "Warn", 12, FontWeights.SemiBold);
        private readonly TextBlock diskTitle=Text("Recording volume · not measured","Fg1",14,FontWeights.SemiBold);
        private readonly TextBlock diskDetails=Text("","Fg2",12,FontWeights.Normal);
        private readonly Grid diskBar=new(){Height=12,Margin=new Thickness(0,8,0,8)};

        internal StorageUsageCards()
        {
            AutomationProperties.SetAutomationId(this, "StorageUsageCards");
            AutomationProperties.SetAutomationId(incomplete, "StorageUsagePartial");
            incomplete.Margin = new Thickness(0, 0, 0, 8);
            Children.Add(incomplete);
            var diskWords=new StackPanel();
            diskDetails.TextWrapping=TextWrapping.Wrap;diskWords.Children.Add(diskTitle);
            AutomationProperties.SetAutomationId(diskBar,"DetailedStorageCapacityBar");
            AutomationProperties.SetAutomationId(diskDetails,"DetailedStorageCapacityDetails");
            foreach(var ink in new[]{"Accent","Warn","Err","Line2","Ok"})
            {
                diskBar.ColumnDefinitions.Add(new ColumnDefinition());
                var segment=new Border();segment.SetResourceReference(Border.BackgroundProperty,ink);
                Grid.SetColumn(segment,diskBar.Children.Count);diskBar.Children.Add(segment);
            }
            diskWords.Children.Add(diskBar);diskWords.Children.Add(diskDetails);
            var grid = new NativeSettingsColumnsPanel { MinColumnWidth = 155, MaxColumns = 3, ColumnGap = 12, RowGap = 4, Margin = new Thickness(0,8,0,0) };
            Card(grid, "Unique verified", "StorageUnique", "AccentFg");
            Card(grid, "Indexed files", "StorageIndexed", "AccentFg");
            Card(grid, "Shared pools", "StoragePool", "AccentFg");
            Card(grid, "Retained replacements", "StorageRecovery", "Warn");
            Card(grid, "Recently Deleted", "StorageTrash", "Warn");
            diskWords.Children.Add(grid);Children.Add(CardSurface(diskWords));
            var legend = new WrapPanel { Margin = new Thickness(0, 8, 0, 0) };
            Legend(legend, "AccentFg", "Verified sets: indexed and pool files can be the same files");
            Legend(legend, "Warn", "Kept separately, not in the unique total");
            Children.Add(legend);
            Children.Add(SubText("Library-wide logical lengths are separate from the recording-volume allocation estimate. Retained files are not promised reclaimable."));
            Reset();
        }

        private void Card(System.Windows.Controls.Panel parent, string label, string id, string brush)
        {
            var value = Text("", "Fg1", 16, FontWeights.SemiBold);
            value.SetResourceReference(TextBlock.FontFamilyProperty, "DisplayFont");
            AutomationProperties.SetAutomationId(value, id);
            var detail = Text("", "Fg3", 12, FontWeights.Normal);
            AutomationProperties.SetAutomationId(detail, id + ":Detail");
            var filled = new ColumnDefinition();
            var rest = new ColumnDefinition();
            var bar = new Grid { Height = 6, Margin = new Thickness(0, 6, 0, 0) };
            bar.ColumnDefinitions.Add(filled);
            bar.ColumnDefinitions.Add(rest);
            var track = new Border { CornerRadius = new CornerRadius(3) };
            track.SetResourceReference(Border.BackgroundProperty, "Press");
            Grid.SetColumnSpan(track, 2);
            var fill = new Border { CornerRadius = new CornerRadius(3) };
            fill.SetResourceReference(Border.BackgroundProperty, brush);
            bar.Children.Add(track);
            bar.Children.Add(fill);
            var words = new StackPanel();
            words.Children.Add(Text(label, "Fg2", 12, FontWeights.Normal));
            words.Children.Add(value);
            words.Children.Add(detail);
            // Length breakdown is text-only; only the actual volume gets a capacity bar.
            var card = new Border
            {
                Child = words, Padding = new Thickness(12, 8, 12, 10), CornerRadius = new CornerRadius(10),
                BorderThickness = new Thickness(1),
            };
            card.BorderThickness=new Thickness(0);
            card.Padding=new Thickness(0,4,0,4);
            parent.Children.Add(card);
            cards.Add((value, detail, filled, rest));
        }

        private static void Legend(System.Windows.Controls.Panel parent, string brush, string label)
        {
            var dot = new Border { Width = 8, Height = 8, CornerRadius = new CornerRadius(2), Margin = new Thickness(0, 0, 6, 0), VerticalAlignment = VerticalAlignment.Center };
            dot.SetResourceReference(Border.BackgroundProperty, brush);
            var item = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 14, 2) };
            item.Children.Add(dot);
            item.Children.Add(Text(label, "Fg2", 12, FontWeights.Normal));
            parent.Children.Add(item);
        }

        internal void Reset()
        {
            incomplete.Visibility = Visibility.Collapsed;
            diskTitle.Text="Recording volume · not measured";diskDetails.Text="";
            diskBar.Visibility=Visibility.Collapsed;
            foreach (var (value, detail, filled, rest) in cards)
            {
                value.Text = "Not measured";
                detail.Text = "";
                detail.Visibility = Visibility.Collapsed;
                filled.Width = new GridLength(0);
                rest.Width = new GridLength(1, GridUnitType.Star);
            }
        }

        internal void Show(NativeStorageUsage usage)
        {
            if(usage.Disk is {} disk)
            {
                diskTitle.Text=$"{disk.Volume.Root} · {Fmt.Size(disk.Volume.FreeBytes)} free of {Fmt.Size(disk.Volume.TotalBytes)}";
                diskBar.Visibility=Visibility.Visible;
                var fractions=disk.Fractions();
                for(int i=0;i<fractions.Length;i++)diskBar.ColumnDefinitions[i].Width=new GridLength(fractions[i],GridUnitType.Star);
                diskDetails.Text=disk.Attributed
                    ? $"Clips + shared pools: {Fmt.Size(disk.Clips)} · Replaced: {Fmt.Size(disk.Replaced)} · Deleted: {Fmt.Size(disk.Deleted)}\nOther disk usage: {Fmt.Size(disk.Other!.Value)} · Free: {Fmt.Size(disk.Volume.FreeBytes)}\nEstimated allocated bytes; each verified identity counted once on this volume."
                    : "Used / Free. Category allocation unavailable or incomplete; no guessed split.";
            }
            else{diskTitle.Text="Recording volume unavailable";diskDetails.Text="Library lengths are shown below.";diskBar.Visibility=Visibility.Collapsed;}
            var values = new (long Bytes, string Detail)[]
            {
                (usage.UniqueBytes, "Each file identity once"),
                (usage.IndexedBytes, $"{usage.IndexedFiles:N0} files"),
                (usage.PoolBytes, $"{usage.PoolFiles:N0} files"),
                (usage.RecoveryBytes, "Retained separately"),
                (usage.TrashRetainedBytes, "Retained separately"),
            };
            double largest = Math.Max(1, values.Max(item => item.Bytes));
            incomplete.Visibility = usage.Partial ? Visibility.Visible : Visibility.Collapsed;
            for (int i = 0; i < values.Length; i++)
            {
                var (value, detail, filled, rest) = cards[i];
                value.Text = Fmt.Size(values[i].Bytes);
                detail.Text = values[i].Detail;
                detail.Visibility = Visibility.Visible;
                double share = Math.Clamp(values[i].Bytes / largest, 0, 1);
                filled.Width = new GridLength(share, GridUnitType.Star);
                rest.Width = new GridLength(1 - share, GridUnitType.Star);
            }
        }
    }
}
