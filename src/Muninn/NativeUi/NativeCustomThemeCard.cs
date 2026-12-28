using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using Muninn.Themes;
using Card = Muninn.NativeUi.NativeThemeCardLayout;
using Button = System.Windows.Controls.Button;
using TextBox = System.Windows.Controls.TextBox;

namespace Muninn.NativeUi;

internal sealed partial class NativeCustomThemeCard : StackPanel
{
    private readonly AppSettings settings = AppSettings.Current;
    private readonly NativeThemeDraft draft = new();
    private readonly Func<NativeThemeFileAccess?> access;
    private readonly Action<string> apply;
    private readonly Action refresh;
    private readonly Action<bool> report;
    private readonly NativeThemeInspector inspector = new();
    private readonly TextBlock active = Card.Text("", 12);
    private readonly TextBlock draftState = Card.Id(Card.Text("Draft only · not applied", 11), "ThemePreviewMode");
    private readonly TextBlock validation = Card.Text("", 11, "Ok");
    private readonly TextBlock validity = Card.Text("", 11);
    private readonly TextBlock operations = Card.Id(Card.Text("", 11), "ThemeDraftStatus");
    private readonly TextBlock fileStatus = Card.Id(Card.Text("", 11), "ThemeFileStatus");
    private readonly TextBlock dropHint = Card.Id(Card.Text("Or drop a theme JSON file anywhere in this card.", 11), "CustomThemeDropHint");
    private readonly TextBox name = NativeThemeInspector.Input("ThemeDraftName", "Draft theme name", ThemeDocument.MaxNameLength);
    private readonly TextBox raw = NativeThemeInspector.Input("CustomThemeJson", "Theme JSON", NativeThemePreferences.MaxClipboardCharacters);
    private readonly TextBox aesthetic = NativeThemeInspector.Input("ThemeAesthetic", "Describe your theme", 2048);
    private readonly TextBox generated = NativeThemeInspector.Input("ThemeGeneratedPrompt", "Generated AI prompt", 0);
    private readonly Border previewHost = new();
    private readonly ToggleButton compare = Card.Id(Card.Style(new ToggleButton
    {
        Content = "Compare active", MinHeight = 30, Padding = new Thickness(8, 0, 8, 0),
    }, "Compare"), "ThemeCompareActive");
    private readonly Button save = Card.Button("Save & use", "SaveCustomTheme", "Primary");
    private Button? newFromActive;
    private readonly Expander advanced;
    private readonly WrapPanel readabilityActions;
    private readonly Button repairReadability;
    private readonly Button undoReadability;
    private readonly Button allowReadabilityOverride;
    private int repairRevision = -1;
    private NativeThemeSample? sample;
    private string? activeCustomJson;
    private bool syncing;
    private bool confirmationInProgress;

    internal ToggleButton Expansion { get; } = Card.Id(Card.Style(new ToggleButton
    {
        Content = "Edit custom theme", FontWeight = FontWeights.SemiBold, MinHeight = 30,
    }, "Disclosure"), "CustomThemeExpansion");
    internal event Action? ChromeResourcesChanged;

