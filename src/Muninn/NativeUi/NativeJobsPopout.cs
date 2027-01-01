using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using Muninn.Media;
using Muninn.Recording;

namespace Muninn.NativeUi;

/// <summary>
/// The lightweight, contextual Jobs popout opened from the title bar. It shows only what needs a glance: what is working
/// now, what needs attention (failed, or finished with a message), and the way on to the full Jobs history. Every action
/// goes to the same <see cref="MediaJobs"/> routes the Jobs page uses; the popout keeps no job state of its own, it
/// redraws the snapshot it is given. Colors, status words and progress come from the shared job row chrome and tokens.
/// </summary>
internal sealed class NativeJobsPopout : Border
{
    internal const int MaxWorking = 4, MaxAttention = 3;

    private readonly Func<IReadOnlyList<MediaJobView>> snapshot;
    private readonly Func<Guid, Task<bool>> retry;
    private readonly Func<Guid, bool> cancel, reveal;
    private readonly Func<bool> actionsAllowed;
    private readonly StackPanel body = new();
    private readonly TextBlock title, summary, feedback;
    private readonly Func<string?>? readWarning;
    private readonly Action? openAudio;
    private string? shownWarning;
    private readonly Dictionary<Guid, (TextBlock Status, ProgressBar? Bar, Button? Retry)> live = [];
    private readonly HashSet<Guid> retrying = [];
    private string shape = "\0";

    internal NativeJobsPopout(Func<IReadOnlyList<MediaJobView>> snapshot, Func<Guid, Task<bool>> retry, Func<Guid, bool> cancel,
        Func<Guid, bool> reveal, Func<bool> actionsAllowed, Action openHistory, Action openActivity, Action close,
        Func<string?>? readWarning = null, Action? openAudio = null)
    {
        this.snapshot = snapshot;
        this.retry = retry;
        this.cancel = cancel;
        this.reveal = reveal;
        this.actionsAllowed = actionsAllowed;
        this.readWarning = readWarning;
        this.openAudio = openAudio;
        Width = 340;
        MaxWidth = 340;
        Padding = new Thickness(14);
        CornerRadius = new CornerRadius(14);
        BorderThickness = new Thickness(1);
        SetResourceReference(BackgroundProperty, "Raised");
        SetResourceReference(BorderBrushProperty, "Line");
        Auto(this, "JobsPopout", RecordingText.Get("jobs.popout.name"));
        KeyboardNavigation.SetTabNavigation(this, KeyboardNavigationMode.Cycle);

        var layout = new DockPanel { LastChildFill = true };
        var header = new DockPanel { LastChildFill = true };
        CloseButton = Act(RecordingText.Get("jobs.popout.close"), "JobsPopoutClose", close, 26);
        DockPanel.SetDock(CloseButton, Dock.Right);
        header.Children.Add(CloseButton);
        var heading = new StackPanel();
        title = Label(RecordingText.Get("jobs.popout.title"), 15, "Fg1", true);
        title.TextWrapping = TextWrapping.Wrap;
        AutomationProperties.SetHeadingLevel(title, AutomationHeadingLevel.Level1);
        heading.Children.Add(title);
        summary = Label("", 12, "Fg2");
        Auto(summary, "JobsPopoutSummary", RecordingText.Get("jobs.popout.summary.name"));
        AutomationProperties.SetLiveSetting(summary, AutomationLiveSetting.Polite);
        heading.Children.Add(summary);
        header.Children.Add(heading);
        DockPanel.SetDock(header, Dock.Top);
        layout.Children.Add(header);

        var footer = new WrapPanel { Margin = new Thickness(0, 10, 0, 0) };
        HistoryButton = Act(RecordingText.Get("jobs.popout.history"), "JobsPopoutHistory", openHistory, 30);
        HistoryButton.SetResourceReference(StyleProperty, "PrimaryButton");
        ActivityButton = Act(RecordingText.Get("jobs.popout.activity"), "JobsPopoutActivity", openActivity, 30);
        ActivityButton.Margin = new Thickness(6, 0, 0, 0);
        footer.Children.Add(HistoryButton);
        footer.Children.Add(ActivityButton);
        DockPanel.SetDock(footer, Dock.Bottom);
        layout.Children.Add(footer);

        feedback = Label("", 12, "Fg2");
        feedback.TextWrapping = TextWrapping.Wrap;
        feedback.Margin = new Thickness(0, 8, 0, 0);
        feedback.Visibility = Visibility.Collapsed;
        Auto(feedback, "JobsPopoutStatus", RecordingText.Get("jobs.popout.status.name"));
        AutomationProperties.SetLiveSetting(feedback, AutomationLiveSetting.Polite);
        DockPanel.SetDock(feedback, Dock.Bottom);
        layout.Children.Add(feedback);

        body.Margin = new Thickness(0, 10, 0, 0);
        Scroll = NativeFocusRing.Scroller(body);
        Scroll.MaxHeight = 360 + 2 * NativeFocusRing.Gutter;
        Scroll.CanContentScroll = false;
        Auto(Scroll, "JobsPopoutList", RecordingText.Get("jobs.popout.list.name"));
        layout.Children.Add(Scroll);
        Child = layout;
        Refresh();
    }

