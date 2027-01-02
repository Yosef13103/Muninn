using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using Muninn.Recording;
using Mx = Muninn.NativeUi.MixerBoardModel;
using Button = System.Windows.Controls.Button;
using TextBox = System.Windows.Controls.TextBox;
using ToggleButton = System.Windows.Controls.Primitives.ToggleButton;

namespace Muninn.NativeUi;

internal sealed partial class NativeSettingsView
{
    /// <summary>
    /// App mixer for Settings › Audio: the shared groups sit side by side as channel strips, with Own tracks and Off as
    /// destinations below, and everything stacks when narrow. Reads the current config through <paramref name="read"/> and hands every
    /// change to <paramref name="write"/> as a new immutable <see cref="MixerConfig"/>; the parent owns saving and the
    /// microphone. <paramref name="list"/> is a user-visible snapshot of audible apps, refreshed on demand.
    /// </summary>
    internal FrameworkElement MixerBoard(Func<MixerConfig> read, Action<MixerConfig> write,
        Func<Task<IReadOnlyList<MixerApp>>> list) => new MixerBoardUi(read, write, list).Root;

    // Structure is rebuilt only on moves and listings. Search, the background filter and level drags touch existing
    // elements, and a level drag commits once on release.
    private sealed class MixerBoardUi
    {
        private const string DragFormat = "Muninn.MixerAppKey";
        private const double ScrollEdge = 40, ScrollStep = 16;

        private sealed record Section(string Channel, Border Frame, FrameworkElement? Gain, TextBlock Count, TextBlock Hint,
            StackPanel Panel, List<Card> Cards);

        private sealed class Card(Mx.MixerRow row)
        {
            internal Mx.MixerRow Row { get; } = row;
            internal Border Frame { get; } = new();
        }

        private readonly Func<MixerConfig> read;
        private readonly Action<MixerConfig> write;
        private readonly Func<Task<IReadOnlyList<MixerApp>>> list;
        private readonly StackPanel root = new();
        private readonly StackPanel board = new() { Margin = new Thickness(0, 12, 0, 0), AllowDrop = true };
        private readonly StackPanel groups = new();
        // Equal strips per row; the panel reflows by width without rebuilding or reparenting a card.
        private readonly NativeSettingsColumnsPanel strips = new() { MinColumnWidth = 180, MaxColumns = 4, ColumnGap = 8, RowGap = 8 };
        private readonly NativeSettingsColumnsPanel destinations = new()
        {
            MinColumnWidth = 180, MaxColumns = 2, ColumnGap = 8, RowGap = 8, Margin = new Thickness(0, 8, 0, 0),
        };
        private readonly TextBox search = new() { VerticalContentAlignment = VerticalAlignment.Center };
        private readonly ToggleButton background;
        private readonly Button refresh;
        private readonly TextBlock summary, status;
        private readonly List<Section> sections = [];
        private MixerApp[] apps = [];
        private bool listed, listing;
        private string? focusKey, dropChannel;
        private Mx.MixerRow? dragRow;
        private MixerConfig? dragConfig;
        private Point? pressed;
        private ScrollViewer? dragScroller;

        internal FrameworkElement Root => root;