    internal NativeCustomThemeCard(Func<NativeThemeFileAccess?> access, Action<string> apply, Action refresh, Action<bool> report)
    {
        this.access = access;
        this.apply = apply;
        this.refresh = refresh;
        this.report = report;
        Background = Brushes.Transparent;
        Margin = new Thickness(0, 5, 0, 5);
        UseLayoutRounding = true;
        Card.Id(this, "CustomThemeDropArea");
        Card.AttachStyles(this);
        Card.ApplyColors(this, settings.Theme, settings.CustomThemeJson);
        AutomationProperties.SetLiveSetting(fileStatus, AutomationLiveSetting.Polite);
        AutomationProperties.SetLiveSetting(operations, AutomationLiveSetting.Polite);
        AutomationProperties.SetLiveSetting(validation, AutomationLiveSetting.Polite);
        fileStatus.Visibility = operations.Visibility = Visibility.Collapsed;
        fileStatus.Margin = new Thickness(0, 4, 0, 0);
        var heading = Card.Heading("Custom theme", 14);
        AutomationProperties.SetHeadingLevel(heading, AutomationHeadingLevel.Level3);
        active.Margin = new Thickness(0, 4, 0, 0);
        Children.Add(Card.Trailing(Card.Stack(heading, active), SavedHeader()));
        Children.Add(savedPanel);

        var files = Card.Buttons(
            Command("Import JSON", "ImportThemeJson", Import, file: true),
            Command("Export JSON", "ExportThemeJson", Export, file: true),
            Command("Paste JSON", "PasteThemeJson", Paste, file: true),
            Command("Copy JSON", "CopyThemeJson", Copy, file: true));
        files.Margin = new Thickness(0, 18, 0, 2);
        Children.Add(files);
        Children.Add(dropHint);
        Children.Add(fileStatus);
        Children.Add(Card.Divider(13, 12));
        Children.Add(BuildAi());
        Children.Add(Card.Divider(13, 8));
        Expansion.SetResourceReference(Control.ForegroundProperty, "ThemeCardFocusBrush");
        Children.Add(Expansion);

        raw.AcceptsReturn = true;
        raw.Height = 150;
        raw.FontFamily = new FontFamily("Consolas");
        raw.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
        raw.HorizontalScrollBarVisibility = ScrollBarVisibility.Auto;
        var rawActions = Card.Buttons(Command("Validate / preview", "PreviewThemeJson",
            () => LoadRaw(recover: false)), Command("Recover pasted JSON", "RecoverThemeJson",
            () => LoadRaw(recover: true)), Command("Discard raw edits", "DiscardThemeRaw", DiscardRaw));
        rawActions.Margin = new Thickness(0, 6, 0, 0);
        advanced = Card.Disclosure("Advanced · Theme file (JSON)", "ThemeAdvancedJson",
            Card.Stack(Card.Field("Optional raw JSON. Validate / preview to load it into the draft.", raw), rawActions));
        repairReadability = Command("Preview fixes", "ThemeRepairReadability", PreviewReadabilityFix);
        undoReadability = Command("Undo fixes", "ThemeUndoReadabilityFix", () =>
        {
            draft.UndoEdit();
            compare.IsChecked = false;
            SyncDraft();
            Feedback("Readability changes undone.");
        });
        allowReadabilityOverride = Command("Keep these colors…", "ThemeOverrideReadability", ToggleReadabilityOverride);
        readabilityActions = Card.Buttons(repairReadability, undoReadability, allowReadabilityOverride);
        readabilityActions.Margin = new Thickness(0, 6, 0, 0);
        var body = BuildWorkbench();
        body.Visibility = Visibility.Collapsed;
        Children.Add(body);
        Expansion.Checked += (_, _) => { body.Visibility = Visibility.Visible; AttachPreview(); };
        Expansion.Unchecked += (_, _) =>
        {
            inspector.Surface.CancelGesture();
            body.Visibility = Visibility.Collapsed;
            previewHost.Child = null;
            sample = null;
        };
        compare.Checked += (_, _) => PaintSample(draft.Visual);
        compare.Unchecked += (_, _) => PaintSample(draft.Visual);
        inspector.RoleRequested += RequestRole;
        inspector.Role.SelectionChanged += (_, _) =>
        {
            if (!syncing && inspector.Role.SelectedItem is ThemeColor)
            {
                selectedStop = selectedInterval = 0;
                SyncAuthoring();
            }
        };
        name.TextChanged += (_, _) =>
        {
            if (syncing) return;
            draft.SetName(name.Text);
            SyncValidity();
            SyncRaw();
        };
        raw.TextChanged += (_, _) =>
        {
            if (syncing) return;
            draft.SetRawJson(raw.Text == EncodedVisual() ? null : raw.Text);
            SyncValidity();
        };
        BindFilesAndDrop();
        BindInspector();
        draft.Initialize(ThemeResources.ReadSaved(settings.CustomThemeJson) ?? NativeThemeDraft.Default());
        inspector.Role.SelectedItem = ThemeColor.Background;
        SyncDraft();
        RefreshActive();
        Loaded += (_, _) =>
        {
            SystemParameters.StaticPropertyChanged += SystemAppearanceChanged;
            RefreshChrome();
        };
        Unloaded += (_, _) => SystemParameters.StaticPropertyChanged -= SystemAppearanceChanged;
    }

