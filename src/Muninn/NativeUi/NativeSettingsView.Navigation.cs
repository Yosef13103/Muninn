using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Threading;
using Button = System.Windows.Controls.Button;
using Control = System.Windows.Controls.Control;
using HorizontalAlignment = System.Windows.HorizontalAlignment;
using Orientation = System.Windows.Controls.Orientation;
using Panel = System.Windows.Controls.Panel;
using TextBoxBase = System.Windows.Controls.Primitives.TextBoxBase;

namespace Muninn.NativeUi;

/// <summary>Outcome of a request to show one setting.</summary>
internal enum SettingNavigationResult
{
    /// <summary>The setting is on screen and an enabled control in it has keyboard focus. Nothing was invoked.</summary>
    Focused,
    /// <summary>The setting is known but has no usable control here (not in this version or mode, or read-only).</summary>
    Unavailable,
    /// <summary>The ID is not a stable setting ID.</summary>
    Unknown,
    /// <summary>The window could not show Settings now (modal, transition, library change) or a newer request won.</summary>
    Busy,
}

/// <summary>
/// Searchable Settings: everyday-word search over stable setting targets, ranked jump results, and
/// <see cref="OpenSetting"/>, which reveals a setting (opening its Advanced area when needed), waits for layout and
/// focuses an actual enabled control without invoking it. Search never changes a setting.
/// </summary>
internal sealed partial class NativeSettingsView
{
    /// <param name="Id">Stable navigation ID shared with other workstreams. Never persisted, never shown, never translated.</param>
    /// <param name="Category">Section key the setting lives in.</param>
    /// <param name="RowLabels">Row labels as built by this view (live first, then preview/legacy variants).</param>
    /// <param name="PreferredControls">Automation IDs to focus first, in order; otherwise the first enabled control.</param>
    private sealed record SettingTarget(string Id, string Category, string[] RowLabels, string[] PreferredControls)
    {
        private string Key(string part) => "settings.target." + Id.Replace("-", "", StringComparison.Ordinal) + "." + part;
        public string Label => SettingsSearchText.Get(Key("label"));
        public string Hint => SettingsSearchText.Get(Key("hint"));
        public string[] Aliases => SettingsSearchText.List(Key("aliases"));
    }

    // Order breaks ties between equally good matches ("lag": preset, then frame rate, then encoder;
    // "invalid argument": encoder before logs).
    private static readonly SettingTarget[] Targets =
    [
        new("recording.replay", "recording", ["Clip length"], ["CliplengthSlider"]),
        new("recording.overlaps", "recording", ["Overlapping saves"], []),
        new("recording.quality.preset", "quality", ["Recommended recording quality"], []),
        new("recording.frame-rate", "quality", ["Frame rate"], []),
        new("recording.encoder", "quality", ["Encoder and hardware check", "Encoder"], ["RecordingEncoder"]),
        new("recording.audio", "audio", ["Audio routing"], ["AudioRoutingMode"]),
        new("recording.capture.methods", "capture", ["Game capture"], ["AutomaticGameCaptureSource"]),
        new("recording.capture.displays", "capture", ["Allowed displays"], []),
        new("recording.capture.border", "recording", ["Discord clips"], ["OpenDiscordRecordingSettings"]),
        new("recording.hotkeys.save", "hotkeys", ["Save clip"], ["HotkeyAssign:SaveClip"]),
        new("recording.hotkeys.record", "hotkeys", ["Start or stop recording"], ["HotkeyAssign:ToggleRecording"]),
        new("library.clips-folder", "storage", ["Clips"], []),
        new("library.replay-staging", "storage", ["Replay staging folder"], []),
        new("diagnostics.logs", "diagnostics",
            ["Diagnostic events category errors only search copy export", "Detailed logging", "Log folder", "Diagnostic bundle"],
            ["DiagnosticSearch"]),
        new("general.updates", "general", ["Updates"], []),
        new("appearance.theme", "appearance", ["Theme"], []),
        new("appearance.scale", "appearance", ["Interface scale"], []),
    ];

    private const int MaxJumpResults = 6;

    internal static IReadOnlyList<string> SettingIds => Targets.Select(t => t.Id).ToArray();

    internal static bool IsKnownSetting(string id) => Targets.Any(t => t.Id == id);

