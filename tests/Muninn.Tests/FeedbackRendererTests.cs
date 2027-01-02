using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Muninn.Media;
using Muninn.Recording;
using Muninn.Shell;
using Brush = System.Windows.Media.Brush;
using Color = System.Windows.Media.Color;
using FontFamily = System.Windows.Media.FontFamily;
using Orientation = System.Windows.Controls.Orientation;

namespace Muninn.Tests;

/// <summary>V2.2 in-game feedback renderer. Every picture is drawn off screen from generated
/// fixtures: no capture, audio, camera, owner file or visible window.</summary>
[Collection("WPF controls")]
public sealed class FeedbackRendererTests
{
    private static readonly ClipNotificationDetails Details = new("Hollowmere", "Shared replay", "Game capture", "0:30",
        "1920 × 1080", "60 fps", "Alt+F10");

    // Long enough to wrap, so the pill reaches its widest.
    private static readonly ClipNotificationDetails Wide = Details with
        { Game = "The Extraordinarily Long Chronicles of Hollowmere: The Definitive Anniversary Edition" };

    private static IEnumerable<DependencyObject> Walk(DependencyObject root)
    {
        yield return root;
        foreach (var child in LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>())
            foreach (var next in Walk(child)) yield return next;
    }

    private static string Words(DependencyObject root) => string.Join(" | ", Walk(root).OfType<TextBlock>()
        .Select(text => AutomationProperties.GetName(text) is { Length: > 0 } name ? name : text.Text));

    private static NotificationBanner Banner(BannerKind kind, ClipOverlayOptions? options = null,
        ClipNotificationDetails? details = null, string? error = null, string title = "Clip saved")
    {
        options ??= new ClipOverlayOptions();
        // Built directly: an element removed from a host keeps its layout suspended.
        var banner = new NotificationBanner(kind, options, title, details, error);
        banner.LayoutTransform = new ScaleTransform(options.Size / 72, options.Size / 72);
        return banner;
    }

    private static Size Measure(FrameworkElement element)
    {
        element.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        element.Arrange(new Rect(element.DesiredSize));
        element.UpdateLayout();
        return element.DesiredSize;
    }

    [Fact]
    public void Every_recorder_title_selects_its_own_design_and_no_event_is_invented()
    {
        var expected = new Dictionary<ClipEvent, BannerKind>
        {
            [ClipEvent.ReplayEnabled] = BannerKind.ReplayEnabled, [ClipEvent.Saved] = BannerKind.Saved,
            [ClipEvent.DesktopStarted] = BannerKind.DesktopStarted, [ClipEvent.DesktopStopped] = BannerKind.DesktopStopped,
            [ClipEvent.Failed] = BannerKind.Failed, [ClipEvent.Inactive] = BannerKind.Inactive,
            [ClipEvent.GameStarted] = BannerKind.GameStarted,
            [ClipEvent.SaveAccepted] = BannerKind.SaveAccepted,
        };
        Assert.Equal(Enum.GetValues<ClipEvent>().Order(), expected.Keys.Order());
        var settings = new AppSettings();
        foreach (var (kind, design) in expected)
        {
            var feedback = ClipFeedback.From(settings, kind, "fixture");
            Assert.Equal(design, BannerStyle.KindFor(feedback.Title, feedback.Success));
        }
        // The titles the host uses for the critical channel and the settings preview.
        Assert.Equal(BannerKind.Interrupted, BannerStyle.KindFor("QuickClip recording interrupted", false));
        Assert.Equal(BannerKind.Recovered, BannerStyle.KindFor("QuickClip recording restored", true));
        Assert.Equal(BannerKind.Interrupted, BannerStyle.KindFor("Muninn recording interrupted", false));
        Assert.Equal(BannerKind.Recovered, BannerStyle.KindFor("Muninn recording restored", true));
        foreach(var kind in new[]{BannerKind.Interrupted,BannerKind.Recovered})
        {
            var preview=Assert.IsType<FeedbackEventPreview>(FeedbackEventPreview.For(kind));
            Assert.StartsWith(AppProfile.Name+" recording ",preview.Title);
            Assert.Equal(kind,BannerStyle.KindFor(preview.Title,preview.Success));
        }
        Assert.Equal(BannerKind.Saved, BannerStyle.KindFor("Clip saved (preview)", true));
        Assert.Equal(BannerKind.Failed, BannerStyle.KindFor("Unrecognised", false));
        // Proposed designs are unreachable from any live title.
        foreach (string title in new[] { "Export finished", "Export failed", "Low space on C:" })
            Assert.DoesNotContain("Proposed", BannerStyle.KindFor(title, true).ToString());
    }

    [Fact]
    public Task Banner_variants_use_fixed_surface_tokens_source_tags_and_problem_outline() => NativeOverlayTests.Sta(() =>
    {
        foreach (var kind in Enum.GetValues<BannerKind>())
        {
            var banner = Banner(kind, details: Details, title: kind.ToString());
            var size = Measure(banner);
            var style = BannerStyle.For(kind);
            Assert.InRange(size.Width, banner.MinWidth, NotificationBanner.MaximumWidth + .5);
            Assert.True(size.Height >= 48, $"{kind}: {size}");
            Assert.Equal(kind.ToString(), AutomationProperties.GetName(banner));
            Assert.Same(style.Colour, banner.AccentColour);
            bool problem = kind is BannerKind.Failed or BannerKind.Interrupted or BannerKind.ProposedJobFailed or BannerKind.CriticalSpace;
            Assert.Equal(problem ? Color.FromArgb(0x73, 255, 107, 107) : Color.FromArgb(0x1A, 255, 255, 255),
                ((SolidColorBrush)banner.Outline).Color);
            string words = Words(banner);
            // The pill names what is recorded in its second line, not with a source tag.
            Assert.DoesNotContain("GAME", words, StringComparison.Ordinal);
            Assert.DoesNotContain("DESKTOP", words, StringComparison.Ordinal);
        }
        return Task.CompletedTask;
    });

