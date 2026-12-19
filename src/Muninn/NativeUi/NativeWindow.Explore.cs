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
    private static readonly (ExploreStop Stop, string Title, string Body, string Icon, string Ink)[] ExploreStopsInfo =
    [
        (ExploreStop.AutoFrame, "explore.autoframe.title", "explore.autoframe.summary", "crop", "Accent"),
        (ExploreStop.OverlapJoin, "explore.overlap.title", "explore.overlap.summary", "layers", "Warn"),
        (ExploreStop.EditExport, "explore.edit.title", "explore.edit.summary", "scissors", "Ok"),
    ];

    /// <summary>Display geometry for the Auto Frame sample. Tests replace it; nothing here opens a source.</summary>
    internal static Func<IReadOnlyList<Recording.MonitorInfo>> ExploreDisplays = Monitors.List;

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
            var eyebrow = GuideEyebrow(line);
            eyebrow.VerticalAlignment = VerticalAlignment.Center;
            top.Children.Add(eyebrow);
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

        void Title(string headingKey, string goalKey)
        {
            body.Children.Add(GuideHeading(GuideText.Get(headingKey), 1, 24));
            body.Children.Add(GuideCaption(GuideText.Get(goalKey), "Fg2", 14));
        }

        void RenderOverview()
        {
            int seen = settings.ExploreStopsSeen;
            Header(GuideText.Plural("explore.seen", FirstClipGuideState.SeenCount(seen)));
            Title("explore.overview.title", "explore.overview.goal");
            var tiles = ExploreStopsInfo.Select(info =>
            {
                bool done = FirstClipGuideState.Seen(seen, info.Stop);
                string title = GuideText.Get(info.Title);
                var tile = GuideTile(info.Icon, GuideText.Format("explore.stop.numbered", (int)info.Stop, title), GuideText.Get(info.Body),
                    GuideText.Get(done ? "explore.stop.seen" : "explore.stop.try"), info.Ink);
                var open = new Button { Content = tile, Template = GuideBareTemplate(typeof(Button)), Cursor = Cursors.Hand,
                    Height = double.NaN, HorizontalContentAlignment = HorizontalAlignment.Stretch };
                Res(open, FocusVisualStyleProperty, "SetupFocusRing");
                Auto(open, "ExploreOpen." + info.Stop, GuideText.Format("explore.stop.open", title));
                open.MouseEnter += (_, _) => Res(tile, Border.BackgroundProperty, "Raised2");
                open.MouseLeave += (_, _) => Res(tile, Border.BackgroundProperty, "Raised");
                open.Click += (_, _) => Go(info.Stop);
                return (FrameworkElement)open;
            }).ToArray();
            body.Children.Add(GuideArt(GuideText.Get("explore.overview.art"), GuideText.Get("explore.overview.art.note"), "Ok", GuideFlow(tiles)));
            body.Children.Add(status.Root);
            status.Show(GuideText.Get("explore.safety"));
            var actions = Actions();
            var next = FirstClipGuideState.NextUnseen(seen);
            if (next != ExploreStop.Overview)
                Primary(actions, GuideText.Format(seen == 0 ? "explore.start" : "explore.resume", GuideText.Get(TitleOf(next))),
                    "ExploreResume", () => Go(next));
            else
                Primary(actions, GuideText.Get("explore.restart"), "ExploreRestart", () => Go(ExploreStop.AutoFrame));
        }

        static string TitleOf(ExploreStop item) => ExploreStopsInfo.First(x => x.Stop == item).Title;

        // A synthetic game frame (corridor, door, crosshair, HUD) drawn only from theme tokens at 16:9.
        // The sample game picture, drawn for a 16:9 (256 wide) or 4:3 (192 wide) game.
        static Canvas Scene(double w)
        {
            double c = w / 2;
            var scene = new Canvas { Width = w, Height = 144, ClipToBounds = true };
            // An opaque base: some themes use translucent Line, which would vanish into the black viewer bars.
            Res(scene, Panel.BackgroundProperty, "Sunken");
            void Fill(Shape shape, string token)
            {
                Res(shape, Shape.FillProperty, token);
                scene.Children.Add(shape);
            }
            Polygon Poly(params double[] xy)
            {
                var points = new PointCollection();
                for (int i = 0; i < xy.Length; i += 2) points.Add(new Point(xy[i], xy[i + 1]));
                return new Polygon { Points = points };
            }
            Fill(Poly(0, 0, w, 0, c + 32, 50, c - 32, 50), "Raised");
            Fill(Poly(0, 144, w, 144, c + 32, 96, c - 32, 96), "Raised2");
            Fill(Poly(0, 0, c - 32, 50, c - 32, 96, 0, 144), "Line");
            Fill(Poly(w, 0, c + 32, 50, c + 32, 96, w, 144), "Line");
            var back = new Rectangle { Width = 64, Height = 46 };
            Canvas.SetLeft(back, c - 32); Canvas.SetTop(back, 50);
            Fill(back, "Panel");
            var door = new Rectangle { Width = 20, Height = 34 };
            Canvas.SetLeft(door, c - 10); Canvas.SetTop(door, 62);
            Fill(door, "Accent");
            foreach (var (x, y, hw, hh) in new[] { (c - 1, 70.0, 2.0, 10.0), (c - 5, 74.0, 10.0, 2.0) })
            {
                var hair = new Rectangle { Width = hw, Height = hh };
                Canvas.SetLeft(hair, x); Canvas.SetTop(hair, y);
                Fill(hair, "Ok");
            }
            foreach (var (y, hw, ink) in new[] { (120.0, 30.0, "Ok"), (126.0, 22.0, "Accent") })
            {
                var hud = new Rectangle { Width = hw, Height = 3, RadiusX = 1.5, RadiusY = 1.5 };
                Canvas.SetLeft(hud, 10); Canvas.SetTop(hud, y);
                Fill(hud, ink);
            }
            return scene;
        }

        // The sample as it plays: the recording with bars beside the game, the game cropped to its own
        // shape, or a 16:9 frame zoomed to the action. All frames share one box so they scale to one height.
        static FrameworkElement Screen(string mode, string frameInk, double recording, double game)
        {
            var scene = Scene(game);
            if (mode == "zoom") scene.RenderTransform = new ScaleTransform(1.5, 1.5, game / 2, 70);
            double width = mode switch { "off" => recording, "bars" => game, _ => 256 };
            // Clip the picture to the frame's rounded inside so zoomed corners never poke out.
            var picture = new Grid { Clip = new RectangleGeometry(new Rect(0, 0, width - 3, 141), 3, 3) };
            picture.Children.Add(scene);
            var video = new Border { Width = width, Height = 144, Child = picture,
                BorderThickness = new Thickness(1.5), CornerRadius = new CornerRadius(4) };
            scene.HorizontalAlignment = HorizontalAlignment.Center;
            scene.VerticalAlignment = VerticalAlignment.Center;
            Res(video, Border.BackgroundProperty, "Viewer");
            Res(video, Border.BorderBrushProperty, frameInk);
            var box = new Grid { Width = recording, Height = 144, Children = { video } };
            return new Viewbox { Stretch = Stretch.Uniform, Child = box, MaxHeight = 150, HorizontalAlignment = HorizontalAlignment.Center };
        }

        static FrameworkElement FramePanel(string eyebrowKey, string eyebrowInk, FrameworkElement screen, string captionKey, string detailKey)
        {
            var panel = new StackPanel();
            var eyebrow = GuideEyebrow(GuideText.Get(eyebrowKey), eyebrowInk);
            eyebrow.Margin = new Thickness(0, 0, 0, 8);
            panel.Children.Add(eyebrow);
            panel.Children.Add(screen);
            var caption = GuideCaption(GuideText.Get(captionKey), "Fg1", 13);
            caption.FontWeight = FontWeights.SemiBold;
            caption.TextAlignment = TextAlignment.Center;
            caption.Margin = new Thickness(0, 10, 0, 0);
            panel.Children.Add(caption);
            var detail = GuideCaption(GuideText.Get(detailKey));
            detail.TextAlignment = TextAlignment.Center;
            panel.Children.Add(detail);
            return panel;
        }

        void RenderAutoFrame()
        {
            string mode = "off";
            bool ultrawide;
            try { ultrawide = FirstClipGuideState.HasUltrawide(ExploreDisplays()); }
            catch (Exception) { ultrawide = false; }
            // Ultrawide: a 16:9 game in a 21:9 recording. Otherwise: a 4:3 game in a 16:9 recording.
            double recording = ultrawide ? 336 : 256, game = ultrawide ? 256 : 192;
            Title("explore.autoframe.heading", "explore.autoframe.goal");
            var art = new ContentControl { Focusable = false, IsTabStop = false };
            AutomationProperties.SetName(art, GuideText.Get("explore.sample.name"));
            body.Children.Add(art);
            void Apply()
            {
                string after = mode == "off" ? "Line2" : "Ok";
                var (size, detail, result) = mode switch
                {
                    "bars" => (ultrawide ? "explore.autoframe.after.bars" : "explore.autoframe.after.bars.standard",
                        "explore.autoframe.after.bars.detail", "explore.autoframe.result.bars"),
                    "zoom" => ("explore.autoframe.after.zoom", "explore.autoframe.after.zoom.detail", "explore.autoframe.result.zoom"),
                    _ => ("explore.autoframe.after.off", "explore.autoframe.after.off.detail", "explore.autoframe.result.off"),
                };
                art.Content = GuideArt(GuideText.Get("explore.autoframe.art"),
                    GuideText.Get(ultrawide ? "explore.autoframe.note" : "explore.autoframe.note.standard"), "Fg3",
                    GuideFlow(120,
                        FramePanel("explore.autoframe.before", "Fg3", Screen("off", "Line2", recording, game),
                            ultrawide ? "explore.autoframe.before.size" : "explore.autoframe.before.size.standard",
                            ultrawide ? "explore.autoframe.before.detail" : "explore.autoframe.before.detail.standard"),
                        FramePanel("explore.autoframe.after", after, Screen(mode, after, recording, game), size, detail)));
                status.Show(GuideText.Get(result));
            }
            var options = new WrapPanel();
            AutomationProperties.SetName(options, GuideText.Get("explore.autoframe.options"));
            Choice(options, "ExploreFrame", GuideText.Get("explore.autoframe.off"), "ExploreFrameOff", true, () => { mode = "off"; Apply(); });
            Choice(options, "ExploreFrame", GuideText.Get("explore.autoframe.bars"), "ExploreFrameBars", false, () => { mode = "bars"; Apply(); });
            Choice(options, "ExploreFrame", GuideText.Get("explore.autoframe.zoom"), "ExploreFrameZoom", false, () => { mode = "zoom"; Apply(); });
            body.Children.Add(options);
            body.Children.Add(status.Root);
            Apply();
            body.Children.Add(GuideCaption(GuideText.Get("explore.autoframe.where"), "Fg3", 12.5));
        }

        void RenderOverlap()
        {
            bool joined = false;
            Title("explore.overlap.heading", "explore.overlap.goal");
            var art = new ContentControl { Focusable = false, IsTabStop = false };
            body.Children.Add(art);
            Button? toggle = null;
            (double, string)[] ticks = [(0, "0:00"), (0.25, "0:10"), (0.5, "0:20"), (0.75, "0:30"), (1, "0:40")];
            void Show()
            {
                var combined = joined
                    ? new GuideSegment(0, 1, GuideText.Get("explore.overlap.joined"), "Ok", true, GuideText.Get("explore.overlap.joined.detail"))
                    : new GuideSegment(0, 1, GuideText.Get("explore.overlap.pending"), "Fg3", false);
                art.Content = GuideArt(GuideText.Get("explore.overlap.art"), GuideText.Get("explore.sample.note"), "Fg3",
                    GuideTimeline(ticks,
                        new GuideLane(GuideText.Format("explore.overlap.save", 1), "Accent",
                            new GuideSegment(0, 0.75, GuideText.Format("explore.overlap.range", "0:00", "0:30"), "Accent", true)),
                        new GuideLane(GuideText.Format("explore.overlap.save", 2), "Accent",
                            new GuideSegment(0.25, 1, GuideText.Format("explore.overlap.range", "0:10", "0:40"), "Accent", true)),
                        new GuideLane(GuideText.Get("explore.overlap.shared.lane"), "Warn",
                            new GuideSegment(0.25, 0.75, GuideText.Get("explore.overlap.shared"), "Warn", false, GuideText.Get("explore.overlap.shared.detail"))),
                        new GuideLane(GuideText.Get("explore.overlap.combined"), joined ? "Ok" : "Fg3", combined)));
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
            body.Children.Add(GuideCaption(GuideText.Get("explore.overlap.failure"), "Fg3", 12.5));
        }

        void RenderEdit()
        {
            const int Length = 30;
            Title("explore.edit.heading", "explore.edit.goal");
            var art = new ContentControl { Focusable = false, IsTabStop = false };
            AutomationProperties.SetName(art, GuideText.Get("explore.sample.name"));
            body.Children.Add(art);
            (double, string)[] ticks = Enumerable.Range(0, 7).Select(i => (i / 6.0, GuideText.Format("explore.edit.tick", i * 5))).ToArray();
            Slider Handle(string id, string nameKey, double value, out TextBlock heading)
            {
                heading = GuideLine("", 14, "Fg1");
                heading.FontWeight = FontWeights.SemiBold;
                body.Children.Add(heading);
                var slider = new Slider { Minimum = 0, Maximum = Length, Value = value, TickFrequency = 1, IsSnapToTickEnabled = true,
                    SmallChange = 1, LargeChange = 5, Margin = new Thickness(0, 0, 0, 8) };
                Res(slider, FocusVisualStyleProperty, "SetupFocusRing");
                Auto(slider, id, GuideText.Get(nameKey));
                body.Children.Add(slider);
                return slider;
            }
            var start = Handle("ExploreTrimStart", "explore.edit.start", 5, out var startHeading);
            var end = Handle("ExploreTrimEnd", "explore.edit.end", 20, out var endHeading);
            var result = new ContentControl { Focusable = false, IsTabStop = false };
            void Update()
            {
                if (end.Value <= start.Value) end.Value = Math.Min(Length, start.Value + 1);
                if (start.Value >= end.Value) start.Value = Math.Max(0, end.Value - 1);
                int from = (int)start.Value, to = (int)end.Value, kept = to - from;
                art.Content = GuideArt(GuideText.Get("explore.edit.art"), GuideText.Plural("explore.edit.length", Length), "Fg3",
                    GuideTimeline(ticks,
                        new GuideLane(GuideText.Get("explore.edit.lane.sample"), "Fg3",
                            new GuideSegment(0, 1, GuideText.Get("explore.edit.lane.sample.text"), "Fg3", false)),
                        new GuideLane(GuideText.Get("explore.edit.lane.trim"), "Accent",
                            new GuideSegment(from / (double)Length, to / (double)Length, GuideText.Plural("explore.edit.kept", kept), "Accent", true))));
                // The visible label carries the value; the slider exposes it to assistive technology itself.
                startHeading.Text = GuideText.Format("explore.edit.start.value", from);
                endHeading.Text = GuideText.Format("explore.edit.end.value", to);
                AutomationProperties.SetHelpText(start, GuideText.Format("explore.edit.range", from, to));
                AutomationProperties.SetHelpText(end, GuideText.Format("explore.edit.range", from, to));
                result.Content = null;
                status.Show(GuideText.Format("explore.edit.range", from, to));
            }
            start.ValueChanged += (_, _) => Update();
            end.ValueChanged += (_, _) => Update();
            var tools = new WrapPanel();
            tools.Children.Add(GuideButton(GuideText.Get("explore.edit.export"), "ExploreExport", () =>
            {
                long kept = (long)(end.Value - start.Value);
                result.Content = GuideArt(GuideText.Get("explore.edit.result.art"), GuideText.Get("explore.sample.note"), "Fg3",
                    GuideFlow(
                        GuideTile("film", GuideText.Get("explore.edit.original"), GuideText.Plural("explore.edit.length", Length),
                            GuideText.Get("explore.edit.original.detail"), "Fg3"),
                        GuideTile("export", GuideText.Get("explore.edit.new"), GuideText.Plural("explore.edit.length", kept),
                            GuideText.Get("explore.edit.new.detail"), "Ok")));
                status.Show(GuideText.Plural("explore.edit.exported", kept), GuideSeverity.Ready);
                // The result appears below the fold; bring it into view without moving keyboard focus.
                result.Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () => result.BringIntoView());
            }, help: GuideText.Get("explore.edit.export.help")));
            body.Children.Add(tools);
            body.Children.Add(status.Root);
            body.Children.Add(result);
            Update();
            body.Children.Add(GuideCaption(GuideText.Get("explore.edit.where"), "Fg3", 12.5));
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
                Dispatcher.BeginInvoke(DispatcherPriority.Input, () => FocusGuideScreen(scroll, body, primary, "ExploreLeave"));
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
