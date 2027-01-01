using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using Muninn.Views;
using Muninn.Recording;
using Muninn.Shell;
using Button = System.Windows.Controls.Button;
using Panel = System.Windows.Controls.Panel;
using RadioButton = System.Windows.Controls.RadioButton;
using Run = System.Windows.Documents.Run;

namespace Muninn.NativeUi;

internal sealed partial class NativeSettingsView
{
    private readonly Dictionary<string, RadioButton> guideCategories = new(StringComparer.Ordinal);

    internal static bool ShouldOfferSetup(AppSettings settings) =>
        !settings.CanRunBeginnerSetup && !settings.BeginnerSetupPending && !settings.ReplayOnboardingCompleted &&
        (!settings.LoadedFromFile || settings.GuidedSetupStep.HasValue);

    private readonly NativeTourCoach setupCoach = new();
    private Func<bool>? canShowSetupReview;
    private Func<bool>? setupGuideActive;
    private Action? refreshSetupCoach;
    private Border? setupReviewRow;

    internal void AttachSetupGuide(SetupGuide guide)
    {
        guide.Attach(setupCoach, ApplyFilter, resolveTargets: GuideTargets, resolveCallouts: GuideCallouts,
            offerHere: () => selected == "general" && search.Text.Length == 0);
        recordingPageChanged += guide.RefreshTargets;
        refreshSetupCoach = guide.RefreshTargets;
        setupGuideActive = () => guide.Active || guide.ShowingCompletion;
        ApplyFilter();
        Present(guide.Refresh);
    }

    // The spotlight covers exactly the rows the step explains; nothing is shown while searching.
    private IEnumerable<FrameworkElement> GuideTargets(int step) => GuideCallouts(step).Select(c => c.Target);

    // Each marker sits on the real row it explains, found by the row's label or, after '#', an automation ID.
    private IReadOnlyList<TourCallout> GuideCallouts(int step)
    {
        if (search.Text.Length > 0 || selected != GuideCategory(step) || !SetupTour.TryGetValue(step, out var tour)) return [];
        var groups = sections.Where(s => s.Key == selected).SelectMany(s => s.Groups)
            .Where(g => tour.Targets.Contains(g.Label)).ToArray();
        var rows = groups.SelectMany(g => g.Rows).ToArray();
        var found = new List<TourCallout>();
        for (int i = 0; i < tour.Anchors.Length; i++)
        {
            string anchor = tour.Anchors[i];
            FrameworkElement? target = anchor.StartsWith('#')
                ? groups.SelectMany(g => SetupGuide.Descendants(g.Root)).OfType<FrameworkElement>()
                    .FirstOrDefault(e => AutomationProperties.GetAutomationId(e) == anchor[1..])
                : rows.FirstOrDefault(r => r.Search.StartsWith(anchor + " ", StringComparison.Ordinal))?.Root;
            if (target != null)
                found.Add(new(target, GuideText.Get($"tour.setup.{step}.{i + 1}.term"), GuideText.Get($"tour.setup.{step}.{i + 1}.text")));
        }
        return found;
    }

    /// <summary>What each stage spotlights and explains. Settings stages name the groups holding the anchor rows;
    /// Games stages name automation IDs (a trailing ':' matches the first ID with that prefix).
    /// Every numbered anchor is inside the spotlight.</summary>
    internal sealed record SetupTourStage(bool Games, string[] Targets, string[] Anchors);
    internal static readonly IReadOnlyDictionary<int, SetupTourStage> SetupTour = new Dictionary<int, SetupTourStage>
    {
        [6] = new(false, ["Displays"], ["Allowed displays"]),
        [5] = new(true, ["GameDiscoveryBar", "GameTable"], ["GameDiscoveryBar", "GameRow:", "ScanGames"]),
        [9] = new(true, ["DiscordAppCard"], ["DiscordAppCard", "GameDiscordSettings"]),
        [0] = new(false, ["Instant replay"], ["Instant replay", "Clip length"]),
        [10] = new(false, ["Saved clips"], ["Overlapping saves"]),
        [11] = new(false, ["Picture"], ["Picture size"]),
        [4] = new(false, ["Motion and detail"], ["Frame rate", "Recording quality"]),
        [3] = new(false, ["Sources"], ["#AudioRouteCard"]),
        [2] = new(false, ["Recording hotkeys"], ["Save clip", "Toggle recording"]),
        [8] = new(false, ["Clips folder and exports"], ["Clips", "Exports"]),
    };

    // Stable persisted IDs keep old settings readable; retired stage 7 resumes from the start.
    // The tour covers what may be recorded, how it records, then how a clip is saved and where it goes.
    internal static readonly int[] NativeGuideStages = [Recorder.FirstSetupStep, 5, 9, 0, 10, 11, 4, 3, 2, 8];
    internal static int GuideIndex(int stage) => Math.Max(0,Array.IndexOf(NativeGuideStages,stage));
    internal static string GuideCategory(int stage) => stage switch
    {
        4 or 11 => "quality", 6 => "capture", 3 => "audio", 5 or 9 => "games",
        2 => "hotkeys", 7 => "notifications", 8 => "storage", _ => "recording",
    };
    internal static (string Title,string Hint) GuideWords(int stage) =>
        NativeGuideStages.Contains(stage) ? (GuideText.Get($"tour.setup.{stage}.title"), GuideText.Get($"tour.setup.{stage}.why"))
            : GuideWords(NativeGuideStages[0]);

