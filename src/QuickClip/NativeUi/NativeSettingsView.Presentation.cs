using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using QuickClip.Recording;
using QuickClip.Shell;
using Button = System.Windows.Controls.Button;
using ComboBox = System.Windows.Controls.ComboBox;
using HorizontalAlignment = System.Windows.HorizontalAlignment;
using Orientation = System.Windows.Controls.Orientation;
using Panel = System.Windows.Controls.Panel;
using RadioButton = System.Windows.Controls.RadioButton;

namespace QuickClip.NativeUi;

// V2.1 card presentation. Nothing here owns a preference: tiles and the length
// slider drive the existing selectors, and every picture is drawn from settings.
internal sealed partial class NativeSettingsView
{
    private readonly List<Action> presentation = new();

    /// <summary>Categories laid out as V2.1 cards with the heading inside the card.</summary>
    private static bool Carded(string key) => key is "notifications" or "recording" or "desktop" or "quality" or "capture" or "camera"
        or "audio" or "hotkeys" or "storage" or "sharing" or "appearance" or "general" or "status" or "diagnostics";

    private void RefreshPresentation()
    {
        foreach (var update in presentation) update();
    }

    private void Present(Action update)
    {
        presentation.Add(update);
        update();
    }

    private void OpenCategory(string key)
    {
        if (!guideCategories.TryGetValue(key, out var nav)) return;
        nav.IsChecked = true;
        Select(key);
        // The invoking button is hidden with its category; keep keyboard focus in Settings.
        if (narrow) categoriesButton.Focus();
        else nav.Focus();
    }

    // Moves the illustration (first row) beside the rows that configure it.
    private static void SplitRows(GroupUi group, int first)
    {
        var rows = group.Rows.Skip(first).Select(row => row.Root).ToArray();
        if (rows.Length < 2) return;
        int index = group.Body.Children.IndexOf(rows[0]);
        var split = new NativeSettingsSplitPanel();
        foreach (var row in rows)
        {
            group.Body.Children.Remove(row);
            split.Children.Add(row);
        }
        group.Body.Children.Insert(index, split);
    }

    private static void PairCards(params GroupUi[] groups)
    {
        var host = groups[0].Section.Root.Children;
        int index = host.IndexOf(groups[0].Root);
        var pair = new NativeSettingsColumnsPanel { MinColumnWidth = 350, MaxColumns = 2, ColumnGap = 12 };
        foreach (var group in groups)
        {
            host.Remove(group.Root);
            pair.Children.Add(group.Root);
        }
        host.Insert(index, pair);
    }

    // Label, description and exact selector on one line; the visual selector below at full width.
    private void HeadedRow(GroupUi group, string label, string description, FrameworkElement? selector, params UIElement[] body)
    {
        var words = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        words.Children.Add(Text(label, "Fg1", null, FontWeights.Normal));
        words.Children.Add(SubText(description));
        var header = new DockPanel();
        if (selector is not null)
        {
            selector.Margin = new Thickness(16, 0, 0, 0);
            selector.VerticalAlignment = VerticalAlignment.Center;
            DockPanel.SetDock(selector, Dock.Right);
            header.Children.Add(selector);
        }
        header.Children.Add(words);
        var layout = new StackPanel();
        layout.Children.Add(header);
        foreach (var element in body)
        {
            if (element is FrameworkElement part) part.Margin = new Thickness(0, 10, 0, 0);
            layout.Children.Add(element);
        }
        AddRow(group, layout, label, description);
    }

    private static RadioButton ChoiceTile(string title, string caption)
    {
        var words = new StackPanel();
        words.Children.Add(Text(title, "Fg1", null, FontWeights.SemiBold));
        if (caption.Length > 0)
        {
            var sub = Text(caption, "Fg2", 12, FontWeights.Normal);
            sub.Margin = new Thickness(0, 2, 0, 0);
            words.Children.Add(sub);
        }
        var tile = new RadioButton { Content = words, Padding = new Thickness(12, 8, 12, 8), MinHeight = 44 };
        tile.SetResourceReference(StyleProperty, "MuninnSettingsChoiceTile");
        return tile;
    }

    // Tiles select through the real ComboBox, so its commit, rollback and reporting stay the only write path.
    private NativeSettingsColumnsPanel ChoiceTiles(
        ComboBox selector, string id, string name, IReadOnlyList<(string Key, string Title, string Caption)> options,
        double minimumWidth, int maximumColumns)
    {
        var panel = new NativeSettingsColumnsPanel
        {
            MinColumnWidth = minimumWidth, MaxColumns = maximumColumns, ColumnGap = 8, RowGap = 8,
        };
        KeyboardNavigation.SetDirectionalNavigation(panel, KeyboardNavigationMode.Contained);
        var tiles = new List<RadioButton>();
        bool refreshing = false;
        void Refresh()
        {
            refreshing = true;
            try
            {
                for (int i = 0; i < tiles.Count; i++)
                {
                    tiles[i].IsChecked = selector.SelectedIndex == i;
                    tiles[i].IsEnabled = selector.IsEnabled && (selector.Items[i] is not ComboBoxItem item || item.IsEnabled);
                }
            }
            finally { refreshing = false; }
        }
        for (int i = 0; i < options.Count; i++)
        {
            int index = i;
            var (key, title, caption) = options[i];
            var tile = ChoiceTile(title, caption);
            AutomationProperties.SetAutomationId(tile, id + ":" + key);
            AutomationProperties.SetName(tile, caption.Length > 0 ? $"{name}: {title}, {caption}" : $"{name}: {title}");
            tile.Checked += (_, _) =>
            {
                if (refreshing) return;
                if (!tile.IsEnabled) { Refresh(); return; }
                selector.SelectedIndex = index;
                Refresh();
            };
            tiles.Add(tile);
            panel.Children.Add(tile);
        }
        selector.SelectionChanged += (_, _) => Refresh();
        selector.IsEnabledChanged += (_, _) => Refresh();
        Refresh();
        return panel;
    }

    private static string ShortDuration(int seconds) =>
        seconds < 60 ? $"{seconds} s" : seconds % 60 == 0 ? $"{seconds / 60} min" : $"{seconds / 60}:{seconds % 60:00}";