        internal MixerBoardUi(Func<MixerConfig> read, Action<MixerConfig> write, Func<Task<IReadOnlyList<MixerApp>>> list)
        {
            this.read = read;
            this.write = write;
            this.list = list;
            AutomationProperties.SetAutomationId(root, "MixerBoard");
            AutomationProperties.SetName(root, MixerText.Get("mixer.title"));
            bool on = read().Enabled;

            // Explicit opt-in. The explanation is visible and also the switch's help text.
            var switchPanel = SwitchControl(MixerText.Get("mixer.enabled"), "MixerEnabled", on, out var enabled);
            AutomationProperties.SetHelpText(enabled, MixerText.Get("mixer.enabled.help"));
            var header = new DockPanel { LastChildFill = true };
            DockPanel.SetDock(switchPanel, Dock.Right);
            header.Children.Add(switchPanel);
            var title = Text(MixerText.Get("mixer.enabled"), "Fg1", 13, FontWeights.SemiBold);
            title.VerticalAlignment = VerticalAlignment.Center;
            header.Children.Add(title);
            root.Children.Add(header);
            root.Children.Add(SubText(MixerText.Get("mixer.enabled.help")));

            var tools = new Grid();
            tools.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            tools.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var searchHost = new Grid();
            search.SetResourceReference(FrameworkElement.StyleProperty, "SearchTextBox");
            AutomationProperties.SetName(search, MixerText.Get("mixer.search"));
            AutomationProperties.SetAutomationId(search, "MixerSearch");
            AutomationProperties.SetHelpText(search, MixerText.Get("mixer.search.help"));
            var placeholder = Text(MixerText.Get("mixer.search"), "Fg3", 12, FontWeights.Normal);
            placeholder.IsHitTestVisible = false;
            placeholder.TextWrapping = TextWrapping.NoWrap;
            placeholder.VerticalAlignment = VerticalAlignment.Center;
            placeholder.Margin = new Thickness(9, 0, 0, 0);
            searchHost.Children.Add(search);
            searchHost.Children.Add(placeholder);
            tools.Children.Add(searchHost);
            refresh = new Button { Content = MixerText.Get("mixer.refresh"), Margin = new Thickness(8, 0, 0, 0) };
            refresh.SetResourceReference(FrameworkElement.StyleProperty, "StandardButton");
            AutomationProperties.SetAutomationId(refresh, "MixerRefresh");
            AutomationProperties.SetHelpText(refresh, MixerText.Get("mixer.refresh.help"));
            Grid.SetColumn(refresh, 1);
            tools.Children.Add(refresh);
            board.Children.Add(tools);
            // One line of context: how to move apps and what is listed, beside the background filter.
            var backgroundPanel = SwitchControl(MixerText.Get("mixer.background"), "MixerBackground", false, out background);
            var backgroundLabel = Text(MixerText.Get("mixer.background"), "Fg2", 12, FontWeights.Normal);
            backgroundLabel.VerticalAlignment = VerticalAlignment.Center;
            backgroundLabel.Margin = new Thickness(0, 0, 10, 0);
            backgroundPanel.Children.Insert(0, backgroundLabel);
            var context = new NativeReflowRow { Margin = new Thickness(0, 10, 0, 10), Gap = 16 };
            summary = Text("", "Fg3", 12, FontWeights.Normal);
            AutomationProperties.SetAutomationId(summary, "MixerSummary");
            var notes = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            notes.Children.Add(Text(MixerText.Get("mixer.hint"), "Fg2", 12, FontWeights.Normal));
            notes.Children.Add(summary);
            context.Children.Add(notes);
            context.Children.Add(backgroundPanel);
            board.Children.Add(context);
            status = Text("", "Fg2", 12, FontWeights.Normal);
            status.Margin = new Thickness(0, 0, 0, 8);
            status.Visibility = Visibility.Collapsed;
            AutomationProperties.SetAutomationId(status, "MixerStatus");
            AutomationProperties.SetLiveSetting(status, AutomationLiveSetting.Polite);
            board.Children.Add(status);
            AutomationProperties.SetName(groups, MixerText.Get("mixer.board.name"));
            AutomationProperties.SetAutomationId(groups, "MixerGroups");
            groups.Children.Add(strips);
            groups.Children.Add(destinations);
            board.Children.Add(groups);
            board.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
            root.Children.Add(board);

            enabled.Checked += (_, _) => SetEnabled(true);
            enabled.Unchecked += (_, _) => SetEnabled(false);
            search.TextChanged += (_, _) =>
            {
                placeholder.Visibility = search.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
                ApplyFilter();
            };
            search.KeyDown += (_, e) =>
            {
                if (e.Key != Key.Escape || search.Text.Length == 0) return;
                search.Clear();
                e.Handled = true;
            };
            background.Checked += (_, _) => ApplyFilter();
            background.Unchecked += (_, _) => ApplyFilter();
            refresh.Click += (_, _) => _ = RefreshAsync();
            board.PreviewDragOver += (_, e) => ScrollWhileDragging(e);
            // The gaps between strips are not drop targets.
            board.DragOver += (_, e) => { e.Effects = DragDropEffects.None; e.Handled = true; };
            root.Loaded += (_, _) => { if (!listed && board.Visibility == Visibility.Visible) _ = RefreshAsync(); };
            Rebuild();
        }