    internal Button CloseButton { get; }
    internal Button HistoryButton { get; }
    internal Button ActivityButton { get; }
    private Button? warningFocus;
    internal Button InitialFocus => warningFocus ?? HistoryButton;
    internal ScrollViewer Scroll { get; }
    internal StackPanel Body => body;
    internal string SummaryText => summary.Text;

    /// <summary>Which rows the popout shows for a snapshot: running work first, then failures and messages. Pure, so it is testable without a window.</summary>
    internal static (IReadOnlyList<MediaJobView> Working, int MoreWorking, IReadOnlyList<MediaJobView> Attention, int MoreAttention)
        Choose(IReadOnlyList<MediaJobView> jobs)
    {
        var working = jobs.Reverse().Where(j => j.Active).OrderBy(NativeWindow.JobDisplayPriority).ToArray();
        var attention = jobs.Reverse().Where(JobsFilterRules.NeedsAttention).ToArray();
        return (working.Take(MaxWorking).ToArray(), Math.Max(0, working.Length - MaxWorking),
            attention.Take(MaxAttention).ToArray(), Math.Max(0, attention.Length - MaxAttention));
    }

    internal void Refresh()
    {
        var jobs = snapshot();
        var (working, moreWorking, attention, moreAttention) = Choose(jobs);
        int active = jobs.Count(j => j.Active), needs = jobs.Count(JobsFilterRules.NeedsAttention);
        var text = active == 0 && needs == 0 ? "" : RecordingText.Format("jobs.page.summary", active, needs);
        if (summary.Text != text) summary.Text = text;
        summary.Visibility = text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;

        string next = string.Join("|", working.Concat(attention).Select(j => $"{j.Id:N}:{j.State}:{j.CanRetry}:{j.CanReveal}:{j.Message}"))
            + $"|{moreWorking}|{moreAttention}|{actionsAllowed()}";
        var warning = readWarning?.Invoke();
        if (next == shape && shownWarning == warning)
        {
            foreach (var job in working)
                if (live.TryGetValue(job.Id, out var row)) Apply(row.Status, row.Bar, job);
            return;
        }
        shape = next;
        shownWarning = warning;
        var focused = Keyboard.FocusedElement is DependencyObject owner && IsAncestorOf(owner) ? AutomationProperties.GetAutomationId(owner) : null;
        body.Children.Clear();
        live.Clear();
        warningFocus = null;
        title.Text = RecordingText.Get(warning == null ? "jobs.popout.title" : "jobs.popout.recording");
        AutomationProperties.SetName(this, warning == null ? RecordingText.Get("jobs.popout.name") : title.Text);
        if (warning != null)
        {
            var detail = Label(warning, 14, "Warn");
            detail.TextWrapping = TextWrapping.Wrap;
            Auto(detail, "JobsPopoutRecordingWarning", warning);
            AutomationProperties.SetLiveSetting(detail, AutomationLiveSetting.Polite);
            body.Children.Add(detail);
            if (warning == AudioRouting.AppAudioUnsupportedMessage && openAudio != null)
            {
                var audio = Act(RecordingText.Get("jobs.popout.audio"), "JobsPopoutAudioSettings", openAudio, 30);
                audio.HorizontalAlignment = HorizontalAlignment.Left;
                audio.Margin = new Thickness(0, 10, 0, 4);
                body.Children.Add(audio);
                warningFocus = audio;
            }
            else warningFocus = CloseButton;
        }
        else if (working.Count == 0 && attention.Count == 0)
            body.Children.Add(Label(RecordingText.Get("jobs.popout.empty"), 13, "Fg2"));
        if (working.Count > 0)
        {
            body.Children.Add(Section("jobs.popout.working", "JobsPopoutWorking"));
            foreach (var job in working) body.Children.Add(Row(job));
            if (moreWorking > 0) body.Children.Add(More(moreWorking));
        }
        if (attention.Count > 0)
        {
            body.Children.Add(Section("jobs.popout.attention", "JobsPopoutAttention"));
            foreach (var job in attention) body.Children.Add(Row(job));
            if (moreAttention > 0) body.Children.Add(More(moreAttention));
        }
        if (focused != null)
        {
            var again = Find(body, focused);
            if (again?.Focus() != true && !CloseButton.IsKeyboardFocusWithin) InitialFocus.Focus();
        }
    }

