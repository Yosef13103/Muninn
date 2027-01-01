using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using Muninn.Recording;

namespace Muninn.NativeUi;

// The Record lane of the capture pill: explicit Start/Stop, independent of the replay lane beside it. It shows only
// facts read back from the native writer (see FullRecordingPresenter), never a request or a guess, and it adds no
// timer and no animation of its own: the 1 s capture tick and the service's change event are the only updates.
public partial class NativeWindow
{
    private Border? recordLane;
    private TextBlock? recordLabel;
    private Button? recordButton;
    private Grid? recordMark;
    private (FullRecordingMark Mark, FullRecordingInk Ink)? drawnRecordMark;
    private bool recordLaneSubscribed;

    internal Border? RecordLaneForTest => recordLane;

    private void BuildRecordLane(Panel status)
    {
        if (recordLane != null) return;
        var lane = new Border { CornerRadius = new CornerRadius(15), Height = 30, VerticalAlignment = VerticalAlignment.Center,
            Padding = new Thickness(0, 0, 3, 0), BorderThickness = new Thickness(1), Visibility = Visibility.Collapsed };
        lane.IsVisibleChanged += (_, _) => JoinCapturePill();
        Res(lane, Border.BackgroundProperty, "Raised");
        Res(lane, Border.BorderBrushProperty, "Line");
        AutomationProperties.SetAutomationId(lane, "RecordLane");
        AutomationProperties.SetName(lane, RecordingText.Get("recording.pill.name"));
        AutomationProperties.SetHelpText(lane, RecordingText.Get("recording.pill.help"));
        AutomationProperties.SetLiveSetting(lane, AutomationLiveSetting.Polite);
        var row = H();
        recordMark = new Grid { Width = 14, Height = 14, VerticalAlignment = VerticalAlignment.Center };
        recordMark.Visibility = Visibility.Collapsed;
        status.Children.Add(recordMark);
        recordLabel = T("", 12, "Fg2");
        AutomationProperties.SetAutomationId(recordLabel, "ManualRecordingLabel");
        recordLabel.MaxWidth = 135;
        recordLabel.TextTrimming = TextTrimming.CharacterEllipsis;
        Append(status, recordLabel, 8);
        recordLabel.Visibility = Visibility.Collapsed;
        recordButton = Btn(RecordingText.Get("recording.action.start"), () => App.Host?.ToggleFullRecording(), null, "StandardButton", 24, "RecordToggle");
        recordButton.SetResourceReference(TemplateProperty, "ButtonTemplateR12");
        Append(row, recordButton, 6);
        lane.Child = row;
        recordLane = lane;
    }

    private static string RecordInkKey(FullRecordingInk ink) => ink switch
    {
        FullRecordingInk.Accent => "AccentFg",
        FullRecordingInk.Rec => "Rec",
        FullRecordingInk.Ok => "Ok",
        FullRecordingInk.Warn => "Warn",
        FullRecordingInk.Err => "Err",
        _ => "Fg3",
    };

    private void SubscribeRecordLane(bool on)
    {
        if (App.Host is not { } host || on == recordLaneSubscribed) return;
        recordLaneSubscribed = on;
        if (on) host.FullRecordingChanged += OnRecordLaneChanged;
        else host.FullRecordingChanged -= OnRecordLaneChanged;
    }

    private void OnRecordLaneChanged(FullRecordingStatus _) { if (!closed) UpdateCaptureChrome(); }

    private void UpdateRecordLane()
    {
        if (recordLane == null || recordLabel == null || recordButton == null || recordMark == null) return;
        var service = LiveRecorderAllowed && AppProfile.IsPersonal ? App.Host?.FullRecording : null;
        recordLane.Visibility = Shown(service != null && TitleStatusVisible);
        ShowDashboardRecord(service != null);
        if (service == null) { UpdateRecordLabelVisibility(); return; }
        var host = App.Host!;
        var primary = host.OffersPrimaryRecording;
        var admission = primary ? FullRecordingAdmission.Yes : service.Admission;
        var view = FullRecordingPresenter.Present(host.FullRecordingStatusNow, admission);
        ApplyRecordLane(view, admission);
        if (primary && view.CanStart)
        {
            var detail = RecordingText.Get("recording.primary.action");
            recordButton.ToolTip = detail;
            AutomationProperties.SetName(recordButton, detail);
            if (dashboardRecord != null)
            {
                dashboardRecord.ToolTip = detail;
                AutomationProperties.SetName(dashboardRecord, detail);
            }
        }
    }

    // Production reads the presenter above; the test hook shows the same lane without a live recorder or capture.
    internal void ShowRecordLaneForTest(FullRecordingPresentation view)
    {
        if (recordLane == null) return;
        recordLane.Visibility = Visibility.Visible;
        ApplyRecordLane(view, new FullRecordingAdmission(view.CanStart, null));
    }