    private StackPanel BuildAi()
    {
        aesthetic.AcceptsReturn = true;
        aesthetic.Height = 42;
        aesthetic.TextWrapping = TextWrapping.Wrap;
        aesthetic.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
        var placeholder = Card.Text("Muted violet, charcoal panels, soft blue accents...", 12);
        placeholder.Margin = new Thickness(10, 0, 7, 0);
        placeholder.TextTrimming = TextTrimming.CharacterEllipsis;
        placeholder.TextWrapping = TextWrapping.NoWrap;
        placeholder.IsHitTestVisible = false;
        var input = new Grid { Children = { aesthetic, placeholder } };
        var prompt = Command("Copy AI prompt", "CopyThemePrompt", () =>
            CopyWithFallback(NativeThemePreferences.BuildGenerationPrompt(aesthetic.Text), "AI prompt copied."), file: true, style: "Primary");
        prompt.Margin = new Thickness(8, 0, 0, 0);
        prompt.VerticalAlignment = VerticalAlignment.Center;
        var ai = new NativeThemeCardColumns(322, 0, width => Math.Max(0, width - 126))
        {
            Children = { input, prompt },
        };
        generated.IsReadOnly = true;
        generated.TextWrapping = TextWrapping.Wrap;
        generated.AcceptsReturn = true;
        generated.Height = 118;
        generated.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
        var disclosure = Card.Disclosure("View generated prompt", "ThemePromptDisclosure", generated);
        disclosure.Expanded += (_, _) => generated.Text = NativeThemePreferences.BuildGenerationPrompt(aesthetic.Text);
        aesthetic.TextChanged += (_, _) =>
        {
            placeholder.Visibility = aesthetic.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
            if (disclosure.IsExpanded) generated.Text = NativeThemePreferences.BuildGenerationPrompt(aesthetic.Text);
        };
        var label = Card.Text("Describe your theme", 11);
        label.Margin = new Thickness(0, 6, 0, 4);
        AutomationProperties.SetLabeledBy(aesthetic, label);
        var description = Card.Text("Describe a look and copy a prompt to your AI assistant.");
        description.Margin = new Thickness(0, 4, 0, 0);
        return Card.Stack(Card.Heading("Create with AI"), description, label, ai, disclosure);
    }

    private StackPanel BuildWorkbench()
    {
        name.SetResourceReference(Control.BackgroundProperty, "ThemeCardInput");
        var nameField = Card.Field("Theme name", name);
        nameField.MaxWidth = 220;
        nameField.HorizontalAlignment = HorizontalAlignment.Stretch;
        newFromActive=Command("New from "+ActiveDocument(out _).Name,"NewThemeJson",NewDraft);
        newFromActive.MaxWidth=220;
        var commands = Card.Buttons(newFromActive,
            Command("Discard", "DiscardThemeDraft", Discard), save);
        commands.HorizontalAlignment = HorizontalAlignment.Right;
        commands.VerticalAlignment = VerticalAlignment.Bottom;
        foreach (var button in commands.Children.OfType<Button>())
            button.Margin = new Thickness(button.Margin.Left, 0, button.Margin.Right, 0);
        save.Click += (_, _) => RunCommand(SaveDraft);
        var commandRow = new NativeThemeCardColumns(520, 10, _ => 220) { Children = { nameField, commands } };
        commandRow.Margin = new Thickness(0, 10, 0, 8);

        var note = Card.Text("Click an element to change its color.");
        note.Margin = new Thickness(0, 8, 0, 0);
        draftState.Margin = new Thickness(0, 5, 0, 0);
        previewHost.Margin = new Thickness(0, 5, 0, 0);
        validation.Margin = new Thickness(0, 6, 0, 0);
        var validationScroll = new ScrollViewer
        {
            Content = validation, MaxHeight = 120, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Focusable = false,
        };
        var guide = Card.Text("Legibility depends on how clearly labels and controls stand out from the paint behind them. Fixes adjust ink first, then surfaces when necessary.", 11);
        var preview = Card.Stack(Card.Trailing(Card.Heading("Preview"), compare), previewHost, note, draftState,
            Card.Divider(10, 10), Card.Trailing(Card.Heading("Readability"), validity), guide, validationScroll, readabilityActions);
        var left = new NativeThemeWidthCap(345, preview);
        var workbench = new NativeThemeCardColumns(720, 32, width => width < 790 ? 300 : 345, divide: true)
        {
            Children = { left, inspector },
        };
        Card.Id(workbench, "ThemeWorkbench");
        var reset = Command("Reset entire draft", "ResetThemeDraft", NewDraft, style: "Quiet");
        reset.HorizontalAlignment = HorizontalAlignment.Left;
        operations.Margin = new Thickness(8, 0, 0, 0);
        operations.TextAlignment = TextAlignment.Right;
        var footer = new NativeThemeCardColumns(430, 8, _ => 138) { Children = { reset, operations } };
        return Card.Stack(commandRow, workbench, inspector.GradientFields, Card.Divider(13, 7), advanced,
            Card.Divider(4, 7), footer);
    }

