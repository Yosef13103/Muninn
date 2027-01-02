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
        // Job kinds as MediaJobs names them.
        private static readonly string[] Kinds = ["Export", "Share", "Import", "Combine"];
        private readonly Dictionary<JobsFilter, (Button Button, TextBlock Count)> links = [];
        private readonly Dictionary<JobsFilter, (Button Button, TextBlock Count)> metrics = [];
        private readonly Dictionary<string, (Button Button, TextBlock Count)> kinds = [];
        private readonly bool sidebar;
        private JobsFilter selected;
        private string? selectedKind;

        internal Panel Links { get; }
        internal UniformGrid Metrics { get; } = new()
        {
            Rows = 1, Columns = 3, MaxWidth = 900, HorizontalAlignment = HorizontalAlignment.Left,
            Margin = new Thickness(-5, 0, -5, 18), Visibility = Visibility.Collapsed
        };

        internal JobsNavigation(NativeWindow owner, Action<JobsFilter> select, Action<string?>? selectKind, Action? activity)
        {
            sidebar = activity != null;
            Links = sidebar ? new StackPanel() : new WrapPanel { Margin = new Thickness(0, 0, 0, 8) };
            Auto(Links, "JobsFilters", RecordingText.Get("jobs.filter.group"));
            DockPanel.SetDock(Links, Dock.Top);
            DockPanel.SetDock(Metrics, Dock.Top);
            if (sidebar) Links.Children.Add(NativeSideBar.Section(RecordingText.Get("jobs.filter.status")));
            foreach (var choice in Enum.GetValues<JobsFilter>())
            {
                var name = RecordingText.Format("jobs.filter." + choice.ToString().ToLowerInvariant(), "").Trim();
                string icon = choice switch
                {
                    JobsFilter.Active => "play",
                    JobsFilter.Attention => "warn",
                    JobsFilter.Done => "check",
                    _ => "grid"
                };
                var (link, total) = Link(owner, name, icon, () => select(choice), "JobsFilter" + choice);
                links.Add(choice, (link, total));
                if (!sidebar || choice == JobsFilter.All) continue;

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
            if (!sidebar) return;
            Links.Children.Add(NativeSideBar.Section(RecordingText.Get("jobs.kind.group")));
            foreach (var kind in Kinds)
            {
                // A second press clears the type again.
                var (link, total) = Link(owner, RecordingText.Get("jobs.kind." + kind.ToLowerInvariant()),
                    kind switch { "Share" => "copy", "Import" => "folder", "Combine" => "layers", _ => "export" },
                    () => selectKind!(selectedKind == kind ? null : kind), "JobsKind" + kind);
                kinds.Add(kind, (link, total));
            }
            var recent = owner.Btn(RecordingText.Get("jobs.popout.activity"), activity!, "clock", "SidebarButton", 32, "JobsActivity");
            recent.Margin = new Thickness(0, 14, 0, 0);
            Links.Children.Add(recent);
        }

        private (Button, TextBlock) Link(NativeWindow owner, string name, string icon, Action press, string id)
        {
            var link = owner.Btn("", press, null, sidebar ? "SidebarButton" : "JobsFilterButton", 32, id);
            link.Margin = sidebar ? new Thickness(0) : new Thickness(0, 0, 6, 6);
            var content = new DockPanel();
            var glyph = Glyph(icon, sidebar ? 16 : 14, "Fg2");
            glyph.Margin = new Thickness(0, 0, sidebar ? 10 : 8, 0);
            content.Children.Add(glyph);
            var total = T("", 12, sidebar ? "Fg3" : "Fg2");
            total.Margin = new Thickness(8, 0, 0, 0);
            DockPanel.SetDock(total, Dock.Right);
            content.Children.Add(total);
            content.Children.Add(T(name));
            link.Content = content;
            Links.Children.Add(link);
            return (link, total);
        }

        // Counts of one group respect the other group's choice, so each number is what pressing it shows.
        internal void Update(IReadOnlyList<MediaJobView> jobs, JobsFilter filter, string? kind)
        {
            selected = filter;
            selectedKind = kind;
            foreach (var (choice, link) in links)
            {
                int count = jobs.Count(job => (kind == null || job.Kind == kind) && JobsFilterRules.Matches(choice, job));
                string label = JobsFilterRules.Label(choice, count);
                link.Count.Text = count.ToString("N0");
                Describe(link.Button, label, choice == filter);
                if (!metrics.TryGetValue(choice, out var metric)) continue;
                metric.Count.Text = link.Count.Text;
                Describe(metric.Button, label, choice == filter);
            }
            foreach (var (name, link) in kinds)
            {
                link.Count.Text = jobs.Count(job => job.Kind == name && JobsFilterRules.Matches(filter, job)).ToString("N0");
                Describe(link.Button, $"{RecordingText.Get("jobs.kind." + name.ToLowerInvariant())} {link.Count.Text}", name == kind);
            }
        }

        private void Describe(Button button, string label, bool current)
        {
            button.Tag = current ? "Selected" : null;
            // Sidebar rows mark the choice the way the Clips sidebar does; summary buttons keep their own style.
            if (sidebar && button.Parent == Links)
            {
                if (current) button.SetResourceReference(Control.BackgroundProperty, "Raised2");
                else button.ClearValue(Control.BackgroundProperty);
            }
            AutomationProperties.SetName(button, label);
            AutomationProperties.SetItemStatus(button, RecordingText.Get(current ? "jobs.filter.selected" : "jobs.filter.unselected"));
        }
    }
}