    [Fact]
    public Task Compact_and_detailed_keep_every_detail_toggle_and_only_saved_clips_are_detailed() => NativeOverlayTests.Sta(() =>
    {
        var all = new ClipOverlayOptions { ShowTitle = true, ShowSource = true, ShowResolution = true, ShowFps = true, ShowHotkey = true };
        var toggles = new (Func<ClipOverlayOptions, ClipOverlayOptions> Off, string Value, string Label)[]
        {
            (o => o with { ShowTitle = false }, "Shared replay", ""),
            (o => o with { ShowGame = false }, "Hollowmere", "Game"),
            (o => o with { ShowSource = false }, "Game capture", "Source"),
            (o => o with { ShowDuration = false }, "0:30", "Duration"),
            (o => o with { ShowResolution = false }, "1920 × 1080", "Resolution"),
            (o => o with { ShowFps = false }, "60 fps", "Frame rate"),
            (o => o with { ShowHotkey = false }, "Alt+F10", "Shortcut"),
        };
        foreach (var style in new[] { OverlayStyle.Compact, OverlayStyle.Detailed })
        {
            var options = all with { Style = style };
            const string warning = "2 GB left before the clip limit";
            var warned = Banner(BannerKind.Saved, options, Details with { StorageWarning = warning });
            Measure(warned);
            Assert.Contains(warning, Words(warned));
            var full = Banner(BannerKind.Saved, options, Details);
            Assert.DoesNotContain(warning, Words(full));
            Assert.Equal(style == OverlayStyle.Detailed, full.Detailed);
            Measure(full);
            // The pill shortens the resolution to its height.
            string Shown(string value) => style == OverlayStyle.Compact && value == "1920 × 1080" ? "1080p" : value;
            foreach (var (_, value, label) in toggles)
            {
                Assert.Contains(Shown(value), Words(full) + Keys(full));
                if (style == OverlayStyle.Detailed && label.Length > 0) Assert.Contains(label, Words(full));
            }
            foreach (var (off, value, _) in toggles)
            {
                var banner = Banner(BannerKind.Saved, off(options), Details);
                Measure(banner);
                Assert.DoesNotContain(Shown(value), Words(banner) + Keys(banner));
            }
        }
        var compact = Banner(BannerKind.Saved, all, Details);
        Assert.Contains("Shared replay · Hollowmere · Game capture · 0:30 · 1080p · 60 fps · Alt+F10", Words(compact));
        // Other events and failures stay on the compact line even with the Detailed preference.
        var detailed = all with { Style = OverlayStyle.Detailed };
        Assert.False(Banner(BannerKind.GameStarted, detailed, Details).Detailed);
        var failed = Banner(BannerKind.Failed, detailed, Details, "Replay buffer unavailable · nothing was written");
        Assert.False(failed.Detailed);
        Assert.Contains("nothing was written", Words(failed));
        Assert.DoesNotContain("Hollowmere", Words(failed));
        return Task.CompletedTask;

        static string Keys(NotificationBanner banner) => string.Join(" | ", Walk(banner).OfType<TextBlock>()
            .SelectMany(text => text.Inlines.OfType<System.Windows.Documents.InlineUIContainer>())
            .Select(container => ((TextBlock)((Border)container.Child).Child).Text));
    });

    [Fact]
    public Task The_pill_shows_name_and_duration_until_more_is_asked_for() => NativeOverlayTests.Sta(() =>
    {
        var saved = new ClipNotificationDetails("Overwatch", "Overwatch 12-00-00", "Game · Display 1", "01:00",
            "1920 × 1080", "60 FPS");
        string Said(ClipOverlayOptions options, ClipNotificationDetails details)
        {
            var banner = Banner(BannerKind.Saved, options, details, title: "Clip Saved");
            Measure(banner);
            return Words(banner);
        }

        Assert.Equal("Clip saved | Overwatch · 1:00", Said(new(), saved));
        Assert.Equal("Clip saved | Overwatch · 1:00 · 1080p · 60 fps", Said(new() { ShowResolution = true, ShowFps = true }, saved));
        Assert.Equal("Clip saved | Desktop · 1:00", Said(new(), saved with { Game = null, Subject = "Desktop" }));
        // A warning takes the place of the details.
        Assert.Equal("Clip saved | Partial clip · 24 s of 60 s saved", Said(new(), saved with { Partial = "Partial clip · 24 s of 60 s saved" }));
        var started = Banner(BannerKind.GameStarted, details: new("Overwatch", null, null, null), title: "Game recording started");
        Assert.Equal("Recording | Overwatch", Words(started));

        // Values the fuller banner saved do not switch the extra details back on.
        var restored = System.Text.Json.JsonSerializer.Deserialize<ClipOverlayOptions>(
            """{"ShowResolution":true,"ShowFps":true,"ShowSource":true,"ShowTitle":true,"ShowDuration":true}""")!;
        Assert.False(restored.ShowResolution || restored.ShowFps || restored.ShowSource || restored.ShowTitle);
        Assert.True(restored.ShowDuration);
        return Task.CompletedTask;
    });