    /// <summary>The stored choice a stage reviews, or null when there is no single value to show.</summary>
    internal static string? GuideState(AppSettings settings, int stage) => stage switch
    {
        0 => GuideText.Format("tour.setup.state.replay", RecordingPresets.DurationLabel(settings.BufferSeconds)),
        10 => GuideText.Format("tour.setup.state.overlap",
            settings.OverlapMode.ToString() == "CombineAfterRecording" ? "After session" : Humanize(settings.OverlapMode.ToString())),
        11 => GuideText.Format("tour.setup.state.picture", PictureLabel(settings)),
        4 => GuideText.Format("tour.setup.state.quality", settings.RecordFps, RecordingPresets.Label(settings.RecordQuality)),
        2 => RecordingHotkeys.Read(settings, RecordingCommand.SaveClip) is { IsEmpty: false } key
            ? GuideText.Format("tour.setup.state.shortcut", key) : GuideText.Get("tour.setup.state.noshortcut"),
        _ => null,
    };

    internal void SelectSetupStep(int step)
    {
        SelectFromShell(GuideCategory(step));
    }

    // Keep the same guide across workspaces. Recorder transactions still own completion and consent.
    internal sealed class SetupGuide(AppSettings settings, Func<bool> admitted, Func<int, bool> saveStep,
        Func<Task<bool>> beginReview, Func<Task<string?>> complete, Action<int> navigate)
    {
        private NativeTourCoach? coach;
        private Action? updateWorkspace;
        private bool offeredOnEntry, busy, wired, gamesOnly, summary;
        // A choice opened from the setup sentence: Next goes back to where the sentence was, so no step is skipped or repeated.
        private (int Stage, bool Summary)? returnTo;
        private Func<int,IEnumerable<FrameworkElement>>? resolveTargets;
        private Func<int,IReadOnlyList<TourCallout>>? resolveCallouts;
        private Func<bool>? offerHere;
        private int spotlighted;
        internal int HighlightedTargets => coach is { Visibility: Visibility.Visible, IsPill: false } ? spotlighted : 0;
        internal bool Active { get; private set; }
        internal bool ShowingCompletion { get; private set; }
        /// <summary>The choices before finishing, shown after the last step and before consent.</summary>
        internal bool ShowingSummary => Active && summary;
        internal SetupGuideCard Card { get; } = new();
        internal NativeTourCoach? Coach => coach;
        private int Step => NativeGuideStages[GuideIndex(settings.GuidedSetupStep ?? NativeGuideStages[0])];
        internal bool OnGamesStep => Active && Step is 5 or 9;
        internal bool OnDiscordStep => Active && Step == 9;

        internal void Attach(NativeTourCoach? host, Action? update = null, bool gamesOnly = false,
            Func<int,IEnumerable<FrameworkElement>>? resolveTargets = null, Func<int,IReadOnlyList<TourCallout>>? resolveCallouts = null,
            Func<bool>? offerHere = null)
        {
            if (coach != null && !ReferenceEquals(coach, host))
            {
                coach.Loaded -= CoachLoaded; coach.IsEnabledChanged -= CoachChanged; coach.PauseRequested -= PauseFromKeyboard;
                coach.Hide();
            }
            coach = host;
            if (host == null) ShowingCompletion = false;
            updateWorkspace = update;
            this.gamesOnly = gamesOnly;
            this.resolveTargets = resolveTargets;
            this.resolveCallouts = resolveCallouts;
            this.offerHere = offerHere;
            if (host == null) return;
            if (!wired)
            {
                Card.Start.Click += (_, _) =>
                {
                    if (ShowingCompletion)
                    {
                        ShowingCompletion = false;
                        Card.SetStatus("");
                        Changed();
                        return;
                    }
                    Move(Step);
                };
                Card.Back.Click += (_, _) =>
                {
                    if (ShowingSummary && CanAct()) { summary = false; Changed(); return; }
                    int index = GuideIndex(Step);
                    if (index > 0) Move(NativeGuideStages[index - 1]);
                };
                Card.Pause.Click += (_, _) => Pause();
                Card.Next.Click += async (_, _) => await ContinueAsync();
                Card.JumpRequested += stage => { if (Active) Move(stage); };
                Card.EditRequested += stage =>
                {
                    var origin = returnTo ?? (ShowingSummary ? (NativeGuideStages[^1], true) : (Step, false));
                    if (!Active || !Move(stage) || !origin.Summary && origin.Stage == stage) return;
                    returnTo = origin;
                    Refresh();
                };
                wired = true;
            }
            host.Host(Card, Card.Legend);
            host.Loaded += CoachLoaded; host.IsEnabledChanged += CoachChanged; host.PauseRequested += PauseFromKeyboard;
            Changed();
        }

        private void Pause()
        {
            if (!CanAct()) return;
            Active = false;
            summary = false;
            returnTo = null;
            Card.SetStatus("Progress saved. Recording preference unchanged.");
            Changed();
        }

        private void PauseFromKeyboard() { if (Active) Pause(); }

        /// <summary>Starts or resumes the tour where it was left.</summary>
        internal void Begin()
        {
            if (!Active && !ShowingCompletion) Move(Step);
        }

        internal void OfferOnEntry()
        {
            if (offeredOnEntry || !CanAct()) return;
            offeredOnEntry = true;
            // The card is available on entry; only an explicit Start/Resume activates the guide.
        }

        internal void Refresh()
        {
            Card.Show(settings, Step, Active, busy, ShowingCompletion, ShowingSummary, returnTo);
            RefreshTargets();
        }

        private void CoachLoaded(object sender,RoutedEventArgs e)=>RefreshTargets();
        private void CoachChanged(object sender,DependencyPropertyChangedEventArgs e)=>RefreshTargets();

        internal void RefreshTargets()
        {
            if (coach == null) return;
            spotlighted = 0;
            if (Card.Visibility != Visibility.Visible || !coach.IsEnabled || !admitted()) { coach.Hide(); return; }
            if (ShowingCompletion || ShowingSummary) { if (gamesOnly) coach.Hide(); else coach.Show([], []); return; }
            if (!Active)
            {
                // A paused tour waits on every page; an unstarted one is offered where it was before.
                if (!gamesOnly && (settings.GuidedSetupStep.HasValue || offerHere?.Invoke() == true)) coach.ShowPill();
                else coach.Hide();
                return;
            }
            if (busy) return;
            IReadOnlyList<FrameworkElement> targets;
            IReadOnlyList<TourCallout> callouts;
            if (gamesOnly)
            {
                if (!OnGamesStep || !SetupTour.TryGetValue(Step, out var tour)) { coach.Hide(); return; }
                DependencyObject? root = coach;
                while (root != null && root is not NativeGamesView) root = LogicalTreeHelper.GetParent(root) ?? VisualTreeHelper.GetParent(root);
                var named = root == null ? [] : Descendants(root).OfType<FrameworkElement>().ToArray();
                FrameworkElement? ById(string id) => named.FirstOrDefault(e => AutomationProperties.GetAutomationId(e) is { } found &&
                    (id.EndsWith(':') ? found.StartsWith(id, StringComparison.Ordinal) : found == id) && Shown(e, root!));
                targets = tour.Targets.Select(ById).OfType<FrameworkElement>().ToArray();
                var list = new List<TourCallout>();
                for (int i = 0; i < tour.Anchors.Length; i++)
                    if (ById(tour.Anchors[i]) is { } anchor)
                        list.Add(new(anchor, GuideText.Get($"tour.setup.{Step}.{i + 1}.term"), GuideText.Get($"tour.setup.{Step}.{i + 1}.text")));
                callouts = list;
            }
            else
            {
                targets = (resolveTargets?.Invoke(Step) ?? []).ToArray();
                callouts = resolveCallouts?.Invoke(Step) ?? [];
            }
            spotlighted = targets.Count;
            coach.Show(targets, callouts);
        }

        // Visibility up to the view, so a target counts before the window first renders.
        private static bool Shown(FrameworkElement element, DependencyObject root)
        {
            for (DependencyObject? node = element; node != null && node != root;
                 node = LogicalTreeHelper.GetParent(node) ?? (node is Visual ? VisualTreeHelper.GetParent(node) : null))
                if (node is UIElement { Visibility: not Visibility.Visible }) return false;
            return true;
        }

        internal static IEnumerable<DependencyObject> Descendants(DependencyObject root)
        {
            yield return root;
            int count = root is Visual or System.Windows.Media.Media3D.Visual3D ? VisualTreeHelper.GetChildrenCount(root) : 0;
            if (count > 0)
            {
                for (int i = 0; i < count; i++)
                    foreach (var nested in Descendants(VisualTreeHelper.GetChild(root, i))) yield return nested;
                yield break;
            }
            foreach (var child in LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>())
                foreach (var nested in Descendants(child)) yield return nested;
        }
        private bool CanAct() => coach is { IsEnabled: true } && admitted() && !busy;
        private void Changed()
        {
            Refresh();
            updateWorkspace?.Invoke();
        }

        private bool Move(int step)
        {
            if (!CanAct() || !NativeGuideStages.Contains(step)) return false;
            if (!saveStep(step))
            {
                Card.SetStatus("Could not save setup progress.",error:true);
                return false;
            }
            Active = true;
            summary = false;
            returnTo = null;
            Card.SetStatus("");
            Changed();
            navigate(step);
            return true;
        }

        internal async Task<bool> ReviewAsync()
        {
            if (!CanAct() || !settings.ReplayOnboardingCompleted || Active || ShowingCompletion) return false;
            var initiatingCoach = coach;
            busy = true;
            bool accepted;
            try { accepted = await beginReview(); }
            catch (Exception ex)
            {
                Log.Failure(DiagnosticCategory.Settings, "Could not begin guided setup review", ex);
                accepted = false;
            }
            finally { busy = false; }
            if (!accepted || !CanAct() || coach != initiatingCoach) return false;
            Active = true;
            Card.SetStatus("");
            Changed();
            navigate(Step);
            return true;
        }

        private async Task ContinueAsync()
        {
            if (!Active || !CanAct()) return;
            int index=GuideIndex(Step);
            if (returnTo is { } origin)
            {
                // The summary belongs to the last step, so its saved progress and consent stay exactly as they were.
                if (!Move(origin.Stage) || !origin.Summary) return;
                summary = true;
                Changed();
                return;
            }
            if (index < NativeGuideStages.Length - 1)
            {
                Move(NativeGuideStages[index+1]);
                return;
            }
            if (!summary)
            {
                summary = true;
                Card.SetStatus("");
                Changed();
                return;
            }
            busy = true;
            bool firstCompletion = !settings.ReplayOnboardingCompleted;
            var initiatingCoach = coach;
            Card.SetStatus(settings.ReplayOnboardingCompleted ? "Finishing setup review..." :
                "Checking recording destination, displays and encoder...");
            Changed();
            try
            {
                var error = await complete();
                if (error == null)
                {
                    Active = false;
                    summary = false;
                    ShowingCompletion = firstCompletion && settings.ReplayOnboardingCompleted &&
                        coach != null && ReferenceEquals(coach, initiatingCoach);
                }
                Card.SetStatus(error??"",error:error!=null);
            }
            catch (Exception ex)
            {
                Log.Failure(DiagnosticCategory.Settings, "Could not complete guided setup", ex);
                Card.SetStatus("Could not finish guided setup. Try again.",error:true);
            }
            finally
            {
                busy = false;
                Changed();
            }
        }
    }