    internal void Say(string text)
    {
        feedback.Text = text;
        feedback.Visibility = text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
    }

    private static FrameworkElement? Find(DependencyObject root, string id)
    {
        for (int i = 0; i < System.Windows.Media.VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = System.Windows.Media.VisualTreeHelper.GetChild(root, i);
            if (child is FrameworkElement element && AutomationProperties.GetAutomationId(element) == id && element.IsEnabled && element.Focusable) return element;
            if (Find(child, id) is { } found) return found;
        }
        return null;
    }

    private TextBlock Section(string key, string id)
    {
        var text = Label(RecordingText.Get(key), 12, "Fg3", true);
        text.Margin = new Thickness(0, 6, 0, 6);
        AutomationProperties.SetAutomationId(text, id);
        AutomationProperties.SetHeadingLevel(text, AutomationHeadingLevel.Level2);
        return text;
    }

    private TextBlock More(int count)
    {
        var text = Label(RecordingText.Format("jobs.popout.more", count), 12, "Fg3");
        text.Margin = new Thickness(2, 0, 0, 6);
        return text;
    }

    private static void Apply(TextBlock status, ProgressBar? bar, MediaJobView job)
    {
        var view = NativeWindow.PresentJobRow(job, "", null, null);
        var text = NativeWindow.JobStatus(job, view);
        if (status.Text != text) status.Text = text;
        if (bar != null) NativeWindow.ApplyJobBar(bar, view);
    }