    /// <summary>Ranked stable IDs for a query: exact name, exact synonym, all words, then word prefixes. Pure; no UI.</summary>
    internal static IReadOnlyList<string> FindSettingIds(string text) => Rank(text).Select(t => t.Id).ToArray();

    private static string NormalizeSearch(string value) =>
        string.Join(' ', new string(value.Select(c => char.IsLetterOrDigit(c) ? char.ToLower(c, CultureInfo.InvariantCulture) : ' ').ToArray())
            .Split(' ', StringSplitOptions.RemoveEmptyEntries));

    private sealed class SearchTerm
    {
        internal readonly string Text;
        private readonly string[] parts;

        internal SearchTerm(string text)
        {
            Text = NormalizeSearch(text);
            parts = Text.Split(' ');
        }

        internal bool Matches(string[] words, bool prefix = false)
        {
            foreach (var word in words)
                if (prefix ? !HasPrefix(word) : !parts.AsSpan().Contains(word))
                    return false;
            return true;
        }

        private bool HasPrefix(string word)
        {
            if (word.Length < 3) return false;
            foreach (var part in parts)
                if (part.StartsWith(word, StringComparison.Ordinal)) return true;
            return false;
        }
    }

    private sealed class SearchEntry(SettingTarget target)
    {
        internal SettingTarget Target { get; } = target;
        internal SearchTerm Label { get; } = new(target.Label);
        internal SearchTerm[] Aliases { get; } = target.Aliases.Select(a => new SearchTerm(a)).ToArray();
    }

    // One immutable snapshot for the current language. Never retain queries, live controls or availability.
    private sealed class SearchIndex(string language)
    {
        internal string Language { get; } = language;
        internal HashSet<string> StopWords { get; } = SettingsSearchText.List("settings.search.stopwords")
            .Select(NormalizeSearch).ToHashSet(StringComparer.Ordinal);
        internal SearchEntry[] Entries { get; } = Targets.Select(t => new SearchEntry(t)).ToArray();
    }

    private static volatile SearchIndex? searchIndex;

    private static IReadOnlyList<SettingTarget> Rank(string text)
    {
        var query = NormalizeSearch(text);
        if (query.Length == 0)
            return [];
        var language = (UiText.Culture ?? CultureInfo.CurrentUICulture).Name;
        var index = searchIndex;
        if (index?.Language != language)
        {
            index = new SearchIndex(language);
            searchIndex = index;
        }
        // Complete words prevent "mic" matching the middle of an unrelated word; stop words only matter mixed with others.
        var words = query.Split(' ').Where(w => !index.StopWords.Contains(w)).ToArray();
        var scored = index.Entries.Select((entry, order) => (entry.Target, order, score: Score(entry, query, words)))
            .Where(m => m.score is not null).OrderBy(m => m.score).ThenBy(m => m.order).ToArray();
        if (scored.Length == 0)
            return [];
        // An exact name or synonym hides loose word-prefix guesses.
        int cutoff = scored[0].score <= 1 ? 2 : int.MaxValue;
        return scored.Where(m => m.score <= cutoff).Take(MaxJumpResults).Select(m => m.Target).ToArray();
    }

    private static int? Score(SearchEntry entry, string query, string[] words)
    {
        if (query == entry.Label.Text) return 0;
        foreach (var alias in entry.Aliases)
            if (query == alias.Text) return 1;
        if (words.Length == 0) return null;
        if (entry.Label.Matches(words)) return 2;
        foreach (var alias in entry.Aliases)
            if (alias.Matches(words)) return 3;
        if (entry.Label.Matches(words, prefix: true)) return 4;
        foreach (var alias in entry.Aliases)
            if (alias.Matches(words, prefix: true)) return 4;
        return null;
    }

    // ---------------------------------------------------------------- live view

