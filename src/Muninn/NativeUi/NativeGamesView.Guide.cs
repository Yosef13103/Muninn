using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace Muninn.NativeUi;

internal sealed partial class NativeGamesView
{
    private readonly Button guideStart;
    private NativeTourCoach? gamesGuide;

    private void UpdateGuideAvailability()
    {
        guideStart.Visibility = SetupCoach.IsVisible ? Visibility.Collapsed : Visibility.Visible;
        if (SetupCoach.IsVisible) CloseGamesGuide();
    }

    private void CloseGamesGuide()
    {
        if (gamesGuide is not { } coach) return;
        coach.Hide();
        ((Grid)Content).Children.Remove(coach);
        gamesGuide = null;
        if (guideStart.IsVisible) guideStart.Focus();
    }

    private void ShowGamesGuide()
    {
        if (disposed || gamesGuide != null || SetupCoach.IsVisible) return;
        // Keep the highlighted controls visible without letting a click change recording or discovery.
        var coach = new NativeTourCoach { Background = Brushes.Transparent };
        gamesGuide = coach;
        AutomationProperties.SetAutomationId(coach, "GamesGuide");
        KeyboardNavigation.SetTabNavigation(coach, KeyboardNavigationMode.Cycle);
        coach.PauseRequested += CloseGamesGuide;
        ((Grid)Content).Children.Add(coach);

        string[] steps = ["add", "scan", "capture", "shared", "mods"];
        int index = 0;
        var card = new StackPanel();
        var progress = Txt("", 12, "Fg2");
        var heading = Txt("", 16, "Fg1", true);
        var bodyText = Txt("", 13, "Fg1");
        heading.Margin = new Thickness(0, 4, 0, 8);
        AutomationProperties.SetAutomationId(bodyText, "GamesGuideText");
        var actions = new WrapPanel { Margin = new Thickness(0, 12, 0, 0) };
        var close = Btn(UiText.Get("games.guide.close"), "GamesGuideClose", CloseGamesGuide, "GhostButton");
        var back = new Button { Content = GuideText.Get("tour.back") };
        var next = new Button();
        AutomationProperties.SetAutomationId(back, "GamesGuideBack");
        AutomationProperties.SetAutomationId(next, "GamesGuideNext");
        back.SetResourceReference(StyleProperty, "StandardButton");
        next.SetResourceReference(StyleProperty, "PrimaryButton");
        next.Loaded += (_, _) => { if (gamesGuide == coach) next.Focus(); };
        back.Click += (_, _) => Show(index - 1);
        next.Click += (_, _) =>
        {
            if (index == steps.Length - 1) CloseGamesGuide();
            else Show(index + 1);
        };
        foreach (var button in new[] { close, back, next })
        {
            button.Margin = new Thickness(0, 4, 8, 0);
            actions.Children.Add(button);
        }
        card.Children.Add(progress);
        card.Children.Add(heading);
        card.Children.Add(bodyText);
        card.Children.Add(actions);
        coach.Host(card, new StackPanel());
        Show(index);

        void Show(int position)
        {
            index = position;
            var step = steps[position];
            progress.Text = UiText.Format("games.guide.progress", position + 1, steps.Length);
            heading.Text = UiText.Get("games.guide." + step + ".title");
            bodyText.Text = UiText.Get("games.guide." + step + ".text");
            back.IsEnabled = position > 0;
            var label = position == steps.Length - 1 ? UiText.Get("games.guide.done") : UiText.Get("games.guide.next");
            next.Content = label;
            AutomationProperties.SetName(next, label);
            AutomationProperties.SetHelpText(next, $"{progress.Text}. {heading.Text}. {bodyText.Text}");
            FrameworkElement target = step switch
            {
                "scan" => scan,
                "capture" when detailRow != null => FindFocusable(detailBody, NativeGameCommandKind.EditProfile.ToString(), null) ?? detailHeader,
                "capture" => tableHeader,
                "shared" => detailRow != null && !wide ? detailHeader : search,
                _ => add
            };
            coach.Show([target], []);
            if (next.IsLoaded) next.Focus();
        }
    }
}