    /// <summary>The tour card for the persisted setup stages. It renders the step it is given and exposes
    /// the actions; progress, validation and consent stay with the caller. The coach places it and fills
    /// <see cref="Legend"/> with the step's numbered markers.</summary>
    internal sealed class SetupGuideCard : StackPanel
    {
        private readonly UniformGrid progress = new() { Rows = 1, Columns = NativeGuideStages.Length, Margin = new Thickness(0, 10, -4, 14) };
        private readonly TextBlock position = Text("", "Fg3", 12, FontWeights.SemiBold);
        private readonly TextBlock title = Text("", "Fg1", 20, FontWeights.SemiBold);
        private readonly TextBlock hint = Note("");
        private readonly StackPanel steps = new() { Margin = new Thickness(0, 12, 0, 0), Visibility = Visibility.Collapsed };
        private readonly TextBlock stateText = Text("", "Fg2", 12, FontWeights.Normal);
        private readonly Border state = new() { CornerRadius = new CornerRadius(8), Padding = new Thickness(10, 8, 10, 8), Margin = new Thickness(0, 12, 0, 0) };
        private readonly NativeSettingsColumnsPanel review = new()
        {
            MinColumnWidth = 132, MaxColumns = 3, ColumnGap = 8, RowGap = 8, Margin = new Thickness(0, 12, 0, 0),
        };
        // What the setup does, as one sentence. Every highlighted part opens the step that changes it.
        private readonly StackPanel intro = new() { Margin = new Thickness(0, 12, 0, 0), Visibility = Visibility.Collapsed };
        private readonly TextBlock welcome = Text("", "Fg2", null, FontWeights.Normal);
        private readonly TextBlock sentence = Text("", "Fg1", 16, FontWeights.Normal);
        private readonly TextBlock consent = SubText("");
        private readonly List<Button> sentenceLinks = new();
        private string sentenceShown = "";
        private readonly List<TextBlock> reviewValues = new();
        private readonly DockPanel top = new();
        private readonly DockPanel footer = new() { LastChildFill = false, Margin = new Thickness(0, 14, 0, 0) };
        private readonly List<(Button Button, int Stage)> stepButtons = new();

