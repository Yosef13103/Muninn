using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Documents;
using Muninn.Recording;
using Panel = System.Windows.Controls.Panel;

namespace Muninn.NativeUi;

internal sealed partial class NativeSettingsView
{
    private const string EssentialsKey = "essentials";
    private readonly Border essentialsIntro = new() { Padding = new Thickness(16, 10, 16, 10),
        CornerRadius = new CornerRadius(12), Margin = new Thickness(0, 12, 0, 16) };
    private Action? refreshEssentials;
    private readonly Dictionary<string, System.Windows.Controls.Button> attentionLinks = new();

    private void ShowAttention(string category, bool visible)
    {
        if (attentionLinks.TryGetValue(category, out var button))
            button.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
    }

    private static string GroupLabel(string label) => label switch
    {
        "Saved clips" => SettingsLayoutText.Get("row.saving"),
        "Utility priority" => SettingsLayoutText.Get("row.users"),
        "Storage usage" => SettingsLayoutText.Get("row.storage"),
        "Clips folder and exports" => SettingsLayoutText.Get("row.folders"),
        "Retention" => SettingsLayoutText.Get("row.cleanup"),
        "Sharing and export" => SettingsLayoutText.Get("row.export"),
        "Help and troubleshooting" => SettingsLayoutText.Get("row.helpTitle"),
        _ => label,
    };

    private static string PageName(SectionUi section) => section.Key switch
    {
        "capture" => SettingsLayoutText.Get("nav.displays"),
        "storage" => SettingsLayoutText.Get("nav.storage"),
        _ => section.Title,
    };

    // Keep a single owner for edits, validation, focus and automation on both pages.
    private static bool IsEssential(GroupUi group, RowUi row) => group.EssentialsOnly ||
        (group.Section.Key, row.Label) is ("recording", "Instant replay" or "Clip length")
            or ("quality", "Recommended recording quality") or ("hotkeys", "Save clip")
            or ("storage", "Clips") or ("general", "Start with Windows");

    private static string DisplayLabel(string label) => label switch
    {
        "Overlapping saves" => SettingsLayoutText.Get("row.overlap"),
        "Suspend minimized games" => SettingsLayoutText.Get("row.suspend"),
        "Match replay duration" => SettingsLayoutText.Get("row.match"),
        "Custom minimized timeout" => SettingsLayoutText.Get("row.timeout"),
        "Picture size" => SettingsLayoutText.Get("row.size"),
        "Recording quality" => SettingsLayoutText.Get("row.quality"),
        "Capture cursor" => SettingsLayoutText.Get("row.cursor"),
        "Clips" => SettingsLayoutText.Get("row.folder"),
        "Discord clips" => SettingsLayoutText.Get("row.discord"),
        "Toggle recording" => SettingsLayoutText.Get("row.master"),
        "Toggle desktop recording" => SettingsLayoutText.Get("row.desktop"),
        "Switch recording display" => SettingsLayoutText.Get("row.switch"),
        "Toggle camera visibility" => SettingsLayoutText.Get("row.camera"),
        "Low storage warning" => SettingsLayoutText.Get("row.warning"),
        "Exports" => SettingsLayoutText.Get("row.exports"),
        "Mix enabled tracks into one audio stream" => SettingsLayoutText.Get("row.mix"),
        "Verified file lengths" => SettingsLayoutText.Get("row.used"),
        "Density" => SettingsLayoutText.Get("row.compact"),
        "Manual desktop capture" => SettingsLayoutText.Get("row.desktopCapture"),
        "Automatic fallback" => SettingsLayoutText.Get("row.fallback"),
        "Autoplay editor clips" => SettingsLayoutText.Get("row.autoplay"),
        "Default editor mode" => SettingsLayoutText.Get("row.startEdits"),
        "Default export action" => SettingsLayoutText.Get("row.exportAs"),
        "Open mode" => SettingsLayoutText.Get("row.openIn"),
        "NVENC preset" => SettingsLayoutText.Get("row.nvenc"),
        "Combined original retention" => SettingsLayoutText.Get("row.originals"),
        _ when label == UiText.Get("fit.new") => SettingsLayoutText.Get("row.cropNew"),
        _ when label == UiText.Get("fit.player") => SettingsLayoutText.Get("row.zoom"),
        _ when label == UiText.Get("fit.hud") => SettingsLayoutText.Get("row.hud"),
        _ => label,
    };

