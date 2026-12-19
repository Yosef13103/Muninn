using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using Muninn.Recording;

namespace Muninn.NativeUi;

/// <summary>
/// Explore Muninn: an optional tour on synthetic sample media drawn here from theme tokens. It never records,
/// opens, edits, exports or deletes the person's clips, writes no files and changes no recording setting. The
/// only thing it saves is its own progress, so it can be resumed independently of setup.
/// </summary>
public partial class NativeWindow
{
    private static readonly (ExploreStop Stop, string Title, string Body, string Kind)[] ExploreStopsInfo =
    [
        (ExploreStop.AutoFrame, "explore.autoframe.title", "explore.autoframe.summary", "explore.kind.hands-on"),
        (ExploreStop.OverlapJoin, "explore.overlap.title", "explore.overlap.summary", "explore.kind.illustration"),
        (ExploreStop.EditExport, "explore.edit.title", "explore.edit.summary", "explore.kind.hands-on"),
    ];

    private ScrollViewer BuildExploreGuide()
    {
        var settings = AppSettings.Current;
        var body = new StackPanel();
        var scroll = GuideSurface(body, "ExploreGuide", GuideText.Get("explore.name"));
        var status = new GuideStatus("ExploreStatus");
        var stop = FirstClipGuideState.Stop(settings.ExploreGuideStep);
        Button? primary = null;

        void Go(ExploreStop next)
        {
            stop = next;
            int seen = FirstClipGuideState.MarkSeen(settings.ExploreStopsSeen, next);
            bool saved = NativeSettingCommit.Change(() => settings.ExploreGuideStep, v => settings.ExploreGuideStep = v, (int)next) &&
                         NativeSettingCommit.Change(() => settings.ExploreStopsSeen, v => settings.ExploreStopsSeen = v, seen);
            Render(focus: true);
            if (!saved) status.Show(GuideText.Get("explore.progress.not-saved"), GuideSeverity.Warning);
        }

        void Header(string line)
        {
            var top = new DockPanel { Margin = new Thickness(0, 0, 0, 4) };
            var leave = GuideButton(GuideText.Get("explore.leave"), "ExploreLeave", LeaveGuide, "GhostButton",
                GuideText.Get("explore.leave.help"));
            DockPanel.SetDock(leave, Dock.Right);
            top.Children.Add(leave);
            top.Children.Add(GuideLine(line, 12, "Fg3"));
            body.Children.Add(top);
        }

        Panel Actions()
        {
            var actions = new WrapPanel { Margin = new Thickness(0, 12, 0, 0) };
            body.Children.Add(actions);
            return actions;
        }

        void Primary(Panel actions, string text, string id, Action run)
        {
            var button = GuideButton(text, id, run, "PrimaryButton");
            button.IsDefault = true;
            actions.Children.Add(button);
            primary = button;
        }

        void Choice(Panel host, string group, string text, string id, bool selected, Action chosen)
        {
            var option = new RadioButton
            {
                Content = GuideLine(text, 14, "Fg1"), GroupName = group, IsChecked = selected, MinHeight = 32,
                Margin = new Thickness(0, 0, 16, 4), VerticalContentAlignment = VerticalAlignment.Center,
            };
            Res(option, FocusVisualStyleProperty, "SetupFocusRing");
            Auto(option, id, text);
            option.Checked += (_, _) => chosen();
            host.Children.Add(option);
        }

        void RenderOverview()
        {
            int seen = settings.ExploreStopsSeen;
            Header(GuideText.Plural("explore.seen", FirstClipGuideState.SeenCount(seen)));
            body.Children.Add(GuideHeading(GuideText.Get("explore.overview.title"), 1, 24));
            body.Children.Add(GuideLine(GuideText.Get("explore.overview.goal")));
            body.Children.Add(status.Root);
            status.Show(GuideText.Get("explore.safety"));
            foreach (var (item, title, summary, kind) in ExploreStopsInfo)
            {
                var card = new Border { BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(8),
                    Padding = new Thickness(14), Margin = new Thickness(0, 6, 0, 6) };
                Res(card, Border.BorderBrushProperty, "Line");
                Res(card, Border.BackgroundProperty, "Panel");
                var content = new StackPanel();
                content.Children.Add(GuideHeading(GuideText.Format("explore.stop.numbered", (int)item, GuideText.Get(title)), 2, 16));
                content.Children.Add(GuideLine(GuideText.Get(summary)));
                content.Children.Add(GuideLine(GuideText.Get(FirstClipGuideState.Seen(seen, item) ? "explore.stop.seen" : kind), 12, "Fg3"));
                var open = new WrapPanel();
                open.Children.Add(GuideButton(GuideText.Format("explore.stop.open", GuideText.Get(title)), "ExploreOpen." + item,
                    () => Go(item)));
                content.Children.Add(open);
                card.Child = content;
                body.Children.Add(card);
            }
            var actions = Actions();
            var next = FirstClipGuideState.NextUnseen(seen);
            if (next != ExploreStop.Overview)
                Primary(actions, GuideText.Format(seen == 0 ? "explore.start" : "explore.resume", GuideText.Get(TitleOf(next))),
                    "ExploreResume", () => Go(next));
            else
                Primary(actions, GuideText.Get("explore.restart"), "ExploreRestart", () => Go(ExploreStop.AutoFrame));
        }

        static string TitleOf(ExploreStop item) => ExploreStopsInfo.First(x => x.Stop == item).Title;

        Border SampleFrame(out Canvas scene, double height)
        {
            // Synthetic sample clip: theme shapes only, no image, video or path from the person's machine.
            scene = new Canvas { Width = 320, Height = 180, ClipToBounds = true };
            var sky = new Rectangle { Width = 320, Height = 180 };
            Res(sky, Shape.FillProperty, "Viewer");
            var ground = new Rectangle { Width = 320, Height = 52 };
            Res(ground, Shape.FillProperty, "Raised2");
            Canvas.SetTop(ground, 128);
            var player = new Ellipse { Width = 26, Height = 26 };
            Res(player, Shape.FillProperty, "Accent");
            Canvas.SetLeft(player, 196); Canvas.SetTop(player, 100);
            var target = new Rectangle { Width = 18, Height = 34, RadiusX = 3, RadiusY = 3 };
            Res(target, Shape.FillProperty, "AccentFg");
            Canvas.SetLeft(target, 252); Canvas.SetTop(target, 94);
            foreach (var shape in new UIElement[] { sky, ground, player, target }) scene.Children.Add(shape);
            var frame = new Border { Height = height, MaxWidth = 420, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(6),
                ClipToBounds = true, Margin = new Thickness(0, 8, 0, 8), HorizontalAlignment = HorizontalAlignment.Stretch };
            Res(frame, Border.BorderBrushProperty, "Line");
            Res(frame, Border.BackgroundProperty, "Sunken");
            AutomationProperties.SetName(frame, GuideText.Get("explore.sample.name"));
            return frame;
        }

        void RenderAutoFrame()
        {
            string mode = "off";
            bool before = false;
            body.Children.Add(GuideHeading(GuideText.Get("explore.autoframe.heading"), 1, 24));
            body.Children.Add(GuideLine(GuideText.Get("explore.autoframe.goal")));
            var frame = SampleFrame(out var scene, 200);
            var picture = new Viewbox { Stretch = Stretch.Uniform, Child = scene };
            var letterbox = new Border { Child = picture, Padding = new Thickness(0, 26, 0, 26) };
            frame.Child = letterbox;
            body.Children.Add(frame);
            body.Children.Add(GuideLine(GuideText.Get("explore.sample.label"), 12, "Fg3"));
            void Apply()
            {
                string effective = before ? "off" : mode;
                letterbox.Padding = effective == "off" ? new Thickness(0, 26, 0, 26) : new Thickness(0);
                picture.Stretch = effective == "off" ? Stretch.Uniform : Stretch.UniformToFill;
                scene.RenderTransform = effective == "zoom" ? new ScaleTransform(1.6, 1.6, 209, 113) : Transform.Identity;
                status.Show(GuideText.Get(before ? "explore.autoframe.result.before" : effective switch
                {
                    "bars" => "explore.autoframe.result.bars",
                    "zoom" => "explore.autoframe.result.zoom",
                    _ => "explore.autoframe.result.off",
                }));
            }
            var options = new WrapPanel();
            AutomationProperties.SetName(options, GuideText.Get("explore.autoframe.options"));
            Choice(options, "ExploreFrame", GuideText.Get("explore.autoframe.off"), "ExploreFrameOff", true, () => { mode = "off"; Apply(); });
            Choice(options, "ExploreFrame", GuideText.Get("explore.autoframe.bars"), "ExploreFrameBars", false, () => { mode = "bars"; Apply(); });
            Choice(options, "ExploreFrame", GuideText.Get("explore.autoframe.zoom"), "ExploreFrameZoom", false, () => { mode = "zoom"; Apply(); });
            body.Children.Add(options);
            var compare = new CheckBox { Content = GuideLine(GuideText.Get("explore.autoframe.compare"), 14, "Fg1"), MinHeight = 32,
                VerticalContentAlignment = VerticalAlignment.Center };
            Res(compare, FocusVisualStyleProperty, "SetupFocusRing");
            Auto(compare, "ExploreFrameCompare", GuideText.Get("explore.autoframe.compare"));
            compare.Checked += (_, _) => { before = true; Apply(); };
            compare.Unchecked += (_, _) => { before = false; Apply(); };
            body.Children.Add(compare);
            body.Children.Add(status.Root);
            Apply();
            body.Children.Add(GuideLine(GuideText.Get("explore.autoframe.where")));
        }

        Grid Timeline(params (double Start, double End, string Token, string Label)[] segments)
        {
            // Proportional columns keep the illustration readable at narrow widths and 200% text.
            const double Session = 60;
            var grid = new Grid { Margin = new Thickness(0, 4, 0, 4) };
            int row = 0;
            foreach (var (start, end, token, label) in segments)
            {
                grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                var track = new Grid { Margin = new Thickness(0, 2, 0, 2) };
                track.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(Math.Max(start, 0.001), GridUnitType.Star) });
                track.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(end - start, GridUnitType.Star) });
                track.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(Math.Max(Session - end, 0.001), GridUnitType.Star) });
                var bar = new Border { CornerRadius = new CornerRadius(4), MinHeight = 26, Padding = new Thickness(6, 2, 6, 2) };
                Res(bar, Border.BackgroundProperty, token);
                var text = T(label, 12, token == "Accent" ? "OnAccent" : "Fg1", true);
                text.TextWrapping = TextWrapping.Wrap;
                bar.Child = text;
                AutomationProperties.SetName(bar, label);
                Grid.SetColumn(bar, 1);
                track.Children.Add(bar);
                Grid.SetRow(track, row++);
                grid.Children.Add(track);
            }
            return grid;
        }

        void RenderOverlap()
        {
            bool joined = false;
            body.Children.Add(GuideHeading(GuideText.Get("explore.overlap.heading"), 1, 24));
            body.Children.Add(GuideLine(GuideText.Get("explore.overlap.goal")));
            body.Children.Add(GuideLine(GuideText.Get("explore.overlap.illustration"), 12, "Fg3"));
            var picture = new ContentControl { Focusable = false, IsTabStop = false };
            body.Children.Add(picture);
            Button? toggle = null;
            void Show()
            {
                picture.Content = joined
                    ? Timeline((10, 55, "Accent", GuideText.Format("explore.overlap.joined", "0:10", "0:55")))
                    : Timeline((10, 40, "Raised2", GuideText.Format("explore.overlap.save", 1, "0:10", "0:40")),
                               (25, 55, "Raised2", GuideText.Format("explore.overlap.save", 2, "0:25", "0:55")),
                               (25, 40, "AccentTint", GuideText.Format("explore.overlap.shared", "0:25", "0:40")));
                status.Show(GuideText.Get(joined ? "explore.overlap.result.joined" : "explore.overlap.result.separate"));
                if (toggle != null)
                {
                    string label = GuideText.Get(joined ? "explore.overlap.show-saves" : "explore.overlap.end-session");
                    toggle.Content = label;
                    AutomationProperties.SetName(toggle, label);
                }
            }
            var tools = new WrapPanel();
            toggle = GuideButton(GuideText.Get("explore.overlap.end-session"), "ExploreOverlapToggle", () => { joined = !joined; Show(); });
            tools.Children.Add(toggle);
            tools.Children.Add(GuideButton(GuideText.Get("explore.overlap.settings"), "ExploreOverlapSettings",
                () => OpenGuideSetting("recording.overlaps", "recording"), "GhostButton"));
            body.Children.Add(tools);
            body.Children.Add(status.Root);
            Show();
            body.Children.Add(GuideLine(GuideText.Get("explore.overlap.same-session")));
            body.Children.Add(GuideLine(GuideText.Get("explore.overlap.failure")));
        }

        void RenderEdit()
        {
            const int Length = 30;
            body.Children.Add(GuideHeading(GuideText.Get("explore.edit.heading"), 1, 24));
            body.Children.Add(GuideLine(GuideText.Get("explore.edit.goal")));
            var strip = new System.Windows.Controls.Primitives.UniformGrid { Columns = 6, Margin = new Thickness(0, 8, 0, 4) };
            var cells = new List<Border>();
            for (int i = 0; i < 6; i++)
            {
                var cell = new Border { MinHeight = 44, Margin = new Thickness(1), CornerRadius = new CornerRadius(3) };
                cells.Add(cell);
                strip.Children.Add(cell);
            }
            AutomationProperties.SetName(strip, GuideText.Get("explore.sample.name"));
            body.Children.Add(strip);
            body.Children.Add(GuideLine(GuideText.Get("explore.sample.label"), 12, "Fg3"));
            Slider Handle(string labelKey, string id, double value)
            {
                body.Children.Add(GuideLine(GuideText.Get(labelKey), 14, "Fg1"));
                var slider = new Slider { Minimum = 0, Maximum = Length, Value = value, TickFrequency = 1, IsSnapToTickEnabled = true,
                    SmallChange = 1, LargeChange = 5, Margin = new Thickness(0, 0, 0, 8) };
                Res(slider, FocusVisualStyleProperty, "SetupFocusRing");
                Auto(slider, id, GuideText.Get(labelKey));
                body.Children.Add(slider);
                return slider;
            }
            var start = Handle("explore.edit.start", "ExploreTrimStart", 5);
            var end = Handle("explore.edit.end", "ExploreTrimEnd", 20);
            void Update()
            {
                if (end.Value <= start.Value) end.Value = Math.Min(Length, start.Value + 1);
                if (start.Value >= end.Value) start.Value = Math.Max(0, end.Value - 1);
                for (int i = 0; i < cells.Count; i++)
                {
                    double from = i * Length / 6.0, to = from + Length / 6.0;
                    Res(cells[i], Border.BackgroundProperty, to > start.Value && from < end.Value ? "AccentTint" : "Sunken");
                }
                AutomationProperties.SetHelpText(start, GuideText.Format("explore.edit.range", (int)start.Value, (int)end.Value));
                AutomationProperties.SetHelpText(end, GuideText.Format("explore.edit.range", (int)start.Value, (int)end.Value));
                status.Show(GuideText.Format("explore.edit.range", (int)start.Value, (int)end.Value));
            }
            start.ValueChanged += (_, _) => Update();
            end.ValueChanged += (_, _) => Update();
            var tools = new WrapPanel();
            tools.Children.Add(GuideButton(GuideText.Get("explore.edit.export"), "ExploreExport", () =>
                status.Show(GuideText.Plural("explore.edit.exported", (long)(end.Value - start.Value)), GuideSeverity.Ready),
                help: GuideText.Get("explore.edit.export.help")));
            body.Children.Add(tools);
            body.Children.Add(status.Root);
            Update();
            body.Children.Add(GuideLine(GuideText.Get("explore.edit.where")));
        }

        void Render(bool focus)
        {
            primary = null;
            body.Children.Clear();
            if (stop == ExploreStop.Overview) RenderOverview();
            else
            {
                Header(GuideText.Format("explore.stop.position", (int)stop, FirstClipGuideState.ExploreStops, GuideText.Get(TitleOf(stop))));
                switch (stop)
                {
                    case ExploreStop.AutoFrame: RenderAutoFrame(); break;
                    case ExploreStop.OverlapJoin: RenderOverlap(); break;
                    default: RenderEdit(); break;
                }
                var actions = Actions();
                actions.Children.Add(GuideButton(GuideText.Get("explore.all-stops"), "ExploreAllStops", () => Go(ExploreStop.Overview)));
                if (stop < ExploreStop.EditExport)
                    Primary(actions, GuideText.Format("explore.next", GuideText.Get(TitleOf(stop + 1))), "ExploreNext", () => Go(stop + 1));
                else
                    Primary(actions, GuideText.Get("explore.finish"), "ExploreFinish", () => Go(ExploreStop.Overview));
            }
            if (focus)
                Dispatcher.BeginInvoke(DispatcherPriority.Input, () =>
                {
                    if (!closed && scroll.IsLoaded && primary != null) FocusInWindow(primary);
                });
        }

        scroll.PreviewKeyDown += (_, e) =>
        {
            if (e.Key != Key.Escape) return;
            e.Handled = true;
            LeaveGuide();
        };
        scroll.Loaded += (_, _) => Render(focus: true);
        // Opening a stop counts it as seen; the overview itself is never marked.
        if (stop != ExploreStop.Overview && !FirstClipGuideState.Seen(settings.ExploreStopsSeen, stop))
            NativeSettingCommit.Change(() => settings.ExploreStopsSeen, v => settings.ExploreStopsSeen = v,
                FirstClipGuideState.MarkSeen(settings.ExploreStopsSeen, stop));
        Render(focus: false);
        return scroll;
    }
}