    private void ClipLengthRow(GroupUi group, string description, AppSettings settings)
    {
        var steps = RecordingPresets.BufferSteps;
        var selector = new ComboBox { MinWidth = 170 };
        AutomationProperties.SetAutomationId(selector, "Cliplength");
        AutomationProperties.SetName(selector, "Clip length");
        AutomationProperties.SetHelpText(selector, description);
        foreach (int step in steps)
        {
            var item = new ComboBoxItem { Content = RecordingPresets.DurationLabel(step) };
            AutomationProperties.SetAutomationId(item, "Cliplength:" + step);
            selector.Items.Add(item);
        }
        var custom = new System.Windows.Controls.TextBox { MinWidth = 84, MaxLength = 9, Margin = new Thickness(0, 0, 8, 0) };
        AutomationProperties.SetAutomationId(custom, "CustomClipLengthSeconds");
        AutomationProperties.SetName(custom, "Custom replay duration");
        var units = NativeReplayDuration.Units("CustomClipLengthUnit");
        var customApply = ActionButton("Apply custom", "ApplyCustomClipLength");
        var customStatus = Text("", "Fg2", 12, FontWeights.Normal);
        AutomationProperties.SetAutomationId(customStatus, "CustomClipLengthStatus");
        var customWarning = Text("Custom length: 10-300 seconds or 1-5 whole minutes. Longer buffers consume more RAM. Changing an active buffer may restart replay. This is an estimate, not reserved memory.", "Warn", 12, FontWeights.Normal);
        AutomationProperties.SetAutomationId(customWarning, "CustomClipLengthWarning");
        var customRow = new WrapPanel();
        customRow.Children.Add(custom); customRow.Children.Add(units); customRow.Children.Add(customApply);
        var customBlock = new StackPanel();
        customBlock.Children.Add(Text("Custom duration", "Fg1", 13, FontWeights.SemiBold));
        customBlock.Children.Add(customWarning);
        customBlock.Children.Add(customRow);
        customBlock.Children.Add(customStatus);
        var slider = new Slider
        {
            Minimum = 0, Maximum = steps.Length - 1, TickFrequency = 1, IsSnapToTickEnabled = true,
            SmallChange = 1, LargeChange = 1, IsMoveToPointEnabled = true,
        };
        // Existing accent-filled scrub template retains the WPF PART_Track,
        // native keyboard, move-to-point and thumb drag behavior.
        slider.SetResourceReference(StyleProperty, "EdScrub");
        AutomationProperties.SetAutomationId(slider, "CliplengthSlider");
        AutomationProperties.SetName(slider, "Clip length slider");
        var ticks = new NativeSettingsTickPanel();
        foreach (int step in steps) ticks.Children.Add(Text(ShortDuration(step), "Fg3", 11, FontWeights.Normal));
        var estimate = Text("", "Fg3", 12, FontWeights.Normal);
        AutomationProperties.SetAutomationId(estimate, "ClipLengthEstimate");

        bool moving = false, dragging = false;
        int? displayed = null;
        int Index() => Math.Clamp((int)Math.Round(slider.Value), 0, steps.Length - 1);
        bool ReadCustom(out int seconds) => NativeReplayDuration.TrySeconds(custom.Text, units.SelectedIndex == 1, out seconds);
        void UpdateCustom()
        {
            bool valid = ReadCustom(out int seconds);
            customApply.IsEnabled = valid && seconds != settings.BufferSeconds;
            customStatus.Text = !valid ? "Enter " + NativeReplayDuration.Range + "."
                : seconds == settings.BufferSeconds ? "Current duration." : LengthEstimate(settings, seconds);
        }
        void Refresh()
        {
            if (dragging) return;
            moving = true;
            try
            {
                int current = settings.BufferSeconds;
                int index = Array.IndexOf(steps, current);
                if (selector.Items.Count > steps.Length) selector.Items.RemoveAt(steps.Length);
                if (index < 0)
                {
                    var item = new ComboBoxItem { Content = RecordingPresets.DurationLabel(current) + " (current)", IsEnabled = false };
                    AutomationProperties.SetAutomationId(item, "Cliplength:" + current);
                    selector.Items.Add(item);
                }
                selector.SelectedIndex = index >= 0 ? index : steps.Length;
                slider.Value = index >= 0 ? index : Array.IndexOf(steps, steps.MinBy(step => Math.Abs((long)step - current)));
                if (displayed != current)
                {
                    displayed = current;
                    if (units.SelectedIndex == 1 && current % 60 != 0) units.SelectedIndex = 0;
                    custom.Text = (units.SelectedIndex == 1 ? current / 60 : current).ToString(CultureInfo.InvariantCulture);
                }
            }
            finally { moving = false; }
            AutomationProperties.SetItemStatus(slider, RecordingPresets.DurationLabel(settings.BufferSeconds));
            estimate.Text = LengthEstimate(settings, settings.BufferSeconds);
            UpdateCustom();
        }
        void Commit(int seconds)
        {
            if (moving) return;
            bool accepted = NativeSettingCommit.Change(() => settings.BufferSeconds, value => settings.BufferSeconds = value,
                seconds, reconfigure: true, valid: RecordingPresets.ValidCustomBufferSeconds);
            Report("Clip length", accepted);
            Refresh();
        }
        void Apply() => Commit(steps[Index()]);
        custom.TextChanged += (_, _) => { if (!moving) UpdateCustom(); };
        units.SelectionChanged += (_, _) => { if (!moving) UpdateCustom(); };
        customApply.Click += (_, _) => { if (ReadCustom(out int seconds)) Commit(seconds); };
        slider.AddHandler(Thumb.DragStartedEvent, new DragStartedEventHandler((_, _) => dragging = true), true);
        slider.AddHandler(Thumb.DragCompletedEvent, new DragCompletedEventHandler((_, e) =>
        {
            dragging = false;
            if (e.Canceled) Refresh();
            else Apply();
        }), true);
        slider.ValueChanged += (_, _) =>
        {
            if (moving) return;
            // One preference commit per drag, on release.
            if (dragging) estimate.Text = "Release to use " + RecordingPresets.DurationLabel(steps[Index()]) + ".";
            else Apply();
        };
        selector.SelectionChanged += (_, _) =>
        {
            if (!moving && selector.SelectedIndex >= 0 && selector.SelectedIndex < steps.Length)
                Commit(steps[selector.SelectedIndex]);
        };
        HeadedRow(group, "Clip length", description, selector, slider, ticks, estimate, customBlock);
        ticks.Margin = new Thickness(0, 2, 0, 0);
        estimate.Margin = new Thickness(0, 6, 0, 0);
        Present(Refresh);
    }

    // The preview never reads a display or encoder, so estimates name their reference source.
    internal static (RecordingArea Area, int Width, int Height, int Kbps) ReferenceOutput(AppSettings settings, int width, int height)
    {
        var area = RecordingPresets.Area(width, height, settings.RecordAspect ?? "");
        var (outputWidth, outputHeight) = RecordingPresets.OutputSize(area.Width, area.Height, settings.RecordResolution);
        return (area, outputWidth, outputHeight,
            RecordingPresets.VideoKbps(settings.RecordQuality, outputWidth, outputHeight, settings.RecordFps, QuickClip.Media.VideoEncoders.Find(settings.RecordEncoder)?.Family ?? "h264"));
    }

    internal static string LengthEstimate(AppSettings settings, int seconds)
    {
        if (!RecordingPresets.ValidEngineBufferSeconds(seconds))
            return "Estimate unavailable: choose a duration within the supported range.";
        var output = ReferenceOutput(settings, 1920, 1080);
        int tracks = Math.Clamp(RecordingPresets.AudioTrackCount(settings), 0, 17);
        string? family = QuickClip.Media.VideoEncoders.Find(settings.RecordEncoder)?.Family;
        string codec = family ?? "h264";
        int kbps = output.Kbps;
        long bytes = RecordingPresets.EstimateRamBytes(kbps, tracks, seconds);
        return $"Estimate: about {Fmt.Size(bytes)} encoded replay RAM for a 1920 x 1080 reference source, {output.Width} x {output.Height} output, {settings.RecordFps} fps, {codec.ToUpperInvariant()} {(family == null ? "reference codec" : "saved encoder")}, {tracks} planned audio track(s). Actual usage varies.";
    }


