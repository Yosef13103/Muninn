using System.IO;
using System.Globalization;
using System.Windows.Media.Animation;
using Button = System.Windows.Controls.Button;

using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using QuickClip.Themes;
using ComboBox = System.Windows.Controls.ComboBox;
using TextBox = System.Windows.Controls.TextBox;

namespace QuickClip.NativeUi;

// Test fixture seam for explicit file/clipboard actions and persistence. The
// production view still uses the native dialogs and existing save gate.
internal sealed record NativeThemeFileAccess(
    Action<string> CopyText, Func<string?> ImportPath, Func<string?> ExportPath,
    Func<bool> Persist, Func<string, string, string, Task<bool>> Confirm,
    Func<Color,Color?>? PickColor = null);

internal sealed partial class NativeSettingsView
{
    private Action? refreshThemeTiles;
    internal NativeThemeFileAccess? ThemeFileAccess { get; set; }

    private void BuildCustomThemes(GroupUi group, Action<string> apply)
    {
        var settings = AppSettings.Current;
        var library = new ComboBox { MinWidth = 170 };
        AutomationProperties.SetName(library, "Saved custom themes");
        AutomationProperties.SetAutomationId(library, "SavedCustomThemes");
        var editor = new TextBox { AcceptsReturn = true, AcceptsTab = false, MaxLength = ThemeDocument.MaxBytes,
            Height = 260, Margin = new Thickness(0, 6, 0, 4), VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            FontFamily = new FontFamily("Consolas"), TextWrapping = TextWrapping.NoWrap };
        AutomationProperties.SetName(editor, "Theme JSON");
        AutomationProperties.SetAutomationId(editor, "CustomThemeJson");
        var active = Note("");
        var status = Note("Paste JSON or load a saved theme. Preview does not change your active theme.");
        AutomationProperties.SetLiveSetting(status, AutomationLiveSetting.Polite);
        AutomationProperties.SetAutomationId(status, "ThemeDraftStatus");
        var preview = new Border { Padding = new Thickness(10), Margin = new Thickness(0, 6, 0, 6), CornerRadius = new CornerRadius(6) };
        AutomationProperties.SetAutomationId(preview, "ThemeDraftPreview");
        AutomationProperties.SetName(preview, "Draft theme preview");
        var savedActions = new WrapPanel();
        var draftActions = new WrapPanel();
        var load = ActionButton("Load JSON", "LoadSavedTheme");
        var select = ActionButton("Use saved theme", "SelectSavedTheme");
        var delete = ActionButton("Delete saved theme", "DeleteSavedTheme");
        var rename = ActionButton("Rename saved theme", "RenameSavedTheme");
        var savedName = new TextBox { MaxLength=ThemeDocument.MaxNameLength, MinWidth=160 };
        AutomationProperties.SetAutomationId(savedName,"SavedThemeRenameName");
        AutomationProperties.SetName(savedName,"New name for selected saved theme");
        var import = ActionButton("Import JSON", "ImportThemeJson");
        var export = ActionButton("Export JSON", "ExportThemeJson");
        var prompt = ActionButton("Copy AI prompt", "CopyThemePrompt");
        var seed = ActionButton("New from Dark", "NewThemeJson");
        var validate = ActionButton("Validate / preview", "PreviewThemeJson");
        var save = ActionButton("Save and use", "SaveCustomTheme");
        var name = new TextBox { MaxLength = ThemeDocument.MaxNameLength, MinWidth = 100 };
        AutomationProperties.SetName(name, "Draft theme name");
        AutomationProperties.SetAutomationId(name, "ThemeDraftName");
        var role = new ComboBox { ItemsSource = ThemePalette.Colors, SelectedIndex = 0, MinWidth = 130 };
        AutomationProperties.SetName(role, "Color role");
        AutomationProperties.SetAutomationId(role, "ThemeColorRole");
        var hex = new TextBox { MaxLength = 7, MinWidth = 80 };
        AutomationProperties.SetName(hex, "Opaque hex color");
        AutomationProperties.SetAutomationId(hex, "ThemeColorHex");
        var touch = ActionButton("Update draft color / name", "TouchUpTheme");
        var reset = ActionButton("Reset role", "ResetThemeColor");
        var pick = ActionButton("Pick color", "PickThemeColor");
        var swatch = new Border { Width=20, Height=20, CornerRadius=new CornerRadius(3), VerticalAlignment=VerticalAlignment.Center };
        AutomationProperties.SetAutomationId(swatch,"ThemeColorSwatch");
        var resetDraft=ActionButton("Reset entire draft", "ResetThemeDraft");
        AutomationProperties.SetHelpText(reset, "Restore this role to the Dark palette and remove its gradient; changes affect only the draft.");
        var adjustments = new WrapPanel();
        adjustments.Children.Add(name); adjustments.Children.Add(role); adjustments.Children.Add(hex); adjustments.Children.Add(swatch); adjustments.Children.Add(pick); adjustments.Children.Add(touch); adjustments.Children.Add(reset); adjustments.Children.Add(resetDraft);
        foreach (var element in new FrameworkElement[] { name, role, hex, swatch, pick, touch, reset, resetDraft }) element.Margin = new Thickness(0, 4, 6, 4);
        foreach (var button in new[] { load, select, delete }) savedActions.Children.Add(button);
        foreach (var button in new[] { validate, save }) draftActions.Children.Add(button);

        // JSON first: bring a theme in, take the draft out, or start one.
        var fileActions = new WrapPanel();
        foreach (var button in new[] { import, export, seed }) fileActions.Children.Add(button);
        var aesthetic = new TextBox { AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MinHeight = 32,
            MaxHeight = 110, MaxLength = 2048, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Margin = new Thickness(0, 4, 0, 6) };
        AutomationProperties.SetName(aesthetic, "Describe your theme");
        AutomationProperties.SetAutomationId(aesthetic, "ThemeAesthetic");
        AutomationProperties.SetHelpText(aesthetic, "Describe the colors and mood you want. The copied prompt includes this description and the actual JSON schema.");
        var fileStatus = SubText("");
        fileStatus.Visibility = Visibility.Collapsed;
        AutomationProperties.SetAutomationId(fileStatus, "ThemeFileStatus");
        AutomationProperties.SetLiveSetting(fileStatus, AutomationLiveSetting.Polite);
        var filePanel = new StackPanel();
        filePanel.Children.Add(Text("Theme File", "Fg1", 13, FontWeights.SemiBold));
        filePanel.Children.Add(fileActions);
        var aestheticLabel = Text("Describe your theme", "Fg2", 12, FontWeights.SemiBold);
        AutomationProperties.SetLabeledBy(aesthetic, aestheticLabel);
        aestheticLabel.Margin = new Thickness(0, 4, 0, 0);
        filePanel.Children.Add(aestheticLabel);
        filePanel.Children.Add(aesthetic);
        filePanel.Children.Add(prompt);
        filePanel.Children.Add(fileStatus);
        AddRow(group, filePanel, "Theme File",
            "Import JSON Export JSON New from Dark Copy AI prompt Generate a theme with AI Describe your theme");

        TextBlock Caption(string value) => Text(value, "Fg2", 12, FontWeights.SemiBold);
        var angleLabel = Caption("Gradient angle (°)");
        var angle = new TextBox { MaxLength = 3, MinWidth = 56 };
        AutomationProperties.SetAutomationId(angle, "ThemeGradientAngle");
        AutomationProperties.SetLabeledBy(angle, angleLabel);

        var stopsLabel = Caption("Stops (position %, #RRGGBB, opacity %)");
        var stops = new TextBox
        {
            AcceptsReturn = true,
            MaxLength = 256,
            MinHeight = 48,
            MaxHeight = 124,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            FontFamily = new FontFamily("Consolas"),
        };
        AutomationProperties.SetAutomationId(stops, "ThemeGradientStops");
        AutomationProperties.SetLabeledBy(stops, stopsLabel);

        var applyGradient = ActionButton("Update draft gradient", "UpdateThemeGradient");
        var removeGradient = ActionButton("Remove gradient", "RemoveThemeGradient");
        var addGradient=ActionButton("Add gradient", "AddThemeGradient");
        var stopPicker=new ComboBox{MinWidth=112};
        AutomationProperties.SetAutomationId(stopPicker,"ThemeStopPicker");AutomationProperties.SetName(stopPicker,"Gradient stop");
        TextBox StopField(string id,string label,int max)
        {
            var field=new TextBox{MinWidth=70,MaxLength=max};
            AutomationProperties.SetAutomationId(field,id);AutomationProperties.SetName(field,label);return field;
        }
        var stopPosition=StopField("ThemeStopPosition","Stop position percent",3);
        var stopOpacity=StopField("ThemeStopOpacity","Stop opacity percent",3);
        var stopColor=StopField("ThemeStopColor","Stop hex color",7);
        var addStop=ActionButton("Add stop","AddThemeStop");
        var removeStop=ActionButton("Remove stop","RemoveThemeStop");
        var applyStop=ActionButton("Update stop","UpdateThemeStop");
        var pickStop=ActionButton("Pick stop color","PickThemeStopColor");
        var stopFields=new WrapPanel();
        foreach(var (label,field) in new[]{("Position %",stopPosition),("Opacity %",stopOpacity),("Color",stopColor)})
        {
            var column=new StackPanel{Margin=new Thickness(0,4,6,4)};column.Children.Add(Caption(label));column.Children.Add(field);stopFields.Children.Add(column);
        }
        var stopActions=new WrapPanel();foreach(var button in new[]{addStop,removeStop,applyStop,pickStop})stopActions.Children.Add(button);
        var structured=new StackPanel();structured.Children.Add(Caption("Edit gradient stops"));structured.Children.Add(stopPicker);structured.Children.Add(stopFields);structured.Children.Add(stopActions);
        var gradientActions = new WrapPanel();
        gradientActions.Children.Add(addGradient);
        gradientActions.Children.Add(applyGradient);
        gradientActions.Children.Add(removeGradient);
        var gradientHelp = SubText("");
        var gradientEditor = new StackPanel { Margin = new Thickness(0, 4, 0, 6) };
        foreach (var element in new FrameworkElement[]
            { angleLabel, angle, stopsLabel, stops, gradientActions, gradientHelp, structured })
            gradientEditor.Children.Add(element);
        var draft = new StackPanel();
        foreach (var element in new FrameworkElement[] { Caption("Draft JSON"), editor, draftActions, status }) draft.Children.Add(element);
        var side = new StackPanel();
        foreach (var element in new FrameworkElement[] { Caption("Saved themes"), active, library, savedActions,
            Caption("Rename selected saved theme"), savedName, rename,
            Caption("Touch up the draft"), adjustments, gradientEditor, Caption("Draft preview"), preview }) side.Children.Add(element);
        var panel = new NativeSettingsColumnsPanel { MinColumnWidth = 320, MaxColumns = 2, ColumnGap = 16, RowGap = 12 };
        panel.Children.Add(draft);
        panel.Children.Add(side);
        library.Margin = new Thickness(0, 6, 0, 0);

        bool CanSave() => NativeWindow.LiveRecorderAllowed || AppSettings.SaveDisabled;
        bool Persist() => CanSave() && (ThemeFileAccess?.Persist() ?? (!NativeWindow.LiveRecorderAllowed || settings.TrySave()));
        void Refresh(string? preferred = null, bool changed = false)
        {
            var documents = SavedThemes.Normalize(settings.SavedCustomThemes, settings.CustomThemeJson)
                .Select(ThemeResources.ReadSaved).OfType<ThemeDocument>().ToArray();
            library.ItemsSource = documents.Select(d => d.Name).ToArray();
            library.SelectedItem = preferred ?? ThemeResources.ReadSaved(settings.CustomThemeJson)?.Name;
            if (library.SelectedIndex < 0 && documents.Length > 0) library.SelectedIndex = 0;
            if (changed) refreshThemeTiles?.Invoke();
            UpdateActive();
            UpdateButtons();
        }
        void UpdateActive() => active.Text = settings.Theme == "Custom" && ThemeResources.ReadSaved(settings.CustomThemeJson) is { } selected
            ? "Active custom theme: " + selected.Name : "No custom theme active.";
        var previousRefresh = refreshThemeTiles;
        refreshThemeTiles = () => { previousRefresh?.Invoke(); UpdateActive(); };
        void UpdateButtons()
        {
            load.IsEnabled = library.SelectedItem is string;
            select.IsEnabled = delete.IsEnabled = rename.IsEnabled = savedName.IsEnabled = CanSave() && library.SelectedItem is string;
            save.IsEnabled = CanSave();
        }
        void Run(Action action)
        {
            try { action(); }
            catch (Exception ex) when (ex is InvalidDataException or IOException or UnauthorizedAccessException or ArgumentException or System.Runtime.InteropServices.ExternalException)
            { status.Text = ex.Message; }
        }
        // File actions sit in their own card, so their outcome is repeated there.
        void RunFile(Action action)
        {
            Run(action);
            fileStatus.Text = status.Text;
            fileStatus.Visibility = Visibility.Visible;
        }
        async Task RunAsync(Func<Task> action)
        {
            try { await action(); }
            catch (Exception ex) when (ex is InvalidDataException or IOException or UnauthorizedAccessException or ArgumentException or System.Runtime.InteropServices.ExternalException)
            { status.Text = ex.Message; }
        }
        async Task<bool> Confirm(string title, string message, string accept)
        {
            if (ThemeFileAccess is { } fixture) return await fixture.Confirm(title, message, accept);
            return Window.GetWindow(this) is NativeWindow window &&
                await window.ConfirmLibraryOverlayAsync(title, message, accept);
        }
        ThemeDocument Draft() => NativeThemePreferences.Parse(editor.Text);
        ThemeDocument? Selected() => SavedThemes.Normalize(settings.SavedCustomThemes, settings.CustomThemeJson)
            .Select(ThemeResources.ReadSaved).FirstOrDefault(d => d?.Name == library.SelectedItem as string);
        var roleTargets = new Dictionary<ThemeColor, FrameworkElement>();
        FrameworkElement? pulsingTarget = null;

        void StopPulse()
        {
            pulsingTarget?.BeginAnimation(UIElement.OpacityProperty, null);
            pulsingTarget = null;
        }

        void PulseRole()
        {
            StopPulse();
            if (LayoutMotion.ReducedMotion ||
                role.SelectedItem is not ThemeColor color ||
                !roleTargets.TryGetValue(color, out var target))
                return;

            pulsingTarget = target;
            target.BeginAnimation(UIElement.OpacityProperty,
                new DoubleAnimation(1, .65, new Duration(TimeSpan.FromMilliseconds(160)))
                {
                    AutoReverse = true,
                    RepeatBehavior = new RepeatBehavior(2),
                    FillBehavior = FillBehavior.Stop,
                });
        }

        ThemeGradient? GradientFor(ThemeDocument document, ThemeColor color) =>
            document.Gradients.TryGetValue(color, out var gradient) ? gradient : null;

        bool syncingStops=false;
        void SetStop(ThemeGradient? gradient,int selectedIndex=0)
        {
            syncingStops=true;
            try
            {
                structured.Visibility=gradient==null?Visibility.Collapsed:Visibility.Visible;
                stopPicker.ItemsSource=gradient?.Stops.Select((s,i)=>$"Stop {i+1} - {s.Position}%").ToArray()??Array.Empty<string>();
                if(gradient==null)return;
                stopPicker.SelectedIndex=Math.Clamp(selectedIndex,0,gradient.Stops.Length-1);
                var selected=gradient.Stops[stopPicker.SelectedIndex];
                stopPosition.Text=selected.Position.ToString(CultureInfo.InvariantCulture);
                stopOpacity.Text=selected.Opacity.ToString(CultureInfo.InvariantCulture);
                stopColor.Text=ThemePalette.Hex(selected.Color);
                addStop.IsEnabled=gradient.Stops.Length<ThemeGradient.MaxStops;
                removeStop.IsEnabled=gradient.Stops.Length>ThemeGradient.MinStops;
            }
            finally{syncingStops=false;}
        }
        void SyncGradient(ThemeDocument? document)
        {
            bool supported = role.SelectedItem is ThemeColor color && ThemeGradient.Supports(color);
            angle.IsEnabled = stops.IsEnabled = applyGradient.IsEnabled = supported && document != null;
            removeGradient.IsEnabled = addGradient.IsEnabled = false;
            SetStop(null);
            angle.Text = "";
            stops.Text = "";

            if (!supported)
            {
                gradientHelp.Text = "Gradients are available for Background, Surface, ElevatedSurface, and Sidebar.";
                return;
            }

            if (document is null || role.SelectedItem is not ThemeColor selected)
            {
                gradientHelp.Text = "Validate the draft JSON before editing its gradient.";
                return;
            }

            var gradient = GradientFor(document, selected);
            removeGradient.IsEnabled = gradient != null;
            addGradient.IsEnabled=gradient==null;
            SetStop(gradient);
            gradientHelp.Text = gradient is null
                ? "This role is solid. Add a gradient or enter an angle and two to six stops below."
                : "Use the stop controls or edit the raw stop list and apply it. Each action updates the JSON draft.";
            if (gradient is null)
                return;

            angle.Text = gradient.Angle.ToString(CultureInfo.InvariantCulture);
            stops.Text = string.Join(Environment.NewLine, gradient.Stops.Select(stop =>
                FormattableString.Invariant($"{stop.Position} {ThemePalette.Hex(stop.Color)} {stop.Opacity}")));
        }

        static bool TryGradientNumber(string text, out int value) =>
            int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out value);