    private void BuildEssentials(Panel page, AppSettings settings)
    {
        AutomationProperties.SetAutomationId(essentialsIntro, "SettingsEssentials");
        var sentence = Text("", "Fg1", 17, FontWeights.Normal);
        sentence.SetResourceReference(TextBlock.FontFamilyProperty, "DisplayFont");
        sentence.LineHeight = 38;
        sentence.Margin = new Thickness(0, 2, 0, 2);
        var intro = new StackPanel();
        essentialsIntro.Child = intro;
        essentialsIntro.SetResourceReference(Border.BackgroundProperty, "Raised");
        var off = Text(SettingsLayoutText.Get("summary.off"), "Fg2", 13, FontWeights.Normal);
        off.Margin = new Thickness(0, 4, 0, 0);
        AutomationProperties.SetAutomationId(off, "EssentialsReplayOff");
        foreach (string category in new[] { "quality", "audio" })
        {
            var label = category == "quality" ? SettingsLayoutText.Get("row.qualityHelp") : "Audio";
            var attention = ActionButton(SettingsLayoutText.Format("row.problem", label), "EssentialsAttention:" + category);
            attention.SetResourceReference(ForegroundProperty, "Warn");
            attention.HorizontalAlignment = System.Windows.HorizontalAlignment.Left;
            attention.Visibility = Visibility.Collapsed;
            attention.Click += (_, _) => OpenCategory(category);
            attentionLinks.Add(category, attention);
            intro.Children.Add(attention);
        }
        intro.Children.Add(sentence);
        var summary = new WrapPanel();
        var quality = ActionButton("", "SummaryOpenQuality");
        quality.SetResourceReference(StyleProperty, "SentenceChip");
        quality.Click += (_, _) => OpenCategory("quality");
        var video = Text(SettingsLayoutText.Get("summary.video"), "Fg2", 13, FontWeights.Normal);
        video.VerticalAlignment = VerticalAlignment.Center;
        video.Margin = new Thickness(0, 0, 4, 0);
        summary.Children.Add(video);
        var values = new WrapPanel();
        quality.Content = values;
        foreach (var (id, read) in new (string, Func<string>)[]
        {
            ("SummaryPicture", () => PictureLabel(settings)),
            ("SummaryFrameRate", () => SettingsLayoutText.Format("summary.fps", settings.RecordFps)),
            ("SummaryQuality", () => RecordingPresets.Label(settings.RecordQuality)),
        })
        {
            var value = Text("", "AccentFg", 13, FontWeights.SemiBold);
            AutomationProperties.SetAutomationId(value, id);
            if (values.Children.Count > 0) values.Children.Add(Text(" · ", "AccentFg", 13, FontWeights.SemiBold));
            values.Children.Add(value);
            Present(() => value.Text = read());
        }
        summary.Children.Add(quality);
        intro.Children.Add(summary);
        intro.Children.Add(off);
        page.Children.Add(essentialsIntro);
        string? previous = null;
        refreshEssentials = () =>
        {
            AutomationProperties.SetName(quality, SettingsLayoutText.Format("summary.quality", PictureLabel(settings),
                settings.RecordFps, RecordingPresets.Label(settings.RecordQuality)));
            var (template, tokens) = SetupGuideCard.Sentence(settings);
            off.Visibility = NativeWindow.LiveRecorderAllowed && settings.RecordingEnabled ? Visibility.Collapsed : Visibility.Visible;
            if (!NativeWindow.LiveRecorderAllowed)
                tokens[4] = (8, SettingsLayoutText.Get("summary.preview"), null);
            string key = template + string.Join("\n", tokens.Select(t => t.Text + "\n" + t.ToolTip));
            if (key == previous) return;
            previous = key;
            FillSentence(sentence, template, tokens, token =>
            {
                var link = SentenceChip(token.Text, token.ToolTip);
                AutomationProperties.SetAutomationId(link, "EssentialToken:" + token.Stage);
                if (token.Stage == 5)
                {
                    link.IsEnabled = openGames != null;
                    link.Click += (_, _) => openGames?.Invoke();
                }
                else
                {
                    string target = token.Stage switch
                    {
                        0 => "recording.replay", 3 => "recording.audio", 2 => "recording.hotkeys.save",
                        8 => "library.clips-folder", _ => throw new InvalidOperationException(),
                    };
                    link.Click += (_, _) => _ = OpenSetting(target);
                }
                return link;
            });
        };
        Present(refreshEssentials);
    }