        private void SetEnabled(bool value)
        {
            var config = read();
            if (config.Enabled != value) write(config with { Enabled = value });
            board.Visibility = value ? Visibility.Visible : Visibility.Collapsed;
            if (value && !listed) _ = RefreshAsync();
        }

        private async Task RefreshAsync()
        {
            if (listing) return;
            listing = listed = true;
            refresh.IsEnabled = false;
            Say(MixerText.Get("mixer.refreshing"));
            try
            {
                apps = Mx.Unique(await list());
                Say(null);
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                Say(MixerText.Get("mixer.list.failed"));
            }
            finally
            {
                listing = false;
                refresh.IsEnabled = true;
            }
            Rebuild();
        }

        private void Say(string? message)
        {
            status.Text = message ?? "";
            status.Visibility = message is null ? Visibility.Collapsed : Visibility.Visible;
            if (message is not null)
                UIElementAutomationPeer.CreatePeerForElement(status)?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
        }

        private void Commit(Func<MixerConfig, MixerConfig> change)
        {
            var config = read();
            var next = change(config);
            if (!ReferenceEquals(next, config)) write(next);
        }

        private void Rebuild()
        {
            var config = read();
            int solo = Mx.SoloCount(config);
            var rows = Mx.Merge(config, apps);
            strips.Children.Clear();
            destinations.Children.Clear();
            sections.Clear();
            foreach (string channel in Mx.Channels)
            {
                var section = BuildSection(channel, config, solo);
                foreach (var row in rows.Where(r => r.Channel == channel))
                {
                    var card = new Card(row);
                    AutomationProperties.SetAutomationId(card.Frame, "MixerApp:" + row.Key);
                    section.Cards.Add(card);
                    section.Panel.Children.Add(card.Frame);
                }
                sections.Add(section);
                (Mx.IsGroup(channel) ? strips : destinations).Children.Add(section.Frame);
            }
            ApplyFilter();
            RestoreFocus();
        }

        private void RestoreFocus()
        {
            if (focusKey is not { } key) return;
            focusKey = null;
            var target = sections.SelectMany(s => s.Cards).FirstOrDefault(c => c.Row.Key == key)?.Frame;
            if (target is null) return;
            // After layout, so the rebuilt menu button can take keyboard focus.
            target.Dispatcher.InvokeAsync(() =>
            {
                var menu = ((Grid)target.Child).Children.OfType<Button>().FirstOrDefault();
                if (menu is { IsVisible: true }) menu.Focus();
                target.BringIntoView();
            }, DispatcherPriority.Input);
        }

        private void ApplyFilter()
        {
            string query = search.Text.Trim();
            bool reveal = background.IsChecked == true;
            int shown = 0, hiddenBackground = 0;
            foreach (var section in sections)
            {
                int visible = 0, total = section.Cards.Count;
                foreach (var card in section.Cards)
                {
                    bool on = Mx.Visible(card.Row, query, reveal);
                    if (on && card.Frame.Child == null) BuildCard(card);
                    card.Frame.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
                    if (on) visible++;
                    else if (card.Row.Background && Mx.Matches(card.Row, query)) hiddenBackground++;
                }
                shown += visible;
                section.Count.Text = total == 0 ? "" : visible == total
                    ? MixerText.Format("mixer.group.count", total)
                    : MixerText.Format("mixer.group.count.filtered", visible, total);
                section.Hint.Text = total == 0 ? MixerText.Get("mixer.group.empty")
                    : visible == 0 ? MixerText.Get("mixer.group.filtered") : "";
                section.Hint.Visibility = section.Hint.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
                section.Panel.Visibility = visible > 0 ? Visibility.Visible : Visibility.Collapsed;
                if (section.Gain is not null) section.Gain.Visibility = total > 0 ? Visibility.Visible : Visibility.Collapsed;
                AutomationProperties.SetItemStatus(section.Frame, section.Count.Text);
            }
            summary.Text = hiddenBackground > 0
                ? MixerText.Format("mixer.summary.hidden", shown, hiddenBackground)
                : MixerText.Plural("mixer.summary", shown);
        }