    // Replay and Record read as one pill: the two lanes share a divider and the outer corners, with no gap to overlap.
    private void JoinCapturePill()
    {
        if (recordLane == null || capturePill == null) return;
        bool joined = recordLane.Visibility == Visibility.Visible;
        capturePill.CornerRadius = joined ? new CornerRadius(15, 0, 0, 15) : new CornerRadius(15);
        recordLane.CornerRadius = new CornerRadius(0, 15, 15, 0);
        recordLane.BorderThickness = new Thickness(0, 1, 1, 1);
    }

    private void ApplyRecordLane(FullRecordingPresentation view, FullRecordingAdmission admission)
    {
        if (recordLane == null || recordLabel == null || recordButton == null || recordMark == null) return;
        // Activity owns the receipt. The pill immediately reflects current Start availability.
        if (view.Mark == FullRecordingMark.Saved)
            view = FullRecordingPresenter.Present(FullRecordingStatus.Idle, admission);
        recordLabel.Text = view.Label;
        var ink = RecordInkKey(view.Ink);
        Res(recordLabel, TextBlock.ForegroundProperty, ink);
        var action = view.CanStop ? RecordingText.Get("recording.action.stop") : RecordingText.Get("recording.action.start");
        if (((StackPanel)recordButton.Content).Children.OfType<TextBlock>().SingleOrDefault() is { } text && text.Text != action)
            text.Text = action;
        var actionName = RecordingText.Get(view.CanStop ? "recording.action.stop.name" : "recording.action.start.name");
        AutomationProperties.SetName(recordButton, actionName);
        recordButton.IsEnabled = view.CanStart || view.CanStop;
        recordButton.ToolTip = view.Detail ?? actionName;
        string name = view.Detail == null ? view.Label : view.Label + ". " + view.Detail;
        if (AutomationProperties.GetName(recordLane) != name) AutomationProperties.SetName(recordLane, name);
        recordLane.ToolTip = name;
        DrawRecordMark(view.Mark, view.Ink);
        UpdateRecordLabelVisibility();
        UpdateDashboardRecord(view);
    }

    // A still mark. The words and the timer carry the fact; nothing here animates or repaints on its own.
    private void UpdateRecordLabelVisibility()
    {
        if (recordLabel == null || recordMark == null || captureMark == null || captureLabel == null || captureTime == null) return;
        bool showing = recordLane?.Visibility == Visibility.Visible;
        bool active = showing && drawnRecordMark?.Mark is FullRecordingMark.Starting or FullRecordingMark.Live
            or FullRecordingMark.Stalled or FullRecordingMark.Finishing;
        recordMark.Visibility = active ? Visibility.Visible : Visibility.Collapsed;
        captureMark.Visibility = active ? Visibility.Collapsed : Visibility.Visible;
        captureLabel.Visibility = active || compactTitleActions == true ? Visibility.Collapsed : Visibility.Visible;
        captureTime.Visibility = Shown(!active && captureTime.Text.Length > 0);
        if (active && captureFill != null) captureFill.Visibility = Visibility.Collapsed;
        recordLabel.Visibility = showing && compactTitleActions != true && drawnRecordMark?.Mark != FullRecordingMark.Hollow
            ? Visibility.Visible : Visibility.Collapsed;
    }

    private void DrawRecordMark(FullRecordingMark mark, FullRecordingInk ink)
    {
        if (drawnRecordMark == (mark, ink)) return;
        drawnRecordMark = (mark, ink);
        recordMark!.Children.Clear();
        var inkKey = RecordInkKey(ink);
        Shape symbol;
        switch (mark)
        {
            case FullRecordingMark.Live or FullRecordingMark.Stalled:
                symbol = new Ellipse { Width = 10, Height = 10 };
                Res(symbol, Shape.FillProperty, inkKey);
                break;
            case FullRecordingMark.Failed:
                symbol = new System.Windows.Shapes.Path { Data = Geometry.Parse("M 6,0 L 12,11 L 0,11 Z M 6,3 L 6,6 M 6,8 L 6,9"),
                    StrokeThickness = 1.5, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round };
                Res(symbol, Shape.StrokeProperty, inkKey);
                break;
            case FullRecordingMark.Starting or FullRecordingMark.Finishing:
                symbol = new System.Windows.Shapes.Path { Data = Geometry.Parse("M 5,0 A 5,5 0 1 1 0,5"), StrokeThickness = 1.5,
                    StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round };
                Res(symbol, Shape.StrokeProperty, inkKey);
                break;
            default:
                symbol = new Ellipse { Width = 10, Height = 10, StrokeThickness = 1.5 };
                Res(symbol, Shape.StrokeProperty, inkKey);
                break;
        }
        symbol.HorizontalAlignment = HorizontalAlignment.Center;
        symbol.VerticalAlignment = VerticalAlignment.Center;
        recordMark.Children.Add(symbol);
    }
}
