using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using QuickClip.NativeUi;

namespace QuickClip.Tests;

public sealed class NativeSetupCompletionPresentationTests
{
    [Fact]
    public Task First_finish_shows_branded_card_only_after_success_and_done_does_not_change_preferences() =>
        NativeOverlayTests.Sta(() =>
    {
        var settings = new AppSettings { GuidedSetupStep = 8, RecordingEnabled = false };
        int requests = 0, routes = 0;
        var guide = new NativeSettingsView.SetupGuide(settings, () => true,
            step => { settings.GuidedSetupStep = step; return true; },
            () => Task.FromResult(false),
            () =>
            {
                if (++requests == 1) return Task.FromResult<string?>("Fixture refused completion.");
                settings.ReplayOnboardingCompleted = true;
                settings.GuidedSetupStep = null;
                return Task.FromResult<string?>(null);
            }, _ => routes++);
        guide.Attach(new Border());
        guide.Card.Start.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        guide.Card.Next.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.True(guide.Active);
        Assert.False(guide.ShowingCompletion);
        Assert.Equal("Fixture refused completion.", guide.Card.Status.Text);
        guide.Card.Next.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.False(guide.Active);
        Assert.True(guide.ShowingCompletion);
        Assert.Equal(Visibility.Visible, guide.Card.Visibility);
        Assert.Equal("Done", guide.Card.Start.Content);
        Assert.Equal("You're ready to make memories.", FindTitle(guide.Card).Text);
        Assert.False(settings.RecordingEnabled);
        Assert.Null(settings.GuidedSetupStep);
        Assert.Equal(0, guide.HighlightedTargets);
        var saved = settings.ToJson();
        guide.Card.Start.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.False(guide.ShowingCompletion);
        Assert.Equal(Visibility.Collapsed, guide.Card.Visibility);
        Assert.Equal(saved, settings.ToJson());
        Assert.Equal(2, requests);
        Assert.Equal(1, routes);
        guide.Attach(null);
        guide.Attach(new Border());
        Assert.Equal(Visibility.Collapsed, guide.Card.Visibility);
        return Task.CompletedTask;
    });

    private static TextBlock FindTitle(DependencyObject root) =>
        Walk(root).OfType<TextBlock>().Single(t => AutomationProperties.GetAutomationId(t) == "NativeSetupTitle");
    private static IEnumerable<DependencyObject> Walk(DependencyObject root)
    {
        yield return root;
        foreach (var child in LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>())
            foreach (var element in Walk(child)) yield return element;
    }
}