        private static string ChannelBrush(string channel) => channel switch
        {
            Mx.Game => "CaptureSourceGame",
            Mx.Chat => "CaptureSourceDiscord",
            Mx.Media => "CaptureSourceDesktop",
            Mx.Aux => "CaptureSourceOther",
            Mx.Solo => "AccentFg",
            _ => "Fg3",
        };

        private Section BuildSection(string channel, MixerConfig config, int solo)
        {
            // Strips in a row share its height, so an empty group is still a full-size drop target.
            var frame = new Border { BorderThickness = new Thickness(1), Padding = new Thickness(10, 9, 10, 10), AllowDrop = true };
            Highlight(frame, false);
            frame.SetResourceReference(Border.CornerRadiusProperty, "Radius8");
            AutomationProperties.SetAutomationId(frame, "MixerGroup:" + channel);
            AutomationProperties.SetName(frame, MixerText.Channel(channel));
            var stack = new StackPanel();
            frame.Child = stack;

            var head = new DockPanel();
            var dot = new Ellipse { Width = 8, Height = 8, Margin = new Thickness(0, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center };
            dot.SetResourceReference(Shape.FillProperty, ChannelBrush(channel));
            DockPanel.SetDock(dot, Dock.Left);
            head.Children.Add(dot);
            var count = Text("", "Fg3", 12, FontWeights.Normal);
            count.TextWrapping = TextWrapping.NoWrap;
            count.VerticalAlignment = VerticalAlignment.Center;
            count.Margin = new Thickness(8, 0, 0, 0);
            AutomationProperties.SetAutomationId(count, "MixerGroupCount:" + channel);
            DockPanel.SetDock(count, Dock.Right);
            head.Children.Add(count);
            var name = Text(MixerText.Channel(channel), "Fg1", 13, FontWeights.SemiBold);
            name.TextWrapping = TextWrapping.NoWrap;
            name.TextTrimming = TextTrimming.CharacterEllipsis;
            head.Children.Add(name);
            stack.Children.Add(head);

            string? help = channel switch
            {
                Mx.Solo => MixerText.Format("mixer.channel.solo.help", solo, Mx.MaxSolo),
                Mx.Off => MixerText.Get("mixer.channel.off.help"),
                _ => null,
            };
            if (help is not null) stack.Children.Add(SubText(help));

            FrameworkElement? gain = null;
            if (Mx.IsGroup(channel))
            {
                gain = Level(MixerText.Format("mixer.group.level.name", MixerText.Channel(channel)),
                    "MixerGroupLevel:" + channel, Mx.GroupLevel(config, channel), v => Commit(c => Mx.SetGroup(c, channel, v)));
                gain.ToolTip = MixerText.Get("mixer.group.level");
                gain.Margin = new Thickness(0, 6, 0, 2);
                stack.Children.Add(gain);
            }
            var panel = new StackPanel();
            stack.Children.Add(panel);
            var hint = SubText("");
            stack.Children.Add(hint);

            frame.DragEnter += (_, e) => DragOverGroup(frame, channel, e);
            frame.DragOver += (_, e) => DragOverGroup(frame, channel, e);
            frame.DragLeave += (_, e) => { Highlight(frame, false); e.Handled = true; };
            frame.Drop += (_, e) =>
            {
                Highlight(frame, false);
                if (Accepts(channel, e)) dropChannel = channel;
                e.Handled = true;
            };
            return new Section(channel, frame, gain, count, hint, panel, []);
        }

        private void BuildCard(Card card)
        {
            var row = card.Row;
            var frame = card.Frame;
            frame.BorderThickness = new Thickness(1);
            frame.Padding = new Thickness(6, 4, 4, 4);
            frame.Margin = new Thickness(0, 6, 0, 0);
            frame.SetResourceReference(Border.BackgroundProperty, "Raised2");
            frame.SetResourceReference(Border.BorderBrushProperty, "Line");
            frame.SetResourceReference(Border.CornerRadiusProperty, "Radius6");
            string state = !row.Present ? MixerText.Get("mixer.app.absent") : row.Background ? MixerText.Get("mixer.app.background") : "";
            AutomationProperties.SetName(frame, state.Length == 0
                ? MixerText.Format("mixer.app.name", row.Name, MixerText.Channel(row.Channel))
                : MixerText.Format("mixer.app.name.state", row.Name, MixerText.Channel(row.Channel), state));

            var grid = new Grid();
            // Name and menu above, level below: the same card fits a strip or a full-width stack.
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            frame.Child = grid;

            // Grip and name are the drag handle; the slider and the menu button keep their own input.
            var handle = new DockPanel { Background = Brushes.Transparent, Cursor = System.Windows.Input.Cursors.SizeAll, VerticalAlignment = VerticalAlignment.Center };
            var include = new CheckBox { IsChecked = row.Channel != Mx.Off, VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 8, 0), Cursor = System.Windows.Input.Cursors.Arrow };
            AutomationProperties.SetAutomationId(include, "MixerInclude:" + row.Key);
            AutomationProperties.SetName(include, MixerText.Format("mixer.app.include", row.Name));
            include.ToolTip = MixerText.Format("mixer.app.include", row.Name);
            include.Click += (_, _) => Move(row, include.IsChecked == true ? Mx.Game : Mx.Off);
            DockPanel.SetDock(include, Dock.Left);
            handle.Children.Add(include);
            var grip = Text("≡", "Fg3", 14, FontWeights.Normal);
            grip.Margin = new Thickness(0, 0, 8, 0);
            grip.VerticalAlignment = VerticalAlignment.Center;
            DockPanel.SetDock(grip, Dock.Left);
            handle.Children.Add(grip);
            var names = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            var name = Text(row.Name, row.Present ? "Fg1" : "Fg2", 13, FontWeights.Normal);
            name.TextWrapping = TextWrapping.NoWrap;
            name.TextTrimming = TextTrimming.CharacterEllipsis;
            name.ToolTip = row.Name == row.Key ? row.Name : $"{row.Name} ({row.Key})";
            names.Children.Add(name);
            if (state.Length > 0) names.Children.Add(Text(state, "Fg3", 11, FontWeights.Normal));
            handle.Children.Add(names);
            grid.Children.Add(handle);

            if (row.Channel != Mx.Off)
            {
                var level = Level(MixerText.Format("mixer.level.name", row.Name), "MixerAppLevel:" + row.Key, row.Volume,
                    v => Commit(c => Mx.SetLevel(c, row.Key, row.Name, v)));
                level.Margin = new Thickness(0, 2, 4, 2);
                Grid.SetRow(level, 1);
                Grid.SetColumnSpan(level, 2);
                grid.Children.Add(level);
            }

            var menu = new Button { Content = "⋯", MinWidth = 28, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(4, 0, 0, 0) };
            menu.SetResourceReference(FrameworkElement.StyleProperty, "SmallGhostButton");
            AutomationProperties.SetName(menu, MixerText.Format("mixer.menu.button", row.Name));
            AutomationProperties.SetAutomationId(menu, "MixerAppMenu:" + row.Key);
            AutomationProperties.SetHelpText(menu, MixerText.Get("mixer.menu.tooltip"));
            menu.ToolTip = MixerText.Get("mixer.menu.tooltip");
            menu.Click += (_, _) => OpenMenu(menu, row, PlacementMode.Bottom);
            Grid.SetColumn(menu, 1);
            grid.Children.Add(menu);

            frame.MouseRightButtonUp += (_, e) => { e.Handled = true; OpenMenu(frame, row, PlacementMode.MousePoint); };
            handle.MouseLeftButtonDown += (_, e) => pressed = e.GetPosition(root);
            handle.MouseLeftButtonUp += (_, _) => pressed = null;
            handle.MouseMove += (_, e) => StartDrag(frame, row, e);
        }