    private void RecordingSummary(SectionUi section, AppSettings settings)
    {
        var group = Group(section, "Recording summary");
        var tiles = new NativeSettingsColumnsPanel { MinColumnWidth = 150, MaxColumns = 4, ColumnGap = 8, RowGap = 8 };
        foreach (var (label, id, read) in new (string, string, Func<string>)[]
        {
            ("Length", "SummaryLength", () => RecordingPresets.DurationLabel(settings.BufferSeconds)),
            ("Detail", "SummaryQuality", () => RecordingPresets.Label(settings.RecordQuality)),
            ("Frame rate", "SummaryFrameRate", () => settings.RecordFps + " fps"),
            ("Picture", "SummaryPicture", () => PictureLabel(settings)),
        })
        {
            var words = new StackPanel();
            words.Children.Add(Text(label, "Fg2", 12, FontWeights.Normal));
            var value = Text("", "Fg1", 16, FontWeights.SemiBold);
            value.SetResourceReference(TextBlock.FontFamilyProperty, "DisplayFont");
            AutomationProperties.SetAutomationId(value, id);
            words.Children.Add(value);
            Present(() => value.Text = read());
            var card = new Border
            {
                Child = words, Padding = new Thickness(12, 8, 12, 9), CornerRadius = new CornerRadius(10),
                BorderThickness = new Thickness(1),
            };
            card.SetResourceReference(Border.BackgroundProperty, "Panel");
            card.SetResourceReference(Border.BorderBrushProperty, "Line2");
            tiles.Children.Add(card);
        }
        AddRow(group, tiles, "Recording summary", "Current saved recording choices.");
        var actions = new WrapPanel();
        foreach (var (label, id, key) in new[]
        {
            ("Change quality", "SummaryOpenQuality", "quality"), ("Allowed displays", "SummaryOpenCapture", "capture"),
        })
        {
            var open = ActionButton(label, id);
            open.Click += (_, _) => OpenCategory(key);
            actions.Children.Add(open);
        }
        AddRow(group, actions, "Recording summary", "Change quality or allowed displays.");
    }

    private static string PictureLabel(AppSettings settings) =>
        (settings.RecordResolution == 0 ? "Native" : settings.RecordResolution + "p") +
        (string.IsNullOrEmpty(settings.RecordAspect) ? "" : " · " + settings.RecordAspect);
}

/// <summary>Equal columns that reflow by available width and skip collapsed children. Never reparents on resize.</summary>
internal sealed class NativeSettingsColumnsPanel : Panel
{
    internal double MinColumnWidth { get; init; } = 150;
    internal int MaxColumns { get; init; } = 4;
    internal double ColumnGap { get; init; }
    internal double RowGap { get; init; }

    private UIElement[] Shown() => InternalChildren.Cast<UIElement>().Where(c => c.Visibility != Visibility.Collapsed).ToArray();

    internal int Columns(double width, int count)
    {
        int limit = Math.Max(1, Math.Min(MaxColumns, count));
        if (!double.IsFinite(width)) return limit;
        int columns = Math.Clamp((int)((width + ColumnGap) / (MinColumnWidth + ColumnGap)), 1, limit);
        // Avoid a single orphan on the last row when one fewer column fills evenly.
        if (columns < limit && columns > 2 && count % columns == 1 && count % (columns - 1) == 0) columns--;
        return columns;
    }

    protected override Size MeasureOverride(Size available)
    {
        var children = Shown();
        if (children.Length == 0) return new Size(0, 0);
        int columns = Columns(available.Width, children.Length);
        double width = double.IsFinite(available.Width)
            ? Math.Max(0, (available.Width - (columns - 1) * ColumnGap) / columns) : MinColumnWidth;
        double height = 0;
        for (int i = 0; i < children.Length; i += columns)
        {
            double row = 0;
            foreach (var child in children.Skip(i).Take(columns))
            {
                child.Measure(new Size(width, double.PositiveInfinity));
                row = Math.Max(row, child.DesiredSize.Height);
            }
            height += row + (i > 0 ? RowGap : 0);
        }
        return new Size(columns * width + (columns - 1) * ColumnGap, height);
    }

    protected override Size ArrangeOverride(Size final)
    {
        var children = Shown();
        if (children.Length == 0) return final;
        int columns = Columns(final.Width, children.Length);
        double width = Math.Max(0, (final.Width - (columns - 1) * ColumnGap) / columns), y = 0;
        for (int i = 0; i < children.Length; i += columns)
        {
            var row = children.Skip(i).Take(columns).ToArray();
            double height = row.Max(child => child.DesiredSize.Height);
            for (int column = 0; column < row.Length; column++)
                row[column].Arrange(new Rect(column * (width + ColumnGap), y, width, height));
            y += height + RowGap;
        }
        return final;
    }
}

/// <summary>First child beside a stack of the others; one stack when narrow or when search hides either side.</summary>
internal sealed class NativeSettingsSplitPanel : Panel
{
    internal const double Breakpoint = 640;

    private (UIElement? Lead, UIElement[] Following) Shown()
    {
        var all = InternalChildren.Cast<UIElement>().ToArray();
        var lead = all.Length > 0 && all[0].Visibility != Visibility.Collapsed ? all[0] : null;
        return (lead, all.Skip(1).Where(c => c.Visibility != Visibility.Collapsed).ToArray());
    }

    private static bool Split(double width, UIElement? lead, UIElement[] rest) =>
        lead != null && rest.Length > 0 && double.IsFinite(width) && width >= Breakpoint;

    protected override Size MeasureOverride(Size available)
    {
        var (lead, rest) = Shown();
        bool split = Split(available.Width, lead, rest);
        var size = new Size(split ? available.Width / 2 : available.Width, double.PositiveInfinity);
        double left = 0, right = 0, width = 0;
        if (lead != null)
        {
            lead.Measure(size);
            left = lead.DesiredSize.Height;
            width = lead.DesiredSize.Width;
        }
        foreach (var child in rest)
        {
            child.Measure(size);
            right += child.DesiredSize.Height;
            width = Math.Max(width, child.DesiredSize.Width);
        }
        return new Size(double.IsFinite(available.Width) ? available.Width : width, split ? Math.Max(left, right) : left + right);
    }

    protected override Size ArrangeOverride(Size final)
    {
        var (lead, rest) = Shown();
        bool split = Split(final.Width, lead, rest);
        double width = split ? final.Width / 2 : final.Width, x = split ? width : 0, y = 0;
        if (lead != null)
        {
            lead.Arrange(new Rect(0, 0, width, lead.DesiredSize.Height));
            if (!split) y = lead.DesiredSize.Height;
        }
        foreach (var child in rest)
        {
            child.Arrange(new Rect(x, y, width, child.DesiredSize.Height));
            y += child.DesiredSize.Height;
        }
        return final;
    }
}

/// <summary>Centres each label under its slider stop.</summary>
internal sealed class NativeSettingsTickPanel : Panel
{
    private const double Inset = 7;

    protected override Size MeasureOverride(Size available)
    {
        double height = 0, width = 0;
        foreach (UIElement child in InternalChildren)
        {
            child.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            height = Math.Max(height, child.DesiredSize.Height);
            width += child.DesiredSize.Width;
        }
        return new Size(double.IsFinite(available.Width) ? available.Width : width, height);
    }

    protected override Size ArrangeOverride(Size final)
    {
        int last = InternalChildren.Count - 1;
        for (int i = 0; i <= last; i++)
        {
            var child = InternalChildren[i];
            double centre = last == 0 ? final.Width / 2 : Inset + i * Math.Max(0, final.Width - 2 * Inset) / last;
            double left = Math.Clamp(centre - child.DesiredSize.Width / 2, 0, Math.Max(0, final.Width - child.DesiredSize.Width));
            child.Arrange(new Rect(new Point(left, 0), child.DesiredSize));
        }
        return final;
    }
}

