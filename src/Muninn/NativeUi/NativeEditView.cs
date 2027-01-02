using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using Muninn.Media;
using Muninn.Web;

namespace Muninn.NativeUi;

/// <summary>Adaptive tiers for the clip view, mirroring the approved .w-1440 / .w-1100 / .w-900 rules.</summary>
internal enum EditorTier { Wide, Medium, Compact }

/// <summary>
/// One edit selection shared by Quick edit and Advanced; core validates and persists it.
/// Surfaces: the Quick footer, the Advanced timeline card (original Muninn ruler, In/Out editor and
/// stem rows with aligned waveform lanes) and the Advanced inspector.
/// </summary>
internal sealed partial class NativeEditView : IDisposable
{
    internal const double HeaderWidth=224,CompactHeaderWidth=168,StemRow=54,MinStemRow=34;
    private readonly EditSourceInfo source;
    private readonly NativeLibrarySession session;
    private readonly WebEditorService? standaloneEditor;
    private readonly string id;
    private readonly CancellationTokenSource life;
    private readonly TimelineModel model=new();
    private readonly NativeTimeline quickRuler,advancedRuler;
    private readonly List<NativeWaveformLane> lanes=new();
    private readonly List<Grid> stemRows=new();
    private readonly List<(RowDefinition Row,Grid Head,Button Header,NativeExternalSoundLane Lane)> soundRows=new();
    private ComboBox? soundPicker;

    private readonly Stack<EditSelection> undo=new(),redo=new();
    private readonly List<Action> syncControls=new();
    private readonly List<Action<EditorTier>> tierRules=new();
    private readonly HashSet<int> soloTracks=new(),soloSounds=new();
    // Completed source envelopes belong to the current edit selection, not the visible mode.
    private readonly Dictionary<EditorSound,float[]> soundWaves=new();
    private readonly HashSet<EditorSound> visibleSoundWaves=new();
    private EditorSound[] requestedSoundWaves=[];
    private CancellationTokenSource? soundWaveCancellation;
    private Task? soundWaveTask;
    private bool AnySolo=>soloTracks.Count!=0||soloSounds.Count!=0;
    private EditSelection selection;
    private bool disposed,syncing,restoring,wavesRequested,showAdvanced,previewEdits,tierApplied;
    private float[][] loadedWaves=[];
    private EditorTier tier=EditorTier.Wide;
    private MediaRange[] displayedParts=[];
    private int displayedPart=-1;
    private readonly string[] stemIcons;
    private readonly string[] stemShort;
    internal int WaveCount=>loadedWaves.Count(w=>w.Length>0);
    internal event Action? Changed,HistoryChanged,ResetRequested,EditDetails,RangeSelectionChanged,EditVideoCrop,ChooseSoundRequested;
    /// <summary>Interactive seek from the ruler, stem lanes or In/Out commits: (seconds, final).</summary>
    internal event Action<double,bool>? Scrub;
    internal event Action<double>? AddBookmarkRequested;
    internal event Action<string[],double>? SoundsDropped;
    internal event Action<bool>? Preview;
    internal event Action<string>? Report;
    internal EditSelection Selection=>selection;
    internal EditorParts Parts=>selection.NativeParts!;
    internal EditSelection PreviewSelection => SinglePreview with {
        PreviewCanvas = !SeparateOutputs && Parts.Parts.Length > 1 ? Parts.Canvas(source.Width,source.Height) : null };
    private EditSelection SinglePreview
    {
        get
        {
            if(!AnySolo)
            {
                // An excluded sound must not contribute even a silent input to
                // the preview mixer: export omits it rather than mixing silence.
                var audible=selection.ExternalSounds.Any(s=>s.Muted)?
                    selection.WithSounds(selection.ExternalSounds.Where(s=>!s.Muted)):selection;
                return Parts.Single(audible,SelectedPart);
            }
            // Original Muninn audition semantics: solo takes precedence over
            // inclusion, but never modifies the saved gain or export selection.
            var preview=selection with{Tracks=source.Tracks.Where(t=>soloTracks.Contains(t.Index))
                .Select(t=>selection.Tracks.SingleOrDefault(s=>s.Index==t.Index)??
                    new EditTrack(t.Index,selection.DisabledTrackGains.GetValueOrDefault(t.Index,1))).ToArray()};
            if(selection.Sounds==null&&soloSounds.Contains(0))return Parts.Single(preview,SelectedPart);
            var rows=EditorSound.Lanes(selection.ExternalSounds);
            return Parts.Single(preview.WithSounds(rows.Where((_,i)=>soloSounds.Contains(i)).SelectMany(r=>r)
                .Select(i=>selection.ExternalSounds[i] with{Muted=false})),SelectedPart);
        }
    }
    internal bool SeparateOutputs=>selection.Ranges.Length>1&&separate.IsChecked==true;
    internal void SetSeparateOutputs(bool value){if(value)separate.IsChecked=true;else combined.IsChecked=true;RefreshEstimate();}
    internal bool CanUndo=>undo.Count>0;
    internal bool CanRedo=>redo.Count>0;
    internal int SelectedPart=>Math.Clamp(model.Selected,0,Math.Max(0,selection.Ranges.Length-1));
    internal MediaRange SelectedRange=>selection.Ranges[SelectedPart];
    internal bool PreviewingEdits=>previewEdits;
    internal TimelineModel Timeline=>model;
    internal bool Gesturing=>quickRuler.Gesturing||advancedRuler.Gesturing||lanes.Any(l=>l.Scrubbing)||soundRows.Any(r=>r.Lane.Gesturing);

    /// <summary>Quick edit footer (.qe-bottom with the original ruler).</summary>
    internal FrameworkElement QuickFooter{get;}
    /// <summary>Slot at the start of the first Quick row for the clip view's play button and clock.</summary>
    internal ContentControl QuickLead{get;}=new(){Focusable=false,VerticalAlignment=VerticalAlignment.Center};
    /// <summary>Advanced timeline card: In/Out editor, ruler and stem rows.</summary>
    internal FrameworkElement AdvancedTimeline{get;}
    /// <summary>Advanced inspector (.insp): tab strip and scrolling body.</summary>
    internal FrameworkElement Inspector{get;}

    private readonly RadioButton separate=new(),combined=new();
    private readonly TextBox customRatio=new(){Text="4:3"};
    private readonly TextBlock soundStatus=new(){FontSize=12,TextWrapping=TextWrapping.Wrap};
    private readonly TextBlock multiNote=new(),estimate=new(),aspectLabel=new(),audioHeader=new();
    private readonly List<(TextBox In,TextBox Out,TextBlock Length)> inOutEditors=new();
    private readonly StackPanel exportParts=new(),partList=new();
    private readonly Dictionary<string,RadioButton> tabs=new();
    private readonly ContentControl tabBody=new(){Focusable=false};
    private readonly ToggleButton previewToggle=new(),quickPreviewToggle=new(),snapToggle=new();
    private readonly Button removePart=new(),removeAdvanced=new(),addQuick=new(),addAdvanced=new();
    private readonly StackPanel optionsPanel=new(){Visibility=Visibility.Collapsed};
    private readonly Border sizeCaps=new();
    private readonly Dictionary<string,RadioButton> qualityChoices=new(),formatChoices=new(),capChoices=new(),aspectChoices=new(),positionChoices=new();
    private readonly RadioButton qualityHigh=new(),qualitySize=new();
    private readonly ComboBox encoderChoice=new(){DisplayMemberPath="Label",SelectedValuePath="Id"};
    private IReadOnlySet<string>? availableExportEncoders;
    private readonly Dictionary<int,RadioButton> resolutionChoices=new();
    private Border? scopeHost;
    private string? coalesceKey;
    private long coalesceUntil;
    internal bool IsEnabled{get=>QuickFooter.IsEnabled;set{QuickFooter.IsEnabled=AdvancedTimeline.IsEnabled=Inspector.IsEnabled=value;}}

    internal NativeEditView(EditSourceInfo source,EditSelection selection,NativeLibrarySession session,string id,CancellationToken token,WebEditorService? standaloneEditor=null)
    {
        this.standaloneEditor=standaloneEditor;
        this.source=source;this.selection=Fitted((selection.NativeParts??EditorParts.FromLegacy(selection.Ranges,selection.Crop)).Project(selection),source.Duration);this.session=session;this.id=id;life=CancellationTokenSource.CreateLinkedTokenSource(token);
        stemIcons=new string[source.Tracks.Length];stemShort=new string[source.Tracks.Length];
        for(int i=0;i<source.Tracks.Length;i++){stemIcons[i]=StemIcon(source.Tracks[i].Name);stemShort[i]=ShortName(source.Tracks[i].Name);}
        model.SetDuration(source.Duration);model.SetParts(Parts);
        quickRuler=Ruler();advancedRuler=Ruler();
        QuickFooter=BuildQuickFooter();
        AdvancedTimeline=BuildAdvancedTimeline();
        Inspector=BuildInspector();
        Update();
    }
    // The timeline only ever holds added sounds that lie inside the clip.
    private static EditSelection Fitted(EditSelection value,double duration)
    {
        if(value.Sounds is {} many)
        {
            var fitted=many.Select(s=>s.Fit(duration)).ToArray();
            return fitted.SequenceEqual(many)?value:value with{Sounds=fitted};
        }
        return value.Sound is {} one&&one.Fit(duration) is var next&&next!=one?value with{Sound=next}:value;
    }
    private NativeTimeline Ruler()
    {
        var ruler=new NativeTimeline(model);
        AutomationProperties.SetHelpText(ruler,"Left and Right seek by 0.1 seconds. Shift+Left or Right seeks by one second. Alt+Left or Right adjusts In. Alt+Shift+Left or Right adjusts Out. Shift+F10 opens part actions.");
        ruler.Scrub+=(t,final)=>Scrub?.Invoke(t,final);
        ruler.MenuRequested+=t=>RulerMenu(ruler,t);
        ruler.Commit+=r=>Commit(selection with{Ranges=r});
        ruler.Selected+=index=>SelectPart(index,false);
        return ruler;
    }