    [Fact]
    public Task Size_scales_the_reference_banner_and_opacity_stays_the_callers() => NativeOverlayTests.Sta(() =>
    {
        var reference = Measure(Banner(BannerKind.Saved, new() { Size = 72 }, Wide));
        foreach (double size in new[] { 24d, 72, 120, 240 })
        {
            var scaled = Measure(Banner(BannerKind.Saved, new() { Size = size }, Wide));
            Assert.InRange(Math.Abs(scaled.Width - reference.Width * size / 72), 0, 1.5);
            Assert.InRange(Math.Abs(scaled.Height - reference.Height * size / 72), 0, 2.5);
        }
        Assert.Equal(NotificationBanner.MaximumWidth, reference.Width, 1.0);
        return Task.CompletedTask;
    });

    [Fact]
    public Task Settings_stage_follows_configured_size_and_stays_inside_a_bounded_display() => NativeOverlayTests.Sta(() =>
    {
        (Rect Drawing, Rect Element, double Height) Draw(double size, int width, int height, double dpiScale = 1)
        {
            var stage = new Muninn.NativeUi.NativeFeedbackStage(null, _ => { });
            var banner = Banner(BannerKind.Saved, new() { Size = size }, Wide);
            void Update() => stage.Update(width, height, "Fixture display",
                [new(Muninn.NativeUi.FeedbackLayer.Banner, banner, OverlayAnchor.BottomRight, .5, true, factor => factor)],
                OverlayAnchor.BottomRight, false, "Fixture status", dpiScale);
            Update();
            for (int pass = 0; pass < 6; pass++)
            {
                // A repeated update must not rescale from the wider host.
                if (pass == 3) Update();
                stage.Measure(new Size(700, double.PositiveInfinity));
                stage.Arrange(new Rect(0, 0, 700, stage.DesiredSize.Height));
                stage.UpdateLayout();
            }
            var drawing = (FrameworkElement)((System.Windows.Controls.Decorator)stage.Child).Child;
            Rect Bounds(FrameworkElement element) => element.TransformToAncestor(stage).TransformBounds(new Rect(element.RenderSize));
            Assert.Equal(.5, banner.Opacity);
            Assert.DoesNotContain("Fixture", Words(stage));
            return (Bounds(drawing), Bounds(banner), stage.ActualHeight);
        }

        var reference = Draw(72, 1920, 1080);
        var twice = Draw(144, 1920, 1080);
        var dpi150 = Draw(72, 1920, 1080, 1.5);
        Assert.InRange(dpi150.Element.Width / reference.Element.Width, 1.45, 1.55);
        Assert.InRange(twice.Element.Width / reference.Element.Width, 1.95, 2.05);
        // True proportions: 380 DIP on a 1920-pixel display.
        Assert.InRange(reference.Element.Width / reference.Drawing.Width, 380d / 1920 - .01, 380d / 1920 + .01);
        foreach (var (width, height) in new[] { (1920, 1080), (1080, 1920), (3440, 1440) })
        foreach (double size in new[] { 24d, 72, 240 })
        {
            var (drawing, element, stageHeight) = Draw(size, width, height);
            Assert.True(stageHeight <= Muninn.NativeUi.NativeFeedbackStage.MaximumHeight + 1, $"{width}x{height}: {stageHeight}");
            Assert.Equal(width / (double)height, drawing.Width / drawing.Height, 1);
            Assert.True(element.Left >= drawing.Left - .5 && element.Right <= drawing.Right + .5 &&
                element.Top >= drawing.Top - .5 && element.Bottom <= drawing.Bottom + .5, $"{width}x{height}/{size}: {element} / {drawing}");
        }
        return Task.CompletedTask;
    });

    [Fact]
    public void Timing_enters_in_180_ms_and_leaves_in_160_ms_inside_the_configured_duration()
    {
        foreach (var (seconds, enter, exit) in new[] { (.6, .18, .44), (1.5, .18, 1.34), (60d, .18, 59.84) })
        {
            var timing = FeedbackMotion.Timing(seconds);
            Assert.Equal(enter, timing.EnterEnd, 6);
            Assert.Equal(exit, timing.ExitStart, 6);
            Assert.Equal(seconds, timing.End);
            var frames = FeedbackMotion.Life(0, .9, 0, seconds).KeyFrames.Cast<DoubleKeyFrame>().ToArray();
            Assert.Equal(new[] { 0, enter, exit, seconds }, frames.Select(f => Math.Round(f.KeyTime.TimeSpan.TotalSeconds, 6)));
            Assert.Equal(new[] { 0, .9, .9, 0 }, frames.Select(f => f.Value));
            var spline = Assert.IsType<SplineDoubleKeyFrame>(frames[1]).KeySpline;
            Assert.Equal(new Point(.2, .8), spline.ControlPoint1);
            Assert.Equal(new Point(.2, 1), spline.ControlPoint2);
        }
    }