/// <summary>Keeps an aspect ratio and places children by fractions of the scene, so geometry is the stored geometry.</summary>
internal sealed class NativeSettingsScene : Panel
{
    private double aspect = 16d / 9;
    internal CameraCanvas? PixelCanvas { get; set; }
    internal CameraCanvas? PixelEnvelope { get; set; }
    internal Size CanvasSize { get; private set; }
    internal double SceneHeight { get; init; } = 176;
    internal double Aspect
    {
        get => aspect;
        set { aspect = value > 0 && double.IsFinite(value) ? value : 16d / 9; InvalidateMeasure(); }
    }

    private static readonly DependencyProperty PlaceProperty = DependencyProperty.RegisterAttached(
        "Place", typeof(Rect), typeof(NativeSettingsScene),
        new FrameworkPropertyMetadata(new Rect(0, 0, 1, 1), FrameworkPropertyMetadataOptions.AffectsParentMeasure));

    internal static void SetPlace(UIElement element, Rect place) => element.SetValue(PlaceProperty, place);
    internal static Rect GetPlace(UIElement element) => (Rect)element.GetValue(PlaceProperty);

    private Size Fit(double width, double availableHeight = double.PositiveInfinity)
    {
        if (PixelCanvas is { } pixels && PixelEnvelope is { } envelope)
        {
            double heightLimit = Math.Min(SceneHeight, availableHeight);
            double scale = Math.Min(width / envelope.Width, heightLimit / envelope.Height);
            return new Size(pixels.Width * scale, pixels.Height * scale);
        }
        double height = double.IsFinite(width) ? Math.Min(SceneHeight, width / aspect) : SceneHeight;
        return new Size(height * aspect, height);
    }

    protected override Size MeasureOverride(Size available)
    {
        var scene = Fit(available.Width);
        foreach (UIElement child in InternalChildren)
        {
            var place = GetPlace(child);
            child.Measure(new Size(scene.Width * place.Width, scene.Height * place.Height));
        }
        return PixelEnvelope is { } envelope && PixelCanvas is { } pixels
            ? new Size(scene.Width * envelope.Width / pixels.Width, scene.Height * envelope.Height / pixels.Height) : scene;
    }

    protected override Size ArrangeOverride(Size final)
    {
        var scene = Fit(final.Width, final.Height);
        CanvasSize = scene;
        double left = Math.Max(0, (final.Width - scene.Width) / 2);
        double top = PixelCanvas != null ? Math.Max(0, (final.Height - scene.Height) / 2) : 0;
        foreach (UIElement child in InternalChildren)
        {
            var place = GetPlace(child);
            child.Arrange(new Rect(left + place.X * scene.Width, top + place.Y * scene.Height,
                place.Width * scene.Width, place.Height * scene.Height));
        }
        return final;
    }
}

/// <summary>Sunken frame, scene and a caption that states what the drawing is. Opens no display, window or camera.</summary>
internal abstract class NativeSettingsSample : Border
{
    protected readonly NativeSettingsScene Scene = new();
    protected readonly StackPanel Layout = new();
    private readonly TextBlock caption = Words(12, "Fg2");

    protected NativeSettingsSample(string id, string name, string tag)
    {
        Padding = new Thickness(12);
        CornerRadius = new CornerRadius(10);
        SetResourceReference(BackgroundProperty, "Sunken");
        AutomationProperties.SetAutomationId(this, id);
        AutomationProperties.SetName(this, name);
        AutomationProperties.SetAutomationId(caption, id + ":Caption");
        var label = Words(11, "Fg3");
        label.Text = tag;
        label.Margin = new Thickness(0, 0, 0, 8);
        caption.Margin = new Thickness(0, 8, 0, 0);
        Layout.Children.Add(label);
        Layout.Children.Add(Scene);
        Layout.Children.Add(caption);
        Child = Layout;
    }

    internal string Caption { get => caption.Text; private protected set => caption.Text = value; }

    protected static TextBlock Words(double size, string brush)
    {
        var text = new TextBlock { FontSize = size, TextWrapping = TextWrapping.Wrap };
        text.SetResourceReference(TextBlock.FontFamilyProperty, "UiFont");
        text.SetResourceReference(TextBlock.ForegroundProperty, brush);
        return text;
    }

    protected Border Block(Rect place, string fill, string line, double thickness, double radius)
    {
        var block = new Border { BorderThickness = new Thickness(thickness), CornerRadius = new CornerRadius(radius) };
        block.SetResourceReference(BackgroundProperty, fill);
        block.SetResourceReference(BorderBrushProperty, line);
        NativeSettingsScene.SetPlace(block, place);
        Scene.Children.Add(block);
        return block;
    }
}

/// <summary>The recorder's own area and output-size arithmetic on a chosen example display.</summary>
internal sealed class NativeRecordingAreaSample : NativeSettingsSample
{
    internal static readonly (int Width, int Height)[] Examples = [(1920, 1080), (2560, 1440), (3440, 1440)];
    private readonly Border area;
    private readonly TextBlock areaLabel = Words(12, "Fg1");
    private readonly AppSettings settings;
    private (int Width, int Height) display = Examples[2];

    internal NativeRecordingAreaSample(AppSettings settings)
        : base("RecordingAreaSample", "Recorded area on an example display", "Example display · your displays are not read here")
    {
        this.settings = settings;
        Block(new Rect(0, 0, 1, 1), "Panel", "Line2", 1, 6);
        area = Block(new Rect(0, 0, 1, 1), "AccentTint", "AccentFg", 2, 6);
        areaLabel.HorizontalAlignment = HorizontalAlignment.Center;
        areaLabel.VerticalAlignment = VerticalAlignment.Center;
        areaLabel.TextAlignment = TextAlignment.Center;
        area.Child = areaLabel;
        var examples = new WrapPanel { Margin = new Thickness(0, 8, 0, 0) };
        KeyboardNavigation.SetDirectionalNavigation(examples, KeyboardNavigationMode.Contained);
        foreach (var example in Examples)
        {
            var choice = new RadioButton { Content = $"{example.Width} × {example.Height}", IsChecked = example == display };
            choice.SetResourceReference(StyleProperty, "SegmentButton");
            AutomationProperties.SetAutomationId(choice, $"AreaExample:{example.Width}x{example.Height}");
            AutomationProperties.SetName(choice, $"Example display: {example.Width} by {example.Height}");
            choice.Checked += (_, _) => { display = example; Update(); };
            examples.Children.Add(choice);
        }
        Layout.Children.Add(examples);
        Update();
    }

    internal RecordingArea Area { get; private set; }
    internal (int Width, int Height) Output { get; private set; }

