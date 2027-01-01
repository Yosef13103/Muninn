using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using Muninn.NativeUi;
using Muninn.Recording;
using Muninn.Shell;
using Button = System.Windows.Controls.Button;

namespace Muninn.Tests;

// The setup sentence is a shortcut through the same steps. It may not skip one, reorder them or stand in for consent.
public sealed class A2FirstRunSetupTests
{
    private static readonly int[] SentenceStages = [0, 5, 3, 2, 8];

    private static IEnumerable<DependencyObject> Walk(DependencyObject root)
    {
        yield return root;
        foreach (var child in LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>())
            foreach (var element in Walk(child)) yield return element;
    }

    private static T Find<T>(DependencyObject root, string id) where T : DependencyObject =>
        Walk(root).OfType<T>().Single(e => AutomationProperties.GetAutomationId(e) == id);

    private static bool Shown(DependencyObject card, string id)
    {
        for (DependencyObject? node = Find<FrameworkElement>(card, id); node != null && node != card; node = LogicalTreeHelper.GetParent(node))
            if (node is UIElement { Visibility: not Visibility.Visible }) return false;
        return true;
    }

    private static void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
    private static void Edit(DependencyObject card, int stage) =>
        Click(Find<Button>(card, "NativeSetupToken:" + stage));

    private sealed class Run(AppSettings settings)
    {
        public readonly List<int> Routes = new();
        public int Completions;
        public NativeSettingsView.SetupGuide Start()
        {
            var guide = new NativeSettingsView.SetupGuide(settings, () => true,
                step => { settings.GuidedSetupStep = step; return true; },
                () => throw new InvalidOperationException("Review was not requested"),
                () => { Completions++; return Task.FromResult<string?>("Fixture refused completion."); }, Routes.Add);
            guide.Attach(new NativeTourCoach());
            guide.Begin();
            return guide;
        }
    }

    private static string NextTo(int stage) => GuideText.Format("tour.next", NativeSettingsView.GuideWords(stage).Title);

    [Fact]
    public Task First_step_opens_with_the_sentence_and_says_recording_is_off() => NativeOverlayTests.Sta(() =>
    {
        var settings = new AppSettings { RecordingEnabled = false };
        var guide = new Run(settings).Start();
        foreach (string id in new[] { "NativeSetupWelcome", "NativeSetupSentence", "NativeSetupConsent" }) Assert.True(Shown(guide.Card, id), id);
        var sentence = Find<TextBlock>(guide.Card, "NativeSetupSentence");
        string words = string.Concat(sentence.Inlines.Select(inline => inline is InlineUIContainer { Child: Button chip }
            ? (string)chip.Content : new TextRange(inline.ContentStart, inline.ContentEnd).Text));
        Assert.DoesNotContain("{", words);
        Assert.Contains(RecordingPresets.DurationLabel(settings.BufferSeconds), words);
        var links = sentence.Inlines.OfType<InlineUIContainer>().Select(host => Assert.IsType<Button>(host.Child)).ToArray();
        Assert.Equal(SentenceStages.Select(s => "NativeSetupToken:" + s), links.Select(AutomationProperties.GetAutomationId));
        Assert.All(links, link =>
        {
            Assert.NotEqual("", AutomationProperties.GetName(link));
            Assert.NotEqual("", AutomationProperties.GetHelpText(link));
        });
        Assert.All(SentenceStages, stage => Assert.Contains(stage, NativeSettingsView.NativeGuideStages));

        Click(guide.Card.Next);
        Assert.Equal(NativeSettingsView.NativeGuideStages[1], settings.GuidedSetupStep);
        Assert.False(Shown(guide.Card, "NativeSetupSentence"));
        Assert.False(settings.RecordingEnabled);
        return Task.CompletedTask;
    });