    private static string AudioSummary(AppSettings settings)
    {
        string words = SetupGuideCard.Sentence(settings).Tokens[2].Text;
        if (words.Length > 0) words = char.ToUpper(words[0], CultureInfo.CurrentCulture) + words[1..];
        var route = AudioRoutingPreferences.Read(settings);
        return !route.Exact && !route.AppAudio.Enabled && !route.RecordMic
            ? SettingsLayoutText.Format("summary.noMic", words) : words;
    }

    // A choice inside the sentence: a real button, so it reads as something to press.
    private static Button SentenceChip(string text, string? toolTip)
    {
        var chip = new Button { Content = text, ToolTip = toolTip };
        chip.SetResourceReference(StyleProperty, "SentenceChip");
        // The sentence's open line spacing would otherwise push the label to the top of the button.
        chip.SetValue(TextBlock.LineHeightProperty, double.NaN);
        // A chip sits inside a line of text. Give it the window's text mode itself, so it is never measured
        // in the narrower default and then drawn wider, cutting off its last letters.
        System.Windows.Media.TextOptions.SetTextFormattingMode(chip, System.Windows.Media.TextFormattingMode.Display);
        AutomationProperties.SetName(chip, text);
        return chip;
    }

    private static void FillSentence(TextBlock sentence, string template, (int Stage, string Text, string? ToolTip)[] tokens,
        Func<(int Stage, string Text, string? ToolTip), Button> makeChip)
    {
        sentence.Inlines.Clear();
        foreach (string piece in System.Text.RegularExpressions.Regex.Split(template, @"(\{\d\})"))
        {
            if (piece.Length == 3 && piece[0] == '{' && piece[1] - '0' is var at && at < tokens.Length)
                sentence.Inlines.Add(new InlineUIContainer(makeChip(tokens[at])) { BaselineAlignment = BaselineAlignment.Center });
            else if (piece.Length > 0)
                sentence.Inlines.Add(new Run(piece));
        }
    }

    private void EssentialsLink(SectionUi section, AppSettings settings)
    {
        bool displays = section.Key == "capture";
        var group = Group(section, PageName(section), showHeading: false);
        group.EssentialsOnly = true;
        var open = ActionButton(SettingsLayoutText.Get("summary.change"), displays ? "SummaryOpenCapture" : "SummaryOpenAudio");
        open.Click += (_, _) => OpenCategory(section.Key);
        var detail = SubText("");
        var words = new StackPanel();
        words.Children.Add(Text(PageName(section), "Fg1", null, FontWeights.SemiBold));
        words.Children.Add(detail);
        var line = new DockPanel();
        DockPanel.SetDock(open, Dock.Right);
        line.Children.Add(open);
        line.Children.Add(words);
        AddRow(group, line, PageName(section), null);
        Present(() =>
        {
            detail.Text = displays
                ? settings.AllowRecordingDisplaysByDefault ? SettingsLayoutText.Get("summary.legacy")
                    : SettingsLayoutText.Format("summary.permissions", settings.AllowedRecordingDisplays.Length)
                : AudioSummary(settings);
            AutomationProperties.SetName(open, SettingsLayoutText.Format("summary.open", PageName(section), detail.Text));
        });
    }
}