    private Border Row(MediaJobView job)
    {
        var view = NativeWindow.PresentJobRow(job, "", null, null);
        string id = job.Id.ToString("N");
        bool attention = JobsFilterRules.NeedsAttention(job);
        var card = new Border
        {
            Padding = new Thickness(12), CornerRadius = new CornerRadius(12), Margin = new Thickness(0, 0, 0, 8),
            BorderThickness = attention ? new Thickness(3, 1, 1, 1) : new Thickness(1)
        };
        card.SetResourceReference(BackgroundProperty, "Raised2");
        card.SetResourceReference(BorderBrushProperty, attention ? view.Ink : "Line");
        Auto(card, "JobsPopoutJob" + id, $"{job.Name} · {job.Kind} · {view.Phase}");
        var stack = new StackPanel();
        var name = Label(job.Name, 13, "Fg1", true);
        name.TextTrimming = TextTrimming.CharacterEllipsis;
        name.ToolTip = job.Name;
        stack.Children.Add(name);
        var status = Label(NativeWindow.JobStatus(job, view), 12, view.Ink);
        status.TextWrapping = TextWrapping.Wrap;
        status.Margin = new Thickness(0, 2, 0, 0);
        stack.Children.Add(status);
        if (!string.IsNullOrWhiteSpace(view.Message))
        {
            var message = Label(view.Message!, 12, view.Ink);
            message.TextWrapping = TextWrapping.Wrap;
            message.Margin = new Thickness(0, 3, 0, 0);
            stack.Children.Add(message);
        }
        ProgressBar? bar = null;
        if (job.Active)
        {
            bar = new ProgressBar { Height = 4, Maximum = 1, Margin = new Thickness(0, 8, 0, 0), Focusable = false };
            NativeWindow.StyleJobProgress(bar);
            NativeWindow.ApplyJobBar(bar, view);
            AutomationProperties.SetName(bar, job.Name);
            stack.Children.Add(bar);
        }
        var actions = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 8, 0, 0) };
        bool allowed = actionsAllowed();
        if (job.Active)
            actions.Children.Add(Act(RecordingText.Get("jobs.popout.cancel"), "JobsPopoutCancel" + id, () =>
            {
                Say(RecordingText.Get(cancel(job.Id) ? "jobs.popout.cancel.requested" : "jobs.popout.cancel.unavailable"));
                Refresh();
            }, 26));
        Button? retryButton = null;
        if (job.CanRetry && job.State == MediaJobState.Failed)
        {
            retryButton = Act(RecordingText.Get("jobs.popout.retry"), "JobsPopoutRetry" + id, async () =>
            {
                if (!retryButton!.IsEnabled || !actionsAllowed() || !retrying.Add(job.Id)) return;
                retryButton.IsEnabled = false;
                bool queued = false;
                try { queued = await retry(job.Id); }
                catch (Exception ex) when (ex is not OutOfMemoryException) { }
                finally { retrying.Remove(job.Id); }
                // The snapshot may be unchanged after refusal, or the row may have been replaced while awaiting retry.
                if (live.TryGetValue(job.Id, out var current) && current.Retry != null) current.Retry.IsEnabled = actionsAllowed();
                Say(RecordingText.Get(queued ? "jobs.popout.retry.queued" : "jobs.popout.retry.unavailable"));
                Refresh();
            }, 26);
            retryButton.SetResourceReference(StyleProperty, "PrimaryButton");
            retryButton.IsEnabled = allowed && !retrying.Contains(job.Id);
            actions.Children.Add(retryButton);
        }
        if (job.CanReveal)
            actions.Children.Add(Act(RecordingText.Get(job.Share ? "jobs.popout.reveal.share" : "jobs.popout.open"), "JobsPopoutOpen" + id, () =>
            {
                bool ok;
                try { ok = reveal(job.Id); }
                catch (Exception ex) when (ex is not OutOfMemoryException) { ok = false; }
                Say(ok ? "" : RecordingText.Get("jobs.popout.reveal.unavailable"));
            }, 26));
        foreach (var button in actions.Children.OfType<Button>()) button.Margin = new Thickness(0, 0, 6, 0);
        if (actions.Children.Count > 0) stack.Children.Add(actions);
        card.Child = stack;
        live[job.Id] = (status, bar, retryButton);
        return card;
    }

    private static Button Act(string label, string id, Action action, double height)
    {
        var b = new Button { Content = label, Height = height, MinHeight = 0, MinWidth = 0, Padding = new Thickness(8, 0, 8, 0), FontSize = 12,
            VerticalContentAlignment = VerticalAlignment.Center, HorizontalContentAlignment = HorizontalAlignment.Center };
        b.SetResourceReference(StyleProperty, "StandardButton");
        b.Click += (_, _) => action();
        Auto(b, id, label);
        return b;
    }

    private static TextBlock Label(string text, double size, string ink, bool semi = false)
    {
        var t = new TextBlock { Text = text, FontSize = size, FontWeight = semi ? FontWeights.SemiBold : FontWeights.Normal, VerticalAlignment = VerticalAlignment.Center };
        t.SetResourceReference(TextBlock.ForegroundProperty, ink);
        return t;
    }

    private static void Auto(DependencyObject element, string id, string name)
    {
        AutomationProperties.SetAutomationId(element, id);
        AutomationProperties.SetName(element, name);
    }
}