    internal void Update()
    {
        var reference = NativeSettingsView.ReferenceOutput(settings, display.Width, display.Height);
        Area = reference.Area;
        Output = (reference.Width, reference.Height);
        Scene.Aspect = display.Width / (double)display.Height;
        NativeSettingsScene.SetPlace(area, new Rect(Area.X / (double)display.Width, Area.Y / (double)display.Height,
            Area.Width / (double)display.Width, Area.Height / (double)display.Height));
        bool whole = Area.Width == display.Width && Area.Height == display.Height;
        areaLabel.Text = $"{Area.Width} × {Area.Height}";
        // Engine::OpenEncoder requests a target and 1.5 times that rate for peaks.
        string codec = QuickClip.Media.VideoEncoders.Find(settings.RecordEncoder)?.Family switch
        {
            "hevc" => "HEVC", "av1" => "AV1", "h264" => "H.264", _ => "H.264 reference"
        };
        double target = reference.Kbps / 1000d;
        Caption = (whole ? "Records the whole example display" : $"Records the centred {settings.RecordAspect} area") +
            $" and saves {Output.Width} × {Output.Height} at {settings.RecordFps} fps. " +
            $"{codec} estimate: {target:0.#}–{target * 1.5:0.#} Mbps (target to peak). Fast motion can use more bits. Actual rates vary by scene and encoder.";
    }
}

/// <summary>Allowed and not-allowed displays. Static: it never lists, names or counts real displays.</summary>
internal sealed class NativeDisplayPermissionSample : NativeSettingsSample
{
    internal NativeDisplayPermissionSample()
        : base("DisplayPermissionSample", "How display permission works", "Illustration · not your displays")
    {
        Scene.Aspect = 3.6;
        Display(new Rect(0, 0, .58, 1), "AccentTint", "AccentFg", 2, "Allowed", "AccentFg");
        Display(new Rect(.62, .2, .38, .8), "Panel", "Line2", 1, "Not allowed", "Fg3");
        Caption = "Allowed displays can capture everything visible, including messages. Only allow displays you want recorded.";

        void Display(Rect place, string fill, string line, double thickness, string label, string brush)
        {
            var words = Words(12, brush);
            words.Text = label;
            words.FontWeight = FontWeights.SemiBold;
            words.TextAlignment = TextAlignment.Center;
            words.VerticalAlignment = VerticalAlignment.Center;
            words.HorizontalAlignment = HorizontalAlignment.Center;
            Block(place, fill, line, thickness, 6).Child = words;
        }
    }
}

/// <summary>Synthetic capture boundaries, not a hardware capability probe.</summary>
internal sealed class NativeCaptureMethodSample : NativeSettingsSample
{
    internal NativeCaptureMethodSample(string method, bool windowOnly, string target, string detail)
        : base("CaptureMethodSample:" + method, method + " capture target", "Illustration: " + method)
    {
        Scene.Aspect = 16d / 9;
        Block(new Rect(0, 0, 1, 1), "Panel", windowOnly ? "Line2" : "AccentFg", windowOnly ? 1 : 2, 5);
        var selected = Block(new Rect(.08, .12, .58, .76), windowOnly ? "AccentTint" : "Raised2",
            windowOnly ? "AccentFg" : "Line2", windowOnly ? 2 : 1, 4);
        Block(new Rect(.70, .22, .23, .57), "Press", "Line2", 1, 4);
        var text = Words(11, "Fg1");
        text.Text = windowOnly ? target : "Window A";
        text.VerticalAlignment = VerticalAlignment.Center;
        text.HorizontalAlignment = HorizontalAlignment.Center;
        text.TextAlignment = TextAlignment.Center;
        selected.Child = text;
        Caption = detail;
    }
}

/// <summary>Shows or omits the pointer exactly as Capture cursor is set.</summary>
internal sealed class NativePointerSample : NativeSettingsSample
{
    private readonly System.Windows.Shapes.Path pointer;
    private readonly AppSettings settings;

    internal NativePointerSample(AppSettings settings)
        : base("PointerSample", "Pointer in recordings", "Illustration · nothing is captured")
    {
        this.settings = settings;
        Block(new Rect(0, 0, 1, 1), "Panel", "Line2", 1, 6);
        Block(new Rect(.14, .16, .72, .68), "Raised2", "Line2", 1, 4);
        Block(new Rect(.14, .16, .72, .12), "Press", "Line2", 1, 4);
        pointer = new System.Windows.Shapes.Path
        {
            Data = Geometry.Parse("M0,0 L0,16 L4,12 L7,18 L9.5,17 L6.5,11 L12,11 Z"),
            Stretch = Stretch.Uniform, StrokeThickness = 1, MaxHeight = 30,
        };
        pointer.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, "Fg1");
        pointer.SetResourceReference(System.Windows.Shapes.Shape.StrokeProperty, "Panel");
        AutomationProperties.SetAutomationId(pointer, "PointerSample:Pointer");
        NativeSettingsScene.SetPlace(pointer, new Rect(.46, .42, .1, .26));
        Scene.Children.Add(pointer);
        Update();
    }

    internal void Update()
    {
        pointer.Visibility = settings.CaptureCursor ? Visibility.Visible : Visibility.Hidden;
        Caption = settings.CaptureCursor ? "The mouse pointer appears in recordings." : "The mouse pointer is left out of recordings.";
    }
}

/// <summary>
/// The recording canvas with the camera rectangle on it. Dragging and keyboard nudges propose a
/// placement; the caller owns every write. It draws a scene, or a picture the user chose, and never
/// camera pixels. No device is opened or listed here.
/// </summary>
internal sealed class NativeCameraSample : Border
{
    private const double SnapDistance = 8;
    internal const long MaximumPictureBytes = 20 * 1024 * 1024;
    private const int MaximumPictureSide = 16384;
    private const int DecodedPictureSide = 640;

    private readonly NativeSettingsScene scene = new() { SceneHeight = 345 };
    private readonly Grid frame = new() { ClipToBounds = true };
    private readonly Viewbox subject;
    private readonly FrameworkElement figure = CameraFigure();
    private readonly System.Windows.Controls.Image picture = new() { Stretch = Stretch.Fill };
    private ImageSource? illustrationPicture, livePicture;
    private int liveWidth, liveHeight;
    internal bool LockAspect { get; set; }
    private readonly Thumb move = Handle("CameraPipMove", "Move camera overlay", System.Windows.Media.Brushes.Transparent);
    private readonly Thumb resize = Handle("CameraPipResize", "Resize top-left corner", System.Windows.Media.Brushes.White);
    private readonly List<(Thumb Thumb, int X, int Y)> resizeHandles = new();
    private CameraCanvas displayedCanvas = CameraCanvas.Reference;
    private int handleX, handleY;
    private Point pointer;
    private Vector accumulated;
    private Size dragCanvasSize;
    private ModifierKeys dragModifiers;
    private CameraOptions? segmentStart;
    private Thumb? activeHandle;
    private readonly TextBlock tag = new() { FontSize = 11, Foreground = System.Windows.Media.Brushes.White };
    private CameraOptions shown = new();
    private CameraCanvas canvas = CameraCanvas.Reference;
    private CameraAnchor anchor = new(CameraEdge.End, CameraEdge.End);
    private CameraOptions? dragStart, dragged;
    private bool resizing, editable;

