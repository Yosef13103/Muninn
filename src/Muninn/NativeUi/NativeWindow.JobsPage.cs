using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Muninn.Media;

namespace Muninn.NativeUi;

// The Jobs page: a full, persistent view of media jobs, history and recovery that lives inside the shell instead of a
// modal. It is a layer over the content area, so the rail, the title bar and everything underneath it (the open clip,
// the editor's draft, the gallery's scroll position and selection) are exactly where they were. Nothing here owns job
// state: the page hosts the same workspace the dialog hosts, which reads MediaJobs.Current and calls its cancel, retry,
// reveal, dismiss and recovery routes. The modal Jobs dialog stays for the callers that open it directly.
public partial class NativeWindow
{
    private Grid? jobsPageLayer;
    private NativeOverlaySession? jobsPageSession;
    private Button? jobsPageBack;
    private TextBlock? jobsPageSummary;
    private IInputElement? jobsPageReturn;
    private bool jobsPageKeyHooked;
    private double jobsSidebarMaxWidth;

    internal bool JobsPageOpen => jobsPageLayer != null;
    internal Grid? JobsPageLayerForTest => jobsPageLayer;
    internal Button? JobsPageBackForTest => jobsPageBack;

    /// <summary>The page the rail highlights: Jobs while its layer is open, otherwise the current workspace.</summary>
    private string RailPage => JobsPageOpen ? "Jobs" : page == "Recently Deleted" ? "Deleted" : page;

    // The rail, the Activity panel and the Jobs popout open the page; Navigate("Jobs") keeps opening the dialog.
    private void OpenJobsPageFrom(IInputElement? returnFocus)
    {
        if (jobsPageLayer != null) { FocusJobsPage(); return; }
        OpenJobsPage(returnFocus);
    }

    internal bool OpenJobsPage(IInputElement? returnFocus = null)
    {
        Dispatcher.VerifyAccess();
        if (jobsPageLayer != null) { FocusJobsPage(); return true; }
        if (closed || transition || modalDepth != 0 || !CanNavigateWorkspace("Jobs")) return false;
        CloseGalleryMenu();
        CloseJobsPopout(false);
        CloseActivityHistory(restoreFocus: false);
        var session = jobsPageSession = new NativeOverlaySession();
        jobsPageReturn = returnFocus ?? Keyboard.FocusedElement;

        var layer = new Grid();
        Auto(layer, "JobsPage", RecordingText.Get("jobs.page.name"));
        Grid.SetRowSpan(layer, Workspace.RowDefinitions.Count);
        Panel.SetZIndex(layer, 10);
        Res(layer, Panel.BackgroundProperty, "WorkspaceCanvas");
        KeyboardNavigation.SetTabNavigation(layer, KeyboardNavigationMode.Cycle);
        KeyboardNavigation.SetControlTabNavigation(layer, KeyboardNavigationMode.Cycle);
        layer.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        layer.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        layer.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        layer.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        var side = new NativeSideBar("Filters", "JobsSidebar", dense ? 228 : 248);
        Grid.SetRowSpan(side, 2);
        layer.Children.Add(side);
        layer.SizeChanged += (_, e) => side.Fit(e.NewSize.Width);

        var back = jobsPageBack = Btn(RecordingText.Get("jobs.page.back"), () => session.RequestDismiss(false), "back", "StandardButton", 32, "JobsPageBack");
        Auto(back, "JobsPageBack", RecordingText.Get("jobs.page.back.name"));
        var header = new NativeReflowRow { MinLead = 340, Margin = new Thickness(20, 14, 20, 12) };
        Grid.SetColumn(header, 1);
        var heading = new DockPanel();
        back.Margin = new Thickness(0, 0, 12, 0);
        heading.Children.Add(side.Toggle);
        heading.Children.Add(back);
        var title = T(RecordingText.Get("jobs.page.title"), 20, "Fg1", true);
        Auto(title, "JobsPageTitle", RecordingText.Get("jobs.page.title"));
        AutomationProperties.SetHeadingLevel(title, AutomationHeadingLevel.Level1);
        title.ToolTip = RecordingText.Get("jobs.page.intro");
        AutomationProperties.SetHelpText(title, RecordingText.Get("jobs.page.intro"));
        heading.Children.Add(title);
        var summary = jobsPageSummary = T("", 12, "Fg2");
        summary.Margin = new Thickness(10, 0, 0, 0);
        summary.TextWrapping = TextWrapping.Wrap;
        Auto(summary, "JobsPageSummary", RecordingText.Get("jobs.popout.summary.name"));
        AutomationProperties.SetLiveSetting(summary, AutomationLiveSetting.Polite);
        heading.Children.Add(summary);
        var commands = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Right };
        header.Children.Add(heading);
        header.Children.Add(commands);
        layer.Children.Add(header);

