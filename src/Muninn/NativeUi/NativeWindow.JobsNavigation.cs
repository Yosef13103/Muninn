using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using Muninn.Media;

namespace Muninn.NativeUi;

public partial class NativeWindow
{
    // One selection drives the navigation links, summary buttons and actual job list.
    private sealed class JobsNavigation
    {
        private readonly Dictionary<JobsFilter, (Button Button, TextBlock Count)> links = [];
        private readonly Dictionary<JobsFilter, (Button Button, TextBlock Count)> metrics = [];
        private JobsFilter selected;
        private bool? wide;

        internal WrapPanel Links { get; } = new() { Margin = new Thickness(0, 0, 0, 8) };
        internal UniformGrid Metrics { get; } = new()
        {
            Rows = 1, Columns = 3, Margin = new Thickness(-5, 0, -5, 18), Visibility = Visibility.Collapsed
        };

        internal JobsNavigation(NativeWindow owner, Action<JobsFilter> select, Action? activity)
        {
            Auto(Links, "JobsFilters", RecordingText.Get("jobs.filter.group"));
            DockPanel.SetDock(Links, Dock.Top);
            DockPanel.SetDock(Metrics, Dock.Top);
            foreach (var choice in Enum.GetValues<JobsFilter>())
            {
                var link = owner.Btn("", () => select(choice), null, "JobsFilterButton", 32, "JobsFilter" + choice);
                link.Margin = new Thickness(0, 0, 6, 6);
                var name = RecordingText.Format("jobs.filter." + choice.ToString().ToLowerInvariant(), "").Trim();
                var content = new DockPanel();
                string icon = choice switch
                {
                    JobsFilter.Active => "play",
                    JobsFilter.Attention => "warn",
                    JobsFilter.Done => "check",
                    _ => "export"
                };
                var glyph = Glyph(icon, 14, "Fg2");
                glyph.Margin = new Thickness(0, 0, 8, 0);
                content.Children.Add(glyph);
                var total = T("", 12, "Fg2");
                total.Margin = new Thickness(8, 0, 0, 0);
                DockPanel.SetDock(total, Dock.Right);
                content.Children.Add(total);
                content.Children.Add(T(name));
                link.Content = content;
                links.Add(choice, (link, total));
                Links.Children.Add(link);
                if (activity == null || choice == JobsFilter.All) continue;

                var metric = owner.Btn("", () => select(selected == choice ? JobsFilter.All : choice),
                    null, "JobsFilterButton", 60, "JobsMetric" + choice);
                metric.HorizontalContentAlignment = HorizontalAlignment.Stretch;
                metric.Margin = new Thickness(5, 0, 5, 0);
                var line = new DockPanel();
                var count = T("", 22, "Fg1", true);
                count.Margin = new Thickness(0, 0, 10, 0);
                line.Children.Add(count);
                var label = T(name, 13, "Fg2");
                label.TextWrapping = TextWrapping.Wrap;
                line.Children.Add(label);
                metric.Content = line;
                Metrics.Children.Add(metric);
                metrics.Add(choice, (metric, count));
            }
            if (activity != null)
            {
                var recent = owner.Btn(RecordingText.Get("jobs.popout.activity"), activity, "clock", "GhostButton", 32, "JobsActivity");
                Links.Children.Add(recent);
            }
        }

        internal void Arrange(TabControl tabs)
        {
            bool expanded = tabs.ActualWidth >= 820 && tabs.ActualHeight >= 380;
            if (wide == expanded || tabs.Template.FindName("JobsNavigation", tabs) is not StackPanel sidebar) return;
            wide = expanded;
            if (!expanded && Metrics.IsKeyboardFocusWithin) links[selected].Button.Focus();
            Metrics.Visibility = expanded ? Visibility.Visible : Visibility.Collapsed;
            DockPanel.SetDock(sidebar, expanded ? Dock.Left : Dock.Top);
            if (expanded) sidebar.SetResourceReference(Panel.BackgroundProperty, "WorkspaceSidebar");
            else sidebar.ClearValue(Panel.BackgroundProperty);
            sidebar.Width = expanded ? 212 : double.NaN;
            sidebar.Margin = expanded ? new Thickness(0, 0, 16, 0) : new Thickness(0);
            foreach (var button in Links.Children.OfType<Button>())
            {
                button.Width = expanded ? 206 : double.NaN;
                button.HorizontalContentAlignment = expanded ? HorizontalAlignment.Stretch : HorizontalAlignment.Center;
            }
            foreach (var tab in tabs.Items.OfType<TabItem>()) tab.Width = expanded ? 206 : double.NaN;
        }

        internal void Update(IReadOnlyList<MediaJobView> jobs, JobsFilter filter)
        {
            selected = filter;
            foreach (var (choice, link) in links)
            {
                int count = jobs.Count(job => JobsFilterRules.Matches(choice, job));
                string label = JobsFilterRules.Label(choice, count);
                link.Count.Text = count.ToString("N0");
                Describe(link.Button, label, choice == filter);
                if (!metrics.TryGetValue(choice, out var metric)) continue;
                metric.Count.Text = link.Count.Text;
                Describe(metric.Button, label, choice == filter);
            }
        }

        private static void Describe(Button button, string label, bool current)
        {
            button.Tag = current ? "Selected" : null;
            AutomationProperties.SetName(button, label);
            AutomationProperties.SetItemStatus(button, RecordingText.Get(current ? "jobs.filter.selected" : "jobs.filter.unselected"));
        }
    }
}