    [Fact]
    public Task Editing_from_the_first_step_returns_there_and_skips_nothing() => NativeOverlayTests.Sta(() =>
    {
        var settings = new AppSettings { RecordingEnabled = false };
        var run = new Run(settings);
        var guide = run.Start();
        int first = NativeSettingsView.NativeGuideStages[0], second = NativeSettingsView.NativeGuideStages[1];
        Edit(guide.Card, 2);
        Assert.Equal(2, settings.GuidedSetupStep);
        Assert.Equal(NextTo(first), guide.Card.Next.Content);
        Click(guide.Card.Next);
        Assert.Equal(first, settings.GuidedSetupStep);
        Assert.True(Shown(guide.Card, "NativeSetupSentence"));
        Assert.Equal(NextTo(second), guide.Card.Next.Content);

        // Choosing a step from the list is ordinary navigation: it continues from that step.
        Edit(guide.Card, 3);
        Click(Find<Button>(guide.Card, "NativeSetupStep:" + second));
        Assert.Equal(NextTo(NativeSettingsView.NativeGuideStages[2]), guide.Card.Next.Content);
        Assert.Equal(new[] { first, 2, first, 3, second }, run.Routes);
        Assert.Equal(0, run.Completions);
        Assert.False(settings.RecordingEnabled);
        return Task.CompletedTask;
    });

    [Fact]
    public Task Editing_from_the_summary_returns_to_it_and_only_its_button_finishes() => NativeOverlayTests.Sta(() =>
    {
        var settings = new AppSettings { RecordingEnabled = false, GuidedSetupStep = 8 };
        var run = new Run(settings);
        var guide = run.Start();
        Click(guide.Card.Next);
        Assert.True(guide.ShowingSummary);
        Assert.True(Shown(guide.Card, "NativeSetupSentence"));
        Assert.True(Shown(guide.Card, "NativeSetupConsent"));
        Assert.False(Shown(guide.Card, "NativeSetupWelcome"));

        foreach (int stage in SentenceStages)
        {
            Edit(guide.Card, stage);
            Assert.Equal(stage, settings.GuidedSetupStep);
            Assert.False(guide.ShowingSummary);
            Assert.Equal(GuideText.Get("tour.setup.summary.next"), guide.Card.Next.Content);
            Click(guide.Card.Next);
            Assert.True(guide.ShowingSummary);
            Assert.Equal(8, settings.GuidedSetupStep);
        }
        Assert.Equal(0, run.Completions);
        Assert.Equal("Enable recording and finish", guide.Card.Next.Content);
        Click(guide.Card.Next);
        Assert.Equal(1, run.Completions);
        Assert.False(settings.RecordingEnabled);
        Assert.False(settings.ReplayOnboardingCompleted);
        return Task.CompletedTask;
    });

    [Fact]
    public Task A_later_review_has_no_welcome_or_consent_line() => NativeOverlayTests.Sta(() =>
    {
        var settings = new AppSettings { ReplayOnboardingCompleted = true, GuidedSetupStep = NativeSettingsView.NativeGuideStages[0] };
        var guide = new Run(settings).Start();
        Assert.False(Shown(guide.Card, "NativeSetupSentence"));
        foreach (int _ in NativeSettingsView.NativeGuideStages) Click(guide.Card.Next);
        Assert.True(guide.ShowingSummary);
        Assert.True(Shown(guide.Card, "NativeSetupSentence"));
        Assert.False(Shown(guide.Card, "NativeSetupWelcome"));
        Assert.False(Shown(guide.Card, "NativeSetupConsent"));
        Assert.Equal("Finish review", guide.Card.Next.Content);
        return Task.CompletedTask;
    });

    [Fact]
    public void Sentence_reads_the_stored_choices()
    {
        var settings = new AppSettings { BufferSeconds = 120 };
        var (template, tokens) = NativeSettingsView.SetupGuideCard.Sentence(settings);
        Assert.Equal(SettingsLayoutText.Get("setup.sentence"), template);
        Assert.Equal(SentenceStages, tokens.Select(t => t.Stage));
        Assert.Equal("2 minutes", tokens[0].Text);
        Assert.Equal(RecordingHotkeys.Read(settings, RecordingCommand.SaveClip).ToString(), tokens[3].Text);
        Assert.Equal(settings.ClipsFolder, tokens[4].ToolTip); // the short name is shown, the full path stays reachable

        RecordingHotkeys.Write(settings, RecordingCommand.SaveClip, default);
        (template, tokens) = NativeSettingsView.SetupGuideCard.Sentence(settings);
        Assert.Equal(SettingsLayoutText.Get("setup.sentence.noshortcut"), template);
        Assert.Equal(SettingsLayoutText.Get("setup.token.noshortcut"), tokens[3].Text);
    }

    [Fact]
    public void Step_order_is_unchanged() =>
        Assert.Equal(new[] { Recorder.FirstSetupStep, 5, 9, 0, 10, 11, 4, 3, 2, 8 }, NativeSettingsView.NativeGuideStages);
}