        internal Button Start { get; } = GuideButton("Guided setup", "StartNativeGuidedSetup", "PrimaryButton");
        internal Button Back { get; } = GuideButton("Back", "NativeSetupBack", "StandardButton");
        internal Button Next { get; } = GuideButton("Continue", "NativeSetupNext", "PrimaryButton");
        internal Button Pause { get; } = GuideButton("Pause setup", "NativeSetupPause", "GhostButton");
        internal Button StepsToggle { get; } = GuideButton(GuideText.Get("tour.steps"), "NativeSetupSteps", "GhostButton");
        internal StackPanel Legend { get; } = new() { Margin = new Thickness(0, 12, 0, 0) };
        internal TextBlock Status { get; } = Note("");
        internal event Action<int>? JumpRequested;
        /// <summary>A part of the setup sentence was chosen: open its step, then come back to the sentence.</summary>
        internal event Action<int>? EditRequested;

        internal void SetStatus(string message,bool error=false)
        {
            Status.Text=message;
            Status.SetResourceReference(TextBlock.ForegroundProperty,error?"Err":"Fg3");
            Status.Visibility=message.Length>0?Visibility.Visible:Visibility.Collapsed;
            AutomationProperties.SetItemStatus(Status,error?"Error":"");
        }

        internal SetupGuideCard()
        {
            AutomationProperties.SetAutomationId(this, "NativeGuidedSetup");
            AutomationProperties.SetName(this, GuideText.Get("tour.setup.name"));
            AutomationProperties.SetAutomationId(progress, "NativeSetupProgress");
            AutomationProperties.SetAutomationId(position, "NativeSetupPosition");
            AutomationProperties.SetAutomationId(title, "NativeSetupTitle");
            AutomationProperties.SetAutomationId(review, "NativeSetupReview");
            AutomationProperties.SetAutomationId(Status, "NativeSetupStatus");
            AutomationProperties.SetAutomationId(Legend, "NativeSetupLegend");
            AutomationProperties.SetAutomationId(steps, "NativeSetupStepList");
            AutomationProperties.SetAutomationId(stateText, "NativeSetupState");
            AutomationProperties.SetAutomationId(welcome, "NativeSetupWelcome");
            AutomationProperties.SetAutomationId(sentence, "NativeSetupSentence");
            AutomationProperties.SetAutomationId(consent, "NativeSetupConsent");
            welcome.Text = SettingsLayoutText.Get("setup.welcome");
            welcome.Margin = new Thickness(0, 0, 0, 6);
            consent.Text = SettingsLayoutText.Get("setup.consent");
            consent.Margin = new Thickness(0, 6, 0, 0);
            foreach (var line in new[] { welcome, sentence, consent }) intro.Children.Add(line);
            AutomationProperties.SetHeadingLevel(title, AutomationHeadingLevel.Level2);
            AutomationProperties.SetLiveSetting(position, AutomationLiveSetting.Polite);
            AutomationProperties.SetLiveSetting(Status, AutomationLiveSetting.Polite);
            title.SetResourceReference(TextBlock.FontFamilyProperty, "DisplayFont");
            title.TextWrapping = TextWrapping.Wrap;
            hint.Margin = new Thickness(0, 4, 0, 0);
            Status.Margin = new Thickness(0, 10, 0, 0);
            Status.Visibility = Visibility.Collapsed;
            for (int i = 0; i < NativeGuideStages.Length; i++)
                progress.Children.Add(new Border { Height = 4, CornerRadius = new CornerRadius(2), Margin = new Thickness(0, 0, 4, 0) });

            DockPanel.SetDock(Pause, Dock.Right);
            DockPanel.SetDock(StepsToggle, Dock.Right);
            top.Children.Add(Pause);
            top.Children.Add(StepsToggle);
            position.VerticalAlignment = VerticalAlignment.Center;
            top.Children.Add(position);
            StepsToggle.Click += (_, _) =>
            {
                bool open = steps.Visibility != Visibility.Visible;
                steps.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
                AutomationProperties.SetItemStatus(StepsToggle, open ? "Expanded" : "Collapsed");
            };
            for (int i = 0; i < NativeGuideStages.Length; i++)
            {
                int stage = NativeGuideStages[i];
                var item = GuideButton(GuideWords(stage).Title, "NativeSetupStep:" + stage, "GhostButton");
                item.HorizontalContentAlignment = HorizontalAlignment.Left;
                item.Click += (_, _) => { steps.Visibility = Visibility.Collapsed; JumpRequested?.Invoke(stage); };
                stepButtons.Add((item, stage));
                steps.Children.Add(item);
            }

            var heading = new DockPanel();
            DockPanel.SetDock(Start, Dock.Right);
            Start.Margin = new Thickness(16, 0, 0, 0);
            Start.VerticalAlignment = VerticalAlignment.Center;
            heading.Children.Add(Start);
            var words = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            words.Children.Add(title);
            words.Children.Add(hint);
            heading.Children.Add(words);

            var dot = new System.Windows.Shapes.Ellipse { Width = 8, Height = 8, Margin = new Thickness(0, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center };
            dot.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, "Ok");
            var stateRow = new DockPanel();
            DockPanel.SetDock(dot, Dock.Left);
            stateRow.Children.Add(dot);
            stateText.TextWrapping = TextWrapping.Wrap;
            stateRow.Children.Add(stateText);
            state.Child = stateRow;
            state.SetResourceReference(Border.BackgroundProperty, "Sunken");

            DockPanel.SetDock(Back, Dock.Left);
            DockPanel.SetDock(Next, Dock.Right);
            Back.TabIndex = 0; Next.TabIndex = 1;
            System.Windows.Input.KeyboardNavigation.SetTabNavigation(footer, System.Windows.Input.KeyboardNavigationMode.Local);
            footer.Children.Add(Back);
            footer.Children.Add(Next);

            foreach (var part in new UIElement[] { top, progress, heading, intro, Legend, steps, review, state, Status, footer }) Children.Add(part);
        }