    [Theory]
    [InlineData("TopLeft", -12, 0)]
    [InlineData("TopCenter", 0, -12)]
    [InlineData("TopRight", 12, 0)]
    [InlineData("MiddleLeft", -12, 0)]
    [InlineData("Center", 0, 0)]
    [InlineData("MiddleRight", 12, 0)]
    [InlineData("BottomLeft", -12, 0)]
    [InlineData("BottomCenter", 0, 12)]
    [InlineData("BottomRight", 12, 0)]
    public void Every_animation_value_stays_within_12_DIP_of_travel(string anchorName, double x, double y)
    {
        var anchor = Enum.Parse<OverlayAnchor>(anchorName);
        Assert.Equal(new Vector(x, y), FeedbackMotion.SlideVector(anchor));
        foreach (var animation in Enum.GetValues<OverlayAnimation>())
        {
            var offset = FeedbackMotion.EnterOffset(animation, anchor);
            Assert.True(offset.Length <= FeedbackMotion.MaximumTravel);
            Assert.Equal(animation switch { OverlayAnimation.Slide => new Vector(x, y), OverlayAnimation.Lift => new Vector(0, 10),
                _ => new Vector() }, offset);
            Assert.Equal(animation switch { OverlayAnimation.Grow => .92, OverlayAnimation.SoftPop => .85, _ => 1 },
                FeedbackMotion.EnterScale(animation));
            Assert.Equal(animation != OverlayAnimation.None, ClipNotificationOverlay.MotionEnabled(true, animation));
            Assert.False(ClipNotificationOverlay.MotionEnabled(false, animation));
        }
    }

    [Fact]
    public Task Remaining_time_bar_drains_only_when_Windows_animations_are_on() => NativeOverlayTests.Sta(() =>
    {
        var banner = Banner(BannerKind.Saved, details: Details);
        Assert.False(banner.TimerShown);
        banner.StartTimer(TimeSpan.FromSeconds(4), animate: false);
        Assert.True(banner.TimerShown);
        Assert.False(banner.TimerRunning);
        Assert.Equal(1, banner.Remaining);
        banner.StartTimer(TimeSpan.FromSeconds(4), animate: true);
        Assert.True(banner.TimerRunning);
        banner.StartTimer(TimeSpan.Zero, animate: false);
        Assert.False(banner.TimerRunning);
        Assert.False(banner.TimerShown);
        return Task.CompletedTask;
    });

    [Theory]
    [InlineData(2560, 1440, 1.0)]
    [InlineData(2560, 1440, 1.5)]
    [InlineData(3440, 1440, 1.0)]
    [InlineData(3440, 1440, 1.5)]
    public void Shadow_reserve_never_moves_the_banner_or_leaves_the_display(int width, int height, double dpi)
    {
        var display = new Rect(-width, 0, width, height);
        var work = new Rect(-width, 0, width, height - 40 * dpi);
        foreach (double size in new[] { 72d, 120, 240 })
        foreach (var anchor in Enum.GetValues<OverlayAnchor>())
        {
            double factor = size / 72;
            var pixels = new Size(Math.Round(380 * factor * dpi), Math.Round(64 * factor * dpi));
            var bounds = ClipNotificationOverlay.BannerBounds(display, work, anchor, dpi, pixels.Height);
            var content = new Rect(ClipOverlayOptions.Place(bounds, pixels, 2, anchor), pixels);
            var reserve = ClipNotificationOverlay.SurroundReserve(false, true, factor);
            var frame = ClipNotificationOverlay.FrameWithin(display, content, new Thickness(reserve.Left * dpi,
                reserve.Top * dpi, reserve.Right * dpi, reserve.Bottom * dpi));
            Assert.True(frame.Contains(content), $"{anchor}/{size}: {frame} {content}");
            Assert.True(display.Contains(frame), $"{anchor}/{size}: {frame}");
            // Anchored edges keep the existing two physical pixels.
            int column = (int)anchor % 3, row = (int)anchor / 3;
            if (column == 0) Assert.Equal(display.Left + 2, content.Left, 3);
            if (column == 2) Assert.Equal(display.Right - 2, content.Right, 3);
            if (row == 0) Assert.Equal(display.Top + 2, content.Top, 3);
            if (row == 2) Assert.True(content.Bottom <= work.Bottom);
        }
        Assert.Equal(new Thickness(12), ClipNotificationOverlay.SurroundReserve(true, true, 1));
        Assert.Equal(new Thickness(0), ClipNotificationOverlay.SurroundReserve(true, false, 1));
    }

    [Fact]
    public Task Hud_opacity_updates_existing_visual_without_changing_geometry_or_state() => NativeOverlayTests.Sta(() =>
    {
        var hud = new RecordingHudView(OverlayAnchor.BottomRight, true, null, RecordingMode.GameTriggered, .5);
        hud.SetHealth(CaptureHealthState.MissingFrames);
        var size = Measure(hud);
        Assert.Equal(.5, hud.Opacity);
        foreach (double value in new[] { .3, .7, 1 })
        {
            hud.SetConfiguredOpacity(value);
            Assert.Equal(value, hud.Opacity);
            Assert.Equal(size, Measure(hud));
            Assert.True(hud.WarningShown);
        }
        hud.SetConfiguredOpacity(double.NaN);
        Assert.Equal(1, hud.Opacity);
        return Task.CompletedTask;
    });