    internal NativeCameraSample()
    {
        AutomationProperties.SetAutomationId(this, "CameraLayoutSample");
        AutomationProperties.SetName(this, "Camera placement on the recording, illustration");
        MaxWidth = 460;
        CornerRadius = new CornerRadius(10);
        HorizontalAlignment = HorizontalAlignment.Center;

        scene.Children.Add(CameraScene());
        var pill = new Border
        {
            Child = tag, Background = Paint("#8C000000"), CornerRadius = new CornerRadius(9),
            Padding = new Thickness(8, 1, 8, 2), Margin = new Thickness(8), IsHitTestVisible = false,
            HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top,
        };
        AutomationProperties.SetAutomationId(tag, "CameraCompositionLabel");
        tag.SetResourceReference(TextBlock.FontFamilyProperty, "UiFont");
        scene.Children.Add(pill);

        subject = new Viewbox
        {
            Child = figure, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
            RenderTransformOrigin = new Point(.5, .5), IsHitTestVisible = false,
        };
        AutomationProperties.SetAutomationId(subject, "CameraLayoutSample:Subject");
        frame.Children.Add(subject);
        frame.Children.Add(new Border
        {
            BorderBrush = Paint("#D9FFFFFF"), BorderThickness = new Thickness(2),
            CornerRadius = new CornerRadius(4), IsHitTestVisible = false,
        });
        move.Cursor = System.Windows.Input.Cursors.SizeAll;
        frame.Children.Add(move);
        foreach (int y in new[] { -1, 0, 1 })
        foreach (int x in new[] { -1, 0, 1 })
        {
            if (x == 0 && y == 0) continue;
            var handle = x == -1 && y == -1 ? resize :
                Handle($"CameraPipResize:{x}:{y}", $"Resize camera { (y < 0 ? "top" : y > 0 ? "bottom" : "") } { (x < 0 ? "left" : x > 0 ? "right" : "") }", System.Windows.Media.Brushes.White);
            handle.HorizontalAlignment = x < 0 ? HorizontalAlignment.Left : x > 0 ? HorizontalAlignment.Right : HorizontalAlignment.Center;
            handle.VerticalAlignment = y < 0 ? VerticalAlignment.Top : y > 0 ? VerticalAlignment.Bottom : VerticalAlignment.Center;
            handle.Cursor = x == 0 ? Cursors.SizeNS : y == 0 ? Cursors.SizeWE : x == y ? Cursors.SizeNWSE : Cursors.SizeNESW;
            resizeHandles.Add((handle, x, y));
            frame.Children.Add(handle);
        }
        frame.SizeChanged += (_, e) =>
        {
            double side = Math.Min(12, Math.Min(e.NewSize.Width, e.NewSize.Height) / 3);
            foreach (var (handle, _, _) in resizeHandles) handle.Width = handle.Height = Math.Max(0, side);
        };
        scene.Children.Add(frame);
        var edge = new Border { BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(10), IsHitTestVisible = false };
        edge.SetResourceReference(BorderBrushProperty, "Line2");
        scene.Children.Add(edge);
        scene.SizeChanged += (_, e) => scene.Clip = new RectangleGeometry(new Rect(e.NewSize), 9, 9);
        Child = scene;

        foreach (var (handle, hx, hy) in resizeHandles.Append((move, 0, 0)))
        {
            bool sizing = handle != move;
            AutomationProperties.SetHelpText(handle, sizing
                ? "Drag corners proportionally; Shift frees corners, Alt scales from center. Side handles change one axis. Double-click restores native camera size when a live format is available."
                : "Drag, or use the arrow keys to move by 1 pixel. Shift moves 10 pixels.");
            handle.DragStarted += (_, _) => Begin(handle, hx, hy);
            handle.DragDelta += (_, e) => Drag(handle, e.HorizontalChange, e.VerticalChange, Keyboard.Modifiers);
            handle.PreviewMouseLeftButtonDown += (_, e) =>
            {
                if (!sizing || e.ClickCount != 2) return;
                e.Handled = true;
                if (!ResetNatural()) NativeFormatUnavailable?.Invoke();
            };
            handle.DragCompleted += (_, e) => End(e.Canceled);
            handle.PreviewKeyDown += (_, e) =>
            {
                if (e.Key == Key.Escape && dragStart != null) { CancelDrag(); e.Handled = true; return; }
                var (x, y) = e.Key switch
                {
                    Key.Left => (-1, 0), Key.Right => (1, 0), Key.Up => (0, -1), Key.Down => (0, 1), _ => (0, 0),
                };
                if ((x, y) == (0, 0)) return;
                e.Handled = true;
                int step = Keyboard.Modifiers.HasFlag(ModifierKeys.Shift) ? 10 : 1;
                Nudge(sizing, x * step, y * step, hx, hy);
            };
        }
    }

    /// <summary>A finished drag or nudge.</summary>
    internal event Action<CameraOptions>? Proposed;
    internal event Action? NativeFormatUnavailable;
    /// <summary>The rectangle under the pointer, for live pixel readouts. Nothing is written.</summary>
    internal event Action<CameraOptions>? Dragging;

    /// <summary>The last or current drag changes the size rather than the position.</summary>
    internal bool IsResizing => resizing;
    internal Rect Placement => NativeSettingsScene.GetPlace(frame);
    internal double PreviewAspect => scene.Aspect;
    internal bool HasPicture => illustrationPicture != null;
    internal Size CanvasRenderSize => scene.CanvasSize;
    internal string Caption
    {
        get => AutomationProperties.GetHelpText(this);
        private set => AutomationProperties.SetHelpText(this, value);
    }

    internal bool Editable
    {
        get => editable;
        set
        {
            if (!value) CancelDrag();
            editable = move.IsEnabled = value;
            foreach (var (handle, _, _) in resizeHandles)
            {
                handle.IsEnabled = value;
                handle.Visibility = value ? Visibility.Visible : Visibility.Collapsed;
            }
        }
    }

    internal void Show(CameraOptions options, CameraCanvas recording, CameraAnchor from, double previewAspect, string label, CameraCanvas? displayed = null, CameraCanvas? envelope = null)
    {
        // A preference changed under the pointer: the drag no longer describes what is saved.
        var nextDisplayed = displayed ?? recording;
        if (dragStart != null && (options != dragStart || canvas != recording || displayedCanvas != nextDisplayed)) CancelDrag();
        shown = options;
        canvas = recording;
        displayedCanvas = nextDisplayed;
        anchor = from;
        scene.Aspect = previewAspect;
        scene.PixelCanvas = displayed;
        scene.PixelEnvelope = envelope;
        scene.MaxWidth = MaxWidth = 460;
        scene.InvalidateMeasure();
        tag.Text = label;
        Draw(dragged ?? shown);
        var camera = shown.Normalized();
        Caption = (camera.Crop ? "Fills the frame and crops the edges" : "Shows the whole picture inside the frame") +
            (camera.Mirror ? ", mirrored." : ", not mirrored.") + (camera.Enabled ? "" : " Camera recording is off.");
    }

    internal void SetPicture(ImageSource? source)
    {
        illustrationPicture = source;
        UpdatePicture();
    }

    internal void SetLivePicture(ImageSource? source, int width, int height)
    {
        if (ReferenceEquals(source, livePicture) && width == liveWidth && height == liveHeight) return;
        livePicture = source;
        liveWidth = width;
        liveHeight = height;
        UpdatePicture();
    }

    private void UpdatePicture()
    {
        picture.Source = livePicture ?? illustrationPicture;
        if (picture.Source is System.Windows.Media.Imaging.BitmapSource bitmap)
        {
            picture.Width = livePicture != null && liveWidth > 0 ? liveWidth : bitmap.PixelWidth;
            picture.Height = livePicture != null && liveHeight > 0 ? liveHeight : bitmap.PixelHeight;
            subject.Child = picture;
        }
        else subject.Child = figure;
    }