        // Shared group and app level: slider plus value. The value updates live; the config is written once per drag.
        private static FrameworkElement Level(string name, string id, int value, Action<int> commit)
        {
            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star), MinWidth = 72 });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var slider = new Slider
            {
                Minimum = Mx.MinLevel, Maximum = Mx.MaxLevel, SmallChange = 1, LargeChange = 10, Value = value,
                IsMoveToPointEnabled = true, VerticalAlignment = VerticalAlignment.Center,
            };
            slider.SetResourceReference(FrameworkElement.StyleProperty, "EdScrub");
            AutomationProperties.SetName(slider, name);
            AutomationProperties.SetAutomationId(slider, id);
            AutomationProperties.SetHelpText(slider, MixerText.Get("mixer.level.help"));
            grid.Children.Add(slider);
            var shown = Text(MixerText.Level(value), "Fg2", 12, FontWeights.Normal);
            shown.TextWrapping = TextWrapping.NoWrap;
            shown.TextAlignment = TextAlignment.Right;
            shown.MinWidth = 40;
            shown.VerticalAlignment = VerticalAlignment.Center;
            shown.Margin = new Thickness(8, 0, 0, 0);
            Grid.SetColumn(shown, 1);
            grid.Children.Add(shown);

            bool dragging = false;
            int committed = value;
            void Apply()
            {
                int next = (int)Math.Round(slider.Value);
                if (next == committed) return;
                committed = next;
                commit(next);
            }
            slider.AddHandler(Thumb.DragStartedEvent, new DragStartedEventHandler((_, _) => dragging = true), true);
            slider.AddHandler(Thumb.DragCompletedEvent, new DragCompletedEventHandler((_, _) =>
            {
                dragging = false;
                Apply();
            }), true);
            slider.ValueChanged += (_, _) =>
            {
                shown.Text = MixerText.Level((int)Math.Round(slider.Value));
                if (!dragging) Apply();
            };
            return grid;
        }

        private void OpenMenu(FrameworkElement target, Mx.MixerRow row, PlacementMode placement)
        {
            var config = read();
            int level = Mx.Rules(config).FirstOrDefault(r => string.Equals(r.Key, row.Key, StringComparison.OrdinalIgnoreCase))?.Volume ?? Mx.DefaultLevel;
            var menu = new ContextMenu { PlacementTarget = target, Placement = placement, MinWidth = 210 };
            AutomationProperties.SetName(menu, MixerText.Format("mixer.menu.button", row.Name));
            foreach (string group in Mx.Groups)
                menu.Items.Add(Item(MixerText.Format("mixer.menu.move", MixerText.Channel(group)), group, row, true));
            menu.Items.Add(Item(MixerText.Format("mixer.menu.solo", Mx.SoloCount(config), Mx.MaxSolo), Mx.Solo, row,
                Mx.CanMove(config, row.Key, Mx.Solo)));
            menu.Items.Add(Item(MixerText.Get("mixer.menu.off"), Mx.Off, row, true));
            bool reset = row.Channel != Mx.Off && level != Mx.DefaultLevel, forget = !row.Present && row.Ruled;
            if (reset || forget) menu.Items.Add(new Separator());
            if (reset)
                menu.Items.Add(MenuAction(MixerText.Get("mixer.menu.reset"), "MixerReset", () =>
                {
                    Commit(c => Mx.SetLevel(c, row.Key, row.Name, Mx.DefaultLevel));
                    focusKey = row.Key;
                    Rebuild();
                }));
            if (forget)
                menu.Items.Add(MenuAction(MixerText.Get("mixer.menu.forget"), "MixerForget", () =>
                {
                    Commit(c => Mx.Forget(c, row.Key));
                    Rebuild();
                    Say(MixerText.Format("mixer.forgot", row.Name));
                }));
            menu.IsOpen = true;
        }

        private MenuItem Item(string header, string channel, Mx.MixerRow row, bool allowed)
        {
            bool current = row.Channel == channel;
            var item = MenuAction(header, "MixerMove:" + channel, () => Move(row, channel));
            item.IsCheckable = false;
            item.IsChecked = current;
            item.IsEnabled = allowed && !current;
            return item;
        }

        private static MenuItem MenuAction(string header, string id, Action click)
        {
            // Header is a TextBlock so app or channel names never become access keys.
            var item = new MenuItem { Header = new TextBlock { Text = header } };
            AutomationProperties.SetName(item, header);
            AutomationProperties.SetAutomationId(item, id);
            item.Click += (_, _) => click();
            return item;
        }

        private void Move(Mx.MixerRow row, string channel)
        {
            var config = read();
            var next = Mx.Move(config, row.Key, row.Name, channel);
            if (ReferenceEquals(next, config))
            {
                if (!Mx.CanMove(config, row.Key, channel)) Say(MixerText.Format("mixer.solo.full", Mx.MaxSolo));
                return;
            }
            write(next);
            focusKey = row.Key;
            Rebuild();
            Say(MixerText.Format("mixer.moved", row.Name, MixerText.Channel(channel)));
        }

        private void StartDrag(Border frame, Mx.MixerRow row, MouseEventArgs e)
        {
            if (pressed is not { } start || e.LeftButton != MouseButtonState.Pressed) return;
            var now = e.GetPosition(root);
            if (Math.Abs(now.X - start.X) < SystemParameters.MinimumHorizontalDragDistance &&
                Math.Abs(now.Y - start.Y) < SystemParameters.MinimumVerticalDragDistance) return;
            pressed = null;
            dragRow = row;
            dragConfig = read();
            dropChannel = null;
            dragScroller = Scroller(root);
            frame.Opacity = 0.55;
            try
            {
                DragDrop.DoDragDrop(frame, new DataObject(DragFormat, row.Key), DragDropEffects.Move);
            }
            finally
            {
                frame.Opacity = 1;
                dragRow = null;
                dragConfig = null;
                dragScroller = null;
                foreach (var section in sections) Highlight(section.Frame, false);
            }
            // Rebuild after the drag loop has released its source element.
            if (dropChannel is { } channel)
            {
                dropChannel = null;
                Move(row, channel);
            }
        }

        private static ScrollViewer? Scroller(DependencyObject element)
        {
            for (DependencyObject? parent = element; parent is not null; parent = VisualTreeHelper.GetParent(parent))
                if (parent is ScrollViewer viewer) return viewer;
            return null;
        }

        // Wheel input stops during a drag, so holding near an edge brings strips outside the page into reach.
        private void ScrollWhileDragging(DragEventArgs e)
        {
            if (dragRow is null || dragScroller is not { } viewer) return;
            double y = e.GetPosition(viewer).Y;
            double step = y < ScrollEdge ? -ScrollStep : y > viewer.ViewportHeight - ScrollEdge ? ScrollStep : 0;
            if (step != 0) viewer.ScrollToVerticalOffset(viewer.VerticalOffset + step);
        }

        private bool Accepts(string channel, DragEventArgs e) =>
            dragRow is { } row && e.Data.GetDataPresent(DragFormat) && row.Channel != channel &&
            Mx.CanMove(dragConfig ?? read(), row.Key, channel);

        private void DragOverGroup(Border frame, string channel, DragEventArgs e)
        {
            bool allowed = Accepts(channel, e);
            e.Effects = allowed ? DragDropEffects.Move : DragDropEffects.None;
            Highlight(frame, allowed);
            e.Handled = true;
        }

        private static void Highlight(Border frame, bool on)
        {
            if (frame.Tag is bool current && current == on) return;
            frame.Tag = on;
            frame.SetResourceReference(Border.BackgroundProperty, on ? "AccentTint" : "Raised");
            frame.SetResourceReference(Border.BorderBrushProperty, on ? "AccentLine" : "Line");
        }
    }
}