        void UpdateGradient(bool remove)
        {
            var document = Draft();
            if (role.SelectedItem is not ThemeColor color || !ThemeGradient.Supports(color))
                return;

            var gradients = document.Gradients.ToDictionary(pair => pair.Key, pair => pair.Value);
            if (remove)
            {
                gradients.Remove(color);
            }
            else
            {
                if (!TryGradientNumber(angle.Text.Trim(), out int degrees))
                    throw new InvalidDataException("Enter a gradient angle from 0 to 359 degrees.");

                var parsed = System.Collections.Immutable.ImmutableArray.CreateBuilder<ThemeGradientStop>();
                foreach (var line in stops.Text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                {
                    var fields = line.Split([' ', '\t'], StringSplitOptions.RemoveEmptyEntries);
                    if (fields.Length != 3 ||
                        !TryGradientNumber(fields[0], out int position) ||
                        !ThemePalette.TryParseColor(fields[1], out var stopColor) ||
                        !TryGradientNumber(fields[2], out int opacity))
                        throw new InvalidDataException("Enter each stop as position #RRGGBB opacity.");
                    parsed.Add(new ThemeGradientStop(position, stopColor, opacity));
                }

                var gradient = new ThemeGradient(degrees, parsed.ToImmutable());
                gradient.Validate(color);
                gradients[color] = gradient;
            }

            var updated = document with { Gradients = gradients };
            Load(NativeThemePreferences.Parse(SavedThemes.Encode(updated)));
        }
        void Preview(ThemeDocument document)
        {
            StopPulse();
            roleTargets.Clear();

            var warnings = document.ReadabilityWarnings().ToArray();
            status.Text = warnings.Length == 0
                ? "Valid theme. Preview only until saved."
                : string.Join("\n", warnings);

            bool highContrast = SystemParameters.HighContrast;
            var brushes = NativeThemePreferences.BrushesFor(document, highContrast);

            Brush Paint(ThemeColor color, Brush systemBrush)
            {
                if (highContrast)
                    return systemBrush;
                return GradientFor(document, color) is { } gradient
                    ? gradient.CreateBrush(document.Palette[color])
                    : new SolidColorBrush(document.Palette[color]);
            }

            T Target<T>(ThemeColor color, T element) where T : FrameworkElement
            {
                roleTargets.Add(color, element);
                return element;
            }

            TextBlock SampleText(string text, Brush foreground) =>
                new() { Text = text, Foreground = foreground, TextWrapping = TextWrapping.Wrap };

            Border SampleSurface(ThemeColor color, Brush systemBrush, UIElement content) =>
                Target(color, new Border
                {
                    Background = Paint(color, systemBrush),
                    Padding = new Thickness(6),
                    Margin = new Thickness(0, 0, 0, 4),
                    CornerRadius = new CornerRadius(4),
                    Child = content,
                });

            Button SampleButton(string label, Brush background) =>
                new()
                {
                    Content = label,
                    Background = background,
                    Foreground = brushes["OnAccent"],
                    BorderBrush = brushes["Line"],
                    Margin = new Thickness(0, 0, 4, 4),
                    Padding = new Thickness(6, 3, 6, 3),
                    Focusable = false,
                    IsHitTestVisible = false,
                };

            preview.Background = brushes["Frame"];
            preview.BorderBrush = brushes["Line"];
            preview.BorderThickness = new Thickness(1);
            Target(ThemeColor.Background, preview);

            var body = new StackPanel();
            body.Children.Add(SampleSurface(ThemeColor.Sidebar, SystemColors.ControlBrush,
                SampleText("Clips", brushes["Fg1"])));

            var sample = new StackPanel();
            var title = Target(ThemeColor.PrimaryText, SampleText(document.Name, brushes["Fg1"]));
            title.FontWeight = FontWeights.SemiBold;
            sample.Children.Add(title);
            sample.Children.Add(Target(ThemeColor.SecondaryText, SampleText("Replay · 30 seconds", brushes["Fg2"])));

            var clipTitle = Target(ThemeColor.Border, new TextBox
            {
                Text = "Clip title",
                IsReadOnly = true,
                Focusable = false,
                IsHitTestVisible = false,
                Foreground = brushes["Fg1"],
                Background = brushes["Panel"],
                BorderBrush = brushes["Line"],
                BorderThickness = new Thickness(1),
                Margin = new Thickness(0, 0, 0, 4),
            });
            sample.Children.Add(SampleSurface(ThemeColor.ElevatedSurface, SystemColors.ControlBrush, clipTitle));
            sample.Children.Add(SampleSurface(ThemeColor.Selection, SystemColors.HighlightBrush,
                SampleText("Selected clip", highContrast ? SystemColors.HighlightTextBrush : brushes["Fg1"])));

            var actions = new WrapPanel();
            actions.Children.Add(Target(ThemeColor.Accent, SampleButton("Save clip", brushes["Accent"])));
            var hovered = Target(ThemeColor.AccentHover,
                SampleButton("Save clip", Paint(ThemeColor.AccentHover, SystemColors.HighlightBrush)));
            hovered.ToolTip = "Hovered button";
            AutomationProperties.SetName(hovered, "Save clip, hovered");
            if (highContrast)
                hovered.Foreground = SystemColors.HighlightTextBrush;
            actions.Children.Add(hovered);
            sample.Children.Add(actions);
            sample.Children.Add(Target(ThemeColor.Disabled,
                SampleText("Save unavailable", Paint(ThemeColor.Disabled, SystemColors.GrayTextBrush))));
            body.Children.Add(SampleSurface(ThemeColor.Surface, SystemColors.ControlBrush, sample));

            var signals = new WrapPanel();
            foreach (var (color, label, key) in new[]
            {
                (ThemeColor.Success, "Success", "Ok"),
                (ThemeColor.Warning, "Warning", "Warn"),
                (ThemeColor.Danger, "Error", "Err"),
            })
            {
                var signal = Target(color, SampleText(label, brushes[key]));
                signal.Margin = new Thickness(0, 0, 8, 4);
                signals.Children.Add(signal);
            }
            body.Children.Add(signals);
            body.Children.Add(SampleSurface(ThemeColor.OverlayBackground, SystemColors.WindowBrush,
                SampleText("Delete this clip?", highContrast ? SystemColors.WindowTextBrush : brushes["Fg1"])));

            preview.Child = body;
            name.Text = document.Name;
            if (role.SelectedItem is ThemeColor selected)
            {
                hex.Text = ThemePalette.Hex(document.Palette[selected]);
                swatch.Background=ThemeResources.Frozen(document.Palette[selected]);
            }
            SyncGradient(document);
        }
        bool loadingDraft=false;
        void Load(ThemeDocument document)
        {
            // A canonical programmatic load is one preview update; raw edits preview only when valid.
            loadingDraft = true;
            try { editor.Text = SavedThemes.Encode(document); }
            finally { loadingDraft=false; }
            Preview(document);
        }
        void Applied(bool accepted, string? selected)
        {
            if (accepted) { apply(settings.Theme ?? "Dark"); Refresh(selected, changed: true); }
            status.Text = accepted ? NativeWindow.LiveRecorderAllowed ? "Theme preferences saved." : "Theme applied for this preview session." : "Theme preferences not saved. Previous selection retained.";
            Report("Custom theme", accepted);
        }

        editor.TextChanged += (_, _) =>
        {
            if(loadingDraft)return;
            try { Preview(Draft()); }
            catch(InvalidDataException ex) { status.Text=ex.Message+" Last valid preview retained; active theme unchanged."; }
        };
        library.SelectionChanged += (_, _) => { savedName.Text=library.SelectedItem as string??""; UpdateButtons(); };
        role.SelectionChanged += (_, _) =>
        {
            PulseRole();
            SyncGradient(null);
            Run(() =>
            {
                var document = Draft();
                if (role.SelectedItem is ThemeColor color)
                {
                    hex.Text = ThemePalette.Hex(document.Palette[color]);
                    swatch.Background=ThemeResources.Frozen(document.Palette[color]);
                }
                SyncGradient(document);
            });
        };
        void StoreGradient(ThemeDocument document,ThemeColor color,ThemeGradient gradient,int index=0)
        {
            gradient.Validate(color);
            var gradients=document.Gradients.ToDictionary(pair=>pair.Key,pair=>pair.Value);gradients[color]=gradient;
            Load(document with {Gradients=gradients});SetStop(gradient,index);
        }
        void EditStops(Func<ThemeGradient,int,(ThemeGradient Gradient,int Index)> edit)
        {
            var document=Draft();if(role.SelectedItem is not ThemeColor color||GradientFor(document,color) is not {} gradient)return;
            int index=stopPicker.SelectedIndex;if(index<0||index>=gradient.Stops.Length)return;
            var result=edit(gradient,index);StoreGradient(document,color,result.Gradient,result.Index);
        }
        stopPicker.SelectionChanged+=(_,_)=>
        {
            if(syncingStops||stopPicker.SelectedIndex<0)return;
            Run(()=>{if(role.SelectedItem is ThemeColor color)SetStop(GradientFor(Draft(),color),stopPicker.SelectedIndex);});
        };
        addGradient.Click+=(_,_)=>Run(()=>
        {
            var document=Draft();if(role.SelectedItem is not ThemeColor color||!ThemeGradient.Supports(color)||GradientFor(document,color)!=null)return;
            StoreGradient(document,color,new ThemeGradient(90,[new(0,document.Palette[color],100),new(100,document.Palette[color],35)]));
        });
        addStop.Click+=(_,_)=>Run(()=>EditStops((gradient,index)=>
        {
            if(gradient.Stops.Length>=ThemeGradient.MaxStops)throw new InvalidDataException("Use at most six stops.");
            int largestGap=1,insert=-1,position=0;
            for(int i=0;i<=gradient.Stops.Length;i++)
            {
                int left=i==0?-1:gradient.Stops[i-1].Position;
                int right=i==gradient.Stops.Length?101:gradient.Stops[i].Position;
                if(right-left>largestGap){largestGap=right-left;insert=i;position=left+largestGap/2;}
            }
            if(insert<0)throw new InvalidDataException("No room for another stop.");
            var adjacent=gradient.Stops[Math.Max(0,insert-1)];
            return (gradient with {Stops=gradient.Stops.Insert(insert,adjacent with {Position=position})},insert);
        }));
        removeStop.Click+=(_,_)=>Run(()=>EditStops((gradient,index)=>
        {
            if(gradient.Stops.Length<=ThemeGradient.MinStops)throw new InvalidDataException("Keep at least two stops.");
            var remaining=gradient.Stops.RemoveAt(index);return (gradient with {Stops=remaining},Math.Min(index,remaining.Length-1));
        }));
        void UpdateStop(Color? picked=null)=>EditStops((gradient,index)=>
        {
            if(!TryGradientNumber(stopPosition.Text.Trim(),out int position)||!TryGradientNumber(stopOpacity.Text.Trim(),out int opacity)||
                !ThemePalette.TryParseColor(stopColor.Text,out var color))throw new InvalidDataException("Enter a whole position and opacity, and an opaque #RRGGBB color.");
            return (gradient with {Stops=gradient.Stops.SetItem(index,new(position,picked??color,opacity))},index);
        });
        applyStop.Click+=(_,_)=>Run(()=>UpdateStop());
        pickStop.Click+=(_,_)=>Run(()=>
        {
            if(ThemePalette.TryParseColor(stopColor.Text,out var current)&&Pick(current) is {} chosen)UpdateStop(chosen);
        });
        applyGradient.Click += (_, _) => Run(() => UpdateGradient(remove: false));
        removeGradient.Click += (_, _) => Run(() => UpdateGradient(remove: true));
        load.Click += (_, _) => Run(() => { if (Selected() is { } document) Load(document); });
        select.Click += (_, _) => Run(() => { if (library.SelectedItem is string selected) Applied(NativeThemePreferences.Select(settings, selected, Persist), selected); });
        rename.Click += (_,_)=>Run(()=>
        {
            if(!CanSave()||Selected() is not {} selected)return;
            string requested=savedName.Text.Trim();
            // Rename the saved identity only. An unrelated or dirty draft must survive.
            bool accepted=NativeThemePreferences.Rename(settings,selected.Name,requested,Persist);
            Applied(accepted,accepted?requested:selected.Name);
            if(accepted)
            {
                if(editor.Text==SavedThemes.Encode(selected))Load(selected with{Name=requested});
                status.Text="Saved theme renamed.";
            }
        });
        delete.Click += async (_, _) => await RunAsync(async () =>
        {
            if (Selected() is not {} selected) return;
            string original=SavedThemes.Encode(selected);
            if (!await Confirm("Delete custom theme", $"Delete saved theme '{selected.Name}'? The JSON draft remains available.", "Delete theme")) return;
            if(Selected() is not {} current||SavedThemes.Encode(current)!=original)
            {status.Text="Saved selection changed. Review it before deleting.";return;}
            Applied(NativeThemePreferences.Delete(settings, selected.Name, Persist), null);
        });
        seed.Click += (_, _) => RunFile(() => Load(new ThemeDocument("My theme", ThemePalette.Get(ThemeChoice.Dark))));
        validate.Click += (_, _) => Run(() => Preview(Draft()));
        Color? Pick(Color current)=>ThemeFileAccess is {} fixture?fixture.PickColor?.Invoke(current):NativeThemeColorPicker.Pick(Window.GetWindow(this),current);
        pick.Click+=(_,_)=>Run(()=>
        {
            var document=Draft();if(role.SelectedItem is not ThemeColor color)return;
            if(Pick(document.Palette[color]) is not {} chosen)return;
            var palette=document.Palette.ToDictionary(pair=>pair.Key,pair=>pair.Value);palette[color]=chosen;
            Load(document with{Palette=palette});
        });
        resetDraft.Click+=(_,_)=>Run(()=>Load(new ThemeDocument("My theme",ThemePalette.Get(ThemeChoice.Dark))));
        touch.Click += (_, _) => Run(() =>
        {
            var document = Draft();
            if (role.SelectedItem is not ThemeColor color || !ThemePalette.TryParseColor(hex.Text, out var value))
                throw new InvalidDataException("Enter an opaque #RRGGBB color.");
            var palette = document.Palette.ToDictionary(pair => pair.Key, pair => pair.Value);
            palette[color] = value;
            Load(document with { Name = name.Text, Palette = palette });
        });
        reset.Click += (_, _) => Run(() =>
        {
            var document = Draft();
            if (role.SelectedItem is not ThemeColor color) return;
            var palette = document.Palette.ToDictionary(pair => pair.Key, pair => pair.Value);
            palette[color] = ThemePalette.Get(ThemeChoice.Dark)[color];
            var gradients=document.Gradients.ToDictionary(pair=>pair.Key,pair=>pair.Value);gradients.Remove(color);
            Load(document with { Palette = palette, Gradients=gradients });
        });
        save.Click += async (_, _) => await RunAsync(async () =>
        {
            var document = Draft();
            if (document.ReadabilityWarnings().FirstOrDefault() is { } warning) throw new InvalidDataException(warning);
            var existing = SavedThemes.Normalize(settings.SavedCustomThemes, settings.CustomThemeJson)
                .Select(ThemeResources.ReadSaved).FirstOrDefault(d => string.Equals(d?.Name, document.Name, StringComparison.OrdinalIgnoreCase));
            if (existing != null && SavedThemes.Encode(existing) != SavedThemes.Encode(document))
            {
                string originalDraft=editor.Text;string originalSaved=SavedThemes.Encode(existing);
                if(!await Confirm("Replace custom theme", $"Replace saved theme '{existing.Name}'?", "Replace theme"))return;
                var current=SavedThemes.Normalize(settings.SavedCustomThemes,settings.CustomThemeJson).Select(ThemeResources.ReadSaved)
                    .FirstOrDefault(d=>string.Equals(d?.Name,document.Name,StringComparison.OrdinalIgnoreCase));
                if(editor.Text!=originalDraft||current==null||SavedThemes.Encode(current)!=originalSaved)
                {status.Text="Draft or saved theme changed. Review it before replacing.";return;}
            }
            Applied(NativeThemePreferences.SaveAndSelect(settings, document, Persist), document.Name);
        });
        prompt.Click += (_, _) => RunFile(() =>
        {
            var text = NativeThemePreferences.BuildGenerationPrompt(aesthetic.Text);
            if (ThemeFileAccess is { } fixture) fixture.CopyText(text);
            else System.Windows.Clipboard.SetText(text);
            status.Text = "AI generation prompt copied.";
        });
        string? ChooseImportPath()
        {
            var dialog = new Microsoft.Win32.OpenFileDialog { Filter = "Theme JSON|*.json", CheckFileExists = true };
            return dialog.ShowDialog(Window.GetWindow(this)) == true ? dialog.FileName : null;
        }
        string? ChooseExportPath()
        {
            var dialog = new Microsoft.Win32.SaveFileDialog { Filter = "Theme JSON|*.json", DefaultExt = ".json",
                AddExtension = true, OverwritePrompt = true };
            return dialog.ShowDialog(Window.GetWindow(this)) == true ? dialog.FileName : null;
        }
        import.Click += (_, _) => RunFile(() =>
        {
            var path = ThemeFileAccess is { } fixture ? fixture.ImportPath() : ChooseImportPath();
            if (path is null) { status.Text = "Import canceled."; return; }
            // Parse and validate the complete document before replacing any draft UI.
            using var stream = File.OpenRead(path);
            ThemeDocument document;
            try { document = ThemeDocument.Read(stream); }
            catch (InvalidDataException ex)
            {
                status.Text = ex.Message + " Previous draft and preview retained.";
                return;
            }
            Load(document);
            if (group.Expansion is { } expansion) expansion.IsChecked = true;
        });
        export.Click += (_, _) => RunFile(() =>
        {
            var document = Draft();
            var path = ThemeFileAccess is { } fixture ? fixture.ExportPath() : ChooseExportPath();
            if (path is null) { status.Text = "Export canceled."; return; }
            NativeThemePreferences.Export(path, document);
            status.Text = "Theme JSON exported.";
        });
        Refresh();
        Load(ThemeResources.ReadSaved(settings.CustomThemeJson) ?? new ThemeDocument("My theme", ThemePalette.Get(ThemeChoice.Dark)));
        var expansion = new System.Windows.Controls.Primitives.ToggleButton { Content = "Expand custom editor", HorizontalAlignment = HorizontalAlignment.Left };
        AutomationProperties.SetAutomationId(expansion, "CustomThemeExpansion");
        group.Expansion = expansion;
        panel.Visibility = Visibility.Collapsed;
        expansion.Checked += (_, _) => { panel.Visibility = Visibility.Visible; expansion.Content = "Collapse custom editor"; };
        expansion.Unchecked += (_, _) => { panel.Visibility = Visibility.Collapsed; expansion.Content = "Expand custom editor"; StopPulse(); };
        var customEditor = new StackPanel();
        customEditor.Children.Add(expansion);
        customEditor.Children.Add(panel);
        AddRow(group, customEditor, "Custom theme editor",
            "Draft JSON Validate Preview Save and use Saved themes Load JSON Use saved theme Delete saved theme Rename saved theme Draft theme name Color role Opaque hex Pick color Reset role Reset entire draft Gradient angle Stops Position Opacity");
    }
}