    internal void CancelDrag()
    {
        if (dragStart == null) return;
        dragStart = dragged = segmentStart = null;
        var handle = activeHandle;
        activeHandle = null;
        handle?.CancelDrag();
        Draw(shown);
        Dragging?.Invoke(shown);
    }

    /// <summary>A bounded, in-memory decode of one local picture the user chose. The file is not kept open.</summary>
    internal static System.Windows.Media.Imaging.BitmapSource LoadPicture(string path)
    {
        if (!System.IO.Path.IsPathFullyQualified(path) || path.StartsWith(@"\\", StringComparison.Ordinal))
            throw new System.IO.InvalidDataException("Choose a picture stored on this PC.");
        var file = new System.IO.FileInfo(path);
        if (!file.Exists || file.Length == 0 || file.Length > MaximumPictureBytes)
            throw new System.IO.InvalidDataException("Choose a picture smaller than 20 MB.");
        using var stream = new System.IO.FileStream(path, System.IO.FileMode.Open, System.IO.FileAccess.Read, System.IO.FileShare.Read);
        var header = System.Windows.Media.Imaging.BitmapDecoder.Create(stream,
            System.Windows.Media.Imaging.BitmapCreateOptions.DelayCreation,
            System.Windows.Media.Imaging.BitmapCacheOption.None).Frames[0];
        int width = header.PixelWidth, height = header.PixelHeight;
        if (width is < 1 or > MaximumPictureSide || height is < 1 or > MaximumPictureSide)
            throw new System.IO.InvalidDataException("That picture is too large.");
        stream.Position = 0;
        var image = new System.Windows.Media.Imaging.BitmapImage();
        image.BeginInit();
        image.CacheOption = System.Windows.Media.Imaging.BitmapCacheOption.OnLoad;
        image.CreateOptions = System.Windows.Media.Imaging.BitmapCreateOptions.IgnoreColorProfile;
        if (width >= height) image.DecodePixelWidth = Math.Min(width, DecodedPictureSide);
        else image.DecodePixelHeight = Math.Min(height, DecodedPictureSide);
        image.StreamSource = stream;
        image.EndInit();
        image.Freeze();
        return image;
    }

    internal bool ResetNatural()
    {
        if (!editable || livePicture == null || liveWidth <= 0 || liveHeight <= 0) return false;
        CancelDrag();
        var next = CameraPlacement.NaturalSize(shown, canvas, liveWidth, liveHeight);
        resizing = true;
        if (next != shown) Proposed?.Invoke(next);
        return true;
    }

    private void Begin(Thumb handle, int hx, int hy)
    {
        if (!editable) return;
        resizing = handle != move;
        activeHandle = handle;
        handleX = hx;
        handleY = hy;
        dragStart = dragged = segmentStart = shown;
        dragCanvasSize = scene.CanvasSize;
        dragModifiers = resizing ? Keyboard.Modifiers & (ModifierKeys.Shift | ModifierKeys.Alt) : ModifierKeys.None;
        accumulated = new Vector();
        pointer = handle.IsDragging ? Mouse.GetPosition(scene) : new Point();
        handle.Focus();
    }

    // Thumb's own coordinates move with the rectangle. Read the pointer in the stable
    // scene coordinate system instead, and keep an unsnapped accumulated displacement.
    private void Drag(Thumb handle, double horizontal, double vertical, ModifierKeys modifiers)
    {
        if (activeHandle != handle || dragged is not { } current || segmentStart is not { } start ||
            dragCanvasSize.Width <= 0 || dragCanvasSize.Height <= 0) return;
        if (scene.CanvasSize != dragCanvasSize) { CancelDrag(); return; }
        var delta = new Vector(horizontal, vertical);
        if (handle.IsDragging)
        {
            var now = Mouse.GetPosition(scene);
            delta = now - pointer;
            pointer = now;
        }
        modifiers = resizing ? modifiers & (ModifierKeys.Shift | ModifierKeys.Alt) : ModifierKeys.None;
        if (modifiers != dragModifiers)
        {
            segmentStart = start = current;
            accumulated = new Vector();
            dragModifiers = modifiers;
        }
        if (delta.LengthSquared == 0) return;
        accumulated += delta;
        double dx = accumulated.X / dragCanvasSize.Width, dy = accumulated.Y / dragCanvasSize.Height;
        var projected = CameraPlacement.ProjectEditable(start, canvas, displayedCanvas);
        if (resizing)
        {
            dragged = CameraPlacement.TransformPreview(start, canvas, displayedCanvas,
                handleX, handleY, dx, dy, !modifiers.HasFlag(ModifierKeys.Shift),
                modifiers.HasFlag(ModifierKeys.Alt));
        }
        else
        {
            double x = CameraPlacement.MapTravel(projected.X + dx, projected.Width, start.Width);
            double y = CameraPlacement.MapTravel(projected.Y + dy, projected.Height, start.Height);
            double sx = projected.Width >= 1 ? 0 : SnapDistance / dragCanvasSize.Width * (1 - start.Width) / (1 - projected.Width);
            double sy = projected.Height >= 1 ? 0 : SnapDistance / dragCanvasSize.Height * (1 - start.Height) / (1 - projected.Height);
            dragged = CameraPlacement.MoveTo(start, canvas, projected.Width >= 1 ? start.X : x,
                projected.Height >= 1 ? start.Y : y, sx, sy);
        }
        Draw(dragged);
        scene.UpdateLayout();
        Dragging?.Invoke(dragged);
    }

    private void End(bool canceled)
    {
        if (dragStart is not { } start || dragged is not { } result) return;
        dragStart = dragged = segmentStart = null;
        activeHandle = null;
        if (canceled || result == start || !editable)
        {
            Draw(shown);
            Dragging?.Invoke(shown);
        }
        else Proposed?.Invoke(result);
    }

    private void Nudge(bool sizing, int dx, int dy, int hx, int hy)
    {
        if (!editable || dragStart != null) return;
        CameraOptions next;
        if (sizing)
        {
            next = CameraPlacement.Transform(shown, hx, hy, dx / (double)canvas.Width,
                dy / (double)canvas.Height, LockAspect, false);
        }
        else
        {
            int x = CameraPlacement.OffsetX(shown, canvas, anchor.Horizontal) + (anchor.Horizontal == CameraEdge.End ? -dx : dx);
            int y = CameraPlacement.OffsetY(shown, canvas, anchor.Vertical) + (anchor.Vertical == CameraEdge.End ? -dy : dy);
            var across = CameraPlacement.OffsetRange(shown.Width, canvas.Width, anchor.Horizontal);
            var down = CameraPlacement.OffsetRange(shown.Height, canvas.Height, anchor.Vertical);
            next = CameraPlacement.Place(shown, canvas, anchor,
                dx == 0 ? CameraPlacement.OffsetX(shown, canvas, anchor.Horizontal) : Math.Clamp(x, across.Minimum, across.Maximum),
                dy == 0 ? CameraPlacement.OffsetY(shown, canvas, anchor.Vertical) : Math.Clamp(y, down.Minimum, down.Maximum));
            // An untouched axis keeps its exact stored value.
            next = next with { X = dx == 0 ? shown.X : next.X, Y = dy == 0 ? shown.Y : next.Y };
        }
        if (next != shown) Proposed?.Invoke(next);
    }

