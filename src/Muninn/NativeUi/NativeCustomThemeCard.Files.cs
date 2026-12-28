using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using Muninn.Themes;
using Card = Muninn.NativeUi.NativeThemeCardLayout;
using Button = System.Windows.Controls.Button;
using TextBox = System.Windows.Controls.TextBox;

namespace Muninn.NativeUi;

internal sealed partial class NativeCustomThemeCard
{
    private const string DropMessage = "Or drop a theme JSON file anywhere in this card.";
    private readonly StackPanel savedPanel = new()
    {
        Visibility = Visibility.Collapsed, HorizontalAlignment = HorizontalAlignment.Stretch,
    };
    private readonly ToggleButton savedHeader = Card.Id(Card.Style(new ToggleButton(), "Toggle"), "SavedCustomThemes");
    private readonly TextBlock savedCount = Card.Text("0", 10);
    private readonly StackPanel savedRows = new();
    private string[]? savedSnapshot;
    private string? savedActive;

    private ToggleButton SavedHeader()
    {
        savedCount.Margin = new Thickness(7, 0, 0, 0);
        var label = new StackPanel { Orientation = System.Windows.Controls.Orientation.Horizontal };
        label.Children.Add(new TextBlock { Text = "Saved themes", VerticalAlignment = VerticalAlignment.Center });
        label.Children.Add(savedCount);
        savedHeader.Content = label;
        savedHeader.VerticalAlignment = VerticalAlignment.Center;
        savedHeader.Checked += (_, _) => { savedPanel.Visibility = Visibility.Visible; RefreshSaved(); };
        savedHeader.Unchecked += (_, _) => savedPanel.Visibility = Visibility.Collapsed;

        var description = Card.Text("Choose an active theme or load a saved copy into the editor.");
        description.Margin = new Thickness(0, 0, 0, 9);
        var scroll = new ScrollViewer { Content = savedRows, MaxHeight = 265, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        var close = Command("Close", "CloseSavedThemes", () => { savedHeader.IsChecked = false; savedHeader.Focus(); });
        close.HorizontalAlignment = HorizontalAlignment.Right;
        var details = new Border
        {
            Child = Card.Stack(description, scroll, close), CornerRadius = new CornerRadius(9),
            BorderThickness = new Thickness(1), Padding = new Thickness(14), Margin = new Thickness(0, 10, 0, 0),
        };
        details.SetResourceReference(Border.BorderBrushProperty, "Line");
        details.SetResourceReference(Border.BackgroundProperty, "Panel");
        savedPanel.Children.Add(Card.Id(details, "SavedThemeDetails"));
        return savedHeader;
    }

    private void RefreshSaved()
    {
        var entries = SavedThemes.Normalize(settings.SavedCustomThemes, settings.CustomThemeJson);
        savedCount.Text = entries.Length.ToString(System.Globalization.CultureInfo.InvariantCulture);
        AutomationProperties.SetName(savedHeader, "Saved themes " + savedCount.Text);
        if (savedHeader.IsChecked != true) return;
        var activeJson = settings.Theme == "Custom" ? settings.CustomThemeJson : null;
        if (savedSnapshot is not null && savedSnapshot.SequenceEqual(entries) && savedActive == activeJson) return;
        savedSnapshot = entries;
        savedActive = activeJson;
        savedRows.Children.Clear();
        savedRows.Children.Add(Card.Heading($"Custom themes ({entries.Length}/{SavedThemes.MaxThemes})"));
        if (entries.Length == 0) savedRows.Children.Add(Card.Text("No saved custom themes."));
        foreach (var entry in entries)
        {
            if (ThemeResources.ReadSaved(entry) is not { } document) continue;
            bool isActive = string.Equals(ThemeResources.ReadSaved(activeJson)?.Name, document.Name, StringComparison.OrdinalIgnoreCase);
            var chips = new WrapPanel { Margin = new Thickness(0, 5, 0, 0) };
            foreach (var role in new[] { ThemeColor.Background, ThemeColor.Surface, ThemeColor.Accent, ThemeColor.PrimaryText })
            {
                var chip = Card.Swatch(17, 17);
                chip.Margin = new Thickness(0, 0, 3, 0);
                chip.Background = document.Gradients.TryGetValue(role, out var paint) ? paint.CreateBrush(document.Palette[role])
                    : ThemeResources.Frozen(document.Palette[role]);
                chips.Children.Add(chip);
            }
            var title = Card.Heading(document.Name);
            var info = Card.Stack(title);
            if (isActive) info.Children.Add(Card.Text("Active theme", 11));
            if (document.KeepLowContrast) info.Children.Add(Card.Text("Saved with readability issues", 11, "Warn"));
            info.Children.Add(chips);
            var edit = Command("Edit", "LoadSavedTheme", async () =>
            {
                if (await ReplaceDraft(document, "Saved theme loaded into the draft.", file: false)) savedHeader.IsChecked = false;
            });
            var use = Command("Use", "SelectSavedTheme", () => ApplySaved(
                NativeThemePreferences.Select(settings, document.Name, Persist), "Saved theme applied."));
            var rename = Command("Rename", "RenameSavedTheme", () => Rename(document));
            var delete = Command("Delete", "DeleteSavedTheme", () => Delete(document));
            foreach (var action in new[] { edit, use, rename, delete })
            {
                action.Padding = new Thickness(7, 0, 7, 0);
                action.FontSize = 11;
                AutomationProperties.SetName(action, action.Content + " " + document.Name);
            }
            use.IsEnabled = rename.IsEnabled = delete.IsEnabled = CanSave;
            var actions = Card.Buttons(edit, use, rename, delete);
            actions.HorizontalAlignment = HorizontalAlignment.Right;
            actions.VerticalAlignment = VerticalAlignment.Center;
            savedRows.Children.Add(Card.Divider(7, 8));
            savedRows.Children.Add(new NativeThemeCardColumns(420, 10, width => Math.Max(100, width - 228))
            {
                Children = { info, actions },
            });
        }
    }

    private bool CanSave => NativeWindow.LiveRecorderAllowed || AppSettings.SaveDisabled;
    private bool Persist() => CanSave && (access()?.Persist() ?? (!NativeWindow.LiveRecorderAllowed || settings.TrySave()));

    private ThemeDocument? Saved(string name) => SavedThemes.Normalize(settings.SavedCustomThemes, settings.CustomThemeJson)
        .Select(ThemeResources.ReadSaved).FirstOrDefault(d => string.Equals(d?.Name, name, StringComparison.OrdinalIgnoreCase));

    private void ApplySaved(bool success, string message)
    {
        if (success)
        {
            apply(settings.Theme ?? "Dark");
            refresh();
        }
        Feedback(success ? message : "Theme preferences not saved. Previous selection retained.",
            file: Expansion.IsChecked != true);
        report(success);
    }

    private async Task SaveDraft()
    {
        var document = draft.Visual;
        if (draft.HasRaw) throw new InvalidDataException("Load or discard unapplied raw edits before saving.");
        document.Validate();
        if (!document.CanApply) throw new InvalidDataException("Review readability or explicitly keep these colors before saving.");
        var existing = Saved(document.Name);
        if (existing is not null && SavedThemes.Encode(existing) != SavedThemes.Encode(document))
        {
            string original = SavedThemes.Encode(existing);
            if (!await Confirm("Replace custom theme", $"Replace saved theme '{existing.Name}'?", "Replace theme",
                () => Saved(document.Name) is { } current && SavedThemes.Encode(current) == original)) return;
        }
        bool saved = NativeThemePreferences.SaveAndSelect(settings, document, Persist);
        if (saved)
        {
            draft.Accept(document with { Name = document.Name.Trim() });
            SyncDraft();
        }
        ApplySaved(saved, "Theme saved and applied.");
    }

    private async Task Rename(ThemeDocument theme)
    {
        if (access() is { } fixture)
        {
            if (fixture.RenameText?.Invoke(theme.Name) is { } name) RenameSaved(theme, name);
            return;
        }
        if (Window.GetWindow(this) is not NativeWindow window) return;
        var field = NativeThemeInspector.Input("SavedThemeRenameName", "New theme name", ThemeDocument.MaxNameLength);
        field.Text = theme.Name;
        var accepted = await window.ShowInWindowOverlayAsync("Rename saved theme", 420, session =>
        {
            var cancel = Card.Button("Cancel", "CancelSavedThemeRename");
            var saveName = Card.Button("Rename", "ConfirmSavedThemeRename", "Primary");
            cancel.Click += (_, _) => session.RequestDismiss(false);
            saveName.Click += (_, _) => session.Complete();
            var body = Card.Stack(Card.Heading("Rename saved theme", 17), Card.Field("Theme name", field),
                Card.Buttons(cancel, saveName));
            Card.AttachStyles(body);
            Card.ApplyColors(body, settings.Theme, settings.CustomThemeJson);
            session.InitialFocus = field;
            return body;
        });
        if (accepted == true) RenameSaved(theme, field.Text);
    }

    private void RenameSaved(ThemeDocument theme, string requested)
    {
        requested = requested.Trim();
        if (Saved(theme.Name) is not { } current || SavedThemes.Encode(current) != SavedThemes.Encode(theme))
            throw new InvalidDataException("The saved theme changed. Review it before renaming.");
        bool accepted = NativeThemePreferences.Rename(settings, theme.Name, requested, Persist);
        // Rename the saved identity only. An unrelated or dirty draft must survive.
        if (accepted && !draft.IsDirty && EncodedVisual() == SavedThemes.Encode(theme))
        {
            draft.Accept(theme with { Name = requested });
            SyncDraft();
        }
        ApplySaved(accepted, "Saved theme renamed.");
    }

    private async Task Delete(ThemeDocument theme)
    {
        string original = SavedThemes.Encode(theme);
        if (await Confirm("Delete custom theme", $"Delete saved theme '{theme.Name}'? The draft remains available.", "Delete theme",
            () => Saved(theme.Name) is { } current && SavedThemes.Encode(current) == original))
            ApplySaved(NativeThemePreferences.Delete(settings, theme.Name, Persist), "Saved theme deleted.");
    }

    private async Task<bool> Confirm(string title, string message, string accept, Func<bool>? current = null)
    {
        if (confirmationInProgress) return false;
        confirmationInProgress = true;
        int revision = draft.Revision;
        try
        {
            bool confirmed = access() is { } fixture ? await fixture.Confirm(title, message, accept)
                : Window.GetWindow(this) is NativeWindow window && await window.ConfirmLibraryOverlayAsync(title, message, accept);
            return confirmed && draft.Revision == revision && (current?.Invoke() ?? true);
        }
        finally { confirmationInProgress = false; }
    }

    private async Task<bool> ReplaceDraft(ThemeDocument document, string message, bool file, bool open = true)
    {
        if (draft.IsDirty && !await Confirm("Replace draft?", "Discard your unsaved changes and load the replacement?", "Discard and load"))
            return false;
        draft.Accept(document);
        selectedStop = selectedInterval = 0;
        compare.IsChecked = false;
        advanced.IsExpanded = false;
        SyncDraft();
        if (open) Expansion.IsChecked = true;
        Feedback(message, file);
        return true;
    }

    internal static ThemeDocument DraftFromActive(ThemeDocument active) => active with { Name="My theme" };
    private Task NewDraft()
    {
        var active=ActiveDocument(out _);
        return ReplaceDraft(DraftFromActive(active),"New draft from "+active.Name+".",file:false);
    }
    private Task Discard() => ReplaceDraft(draft.Origin, "Draft changes discarded.", file: false, open: false);

    private Task Import()
    {
        var path = access() is { } fixture ? fixture.ImportPath() : Choose(new Microsoft.Win32.OpenFileDialog
        {
            Filter = "Theme JSON|*.json", CheckFileExists = true,
        });
        if (path is null) { Feedback("Import canceled.", file: true); return Task.CompletedTask; }
        return ImportPath(path);
    }

    private static ThemeDocument ReadImport(string path)
    {
        if (!string.Equals(Path.GetExtension(path), ".json", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Choose one .json theme file.");
        // Parse and validate the complete document before replacing any draft UI.
        using var stream = File.OpenRead(path);
        return ThemeDocument.Read(stream) with { KeepLowContrast = false };
    }

    private Task<bool> ImportPath(string path)
    {
        try { return ReplaceDraft(ReadImport(path), "Theme JSON loaded into the draft.", file: true); }
        catch (InvalidDataException ex)
        {
            Feedback(ex.Message + " Previous draft retained.", file: true);
            return Task.FromResult(false);
        }
    }

    // Copy/Export serialize the applied draft. While raw text is unapplied they would silently emit stale JSON.
    private void RequireCleanRawForOutput(string action)
    {
        if (draft.HasRaw)
            throw new InvalidDataException($"Load or discard unapplied raw edits before {action}. Nothing was changed.");
    }

    private void Export()
    {
        RequireCleanRawForOutput("exporting");
        var document = draft.Visual;
        document.Validate();
        var path = access() is { } fixture ? fixture.ExportPath() : Choose(new Microsoft.Win32.SaveFileDialog
        {
            Filter = "Theme JSON|*.json", DefaultExt = ".json", AddExtension = true, OverwritePrompt = true,
        });
        if (path is null) { Feedback("Export canceled.", file: true); return; }
        NativeThemePreferences.Export(path, document);
        Feedback("Theme JSON exported.", file: true);
    }

    private string? Choose(Microsoft.Win32.FileDialog dialog) =>
        dialog.ShowDialog(Window.GetWindow(this)) == true ? dialog.FileName : null;

    private Task Copy()
    {
        RequireCleanRawForOutput("copying");
        return CopyWithFallback(SavedThemes.Encode(draft.Visual), "Theme JSON copied.");
    }

    private async Task CopyWithFallback(string text, string message)
    {
        try
        {
            if (access() is { } fixture) fixture.CopyText(text);
            else System.Windows.Clipboard.SetText(text, System.Windows.TextDataFormat.UnicodeText);
            Feedback(message, file: true);
        }
        catch (ExternalException) when (access() is null)
        {
            await FileTextOverlay("Copy text", "Select and copy the text below.", text, readOnly: true);
        }
    }

    private async Task Paste()
    {
        string? text;
        if (access() is { } fixture) text = fixture.ReadText?.Invoke();
        else
        {
            try { text = System.Windows.Clipboard.GetText(System.Windows.TextDataFormat.UnicodeText); }
            catch (ExternalException) { text = null; }
            if (string.IsNullOrWhiteSpace(text))
                text = await FileTextOverlay("Paste theme JSON", "Paste the theme file text below.", "", readOnly: false);
            if (text is null) return;
        }
        if (string.IsNullOrWhiteSpace(text)) throw new InvalidDataException("Clipboard has no JSON text.");
        var document = NativeThemePreferences.RecoverDraft(text, out bool recovered);
        await ReplaceDraft(document with { KeepLowContrast = false }, recovered ? "Recovered escaped JSON into the draft." : "Theme JSON loaded into the draft.", file: true);
    }

    private async Task<string?> FileTextOverlay(string title, string guidance, string text, bool readOnly)
    {
        if (Window.GetWindow(this) is not NativeWindow window) return null;
        var box = NativeThemeInspector.Input("ThemeClipboardFallback", title, NativeThemePreferences.MaxClipboardCharacters);
        box.AcceptsReturn = true;
        box.IsReadOnly = readOnly;
        box.TextWrapping = TextWrapping.Wrap;
        box.Text = text;
        box.Height = 140;
        box.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
        var accepted = await window.ShowInWindowOverlayAsync(title, 600, session =>
        {
            var close = Card.Button(readOnly ? "Close" : "Cancel", "CloseThemeClipboardFallback");
            var load = Card.Button("Load into draft", "LoadThemeClipboardFallback", "Primary");
            close.Click += (_, _) => session.RequestDismiss(false);
            load.Click += (_, _) => session.Complete();
            var body = Card.Stack(Card.Heading(title, 17), Card.Field(guidance, box),
                readOnly ? Card.Buttons(close) : Card.Buttons(close, load));
            Card.AttachStyles(body);
            Card.ApplyColors(body, settings.Theme, settings.CustomThemeJson);
            session.InitialFocus = box;
            return body;
        });
        return accepted == true ? box.Text : null;
    }

    private void BindFilesAndDrop() => BindDropTarget(this);

    internal void BindDropTarget(FrameworkElement target)
    {
        if (target is Border chrome)
        {
            chrome.SetResourceReference(Border.BackgroundProperty, "Raised");
            chrome.SetResourceReference(Border.BorderBrushProperty, "Line");
        }
        target.AllowDrop = true;
        target.PreviewDragEnter += UpdateDrop;
        target.PreviewDragOver += UpdateDrop;
        target.PreviewDragLeave += (_, _) => SetDropHighlight(false);
        target.PreviewDrop += (_, e) =>
        {
            if (!e.Data.GetDataPresent(System.Windows.DataFormats.FileDrop, false)) return;
            SetDropHighlight(false);
            e.Handled = true;
            string? path = DropPath(e);
            e.Effects = System.Windows.DragDropEffects.None;
            ThemeDocument document;
            try
            {
                if (path is null) throw new InvalidDataException("Drop exactly one .json theme file.");
                document = ReadImport(path);
            }
            catch (Exception ex) when (ex is InvalidDataException or IOException or UnauthorizedAccessException or ArgumentException)
            {
                Feedback(ex.Message + " Previous draft retained.", file: true);
                return;
            }
            var replacement = ReplaceDraft(document, "Theme JSON loaded into the draft.", file: true);
            if (!replacement.IsCompletedSuccessfully || replacement.Result) e.Effects = System.Windows.DragDropEffects.Copy;
            RunCommand(() => replacement, file: true);
        };
    }

    private static string? DropPath(System.Windows.DragEventArgs e) =>
        e.AllowedEffects.HasFlag(System.Windows.DragDropEffects.Copy) &&
        e.Data.GetData(System.Windows.DataFormats.FileDrop, false) is string[] { Length: 1 } paths &&
        string.Equals(Path.GetExtension(paths[0]), ".json", StringComparison.OrdinalIgnoreCase) ? paths[0] : null;

    private void UpdateDrop(object sender, System.Windows.DragEventArgs e)
    {
        // Preserve regular TextBox text dragging/selection.
        if (!e.Data.GetDataPresent(System.Windows.DataFormats.FileDrop, false)) return;
        bool valid = DropPath(e) is not null;
        SetDropHighlight(valid);
        if (!valid) dropHint.Text = "Drop exactly one .json theme file.";
        e.Effects = valid ? System.Windows.DragDropEffects.Copy : System.Windows.DragDropEffects.None;
        e.Handled = true;
    }

    private void SetDropHighlight(bool highlighted)
    {
        if (highlighted) SetResourceReference(BackgroundProperty, "ThemeCardPress");
        else Background = Brushes.Transparent;
        dropHint.Text = highlighted ? "Release to load the theme into the draft." : DropMessage;
    }
}
