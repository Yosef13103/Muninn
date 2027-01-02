using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using Muninn.NativeUi;
using Muninn.Recording;
using Muninn.Themes;
using Button = System.Windows.Controls.Button;
using ComboBox = System.Windows.Controls.ComboBox;
using RadioButton = System.Windows.Controls.RadioButton;
using TextBox = System.Windows.Controls.TextBox;

namespace Muninn.Tests;

public sealed partial class NativeSettingsPresentationTests
{
    private static void CommitThemeField(TextBox field, string text)
    {
        field.Text = text;
        field.RaiseEvent(new KeyboardFocusChangedEventArgs(Keyboard.PrimaryDevice, Environment.TickCount, field, null)
        {
            RoutedEvent = Keyboard.LostKeyboardFocusEvent,
        });
    }

    private static void ClickThemeToggle(ToggleButton button, bool value)
    {
        button.IsChecked = value;
        button.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
    }

    [Fact]
    public Task Theme_file_workflow_copies_description_validates_import_exports_atomically_and_rolls_back()=>WithSettings(settings=>
    {
        var before=(settings.Theme,settings.CustomThemeJson,settings.SavedCustomThemes);
        var folder=Path.Combine(Path.GetTempPath(),"w06-theme-"+Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        string import=Path.Combine(folder,"import.json"),export=Path.Combine(folder,"export.json"),persisted=Path.Combine(folder,"settings.json");
        string? copied=null,chosenImport=import,chosenExport=export;
        bool accepted=false,consent=true;
        int commits=0,applies=0,confirmations=0;
        try
        {
            settings.Theme="Dark";settings.CustomThemeJson=null;settings.SavedCustomThemes=[];
            var model=new NativeSettingsModel("Dark",false,1,"Watch",settings.RecordFps,RecordingPresets.FrameRates.ToArray(),"Separate",["Separate"]);
            var view=new NativeSettingsView(model,_=>applies++,_=>{},_=>{},_=>{},_=>{},_=>{});
            view.ThemeFileAccess=new NativeThemeFileAccess(text=>copied=text,()=>chosenImport,()=>chosenExport,()=>
            {
                commits++;
                if(!accepted)return false;
                File.WriteAllText(persisted,settings.ToJson());
                return true;
            },(_,_,_)=>{confirmations++;return Task.FromResult(consent);});
            ApplyTheme(view,"Dark");
            Find<RadioButton>(view,"SettingsCategory:appearance").IsChecked=true;
            var expansion=Find<ToggleButton>(view,"CustomThemeExpansion");
            Assert.False(expansion.IsChecked == true);
            var editor=Find<TextBox>(view,"CustomThemeJson");
            Assert.DoesNotContain(Walk(view), item => item is NativeThemeSample);
            var status=Find<TextBlock>(view,"ThemeFileStatus");
            var draftStatus=Find<TextBlock>(view,"ThemeDraftStatus");
            Find<TextBox>(view,"ThemeAesthetic").Text="Muted violet at dusk\nQuiet charcoal surfaces";
            Click(view,"CopyThemePrompt");
            Assert.NotNull(copied);
            Assert.StartsWith("Requested aesthetic:\nMuted violet at dusk\nQuiet charcoal surfaces",copied);
            Assert.Contains("AccentHover",copied);
            Assert.Contains("2 to 6 stops",copied);
            Assert.Empty(NativeThemePreferences.Parse(copied[copied.IndexOf('{')..]).ReadabilityWarnings());
            Assert.Contains("copied",status.Text);
            Assert.Equal(0,commits);
            Assert.Equal(0,applies);

            var sample=new ThemeDocument("Fixture violet",ThemePalette.Get(ThemeChoice.Dark))
            {
                Gradients=new Dictionary<ThemeColor,ThemeGradient>
                {
                    [ThemeColor.Background]=new(45,[new(0,Colors.Black,0),new(100,Colors.Black,50)])
                }
            };
            var canonical=SavedThemes.Encode(sample);
            File.WriteAllText(import,canonical);
            Click(view,"ImportThemeJson");
            Assert.Equal(canonical,editor.Text);
            var preview=Find<NativeThemeSample>(view,"ThemeDraftPreview");
            Assert.IsType<LinearGradientBrush>(preview.Background);
            Assert.True(expansion.IsChecked == true);
            var angle=Find<TextBox>(view,"ThemeGradientAngle");
            var stops=Find<TextBox>(view,"ThemeGradientStops");
            Assert.Equal("45",angle.Text);
            CommitThemeField(angle,"90");
            stops.Text="0 #000000 0\n40 #000000 25\n100 #000000 50";
            Click(view,"UpdateThemeGradient");
            var gradient=NativeThemePreferences.Parse(editor.Text).Gradients[ThemeColor.Background];
            Assert.Equal(90,gradient.Angle);
            Assert.Equal(3,gradient.Stops.Length);
            Assert.Equal(3,Assert.IsType<LinearGradientBrush>(preview.Background).GradientStops.Count);
            canonical=editor.Text;
            CommitThemeField(angle,"360");
            Assert.Equal(canonical,editor.Text);
            Assert.Equal("Dark",settings.Theme);
            Assert.Equal(0,commits);
            var library=Find<ToggleButton>(view,"SavedCustomThemes");
            Assert.Equal("Saved themes 0",AutomationProperties.GetName(library));
            Assert.Equal("Dark",settings.Theme);

            foreach(string invalid in new[]{"{}",canonical.Replace("\"version\": 2","\"version\": 2, \"version\": 2")})
            {
                File.WriteAllText(import,invalid);
                Click(view,"ImportThemeJson");
                Assert.Equal(canonical,editor.Text);
                Assert.Same(preview,Find<NativeThemeSample>(view,"ThemeDraftPreview"));
                Assert.Contains("retained",status.Text);
                Assert.Empty(settings.SavedCustomThemes);
                Assert.Equal(0,commits);
                Assert.Equal(0,applies);
            }

            File.WriteAllText(export,"previous destination");
            Click(view,"ExportThemeJson");
            using(var stream=File.OpenRead(export)) Assert.Equal(canonical,SavedThemes.Encode(ThemeDocument.Read(stream)));
            var exported=File.ReadAllBytes(export);
            using(var locked=new FileStream(export,FileMode.Open,FileAccess.Read,FileShare.Read))
            {
                Click(view,"ExportThemeJson");
                Assert.DoesNotContain("exported",status.Text,StringComparison.OrdinalIgnoreCase);
                Assert.Equal(exported,File.ReadAllBytes(export));
            }
            Assert.Empty(Directory.GetFiles(folder,"*.tmp"));
            editor.Text="{}";
            Click(view,"ExportThemeJson");
            Assert.Equal(exported,File.ReadAllBytes(export));
            Click(view,"SaveCustomTheme");
            Assert.Equal(0,commits);
            editor.Text=canonical;
            Click(view,"PreviewThemeJson");

            Click(view,"SaveCustomTheme");
            Assert.Equal(1,commits);
            Assert.Equal(0,applies);
            Assert.Equal("Dark",settings.Theme);
            Assert.Null(settings.CustomThemeJson);
            Assert.Empty(settings.SavedCustomThemes);
            Assert.Equal(canonical,editor.Text);
            Assert.Contains("not saved",draftStatus.Text);
            accepted=true;
            Click(view,"SaveCustomTheme");
            Assert.Equal(2,commits);
            Assert.Equal(1,applies);
            Assert.Equal("Custom",settings.Theme);
            Assert.Equal("Draft matches active theme",Find<TextBlock>(view,"ThemePreviewMode").Text);
            var loaded=AppSettings.Parse(File.ReadAllText(persisted));
            Assert.Equal("Custom",loaded.Theme);
            Assert.Equal(canonical,loaded.CustomThemeJson);
            Assert.Single(loaded.SavedCustomThemes);
            var cardHost=Find<NativeCustomThemeCard>(view,"CustomThemeDropArea");
            var active=NativeThemePreferences.BrushesFor(NativeThemePreferences.Parse(canonical));
            if (!SystemParameters.HighContrast)
                foreach (var (cardRole, token) in new[]{("Control","Raised"),("Input","Sunken"),("Accent","Accent"),("Ink","Fg1")})
                    Assert.Equal(active[token].ToString(),cardHost.Resources["ThemeCard"+cardRole].ToString());

            // Existing-name edits ask for consent before applying; the old file
            // and active theme remain unchanged on cancellation.
            var role=Find<ComboBox>(view,"ThemeColorRole");
            role.SelectedItem=ThemeColor.Border;
            CommitThemeField(Find<TextBox>(view,"ThemeColorHex"),"#777777");
            Assert.NotEqual(canonical,editor.Text);
            consent=false;
            Click(view,"SaveCustomTheme");
            Assert.Equal(1,confirmations);
            Assert.Equal(2,commits);
            Assert.Equal(canonical,settings.CustomThemeJson);
            consent=true;
            Click(view,"SaveCustomTheme");
            Assert.Equal(2,confirmations);
            Assert.Equal(3,commits);
            Assert.Equal(editor.Text,settings.CustomThemeJson);
            Click(view,"ResetThemeColor");
            Assert.Equal(ThemePalette.Get(ThemeChoice.Dark)[ThemeColor.Border],NativeThemePreferences.Parse(editor.Text).Palette[ThemeColor.Border]);
            Assert.NotEqual(editor.Text,settings.CustomThemeJson);
            library.IsChecked=true;
            Click(view,"LoadSavedTheme");
            Assert.Equal(settings.CustomThemeJson,editor.Text);

            // Reconstruct the Settings controls with the committed document.
            var reopened=View();
            reopened.SelectFromShell("appearance");
            Assert.Equal("Saved themes 1",AutomationProperties.GetName(Find<ToggleButton>(reopened,"SavedCustomThemes")));
            Assert.Equal(settings.CustomThemeJson,Find<TextBox>(reopened,"CustomThemeJson").Text);
            chosenImport=null;chosenExport=null;
            Click(view,"ImportThemeJson");Assert.Contains("canceled",status.Text);
            Click(view,"ExportThemeJson");Assert.Contains("canceled",status.Text);
            Assert.Equal(3,commits);

            // Measure and render the actual themed cards in their native Settings
            // workspace, including controls below the initial scroll viewport.
            foreach(var (theme,width) in new[]{("Dark",1200),("Light",800)})
            {
                ApplyTheme(view,theme);
                NativeThemeCardLayout.ApplyColors(Find<NativeCustomThemeCard>(view,"CustomThemeDropArea"),theme);
                Arrange(view,width);
                var page=Find<StackPanel>(view,"SettingsPage");
                foreach(var (id,label,required) in new[]{
                    ("ThemeAesthetic","ai",new[]{"ThemeAesthetic","CopyThemePrompt","ImportThemeJson","ExportThemeJson"}),
                    ("ThemeDraftPreview","draft",new[]{"ThemeAdvancedJson","ThemeDraftPreview","ResetThemeColor","SaveCustomTheme"})})
                {
                    var control=Find<FrameworkElement>(view,id);
                    FrameworkElement card=control;
                    while(VisualTreeHelper.GetParent(card) is FrameworkElement parent)
                    {
                        card=parent;
                        if(parent is Border border && border.CornerRadius.TopLeft==12)break;
                    }
                    Assert.IsType<Border>(card);
                    Assert.InRange(card.ActualWidth,300,900);
                    foreach(var requiredId in required)
                    {
                        var item=Find<FrameworkElement>(view,requiredId);
                        Assert.True(VisibleLayout(item),$"{theme}/{requiredId}");
                        var bounds=Bounds(item,card);
                        Assert.True(bounds.Left>=-1&&bounds.Right<=card.ActualWidth+1&&bounds.Bottom<=card.ActualHeight+1,
                            $"{theme}/{requiredId}: {bounds}, {card.RenderSize}");
                    }
                    Render(card,$"w06-theme-card-{label}-{theme.ToLowerInvariant()}",
                        (int)Math.Ceiling(card.ActualWidth),(int)Math.Ceiling(card.ActualHeight));
                }
                Render(view,$"w06-appearance-{theme.ToLowerInvariant()}",width);
            }
        }
        finally
        {
            (settings.Theme,settings.CustomThemeJson,settings.SavedCustomThemes)=before;
            Directory.Delete(folder,true);
        }
    });

    [Fact]
    public Task Theme_clipboard_and_both_file_drop_targets_load_only_validated_drafts()=>WithSettings(settings=>
    {
        var before=(settings.Theme,settings.CustomThemeJson,settings.SavedCustomThemes);
        string folder=Path.Combine(Path.GetTempPath(),"theme-transport-"+Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            settings.Theme="Dark";settings.CustomThemeJson=null;settings.SavedCustomThemes=[];
            string path=Path.Combine(folder,"theme.json"),export=Path.Combine(folder,"export.json");
            var sample=new ThemeDocument("Midnight Web transport fixture",ThemePalette.Get(ThemeChoice.Dark))
            {
                Gradients=new Dictionary<ThemeColor,ThemeGradient>
                {
                    [ThemeColor.Background]=new(45,[new(0,Colors.Black,0),new(100,Colors.Black,50)])
                }
            };
            string raw=SavedThemes.Encode(sample);
            File.WriteAllText(path,raw);
            var clipboard=new System.Windows.DataObject();
            int commits=0,applies=0;
            var model=new NativeSettingsModel("Dark",false,1,"Watch",settings.RecordFps,RecordingPresets.FrameRates.ToArray(),"Separate",["Separate"]);
            var view=new NativeSettingsView(model,_=>applies++,_=>{},_=>{},_=>{},_=>{},_=>{});
            view.ThemeFileAccess=new NativeThemeFileAccess(
                text=>clipboard.SetData(System.Windows.DataFormats.UnicodeText,text,false),
                ()=>path,()=>export,()=>{commits++;return true;},(_,_,_)=>Task.FromResult(true),
                ReadText:()=>clipboard.GetData(System.Windows.DataFormats.UnicodeText,false) as string);
            ApplyTheme(view,"Dark");
            Find<RadioButton>(view,"SettingsCategory:appearance").IsChecked=true;
            var editor=Find<TextBox>(view,"CustomThemeJson");
            var area=Find<FrameworkElement>(view,"CustomThemeDropArea");
            var status=Find<TextBlock>(view,"ThemeFileStatus");
            var expansion=Find<ToggleButton>(view,"CustomThemeExpansion");
            void Drop(FrameworkElement target,string[] files,bool accepted)
            {
                var data=new System.Windows.DataObject(System.Windows.DataFormats.FileDrop,files);
                var constructor=typeof(System.Windows.DragEventArgs).GetConstructor(BindingFlags.Instance|BindingFlags.NonPublic,null,
                    [typeof(System.Windows.IDataObject),typeof(System.Windows.DragDropKeyStates),typeof(System.Windows.DragDropEffects),typeof(DependencyObject),typeof(Point)],null)!;
                System.Windows.DragEventArgs Args(RoutedEvent routedEvent)
                {
                    var args=(System.Windows.DragEventArgs)constructor.Invoke([data,System.Windows.DragDropKeyStates.LeftMouseButton,System.Windows.DragDropEffects.Copy,target,new Point()]);
                    args.RoutedEvent=routedEvent;
                    return args;
                }
                var over=Args(System.Windows.DragDrop.PreviewDragOverEvent);
                target.RaiseEvent(over);
                Assert.True(over.Handled);
                Assert.Equal(files.Length==1 && Path.GetExtension(files[0])==".json" ? System.Windows.DragDropEffects.Copy : System.Windows.DragDropEffects.None,over.Effects);
                var drop=Args(System.Windows.DragDrop.PreviewDropEvent);
                target.RaiseEvent(drop);
                Assert.True(drop.Handled);
                Assert.Equal(accepted?System.Windows.DragDropEffects.Copy:System.Windows.DragDropEffects.None,drop.Effects);
            }
            Drop(area,[path],true);
            Assert.True(expansion.IsChecked == true);
            Assert.Equal(raw,editor.Text);
            Find<Expander>(view,"ThemeAdvancedJson").IsExpanded=true;
            Arrange(view,1212);
            editor.Text=SavedThemes.Encode(sample with{Name="Other draft"});
            Drop(editor,[path],true);
            Assert.Equal(raw,editor.Text);
            Click(view,"CopyThemeJson");
            Assert.Equal(raw,clipboard.GetData(System.Windows.DataFormats.UnicodeText,false));
            editor.Text="{}";
            Click(view,"PasteThemeJson");
            Assert.Equal(raw,editor.Text);
            string damaged=string.Join("\\\r\n",raw.Split('\n').Select(line=>
                line.StartsWith("  ",StringComparison.Ordinal)?"&#x20;&#x20;"+line[2..]:line));
            clipboard.SetData(System.Windows.DataFormats.UnicodeText,damaged,false);
            Click(view,"PasteThemeJson");
            Assert.Equal(raw,editor.Text);
            Assert.Contains("Recovered",status.Text);
            editor.Text=damaged;
            Click(view,"RecoverThemeJson");
            Assert.Equal(raw,editor.Text);
            Click(view,"ExportThemeJson");
            Assert.Equal(raw,File.ReadAllText(export));
            Assert.Equal(0,commits);
            Assert.Equal(0,applies);
            Click(view,"SaveCustomTheme");
            Assert.Equal(raw,settings.CustomThemeJson);
            Assert.Equal(1,commits);
            Assert.Equal(1,applies);
            var active=settings.ToJson();
            foreach(string invalid in new[]{"{}",raw.Replace("\"version\": 2","\"version\": 99"),raw.Replace("#181A1F","#bad"),
                raw.Replace("\"angle\": 45","\"angle\": 360")})
            {
                File.WriteAllText(path,invalid);
                Find<Expander>(view,"ThemeAdvancedJson").IsExpanded=true;
                Arrange(view,1212);
                Drop(editor,[path],false);
                Assert.Equal(raw,editor.Text);
                clipboard.SetData(System.Windows.DataFormats.UnicodeText,invalid,false);
                Click(view,"PasteThemeJson");
                Assert.Equal(raw,editor.Text);
                Assert.Equal(active,settings.ToJson());
            }
            Drop(area,[Path.Combine(folder,"not-a-theme.txt")],false);
            Drop(area,[path,export],false);
            Assert.Equal(raw,editor.Text);
            Assert.Equal(active,settings.ToJson());
            Assert.Equal(1,commits);
            Assert.Equal(1,applies);
        }
        finally
        {
            (settings.Theme,settings.CustomThemeJson,settings.SavedCustomThemes)=before;
            Directory.Delete(folder,true);
        }
    });

    [Fact]
    public Task Theme_designer_renames_saved_identity_and_edits_gradient_without_losing_draft()=>WithSettings(settings=>
    {
        var before=(settings.Theme,settings.CustomThemeJson,settings.SavedCustomThemes);
        string path=AppSettings.FilePath;
        Assert.StartsWith(Path.GetFullPath(Path.GetTempPath()),Path.GetFullPath(path),StringComparison.OrdinalIgnoreCase);
        byte[]? original=File.Exists(path)?File.ReadAllBytes(path):null;
        var a=new ThemeDocument("First",ThemePalette.Get(ThemeChoice.Dark));
        var b=a with{Name="Second"};
        Color? picked=Colors.Black;int saves=0,applies=0;bool reject=false;
        string? requested=null;
        try
        {
            settings.Theme="Dark";settings.CustomThemeJson=null;settings.SavedCustomThemes=[];
            Assert.True(NativeThemePreferences.SaveAndSelect(settings,a,()=>true));
            Assert.True(NativeThemePreferences.SaveAndSelect(settings,b,()=>true));
            var model=new NativeSettingsModel("Custom",false,1,"Watch",settings.RecordFps,RecordingPresets.FrameRates.ToArray(),"Separate",["Separate"]);
            var view=new NativeSettingsView(model,_=>applies++,_=>{},_=>{},_=>{},_=>{},_=>{});
            view.ThemeFileAccess=new NativeThemeFileAccess(_=>{},()=>null,()=>null,()=>
            {
                saves++;
                if(reject)return false;
                AppSettings.SaveDisabled=false;
                try{return settings.TrySave();}finally{AppSettings.SaveDisabled=true;}
            },(_,_,_)=>Task.FromResult(true),_=>picked,RenameText:_=>requested);
            ApplyTheme(view,"Dark");
            Find<RadioButton>(view,"SettingsCategory:appearance").IsChecked=true;
            Find<ToggleButton>(view,"CustomThemeExpansion").IsChecked=true;
            var editor=Find<TextBox>(view,"CustomThemeJson");
            var preview=Find<Border>(view,"ThemeDraftPreview");
            var library=Find<ToggleButton>(view,"SavedCustomThemes");
            library.IsChecked=true;
            var status=Find<TextBlock>(view,"ThemeDraftStatus");
            void Rename(string saved, string to)
            {
                requested=to;
                var button=Walk(view).OfType<Button>().Single(b=>AutomationProperties.GetName(b)=="Rename "+saved);
                button.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            }
            var unrelated=SavedThemes.Encode(a with{Name="Unrelated draft"});
            editor.Text=unrelated;
            Click(view,"PreviewThemeJson");
            Assert.Contains("loaded into the draft",status.Text);
            Rename("First","Second");
            Assert.Contains("already uses",status.Text);Assert.Equal(0,saves);
            reject=true;Rename("First"," First renamed ");
            Assert.Equal(1,saves);Assert.Equal("Second",ThemeResources.ReadSaved(settings.CustomThemeJson)!.Name);
            Assert.Contains("First",settings.SavedCustomThemes.Select(ThemeResources.ReadSaved).Select(d=>d!.Name));
            Assert.Equal(0,applies);Assert.Equal(unrelated,editor.Text);
            reject=false;Rename("First","First renamed");
            Assert.Contains(Walk(view),item=>AutomationProperties.GetName(item)=="Rename First renamed");
            Assert.Equal("Second",ThemeResources.ReadSaved(settings.CustomThemeJson)!.Name);
            Assert.Equal(unrelated,editor.Text);
            Rename("Second","Active renamed");
            var loaded=AppSettings.Parse(File.ReadAllText(path));
            Assert.Equal("Active renamed",ThemeResources.ReadSaved(loaded.CustomThemeJson)!.Name);
            Assert.Equal(new[]{"Active renamed","First renamed"},loaded.SavedCustomThemes.Select(ThemeResources.ReadSaved).Select(d=>d!.Name).Order().ToArray());
            Assert.Equal(unrelated,editor.Text);
            int savedCount=saves;
            var role=Find<ComboBox>(view,"ThemeColorRole");role.SelectedItem=ThemeColor.Background;
            ClickThemeToggle(Find<ToggleButton>(view,"AddThemeGradient"),true);
            ThemeGradient Gradient()=>NativeThemePreferences.Parse(editor.Text).Gradients[ThemeColor.Background];
            Assert.Equal(2,Gradient().Stops.Length);
            Assert.IsType<LinearGradientBrush>(preview.Background);
            Click(view,"AddThemeStop");Assert.Equal(3,Gradient().Stops.Length);
            var picker=Find<ComboBox>(view,"ThemeStopPicker");
            Assert.Equal(1,picker.SelectedIndex);
            CommitThemeField(Find<TextBox>(view,"ThemeStopPosition"),"40");
            CommitThemeField(Find<TextBox>(view,"ThemeStopOpacity"),"25");
            CommitThemeField(Find<TextBox>(view,"ThemeStopColor"),"#000000");
            Assert.Equal(40,Gradient().Stops[1].Position);Assert.Equal(25,Gradient().Stops[1].Opacity);
            Assert.Equal(3,Assert.IsType<LinearGradientBrush>(preview.Background).GradientStops.Count);
            var valid=editor.Text;CommitThemeField(Find<TextBox>(view,"ThemeStopPosition"),"100");
            Assert.Equal(valid,editor.Text);Assert.Contains("increase",status.Text);
            picked=Color.FromRgb(12,12,12);Click(view,"PickThemeStopColor");
            Assert.Equal(picked.Value,Gradient().Stops[1].Color);
            Click(view,"RemoveThemeStop");Assert.Equal(2,Gradient().Stops.Length);
            Assert.False(Find<Button>(view,"RemoveThemeStop").IsEnabled);
            Click(view,"RemoveThemeStop");Assert.Equal(2,Gradient().Stops.Length);
            picked=Color.FromRgb(10,10,10);Click(view,"PickThemeColor");
            Assert.Equal(picked.Value,NativeThemePreferences.Parse(editor.Text).Palette[ThemeColor.Background]);
            Assert.Equal(picked.Value,Assert.IsType<SolidColorBrush>(Find<Border>(view,"ThemeColorSwatch").Background).Color);
            picked=null;valid=editor.Text;Click(view,"PickThemeColor");Assert.Equal(valid,editor.Text);
            Arrange(view,1212);
            var oldChild=preview.Child;editor.Text="{}";
            Assert.Same(oldChild,preview.Child);
            Assert.False(Find<Button>(view,"SaveCustomTheme").IsEnabled);
            editor.Text=valid;
            Assert.Same(oldChild,preview.Child);
            Assert.True(Find<Button>(view,"SaveCustomTheme").IsEnabled);
            var scroll=Find<ScrollViewer>(view,"SettingsContentScroll");scroll.ScrollToVerticalOffset(500);Arrange(view,1212);
            Render(view,"theme-structured-gradient",1212);
            Click(view,"ResetThemeColor");Assert.Empty(NativeThemePreferences.Parse(editor.Text).Gradients);
            Assert.Equal(a.Palette[ThemeColor.Background],NativeThemePreferences.Parse(editor.Text).Palette[ThemeColor.Background]);
            Click(view,"ResetThemeDraft");Assert.Equal("My theme",NativeThemePreferences.Parse(editor.Text).Name);
            Assert.Equal(savedCount,saves);Assert.Equal("Active renamed",ThemeResources.ReadSaved(settings.CustomThemeJson)!.Name);
            Assert.Equal(2,settings.SavedCustomThemes.Length);
        }
        finally
        {
            (settings.Theme,settings.CustomThemeJson,settings.SavedCustomThemes)=before;
            AppSettings.SaveDisabled=true;
            if(original==null){if(File.Exists(path))File.Delete(path);}else File.WriteAllBytes(path,original);
        }
    });

    [Fact]
    public Task Workspace_sizing_changes_actual_shared_controls_outside_settings_and_reopens()=>WithSettings(settings=>
    {
        var previous=settings.NativeSettingsScale;
        NativeWindow? window=null,reopened=null;
        const BindingFlags flags=BindingFlags.Instance|BindingFlags.NonPublic;
        try
        {
            settings.NativeSettingsScale=new(100,100);
            window=new NativeWindow();
            var open=typeof(NativeWindow).GetMethod("ShowNativeWorkspaceAsync",flags)!;
            Assert.True(((Task)open.Invoke(window,["Settings"])!).IsCompletedSuccessfully);
            var workspace=(ContentControl)window.FindName("OtherWorkspace");
            var content=(Border)window.FindName("ContentPanel");
            var view=(NativeSettingsView)workspace.Content;
            // Ordinary controls use the actual shared workspace resources, not a global transform.
            var probe=new Button{Content="Ordinary action"};
            probe.SetResourceReference(FrameworkElement.StyleProperty,"StandardButton");
            var editorButton=new Button{Content="Edit action"};
            editorButton.SetResourceReference(FrameworkElement.StyleProperty,"EdSmallButton");
            var panel=new StackPanel();panel.Children.Add(probe);panel.Children.Add(editorButton);
            Find<RadioButton>(view,"SettingsCategory:appearance").IsChecked=true;
            var text=Find<ComboBox>(view,"SettingsTextScale");var controls=Find<ComboBox>(view,"SettingsControlScale");
            text.SelectedItem=125;controls.SelectedItem=115;
            Assert.Equal(new InterfaceScale(125,115),settings.NativeSettingsScale);
            Assert.Equal(16.25,(double)content.Resources["FontBody"],6);
            Assert.Equal(36.8,(double)content.Resources["NativeSettingsHeight32"],6);
            Assert.Equal(13,(double)window.FindResource("FontBody"),6);
            var originalTransform=((FrameworkElement)window.FindName("Root")).LayoutTransform;
            workspace.Content=panel;Arrange((FrameworkElement)window.Content,1212);
            Assert.Equal(16.25,probe.FontSize,6);Assert.Equal(36.8,probe.Height,6);
            Assert.Equal(15,editorButton.FontSize,6);Assert.Equal(29.9,editorButton.Height,6);
            Assert.Same(originalTransform,((FrameworkElement)window.FindName("Root")).LayoutTransform);
            reopened=new NativeWindow();
            var next=(Border)reopened.FindName("ContentPanel");
            Assert.Equal(16.25,(double)next.Resources["FontBody"],6);
            Assert.Equal(36.8,(double)next.Resources["NativeSettingsHeight32"],6);
            Assert.True(((Task)open.Invoke(window,["Settings"])!).IsCompletedSuccessfully);
            var nextView=(NativeSettingsView)workspace.Content;
            Click(nextView,"SettingsScaleReset");
            Assert.Equal(new InterfaceScale(100,100),settings.NativeSettingsScale);
            Assert.Equal(13d,(double)content.Resources["FontBody"],6);
            Assert.Equal(32d,(double)content.Resources["NativeSettingsHeight32"],6);
        }
        finally
        {
            if(window!=null)typeof(NativeWindow).GetMethod("DisposeWindow",flags)!.Invoke(window,null);
            if(reopened!=null)typeof(NativeWindow).GetMethod("DisposeWindow",flags)!.Invoke(reopened,null);
            settings.NativeSettingsScale=previous;
        }
    });

    [Fact]
    public Task Native_gallery_presets_and_custom_zoom_roundtrip_through_actual_settings_workspace()=>WithSettings(settings=>
    {
        var previous=settings.GalleryThumbnailWidth;
        NativeWindow? window=null;
        const BindingFlags flags=BindingFlags.Instance|BindingFlags.NonPublic;
        try
        {
            settings.GalleryThumbnailWidth=540;
            window=new NativeWindow();
            var type=typeof(NativeWindow);
            var custom=type.GetField("customGalleryWidth",flags)!;
            var size=type.GetField("size",flags)!;
            var open=type.GetMethod("ShowNativeWorkspaceAsync",flags)!;
            var page=type.GetField("page",flags)!;
            var zoom=type.GetMethod("ZoomGalleryWheel",flags)!;
            var settle=type.GetMethod("StopGalleryZoom",flags)!;
            var requested=type.GetField("requestedGalleryWidth",flags)!;
            Assert.Equal(540,custom.GetValue(window));
            void OpenSettings()
            {
                var task=(Task)open.Invoke(window,["Settings"])!;
                Assert.True(task.IsCompletedSuccessfully);
            }
            ComboBox Picker()=>Find<ComboBox>((DependencyObject)((ContentControl)window.FindName("OtherWorkspace")).Content,"Thumbnailsize");
            OpenSettings();
            Assert.Contains("Custom (540 DIP)",((ComboBoxItem)Picker().SelectedItem).Content.ToString());
            foreach(var (index,stored,key) in new[]{(0,220,"S"),(1,440,"M"),(2,660,"L")})
            {
                Picker().SelectedIndex=index;
                Assert.Equal(stored,settings.GalleryThumbnailWidth);
                Assert.Equal(key,size.GetValue(window));
                Assert.Null(custom.GetValue(window));
                Assert.Equal(index,Picker().SelectedIndex);
            }
            // Existing wheel algorithm reserves all three exact preset encodings.
            page.SetValue(window,"Clips");
            type.GetField("loading",flags)!.SetValue(window,false);
            type.GetField("displayedGalleryWidth",flags)!.SetValue(window,400d);
            zoom.Invoke(window,[120]);
            Assert.Equal(441,requested.GetValue(window)); // actual reused helper skips 440
            settle.Invoke(window,[true]);
            Assert.Equal(441,settings.GalleryThumbnailWidth);
            Assert.Equal(441,custom.GetValue(window));
            OpenSettings();
            Assert.Contains("Custom (441 DIP)",((ComboBoxItem)Picker().SelectedItem).Content.ToString());
            Assert.Equal(441,AppSettings.Parse(settings.ToJson()).GalleryThumbnailWidth);

            // Rejected preset callback leaves the exact custom value selected.
            var model=new NativeSettingsModel("Dark",false,1,"Watch",settings.RecordFps,RecordingPresets.FrameRates.ToArray(),"Separate",["Separate"]);
            var rejected=new NativeSettingsView(model,_=>{},_=>{},_=>{},_=>{},_=>{},_=>{},
                getThumbnailSize:()=>"M",setThumbnailSize:_=>{});
            ApplyTheme(rejected,"Dark");
            var combo=Find<ComboBox>(rejected,"Thumbnailsize");
            combo.SelectedIndex=0;
            Assert.Equal(441,settings.GalleryThumbnailWidth);
            Assert.Contains("Custom (441 DIP)",((ComboBoxItem)combo.SelectedItem).Content.ToString());
        }
        finally
        {
            if(window!=null)typeof(NativeWindow).GetMethod("DisposeWindow",flags)!.Invoke(window,null);
            settings.GalleryThumbnailWidth=previous;
        }
    });
}
