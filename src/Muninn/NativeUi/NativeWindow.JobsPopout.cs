using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using Muninn.Media;

namespace Muninn.NativeUi;

// The title-bar Jobs button opens a lightweight popout: what is working, what needs attention, retry/open, and the way
// on to the Jobs page. Recent activity is one button away (and still opens from the button's context menu key and
// right click, as before). The popout holds no job state: it redraws MediaJobs.Current on the title activity tick.
public partial class NativeWindow
{
    private Popup? jobsPopup;
    private NativeJobsPopout? jobsPopout;
    private string? activityRecordingWarning;

    internal bool JobsPopoutOpen => jobsPopup?.IsOpen == true;
    internal NativeJobsPopout? JobsPopoutForTest => jobsPopout;

    private void ToggleJobsPopout()
    {
        if (jobsPopup?.IsOpen == true) { CloseJobsPopout(true); return; }
        OpenJobsPopout();
    }

    private NativeJobsPopout EnsureJobsPopout()
    {
        if (jobsPopout != null) return jobsPopout;
        jobsPopout = new NativeJobsPopout(
            () => MediaJobs.Current.Snapshot(),
            id => Task.Run(() => MediaJobs.Current.Retry(id) != null),
            id => { MediaJobs.Current.Cancel(id); return true; },
            id => MediaJobs.Current.RevealOutput(id),
            () => !libraryMutation && !session.MutationActive,
            () => { CloseJobsPopout(false); OpenJobsPageFrom(titleJobsButton); },
            () => { CloseJobsPopout(false); OpenActivityHistory(); },
            () => CloseJobsPopout(true),
            () => activityRecordingWarning, OpenRecordingAudioSettings);
        jobsPopup = new Popup
        {
            PlacementTarget = titleJobsButton, Placement = PlacementMode.Bottom, AllowsTransparency = true, StaysOpen = true,
            PopupAnimation = PopupAnimation.None, Child = new Border { Padding = new Thickness(0, 12, 0, 0), Child = jobsPopout },
        };
        PreviewMouseDown += (_, e) =>
        {
            if (jobsPopup?.IsOpen == true && titleJobsButton?.IsMouseOver != true && jobsPopout?.IsMouseOver != true) CloseJobsPopout(false);
        };
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape && jobsPopup?.IsOpen == true && modalDepth == 0) { e.Handled = true; CloseJobsPopout(true); }
        };
        // The popout is a glance, not a pinned surface: any change to the window under it closes it.
        Deactivated += (_, _) => CloseJobsPopout(false);
        LocationChanged += (_, _) => CloseJobsPopout(false);
        SizeChanged += (_, _) => CloseJobsPopout(false);
        DpiChanged += (_, _) => CloseJobsPopout(false);
        StateChanged += (_, _) => CloseJobsPopout(false);
        return jobsPopout;
    }

    private async void OpenRecordingAudioSettings()
    {
        CloseJobsPopout(false);
        if (!DismissJobsPage()) return;
        if (await OpenSetting("recording.audio") != SettingNavigationResult.Focused && !closed)
            ShowNavigationToast(RecordingText.Get("jobs.popout.audio.unavailable"));
    }

    internal void OpenJobsPopout()
    {
        if (closed || modalDepth != 0 || titleJobsButton == null || !ActivityAnchorReady(out _)) return;
        var popout = EnsureJobsPopout();
        CloseActivityHistory(restoreFocus: false);
        recordingPreview?.Close();
        CloseJobStorageBanner();
        if (Root.ActualHeight > 0 && titleJobsButton.IsLoaded && PresentationSource.FromVisual(titleJobsButton) != null)
        {
            double anchorBottom = titleJobsButton.TranslatePoint(new Point(0, titleJobsButton.ActualHeight), this).Y;
            double windowBottom = Root.TranslatePoint(new Point(0, Root.ActualHeight), this).Y;
            popout.MaxHeight = Math.Max(0, windowBottom - anchorBottom - 12 - 8);
        }
        popout.Say("");
        popout.Refresh();
        popout.Scroll.ScrollToTop();
        jobsPopup!.IsOpen = true;
        popout.InitialFocus.Focus();
    }

    internal void CloseJobsPopout(bool restoreFocus)
    {
        if (jobsPopup?.IsOpen != true) return;
        jobsPopup.IsOpen = false;
        if (restoreFocus && titleJobsButton?.IsVisible == true) titleJobsButton.Focus();
    }
}