    private void Draw(CameraOptions options)
    {
        var camera = CameraPlacement.ProjectEditable(options, canvas, displayedCanvas);
        NativeSettingsScene.SetPlace(frame, new Rect(camera.X, camera.Y, camera.Width, camera.Height));
        subject.Stretch = camera.Crop ? Stretch.UniformToFill : Stretch.Uniform;
        subject.RenderTransform = new ScaleTransform(camera.Mirror ? -1 : 1, 1);

    }

    private static Thumb Handle(string id, string name, System.Windows.Media.Brush fill)
    {
        var surface = new FrameworkElementFactory(typeof(Border), "surface");
        surface.SetValue(Border.BackgroundProperty, new TemplateBindingExtension(System.Windows.Controls.Control.BackgroundProperty));
        surface.SetValue(Border.BorderBrushProperty, System.Windows.Media.Brushes.Transparent);
        surface.SetValue(Border.BorderThicknessProperty, new Thickness(2));
        surface.SetValue(Border.CornerRadiusProperty, new CornerRadius(3));
        var template = new ControlTemplate(typeof(Thumb)) { VisualTree = surface };
        var focused = new Trigger { Property = UIElement.IsKeyboardFocusedProperty, Value = true };
        focused.Setters.Add(new Setter(Border.BorderBrushProperty, new DynamicResourceExtension("AccentFg"), "surface"));
        template.Triggers.Add(focused);
        var thumb = new Thumb { Template = template, Background = fill, Focusable = true, IsTabStop = true, FocusVisualStyle = null };
        if (fill != System.Windows.Media.Brushes.Transparent) { thumb.Width = 12; thumb.Height = 12; }
        AutomationProperties.SetAutomationId(thumb, id);
        AutomationProperties.SetName(thumb, name);
        return thumb;
    }

    private static SolidColorBrush Paint(string colour)
    {
        var brush = (SolidColorBrush)new BrushConverter().ConvertFromInvariantString(colour)!;
        brush.Freeze();
        return brush;
    }

    // The approved design's drawn scene. Fixed illustration colours, independent of the theme.
    private static FrameworkElement CameraScene()
    {
        var sky = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(0, 1) };
        foreach (var (colour, at) in new[] { ("#C9E7B8", 0d), ("#7FB48A", .3), ("#2F6B48", .62), ("#16301F", 1d) })
            sky.GradientStops.Add(new GradientStop(Paint(colour).Color, at));
        var light = new LinearGradientBrush
        {
            StartPoint = new Point(0, 0), EndPoint = new Point(.11, .035), SpreadMethod = GradientSpreadMethod.Repeat,
        };
        var ray = System.Windows.Media.Color.FromArgb(24, 255, 255, 230);
        var none = System.Windows.Media.Color.FromArgb(0, 255, 255, 230);
        foreach (var (colour, at) in new[] { (ray, 0d), (ray, .3), (none, .3), (none, 1d) })
            light.GradientStops.Add(new GradientStop(colour, at));
        var shapes = new System.Windows.Controls.Canvas { Width = 100, Height = 100 };
        foreach (var (data, colour) in new[]
        {
            ("M0,100 L0,22 L4,42 L8,14 L12,40 L16,26 L21,52 L24,100 Z", "#0F2418"),
            ("M78,100 L80,48 L84,24 L88,44 L92,12 L96,38 L100,20 L100,100 Z", "#0D2015"),
            ("M47.5,72 A8.4,18 0 1 0 64.3,72 A8.4,18 0 1 0 47.5,72 Z", "#0D070F"),
        })
            shapes.Children.Add(new System.Windows.Shapes.Path { Data = Geometry.Parse(data), Fill = Paint(colour) });
        var layers = new Grid { IsHitTestVisible = false };
        layers.Children.Add(new System.Windows.Shapes.Rectangle { Fill = sky });
        layers.Children.Add(new System.Windows.Shapes.Rectangle { Fill = light });
        layers.Children.Add(new Viewbox { Stretch = Stretch.Fill, Child = shapes });
        return layers;
    }

    // A 16:9 camera picture, deliberately asymmetric so mirroring shows. Other frame shapes show fit or crop.
    private static FrameworkElement CameraFigure()
    {
        var back = new LinearGradientBrush(Paint("#4B4F63").Color, Paint("#2A2C38").Color, new Point(0, 0), new Point(.4, 1));
        var drawing = new System.Windows.Controls.Canvas { Width = 160, Height = 90, ClipToBounds = true, Background = back };
        void Dot(double x, double y, double width, double height, string colour)
        {
            var dot = new System.Windows.Shapes.Ellipse { Width = width, Height = height, Fill = Paint(colour) };
            System.Windows.Controls.Canvas.SetLeft(dot, x);
            System.Windows.Controls.Canvas.SetTop(dot, y);
            drawing.Children.Add(dot);
        }
        Dot(30, 64, 100, 60, "#3A3F5C");
        Dot(60, 16, 40, 40, "#D7A88A");
        Dot(136, 10, 10, 10, "#8F93AA");
        return drawing;
    }
}

/// <summary>The composition beside its controls; one column when narrow or when search hides either side.</summary>
internal sealed class NativeCameraSplitPanel : Panel
{
    internal const double Breakpoint = 640;
    private const double Gap = 16;

    private (UIElement? Lead, UIElement[] Following) Shown()
    {
        var all = InternalChildren.Cast<UIElement>().ToArray();
        var lead = all.Length > 0 && all[0].Visibility != Visibility.Collapsed ? all[0] : null;
        return (lead, all.Skip(1).Where(c => c.Visibility != Visibility.Collapsed).ToArray());
    }

    private static (double Lead, double Following, bool Split) Widths(double width, UIElement? lead, UIElement[] rest)
    {
        if (lead == null || rest.Length == 0 || !double.IsFinite(width) || width < Breakpoint) return (width, width, false);
        // V2.2 at its 868 DIP card interior: 494 preview column, 16 gap, 358 controls.
        double following = Math.Clamp(width * .42, 340, 358);
        return (width - following - Gap, following, true);
    }

    protected override Size MeasureOverride(Size available)
    {
        var (lead, rest) = Shown();
        var widths = Widths(available.Width, lead, rest);
        double left = 0, right = 0, widest = 0;
        if (lead != null)
        {
            lead.Measure(new Size(widths.Lead, double.PositiveInfinity));
            left = lead.DesiredSize.Height;
            widest = lead.DesiredSize.Width;
        }
        foreach (var child in rest)
        {
            child.Measure(new Size(widths.Following, double.PositiveInfinity));
            right += child.DesiredSize.Height;
            widest = Math.Max(widest, child.DesiredSize.Width);
        }
        return new Size(double.IsFinite(available.Width) ? available.Width : widest,
            widths.Split ? Math.Max(left, right) : left + right);
    }

    protected override Size ArrangeOverride(Size final)
    {
        var (lead, rest) = Shown();
        var widths = Widths(final.Width, lead, rest);
        double x = widths.Split ? widths.Lead + Gap : 0, y = 0;
        if (lead != null)
        {
            lead.Arrange(new Rect(0, 0, widths.Lead, lead.DesiredSize.Height));
            if (!widths.Split) y = lead.DesiredSize.Height;
        }
        foreach (var child in rest)
        {
            child.Arrange(new Rect(x, y, widths.Following, child.DesiredSize.Height));
            y += child.DesiredSize.Height;
        }
        return final;
    }
}