        private static Button GuideButton(string label, string id, string style)
        {
            var button = new Button { Content = label };
            button.SetResourceReference(StyleProperty, style);
            AutomationProperties.SetAutomationId(button, id);
            AutomationProperties.SetName(button, label);
            return button;
        }

        internal void Show(AppSettings settings, int step, bool active, bool busy, bool completedNow = false, bool summary = false,
            (int Stage, bool Summary)? returnTo = null)
        {
            summary &= active;
            int count = NativeGuideStages.Length, last = count - 1;
            int index=GuideIndex(step);
            Visibility = settings.ReplayOnboardingCompleted && !active &&
                !completedNow && !settings.GuidedSetupStep.HasValue ? Visibility.Collapsed : Visibility.Visible;
            var shown = active ? Visibility.Visible : Visibility.Collapsed;
            top.Visibility = progress.Visibility = footer.Visibility = shown;
            Back.Visibility = Next.Visibility = Pause.Visibility = StepsToggle.Visibility = shown;
            if (!active) steps.Visibility = Visibility.Collapsed;
            Start.Visibility = active ? Visibility.Collapsed : Visibility.Visible;
            Start.IsEnabled = !busy;
            for (int i = 0; i < count; i++)
                ((Border)progress.Children[i]).SetResourceReference(Border.BackgroundProperty, i <= index ? "AccentFg" : "Press");
            foreach (var (button, stage) in stepButtons)
            {
                int at = GuideIndex(stage);
                button.Content = (at < index ? "✓  " : at == index ? "›  " : $"{at + 1}  ") + GuideWords(stage).Title;
                button.FontWeight = at == index ? FontWeights.SemiBold : FontWeights.Normal;
                button.IsEnabled = !busy;
            }
            string stepText = GuideText.Format("tour.position", index + 1, count);
            AutomationProperties.SetName(progress, stepText);
            position.Text = summary ? GuideText.Get("tour.setup.summary.position") : stepText;
            title.Text = completedNow ? GuideText.Get("tour.setup.complete.title") :
                summary ? GuideText.Get(settings.ReplayOnboardingCompleted ? "tour.setup.summary.reviewtitle" : "tour.setup.summary.title") :
                active ? GuideWords(step).Title : "Recording setup";
            title.FontSize = active || completedNow ? 20 : 15;
            hint.Text = completedNow ? GuideText.Get("tour.setup.complete.hint") :
                summary ? GuideText.Get("tour.setup.summary.why") :
                active ? GuideWords(step).Hint :
                settings.GuidedSetupStep.HasValue ? GuideText.Format("tour.setup.paused", index + 1, count) :
                "Optional: review recording sources, permissions and feedback at your own pace.";
            string? stored = active && !summary ? GuideState(settings, step) : null;
            stateText.Text = stored ?? "";
            state.Visibility = stored != null ? Visibility.Visible : Visibility.Collapsed;
            if (!active || summary) Legend.Visibility = Visibility.Collapsed;
            // A first run opens with the sentence; every run reads it again before finishing.
            bool firstRun = !settings.ReplayOnboardingCompleted && !settings.RecordingEnabled;
            bool opening = active && !summary && firstRun && index == 0;
            intro.Visibility = opening || summary ? Visibility.Visible : Visibility.Collapsed;
            welcome.Visibility = opening ? Visibility.Visible : Visibility.Collapsed;
            consent.Visibility = firstRun ? Visibility.Visible : Visibility.Collapsed;
            if (intro.Visibility == Visibility.Visible) ShowSentence(settings, busy);
            Start.Content = completedNow ? "Done" : settings.GuidedSetupStep.HasValue ? "Resume setup" : "Guided setup";
            AutomationProperties.SetName(Start, (string)Start.Content);
            Back.IsEnabled = !busy && (index > 0 || summary);
            Next.IsEnabled = Pause.IsEnabled = !busy;
            Next.Content = summary ? settings.ReplayOnboardingCompleted ? "Finish review" : "Enable recording and finish"
                : returnTo?.Summary ?? index == last ? GuideText.Get("tour.setup.summary.next")
                : GuideText.Format("tour.next", GuideWords(returnTo?.Stage ?? NativeGuideStages[index + 1]).Title);
            AutomationProperties.SetName(Next, (string)Next.Content);
            review.Visibility = summary ? Visibility.Visible : Visibility.Collapsed;
            if (review.Visibility != Visibility.Visible) return;
            var values = Review(settings);
            // Keep the review controls stable when a preference changes or validation starts.
            for (int i = 0; i < values.Length; i++)
            {
                var (label, value) = values[i];
                if (i < reviewValues.Count)
                {
                    if (reviewValues[i].Text != value) reviewValues[i].ToolTip = reviewValues[i].Text = value;
                    continue;
                }
                var words = new StackPanel();
                words.Children.Add(Text(label, "Fg2", 12, FontWeights.Normal));
                var valueText = Text(value, "Fg1", null, FontWeights.SemiBold);
                valueText.TextTrimming = TextTrimming.CharacterEllipsis;
                valueText.ToolTip = value;
                reviewValues.Add(valueText);
                words.Children.Add(valueText);
                var tile = new Border { Child = words, Padding = new Thickness(12, 8, 12, 8), CornerRadius = new CornerRadius(10), BorderThickness = new Thickness(1) };
                tile.SetResourceReference(Border.BackgroundProperty, "Panel");
                tile.SetResourceReference(Border.BorderBrushProperty, "Line2");
                review.Children.Add(tile);
            }
        }