    [Fact]
    public Task Hud_states_are_icon_only_and_keep_the_source_anchor() => NativeOverlayTests.Sta(() =>
    {
        var right = new RecordingHudView(OverlayAnchor.BottomRight, true, "Fixture source", RecordingMode.GameTriggered);
        var initial = Measure(right);
        Assert.Equal(new Size(90, 28), initial);
        var pills = right.Children.Cast<Border>().ToArray();
        Assert.Equal(3, pills.Length);
        var cameraPill = pills[0];
        var micPill = pills[1];
        var sourcePill = pills[2];
        Assert.All(pills, pill =>
        {
            Assert.Equal(26, pill.Height);
            Assert.Equal(new CornerRadius(7), pill.CornerRadius);
            Assert.True(((SolidColorBrush)pill.Background).Color.A < 128);
        });
        static void Colour(Border pill, SolidColorBrush expected)
        {
            var paths = Walk(pill).OfType<System.Windows.Shapes.Path>().ToArray();
            Assert.NotEmpty(paths);
            Assert.All(paths, path => Assert.Equal(expected.Color,
                Assert.IsType<SolidColorBrush>(path.Tag as string == "fill" ? path.Fill : path.Stroke).Color));
        }

        foreach (var health in Enum.GetValues<CaptureHealthState>())
        foreach (var microphone in new[] { MicrophoneIndicatorState.Active, MicrophoneIndicatorState.Checking,
            MicrophoneIndicatorState.Quiet, MicrophoneIndicatorState.Unavailable })
        foreach (var camera in Enum.GetValues<CameraStatus>())
        {
            right.SetHealth(health);
            right.SetMicrophone(microphone);
            right.SetWebcam(camera);
            Assert.Equal(initial, Measure(right));
            Assert.Equal(health == CaptureHealthState.MissingFrames, right.WarningShown);
            Colour(sourcePill, health switch
            {
                CaptureHealthState.Healthy => RecordingHudView.HealthyBrush,
                CaptureHealthState.MissingFrames => FeedbackPalette.Error,
                _ => FeedbackPalette.Term,
            });
            Colour(micPill, microphone switch
            {
                MicrophoneIndicatorState.Active => RecordingHudView.HealthyBrush,
                MicrophoneIndicatorState.Checking => FeedbackPalette.Warn,
                MicrophoneIndicatorState.Quiet => FeedbackPalette.Error,
                _ => FeedbackPalette.Term,
            });
            Assert.Equal(camera is CameraStatus.Off or CameraStatus.Hidden ? Visibility.Hidden : Visibility.Visible,
                cameraPill.Visibility);
            Colour(cameraPill, camera switch
            {
                CameraStatus.Live => RecordingHudView.HealthyBrush,
                CameraStatus.Unavailable => FeedbackPalette.Error,
                CameraStatus.Waiting => FeedbackPalette.Warn,
                _ => FeedbackPalette.Term,
            });
            Assert.Equal(ClipNotificationOverlay.WebcamLabel(camera), AutomationProperties.GetName(cameraPill));
            Assert.Empty(Walk(right).OfType<TextBlock>());
            Assert.Equal(1, ((Viewbox)sourcePill.Child).Opacity); // Detached examples never pulse.
        }
        Assert.StartsWith("Recording health", AutomationProperties.GetName(sourcePill));
        Assert.Contains("Fixture source", AutomationProperties.GetHelpText(sourcePill));
        var left = new RecordingHudView(OverlayAnchor.TopLeft, true, null, RecordingMode.GameTriggered);
        Assert.StartsWith("Recording health", AutomationProperties.GetName(left.Children[0]));
        Assert.Equal(3, left.Children.Count);
        var noMic = new RecordingHudView(OverlayAnchor.TopLeft, false, null, RecordingMode.ManualDesktop);
        Assert.Equal(2, noMic.Children.Count);
        Assert.Equal(new Size(60, 28), Measure(noMic));
        var center = new RecordingHudView(OverlayAnchor.BottomCenter, true, null, RecordingMode.GameTriggered);
        Assert.Equal(-15, Assert.IsType<TranslateTransform>(center.RenderTransform).X);
        center.SetWebcam(CameraStatus.Live);
        Assert.True(center.RenderTransform.Value.IsIdentity);
        Assert.Same(FeedbackIcons.Display, RecordingHudView.SourceIcon(RecordingMode.ManualDesktop));
        Assert.Same(FeedbackIcons.Discord, RecordingHudView.SourceIcon(RecordingMode.Companion));
        Assert.Same(FeedbackIcons.Pad, RecordingHudView.SourceIcon(RecordingMode.GameTriggered));
        return Task.CompletedTask;
    });