        var content = BuildJobsWorkspace(session, back, commands, side);
        Grid.SetRow(content, 1);
        Grid.SetColumn(content, 1);
        content.Margin = new Thickness(20, 0, 20, 14);
        content.HorizontalAlignment = HorizontalAlignment.Stretch;
        layer.Children.Add(content);
        // The workspace builds its own scrolling regions; the layer only bounds them.
        jobsPageLayer = layer;
        if (!jobsPageKeyHooked) { PreviewKeyDown += OnJobsPageKey; jobsPageKeyHooked = true; }
        Panel.SetZIndex(Toast, 30); // a job action's confirmation must stay visible above the page
        StopGalleryHover();
        // Reserve the sidebar for Jobs while leaving the gallery's requested width and drawer state intact.
        jobsSidebarMaxWidth = SidebarColumn.MaxWidth;
        SidebarColumn.MaxWidth = 0;
        Workspace.Children.Add(layer);
        UpdateJobsPageSummary(MediaJobs.Current.Snapshot());
        UpdateRailSelection(true);
        InvalidateMediaLayout();
        Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(() =>
        {
            if (ReferenceEquals(jobsPageSession, session) && !layer.IsKeyboardFocusWithin) back.Focus();
        }));
        _ = WatchJobsPageAsync(session);
        return true;
    }

    private async Task WatchJobsPageAsync(NativeOverlaySession session)
    {
        using var cancel = lifetime.Token.Register(() => Dispatcher.BeginInvoke(new Action(session.CancelLifetime)));
        try { await session.Completion; }
        catch (OperationCanceledException) { }
        CloseJobsPageCore(session, restoreFocus: !closed);
    }

    /// <summary>Closes the page unless a Jobs operation (a recovery or a restore) is in flight. Returns whether the page is closed.</summary>
    internal bool CloseJobsPage(bool restoreFocus = true)
    {
        if (jobsPageSession is not { } session) return true;
        if (session.Busy) return false;
        CloseJobsPageCore(session, restoreFocus);
        return true;
    }

    private void CloseJobsPageCore(NativeOverlaySession session, bool restoreFocus)
    {
        if (!ReferenceEquals(jobsPageSession, session)) return;
        var layer = jobsPageLayer;
        var back = jobsPageReturn;
        jobsPageLayer = null;
        jobsPageSession = null;
        jobsPageBack = null;
        jobsPageSummary = null;
        jobsPageReturn = null;
        session.Complete(); // releases WatchJobsPageAsync when the page was closed directly
        session.MarkDismissed();
        // Removing the layer unloads the workspace, which stops its timer and cancels its pending work.
        if (layer != null)
        {
            // The window's logical focus would otherwise keep naming a control inside the removed page.
            // Logical focus can point at text content, which is not a Visual.
            var focused = FocusManager.GetFocusedElement(this) as DependencyObject;
            while (focused is FrameworkContentElement content) focused = content.Parent;
            if (focused is Visual visual && layer.IsAncestorOf(visual)) FocusManager.SetFocusedElement(this, null);
            Workspace.Children.Remove(layer);
            SidebarColumn.MaxWidth = jobsSidebarMaxWidth;
        }
        if (closed) return;
        UpdateRailSelection(true);
        InvalidateMediaLayout();
        QueueMediaLayout();
        if (!restoreFocus) return;
        var returnPage = page;
        _ = Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(() =>
        {
            if (closed || jobsPageLayer != null || modalDepth != 0 || page != returnPage) return;
            if (back is UIElement element && element.IsVisible && element.IsEnabled && element.Focusable && element is Visual v && Root.IsAncestorOf(v))
                Keyboard.Focus(back);
            else if (rails.TryGetValue("Jobs", out var rail) && rail.IsVisible) rail.Focus();
            else Focus();
        }));
    }

    private void FocusJobsPage()
    {
        if (jobsPageLayer == null) return;
        if (!jobsPageLayer.IsKeyboardFocusWithin) jobsPageBack?.Focus();
    }

    // Escape is Back. A popup, a dialog or a text edit that is open owns Escape first.
    private void OnJobsPageKey(object sender, KeyEventArgs e)
    {
        if (e.Handled || e.Key != Key.Escape || jobsPageSession is not { } session || modalDepth != 0) return;
        if (activityPopup?.IsOpen == true || jobsPopup?.IsOpen == true) return;
        if (Keyboard.FocusedElement is TextBoxBase) return;
        e.Handled = true;
        session.RequestDismiss(false);
    }

    /// <summary>Closes the page ahead of a navigation that replaces the content under it. False when an operation keeps it open.</summary>
    private bool DismissJobsPage()
    {
        if (jobsPageLayer == null) return true;
        if (CloseJobsPage(restoreFocus: false)) return true;
        ShowNavigationToast(RecordingText.Get("jobs.page.busy"));
        return false;
    }

    private void UpdateJobsPageSummary(IReadOnlyList<MediaJobView> jobs)
    {
        if (jobsPageSummary == null) return;
        var text = RecordingText.Format("jobs.page.summary", jobs.Count(j => j.Active), jobs.Count(JobsFilterRules.NeedsAttention));
        if (jobsPageSummary.Text != text) jobsPageSummary.Text = text;
    }

    // Driven by the title activity tick that already reads the job snapshot: no timer of its own.
    private void RefreshJobsSurfaces(IReadOnlyList<MediaJobView> jobs)
    {
        if (jobsPageLayer != null) UpdateJobsPageSummary(jobs);
        if (jobsPopup?.IsOpen == true) jobsPopout?.Refresh();
    }
}