        private void ShowSentence(AppSettings settings, bool busy)
        {
            var (template, tokens) = Sentence(settings);
            string shown = template + "\n" + string.Join("\n", tokens.Select(t => t.Text + "\n" + t.ToolTip));
            // Links are rebuilt only when a choice changed, so keyboard focus survives a refresh.
            if (shown != sentenceShown)
            {
                sentenceShown = shown;
                sentenceLinks.Clear();
                FillSentence(sentence, template, tokens, SentenceLink);
            }
            foreach (var link in sentenceLinks) link.IsEnabled = !busy;
        }

        private Button SentenceLink((int Stage, string Text, string? ToolTip) token)
        {
            var link = SentenceChip(token.Text, token.ToolTip);
            AutomationProperties.SetAutomationId(link, "NativeSetupToken:" + token.Stage);
            AutomationProperties.SetHelpText(link, SettingsLayoutText.Format("setup.token.help", GuideWords(token.Stage).Title));
            link.Click += (_, _) => EditRequested?.Invoke(token.Stage);
            sentenceLinks.Add(link);
            return link;
        }

        /// <summary>The setup sentence and the step behind each placeholder. Reads stored choices only.</summary>
        internal static (string Template, (int Stage, string Text, string? ToolTip)[] Tokens) Sentence(AppSettings settings)
        {
            var key = RecordingHotkeys.Read(settings, RecordingCommand.SaveClip);
            string folder = Path.GetFileName(Path.TrimEndingDirectorySeparator(settings.ClipsFolder));
            string audio = settings.AppAudio.Enabled ? "apps" : EndpointAudio.Plan(settings) switch
            {
                { Count: 0 } => "none",
                { } => "devices",
                _ => settings.RecordMic && settings.MicDeviceIds.Count > 0 ? "desktopmic" : "desktop",
            };
            return (SettingsLayoutText.Get(key.IsEmpty ? "setup.sentence.noshortcut" : "setup.sentence"),
            [
                (0, RecordingPresets.DurationLabel(settings.BufferSeconds), null),
                (5, SettingsLayoutText.Get("setup.token.sources"), null),
                (3, SettingsLayoutText.Get("setup.audio." + audio), null),
                (2, key.IsEmpty ? SettingsLayoutText.Get("setup.token.noshortcut") : key.ToString(), null),
                (8, folder.Length > 0 ? folder : settings.ClipsFolder, settings.ClipsFolder),
            ]);
        }

        // Stored choices only. Displays and encoder are checked by the real completion request.
        internal static (string Label, string Value)[] Review(AppSettings settings) =>
        [
            ("Save location", settings.ClipsFolder),
            ("Save shortcut", RecordingHotkeys.Read(settings, RecordingCommand.SaveClip) is { IsEmpty: false } key ? key.ToString() : "Not assigned"),
            ("Clip length", RecordingPresets.DurationLabel(settings.BufferSeconds)),
            ("Picture", PictureLabel(settings)),
            ("Frame rate", settings.RecordFps + " fps"),
            ("Detail", RecordingPresets.Label(settings.RecordQuality)),
            (GuideText.Get("tour.setup.audio.label"), settings.AppAudio.Enabled ? DescribeAppAudio(settings.AppAudio) : EndpointAudio.Plan(settings) switch
            {
                { Count: 0 } => GuideText.Get("tour.setup.audio.none"),
                { } tracks => GuideText.Format("tour.setup.audio.tracks", tracks.Count),
                _ => GuideText.Get(settings.RecordMic && settings.MicDeviceIds.Count > 0
                    ? "tour.setup.audio.desktopmic" : "tour.setup.audio.desktop")
            }),
        ];
    }