    [Fact]
    public Task Hud_pixels_reflect_states_and_camera_off_draws_nothing_at_both_DPI_scales() => NativeOverlayTests.Sta(() =>
    {
        string? evidence = Environment.GetEnvironmentVariable("MUNINN_FEEDBACK_EVIDENCE");
        foreach (double dpi in new[] { 96d, 144d })
        foreach (var (name, health, mic, camera, sourceColor, micColor, cameraColor) in new[]
        {
            ("healthy-camera-off", CaptureHealthState.Healthy, MicrophoneIndicatorState.Active, CameraStatus.Off,
                RecordingHudView.HealthyBrush, RecordingHudView.HealthyBrush, (SolidColorBrush?)null),
            ("waiting", CaptureHealthState.Healthy, MicrophoneIndicatorState.Checking, CameraStatus.Waiting,
                RecordingHudView.HealthyBrush, FeedbackPalette.Warn, FeedbackPalette.Warn),
            ("mic-not-heard", CaptureHealthState.Healthy, MicrophoneIndicatorState.Quiet, CameraStatus.Off,
                RecordingHudView.HealthyBrush, FeedbackPalette.Error, null),
            ("missed-frames", CaptureHealthState.MissingFrames, MicrophoneIndicatorState.Active, CameraStatus.Live,
                FeedbackPalette.Error, RecordingHudView.HealthyBrush, RecordingHudView.HealthyBrush),
            ("camera-unavailable", CaptureHealthState.Healthy, MicrophoneIndicatorState.Active, CameraStatus.Unavailable,
                RecordingHudView.HealthyBrush, RecordingHudView.HealthyBrush, FeedbackPalette.Error),
            ("telemetry-unavailable", CaptureHealthState.Unknown, MicrophoneIndicatorState.Unavailable, CameraStatus.Unsupported,
                FeedbackPalette.Term, FeedbackPalette.Term, FeedbackPalette.Term),
        })
        {
            var hud = new RecordingHudView(OverlayAnchor.BottomRight, true, null, RecordingMode.GameTriggered);
            hud.SetHealth(health);
            hud.SetMicrophone(mic);
            hud.SetWebcam(camera);
            var size = Measure(hud);
            int width = (int)Math.Ceiling(size.Width * dpi / 96), height = (int)Math.Ceiling(size.Height * dpi / 96);
            int slot = (int)(30 * dpi / 96);
            var bitmap = new RenderTargetBitmap(width, height, dpi, dpi, PixelFormats.Pbgra32);
            bitmap.Render(hud);
            byte[] pixels = new byte[width * height * 4];
            bitmap.CopyPixels(pixels, width * 4, 0);
            void CheckSlot(int index, SolidColorBrush? expected)
            {
                int matching = 0, nontransparent = 0;
                for (int y = 0; y < height; y++)
                for (int x = index * slot; x < (index + 1) * slot; x++)
                {
                    int p = (y * width + x) * 4;
                    int a = pixels[p + 3];
                    if (a == 0) continue;
                    nontransparent++;
                    if (expected == null || a < 200) continue;
                    var c = expected.Color;
                    if (Math.Abs(pixels[p + 2] * 255d / a - c.R) < 28 &&
                        Math.Abs(pixels[p + 1] * 255d / a - c.G) < 28 &&
                        Math.Abs(pixels[p] * 255d / a - c.B) < 28)
                        matching++;
                }
                if (expected == null) Assert.True(nontransparent == 0, $"{name}/{dpi}: off slot contains {nontransparent} pixels");
                else Assert.True(matching > 0, $"{name}/{dpi}: slot {index} lacks {expected.Color}");
            }
            CheckSlot(0, cameraColor);
            CheckSlot(1, micColor);
            CheckSlot(2, sourceColor);
            if (evidence != null) Save(hud, Path.Combine(evidence, $"hud-{name}-{dpi:0}dpi.png"), dpi);

            hud.SetConfiguredOpacity(.3);
            bitmap = new RenderTargetBitmap(width, height, dpi, dpi, PixelFormats.Pbgra32);
            bitmap.Render(hud);
            bitmap.CopyPixels(pixels, width * 4, 0);
            int maxAlpha = Enumerable.Range(0, width * height).Max(i => (int)pixels[i * 4 + 3]);
            Assert.InRange(maxAlpha, 1, 78);
        }
        return Task.CompletedTask;
    });

    [Fact]
    public void Picker_bounds_are_relative_to_the_native_HUD_on_a_negative_scaled_monitor()
    {
        var client = new Rect(-2000, -1200, 150, 42);
        var surface = new Size(100, 28);
        Assert.Equal(new Rect(-1880, -1197, 30, 36),
            ClipNotificationOverlay.PickerPixels(new Rect(80, 2, 25, 24), surface, client));
        Assert.True(ClipNotificationOverlay.PickerPixels(new Rect(102, 2, 20, 24), surface, client).IsEmpty);
    }