    private void PreviewReadabilityFix()
    {
        RequireCleanRaw();
        var document = draft.Visual;
        var repaired = ThemeReadability.Repair(document);
        draft.Edit(repaired);
        repairRevision = draft.Revision;
        compare.IsChecked = false;
        SyncDraft();
        Feedback("Readability fixes are shown in the draft preview. Use Undo fixes to restore the original colors.");
    }

    private async Task ToggleReadabilityOverride()
    {
        RequireCleanRaw();
        var document = draft.Visual;
        if (!document.KeepLowContrast && !await Confirm("Keep low-contrast colors?",
            "Some labels or controls may be hard to see when this theme is used. Keep these colors for this theme?",
            "Keep these colors")) return;
        draft.Edit(document with { KeepLowContrast = !document.KeepLowContrast });
        repairRevision = -1;
        SyncDraft();
    }

    private Button Command(string text, string id, Action action, bool file = false, string style = "Button") =>
        Command(text, id, () => { action(); return Task.CompletedTask; }, file, style);

    private Button Command(string text, string id, Func<Task> action, bool file = false, string style = "Button")
    {
        var button = Card.Button(text, id, style);
        button.Click += (_, _) => RunCommand(action, file);
        return button;
    }

    private async void RunCommand(Func<Task> action, bool file = false)
    {
        try { await action(); }
        catch (Exception ex) when (ex is InvalidDataException or IOException or UnauthorizedAccessException or ArgumentException
            or System.Runtime.InteropServices.ExternalException) { Feedback(ex.Message, file); }
    }

    private void RunEdit(Action action) => RunCommand(() => { action(); return Task.CompletedTask; });

    private void Feedback(string message, bool file = false)
    {
        var target = file ? fileStatus : operations;
        var previous = file ? operations : fileStatus;
        previous.Visibility = Visibility.Collapsed;
        target.Text = message;
        target.Visibility = Visibility.Visible;
    }

    private void AttachPreview()
    {
        if (sample is not null) return;
        sample = new NativeThemeSample();
        sample.RoleActivated += RequestRole;
        previewHost.Child = sample;
        PaintSample(draft.Visual);
    }

    private ThemeDocument ActiveDocument(out bool isCustom)
    {
        var (choice, custom) = ThemeResources.ResolveSavedTheme(settings);
        isCustom = custom is not null;
        return custom ?? new ThemeDocument(choice == ThemeChoice.Amoled ? "Onyx" : choice.ToString(), ThemePalette.Get(choice));
    }

    private void PaintSample(ThemeDocument document)
    {
        bool comparing = compare.IsChecked == true;
        compare.Content = comparing ? "Show draft" : "Compare active";
        draftState.Text = comparing ? "Active theme" : draft.IsDirty ? "Unsaved draft · not applied"
            : draft.OriginMatches(activeCustomJson) ? "Draft matches active theme" : "Draft only · not applied";
        sample?.Show(comparing ? ActiveDocument(out _) : document, comparing ? null : SelectedRole, SystemParameters.HighContrast,
            comparing ? key => TryFindResource(key) as Brush : null);
    }

    private ThemeColor SelectedRole => inspector.Role.SelectedItem is ThemeColor role ? role : ThemeColor.Background;

    internal void RefreshActive()
    {
        var document = ActiveDocument(out bool isCustom);
        active.Text = "Active theme: " + document.Name;
        if(newFromActive!=null)
        {
            string label="New from "+document.Name;
            newFromActive.Content=label;newFromActive.ToolTip=label;
            AutomationProperties.SetName(newFromActive,label);
        }
        activeCustomJson = isCustom ? SavedThemes.Encode(document) : null;
        RefreshSaved();
        RefreshChrome();
    }

    private void RefreshChrome()
    {
        Card.ApplyColors(this, settings.Theme, settings.CustomThemeJson);
        ChromeResourcesChanged?.Invoke();
        PaintSample(draft.Visual);
    }

    private void SystemAppearanceChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (args.PropertyName != nameof(SystemParameters.HighContrast)) return;
        _ = Dispatcher.InvokeAsync(() => { if (IsLoaded) RefreshChrome(); });
    }
}