    private void BuildRecordingFolder(GroupUi group, AppSettings settings)
    {
        var host = App.Host!;
        bool Admitted() => NativeWindow.LiveRecorderAllowed && ReferenceEquals(App.Host, host) &&
            IsLoaded && IsVisible && Window.GetWindow(this) is NativeWindow;
        var keep = new System.Windows.Controls.CheckBox { Content="Keep previous folder in Gallery when changing location",
            IsChecked=true, Margin=new Thickness(0,4,0,8) };
        AutomationProperties.SetAutomationId(keep,"KeepPreviousRecordingFolder");
        var sources = new StackPanel { Margin=new Thickness(0,8,0,0) };
        var sourceStatus=RecordingStatus("RetainedRecordingFolderResult");
        var wrapper=new StackPanel();
        var diskWarning=Note("This destination is backed by hard disks. Saving and combining clips may take longer, especially during other disk activity.");
        AutomationProperties.SetAutomationId(diskWarning,"RecordingDestinationHddWarning");
        diskWarning.SetResourceReference(TextBlock.ForegroundProperty,"Warn");
        diskWarning.Visibility=Visibility.Collapsed;
        CancellationTokenSource? diskProbe=null;
        async Task RefreshDiskWarningAsync()
        {
            diskProbe?.Cancel();
            var probe=new CancellationTokenSource();diskProbe=probe;
            diskWarning.Visibility=Visibility.Collapsed;
            string destination=settings.ClipsFolder;
            try
            {
                bool confirmed=await Recorder.Instance.IsRecordingDestinationHddAsync(destination,probe.Token);
                if(ReferenceEquals(diskProbe,probe)&&!probe.IsCancellationRequested&&wrapper.IsLoaded&&Admitted()&&
                    Muninn.Library.SavedRecordingFolders.Paths.Equals(destination,settings.ClipsFolder))
                    diskWarning.Visibility=confirmed?Visibility.Visible:Visibility.Collapsed;
            }
            catch(OperationCanceledException){}
            finally{if(ReferenceEquals(diskProbe,probe))diskProbe=null;probe.Dispose();}
        }
        wrapper.Loaded+=async(_,_)=>await RefreshDiskWarningAsync();
        wrapper.Unloaded+=(_,_)=>diskProbe?.Cancel();
        bool sourceBusy=false,keepConfirmed=true;
        void RefreshSources()
        {
            sources.Children.Clear();
            var roots=Muninn.Library.SavedRecordingFolders.Additional(settings);
            sources.Children.Add(Note(roots.Length==0?"No additional Gallery folders.":"Additional Gallery folders"));
            foreach(var source in roots)
            {
                var item=new DockPanel { Margin=new Thickness(0,4,0,4), LastChildFill=true };
                var remove=ActionButton("Remove from Gallery","RemoveRecordingFolder:"+source);
                DockPanel.SetDock(remove,Dock.Right);item.Children.Add(remove);
                var pathLabel=Note(source);pathLabel.TextWrapping=TextWrapping.Wrap;item.Children.Add(pathLabel);
                remove.Click+=async(_,_)=>{
                    if(sourceBusy||!Admitted()||!sources.IsEnabled||Window.GetWindow(this) is not NativeWindow owner)return;
                    sourceBusy=true;wrapper.IsEnabled=false;
                    var expected=settings.ClipsFolder;
                    try
                    {
                        if(!await owner.ConfirmOperationOverlayAsync("Remove Gallery folder?",
                            $"Stop showing recordings from this folder:\n{source}\n\nFiles remain on disk. Nothing is deleted.",
                            "Remove from Gallery",warning:false,confirmId:"ConfirmRemoveRecordingFolder"))return;
                        if(!Admitted())return;
                        bool accepted=await host.RequestRemoveRecordingSourceAsync(expected,source);
                        sourceStatus.Text=accepted?"Folder removed from Gallery. Media was not deleted.":"Folder removal not confirmed.";
                        sourceStatus.SetResourceReference(TextBlock.ForegroundProperty,accepted?"Ok":"Err");
                        if(accepted){RefreshSources();owner.RequestRecorderLibraryRefresh();}
                    }
                    catch(Exception ex)
                    {
                        Log.Failure(DiagnosticCategory.Settings,"Additional Gallery folder removal failed",ex);
                        sourceStatus.Text="Could not remove the Gallery folder.";
                        sourceStatus.SetResourceReference(TextBlock.ForegroundProperty,"Err");
                    }
                    finally{sourceBusy=false;wrapper.IsEnabled=true;}
                };
                sources.Children.Add(item);
            }
        }
        var panel = CreateRecordingFolderControls(()=>Admitted()&&!sourceBusy, () => settings.ClipsFolder,
            original => Admitted() && Window.GetWindow(this) is NativeWindow pickerOwner
                ? ChooseRecordingFolderAsync(pickerOwner, original)
                : Task.FromResult<string?>(null),
            async folder =>
            {
                bool requestedKeep=keep.IsChecked==true;
                bool invalidPrevious=requestedKeep&&!Muninn.Library.SavedRecordingFolders.CanRetainPrevious(settings);
                keepConfirmed=requestedKeep&&!invalidPrevious;
                return Admitted() && Window.GetWindow(this) is NativeWindow window &&
                    await window.ConfirmOperationOverlayAsync("Change recordings location?",
                        $"New clips will use this folder:\n{folder}\n\nExisting recordings stay in place. "+
                        (invalidPrevious?"The previous folder is not a safe Gallery source and cannot be retained. Your media remains on disk.":keepConfirmed?"The previous folder remains a Gallery source.":"The previous folder will no longer appear in Gallery."),
                        keepConfirmed?"Change and keep old folder":"Change without old folder", warning:true,confirmId:"ConfirmRecordingFolderChange");
            },
            (expected,folder)=>host.RequestRecordingFolderAsync(expected,folder,keepConfirmed),
            () => {RefreshSources();_=RefreshDiskWarningAsync();if (Admitted() && Window.GetWindow(this) is NativeWindow window) window.RequestRecorderLibraryRefresh();},
            busy=>{keep.IsEnabled=!busy;sources.IsEnabled=!busy;});
        wrapper.Children.Add(keep);wrapper.Children.Add(panel);wrapper.Children.Add(diskWarning);wrapper.Children.Add(sources);wrapper.Children.Add(sourceStatus);
        RefreshSources();
        Row(group, "Clips", "Choose a local writable recording destination. Existing media is never moved.", wrapper);
    }

