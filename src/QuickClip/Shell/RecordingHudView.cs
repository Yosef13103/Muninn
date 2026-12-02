using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using QuickClip.Recording;
using Brush = System.Windows.Media.Brush;
using Orientation = System.Windows.Controls.Orientation;
using Path = System.Windows.Shapes.Path;

namespace QuickClip.Shell;

/// <summary>Icon-only recording HUD shared by the live surface and detached samples.
/// Pure drawing: callers supply states. A transparent camera slot preserves the anchor.</summary>
internal sealed class RecordingHudView : StackPanel
{
    internal const double PillHeight = 26;
    private const double SlotWidth = PillHeight + 4;
    internal static readonly SolidColorBrush HealthyBrush = FeedbackPalette.Frozen(255, 255, 255, 255);
    private static readonly SolidColorBrush HudSurface = FeedbackPalette.Frozen(0x59, 14, 14, 16);
    private readonly Border recording, webcam;
    private readonly Border? microphone;
    private readonly List<Path> recordingIcon = new(), webcamIcon = new(), microphoneIcon = new();
    private readonly Viewbox sourceArt;
    private readonly string sourceName;
    private readonly bool animateWarnings, centerAnchor;
    private CaptureHealthState health;
    private CameraStatus? cameraState;
    private bool pulsing;

    internal RecordingHudView(OverlayAnchor anchor, bool hasMicrophone, string? sourceLabel, RecordingMode mode,
        double opacity = 1, bool animateWarnings = false)
    {
        this.animateWarnings = animateWarnings;
        centerAnchor = (int)anchor % 3 == 1;
        SetConfiguredOpacity(opacity);
        Orientation = Orientation.Horizontal;
        sourceName = sourceLabel == null ? "Recording source" : "Recording source: " + sourceLabel;
        var cells = new List<Border>();

        // Source icon stays at the screen edge; an absent camera leaves only
        // transparent space outside the group, never between icons.
        webcam = IconPill(FeedbackIcons.Camera, webcamIcon, out _);
        cells.Add(webcam);
        if (hasMicrophone)
        {
            microphone = IconPill(FeedbackIcons.Mic, microphoneIcon, out _);
            cells.Add(microphone);
            SetMicrophone(MicrophoneIndicatorState.Checking);
        }
        recording = IconPill(SourceIcon(mode), recordingIcon, out sourceArt);
        cells.Add(recording);
        if ((int)anchor % 3 == 0) cells.Reverse();
        foreach (var cell in cells) Children.Add(cell);
        SetHealth(CaptureHealthState.Unknown);
        SetWebcam(CameraStatus.Off);
        Loaded += (_, _) => RefreshWarningMotion();
        Unloaded += (_, _) => StopWarningMotion();
    }

    internal void SetConfiguredOpacity(double opacity) =>
        Opacity = double.IsFinite(opacity) ? Math.Clamp(opacity, .3, 1) : 1;

    internal bool WarningShown => health == CaptureHealthState.MissingFrames;
    internal static FeedbackIcons.Icon SourceIcon(RecordingMode mode) => mode switch
    {
        RecordingMode.ManualDesktop or RecordingMode.Utility => FeedbackIcons.Display,
        RecordingMode.Companion => FeedbackIcons.Discord,
        _ => FeedbackIcons.Pad,
    };

    internal void SetHealth(CaptureHealthState state)
    {
        if (health == state) { RefreshWarningMotion(); return; }
        health = state;
        Paint(recordingIcon, state switch
        {
            CaptureHealthState.Healthy => HealthyBrush,
            CaptureHealthState.MissingFrames => FeedbackPalette.Error,
            _ => FeedbackPalette.Term,
        });
        AutomationProperties.SetName(recording, "Recording health: " + ClipNotificationOverlay.RecordingLabel(state));
        AutomationProperties.SetHelpText(recording, sourceName);
        RefreshWarningMotion();
    }

    // Slow red-only pulse, not a synthetic meter or a rapid flash.
    // Detached samples stay static; live warnings respect reduced motion.
    private void RefreshWarningMotion()
    {
        bool shouldPulse = animateWarnings && IsLoaded && WarningShown && SystemParameters.ClientAreaAnimation;
        if (shouldPulse == pulsing) return;
        if (!shouldPulse) { StopWarningMotion(); return; }
        sourceArt.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(1, .55, TimeSpan.FromMilliseconds(600))
        {
            AutoReverse = true, RepeatBehavior = RepeatBehavior.Forever,
        });
        pulsing = true;
    }

    private void StopWarningMotion()
    {
        if (!pulsing) return;
        sourceArt.BeginAnimation(UIElement.OpacityProperty, null);
        pulsing = false;
    }

    internal void SetWebcam(CameraStatus status)
    {
        if (cameraState == status) return;
        cameraState = status;
        bool visible = status is not (CameraStatus.Off or CameraStatus.Hidden);
        webcam.Visibility = visible ? Visibility.Visible : Visibility.Hidden;
        Paint(webcamIcon, status switch
        {
            CameraStatus.Live => HealthyBrush,
            CameraStatus.Unavailable => FeedbackPalette.Error,
            CameraStatus.Waiting => FeedbackPalette.Warn,
            _ => FeedbackPalette.Term,
        });
        AutomationProperties.SetName(webcam, ClipNotificationOverlay.WebcamLabel(status));
        if (centerAnchor)
            RenderTransform = visible ? Transform.Identity : new TranslateTransform(-SlotWidth / 2, 0);
    }

    internal void SetMicrophone(MicrophoneIndicatorState state)
    {
        if (microphone == null) return;
        microphone.Visibility = state == MicrophoneIndicatorState.Hidden ? Visibility.Hidden : Visibility.Visible;
        Paint(microphoneIcon, ClipNotificationOverlay.MicrophoneStatusBrush(state));
        AutomationProperties.SetName(microphone, "Microphone: " + (state switch
        {
            MicrophoneIndicatorState.Active => "heard",
            MicrophoneIndicatorState.Checking => "waiting for captured sound",
            MicrophoneIndicatorState.Quiet => "not heard",
            MicrophoneIndicatorState.Unavailable => "signal unavailable",
            _ => "hidden",
        }));
    }

    private static void Paint(IEnumerable<Path> paths, Brush brush)
    {
        foreach (var path in paths)
            if (path.Tag as string == "fill") path.Fill = brush;
            else path.Stroke = brush;
    }

    /// <summary>Original pill retained for legacy illustration helpers.</summary>
    internal static Border Shell(UIElement content) => new()
    {
        Height = PillHeight, MinWidth = PillHeight, Margin = new Thickness(2, 1, 2, 1), Padding = new Thickness(5, 0, 5, 0),
        CornerRadius = new CornerRadius(7), Background = FeedbackPalette.Pill, BorderBrush = FeedbackPalette.PillLine,
        BorderThickness = new Thickness(1), Child = content,
    };

    private static Border IconPill(FeedbackIcons.Icon icon, List<Path> paths, out Viewbox art)
    {
        art = FeedbackIcons.Create(icon, HealthyBrush, 16, paths);
        art.HorizontalAlignment = System.Windows.HorizontalAlignment.Center;
        art.VerticalAlignment = VerticalAlignment.Center;
        return new Border
        {
            Width = PillHeight, Height = PillHeight, Margin = new Thickness(2, 1, 2, 1),
            CornerRadius = new CornerRadius(7), Background = HudSurface, BorderBrush = FeedbackPalette.Hairline,
            BorderThickness = new Thickness(1), Child = art,
        };
    }
}
