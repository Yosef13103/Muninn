using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using QuickClip.Media;
using QuickClip.NativeUi;
using Button = System.Windows.Controls.Button;
using ProgressBar = System.Windows.Controls.ProgressBar;
using RadioButton = System.Windows.Controls.RadioButton;
using TextBox = System.Windows.Controls.TextBox;

namespace QuickClip.Tests;

public sealed partial class NativeSettingsPresentationTests
{
    [Fact]
    public Task Job_notice_progress_exposes_preview_and_concurrent_activity_identities() => WithSettings(_ =>
    {
        var view = View();
        Find<RadioButton>(view, "SettingsCategory:notifications").IsChecked = true;
        Find<TextBox>(view, "SettingsSearch").Text = "Job storage banner previews";
        Arrange(view, 1440);
        var previews = Find<Panel>(view, "JobStorageBannerPreviews");
        var preview = Assert.Single(Walk(previews).OfType<ProgressBar>());
        AssertProgress(preview, "JobStorageProgress:preview", .42);

        var activity = new NativeActivityPanel(new ShellActivityHistory(), _ => {}, () => {}, () => {});
        ApplyTheme(activity, "Dark");
        var first = new MediaJobView(Guid.NewGuid(), "Private job", false, MediaJobState.Running, .35,
            TimeSpan.Zero, null, null, null, false) { DestinationLabel = "Private destination" };
        var second = first with { Id = Guid.NewGuid(), Progress = null };
        activity.SetJobs([first, second]);
        Arrange(activity, 420);
        var bars = Walk(activity).OfType<ProgressBar>().ToArray();
        Assert.Equal(2, bars.Length);
        AssertProgress(bars[0], $"JobStorageProgress:job:{first.Id}", .35);
        AssertProgress(bars[1], $"JobStorageProgress:job:{second.Id}", null);

        activity.SetJobs([first with { Progress = null }, second with { Progress = .68 }]);
        Arrange(activity, 420);
        Assert.Equal(bars, Walk(activity).OfType<ProgressBar>().ToArray());
        AssertProgress(bars[0], $"JobStorageProgress:job:{first.Id}", null);
        AssertProgress(bars[1], $"JobStorageProgress:job:{second.Id}", .68);
    });

    private static void AssertProgress(ProgressBar bar, string id, double? fraction)
    {
        Assert.True(VisibleLayout(bar));
        var peer = new ProgressBarAutomationPeer(bar);
        Assert.Equal("Export running progress", peer.GetName());
        Assert.Equal(id, peer.GetAutomationId());
        Assert.Equal(!fraction.HasValue, bar.IsIndeterminate);
        Assert.Equal(fraction ?? 0, bar.Value);
        var range = peer.GetPattern(PatternInterface.RangeValue);
        if (fraction is double value)
            Assert.Equal(value, Assert.IsAssignableFrom<IRangeValueProvider>(range).Value);
        else
            Assert.Null(range);
    }

    [Fact]
    public Task Checked_switch_starts_in_its_final_position_on_first_layout_and_rebuild() => WithSettings(settings =>
    {
        var view = View();
        Find<RadioButton>(view, "SettingsCategory:audio").IsChecked = true;
        Arrange(view, 1212);
        for (int i = 0; i < 2; i++)
        {
            var toggle = new ToggleButton { Style = (Style)view.FindResource("MuninnSettingsSwitch"), IsChecked = true };
            toggle.ApplyTemplate();
            var thumb = Assert.IsType<System.Windows.Shapes.Ellipse>(toggle.Template.FindName("Thumb", toggle));
            Assert.Equal(19, thumb.Margin.Left);
            Assert.False(thumb.HasAnimatedProperties);
        }
    });

    [Fact]
    public Task Minimized_timeout_controls_expose_current_dependency_and_validation_help() => WithSettings(settings =>
    {
        var before = (settings.SuspendMinimizedGames, settings.LinkMinimizedTimeoutToReplay,
            settings.MinimizedGameTimeoutSeconds);
        try
        {
            settings.SuspendMinimizedGames = false;
            settings.LinkMinimizedTimeoutToReplay = true;
            settings.MinimizedGameTimeoutSeconds = 120;
            var view = View();
            Find<RadioButton>(view, "SettingsCategory:recording").IsChecked = true;
            var suspension = Find<ToggleButton>(view, "SuspendMinimizedGames");
            var link = Find<ToggleButton>(view, "LinkMinimizedTimeoutToReplay");
            var input = Find<TextBox>(view, "MinimizedGameTimeoutSeconds");
            const string applyId = "ApplyMinimizedGameTimeout";
            var apply = Find<Button>(view, applyId);
            var inputPeer = new TextBoxAutomationPeer(input);
            var applyPeer = new ButtonAutomationPeer(apply);

            void AssertState(bool linkEnabled, bool inputEnabled, bool applyEnabled,
                string inputHelp, string applyHelp)
            {
                Arrange(view, 1440);
                Assert.Equal(!settings.LinkMinimizedTimeoutToReplay, VisibleLayout(input));
                Assert.Equal(!settings.LinkMinimizedTimeoutToReplay, VisibleLayout(apply));
                Assert.Equal(linkEnabled, link.IsEnabled);
                Assert.Equal(inputEnabled, inputPeer.IsEnabled());
                Assert.Equal(applyEnabled, applyPeer.IsEnabled());
                Assert.Equal(inputHelp, inputPeer.GetHelpText());
                Assert.Equal(applyHelp, applyPeer.GetHelpText());
            }

            AssertState(false, false, false, "Suspension disabled.", "Suspension disabled.");
            suspension.IsChecked = true;
            suspension.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            AssertState(true, false, false, "Uses your replay duration automatically.",
                "Uses your replay duration automatically.");
            link.IsChecked = false;
            link.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            input.Text = "3601";
            AssertState(true, true, false, "Enter 1–3600 seconds.", "Enter 1–3600 seconds.");
            Click(view, applyId);
            Assert.Equal(120, settings.MinimizedGameTimeoutSeconds);
            input.Text = "240";
            AssertState(true, true, true, "", "");
            Click(view, applyId);
            Assert.Equal(240, settings.MinimizedGameTimeoutSeconds);
        }
        finally
        {
            (settings.SuspendMinimizedGames, settings.LinkMinimizedTimeoutToReplay,
                settings.MinimizedGameTimeoutSeconds) = before;
        }
    });
}