    private readonly Border settingJumpCard = new() { Margin = new Thickness(0, 14, 0, 4), Padding = new Thickness(8, 8, 8, 8), Visibility = Visibility.Collapsed };
    private readonly StackPanel settingJumps = new();
    private readonly HashSet<ToggleButton> searchExpansions = new();
    private readonly List<(SettingTarget Target, Button Button)> jumpButtons = new();
    private string jumpQuery = "";
    private int unavailableMatches;
    // Where a jump came from, so the person can return to the same ranked results without retyping.
    private readonly Border settingReturnBar = new() { Margin = new Thickness(0, 14, 0, 0), Padding = new Thickness(12, 6, 6, 6), Visibility = Visibility.Collapsed };
    private readonly TextBlock settingReturnText = new() { VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly Button settingReturnButton = new();
    private (string Query, string TargetId)? settingReturn;
    private bool settingJumpActive;
    private CancellationTokenSource? pendingSettingJump;

    private sealed record SettingLocation(SectionUi? Section, GroupUi? Group, RowUi? Row, string? Reason)
    {
        public bool Usable => Row != null && Reason == null;
    }

    private void InitializeSettingSearch(Panel page)
    {
        settingJumpCard.Child = settingJumps;
        settingJumpCard.CornerRadius = new CornerRadius(12);
        settingJumpCard.BorderThickness = new Thickness(1);
        settingJumpCard.SetResourceReference(Border.BackgroundProperty, "Raised");
        settingJumpCard.SetResourceReference(Border.BorderBrushProperty, "Line");
        AutomationProperties.SetAutomationId(settingJumpCard, "SettingsJumpResults");
        // Arrow keys move between results; Tab leaves the list.
        KeyboardNavigation.SetDirectionalNavigation(settingJumps, KeyboardNavigationMode.Contained);
        page.Children.Add(settingJumpCard);
        InitializeSettingReturn(page);

        AutomationProperties.SetHelpText(search, SettingsSearchText.Get("settings.search.help"));
        search.PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter && Keyboard.Modifiers == ModifierKeys.None && jumpButtons.Count > 0)
            {
                e.Handled = true;
                _ = OpenSetting(jumpButtons[0].Target.Id);
            }
            else if (e.Key == Key.Down && Keyboard.Modifiers == ModifierKeys.None && jumpButtons.Count > 0)
            {
                e.Handled = true;
                jumpButtons[0].Button.Focus();
            }
        };
        PreviewKeyDown += (_, e) =>
        {
            if (!e.Handled && settingReturn != null && !CapturingShortcut() &&
                (e.Key == Key.System ? e.SystemKey : e.Key) == Key.Left && Keyboard.Modifiers == ModifierKeys.Alt)
            {
                e.Handled = true;
                ReturnToSearchResults();
                return;
            }
            if (e.Handled || e.Key != Key.F || Keyboard.Modifiers != ModifierKeys.Control || CapturingShortcut())
                return;
            e.Handled = true;
            FocusSearch();
        };
        // "/" is matched as typed text, so it works on every keyboard layout; never inside a text field.
        PreviewTextInput += (_, e) =>
        {
            if (e.Text != "/" || CapturingShortcut() || Keyboard.FocusedElement is TextBoxBase)
                return;
            e.Handled = true;
            FocusSearch();
        };
    }

    // A focused shortcut button that is listening for keys owns every key press.
    private static bool CapturingShortcut() => Keyboard.FocusedElement is Button { Tag: "NativeHotkeyCapture" };

    private void FocusSearch()
    {
        if (narrow && drawerOpen) SetDrawer(false);
        search.Focus();
        search.SelectAll();
    }

    private SettingLocation Locate(SettingTarget target)
    {
        var section = sections.FirstOrDefault(s => s.Key == target.Category);
        if (section == null)
            return new(null, null, null, SettingsSearchText.Get("settings.search.unavailable.missing"));
        foreach (var label in target.RowLabels)
        foreach (var group in section.Groups)
        {
            var row = group.Rows.FirstOrDefault(r => r.Label == label);
            if (row == null)
                continue;
            if (row.Available?.Invoke() == false)
                return new(section, group, null, SettingsSearchText.Get("settings.search.unavailable.missing"));
            return new(section, group, row, UnavailableReason(row));
        }
        return new(section, null, null, SettingsSearchText.Get("settings.search.unavailable.missing"));
    }

    // Logical tree, so collapsed Advanced areas are classified the same as expanded ones.
    private static IEnumerable<FrameworkElement> Elements(DependencyObject parent)
    {
        foreach (var child in LogicalTreeHelper.GetChildren(parent).OfType<FrameworkElement>())
        {
            if (child.Visibility != Visibility.Visible)
                continue;
            yield return child;
            foreach (var nested in Elements(child))
                yield return nested;
        }
    }

    private static IEnumerable<Control> Interactive(RowUi row) =>
        Elements(row.Root).OfType<Control>().Where(c => c is not NativeSettingsInfoButton && c.IsEnabled && c.Focusable && KeyboardNavigation.GetIsTabStop(c));

    private static string? UnavailableReason(RowUi row)
    {
        if (Interactive(row).Any())
            return null;
        var marked = Elements(row.Root).FirstOrDefault(e => AutomationProperties.GetAutomationId(e).StartsWith("SettingsUnavailable:", StringComparison.Ordinal));
        var reason = marked == null ? "" : AutomationProperties.GetHelpText(marked);
        return reason.Length > 0 ? reason : SettingsSearchText.Get("settings.search.unavailable.disabled");
    }

    private void ResetSearchExpansions()
    {
        foreach (var expansion in searchExpansions)
            expansion.IsChecked = false;
        searchExpansions.Clear();
    }

    /// <summary>Rebuilds the ranked results for a new query and returns the rows they point at, so the filter shows them too.</summary>
    private HashSet<RowUi> BuildSettingJumps(string query)
    {
        var rows = new HashSet<RowUi>();
        var located = Rank(query).Select(target => (target, at: Locate(target))).ToArray();
        foreach (var (_, at) in located)
            if (at.Row != null) rows.Add(at.Row);
        if (query == jumpQuery)
            return rows;
        jumpQuery = query;
        settingJumps.Children.Clear();
        jumpButtons.Clear();
        var usable = located.Where(m => m.at.Usable).ToArray();
        var blocked = located.Where(m => !m.at.Usable).ToArray();
        unavailableMatches = blocked.Length;
        settingJumpCard.Visibility = located.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        if (usable.Length > 0)
            settingJumps.Children.Add(JumpHeading(SettingsSearchText.Get("settings.search.matches.heading")));
        foreach (var (target, at) in usable)
        {
            var button = JumpButton(target, at, jumpButtons.Count == 0);
            jumpButtons.Add((target, button));
            settingJumps.Children.Add(button);
        }
        if (blocked.Length > 0)
            settingJumps.Children.Add(JumpHeading(SettingsSearchText.Get("settings.search.unavailable.heading")));
        foreach (var (target, at) in blocked)
        {
            var line = SubText(SettingsSearchText.Format("settings.search.unavailable.item", target.Label, at.Reason));
            line.Margin = new Thickness(10, 4, 10, 6);
            AutomationProperties.SetAutomationId(line, "SettingsJumpUnavailable:" + target.Id);
            settingJumps.Children.Add(line);
        }
        return rows;
    }

    private TextBlock JumpHeading(string title)
    {
        var heading = Text(title, "Fg2", 12, FontWeights.SemiBold);
        heading.Margin = new Thickness(10, settingJumps.Children.Count == 0 ? 2 : 10, 10, 4);
        AutomationProperties.SetHeadingLevel(heading, AutomationHeadingLevel.Level2);
        return heading;
    }

    private Button JumpButton(SettingTarget target, SettingLocation at, bool top)
    {
        var path = SettingsSearchText.Format("settings.search.path", at.Section!.Title, at.Group!.Label);
        bool advanced = at.Group.Expansion != null;
        var words = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        // Inherits the button foreground so hover, press and high-contrast colours apply.
        words.Children.Add(new TextBlock { Text = target.Label, TextWrapping = TextWrapping.Wrap, FontWeight = FontWeights.SemiBold });
        words.Children.Add(SubText(path));
        words.Children.Add(SubText(target.Hint));
        var tags = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(12, 2, 0, 0) };
        if (advanced) tags.Children.Add(Chip(SettingsSearchText.Get("settings.search.chip.advanced")));
        if (top) tags.Children.Add(Chip(SettingsSearchText.Get("settings.search.chip.top")));
        var content = new DockPanel();
        DockPanel.SetDock(tags, Dock.Right);
        content.Children.Add(tags);
        content.Children.Add(words);

        var button = new Button { Content = content, Margin = new Thickness(0, 1, 0, 1) };
        button.SetResourceReference(StyleProperty, "SidebarButton");
        // Wrapped text at 200% must grow the row; 44 px keeps the target comfortable at 100%.
        button.Height = double.NaN;
        button.MinHeight = 44;
        button.Padding = new Thickness(10, 6, 10, 6);
        button.HorizontalContentAlignment = HorizontalAlignment.Stretch;
        AutomationProperties.SetAutomationId(button, "SettingsJump:" + target.Id);
        AutomationProperties.SetName(button, advanced
            ? SettingsSearchText.Format("settings.search.result.advanced.name", target.Label, path)
            : SettingsSearchText.Format("settings.search.result.name", target.Label, path));
        AutomationProperties.SetHelpText(button, target.Hint);
        button.Click += (_, _) => _ = OpenSetting(target.Id);
        button.PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Up && Keyboard.Modifiers == ModifierKeys.None && jumpButtons.Count > 0 && ReferenceEquals(jumpButtons[0].Button, button))
            {
                e.Handled = true;
                search.Focus();
            }
        };
        return button;
    }

    private static Border Chip(string text)
    {
        var words = Text(text, "Fg2", 11, FontWeights.SemiBold);
        var chip = new Border { CornerRadius = new CornerRadius(8), Padding = new Thickness(7, 1, 7, 2), Margin = new Thickness(6, 0, 0, 0), Child = words, BorderThickness = new Thickness(1) };
        chip.SetResourceReference(Border.BackgroundProperty, "Panel");
        chip.SetResourceReference(Border.BorderBrushProperty, "Line");
        return chip;
    }

    /// <summary>
    /// Shows one setting by stable ID: selects its category (leaving search), opens its Advanced area if needed, waits for
    /// layout, scrolls it into view with room for the focus ring, then focuses an actual enabled control. Never clicks,
    /// toggles or starts listening; settings are unchanged. A newer request, a new search or leaving Settings cancels it.
    /// </summary>
    internal async Task<SettingNavigationResult> OpenSetting(string id)
    {
        var target = Targets.FirstOrDefault(t => t.Id == id);
        if (target == null)
            return SettingNavigationResult.Unknown;
        var at = Locate(target);
        if (at.Section == null)
        {
            ShowUnavailable(target, at.Reason);
            return SettingNavigationResult.Unavailable;
        }
        if (!IsLoaded)
            return SettingNavigationResult.Busy;

        pendingSettingJump?.Cancel();
        using var request = new CancellationTokenSource();
        pendingSettingJump = request;
        // The query that produced this result, kept so the person can come back to it.
        string origin = search.Text.Trim();
        try
        {
            settingJumpActive = true;
            try { SelectFromShell(at.Section.Key); }
            finally { settingJumpActive = false; }
            if (at.Group?.Expansion is { } expansion)
                expansion.IsChecked = true;
            // Selecting a category and opening Advanced invalidate layout; focus only after it settles.
            await Dispatcher.InvokeAsync(static () => { }, DispatcherPriority.Loaded);
            if (request.IsCancellationRequested || !IsVisible || selected != at.Section.Key || search.Text.Length != 0)
                return SettingNavigationResult.Busy;

            var row = at.Row;
            if (row == null)
            {
                at.Section.Heading.BringIntoView();
                ShowUnavailable(target, at.Reason);
                return SettingNavigationResult.Unavailable;
            }
            var controls = Interactive(row).Where(c => c.IsVisible).ToArray();

            var ordered = target.PreferredControls
                .SelectMany(preferred => controls.Where(c => AutomationProperties.GetAutomationId(c) == preferred))
                .Concat(controls).Distinct();
            if (target.Id == "recording.audio")
                ordered = ordered.OrderByDescending(c => c is System.Windows.Controls.RadioButton { IsChecked: true }
                    && AutomationProperties.GetAutomationId(c).StartsWith("AudioRouteChoice:", StringComparison.Ordinal));
            foreach (var control in ordered)
            {
                if (ReferenceEquals(Keyboard.Focus(control), control))
                {
                    ClearUnavailable();
                    if (origin.Length > 0) ShowSettingReturn(origin, target.Id);
                    // Focus queues its own scroll to the control edge. Reveal the ring last.
                    RevealWithRing(control);
                    await Dispatcher.InvokeAsync(static () => { }, DispatcherPriority.Loaded);
                    if (request.IsCancellationRequested || !control.IsKeyboardFocused)
                        return SettingNavigationResult.Busy;
                    return SettingNavigationResult.Focused;
                }
            }
            RevealWithRing(row.Root);
            ShowUnavailable(target, at.Reason ?? SettingsSearchText.Get("settings.search.unavailable.disabled"));
            return SettingNavigationResult.Unavailable;
        }
        finally
        {
            if (ReferenceEquals(pendingSettingJump, request))
                pendingSettingJump = null;
        }
    }

    // The shared ring draws outside the control; keep that margin inside the viewport.
    private static void RevealWithRing(FrameworkElement element)
    {
        const double room = NativeFocusRing.Gutter;
        element.BringIntoView(new Rect(-room, -room, element.ActualWidth + 2 * room, element.ActualHeight + 2 * room));
    }

    private string? unavailableStatus;

    private void ShowUnavailable(SettingTarget target, string? reason)
    {
        unavailableStatus = SettingsSearchText.Format("settings.search.status.unavailable", target.Label,
            reason ?? SettingsSearchText.Get("settings.search.unavailable.missing"));
        rejection.Text = unavailableStatus;
        rejection.Visibility = Visibility.Visible;
    }

    private void ClearUnavailable()
    {
        if (unavailableStatus != null && rejection.Text == unavailableStatus)
            rejection.Visibility = Visibility.Collapsed;
        unavailableStatus = null;
    }
    // ---------------------------------------------------------------- return to results

    private void InitializeSettingReturn(Panel page)
    {
        settingReturnBar.CornerRadius = new CornerRadius(12);
        settingReturnBar.BorderThickness = new Thickness(1);
        settingReturnBar.SetResourceReference(Border.BackgroundProperty, "Raised");
        settingReturnBar.SetResourceReference(Border.BorderBrushProperty, "Line");
        AutomationProperties.SetAutomationId(settingReturnBar, "SettingsReturnBar");
        settingReturnText.SetResourceReference(TextBlock.ForegroundProperty, "Fg2");
        settingReturnButton.Content = SettingsSearchText.Get("settings.search.return.button");
        settingReturnButton.SetResourceReference(StyleProperty, "SmallTextActionButton");
        settingReturnButton.Margin = new Thickness(12, 0, 0, 0);
        AutomationProperties.SetAutomationId(settingReturnButton, "SettingsReturnToResults");
        AutomationProperties.SetName(settingReturnButton, SettingsSearchText.Get("settings.search.return.button"));
        AutomationProperties.SetHelpText(settingReturnButton, SettingsSearchText.Get("settings.search.return.help"));
        settingReturnButton.Click += (_, _) => ReturnToSearchResults();
        var row = new DockPanel();
        DockPanel.SetDock(settingReturnButton, Dock.Right);
        row.Children.Add(settingReturnButton);
        row.Children.Add(settingReturnText);
        settingReturnBar.Child = row;
        page.Children.Add(settingReturnBar);
    }

    private void ShowSettingReturn(string query, string targetId)
    {
        settingReturn = (query, targetId);
        settingReturnText.Text = SettingsSearchText.Format("settings.search.return.text", query);
        AutomationProperties.SetName(settingReturnBar, settingReturnText.Text);
        settingReturnBar.Visibility = Visibility.Visible;
    }

    private void ClearSettingReturn()
    {
        settingReturn = null;
        settingReturnBar.Visibility = Visibility.Collapsed;
    }

    /// <summary>
    /// Restores the query that led to the setting and puts focus on the result that was opened, so the person can try the
    /// next match without retyping. Pure navigation: no setting is read for change, written or invoked.
    /// </summary>
    internal bool ReturnToSearchResults()
    {
        if (settingReturn is not { } origin)
            return false;
        ClearSettingReturn();
        pendingSettingJump?.Cancel();
        search.Text = origin.Query;
        var button = jumpButtons.FirstOrDefault(j => j.Target.Id == origin.TargetId).Button ?? jumpButtons.FirstOrDefault().Button;
        Dispatcher.InvokeAsync(() => { if (button != null) { Keyboard.Focus(button); RevealWithRing(button); } else search.Focus(); },
            DispatcherPriority.Loaded);
        return true;
    }

    internal bool CanReturnToSearchResults => settingReturn != null;
}