    // ---------- small builders ----------
    private static TextBlock Label(string text,double size=12,string ink="Fg2",FontWeight? weight=null)
    {
        var t=new TextBlock{Text=text,FontSize=size,FontWeight=weight??FontWeights.Normal,VerticalAlignment=VerticalAlignment.Center,TextTrimming=TextTrimming.CharacterEllipsis};
        t.SetResourceReference(TextBlock.ForegroundProperty,ink);return t;
    }
    private static TextBlock Mono(string text,double size=13,string ink="Fg1")
    {
        var t=Label(text,size,ink);t.SetResourceReference(TextBlock.FontFamilyProperty,"MonoFont");return t;
    }
    private static VIcon Icon(string key,double size=16,string ink="Fg2"){var i=new VIcon(key,size);i.SetResourceReference(VIcon.InkProperty,ink);return i;}
    private static VIcon Icon(string key,double size,Brush ink)=>new(key,size){Ink=ink};
    /// <summary>currentColor: the glyph follows the owning control foreground (hover, checked, disabled).</summary>
    internal static VIcon Ink(VIcon icon){icon.SetBinding(VIcon.InkProperty,new System.Windows.Data.Binding("Foreground"){RelativeSource=new System.Windows.Data.RelativeSource(System.Windows.Data.RelativeSourceMode.FindAncestor,typeof(Control),1)});return icon;}
    private static Border Kbd(string key)
    {
        var b=new Border{Margin=new Thickness(5,0,0,0)};b.SetResourceReference(FrameworkElement.StyleProperty,"EdKbd");
        var t=new TextBlock{Text=key};t.SetResourceReference(FrameworkElement.StyleProperty,"EdKbdText");b.Child=t;return b;
    }
    private static StackPanel Row(params UIElement[] children){var p=new StackPanel{Orientation=Orientation.Horizontal,VerticalAlignment=VerticalAlignment.Center};foreach(var c in children)p.Children.Add(c);return p;}
    private Button Action(string? icon,string text,Action action,string automationId,string style="EdSmallGhostButton",string? kbd=null,string? tip=null)
    {
        var b=new Button{MinWidth=0,VerticalAlignment=VerticalAlignment.Center};b.SetResourceReference(FrameworkElement.StyleProperty,style);
        var content=new StackPanel{Orientation=Orientation.Horizontal};
        if(icon!=null)content.Children.Add(Ink(Icon(icon,16,"Fg2")));
        if(text.Length>0){var t=new TextBlock{Text=text,VerticalAlignment=VerticalAlignment.Center,Margin=new Thickness(icon!=null?5:0,0,0,0)};content.Children.Add(t);}
        if(kbd!=null){content.Children.Add(Kbd(kbd));AutomationProperties.SetAcceleratorKey(b,kbd);}
        b.Content=content;b.Click+=(_,_)=>action();AutomationProperties.SetAutomationId(b,automationId);AutomationProperties.SetName(b,text.Length>0?text:tip??automationId);
        if(tip!=null)b.ToolTip=tip;return b;
    }
    private static RadioButton Choice(string group,object content,string automationId,string style="EdSegButton")
    {
        var r=new RadioButton{GroupName=group,Content=content};r.SetResourceReference(FrameworkElement.StyleProperty,style);AutomationProperties.SetAutomationId(r,automationId);
        if(content is string s)AutomationProperties.SetName(r,s);return r;
    }
    private static Border Segment(params RadioButton[] items)
    {
        var host=new Border();host.SetResourceReference(FrameworkElement.StyleProperty,"EdSegHost");
        var p=new StackPanel{Orientation=Orientation.Horizontal};foreach(var i in items)p.Children.Add(i);host.Child=p;return host;
    }
    private static Border FullSegment(params RadioButton[] items)
    {
        var host=new Border();host.SetResourceReference(FrameworkElement.StyleProperty,"EdSegHost");
        var g=new UniformGrid{Rows=1,Columns=Math.Max(1,items.Length)};foreach(var i in items){i.HorizontalAlignment=HorizontalAlignment.Stretch;g.Children.Add(i);}host.Child=g;return host;
    }
    /// <summary>Compact range swatch (colour only; no oversized letter badge).</summary>
    internal static Border Swatch(int index,double size=10)
    {
        var b=new Border{Width=size,Height=size,CornerRadius=new CornerRadius(2.5),VerticalAlignment=VerticalAlignment.Center};
        if(index==0)b.SetResourceReference(Border.BackgroundProperty,"Warn");else b.Background=EditorPalette.Range(index);
        return b;
    }
    private static FrameworkElement FieldRow(string label,FrameworkElement value)
    {
        var g=new Grid{MinHeight=28};g.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(1,GridUnitType.Star)});g.ColumnDefinitions.Add(new ColumnDefinition{Width=GridLength.Auto});
        var l=Label(label);g.Children.Add(l);value.VerticalAlignment=VerticalAlignment.Center;value.HorizontalAlignment=HorizontalAlignment.Right;Grid.SetColumn(value,1);g.Children.Add(value);return g;
    }
    private static TextBlock GroupTitle(string text){var t=new TextBlock{Text=text};t.SetResourceReference(FrameworkElement.StyleProperty,"MuninnInspectorGroupTitle");return t;}
    private static Border Callout(string text)
    {
        var b=new Border();b.SetResourceReference(FrameworkElement.StyleProperty,"EdCallout");
        var g=new Grid();g.ColumnDefinitions.Add(new ColumnDefinition{Width=GridLength.Auto});g.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(1,GridUnitType.Star)});
        var i=Icon("info",16,"Fg2");i.VerticalAlignment=VerticalAlignment.Top;i.Margin=new Thickness(0,1,8,0);g.Children.Add(i);
        var t=Label(text,12,"Fg2");t.TextWrapping=TextWrapping.Wrap;t.TextTrimming=TextTrimming.None;t.LineHeight=17;Grid.SetColumn(t,1);g.Children.Add(t);b.Child=g;return b;
    }
    private static StackPanel Stack(double gap,params FrameworkElement[] children)
    {
        var p=new StackPanel();for(int i=0;i<children.Length;i++){if(i>0)children[i].Margin=new Thickness(children[i].Margin.Left,gap,children[i].Margin.Right,children[i].Margin.Bottom);p.Children.Add(children[i]);}return p;
    }
    private static FrameworkElement Spaced(FrameworkElement e,double left){e.Margin=new Thickness(left,0,0,0);return e;}
    private static string ShortName(string name)
    {
        string n=name.Trim();int paren=n.IndexOf('(');if(paren>0)n=n[..paren].Trim();
        if(n.Equals("Microphone",StringComparison.OrdinalIgnoreCase))return "Mic";
        return n.Length>8?n[..8]:n;
    }
    private static string StemIcon(string name)
    {
        string n=name.ToLowerInvariant();
        if(n.Contains("game")||n.Contains("system")||n.Contains("desktop"))return "pad";
        if(n.Contains("chat")||n.Contains("discord")||n.Contains("voice")||n.Contains("party"))return "headset";
        if(n.Contains("media")||n.Contains("music"))return "music";
        if(n.Contains("mic"))return "mic";
        return "wave";
    }
    /// <summary>Original AudioTrack.VolumeText: "muted" or "100%  (+0.0 dB)".</summary>
    internal static string VolumeText(double gain)
    {
        if(gain<=.0001)return "muted";double db=20*Math.Log10(gain);
        return $"{gain*100:0}%  ({(db>=0?"+":"")}{db.ToString("0.0",CultureInfo.InvariantCulture)} dB)";
    }
    internal static string Clock(double seconds)=>Fmt.Time(seconds);
    /// <summary>Element-level theme brushes for editable boxes, so they follow live theme switches even while detached.</summary>
    private static void ThemeBox(TextBox box)
    {
        box.SetResourceReference(Control.ForegroundProperty,"Fg1");box.SetResourceReference(Control.BackgroundProperty,"Sunken");
        box.SetResourceReference(TextBoxBase.CaretBrushProperty,"Fg1");box.SetResourceReference(Control.BorderBrushProperty,"Line2");
    }

    // ---------- In/Out editor (original compact editable values) ----------
    private FrameworkElement InOutEditor(bool stacked)
    {
        var inBox=new TextBox();var outBox=new TextBox();var length=Label("",11.5,"Fg2");
        foreach(var (box,name,tip) in new[]{(inBox,"RangeStart","Start of the selected part (type a time like 1:23.5)"),(outBox,"RangeEnd","End of the selected part (type a time like 1:23.5)")})
        {
            box.SetResourceReference(FrameworkElement.StyleProperty,"MuninnInspectorNumber");box.Width=stacked?72:82;box.TextAlignment=TextAlignment.Left;box.ToolTip=tip;ThemeBox(box);
            AutomationProperties.SetAutomationId(box,name);AutomationProperties.SetName(box,name=="RangeStart"?"In":"Out");
            AutomationProperties.SetHelpText(box,tip+". Enter applies the time. Escape cancels.");
            box.KeyDown+=(_,e)=>
            {
                if(e.Key is Key.Enter){CommitInOut(inBox,outBox);Keyboard.ClearFocus();e.Handled=true;}
                else if(e.Key==Key.Escape){RefreshParts(force:true);Keyboard.ClearFocus();e.Handled=true;}
            };
            box.LostKeyboardFocus+=(_,_)=>CommitInOut(inBox,outBox);
            // Semantic automation (UIA ValuePattern) sets text without focus: commit it directly.
            box.TextChanged+=(_,_)=>{if(!syncing&&!box.IsKeyboardFocused)CommitInOut(inBox,outBox);};
        }
        inOutEditors.Add((inBox,outBox,length));
        if(!stacked)
        {
            var row=Row(Label("In",12,"Fg3"),Spaced(inBox,6),Spaced(Label("Out",12,"Fg3"),10),Spaced(outBox,6),Spaced(length,10));
            return row;
        }
        var g=new Grid{VerticalAlignment=VerticalAlignment.Center};
        foreach(var w in new[]{GridLength.Auto,new GridLength(1,GridUnitType.Star),GridLength.Auto,new GridLength(1,GridUnitType.Star)})g.ColumnDefinitions.Add(new ColumnDefinition{Width=w});
        g.RowDefinitions.Add(new RowDefinition{Height=GridLength.Auto});g.RowDefinitions.Add(new RowDefinition{Height=GridLength.Auto});
        var inLabel=Label("In",12,"Fg3");inLabel.Margin=new Thickness(0,0,6,0);g.Children.Add(inLabel);
        inBox.Width=double.NaN;inBox.Height=22;Grid.SetColumn(inBox,1);g.Children.Add(inBox);
        var outLabel=Label("Out",12,"Fg3");outLabel.Margin=new Thickness(8,0,6,0);Grid.SetColumn(outLabel,2);g.Children.Add(outLabel);
        outBox.Width=double.NaN;outBox.Height=22;Grid.SetColumn(outBox,3);g.Children.Add(outBox);
        length.Margin=new Thickness(0,2,0,0);Grid.SetRow(length,1);Grid.SetColumnSpan(length,4);g.Children.Add(length);
        // Compact header (168 DIP): In and Out stack; the length moves to the tooltip.
        tierRules.Add(t=>
        {
            bool compact=t==EditorTier.Compact;
            Grid.SetRow(outLabel,compact?1:0);Grid.SetColumn(outLabel,compact?0:2);outLabel.Margin=new Thickness(compact?0:8,compact?2:0,6,0);
            Grid.SetRow(outBox,compact?1:0);Grid.SetColumn(outBox,compact?1:3);Grid.SetColumnSpan(inBox,compact?3:1);Grid.SetColumnSpan(outBox,compact?3:1);
            outBox.Margin=new Thickness(0,compact?2:0,0,0);inBox.Height=outBox.Height=compact?19:22;
            length.Visibility=compact?Visibility.Collapsed:Visibility.Visible;
        });
        var card=new Border{CornerRadius=new CornerRadius(4),Padding=new Thickness(8,2,8,2),Child=g};card.SetResourceReference(Border.BackgroundProperty,"Raised2");
        AutomationProperties.SetName(card,"Selected part in and out");return card;
    }
    private void CommitInOut(TextBox inBox,TextBox outBox)
    {
        if(syncing||disposed)return;var r=SelectedRange;
        bool okIn=Fmt.TryParseTime(inBox.Text,out double a),okOut=Fmt.TryParseTime(outBox.Text,out double b);
        if(!okIn||!okOut){RefreshParts(force:true);return;}
        if(Math.Abs(a-r.Start)<.0005&&Math.Abs(b-r.End)<.0005)return;
        if(SetRange(SelectedPart,a,b))Scrub?.Invoke(Math.Abs(a-r.Start)>=.0005?a:b,true);else RefreshParts(force:true);
    }

    // ---------- Quick edit footer ----------
    private readonly MixerStrip quickMixer=new();
    internal MixerStrip QuickMixer=>quickMixer;
    private FrameworkElement BuildQuickFooter()
    {
        var root=new StackPanel{Margin=new Thickness(16,12,16,14)};
        root.Children.Add(quickRuler);
        // Pan bar for a zoomed timeline, drawn inside the original 12 DIP gap (zero net height: geometry unchanged).
        var pan=new TimelineOverview(model){Margin=new Thickness(0,3,0,-9)};root.Children.Add(pan);
        var transport=new WrapPanel{MinHeight=34,VerticalAlignment=VerticalAlignment.Center};
        transport.Children.Add(QuickLead);
        var inOut=InOutEditor(stacked:false);inOut.Margin=new Thickness(10,0,0,0);transport.Children.Add(inOut);
        tierRules.Add(t=>inOut.Visibility=t==EditorTier.Compact?Visibility.Collapsed:Visibility.Visible);
        var setIn=Action(null,"Set in",SetIn,"SetIn",kbd:"I",tip:"Start the selected part at the playhead (I)");
        var setOut=Action(null,"Set out",SetOut,"SetOut",kbd:"O",tip:"End the selected part at the playhead (O)");
        setOut.Margin=new Thickness(6,0,0,0);
        var trim=Row(setIn,setOut);trim.Margin=new Thickness(10,0,0,0);transport.Children.Add(trim);
        var zoom=ZoomCluster("Quick");zoom.Margin=new Thickness(10,0,0,0);transport.Children.Add(zoom);
        // Horizontal mixer: whole mute/gain groups in the free width, arrows page through the rest.
        for(int i=0;i<source.Tracks.Length;i++)quickMixer.Add(MixerGroup(i,i>0));
        tierRules.Add(_=>quickMixer.Remeasure());
        FrameworkElement row1=source.Tracks.Length==0?transport:new QuickEditRow(transport,quickMixer);
        row1.Margin=new Thickness(0,8,0,0);
        root.Children.Add(row1);

        var row2=new WrapPanel{VerticalAlignment=VerticalAlignment.Center};
        var aspect=new Button{MinWidth=0,VerticalAlignment=VerticalAlignment.Center};aspect.SetResourceReference(FrameworkElement.StyleProperty,"EdSmallButton");
        var caret=Ink(new VIcon("chevd",12));caret.Opacity=.75;caret.Margin=new Thickness(0,0,-4,0);
        var aspectContent=Row(Ink(new VIcon("crop",16)),aspectLabel,caret);aspectLabel.Margin=new Thickness(5,0,5,0);aspectLabel.VerticalAlignment=VerticalAlignment.Center;
        aspect.Content=aspectContent;AutomationProperties.SetAutomationId(aspect,"QuickAspect");AutomationProperties.SetName(aspect,"Auto Frame and crop");aspect.ToolTip="Auto Frame and crop for this Part";aspect.Click+=(_,_)=>AspectMenu(aspect);
        row2.Children.Add(aspect);
        var add=AddPartButton(addQuick,"Add part");add.Margin=new Thickness(10,0,0,0);row2.Children.Add(add);
        var parts=PartNavigator("Quick",withRemove:true);parts.Margin=new Thickness(8,0,0,0);row2.Children.Add(parts);
        multiNote.Margin=new Thickness(10,0,0,0);multiNote.FontSize=12;multiNote.SetResourceReference(TextBlock.ForegroundProperty,"Fg2");row2.Children.Add(multiNote);
        quickPreviewToggle.Content="Preview edits";quickPreviewToggle.ToolTip=InterfaceText.Get("editor.preview.tip");
        quickPreviewToggle.SetResourceReference(FrameworkElement.StyleProperty,"EdSmallToggle");AutomationProperties.SetAutomationId(quickPreviewToggle,"QuickPreviewEdits");AutomationProperties.SetName(quickPreviewToggle,"Preview edits");
        quickPreviewToggle.Checked+=(_,_)=>{if(!syncing)SetPreview(true);};quickPreviewToggle.Unchecked+=(_,_)=>{if(!syncing)SetPreview(false);};
        var reset=Action(null,"Reset to Original",()=>ResetRequested?.Invoke(),"ResetRanges",tip:InterfaceText.Get("editor.reset.help"));reset.Margin=new Thickness(0,0,10,0);
        syncControls.Add(()=>reset.IsEnabled=CanResetEdits);
        root.Children.Add(new QuickEditRow(row2,Row(reset,quickPreviewToggle)){Margin=new Thickness(0,8,0,0),MinHeight=30});
        return root;
    }
    /// <summary>Timeline zoom: −, current magnification (click fits the whole recording), +. Distinct from video zoom.</summary>
    private FrameworkElement ZoomCluster(string prefix)
    {
        var host=new Border();host.SetResourceReference(FrameworkElement.StyleProperty,"EdSegHost");AutomationProperties.SetName(host,"Timeline zoom");
        var outButton=Action("zoomout","",ZoomOut,prefix+"TimelineZoomOut","EdSmallGhostButton",tip:"Zoom timeline out (−)");
        var inButton=Action("zoomin","",ZoomIn,prefix+"TimelineZoomIn","EdSmallGhostButton",tip:"Zoom timeline in (+)");
        var level=new TextBlock{Text="1×",VerticalAlignment=VerticalAlignment.Center,MinWidth=30,TextAlignment=TextAlignment.Center};level.SetResourceReference(TextBlock.FontFamilyProperty,"MonoFont");
        var fit=new Button{MinWidth=0,Padding=new Thickness(4,0,4,0),Content=level,VerticalAlignment=VerticalAlignment.Center};fit.SetResourceReference(FrameworkElement.StyleProperty,"EdSmallGhostButton");
        AutomationProperties.SetAutomationId(fit,prefix+"TimelineFit");fit.Click+=(_,_)=>Fit();
        AutomationProperties.SetAcceleratorKey(outButton,"-");
        AutomationProperties.SetAcceleratorKey(inButton,"+");
        AutomationProperties.SetAcceleratorKey(fit,"0");
        foreach(var b in new[]{outButton,inButton}){b.Width=26;b.Padding=new Thickness(0);b.Height=24;}fit.Height=24;
        void Sync()
        {
            string label=EditorLayoutMath.ZoomLabel(model.Duration,model.ViewSpan);string visible="Timeline "+label;if(level.Text!=visible)level.Text=visible;
            fit.IsEnabled=model.Zoomed;outButton.IsEnabled=model.Zoomed;inButton.IsEnabled=model.ViewSpan>Math.Min(TimelineModel.MinSpan,model.Duration)+.001;
            string name=model.Zoomed?$"Show full timeline (0), currently {label}":"Show full timeline (0), already fitted";fit.ToolTip=name;AutomationProperties.SetName(fit,name);
        }
        model.Changed+=Sync;Sync();
        host.Child=Row(outButton,fit,inButton);return host;
    }
    /// <summary>Advanced: "Timeline 4× · Fit" while zoomed (the original transport keeps its −/fit/+ buttons).</summary>
    private FrameworkElement ZoomBadge()
    {
        var text=new TextBlock{VerticalAlignment=VerticalAlignment.Center};
        var badge=new Button{MinWidth=0,Visibility=Visibility.Collapsed,Content=Row(Ink(new VIcon("zoomin",14)),Spaced(text,5),Spaced(Label("· Fit",12,"Fg3"),4))};
        badge.SetResourceReference(FrameworkElement.StyleProperty,"EdSmallGhostButton");AutomationProperties.SetAutomationId(badge,"AdvancedTimelineFit");
        badge.Click+=(_,_)=>Fit();
        void Sync()
        {
            badge.Visibility=model.Zoomed?Visibility.Visible:Visibility.Collapsed;if(!model.Zoomed)return;
            string label=EditorLayoutMath.ZoomLabel(model.Duration,model.ViewSpan);text.Text="Timeline "+label;
            string name=$"Timeline zoom {label}: show the whole recording (0)";badge.ToolTip=name;AutomationProperties.SetName(badge,name);
        }
        model.Changed+=Sync;Sync();return badge;
    }
    /// <summary>Compact selected-part navigator (only with two or more parts): previous, swatch and index, next, remove.</summary>
    private FrameworkElement PartNavigator(string prefix,bool withRemove)
    {
        var host=new Border{Visibility=Visibility.Collapsed};host.SetResourceReference(FrameworkElement.StyleProperty,"EdSegHost");
        var prev=Action("chevl","",()=>SelectPart(SelectedPart-1,true),prefix+"PartPrevious","EdSmallGhostButton",tip:"Previous part");
        var next=Action("chevr","",()=>SelectPart(SelectedPart+1,true),prefix+"PartNext","EdSmallGhostButton",tip:"Next part");
        foreach(var b in new[]{prev,next}){b.Width=24;b.Height=24;b.Padding=new Thickness(0);}
        var swatch=new Border{Width=10,Height=10,CornerRadius=new CornerRadius(2.5),VerticalAlignment=VerticalAlignment.Center};
        var text=Label("",12,"Fg1");text.Margin=new Thickness(6,0,2,0);
        var label=Row(swatch,text);label.Margin=new Thickness(2,0,2,0);
        var row=Row(prev,label,next);
        Button? remove=null;
        if(withRemove)
        {
            remove=Action("x","",Remove,prefix+"RemovePart","EdSmallGhostButton",tip:"Remove the selected part");remove.Width=24;remove.Height=24;remove.Padding=new Thickness(0);
            AutomationProperties.SetName(remove,"Remove selected part");row.Children.Add(remove);
        }
        host.Child=row;AutomationProperties.SetAutomationId(host,prefix+"Parts");
        partSync.Add(()=>
        {
            int count=selection.Ranges.Length,sel=SelectedPart;host.Visibility=count>1?Visibility.Visible:Visibility.Collapsed;if(count<=1)return;
            if(Parts.Parts[sel].Color==0)swatch.SetResourceReference(Border.BackgroundProperty,"Warn");else{swatch.ClearValue(Border.BackgroundProperty);swatch.Background=EditorPalette.Range(Parts.Parts[sel].Color);}
            text.Text=$"Part {sel+1} of {count}";prev.IsEnabled=sel>0;next.IsEnabled=sel<count-1;
            AutomationProperties.SetName(host,$"Selected part {sel+1} of {count}, {Fmt.Time(selection.Ranges[sel].Start)} to {Fmt.Time(selection.Ranges[sel].End)}");
        });
        return host;
    }
    private readonly List<Action> partSync=new();
    /// <summary>Right-click on the ruler: part actions at the clicked time.</summary>
    private void RulerMenu(NativeTimeline ruler,double time)
    {
        var menu=BuildRulerMenu(ruler,time);
        ruler.ContextMenu=menu;menu.Closed+=(_,_)=>{if(ReferenceEquals(ruler.ContextMenu,menu))ruler.ContextMenu=null;};menu.IsOpen=true;
    }
    internal ContextMenu BuildRulerMenu(NativeTimeline ruler,double time)
    {
        int at=model.RangeAt(time);bool full=selection.Ranges.Length>=EditorParts.AddLimit;
        var menu=new ContextMenu{PlacementTarget=ruler,Placement=PlacementMode.MousePoint,MinWidth=220};
        MenuItem Item(string header,string icon,Action action,bool enabled=true,string? keys=null,string? id=null)
        {
            var item=new MenuItem{Header=header,Icon=Icon(icon,16,"Fg2"),IsEnabled=enabled,InputGestureText=keys??""};if(id!=null)AutomationProperties.SetAutomationId(item,id);
            item.Click+=(_,_)=>action();return item;
        }
        menu.Items.Add(Item(full?$"Part limit reached ({EditorParts.AddLimit})":"Add part here (up to 2 seconds)","plus",()=>AddRangeAt(time),!full,id:"RulerAddPart"));
        var overlaps=Enumerable.Range(0,selection.Ranges.Length).Where(i=>time>=selection.Ranges[i].Start&&time<=selection.Ranges[i].End).ToArray();
        if(overlaps.Length>1)foreach(int i in overlaps)
        {
            var item=Item($"Select part {i+1}","check",()=>SelectPart(i,false),id:"RulerSelectPart"+i);
            item.IsCheckable=true;item.IsChecked=Parts.SelectedIndex==i;menu.Items.Add(item);
        }
        if(at>=0)
        {
            menu.Items.Add(Item($"Remove part {at+1}","trash",()=>RemoveAt(at),selection.Ranges.Length>1,id:"RulerRemovePart"));
            menu.Items.Add(Item($"Zoom to part {at+1}","zoomin",()=>ZoomToPart(at),id:"RulerZoomPart"));
            if(Parts.Parts.Length>1)
            {
            var order=new MenuItem{Header=$"Part {at+1} order",ToolTip="Combined export plays parts in listed order; overlapping footage repeats."};
            AutomationProperties.SetAutomationId(order,"RulerPartOrder");
            var id=Parts.Parts[at].Id;int last=Parts.Parts.Length-1;
            order.Items.Add(Item("Bring forward (earlier)","chevl",()=>MovePart(id,at-1),at>0,id:"RulerPartEarlier"));
            order.Items.Add(Item("Send backward (later)","chevr",()=>MovePart(id,at+1),at<last,id:"RulerPartLater"));
            order.Items.Add(Item("Bring to front (first)","chevl",()=>MovePart(id,0),at>0,id:"RulerPartFirst"));
            order.Items.Add(Item("Send to back (last)","chevr",()=>MovePart(id,last),at<last,id:"RulerPartLast"));
            menu.Items.Add(order);
            }
        }
        menu.Items.Add(new Separator());
        menu.Items.Add(Item("Set in here","chevr",()=>{Scrub?.Invoke(time,true);model.SetPosition(time);SetIn();},keys:"I"));
        menu.Items.Add(Item("Set out here","chevl",()=>{Scrub?.Invoke(time,true);model.SetPosition(time);SetOut();},keys:"O"));
        menu.Items.Add(Item("Add bookmark here","plus",()=>AddBookmarkRequested?.Invoke(time),id:"RulerAddBookmark"));
        menu.Items.Add(Item("Show full timeline","aspect",Fit,model.Zoomed,"0"));
        return menu;
    }
    internal void ZoomToPart(int index)
    {
        if(index<0||index>=selection.Ranges.Length)return;var r=selection.Ranges[index];double pad=Math.Max(.1,(r.End-r.Start)*.08);
        model.SetView(r.Start-pad,r.End+pad);SelectPart(index,false);
    }
    private FrameworkElement MixerGroup(int ordinal,bool gap)
    {
        var track=source.Tracks[ordinal];int index=track.Index;
        var group=new StackPanel{Orientation=Orientation.Horizontal,Height=28,Margin=new Thickness(gap?4:0,0,0,0)};
        var toggle=new CheckBox{Content=Icon(stemIcons[ordinal],16,EditorPalette.Stem(ordinal)),Margin=new Thickness(6,0,0,0),VerticalAlignment=VerticalAlignment.Center};
        toggle.SetResourceReference(FrameworkElement.StyleProperty,"EdMixerToggle");
        AutomationProperties.SetAutomationId(toggle,"QuickTrack"+index);
        var name=Label(stemShort[ordinal],12,"Fg2");name.MinWidth=34;name.Margin=new Thickness(6,0,0,0);
        var gain=new NativePointerSlider{Minimum=0,Maximum=2,Width=70,SmallChange=.05,LargeChange=.25,Margin=new Thickness(6,0,6,0),ToolTip=track.Name+" volume"};gain.SetResourceReference(FrameworkElement.StyleProperty,"EdRange");
        AutomationProperties.SetAutomationId(gain,"QuickGain"+index);AutomationProperties.SetName(gain,track.Name+" volume");
        void Apply(){if(syncing)return;SetTrack(index,toggle.IsChecked==true,gain.Value);}
        toggle.Checked+=(_,_)=>Apply();toggle.Unchecked+=(_,_)=>Apply();gain.ValueChanged+=(_,_)=>{if(!syncing&&toggle.IsChecked==true)Apply();};
        syncControls.Add(()=>{
            var current=selection.Tracks.SingleOrDefault(t=>t.Index==index);bool on=current!=null;
            toggle.IsChecked=on;gain.Value=current?.Gain??selection.DisabledTrackGains.GetValueOrDefault(index,1);gain.IsEnabled=on;
            name.TextDecorations=on?null:TextDecorations.Strikethrough;name.SetResourceReference(TextBlock.ForegroundProperty,on?"Fg2":"Fg3");
            AutomationProperties.SetName(toggle,(on?"Mute ":"Unmute ")+track.Name);toggle.ToolTip=(on?"Leave out ":"Include ")+track.Name;
        });
        tierRules.Add(t=>{name.Visibility=t==EditorTier.Compact?Visibility.Collapsed:Visibility.Visible;gain.Width=t==EditorTier.Wide?70:50;});
        group.Children.Add(toggle);group.Children.Add(name);group.Children.Add(gain);
        group.Children.Add(GainFields(index,"Quick",track.Name));return group;
    }
    private Button AddPartButton(Button b,string text)
    {
        b.SetResourceReference(FrameworkElement.StyleProperty,"EdSmallGhostButton");b.MinWidth=0;b.VerticalAlignment=VerticalAlignment.Center;
        var label=new TextBlock{Text=text,Margin=new Thickness(5,0,0,0),VerticalAlignment=VerticalAlignment.Center};
        b.Content=Row(Ink(new VIcon("plus",16)),label);b.ToolTip="Keep another part of this recording (R)";b.Click+=(_,_)=>AddRange();
        AutomationProperties.SetAutomationId(b,"AddRange");AutomationProperties.SetName(b,text);AutomationProperties.SetAcceleratorKey(b,"R");return b;
    }
    private static readonly (string Key,string Menu,string Tile,double? Ratio,double W,double H)[] Aspects=
        [("orig","Original","Original",null,22,12),("169","16:9 Widescreen","16:9",16d/9,22,12),("uw","21:9 Ultrawide","21:9",21d/9,26,11),("v","9:16 Vertical","9:16",9d/16,9,16),("sq","1:1 Square","1:1",1,13,13),("p45","4:5 Portrait","4:5",.8,11,14)];
    private string CurrentAspect()
    {
        if(selection.Crop is not {} c)return "orig";
        if(c.X==0&&c.Y==0&&c.W>=source.Width/2*2&&c.H>=source.Height/2*2)return "orig";
        double r=(double)c.W/c.H;foreach(var a in Aspects)if(a.Ratio is double v&&Math.Abs(r-v)/v<.02)return a.Key;return "custom";
    }
    internal static string AspectName(int width,int height)
    {
        if(width<=0||height<=0)return "";double r=(double)width/height;
        foreach(var (name,v) in new[]{("16:9",16d/9),("21:9",64d/27),("21:9",21d/9),("32:9",32d/9),("4:3",4d/3),("16:10",1.6),("9:16",9d/16),("1:1",1d),("4:5",.8),("3:2",1.5)})if(Math.Abs(r-v)/v<.02)return name;
        int g=Gcd(width,height);return $"{width/g}:{height/g}";
        static int Gcd(int a,int b){while(b!=0)(a,b)=(b,a%b);return Math.Max(1,a);}
    }
    private Button? automaticCrop;
    private bool cropSampling;
    internal void SetCropSampling(bool active)
    {
        cropSampling=active;
        Update();
        if(automaticCrop?.Content is StackPanel panel)
        {
            var label=active?"Cancel analysis":"Auto Frame";
            panel.Children.OfType<TextBlock>().Last().Text=label;
            AutomationProperties.SetName(automaticCrop,label);
        }
    }
    private void AspectMenu(FrameworkElement target)
    {
        var menu=BuildAspectMenu(target);
        target.ContextMenu=menu;
        menu.Closed+=(_,_)=>{if(ReferenceEquals(target.ContextMenu,menu))target.ContextMenu=null;};
        menu.IsOpen=true;
    }
    internal ContextMenu BuildAspectMenu(FrameworkElement target)
    {
        var menu=new ContextMenu{PlacementTarget=target,Placement=PlacementMode.Top,MinWidth=236};
        menu.Items.Add(new MenuItem{Header=$"Crop: selected part {SelectedPart+1} only",IsEnabled=false,FontSize=11,FontWeight=FontWeights.SemiBold});
        string current=CurrentAspect();
        foreach(var a in Aspects)
        {
            var item=new MenuItem{Header=a.Menu,Icon=current==a.Key?Icon("check",16,"Fg2"):null};AutomationProperties.SetAutomationId(item,"QuickAspect:"+a.Key);
            item.Click+=(_,_)=>{if(a.Ratio is double r)CropAspect(r,"center");else SetCrop(null);};menu.Items.Add(item);
        }
        menu.Items.Add(new Separator());
        var custom=new MenuItem{Header=TallHeader("Edit crop on video…","Drag handles on the actual recording"),Icon=Icon("crop",16,"Fg2")};AutomationProperties.SetAutomationId(custom,"QuickVideoCrop");custom.Click+=(_,_)=>EditVideoCrop?.Invoke();menu.Items.Add(custom);
        var automatic=new MenuItem{Header=cropSampling?"Cancel analysis":"Auto Frame",Icon=Icon("crop",16,"Fg2")};
        AutomationProperties.SetAutomationId(automatic,"QuickAutoFrame");
        if(cropSampling)automatic.Click+=(_,_)=>AutoFrameRequested?.Invoke(false);
        else AddFrameChoices(automatic.Items,menu.Items);
        menu.Items.Insert(cropSampling ? 1 : 2,automatic);
        if(Parts.Parts.Length>1)menu.Items.Add(BuildCopyCropMenu());
        return menu;
    }
    internal static FrameworkElement TallHeader(string title,string detail)
    {
        var p=new StackPanel{Margin=new Thickness(0,6,0,6)};p.Children.Add(new TextBlock{Text=title,FontSize=13});
        var d=new TextBlock{Text=detail,FontSize=11,LineHeight=14,TextWrapping=TextWrapping.Wrap,MaxWidth=230};d.SetResourceReference(TextBlock.ForegroundProperty,"Fg3");p.Children.Add(d);return p;
    }

    // ---------- Advanced timeline card (original TracksArea) ----------
    /// <summary>Stem rows (header + waveform lane per stem); bounded vertical scrolling inside the timeline card.</summary>
    private readonly Grid tracks=new();
    /// <summary>Fixed part of the timeline card: In/Out editor, ruler, pan bar and section header.</summary>
    private readonly Grid timelineTop=new();
    private readonly ScrollViewer stemScroll=new(){VerticalScrollBarVisibility=ScrollBarVisibility.Auto,HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled,Focusable=false,CanContentScroll=false};
    private Border? timelineCard;
    private FrameworkElement BuildAdvancedTimeline()
    {
        var card=new Border{CornerRadius=new CornerRadius(12),Margin=new Thickness(12,10,12,12),Padding=new Thickness(10,10,10,8)};card.SetResourceReference(Border.BackgroundProperty,"Sunken");timelineCard=card;
        foreach(var grid in new[]{timelineTop,tracks})
        {
            grid.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(HeaderWidth)});
            grid.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(8)});
            grid.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(1,GridUnitType.Star)});
        }
        timelineTop.RowDefinitions.Add(new RowDefinition{Height=GridLength.Auto,MinHeight=NativeTimeline.RulerHeight});
        timelineTop.RowDefinitions.Add(new RowDefinition{Height=GridLength.Auto});
        timelineTop.RowDefinitions.Add(new RowDefinition{Height=GridLength.Auto});
        var editor=InOutEditor(stacked:true);timelineTop.Children.Add(editor);
        Grid.SetColumn(advancedRuler,2);timelineTop.Children.Add(advancedRuler);
        var pan=new TimelineOverview(model){Margin=new Thickness(0,3,0,-9)};Grid.SetRow(pan,1);Grid.SetColumn(pan,2);timelineTop.Children.Add(pan);
        // Section header with compact, contextual range actions; the pan bar sits in its 10 DIP top gap (zero net height).
        var header=new DockPanel{Margin=new Thickness(0,10,0,2),LastChildFill=false};Grid.SetRow(header,2);Grid.SetColumnSpan(header,3);
        var advancedParts=PartNavigator("Advanced",withRemove:false);advancedParts.Margin=new Thickness(10,0,0,0);
        audioHeader.Text="AUDIO TRACKS";audioHeader.FontSize=11;audioHeader.FontWeight=FontWeights.SemiBold;audioHeader.SetResourceReference(TextBlock.ForegroundProperty,"Fg3");audioHeader.Margin=new Thickness(2,0,0,0);audioHeader.VerticalAlignment=VerticalAlignment.Center;
        DockPanel.SetDock(audioHeader,Dock.Left);header.Children.Add(audioHeader);
        var addAudio = AudioImportButton(compact: true);
        addAudio.Margin = new Thickness(6,0,0,0);
        DockPanel.SetDock(addAudio, Dock.Left);
        header.Children.Add(addAudio);
        DockPanel.SetDock(advancedParts,Dock.Left);header.Children.Add(advancedParts);
        var zoomBadge=ZoomBadge();zoomBadge.Margin=new Thickness(10,0,0,0);DockPanel.SetDock(zoomBadge,Dock.Left);header.Children.Add(zoomBadge);
        snapToggle.SetResourceReference(FrameworkElement.StyleProperty,"EdSmallToggle");snapToggle.Width=26;snapToggle.Padding=new Thickness(0);snapToggle.IsChecked=true;snapToggle.Content=Ink(new VIcon("magnet",16));
        snapToggle.ToolTip=InterfaceText.Get("editor.snap.help");AutomationProperties.SetAutomationId(snapToggle,"Snapping");AutomationProperties.SetName(snapToggle,"Snapping");
        snapToggle.Checked+=(_,_)=>model.Snap=true;snapToggle.Unchecked+=(_,_)=>model.Snap=false;
        snapToggle.Margin=new Thickness(6,0,0,0);DockPanel.SetDock(snapToggle,Dock.Right);header.Children.Add(snapToggle);
        previewToggle.SetResourceReference(FrameworkElement.StyleProperty,"EdSmallToggle");previewToggle.MinWidth=0;
        var previewLabel=new TextBlock{Text="Preview edits",Margin=new Thickness(5,0,0,0),VerticalAlignment=VerticalAlignment.Center};
        previewToggle.Content=Row(Ink(new VIcon("play",12)),previewLabel);previewToggle.ToolTip=InterfaceText.Get("editor.preview.tip");
        AutomationProperties.SetAutomationId(previewToggle,"PreviewEdits");AutomationProperties.SetName(previewToggle,"Preview edits");
        previewToggle.Checked+=(_,_)=>{if(!syncing)SetPreview(true);};previewToggle.Unchecked+=(_,_)=>{if(!syncing)SetPreview(false);};
        previewToggle.Margin=new Thickness(6,0,0,0);DockPanel.SetDock(previewToggle,Dock.Right);header.Children.Add(previewToggle);
        tierRules.Add(t=>previewLabel.Visibility=t==EditorTier.Compact?Visibility.Collapsed:Visibility.Visible);
        removeAdvanced.SetResourceReference(FrameworkElement.StyleProperty,"EdSmallGhostButton");removeAdvanced.MinWidth=0;
        removeAdvanced.Content=Row(Ink(new VIcon("x",12)),new TextBlock{Text="Remove part",Margin=new Thickness(5,0,0,0),VerticalAlignment=VerticalAlignment.Center});
        removeAdvanced.ToolTip="Remove the selected part";removeAdvanced.Click+=(_,_)=>Remove();AutomationProperties.SetAutomationId(removeAdvanced,"RemoveSelectedPart");AutomationProperties.SetName(removeAdvanced,"Remove selected part");
        removeAdvanced.Margin=new Thickness(6,0,0,0);DockPanel.SetDock(removeAdvanced,Dock.Right);header.Children.Add(removeAdvanced);
        var add=AddPartButton(addAdvanced,"Add part");DockPanel.SetDock(add,Dock.Right);header.Children.Add(add);
        timelineTop.Children.Add(header);
        for(int i=0;i<source.Tracks.Length;i++)AddStemRow(i);
        if(source.Tracks.Length==0){var none=Label("This clip has no editable audio stems.",12,"Fg3");none.Margin=new Thickness(2,6,0,4);tracks.RowDefinitions.Add(new RowDefinition{Height=GridLength.Auto});Grid.SetColumnSpan(none,3);tracks.Children.Add(none);}
        for(int i=0;i<EditorSound.MaxCount;i++)AddSoundRow(i);
        tierRules.Add(t=>{double w=t==EditorTier.Compact?CompactHeaderWidth:HeaderWidth;timelineTop.ColumnDefinitions[0].Width=tracks.ColumnDefinitions[0].Width=new GridLength(w);});
        stemScroll.Content=tracks;AutomationProperties.SetAutomationId(stemScroll,"StemTracks");AutomationProperties.SetName(stemScroll,"Audio tracks");
        // Keep the ruler and the lanes on the same time axis while the stem scrollbar is shown.
        stemScroll.ScrollChanged+=(_,_)=>AlignScrollbar();stemScroll.SizeChanged+=(_,_)=>AlignScrollbar();
        var dock=new DockPanel();DockPanel.SetDock(timelineTop,Dock.Top);dock.Children.Add(timelineTop);dock.Children.Add(stemScroll);
        card.Child=dock;
        card.AllowDrop=true;
        card.PreviewDragOver+=(_,e)=>{e.Effects=CanDropSounds(DroppedFiles(e.Data))?DragDropEffects.Copy:DragDropEffects.None;e.Handled=true;};
        card.PreviewDrop+=(_,e)=>{var files=DroppedFiles(e.Data);if(CanDropSounds(files))
            {double x=e.GetPosition(advancedRuler).X;SoundsDropped?.Invoke(files,DropSoundTime(x,advancedRuler.ActualWidth));e.Effects=DragDropEffects.Copy;}
            else e.Effects=DragDropEffects.None;e.Handled=true;};
        return card;
    }
    private static string[] DroppedFiles(System.Windows.IDataObject data)=>data.GetDataPresent(DataFormats.FileDrop,false)&&data.GetData(DataFormats.FileDrop,false) is string[] paths?paths:[];
    internal bool CanDropSounds(string[] paths)=>!disposed&&IsEnabled&&source.Duration<=EditorSound.MaxDuration&&paths.Length>0&&
        paths.Length+SoundRowCount<=EditorSound.MaxCount&&paths.All(p=>!string.IsNullOrWhiteSpace(p)&&Path.IsPathFullyQualified(p)&&EditorSound.AllowedFile(p));
    internal double DropSoundTime(double x,double width)=>width>0&&x>=0&&x<=width?model.XToTime(x,width):model.Position;
    internal int SoundRowCount=>EditorSound.Lanes(selection.ExternalSounds).Length;
    private int RowOf(int piece)=>Array.FindIndex(EditorSound.Lanes(selection.ExternalSounds),r=>r.Contains(piece));
    private EditorSound[] RowPieces(int row)
    {
        var rows=EditorSound.Lanes(selection.ExternalSounds);
        return row<rows.Length?rows[row].Select(i=>selection.ExternalSounds[i]).ToArray():[];
    }
    private void SelectExternalSound(int index)
    {
        SelectTab("Audio");
        if(soundPicker!=null&&index>=0&&index<soundPicker.Items.Count)soundPicker.SelectedIndex=index;
    }
    private void SelectSoundPiece(int row,int piece)
    {
        var rows=EditorSound.Lanes(selection.ExternalSounds);
        if(row>=rows.Length)return;
        SelectExternalSound(rows[row][Math.Clamp(piece,0,rows[row].Length-1)]);
    }
    internal void RevealImportedSound(int row)
    {
        SelectSoundPiece(row,0);
        soundRows[row].Header.BringIntoView();
        soundPicker?.BringIntoView();
    }
    private void AddSoundRow(int index)
    {
        int row=tracks.RowDefinitions.Count;
        var definition=new RowDefinition{Height=new GridLength(0)};tracks.RowDefinitions.Add(definition);
        var lane=new NativeExternalSoundLane(model,source.Tracks.Length+index){Margin=new Thickness(0,3,0,0)};
        var head=new Grid{Margin=new Thickness(0,3,0,0)};
        head.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(1,GridUnitType.Star)});
        head.ColumnDefinitions.Add(new ColumnDefinition{Width=GridLength.Auto});
        head.ColumnDefinitions.Add(new ColumnDefinition{Width=GridLength.Auto});
        var name=Action(null,"",()=>SelectSoundPiece(index,lane.Active),"ExternalSoundHeader"+index,"EdSmallGhostButton");
        name.HorizontalContentAlignment=HorizontalAlignment.Left;name.HorizontalAlignment=HorizontalAlignment.Stretch;
        head.Children.Add(name);
        Button Tool(string icon,string tip,Action action,string id,int column)
        {
            var button=Action(icon,"",action,id+index,"EdSmallGhostButton",tip:tip);
            button.Width=button.Height=26;button.Padding=new Thickness(0);Grid.SetColumn(button,column);head.Children.Add(button);return button;
        }
        Tool("scissors","Split at playhead (S)",()=>lane.SplitAt(Position),"SplitSound",1);
        Tool("trash","Delete selected piece (Del)",lane.DeleteActive,"DeleteSound",2);
        Grid.SetRow(head,row);Grid.SetRow(lane,row);Grid.SetColumn(lane,2);tracks.Children.Add(head);tracks.Children.Add(lane);
        lane.Selected+=piece=>SelectSoundPiece(index,piece);
        lane.Changed+=pieces=>ChangeSoundRow(index,pieces);
        lane.Scrubbed+=t=>{model.SetPosition(t);Scrub?.Invoke(t,true);};
        soundRows.Add((definition,head,name,lane));
    }
    private void SyncSoundRows()
    {
        var sounds=selection.ExternalSounds;var rows=EditorSound.Lanes(sounds);
        for(int i=0;i<soundRows.Count;i++)
        {
            var row=soundRows[i];var pieces=i<rows.Length?rows[i].Select(k=>sounds[k]).ToArray():[];
            var sound=pieces.Length>0?pieces[0]:null;
            row.Row.Height=new GridLength(sound!=null?laneHeight+3+NativeExternalSoundLane.StripHeight:0);
            row.Head.Visibility=row.Lane.Visibility=sound!=null?Visibility.Visible:Visibility.Collapsed;
            row.Lane.SetSounds(pieces);
            row.Lane.SetSoloState(soloSounds.Contains(i),AnySolo&&!soloSounds.Contains(i));
            if(showAdvanced&&sound!=null&&ExternalSoundWaveform.Key(sound) is {} key&&
                visibleSoundWaves.Contains(key)&&soundWaves.TryGetValue(key,out var peaks))row.Lane.SetPeaks(peaks);
            else row.Lane.SetPeaks([]);
            if(sound!=null)
            {
                string name=$"{i+1}. {Path.GetFileName(sound.Source.Path)}";
                if(row.Header.Content is not TextBlock label||label.Text!=name)row.Header.Content=Label(name,12,"Fg1");
                AutomationProperties.SetName(row.Header,"Edit "+name);
                row.Header.ToolTip=$"{name} · {(sound.Muted?"Muted":$"{sound.Gain*100:0}%")} · edit in Audio";
            }
        }
    }
    private void RefreshSoundWaves()
    {
        var selected=selection.ExternalSounds.Select(ExternalSoundWaveform.Key).Distinct().ToArray();
        // Evict removed/replaced sources even when the Advanced timeline is hidden.
        foreach(var key in soundWaves.Keys.Where(k=>!selected.Contains(k)).ToArray())soundWaves.Remove(key);
        visibleSoundWaves.RemoveWhere(k=>!showAdvanced||!selected.Contains(k));
        var keys=showAdvanced?selected:[];
        if(requestedSoundWaves.SequenceEqual(keys))return;
        requestedSoundWaves=keys;
        var previous=soundWaveTask;
        soundWaveCancellation?.Cancel();soundWaveCancellation=null;
        if(keys.Length==0){foreach(var row in soundRows)row.Lane.SetPeaks([]);return;}
        var cts=CancellationTokenSource.CreateLinkedTokenSource(life.Token);soundWaveCancellation=cts;
        soundWaveTask=LoadSoundWavesAsync(previous,keys,cts);
    }
    private async Task LoadSoundWavesAsync(Task? previous,EditorSound[] keys,CancellationTokenSource cts)
    {
        var token=cts.Token;
        try
        {
            if(previous!=null)await previous;
            foreach(var key in keys)
            {
                token.ThrowIfCancellationRequested();
                if(visibleSoundWaves.Contains(key))continue;
                try
                {
                    float[] peaks;
                    if(soundWaves.TryGetValue(key,out var cached))
                    {
                        // A hidden timeline may have been left while the source
                        // changed. Recheck its exact stamp off the dispatcher;
                        // do not probe/decode or hold a handle on a cache hit.
                        await Task.Run(key.Source.Verify,token);
                        peaks=cached;
                    }
                    else peaks=await ExternalSoundWaveform.ExtractAsync(key,token);
                    if(disposed||token.IsCancellationRequested||!ReferenceEquals(soundWaveCancellation,cts))return;
                    soundWaves[key]=peaks;visibleSoundWaves.Add(key);SyncSoundRows();
                }
                catch(OperationCanceledException)when(token.IsCancellationRequested){return;}
                catch(Exception ex)
                {
                    if(disposed||token.IsCancellationRequested||!ReferenceEquals(soundWaveCancellation,cts))return;
                    soundWaves.Remove(key);visibleSoundWaves.Remove(key);SyncSoundRows();
                    Log.Failure(DiagnosticCategory.Editor,"Added sound waveform unavailable",ex);Report?.Invoke("Added sound waveform unavailable.");
                }
            }
        }
        catch(OperationCanceledException){}
        finally{if(ReferenceEquals(soundWaveCancellation,cts))soundWaveCancellation=null;cts.Dispose();}
    }
    internal void MoveExternalSound(int index,double offset)
    {
        if(disposed||index<0||index>=selection.ExternalSounds.Count||!double.IsFinite(offset))return;
        int row=RowOf(index),piece=Array.IndexOf(EditorSound.Lanes(selection.ExternalSounds)[row],index);
        var pieces=RowPieces(row);
        ChangeSoundRow(row,SoundPieces.Move(pieces,piece,offset-pieces[piece].Offset,source.Duration));
    }
    // Replaces one row's pieces, keeping the other rows' order.
    private void ChangeSoundRow(int row,EditorSound[] pieces)
    {
        var rows=EditorSound.Lanes(selection.ExternalSounds);
        if(disposed||row>=rows.Length)return;
        var next=new List<EditorSound>();
        for(int i=0;i<rows.Length;i++)
            if(i==row)next.AddRange(pieces);else next.AddRange(rows[i].Select(k=>selection.ExternalSounds[k]));
        if(next.SequenceEqual(selection.ExternalSounds))return;
        if(next.Count>EditorSound.MaxPieces){Report?.Invoke($"Keep at most {EditorSound.MaxPieces} sound pieces.");return;}
        if(pieces.Length==0)soloSounds.Clear();
        if(selection.Sounds==null&&next.Count<=1){SetSound(next.Count==0?null:next[0]);return;}
        Commit(selection.WithSounds(next));
    }
    private void AlignScrollbar()
    {
        double bar=stemScroll.ComputedVerticalScrollBarVisibility==Visibility.Visible?Math.Max(0,stemScroll.ActualWidth-stemScroll.ViewportWidth):0;
        if(Math.Abs(timelineTop.Margin.Right-bar)>.5)timelineTop.Margin=new Thickness(0,0,bar,0);
    }
    internal double TimelineExtraHeight=>advancedRuler.Height-NativeTimeline.RulerHeight;
    /// <summary>Card height without stem rows (margins, padding, In/Out, ruler, pan bar and header).</summary>
    internal double TimelineChrome
    {
        get
        {
            // Use the last arrangement and account for restored or removed
            // legacy rows before the next layout pass.
            double top=timelineTop.ActualHeight;
            if(top<=0)top=timelineTop.DesiredSize.Height;
            else if(advancedRuler.ActualHeight>0)top+=advancedRuler.Height-advancedRuler.ActualHeight;
            var c=timelineCard!;
            return c.Margin.Top+c.Margin.Bottom+c.Padding.Top+c.Padding.Bottom+top+SoundRowCount*NativeExternalSoundLane.StripHeight;
        }
    }
    private void AddStemRow(int ordinal)
    {
        var track=source.Tracks[ordinal];int index=track.Index;
        tracks.RowDefinitions.Add(new RowDefinition{Height=new GridLength(StemRow+3)});int row=tracks.RowDefinitions.Count-1;
        var head=new Border{CornerRadius=new CornerRadius(4),BorderThickness=new Thickness(3,0,0,0),BorderBrush=EditorPalette.Stem(ordinal),Padding=new Thickness(5,2,5,1),Margin=new Thickness(0,3,0,0)};
        head.SetResourceReference(Border.BackgroundProperty,"Raised2");Grid.SetRow(head,row);
        var g=new Grid();g.RowDefinitions.Add(new RowDefinition{Height=GridLength.Auto});g.RowDefinitions.Add(new RowDefinition{Height=new GridLength(1,GridUnitType.Star)});
        g.ColumnDefinitions.Add(new ColumnDefinition{Width=GridLength.Auto});g.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(1,GridUnitType.Star)});g.ColumnDefinitions.Add(new ColumnDefinition{Width=GridLength.Auto});
        var include=new CheckBox{VerticalAlignment=VerticalAlignment.Center,Margin=new Thickness(0,0,6,0),ToolTip="Include this track in the export"};include.SetResourceReference(FrameworkElement.StyleProperty,"EdCheck");
        AutomationProperties.SetAutomationId(include,"Track"+index);AutomationProperties.SetName(include,"Include "+track.Name+" in export");g.Children.Add(include);
        var name=Label(track.Name,12,"Fg1");name.ToolTip=$"{track.Name} · stem {ordinal+1}";Grid.SetColumn(name,1);g.Children.Add(name);
        var solo=new ToggleButton{Content="Solo",ToolTip="Preview only this track (doesn't affect the export)",Margin=new Thickness(4,0,0,0),Padding=new Thickness(7,0,7,0),Height=22,MinWidth=0};
        solo.SetResourceReference(FrameworkElement.StyleProperty,"EdSmallToggle");AutomationProperties.SetAutomationId(solo,"LaneSolo"+index);Grid.SetColumn(solo,2);g.Children.Add(solo);
        var level=new Grid{Margin=new Thickness(0,2,0,0),VerticalAlignment=VerticalAlignment.Center};Grid.SetRow(level,1);Grid.SetColumnSpan(level,3);
        level.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(1,GridUnitType.Star)});level.ColumnDefinitions.Add(new ColumnDefinition{Width=GridLength.Auto,MinWidth=82});
        var volume=new NativePointerSlider{Minimum=0,Maximum=200,SmallChange=1,LargeChange=10,DoubleClickValue=100,ToolTip="Volume (double-click for 100%)"};volume.SetResourceReference(FrameworkElement.StyleProperty,"EdRange");
        AutomationProperties.SetAutomationId(volume,"LaneGain"+index);AutomationProperties.SetName(volume,track.Name+" volume");level.Children.Add(volume);
        var fields=GainFields(index,"Lane",track.Name);Grid.SetColumn(fields,1);level.Children.Add(fields);
        g.Children.Add(level);head.Child=g;tracks.Children.Add(head);
        var lane=new NativeWaveformLane(model,ordinal,track.Name){Margin=new Thickness(0,3,0,0)};Grid.SetRow(lane,row);Grid.SetColumn(lane,2);tracks.Children.Add(lane);
        lane.Scrub+=(t,final)=>Scrub?.Invoke(t,final);lanes.Add(lane);stemRows.Add(level);
        include.Checked+=(_,_)=>{if(!syncing)SetTrack(index,true,volume.Value/100);};include.Unchecked+=(_,_)=>{if(!syncing)SetTrack(index,false,volume.Value/100);};
        solo.Checked+=(_,_)=>{if(!syncing)ToggleSolo(index,true);};solo.Unchecked+=(_,_)=>{if(!syncing)ToggleSolo(index,false);};
        volume.ValueChanged+=(_,_)=>{if(!syncing&&include.IsChecked==true)SetTrack(index,true,Math.Round(volume.Value)/100);};
        syncControls.Add(()=>{
            var current=selection.Tracks.SingleOrDefault(t=>t.Index==index);bool on=current!=null;double gain=current?.Gain??selection.DisabledTrackGains.GetValueOrDefault(index,1);
            include.IsChecked=on;volume.Value=gain*100;volume.IsEnabled=on;
            solo.IsChecked=soloTracks.Contains(index);lane.SetState(on,gain);
            AutomationProperties.SetName(solo,(soloTracks.Contains(index)?"Stop soloing ":"Solo ")+track.Name);
        });
    }
    private FrameworkElement GainFields(int index,string prefix,string trackName)
    {
        TextBox Field(bool decibels)
        {
            var box=new TextBox{Width=decibels?65:53,Height=22,FontSize=11,Margin=new Thickness(2,0,0,0),Padding=new Thickness(2,0,2,0),TextAlignment=TextAlignment.Right,VerticalContentAlignment=VerticalAlignment.Center};
            box.SetResourceReference(FrameworkElement.StyleProperty,"MuninnInspectorNumber");ThemeBox(box);
            string unit=decibels?"decibels":"percent";
            AutomationProperties.SetAutomationId(box,prefix+(decibels?"GainDb":"GainPercent")+index);
            AutomationProperties.SetName(box,trackName+" gain in "+unit);
            box.ToolTip=decibels?"Gain in dB (0 dB = 100%; Muted = silence; exact maximum +6.0206 dB)":"Gain in percent (0 to 200)";
            bool dirty=false;
            void Restore()
            {
                var track=selection.Tracks.SingleOrDefault(t=>t.Index==index);
                bool on=track!=null;double gain=track?.Gain??selection.DisabledTrackGains.GetValueOrDefault(index,1);
                box.IsEnabled=on;
                if(dirty&&box.IsKeyboardFocused&&on)return;
                bool before=syncing;syncing=true;
                try{box.Text=decibels?NativeGainMath.Decibels(on?gain:0):NativeGainMath.Percent(on?gain:0);dirty=false;}finally{syncing=before;}
            }
            void CommitField()
            {
                if(syncing||disposed||!dirty)return;
                dirty=false;
                if(box.IsEnabled&&NativeGainMath.TryParse(box.Text,decibels,out double gain))
                    SetTrack(index,true,gain,coalesceGain:false);
                else if(box.IsEnabled)Report?.Invoke("Enter a valid "+unit+" gain.");
                Restore();
            }
            box.TextChanged+=(_,_)=>{if(syncing)return;dirty=true;if(!box.IsKeyboardFocused)CommitField();};
            box.KeyDown+=(_,e)=>
            {
                if(e.Key==Key.Enter){CommitField();box.SelectAll();e.Handled=true;}
                else if(e.Key==Key.Escape){dirty=false;Restore();box.SelectAll();e.Handled=true;}
            };
            box.LostKeyboardFocus+=(_,_)=>CommitField();
            syncControls.Add(Restore);
            return box;
        }
        return Row(Field(false),Field(true));
    }
    private void SetTrack(int index,bool enabled,double gain,bool coalesceGain=true)
    {
        gain=Math.Clamp(Math.Round(gain,6),0,2);
        var next=selection.Tracks.Where(t=>t.Index!=index).ToList();if(enabled)next.Add(new(index,gain));
        var disabled=selection.DisabledTrackGains.ToDictionary(t=>t.Key,t=>t.Value);
        if(enabled)disabled.Remove(index);else disabled[index]=gain;
        bool gainOnly=enabled&&selection.Tracks.Any(t=>t.Index==index);
        // Editing a stem is an explicit request to hear the edited audio.
        // In source preview, switch back to edited preview before the edit is applied.
        bool resumePreview=!previewEdits;
        if(resumePreview)SetPreview(true,false);
        Commit(selection with{Tracks=next.OrderBy(t=>t.Index).ToArray(),DisabledTrackGains=disabled},gainOnly&&coalesceGain?"gain"+index:null);
        if(resumePreview)Preview?.Invoke(true);
        SyncAll();
    }
    private void ToggleSolo(int index,bool on)
    {
        if(on)soloTracks.Add(index);else soloTracks.Remove(index);
        if(AnySolo&&!previewEdits)SetPreview(true,false);
        SyncAll();Preview?.Invoke(previewEdits);
    }

    internal void ToggleSoundSolo(int index,bool on)
    {
        if(disposed||index<0||index>=selection.ExternalSounds.Count)return;
        if(on)soloSounds.Add(index);else soloSounds.Remove(index);
        if(AnySolo&&!previewEdits)SetPreview(true,false);
        SyncAll();Preview?.Invoke(previewEdits);
    }

    // ---------- Inspector (.insp) ----------
    private FrameworkElement BuildInspector()
    {
        var card=new Border{CornerRadius=new CornerRadius(12),ClipToBounds=true};card.SetResourceReference(Border.BackgroundProperty,"Raised");
        AutomationProperties.SetName(card,"Inspector");
        var dock=new DockPanel();card.Child=dock;
        var strip=new Border{Padding=new Thickness(5),BorderThickness=new Thickness(0,0,0,1)};strip.SetResourceReference(Border.BorderBrushProperty,"Line");DockPanel.SetDock(strip,Dock.Top);
        // .insp-tabs button{flex:1}: equal shares, but never narrower than the tab's own content.
        var tabGrid=new Grid();strip.Child=tabGrid;var tabList=new List<(RadioButton Tab,VIcon Icon,TextBlock Label)>();
        var scroll=new ScrollViewer{Content=tabBody,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled,Focusable=false,Padding=new Thickness(14,12,14,16)};
        var panels=new (string Name,string Icon,Func<FrameworkElement> Body)[]{("Clip","info",ClipTab),("Part","split",PartTab),("Audio","wave",AudioTab),("Crop","crop",CropTab),("Export","export",ExportTab)};
        // The tab key stays "Export" for navigation and automation. Its label names what the section holds: the output file size.
        static string TabLabel(string name)=>name=="Export"?"File size":name;
        foreach(var (name,icon,build) in panels)
        {
            var body=build();
            var label=new TextBlock{Text=TabLabel(name),VerticalAlignment=VerticalAlignment.Center};
            var glyph=Ink(new VIcon(icon,14){Margin=new Thickness(0,0,5,0),Visibility=Visibility.Collapsed});
            var tab=new RadioButton{GroupName="InspectorTabs"+GetHashCode(),Content=Row(glyph,label),ToolTip=name=="Export"?InterfaceText.Get("editor.export.tip"):name};tab.SetResourceReference(FrameworkElement.StyleProperty,"MuninnInspectorTab");
            AutomationProperties.SetAutomationId(tab,"InspectorTab"+name);AutomationProperties.SetName(tab,TabLabel(name)+" inspector");
            tab.Checked+=(_,_)=>{tabBody.Content=body;scroll.ScrollToTop();};
            tabs[name]=tab;tabGrid.ColumnDefinitions.Add(new ColumnDefinition());Grid.SetColumn(tab,tabList.Count);tabGrid.Children.Add(tab);tabList.Add((tab,glyph,label));
        }
        void FitTabs()
        {
            // A wide window can still have a narrow inspector after dragging its divider.
            double available=strip.ActualWidth-strip.Padding.Left-strip.Padding.Right;
            if(available<=0)return;
            // A tab can still report its previous desired size immediately after an icon
            // collapses. Measure the persistent labels and never pin a prior width on resize.
            static double LabelWidth(RadioButton tab,TextBlock label)=>
                Math.Ceiling(label.DesiredSize.Width)+tab.Margin.Left+tab.Margin.Right+tab.Padding.Left+tab.Padding.Right;
            double textWidth=0,iconWidth=0;
            foreach(var (tab,glyph,label) in tabList)
            {
                label.Measure(new Size(double.PositiveInfinity,double.PositiveInfinity));
                textWidth+=LabelWidth(tab,label);
                iconWidth+=glyph.Width+glyph.Margin.Right;
            }
            bool icons=textWidth+iconWidth<=available;
            double extra=Math.Max(0,available-textWidth)/tabList.Count;
            foreach(var (tab,glyph,label) in tabList)
            {
                glyph.Visibility=icons?Visibility.Visible:Visibility.Collapsed;
                tabGrid.ColumnDefinitions[Grid.GetColumn(tab)].Width=new GridLength(LabelWidth(tab,label)+extra,GridUnitType.Star);
            }
        }
        tabGrid.Loaded+=(_,_)=>FitTabs();
        strip.SizeChanged+=(_,e)=>{if(e.WidthChanged)FitTabs();};
        dock.Children.Add(strip);
        dock.Children.Add(scroll);
        tabs["Export"].IsChecked=true;
        return card;
    }
    internal void SelectTab(string name){if(tabs.TryGetValue(name,out var t))t.IsChecked=true;}
    internal void ShowExportOptions()=>optionsPanel.Visibility=Visibility.Visible;
    internal string SelectedTab=>tabs.FirstOrDefault(t=>t.Value.IsChecked==true).Key??"Export";
    private readonly StackPanel clipFacts=new();
    private readonly TextBlock clipTitle=new(){FontSize=13,TextTrimming=TextTrimming.CharacterEllipsis,VerticalAlignment=VerticalAlignment.Center};
    private readonly WrapPanel clipTags=new();
    private FrameworkElement ClipTab()
    {
        var titleField=new Button{HorizontalContentAlignment=HorizontalAlignment.Stretch,Height=32,Padding=new Thickness(10,0,10,0),ToolTip="Edit title, game, tags and bookmarks (F2)"};
        titleField.SetResourceReference(FrameworkElement.StyleProperty,"OutlineButton");titleField.Content=clipTitle;titleField.Click+=(_,_)=>EditDetails?.Invoke();
        AutomationProperties.SetAutomationId(titleField,"InspectorTitle");AutomationProperties.SetName(titleField,"Title");
        var title=Stack(8,GroupTitle("Title"),titleField);
        var tags=Stack(8,GroupTitle("Tags"),clipTags);
        var edit=Action("edit","Edit details…",()=>EditDetails?.Invoke(),"InspectorEditDetails","EdSmallButton");edit.HorizontalAlignment=HorizontalAlignment.Left;
        return Stack(12,title,clipFacts,tags,edit);
    }
    /// <summary>Actual clip facts from the library and probe; never synthesized.</summary>
    internal void SetClipDetails(string title,IEnumerable<(string Key,string Value)> facts,IEnumerable<string> tagList)
    {
        clipTitle.Text=title;clipTitle.SetResourceReference(TextBlock.ForegroundProperty,"Fg1");
        clipFacts.Children.Clear();
        foreach(var (k,v) in facts){var value=Label(v,12,"Fg1");value.MaxWidth=190;value.ToolTip=v;clipFacts.Children.Add(FieldRow(k,value));}
        clipTags.Children.Clear();
        foreach(var t in tagList)
        {
            var chip=new Border{CornerRadius=new CornerRadius(12),Height=24,Padding=new Thickness(9,0,9,0),Margin=new Thickness(0,0,6,6)};chip.SetResourceReference(Border.BackgroundProperty,"Raised2");
            chip.Child=Label("#"+t,12,"Fg2");clipTags.Children.Add(chip);
        }
        if(clipTags.Children.Count==0)clipTags.Children.Add(Label("No tags",12,"Fg3"));
    }
    /// <summary>Saved moments from the clip's actual annotations, drawn on the ruler.</summary>
    internal void SetBookmarks((double Seconds,string Label)[] marks)=>model.SetBookmarks(marks);
    private FrameworkElement PartTab()
    {
        removePart.SetResourceReference(FrameworkElement.StyleProperty,"EdSmallGhostButton");removePart.HorizontalAlignment=HorizontalAlignment.Left;removePart.Click+=(_,_)=>Remove();
        AutomationProperties.SetAutomationId(partList,"KeptParts");
        AutomationProperties.SetAutomationId(removePart,"RemoveRange");
        removePart.Foreground=new SolidColorBrush(EditorPalette.Hex("#FF6B6B"));
        return Stack(12,Stack(8,GroupTitle("Kept parts"),partList),
            Callout(InterfaceText.Get("editor.parts.help")),removePart);
    }
    private FrameworkElement AudioTab()
    {
        var list=new StackPanel();
        for(int i=0;i<source.Tracks.Length;i++)
        {
            var track=source.Tracks[i];int index=track.Index;
            var head=new Grid{MinHeight=28};head.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(1,GridUnitType.Star)});head.ColumnDefinitions.Add(new ColumnDefinition{Width=GridLength.Auto});
            var nameRow=new DockPanel{ToolTip=track.Name,VerticalAlignment=VerticalAlignment.Center};
            nameRow.Children.Add(Icon(stemIcons[i],16,EditorPalette.Stem(i)));
            nameRow.Children.Add(Spaced(Label(track.Name,12,"Fg1"),8));head.Children.Add(nameRow);
            var mute=new ToggleButton{Content="M",ToolTip="Leave out of the edit"};mute.SetResourceReference(FrameworkElement.StyleProperty,"EdMuteLaneToggle");AutomationProperties.SetAutomationId(mute,"InspectorMute"+index);
            var solo=new ToggleButton{Content="S",Margin=new Thickness(4,0,0,0),ToolTip="Solo in preview"};solo.SetResourceReference(FrameworkElement.StyleProperty,"EdSoloLaneToggle");AutomationProperties.SetAutomationId(solo,"InspectorSolo"+index);
            AutomationProperties.SetName(mute,"Mute "+track.Name+" in the edit");
            AutomationProperties.SetName(solo,"Solo "+track.Name+" in preview");
            var buttons=Row(mute,solo);Grid.SetColumn(buttons,1);head.Children.Add(buttons);
            var level=new Grid{MinHeight=28};level.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(1,GridUnitType.Star)});level.ColumnDefinitions.Add(new ColumnDefinition{Width=GridLength.Auto});
            var gain=new NativePointerSlider{Minimum=0,Maximum=200,SmallChange=1,LargeChange=10};gain.SetResourceReference(FrameworkElement.StyleProperty,"EdRange");AutomationProperties.SetAutomationId(gain,"InspectorGain"+index);AutomationProperties.SetName(gain,track.Name+" volume");level.Children.Add(gain);
            var fields=GainFields(index,"Inspector",track.Name);Grid.SetColumn(fields,1);level.Children.Add(fields);
            mute.Checked+=(_,_)=>{if(!syncing)SetTrack(index,false,gain.Value/100);};mute.Unchecked+=(_,_)=>{if(!syncing)SetTrack(index,true,gain.Value/100);};
            solo.Checked+=(_,_)=>{if(!syncing)ToggleSolo(index,true);};solo.Unchecked+=(_,_)=>{if(!syncing)ToggleSolo(index,false);};
            gain.ValueChanged+=(_,_)=>{if(!syncing&&mute.IsChecked!=true)SetTrack(index,true,Math.Round(gain.Value)/100);};
            syncControls.Add(()=>{var current=selection.Tracks.SingleOrDefault(t=>t.Index==index);bool on=current!=null;double g2=current?.Gain??selection.DisabledTrackGains.GetValueOrDefault(index,1);
                mute.IsChecked=!on;gain.Value=g2*100;gain.IsEnabled=on;solo.IsChecked=soloTracks.Contains(index);});
            var group=Stack(8,head,level);if(i>0)group.Margin=new Thickness(0,12,0,0);list.Children.Add(group);
        }
        var import=Stack(6,AudioImportButton(compact: false),Callout(UiText.Get("editor.audio.import.help")));
        var controls=SoundControls();
        if(source.Tracks.Length==0)return Stack(12,import,controls);
        return Stack(12,import,list,Callout(InterfaceText.Get("editor.tracks.help")),controls);
    }
    private Button AudioImportButton(bool compact)
    {
        var label = UiText.Get("editor.audio.import");
        var button = Action(compact ? "plus" : "folder", compact ? "" : label,
            () => ChooseSoundRequested?.Invoke(), compact ? "TimelineAddAudio" : "AddExternalSound", "EdSmallButton", tip: label);
        if (compact)
        {
            button.Width = button.Height = 26;
            button.Padding = new Thickness(0);
        }
        ToolTipService.SetShowOnDisabled(button, true);
        syncControls.Add(() =>
        {
            button.IsEnabled = source.Duration <= EditorSound.MaxDuration && SoundRowCount < EditorSound.MaxCount;
            button.ToolTip = button.IsEnabled ? (compact ? label : InterfaceText.Get("editor.sounds.tip"))
                : source.Duration > EditorSound.MaxDuration ? UiText.Get("editor.audio.toolong") : UiText.Get("editor.audio.full");
        });
        return button;
    }
    private FrameworkElement SoundControls()
    {
        var name=new TextBlock{TextWrapping=TextWrapping.Wrap,FontSize=12};name.SetResourceReference(TextBlock.ForegroundProperty,"Fg1");
        AutomationProperties.SetAutomationId(name,"AddedSoundName");
        soundStatus.SetResourceReference(TextBlock.ForegroundProperty,"Fg3");AutomationProperties.SetAutomationId(soundStatus,"AddedSoundStatus");
        var picker=new ComboBox{MinHeight=26};soundPicker=picker;AutomationProperties.SetAutomationId(picker,"ExternalSoundTrack");AutomationProperties.SetName(picker,"External sound track");
        int selectedSound=0;bool updatingSound=false;
        EditorSound? CurrentSound()=>selectedSound>=0&&selectedSound<selection.ExternalSounds.Count?selection.ExternalSounds[selectedSound]:null;
        void ChangeSound(EditorSound? value)
        {
            if(CurrentSound()==null)return;
            if(selection.Sounds==null&&value?.Muted!=true){SetSound(value);return;}
            var sounds=selection.ExternalSounds.ToList();
            if(value==null)sounds.RemoveAt(selectedSound);
            else
            {
                // Volume and mute belong to the whole row, not one piece of it.
                foreach(int i in EditorSound.Lanes(selection.ExternalSounds)[RowOf(selectedSound)])sounds[i]=sounds[i] with{Gain=value.Gain,Muted=value.Muted};
                sounds[selectedSound]=value;
            }
            Commit(selection.WithSounds(sounds));
        }
        TextBox Field(string id,string label)
        {
            var box=new TextBox{Width=76,MinHeight=26,HorizontalContentAlignment=HorizontalAlignment.Right};
            AutomationProperties.SetAutomationId(box,id);AutomationProperties.SetName(box,label);return box;
        }
        var offset=Field("SoundOffset","Start on clip in seconds");
        var start=Field("SoundTrimStart","Source trim start in seconds");
        var length=Field("SoundTrimLength","Source trim length in seconds");
        var gain=Field("SoundGain","Added sound gain percent");
        var muted=new CheckBox{Content="Mute sound"};AutomationProperties.SetAutomationId(muted,"MuteExternalSound");
        var solo=new CheckBox{Content="Solo in preview",ToolTip="Preview only soloed tracks; export is unchanged."};AutomationProperties.SetAutomationId(solo,"SoloExternalSound");
        static string Number(double n)=>n.ToString("0.######",CultureInfo.InvariantCulture);
        static bool Parse(TextBox box,out double n)=>double.TryParse(box.Text,NumberStyles.Float,CultureInfo.InvariantCulture,out n)&&double.IsFinite(n);
        var apply=Action("check","Apply",()=>{
            if(CurrentSound() is not {} sound||!Parse(offset,out double at)||!Parse(start,out double from)||!Parse(length,out double len)||!Parse(gain,out double percent))
            {Report?.Invoke("Enter numeric sound placement, trim and gain values.");return;}
            ChangeSound(sound with{Offset=at,TrimStart=from,TrimLength=len,Gain=percent/100});
        },"ApplyExternalSound","EdSmallButton");
        var remove=Action("x","Remove",()=>ChangeSound(null),"RemoveExternalSound","EdSmallGhostButton");
        var place=Action(null,"Place at playhead",()=>{if(CurrentSound() is {} s)ChangeSound(s with{Offset=Math.Clamp(Position,0,Math.Max(0,source.Duration-EditorSound.MinTrim))});},"PlaceExternalSound","EdSmallGhostButton");
        var fields=Stack(6,FieldRow("Start on clip (s)",offset),place,FieldRow("Trim start (s)",start),FieldRow("Trim length (s)",length),FieldRow("Gain (%)",gain),muted,solo,Row(apply,remove));
        void SyncSound()
        {
            updatingSound=true;
            try{
            var sounds=selection.ExternalSounds;
            selectedSound=Math.Clamp(selectedSound,0,Math.Max(0,sounds.Count-1));
            var rows=EditorSound.Lanes(sounds);
            var labels=sounds.Select((s,i)=>
            {
                int row=RowOf(i);
                return $"{row+1}. {Path.GetFileName(s.Source.Path)}"+(rows[row].Length>1?$" · {Array.IndexOf(rows[row],i)+1}/{rows[row].Length}":"");
            }).ToArray();
            if(!picker.Items.Cast<string>().SequenceEqual(labels)){picker.Items.Clear();foreach(var label in labels)picker.Items.Add(label);}
            picker.SelectedIndex=sounds.Count==0?-1:selectedSound;picker.Visibility=sounds.Count>0?Visibility.Visible:Visibility.Collapsed;
            var sound=CurrentSound();
            fields.Visibility=sound!=null?Visibility.Visible:Visibility.Collapsed;
            name.Text=sound!=null?Path.GetFileName(sound.Source.Path)+" · "+Number(sound.SourceDuration)+" s":"No added sound";
            if(sound!=null){offset.Text=Number(sound.Offset);start.Text=Number(sound.TrimStart);length.Text=Number(sound.TrimLength);gain.Text=Number(sound.Gain*100);muted.IsChecked=sound.Muted;solo.IsChecked=soloSounds.Contains(RowOf(selectedSound));}
            }finally{updatingSound=false;}
        }
        picker.SelectionChanged+=(_,_)=>
        {
            if(updatingSound||picker.SelectedIndex<0)return;
            selectedSound=picker.SelectedIndex;
            int row=RowOf(selectedSound);
            if(row>=0&&row<soundRows.Count)soundRows[row].Lane.Select(Array.IndexOf(EditorSound.Lanes(selection.ExternalSounds)[row],selectedSound));
            SyncSound();
        };
        muted.Checked+=(_,_)=>{if(!updatingSound&&CurrentSound() is {} s)ChangeSound(s with{Muted=true});};
        muted.Unchecked+=(_,_)=>{if(!updatingSound&&CurrentSound() is {} s)ChangeSound(s with{Muted=false});};
        solo.Checked+=(_,_)=>{if(!updatingSound)ToggleSoundSolo(RowOf(selectedSound),true);};
        solo.Unchecked+=(_,_)=>{if(!updatingSound)ToggleSoundSolo(RowOf(selectedSound),false);};
        syncControls.Add(SyncSound);
        return Stack(8,GroupTitle("Added sounds"),picker,name,fields,soundStatus,
            Callout(InterfaceText.Get("editor.sounds.help")));
    }
    internal void SetSoundPreviewStatus(string text)=>soundStatus.Text=text;
    internal bool SetSound(EditorSound? sound)
    {
        if(disposed)return false;
        sound=sound?.Fit(source.Duration);
        if(sound!=null&&!sound.Valid(source.Duration))
        {Report?.Invoke("Choose valid sound placement, trim and gain.");return false;}
        bool resume=sound!=null&&!previewEdits;
        if(resume)SetPreview(true,false);
        if(sound!=null&&(sound.Muted||EditorSound.IsVideoFile(sound.Source.Path)))Commit(selection.WithSounds([sound]));
        else Commit(selection with{Sound=sound,Sounds=null});
        if(resume)Preview?.Invoke(true);
        if(sound==null)SetSoundPreviewStatus("");
        return sound==null?!selection.HasSounds:selection.ExternalSounds.Count==1&&selection.ExternalSounds[0]==sound;
    }
    internal bool AddSounds(IReadOnlyList<EditorSound> sounds)
    {
        if(disposed||sounds.Count==0)return false;
        var next=selection.ExternalSounds.Concat(sounds.Select(s=>s.Fit(source.Duration))).ToArray();
        if(!EditorSound.ValidCollection(next,source.Duration)){Report?.Invoke("Choose up to eight valid sounds.");return false;}
        bool resume=!previewEdits;
        if(resume)SetPreview(true,false);
        Commit(selection.WithSounds(next));
        if(resume)Preview?.Invoke(true);
        return selection.ExternalSounds.SequenceEqual(next);
    }
    private FrameworkElement CropTab()
    {
        var grid=new UniformGrid{Columns=3};
        foreach(var a in Aspects)
        {
            var shape=new Border{Width=a.W,Height=a.H,BorderThickness=new Thickness(1.5),CornerRadius=new CornerRadius(3),HorizontalAlignment=HorizontalAlignment.Center};
            shape.SetBinding(Border.BorderBrushProperty,new System.Windows.Data.Binding("Foreground"){RelativeSource=new System.Windows.Data.RelativeSource(System.Windows.Data.RelativeSourceMode.FindAncestor,typeof(RadioButton),1)});
            var content=new StackPanel{HorizontalAlignment=HorizontalAlignment.Center};content.Children.Add(shape);content.Children.Add(new TextBlock{Text=a.Tile,Margin=new Thickness(0,6,0,0),HorizontalAlignment=HorizontalAlignment.Center});
            var tile=new RadioButton{GroupName="Aspect"+GetHashCode(),Content=content,Margin=new Thickness(0,0,6,6)};tile.SetResourceReference(FrameworkElement.StyleProperty,"MuninnInspectorAspect");
            AutomationProperties.SetAutomationId(tile,"CropAspect:"+a.Key);AutomationProperties.SetName(tile,a.Menu);
            tile.Checked+=(_,_)=>{if(syncing)return;if(a.Ratio is double r)CropAspect(r,CurrentPosition());else SetCrop(null);};
            aspectChoices[a.Key]=tile;grid.Children.Add(tile);
        }
        grid.Margin=new Thickness(0,0,-6,-6);
        foreach(var (key,label) in new[]{("left","Left"),("center","Center"),("right","Right")})
        {
            var r=Choice("CropPos"+GetHashCode(),label,"CropPosition:"+key);r.Checked+=(_,_)=>{if(!syncing&&selection.Crop!=null)CropAspect((double)selection.Crop.W/selection.Crop.H,key);};positionChoices[key]=r;
        }
        var position=FieldRow("Position",Segment(positionChoices["left"],positionChoices["center"],positionChoices["right"]));
        AutomationProperties.SetAutomationId(customRatio,"CustomCropAspect");customRatio.SetResourceReference(FrameworkElement.StyleProperty,"MuninnInspectorNumber");customRatio.Width=72;customRatio.ToolTip="Custom width:height";ThemeBox(customRatio);
        var applyRatio=Action(null,"Apply aspect ratio",()=>{if(TryAspect(customRatio.Text,out double ratio))CropAspect(ratio,CurrentPosition());else Report?.Invoke("Enter a positive width:height aspect.");},"ApplyCustomCropAspect","EdSmallButton");
        applyRatio.HorizontalAlignment=HorizontalAlignment.Left;applyRatio.ToolTip=InterfaceText.Get("editor.aspect.tip");
        var custom=FieldRow("Custom ratio",customRatio);
        var clear=Action(null,"Clear crop",()=>SetCrop(null),"ClearCrop");clear.HorizontalAlignment=HorizontalAlignment.Left;
        var scope=Label("",12,"Fg1",FontWeights.SemiBold);AutomationProperties.SetAutomationId(scope,"CropPartScope");
        var copy=new Button{Content="Copy crop to other part(s)",HorizontalAlignment=HorizontalAlignment.Left};
        copy.SetResourceReference(FrameworkElement.StyleProperty,"EdSmallButton");AutomationProperties.SetAutomationId(copy,"CopyPartCrop");
        copy.Click+=(_,_)=>{var menu=new ContextMenu{PlacementTarget=copy,Placement=PlacementMode.Bottom};var choices=BuildCopyCropMenu();while(choices.Items.Count>0){var item=choices.Items[0];choices.Items.RemoveAt(0);menu.Items.Add(item);}copy.ContextMenu=menu;menu.Closed+=(_,_)=>{if(ReferenceEquals(copy.ContextMenu,menu))copy.ContextMenu=null;};menu.IsOpen=true;};
        syncControls.Add(()=>{scope.Text=$"Selected part {SelectedPart+1} only";copy.IsEnabled=Parts.Parts.Length>1&&selection.Crop!=null;});
        var note=Label(InterfaceText.Get("editor.aspect.help"),12,"Fg3");note.TextWrapping=TextWrapping.Wrap;note.TextTrimming=TextTrimming.None;
        var live=Action("crop","Edit crop on video…",()=>EditVideoCrop?.Invoke(),"AdvancedVideoCrop","EdSmallButton");
        var automatic=automaticCrop=Action("crop","Auto Frame",ShowFrameChoices,"AdvancedAutoCrop","EdSmallButton");
        return Stack(12,scope,automatic,GroupTitle("Aspect ratio"),grid,position,custom,applyRatio,live,clear,copy,note);
    }
    internal MenuItem BuildCopyCropMenu()
    {
        FlushGesture();var before=selection;var parts=Parts;var sourceId=parts.SelectedId;
        var menu=new MenuItem{Header="Copy crop to other part(s)",IsEnabled=parts.Selected.Crop!=null&&parts.Parts.Length>1};
        AutomationProperties.SetAutomationId(menu,"CopyPartCropMenu");
        var targets=parts.Parts.Where(p=>p.Id!=sourceId).ToArray();
        var choices=new List<(Guid Id,MenuItem Item)>();
        var apply=new MenuItem{Header="Copy to selected parts",IsEnabled=false};AutomationProperties.SetAutomationId(apply,"ApplyCopyPartCrop");
        foreach(var p in targets)
        {
            int index=Array.FindIndex(parts.Parts,x=>x.Id==p.Id);
            var item=new MenuItem{Header=$"Part {index+1}",IsCheckable=true,StaysOpenOnClick=true};
            AutomationProperties.SetAutomationId(item,"CopyCropPart"+index);
            choices.Add((p.Id,item));menu.Items.Add(item);
            item.Checked+=(_,_)=>apply.IsEnabled=choices.Any(x=>x.Item.IsChecked);
            item.Unchecked+=(_,_)=>apply.IsEnabled=choices.Any(x=>x.Item.IsChecked);
        }
        apply.Click+=(_,_)=>CopyCropToParts(before,choices.Where(x=>x.Item.IsChecked).Select(x=>x.Id).ToArray());menu.Items.Add(apply);
        if(targets.Length>1)
        {
            var all=new MenuItem{Header="Copy to all other parts"};AutomationProperties.SetAutomationId(all,"CopyCropAllOthers");
            all.Click+=(_,_)=>CopyCropToParts(before,targets.Select(p=>p.Id).ToArray());menu.Items.Add(all);
        }
        return menu;
    }
    internal bool CopyCropToParts(EditSelection before,IReadOnlyList<Guid> targets)
    {
        if(disposed||!ReferenceEquals(selection,before)||Parts.Selected.Crop is not {} crop)return false;
        var sourceId=Parts.SelectedId;
        if(!EditorParts.ValidCrop(crop,source.Width,source.Height)||targets.Count==0||
            targets.Distinct().Count()!=targets.Count||targets.Any(id=>id==sourceId||!Parts.Parts.Any(p=>p.Id==id)))return false;
        var next=Parts with{Parts=Parts.Parts.Select(p=>targets.Contains(p.Id)?p.WithCrop(crop):p).ToArray()};
        Commit(next.Project(selection));
        return targets.All(id=>Parts.Parts.Single(p=>p.Id==id).Crop==crop);
    }
    private string CurrentPosition()
    {
        if(selection.Crop is not {} c)return "center";
        if(c.W<source.Width/2*2){if(c.X<=1)return "left";if(c.X+c.W>=source.Width/2*2-1)return "right";}
        else if(c.H<source.Height/2*2){if(c.Y<=1)return "left";if(c.Y+c.H>=source.Height/2*2-1)return "right";}
        return "center";
    }
    private FrameworkElement ExportTab()
    {
        separate.Content="Separate files";separate.GroupName=combined.GroupName="Scope"+GetHashCode();combined.Content="One file, repeat overlaps";
        foreach(var r in new[]{separate,combined})r.SetResourceReference(FrameworkElement.StyleProperty,"EdSegButton");
        AutomationProperties.SetAutomationId(separate,"ExportPartsScope");AutomationProperties.SetName(separate,"Export parts as separate files");AutomationProperties.SetAutomationId(combined,"ExportPartsCombined");
        separate.IsChecked=true;separate.Checked+=(_,_)=>OutputChanged();combined.Checked+=(_,_)=>OutputChanged();
        void OutputChanged(){SyncAll();if(previewEdits)Preview?.Invoke(true);}
        scopeHost=FullSegment(separate,combined);
        qualityHigh.Content=OptionContent("Standard quality",InterfaceText.Get("editor.quality.standard"));
        qualitySize.Content=OptionContent("Fit an upload limit","For chat apps. Re-encodes to stay under the chosen size.");
        foreach(var q in new[]{qualityHigh,qualitySize}){q.GroupName="Quality"+GetHashCode();q.SetResourceReference(FrameworkElement.StyleProperty,"MuninnInspectorOption");}
        AutomationProperties.SetAutomationId(qualityHigh,"ExportQualityStandard");AutomationProperties.SetName(qualityHigh,"Standard quality");
        AutomationProperties.SetAutomationId(qualitySize,"ExportQualitySize");AutomationProperties.SetName(qualitySize,"Fit an upload limit");
        qualityHigh.Checked+=(_,_)=>{if(!syncing&&selection.Quality=="size")Commit(selection with{Quality="high",SizeMB=null});};
        qualitySize.Checked+=(_,_)=>{if(!syncing&&selection.Quality!="size")Commit(selection with{Quality="size",SizeMB=selection.SizeMB??25});};
        var caps=new List<RadioButton>();
        foreach(var mb in new[]{10,25,50,100}){var r=Choice("Cap"+GetHashCode(),mb+" MB","ExportSize:"+mb);r.HorizontalAlignment=HorizontalAlignment.Stretch;r.Checked+=(_,_)=>{if(!syncing)Commit(selection with{Quality="size",SizeMB=mb});};capChoices[mb.ToString(CultureInfo.InvariantCulture)]=r;caps.Add(r);}
        var capGrid=new UniformGrid{Rows=1,Columns=caps.Count};foreach(var c in caps)capGrid.Children.Add(c);sizeCaps.Child=capGrid;sizeCaps.SetResourceReference(FrameworkElement.StyleProperty,"EdSegHost");
        estimate.TextWrapping=TextWrapping.Wrap;estimate.FontSize=12;estimate.LineHeight=17;estimate.SetResourceReference(TextBlock.ForegroundProperty,"Fg2");
        var est=new Border{CornerRadius=new CornerRadius(10),Padding=new Thickness(11,9,11,9),Child=estimate};est.SetResourceReference(Border.BackgroundProperty,"Sunken");
        var options=Action("sliders","Export options…",()=>{optionsPanel.Visibility=optionsPanel.Visibility==Visibility.Visible?Visibility.Collapsed:Visibility.Visible;},"ExportOptions","StandardButton");
        options.HorizontalAlignment=HorizontalAlignment.Stretch;
        var formats=new WrapPanel();
        var formatsAvailable=Containers.Choices.Select(c=>(Key:c.Key,Container:c)).ToList();
        if(EditorExportService.SourceContainer(source.SourceExtension) is {} original)
            formatsAvailable.Insert(0,("source",original));
        foreach(var (key,container) in formatsAvailable)
        {
            var label=key=="source"?"Source ("+container.Extension+")":key.ToUpperInvariant();
            var r=Choice("Format"+GetHashCode(),label,key=="source"?"ExportFormatSource":"ExportFormat"+label);
            r.ToolTip=container.Label;
            r.Checked+=(_,_)=>{
                if(syncing)return;
                var supportsCap=EditorExportService.SupportsSize(container);
                var encoder=key=="source"?null:selection.NativeEncoder;
                if(!container.HasVideo||encoder!=null&&!(VideoEncoders.Find(encoder) is {} e&&container.VideoFamilies.Contains(e.Family)))encoder=null;
                Commit(selection with{Format=key,NativeEncoder=encoder,Quality=!supportsCap&&selection.Quality=="size"?"high":selection.Quality,SizeMB=supportsCap?selection.SizeMB:null});
            };
            formatChoices[key]=r;formats.Children.Add(r);
        }
        AutomationProperties.SetAutomationId(encoderChoice,"ExportVideoEncoder");
        AutomationProperties.SetName(encoderChoice,"Video encoder");
        encoderChoice.SelectionChanged+=(_,_)=>{if(!syncing&&encoderChoice.SelectedValue is string id)Commit(selection with{NativeEncoder=id});};
        encoderChoice.Loaded+=async(_,_)=>{
            if(availableExportEncoders!=null)return;
            try
            {
                var result=await VideoEncoders.GetAvailableAsync().WaitAsync(life.Token);
                if(life.IsCancellationRequested)return;
                availableExportEncoders=result;
                bool was=syncing;syncing=true;try{SyncOutputEncoder();}finally{syncing=was;}
            }
            catch(OperationCanceledException){}
            catch(Exception){Report?.Invoke("Encoder discovery unavailable. Export checks the selected encoder.");}
        };
        foreach(var (key,label) in new[]{("best","Best"),("high","High"),("good","Good"),("small","Small")}){var r=Choice("Encode"+GetHashCode(),label,"ExportQuality"+label);r.Checked+=(_,_)=>{if(!syncing)Commit(selection with{Quality=key,SizeMB=null});};qualityChoices[key]=r;}
        optionsPanel.Children.Add(FieldRow("Format",formats));
        optionsPanel.Children.Add(FieldRow("Video encoder",encoderChoice));
        var resolutions=new WrapPanel();
        foreach(int side in EditorExportService.ResolutionPresets)
        {
            var r=Choice("Resolution"+GetHashCode(),side==0?"Original":side+"p","ExportResolution:"+side);
            r.Checked+=(_,_)=>{if(!syncing&&r.IsEnabled)Commit(selection with{NativeMaxShortSide=side});};
            resolutionChoices.Add(side,r);resolutions.Children.Add(r);
        }
        optionsPanel.Children.Add(FieldRow("Resolution",resolutions));
        var encode=FieldRow("Picture quality",Segment(qualityChoices["best"],qualityChoices["high"],qualityChoices["good"],qualityChoices["small"]));encode.Margin=new Thickness(0,8,0,0);optionsPanel.Children.Add(encode);
        var audioNote=Label("Audio: enabled stems mixed to one track.",12,"Fg3");audioNote.Margin=new Thickness(0,8,0,0);audioNote.TextWrapping=TextWrapping.Wrap;optionsPanel.Children.Add(audioNote);
        return Stack(12,Stack(8,GroupTitle("Parts to include"),exportParts),scopeHost,qualityHigh,qualitySize,sizeCaps,GroupTitle("Estimated output size"),est,options,optionsPanel);
    }
    private void SyncOutputEncoder()
    {
        var c=EditorExportService.OutputContainer(selection.Format,source.SourceExtension);
        encoderChoice.IsEnabled=c.HasVideo;
        var choices=VideoEncoders.All.Where(e=>e.Export&&c.VideoFamilies.Contains(e.Family)&&
            (availableExportEncoders?.Contains(e.Id)??!e.Hardware)).ToArray();
        if(encoderChoice.ItemsSource is not VideoEncoder[] previous||!previous.SequenceEqual(choices))encoderChoice.ItemsSource=choices;
        var preferred=c.HasVideo?selection.NativeEncoder??EditorExportService.DefaultEncoder(c,selection.Format=="source"?source.SourceVideoCodec:null):null;
        encoderChoice.SelectedValue=choices.Any(e=>e.Id==preferred)?preferred:selection.NativeEncoder==null?choices.FirstOrDefault(e=>!e.Hardware)?.Id:null;
        encoderChoice.ToolTip=selection.NativeEncoder!=null&&!choices.Any(e=>e.Id==selection.NativeEncoder)?"Selected encoder is unavailable. Choose another.":null;
        qualitySize.IsEnabled=EditorExportService.SupportsSize(c);
    }
    private int ValidResolution(EditSelection value)
    {
        var c=EditorExportService.OutputContainer(value.Format,source.SourceExtension);
        int limit=EditorExportService.EffectiveExportShortSide(source.Width,source.Height,value,
            separate.IsChecked==true);
        return (c.HasVideo||c.IsGif)&&EditorExportService.ResolutionPresets.Contains(value.NativeMaxShortSide)&&
            value.NativeMaxShortSide<=limit?value.NativeMaxShortSide:0;
    }
    private void SyncResolutionChoices()
    {
        var c=EditorExportService.OutputContainer(selection.Format,source.SourceExtension);
        int limit=EditorExportService.EffectiveExportShortSide(source.Width,source.Height,selection,SeparateOutputs);
        int valid=ValidResolution(selection);
        if(selection.NativeMaxShortSide!=valid)selection=selection with{NativeMaxShortSide=valid};
        foreach(var (side,item) in resolutionChoices)
        {
            item.IsEnabled=(c.HasVideo||c.IsGif)&&side<=limit;
            item.IsChecked=side==valid;
            item.ToolTip=side>limit?"This resolution is larger than the edited clip.":null;
            ToolTipService.SetShowOnDisabled(item,true);
        }
    }
    private static FrameworkElement OptionContent(string title,string detail)
    {
        var p=new StackPanel();p.Children.Add(new TextBlock{Text=title,FontWeight=FontWeights.SemiBold,FontSize=13});
        var d=new TextBlock{Text=detail,FontSize=12,LineHeight=16,TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,2,0,0)};d.SetResourceReference(TextBlock.ForegroundProperty,"Fg2");p.Children.Add(d);return p;
    }

    // ---------- state ----------
    internal int StemCount=>source.Tracks.Length+SoundRowCount;
    /// <summary>Stem row height (original 54 DIP); compressed only when the stage would fall below its minimum.</summary>
    internal void SetLaneHeight(double value)
    {
        value=Math.Round(Math.Clamp(value,MinStemRow,MaxStemRow));if(Math.Abs(value-laneHeight)<.5)return;laneHeight=value;
        for(int i=0;i<source.Tracks.Length;i++)tracks.RowDefinitions[i].Height=new GridLength(value+3);
        for(int i=0,rows=SoundRowCount;i<soundRows.Count;i++)soundRows[i].Row.Height=new GridLength(i<rows?value+3+NativeExternalSoundLane.StripHeight:0);
        foreach(var level in stemRows)level.Visibility=value<46?Visibility.Collapsed:Visibility.Visible;
    }
    /// <summary>Largest stem row when the timeline divider enlarges the editing area.</summary>
    internal const double MaxStemRow=96;
    private double laneHeight=StemRow;
    internal double LaneHeight=>laneHeight;
    internal void SetTier(EditorTier value){if(tierApplied&&tier==value)return;tierApplied=true;tier=value;foreach(var rule in tierRules)rule(value);RefreshParts(force:true);}
    internal void FlushGesture(){quickRuler.FlushGesture();advancedRuler.FlushGesture();foreach(var lane in lanes)lane.FlushGesture();foreach(var row in soundRows)row.Lane.FlushGesture();}
    /// <summary>Esc during a ruler or lane gesture restores the pre-gesture state.</summary>
    internal bool CancelGestures()
    {
        bool any=Gesturing;quickRuler.CancelGesture();advancedRuler.CancelGesture();foreach(var lane in lanes)lane.CancelGesture();foreach(var row in soundRows)row.Lane.CancelGesture();return any;
    }
    private void Commit(EditSelection next,string? coalesce=null)
    {
        if(disposed)return;
        next=Fitted(next,source.Duration);
        var parts=next.NativeParts??Parts;
        // Range/crop gestures update the selected identity, not its neighbours.
        // Add/remove/reset/history carry an explicit replacement snapshot.
        if(ReferenceEquals(parts,Parts))
        {
            if(!next.Ranges.SequenceEqual(selection.Ranges))parts=parts.WithRanges(next.Ranges);
            if(next.Crop!=selection.Crop)parts=parts.WithCrop(next.Crop);
        }
        if(parts.Validate(source.Duration,source.Width,source.Height) is {} error){Report?.Invoke(error);Update();return;}
        if(!EditorSound.ValidCollection(next.ExternalSounds,source.Duration))
        {Report?.Invoke("Added sound requires valid placement.");Update();return;}
        next=parts.Project(next);
        next=next with{NativeMaxShortSide=ValidResolution(next)};
        if(next.Sound==selection.Sound&&(next.Sounds==null)==(selection.Sounds==null)&&next.ExternalSounds.SequenceEqual(selection.ExternalSounds)&&next.Format==selection.Format&&next.NativeEncoder==selection.NativeEncoder&&next.NativeMaxShortSide==selection.NativeMaxShortSide&&next.Quality==selection.Quality&&next.SizeMB==selection.SizeMB&&parts.SelectedId==Parts.SelectedId&&parts.Parts.SequenceEqual(Parts.Parts)&&next.Tracks.SequenceEqual(selection.Tracks)&&next.DisabledTrackGains.OrderBy(t=>t.Key).SequenceEqual(selection.DisabledTrackGains.OrderBy(t=>t.Key)))return;
        long now=Environment.TickCount64;bool merge=coalesce!=null&&coalesce==coalesceKey&&now<coalesceUntil&&undo.Count>0;
        coalesceKey=coalesce;coalesceUntil=now+700;
        if(!restoring&&!merge){undo.Push(selection);redo.Clear();if(undo.Count>50){var keep=undo.Take(50).Reverse().ToArray();undo.Clear();foreach(var v in keep)undo.Push(v);}}
        bool rangesChanged=!next.Ranges.SequenceEqual(selection.Ranges)||parts.SelectedId!=Parts.SelectedId;
        static IEnumerable<EditorSound> RowKeys(EditSelection s)=>EditorSound.Lanes(s.ExternalSounds).Select(r=>ExternalSoundWaveform.Key(s.ExternalSounds[r[0]]));
        if(!RowKeys(selection).SequenceEqual(RowKeys(next)))soloSounds.Clear();
        selection=next;Update();Changed?.Invoke();HistoryChanged?.Invoke();if(rangesChanged)RangeSelectionChanged?.Invoke();
    }
    private void SyncAll(){syncing=true;try{foreach(var sync in syncControls)sync();SyncResolutionChoices();}finally{syncing=false;}SyncSoundRows();RefreshEstimate();}
    private void Update()
    {
        model.SetParts(Parts);
        SyncSoundRows();RefreshSoundWaves();
        syncing=true;try{
            foreach(var sync in syncControls)sync();
            string aspect=CurrentAspect();foreach(var (k,r) in aspectChoices)r.IsChecked=k==aspect;
            string pos=CurrentPosition();foreach(var (k,r) in positionChoices){r.IsChecked=k==pos;r.IsEnabled=selection.Crop!=null&&aspect!="orig";}
            foreach(var (k,r) in formatChoices)r.IsChecked=k==selection.Format;
            SyncOutputEncoder();SyncResolutionChoices();
            foreach(var (k,r) in qualityChoices)r.IsChecked=k==selection.Quality;
            qualityHigh.IsChecked=selection.Quality!="size";qualitySize.IsChecked=selection.Quality=="size";
            foreach(var (k,r) in capChoices)r.IsChecked=selection.Quality=="size"&&selection.SizeMB is double mb&&Math.Abs(mb-double.Parse(k,CultureInfo.InvariantCulture))<.001;
            sizeCaps.Visibility=selection.Quality=="size"?Visibility.Visible:Visibility.Collapsed;
            string frame = Parts.Selected.Framing switch { null=>"Auto Frame", { Dynamic:null }=>"Manual Zoom", _=>"Dynamic Zoom" };
            aspectLabel.Text=cropSampling?"Cancel analysis":$"{frame} · "+(aspect=="orig"?AspectName(source.Width,source.Height):aspect=="custom"?$"{selection.Crop!.W} × {selection.Crop.H}":Aspects.First(a=>a.Key==aspect).Tile);
        }finally{syncing=false;}
        RefreshParts(force:true);RefreshEstimate();
    }
    private void RefreshEstimate()
    {
        double kept=MediaRanges.TotalDuration(selection.Ranges);int parts=selection.Ranges.Length;
        bool split=SeparateOutputs;
        var (w,h)=Parts.Canvas(source.Width,source.Height);int stems=selection.Tracks.Length+EditorSound.Lanes(selection.ExternalSounds).Count(r=>r.Any(i=>!selection.ExternalSounds[i].Muted));
        var container=EditorExportService.OutputContainer(selection.Format,source.SourceExtension);
        string dimensions=container.IsAudioOnly?"audio only":split?"individual crop sizes":$"{w} × {h}";
        string files=split?$"{parts} files":"1 file";
        string size=selection.Quality=="size"&&selection.SizeMB is double mb?$" under {mb.ToString("0.##",CultureInfo.InvariantCulture)} MB{(split?" each":"")}":"";
        estimate.Text=$"{files}{size} · {Fmt.Time(kept)} kept · {container.Extension.TrimStart('.').ToUpperInvariant()}, {dimensions} · {(container.IsGif?"no audio (GIF)":stems==0?"no audio":stems==1?"1 stem":$"{stems} stems mixed to one track")}";
        multiNote.Text=parts>1?$"{Fmt.Time(kept)} · "+(split?"separate files":"one file, overlaps repeated"):"";
    }
    /// <summary>In/Out values, length text, part lists and contextual actions for the selected range.</summary>
    private void RefreshParts(bool force=false)
    {
        int sel=SelectedPart;var r=selection.Ranges[sel];int count=selection.Ranges.Length;
        multiNote.Visibility=count>1&&tier==EditorTier.Wide?Visibility.Visible:Visibility.Collapsed;
        syncing=true;
        try
        {
            foreach(var (inBox,outBox,length) in inOutEditors)
            {
                if(!inBox.IsKeyboardFocused)inBox.Text=Fmt.Time(r.Start);
                if(!outBox.IsKeyboardFocused)outBox.Text=Fmt.Time(r.End);
                // The part navigator names the selected part; the editor states only its length.
                length.Text=count>1?$"Length {Fmt.Time(r.End-r.Start)}":$"Clip length {Fmt.Time(r.End-r.Start)}";
            }
            foreach(var sync in partSync)sync();
        }
        finally{syncing=false;}
        removePart.Content=Row(Icon("trash",16,new SolidColorBrush(EditorPalette.Hex("#FF6B6B"))),Spaced(new TextBlock{Text="Remove selected part",VerticalAlignment=VerticalAlignment.Center},5));
        AutomationProperties.SetName(removePart,"Remove selected part");removePart.IsEnabled=count>1;
        removeAdvanced.Visibility=count>1?Visibility.Visible:Visibility.Collapsed;
        bool full=count>=EditorParts.AddLimit;addQuick.IsEnabled=addAdvanced.IsEnabled=!full;
        addQuick.ToolTip=addAdvanced.ToolTip=full?EditorParts.AddLimitMessage:"Add a part up to 2 seconds around the middle of the source (R)";
        ToolTipService.SetShowOnDisabled(addQuick,true);ToolTipService.SetShowOnDisabled(addAdvanced,true);
        if(!force&&displayedPart==sel&&displayedParts.SequenceEqual(selection.Ranges))return;
        displayedParts=selection.Ranges.ToArray();displayedPart=sel;
        partList.Children.Clear();exportParts.Children.Clear();
        for(int i=0;i<count;i++)
        {
            int index=i;var range=selection.Ranges[i];bool on=i==sel;string span=$"{Fmt.Time(range.Start)} – {Fmt.Time(range.End)}";string len=Fmt.Time(range.End-range.Start);
            var pick=new Button{HorizontalContentAlignment=HorizontalAlignment.Stretch,Height=30,Padding=new Thickness(8,0,8,0),Margin=new Thickness(0,i>0?4:0,0,0),Tag=on?"on":null};
            pick.SetResourceReference(FrameworkElement.StyleProperty,"EdSegCommand");
            var line=new DockPanel();var lenText=Label(len,12,on?"Fg1":"Fg2");DockPanel.SetDock(lenText,Dock.Right);line.Children.Add(lenText);
            line.Children.Add(Row(Swatch(Parts.Parts[i].Color),Spaced(Mono(span,12,on?"Fg1":"Fg2"),8)));pick.Content=line;
            pick.Click+=(_,_)=>SelectPart(index,true);AutomationProperties.SetAutomationId(pick,"Part"+i);AutomationProperties.SetName(pick,$"Select part {i+1}, {span}");
            partList.Children.Add(pick);
            var row=new Grid{MinHeight=28};row.ColumnDefinitions.Add(new ColumnDefinition{Width=GridLength.Auto});row.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(1,GridUnitType.Star)});row.ColumnDefinitions.Add(new ColumnDefinition{Width=GridLength.Auto});
            row.Children.Add(Swatch(Parts.Parts[i].Color));var spanCell=Mono(span,12,"Fg1");spanCell.Margin=new Thickness(10,0,10,0);Grid.SetColumn(spanCell,1);row.Children.Add(spanCell);
            var lenCell=Label(len,12,"Fg2");Grid.SetColumn(lenCell,2);row.Children.Add(lenCell);exportParts.Children.Add(row);
        }
        if(scopeHost!=null)scopeHost.Visibility=count>1?Visibility.Visible:Visibility.Collapsed;
    }
    internal void SelectPart(int index,bool seek)
    {
        if(index<0||index>=selection.Ranges.Length)return;
        if(Parts.SelectedIndex!=index)
        {
            selection=Parts.Select(index).Project(selection);
            coalesceKey=null;Update();Changed?.Invoke();RangeSelectionChanged?.Invoke();
        }
        if(seek)Scrub?.Invoke(selection.Ranges[index].Start,true);
    }
    internal bool MovePart(Guid id,int destination)
    {
        FlushGesture();
        if(destination<0||destination>=Parts.Parts.Length||!Parts.Parts.Any(p=>p.Id==id))return false;
        var moved=Parts.Move(id,destination);
        Commit(moved.Project(selection));
        return Parts.Parts[destination].Id==id;
    }
    internal void Undo()=>History(undo,redo);
    internal void Redo()=>History(redo,undo);
    private void History(Stack<EditSelection> from,Stack<EditSelection> to)
    {
        if(from.Count==0)return;FlushGesture();if(from.Count==0)return;
        var next=from.Pop();to.Push(selection);restoring=true;try{Commit(next);}finally{restoring=false;}HistoryChanged?.Invoke();
    }
    internal bool SetCrop(EditCrop? crop)
    {
        if(crop!=null&&!NativeCropMath.Valid(crop,source.Width,source.Height))return false;
        Commit(selection with{Crop=crop});return selection.Crop==crop;
    }
    private void CropAspect(double ratio,string place)
    {
        int fw=source.Width/2*2,fh=source.Height/2*2,w=fw,h=fh;
        if((double)w/h>ratio)w=Math.Max(2,(int)(h*ratio)/2*2);else h=Math.Max(2,(int)(w/ratio)/2*2);
        int x=place=="left"?0:place=="right"?(fw-w)/2*2:(fw-w)/4*2,y=place=="left"?0:place=="right"?(fh-h)/2*2:(fh-h)/4*2;
        SetCrop(new EditCrop(x,y,w,h));
    }
    internal void SetPosition(double value)=>model.SetPosition(value);
    internal void Follow(double value)=>model.Follow(value);
    // Anchored at the playhead when it is visible, otherwise at the view centre (never pushes the view off-screen).
    internal void ZoomIn()=>model.ZoomAt(EditorLayoutMath.ZoomAnchor(model.Position,model.ViewStart,model.ViewEnd),.5);
    internal void ZoomOut()=>model.ZoomAt(EditorLayoutMath.ZoomAnchor(model.Position,model.ViewStart,model.ViewEnd),2);
    internal void Fit()=>model.Fit();
    internal void SetPreview(bool enabled,bool notify=true)
    {
        previewEdits=enabled;
        syncing=true;try{previewToggle.IsChecked=quickPreviewToggle.IsChecked=enabled;}finally{syncing=false;}
        if(!enabled){soloTracks.Clear();soloSounds.Clear();}
        SyncAll();if(notify)Preview?.Invoke(enabled);
    }
    internal void ClearPreview()=>SetPreview(false,false);
    internal void SetAdvanced(bool value)
    {
        showAdvanced=value;RefreshEstimate();RefreshSoundWaves();
        if(value&&!wavesRequested){wavesRequested=true;_=LoadWavesAsync();}
    }
    internal bool SetRange(int index,double start,double end)
    {
        if(disposed||index<0||index>=selection.Ranges.Length)return false;
        var ranges=selection.Ranges.ToArray();ranges[index]=new MediaRange(start,end);
        if(EditorParts.ValidateRanges(ranges,source.Duration) is {} error){Report?.Invoke(error);RefreshParts(force:true);return false;}
        Commit(selection with{Ranges=ranges});return selection.Ranges.SequenceEqual(ranges);
    }
    private double Position=>model.Position;
    internal void SetIn(){var r=SelectedRange;if(Position>=r.End-MediaRanges.MinLength){Report?.Invoke("Start must be before the end of the part.");return;}SetRange(SelectedPart,Math.Max(0,Position),r.End);}
    internal void SetOut(){var r=SelectedRange;if(Position<=r.Start+MediaRanges.MinLength){Report?.Invoke("End must be after the start of the part.");return;}SetRange(SelectedPart,r.Start,Math.Min(source.Duration,Position));}
    internal void AddRange()=>AddRangeAt(Math.Max(0,(source.Duration-2)/2));
    /// <summary>Add an independent two-second part at the context time, clamped to the source.</summary>
    internal void AddRangeAt(double anchor)
    {

        try{Commit(Parts.Add(source.Duration,anchor).Project(selection));}
        catch(ExportException ex){Report?.Invoke(ex.Message);}
    }
    private void Remove()=>RemoveAt(SelectedPart);
    private void RemoveAt(int index)
    {
        if(selection.Ranges.Length<=1){Report?.Invoke("Keep at least one part.");return;}
        Commit(Parts.Remove(index).Project(selection));
    }
    private EditTrack[] OriginalTracks()=>source.Tracks.Select(t=>new EditTrack(t.Index,1)).ToArray();
    internal bool CanResetEdits=>Parts.Parts.Length!=1||SelectedRange!=new MediaRange(0,source.Duration)||
        selection.HasSounds||selection.Crop!=null||Parts.Selected.Framing!=null||!selection.Tracks.SequenceEqual(OriginalTracks())||selection.DisabledTrackGains.Count!=0||AnySolo;
    /// <summary>Restore the whole source as one undoable edit; never change timeline magnification,
    /// playback-scope choice, export preferences or the source file. The window owns confirmation.</summary>
    internal void ResetEdits()
    {
        FlushGesture();
        if(!CanResetEdits)return;
        bool hadSolo=AnySolo;
        soloTracks.Clear();soloSounds.Clear();
        var first=Parts.Parts[0] with{Range=new MediaRange(0,source.Duration),Crop=null,Framing=null};
        var original=new EditorParts([first],first.Id);
        Commit(original.Project(selection with{Tracks=OriginalTracks(),DisabledTrackGains=new Dictionary<int,double>(),Sound=null,Sounds=null}));
        // Solo is transient preview state, not part of an undoable/persisted edit.
        if(hadSolo){SyncAll();Preview?.Invoke(previewEdits);}
    }
    internal static bool TryAspect(string value,out double ratio)
    {
        ratio=0;var v=value.Split(':');if(v.Length!=2||!double.TryParse(v[0],NumberStyles.Float,CultureInfo.InvariantCulture,out double w)||!double.TryParse(v[1],NumberStyles.Float,CultureInfo.InvariantCulture,out double h)||!double.IsFinite(w)||!double.IsFinite(h)||w<=0||h<=0)return false;
        ratio=w/h;return double.IsFinite(ratio)&&ratio>=.05&&ratio<=20;
    }
    private async Task LoadWavesAsync()
    {
        try
        {
            var token=life.Token;
            var waves=new List<float[]>();
            for(int i=0;i<source.Tracks.Length;i++)
            {
                token.ThrowIfCancellationRequested();var peaks=await (standaloneEditor!=null?standaloneEditor.WaveformAsync(id,source.Tracks[i].Index,token):session.WaveformAsync(id,source.Tracks[i].Index,token));
                if(disposed||token.IsCancellationRequested)return;waves.Add(peaks);loadedWaves=waves.ToArray();lanes[i].SetPeaks(peaks);
            }
        }
        catch(OperationCanceledException){}catch(Exception ex){Log.Failure(DiagnosticCategory.Editor,"Native waveform unavailable",ex);if(!disposed)Report?.Invoke("Waveform unavailable.");}
    }
    public void Dispose()
    {
        if(disposed)return;disposed=true;
        Changed=HistoryChanged=ResetRequested=EditDetails=RangeSelectionChanged=EditVideoCrop=ChooseSoundRequested=null;AutoFrameRequested=null;FramingChanged=null;
        Scrub=null;AddBookmarkRequested=null;SoundsDropped=null;Preview=null;Report=null;
        soundWaveCancellation?.Cancel();soundWaveCancellation=null;soundWaves.Clear();visibleSoundWaves.Clear();requestedSoundWaves=[];
        life.Cancel();life.Dispose();CancelGestures();
        foreach(var lane in lanes)lane.SetPeaks([]);foreach(var row in soundRows)row.Lane.Dispose();soundRows.Clear();soundPicker=null;loadedWaves=[];undo.Clear();redo.Clear();
    }
}