    [Fact]
    public Task Only_live_desktop_source_pill_gets_a_non_activating_hit_target() => NativeOverlayTests.Sta(async () =>
    {
        var awareness = SetThreadDpiAwarenessContext(new IntPtr(-4));
        try
        {
            using var overlay = OffScreen(new Rect(-26000, -26000, 1920, 1080));
            var menu = () => new System.Windows.Controls.ContextMenu();
            overlay.ShowRecordingIndicator("fixture", OverlayAnchor.TopRight, MicrophoneIndicatorState.Quiet,
                mode: RecordingMode.ManualDesktop, desktopDisplayMenu: menu);
            await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.ApplicationIdle);
            SetThreadDpiAwarenessContext(new IntPtr(-4)); // Compare HWND bounds in physical pixels for both windows.
            var picker = overlay.VisibleDesktopPickerHandle;
            Assert.NotEqual(IntPtr.Zero, picker);
            Assert.Equal(0x08000000, GetWindowLong(picker, -20) & (0x08000000 | 0x20));
            Assert.NotEqual(0, GetWindowLong(overlay.WindowHandle, -20) & 0x20);
            Assert.True(GetWindowRect(picker, out var target));
            Assert.True(GetWindowRect(overlay.WindowHandle, out var hud));
            Assert.InRange(target.Right - target.Left, 1, hud.Right - hud.Left - 1);
            Assert.InRange(target.Left, hud.Left, hud.Right - 1);
            Assert.InRange(target.Right, target.Left + 1, hud.Right);
            Assert.InRange(target.Top, hud.Top, hud.Bottom - 1);
            Assert.InRange(target.Bottom, target.Top + 1, hud.Bottom);
            foreach (var mode in new[] { RecordingMode.Companion, RecordingMode.Utility, RecordingMode.GameTriggered })
            {
                overlay.ShowRecordingIndicator("fixture", OverlayAnchor.TopRight, MicrophoneIndicatorState.Quiet,
                    mode: mode, desktopDisplayMenu: menu);
                Assert.Equal(IntPtr.Zero, overlay.VisibleDesktopPickerHandle);
            }
            overlay.ShowRecordingIndicator("fixture", OverlayAnchor.TopRight, MicrophoneIndicatorState.Quiet,
                mode: RecordingMode.ManualDesktop);
            Assert.Equal(IntPtr.Zero, overlay.VisibleDesktopPickerHandle);
            overlay.Hide();
            Assert.False(overlay.IsVisible);
        }
        finally { if (awareness != IntPtr.Zero) SetThreadDpiAwarenessContext(awareness); }
    });

    // A rectangle far outside every monitor: the real window is created, styled and placed,
    // but nothing is ever visible.
    private static ClipNotificationOverlay OffScreen(Rect bounds) => new()
    {
        DisplaySource = () => [new ClipNotificationOverlay.Display(IntPtr.Zero, "fixture", bounds, true, bounds)],
    };

    [Fact]
    public Task Overlay_window_places_banner_image_and_hud_off_screen_and_releases_them() => NativeOverlayTests.Sta(async () =>
    {
        var bounds = new Rect(-26000, -26000, 1920, 1080);
        // The app is per-monitor DPI aware; match it so window rectangles are physical pixels.
        var awareness = SetThreadDpiAwarenessContext(new IntPtr(-4));
        using var overlay = OffScreen(bounds);
        foreach (var animation in Enum.GetValues<OverlayAnimation>())
        {
            await overlay.ShowAsync(new ClipOverlayOptions { Enabled = true, Seconds = .6, Animation = animation,
                Anchor = OverlayAnchor.BottomRight }, "Clip saved", true, Details);
            Assert.True(overlay.IsVisible);
            Assert.NotNull(overlay.ShownBanner);
            Assert.Equal(BannerKind.Saved, overlay.ShownBanner!.Kind);
            Assert.Equal(SystemParameters.ClientAreaAnimation, overlay.ShownBanner.TimerRunning);
            Assert.True(GetWindowRect(overlay.WindowHandle, out var window));
            Assert.True(window.Left >= bounds.Left && window.Right <= bounds.Right &&
                window.Top >= bounds.Top && window.Bottom <= bounds.Bottom, $"{animation}: {window.Left},{window.Top},{window.Right},{window.Bottom}");
            Assert.True(window.Right > bounds.Right - 8, $"{animation}: anchored edge {window.Right}");
        }
        const int required = 0x00080000 | 0x08000000 | 0x20; // layered, no-activate, click-through
        Assert.Equal(required, GetWindowLong(overlay.WindowHandle, -20) & required);
        overlay.Hide();
        Assert.False(overlay.IsVisible);
        Assert.Null(overlay.ShownBanner);

        overlay.ShowRecordingIndicator("fixture", OverlayAnchor.TopRight, MicrophoneIndicatorState.Quiet,
            CaptureHealthState.MissingFrames, mode: RecordingMode.ManualDesktop);
        Assert.True(overlay.IsVisible, overlay.IndicatorFailure);
        Assert.True(overlay.ShownHud!.WarningShown);
        var hud = overlay.ShownHud;
        overlay.UpdateRecordingIndicatorHealth(CaptureHealthState.Healthy);
        overlay.ShowRecordingIndicator("fixture", OverlayAnchor.TopRight, MicrophoneIndicatorState.Active,
            mode: RecordingMode.ManualDesktop);
        Assert.Same(hud, overlay.ShownHud);
        Assert.False(hud.WarningShown);
        overlay.ShowRecordingIndicator("absent", OverlayAnchor.TopRight, MicrophoneIndicatorState.Active);
        Assert.False(overlay.IsVisible);
        Assert.NotNull(overlay.IndicatorFailure);

        // Expiry hides the window and stops every clock.
        await overlay.ShowAsync(new ClipOverlayOptions { Enabled = true, Seconds = .6 }, "Clip not saved", false, null, "Fixture");
        Assert.True(overlay.IsVisible);
        var expiry = System.Diagnostics.Stopwatch.StartNew();
        while (overlay.IsVisible && expiry.Elapsed < TimeSpan.FromSeconds(5))
            await Task.Delay(25); // Yield the STA so the Background-priority dispatcher timer can tick under load.
        Assert.False(overlay.IsVisible, "The .6-second notification remained visible past the bounded dispatcher wait.");
        await overlay.ShowAsync(new ClipOverlayOptions { Enabled = true, HideSavedBannerFromCapture = true }, "Clip saved", true, Details, saved: true);
        Assert.False(overlay.IsVisible);
        if (awareness != IntPtr.Zero) SetThreadDpiAwarenessContext(awareness);
    });

    [Fact]
    public void Design_reference_sheet_renders_off_screen_for_review()
    {
        string? evidence = Environment.GetEnvironmentVariable("MUNINN_FEEDBACK_EVIDENCE");
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                foreach (var (name, size, opacity, dpi) in new[]
                    { ("states-72", 72d, .9, 96d), ("states-120", 120d, .9, 96d), ("states-240-opacity30", 240d, .3, 96d),
                      ("states-72-opacity100-dpi150", 72d, 1d, 144d) })
                {
                    var sheet = Sheet(size, opacity);
                    var bounds = Measure(sheet);
                    Assert.True(bounds.Width > 400 && bounds.Height > 200);
                    if (evidence != null) Save(sheet, Path.Combine(evidence, $"p1-{name}.png"), dpi);
                }
            }
            catch (Exception ex) { failure = ex; }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromSeconds(60)));
        Assert.Null(failure);
    }

    // The same events, copy and arrangement as the design's reference screenshot 02.
    private static FrameworkElement Sheet(double size, double opacity)
    {
        var page = new StackPanel { Margin = new Thickness(24), Width = 1152 * Math.Max(1, size / 96) };
        var row = new WrapPanel();
        foreach (var (kind, title, meta) in new (BannerKind, string, string?)[]
        {
            (BannerKind.Saved, "Clip saved", null),
            (BannerKind.ReplayEnabled, "Instant replay enabled", "Keeping the last 1 min · Alt+F10 saves"),
            (BannerKind.GameStarted, "Game recording started", "Hollowmere · 1920 × 1080 · 60 fps"),
            (BannerKind.DesktopStarted, "Desktop recording started", "Display 1 · 3440 × 1440 · manual"),
            (BannerKind.DesktopStopped, "Desktop recording stopped", "Back to automatic recording · replay so far is kept"),
            (BannerKind.Failed, "Could not save clip", "Replay buffer unavailable · nothing was written"),
            (BannerKind.Inactive, "Nothing to save yet", "Instant replay is off · turn it on, then press Alt+F10"),
            (BannerKind.Interrupted, "Recording stopped", "Encoder stopped responding · saved clips are safe"),
            (BannerKind.Recovered, "Recording recovered", "Replay restarted · footage before the interruption is not in it"),
            (BannerKind.ProposedJobDone, "Export finished", "Clutch 1v3 on Ridge · 42 MB · Exports"),
            (BannerKind.ProposedJobFailed, "Export failed", "Photo finish, Stage 4 · open Jobs to retry"),
            (BannerKind.ProposedLowSpace, "Low space on C:", "3.8% free · new clips may not save"),
        })
        {
            var banner = Banner(kind, new() { Size = size }, kind == BannerKind.Saved ? Details with { Hotkey = null } : null, meta, title);
            banner.Opacity = opacity;
            banner.Margin = new Thickness(0, 0, 16, 16);
            row.Children.Add(banner);
        }
        page.Children.Add(row);
        var lower = new WrapPanel();
        var detailed = Banner(BannerKind.Saved, new() { Size = size, Style = OverlayStyle.Detailed, ShowHotkey = true }, Details);
        detailed.Opacity = opacity;
        detailed.Margin = new Thickness(0, 0, 24, 16);
        lower.Children.Add(detailed);
        foreach (var (health, microphone) in new[]
        {
            (CaptureHealthState.Healthy, MicrophoneIndicatorState.Active),
            (CaptureHealthState.Healthy, MicrophoneIndicatorState.Quiet),
            (CaptureHealthState.MissingFrames, MicrophoneIndicatorState.Active),
        })
        {
            var hud = new RecordingHudView(OverlayAnchor.BottomRight, true, null, RecordingMode.GameTriggered)
                { Margin = new Thickness(0, 4, 20, 0), VerticalAlignment = VerticalAlignment.Top };
            hud.SetHealth(health);
            hud.SetMicrophone(microphone);
            hud.SetWebcam(CameraStatus.Off);
            lower.Children.Add(hud);
        }
        page.Children.Add(lower);
        return new Border
        {
            Child = page,
            Background = new LinearGradientBrush(Color.FromRgb(0x2F, 0x6B, 0x49), Color.FromRgb(0x17, 0x30, 0x20), 50),
        };
    }

    internal static void Save(FrameworkElement view, string path, double dpi = 96)
    {
        var bitmap = new RenderTargetBitmap((int)Math.Ceiling(view.ActualWidth * dpi / 96),
            (int)Math.Ceiling(view.ActualHeight * dpi / 96), dpi, dpi, PixelFormats.Pbgra32);
        bitmap.Render(view);
        var png = new PngBitmapEncoder();
        png.Frames.Add(BitmapFrame.Create(bitmap));
        using var file = File.Create(path);
        png.Save(file);
    }

    [StructLayout(LayoutKind.Sequential)] private struct NativeRect { public int Left, Top, Right, Bottom; }
    [DllImport("user32.dll")] private static extern IntPtr SetThreadDpiAwarenessContext(IntPtr context);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr window, out NativeRect rect);
    [DllImport("user32.dll", EntryPoint = "GetWindowLongW")] private static extern int GetWindowLong(IntPtr window, int index);
}