    // Use the native Explorer folder picker owned by Muninn. Yield before opening
    // the modal so the pending control state is painted; validation remains off
    // the dispatcher. Test delegates never open a physical dialog.
    internal async Task<string?> ChooseRecordingFolderAsync(NativeWindow window, string initial,
        Func<string,string?>? chooseNative = null)
    {
        if(chooseNative==null)
        {
            if(!window.IsLoaded||!window.IsVisible)return null;
            await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.Background);
            if(!window.IsLoaded||!window.IsVisible)return null;
            var picker=new Microsoft.Win32.OpenFolderDialog
            {
                Title="Choose recordings folder",
                Multiselect=false
            };
            if(Directory.Exists(initial))picker.InitialDirectory=initial;
            chooseNative=_=>picker.ShowDialog(window)==true?picker.FolderName:null;
        }
        var chosen=chooseNative(initial);
        if(string.IsNullOrWhiteSpace(chosen))return null;
        return (await Task.Run(()=>InspectRecordingFolder(chosen,true))).Path;
    }

    internal sealed record RecordingFolderListing(string Path, string[] Children, bool Truncated);

    internal static RecordingFolderListing InspectRecordingFolder(string requested, bool selectFolder)
    {
        string path = Muninn.Discovery.CatalogPaths.LocalPath(requested.Trim()) ??
            throw new ArgumentException("Choose a local absolute path.");
        if (new DriveInfo(Path.GetPathRoot(path)!).DriveType != DriveType.Fixed)
            throw new ArgumentException("Choose a fixed local drive.");
        bool root = Muninn.Library.SavedRecordingFolders.Paths.Equals(path, Path.GetPathRoot(path));
        if (selectFolder || !root) path = Muninn.Library.LibraryFiles.RootPath(path);
        if (Muninn.Library.LibraryFiles.InspectPath(path, directory: true) != Muninn.Library.ClipAvailability.Available)
            throw new ArgumentException("Folder unavailable.");
        if (selectFolder) return new(path, [], false);
        var options = new EnumerationOptions { RecurseSubdirectories = false, IgnoreInaccessible = true,
            AttributesToSkip = FileAttributes.Hidden | FileAttributes.System | FileAttributes.ReparsePoint | FileAttributes.Offline };
        var children = Directory.EnumerateDirectories(path, "*", options).Take(257).ToArray();
        var eligible = new List<string>();
        foreach (var child in children.Take(256))
        {
            try
            {
                string safe = Muninn.Library.LibraryFiles.RootPath(child);
                if (Muninn.Library.LibraryFiles.InspectPath(safe, directory: true) == Muninn.Library.ClipAvailability.Available)
                    eligible.Add(safe);
            }
            catch (ArgumentException) { }
        }
        return new(path, eligible.Order(StringComparer.OrdinalIgnoreCase).ToArray(), children.Length > 256);
    }

    // The same controls run with the admitted host or disposable test delegates.
    internal FrameworkElement CreateRecordingFolderControls(Func<bool> admitted, Func<string> readFolder,
        Func<string, Task<string?>> pickFolder, Func<string, Task<bool>> confirm, Func<string, string, Task<bool>> save,
        Action refreshLibrary, Action<bool>? onBusy = null)
    {
        var panel = new StackPanel { MinWidth = 240 };
        var location = Note(readFolder());
        AutomationProperties.SetAutomationId(location, "RecordingFolderLocation");
        var status = RecordingStatus("RecordingFolderResult");
        var choose = ActionButton("Choose recordings folder", "ChooseRecordingFolder");
        panel.Children.Add(location); panel.Children.Add(choose); panel.Children.Add(status);
        bool busy = false;
        choose.Click += async (_, _) =>
        {
            if (busy || !admitted()) return;
            busy = true;
            choose.IsEnabled = false;
            onBusy?.Invoke(true);
            status.Text = "Choosing folder...";
            status.SetResourceReference(TextBlock.ForegroundProperty,"Fg2");
            try
            {
                var original = readFolder();
                bool StillCurrent()
                {
                    if (!admitted()) return false;
                    var current = readFolder();
                    location.Text = current;
                    if (Muninn.Library.SavedRecordingFolders.Paths.Equals(original, current)) return true;
                    status.Text = "The recording destination changed. Choose a folder again.";
                    return false;
                }
                var selected = await pickFolder(original);
                if (string.IsNullOrWhiteSpace(selected)) { status.Text=""; return; }
                if (!StillCurrent()) return;
                if (Muninn.Library.SavedRecordingFolders.Paths.Equals(original, selected)) { status.Text="Already using this folder."; return; }
                status.Text="Awaiting confirmation...";
                if (!await confirm(selected)) { status.Text="Change cancelled."; return; }
                if (!StillCurrent()) return;
                status.Text="Saving recording destination...";
                var accepted = await save(original, selected);
                location.Text = readFolder();
                status.SetResourceReference(TextBlock.ForegroundProperty,accepted?"Ok":"Err");
                status.Text = accepted ? "Recording destination saved. Reconciling library sources now." : "Change not confirmed. See the current destination above.";
                if (accepted && admitted()) refreshLibrary();
            }
            catch (Exception ex)
            {
                Log.Failure(DiagnosticCategory.Settings, "Recording destination change failed", ex);
                if (admitted()) location.Text = readFolder();
                status.SetResourceReference(TextBlock.ForegroundProperty,"Err");
                status.Text = "Could not verify the recording destination change.";
            }
            finally
            {
                busy = false;
                choose.IsEnabled = true;
                onBusy?.Invoke(false);
            }
        };
        return panel;
    }
}
