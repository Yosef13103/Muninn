using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using QuickClip.Discovery;
using QuickClip.Recording;
using QuickClip.Media;
using QuickClip.Views;

namespace QuickClip.NativeUi;

/// <summary>Edits supported policy fields as in-window overlay content; untouched fields retain existing value.
/// Null values inherit global settings. The caller commits the accepted draft.</summary>
internal static class NativeGameProfileDialog
{
    internal const double DesiredWidth=520;
    internal sealed record Draft(GameRecordingPolicy Policy, string? Name = null);
    // A null value inherits. ToString is both the visible and the accessible item name.
    private sealed record Option(object? Value,string Label){public override string ToString()=>Label;}
    private static readonly object Custom=new();
    private static readonly (int Width,int Height)[] ReferenceDisplays=[(1920,1080),(3440,1440)];

    /// <summary>Canonical "w:h" for a custom ratio. The ratio is not reduced, so 21:9 stays 21:9.</summary>
    internal static bool TryAspect(string text,out string aspect)
    {
        aspect="";
        var parts=text.Split(':');
        if(parts.Length!=2||!RecordingDimensions.TryPixels(parts[0],out int width)||!RecordingDimensions.TryPixels(parts[1],out int height)||
            width>32768||height>32768)return false;
        aspect=FormattableString.Invariant($"{width}:{height}");return true;
    }

    /// <summary>Whole seconds from a seconds or decimal-minutes entry. The supported range is checked separately.</summary>
    internal static bool TryDuration(string text,bool minutes,out int seconds)
    {
        seconds=0;
        if(!decimal.TryParse(text.Trim(),minutes?NumberStyles.AllowDecimalPoint:NumberStyles.None,CultureInfo.InvariantCulture,out var value)||
            value>(minutes?int.MaxValue/60:int.MaxValue))return false;
        if(minutes)value*=60;
        if(value!=decimal.Truncate(value))return false;
        seconds=(int)value;return true;
    }

    /// <summary>The recorder's own area and output-size arithmetic for one display; null when too small to record.</summary>
    internal static (int Width,int Height)? RecordedSize(int sourceWidth,int sourceHeight,string aspect,int shortSide)
    {
        var area=RecordingPresets.Area(sourceWidth,sourceHeight,aspect);
        var size=RecordingPresets.OutputSize(area.Width,area.Height,shortSide);
        return size.Width<16||size.Height<16?null:size;
    }
    private static string ResolutionLabel(int shortSide)=>shortSide==0?"Source size":shortSide+"p";
    private static string AspectLabel(string aspect)=>aspect==""?"Original":aspect;
    private static string EncoderLabel(string id)=>id==""?"Automatic":VideoEncoders.Find(id)?.Label??id;
    private static string SpeedLabel(CaptureEngine.NvencSpeed speed)=>speed switch
    {
        CaptureEngine.NvencSpeed.FastestP2=>"Performance (P2)",
        CaptureEngine.NvencSpeed.FasterP3=>"Balanced (P3)",
        _=>"Quality (P4)"
    };
    private static string CodecLabel(GameRecordingCodec codec)=>codec switch
    {
        GameRecordingCodec.H264=>"H.264",
        GameRecordingCodec.Hevc=>"HEVC",
        GameRecordingCodec.Av1=>"AV1",
        _=>"Automatic"
    };
    private static string RateLabel(GameRateControl mode)=>mode switch
    {
        GameRateControl.Automatic=>"Automatic",
        GameRateControl.CustomBitrate=>"Target bitrate",
        _=>mode.ToString().ToUpperInvariant()+" (saved, unsupported)"
    };

    /// <summary>Shows the editor in the native window's overlay host. Returns the validated policy, or null when
    /// cancelled, dismissed, interrupted by window shutdown, or when another overlay is already active.</summary>
    internal static async Task<Draft?> EditAsync(NativeWindow host,string name,Draft prior,
        IReadOnlySet<string>? available=null,IInputElement? returnFocus=null,GameRecordingPreset? preset=null)
    {
        Draft? accepted=null;
        var result=await host.ShowInWindowOverlayAsync("Recording profile · "+name,DesiredWidth,
            overlay=>Build(overlay,name,prior,available,draft=>accepted=draft,preset),returnFocus,contentOwnsScroll:true);
        return result==true?accepted:null;
    }

    /// <summary>Builds the editor content. Save validates the whole draft and completes the session only after
    /// <paramref name="accept"/> received a valid policy; Cancel, Escape and an unchanged outside press dismiss.</summary>
    internal static FrameworkElement Build(NativeOverlaySession overlay,string name,Draft initial,
        IReadOnlySet<string>? available,Action<Draft> accept,GameRecordingPreset? preset=null)
    {
        var prior=initial.Policy;
        var global=AppSettings.Current;
        var outer=new DockPanel{LastChildFill=true,UseLayoutRounding=true,SnapsToDevicePixels=true};
        AutomationProperties.SetAutomationId(outer,"GameProfileEditor");
        var heading=new StackPanel();heading.Children.Add(Text("Recording profile",18,true));
        var subtitle=Text(name+" · “Use global” follows Settings. Any other choice belongs to this profile.",12,false,"Fg2");subtitle.Margin=new Thickness(0,4,0,0);heading.Children.Add(subtitle);
        DockPanel.SetDock(heading,Dock.Top);outer.Children.Add(heading);
        var body=new StackPanel();
        // Grouped like the canonical per-game override block: sunken, radius 10, 10/12 padding, 8-DIP rows.
        Border Group(string id,StackPanel panel)
        {
            var border=new Border{CornerRadius=new CornerRadius(10),Padding=new Thickness(12,10,12,10),Margin=new Thickness(0,10,0,0),Child=panel};
            border.SetResourceReference(Border.BackgroundProperty,"Sunken");AutomationProperties.SetAutomationId(border,id);
            return border;
        }
        var fields=new StackPanel();
        body.Children.Add(Group("ProfileOverrides",fields));
        var error=Text("",12,false,"Err");error.Margin=new Thickness(0,10,0,0);error.Visibility=Visibility.Collapsed;
        AutomationProperties.SetAutomationId(error,"ErrorText");AutomationProperties.SetLiveSetting(error,AutomationLiveSetting.Assertive);
        var profileName=TextField("Profile name (optional)",initial.Name??"","ProfileNameBox",out _);
        profileName.MaxLength=GameProfileDocument.MaxNameLength;
        var cards=new UniformGrid{Columns=GameRecordingPreset.All.Count,Margin=new Thickness(0,10,0,0)};
        var presetHelp=Text("Presets change resolution, frame rate and quality. Review the values before saving.",12,false,"Fg2");
        presetHelp.Margin=new Thickness(0,6,0,2);
        fields.Children.Add(cards);fields.Children.Add(presetHelp);
        var resolution=Choice("Resolution",
            [..RecordingPresets.Resolutions.Select(x=>new Option(x,ResolutionLabel(x))),new Option(Custom,"Custom short side…")],
            null,"ResolutionChoice","Use global · "+ResolutionLabel(global.RecordResolution));
        var customResolution=TextField("Custom short side (pixels)","","ResolutionShortSideBox",out var customResolutionRow);
        customResolution.ToolTip="256–32768 pixels. Smaller sources keep their own size.";
        var aspect=Choice("Aspect ratio",
            [..RecordingPresets.Aspects.Append("1:1").Select(x=>new Option(x,AspectLabel(x))),new Option(Custom,"Custom ratio…")],
            null,"AspectChoice","Use global · "+AspectLabel(global.RecordAspect??""));
        var customAspect=TextField("Custom ratio (width:height)","","AspectBox",out var customAspectRow);
        customAspect.ToolTip="Two positive whole numbers separated by a colon, such as 32:9.";customAspect.MaxLength=24;
        var dimensions=Text("",12,false,"Fg2");dimensions.Margin=new Thickness(0,8,0,0);
        AutomationProperties.SetAutomationId(dimensions,"RecordedDimensions");fields.Children.Add(dimensions);
        // Frame rates stay plain integers; native qualification selects them by value.
        var fps=Choice("Frame rate (fps)",RecordingPresets.FrameRates.Cast<object>(),prior.Fps,"FpsChoice","Use global · "+global.RecordFps);
        var quality=Choice("Quality",Enum.GetValues<RecordingQuality>().Select(x=>new Option(x,RecordingPresets.Label(x))),prior.Quality,
            "QualityChoice","Use global · "+RecordingPresets.Label(global.RecordQuality));
        var replay=new TextBox{Text=prior.ReplaySeconds?.ToString(CultureInfo.InvariantCulture)??"",Height=32};
        var replayHelp="Blank uses global ("+RecordingPresets.DurationLabel(global.BufferSeconds)+"). Supported range: 10 seconds to 5 minutes.";
        replay.ToolTip=replayHelp;AutomationProperties.SetHelpText(replay,replayHelp);
        AutomationProperties.SetName(replay,"Replay length");AutomationProperties.SetAutomationId(replay,"ReplaySecondsBox");
        var replayUnit=new ComboBox{Height=32,MinWidth=0,Margin=new Thickness(8,0,0,0)};
        replayUnit.Items.Add("seconds");replayUnit.Items.Add("minutes");replayUnit.SelectedIndex=0;
        AutomationProperties.SetName(replayUnit,"Replay length unit");AutomationProperties.SetAutomationId(replayUnit,"ReplayUnitChoice");
        var replayFields=new Grid();
        replayFields.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(1,GridUnitType.Star)});
        replayFields.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(1.2,GridUnitType.Star)});
        replayFields.Children.Add(replay);Grid.SetColumn(replayUnit,1);replayFields.Children.Add(replayUnit);
        Field(Label("Replay length (blank uses global)"),replayFields);
        // Minutes without an exact short form (100 s shows as 1.67) keep their exact seconds until the text is edited.
        (string Text,int Seconds)? exact=null;
        bool replayMinutes=false;
        bool ReplayValue(out int seconds)
        {
            if(replayMinutes&&exact is {} kept&&kept.Text==replay.Text){seconds=kept.Seconds;return true;}
            return TryDuration(replay.Text,replayMinutes,out seconds);
        }
        replayUnit.SelectionChanged+=(_,_)=>{
            bool minutes=replayUnit.SelectedIndex==1;
            if(minutes==replayMinutes)return;
            bool valid=ReplayValue(out int seconds);
            replayMinutes=minutes;exact=null;
            if(!valid)return;
            replay.Text=minutes?(seconds/60m).ToString("0.##",CultureInfo.InvariantCulture):seconds.ToString(CultureInfo.InvariantCulture);
            if(minutes)exact=(replay.Text,seconds);
        };
        void SelectOrCustom(ComboBox choice,TextBox box,object? value)
        {
            box.Text="";
            if(value==null){choice.SelectedIndex=0;return;}
            var match=choice.Items.OfType<Option>().FirstOrDefault(x=>Equals(x.Value,value));
            if(match==null)
            {
                box.Text=Convert.ToString(value,CultureInfo.InvariantCulture)??"";
                match=choice.Items.OfType<Option>().Single(x=>ReferenceEquals(x.Value,Custom));
            }
            choice.SelectedItem=match;
        }
        SelectOrCustom(resolution,customResolution,prior.ResolutionShortSide);
        SelectOrCustom(aspect,customAspect,prior.Aspect);
        bool ResolutionValue(out int? value)
        {
            value=Selected(resolution) as int?;
            if(!ReferenceEquals(Selected(resolution),Custom))return true;
            if(!int.TryParse(customResolution.Text.Trim(),NumberStyles.None,CultureInfo.InvariantCulture,out int pixels)||pixels is <256 or >32768)return false;
            value=pixels;return true;
        }
        bool AspectValue(out string? value)
        {
            value=Selected(aspect) as string;
            if(!ReferenceEquals(Selected(aspect),Custom))return true;
            if(!TryAspect(customAspect.Text,out var ratio))return false;
            value=ratio;return true;
        }
        void SyncDimensions()
        {
            customResolutionRow.Visibility=ReferenceEquals(Selected(resolution),Custom)?Visibility.Visible:Visibility.Collapsed;
            customAspectRow.Visibility=ReferenceEquals(Selected(aspect),Custom)?Visibility.Visible:Visibility.Collapsed;
            if(!ResolutionValue(out var shortSide)){dimensions.Text="Recorded size: enter a short side from 256 to 32768 pixels.";return;}
            if(!AspectValue(out var ratio)){dimensions.Text="Recorded size: enter a ratio such as 32:9.";return;}
            var sizes=new List<string>();
            foreach(var display in ReferenceDisplays)
            {
                var size=RecordedSize(display.Width,display.Height,ratio??global.RecordAspect??"",shortSide??global.RecordResolution);
                var result=size is {} s?$"{s.Width} × {s.Height}":"too small to record";
                sizes.Add($"{result} from a {display.Width} × {display.Height} display");
            }
            dimensions.Text="Recorded size: "+string.Join("; ",sizes)+". Recording a game window keeps the window's own shape.";
        }
        resolution.SelectionChanged+=(_,_)=>SyncDimensions();
        aspect.SelectionChanged+=(_,_)=>SyncDimensions();
        customResolution.TextChanged+=(_,_)=>SyncDimensions();
        customAspect.TextChanged+=(_,_)=>SyncDimensions();
        SyncDimensions();
        void ApplyPreset(GameRecordingPreset selected)
        {
            var policy=selected.Apply(prior);
            SelectOrCustom(resolution,customResolution,policy.ResolutionShortSide);
            fps.SelectedItem=policy.Fps;
            quality.SelectedItem=quality.Items.OfType<Option>().Single(x=>Equals(x.Value,policy.Quality));
        }
        var presetCards=new List<(GameRecordingPreset Preset,RadioButton Card)>();
        foreach(var choice in GameRecordingPreset.All)
        {
            var card=new RadioButton{Height=double.NaN,MinHeight=60,Padding=new Thickness(6,4,6,4),Margin=new Thickness(2,0,2,0)};
            card.SetResourceReference(FrameworkElement.StyleProperty,"StandardButton");
            AutomationProperties.SetAutomationId(card,"GameProfilePreset:"+choice.Id);
            AutomationProperties.SetName(card,choice.Name);
            var content=new StackPanel();
            content.Children.Add(Text(choice.Name,12,true));
            content.Children.Add(Text(choice.Description,11,false,"Fg2"));
            card.Content=content;card.ToolTip=choice.Description+" · "+RecordingPresets.Label(choice.Quality)+" detail";
            AutomationProperties.SetHelpText(card,card.ToolTip.ToString());
            // A heavier outline marks the selection as well as the accent colour.
            card.Checked+=(_,_)=>{
                card.SetResourceReference(Control.BackgroundProperty,"AccentTint");
                card.SetResourceReference(Control.BorderBrushProperty,"AccentLine");
                card.BorderThickness=new Thickness(2);
            };
            card.Unchecked+=(_,_)=>{
                card.ClearValue(Control.BackgroundProperty);
                card.ClearValue(Control.BorderBrushProperty);
                card.ClearValue(Control.BorderThicknessProperty);
            };
            card.Click+=(_,_)=>ApplyPreset(choice);
            cards.Children.Add(card);
            presetCards.Add((choice,card));
        }
        void SyncPresetCards()
        {
            foreach(var (choice,card) in presetCards)
                card.IsChecked=ResolutionValue(out var size)&&size==choice.Resolution&&
                    Equals(Selected(fps),GameRecordingPreset.FrameRate)&&Equals(Selected(quality),choice.Quality);
        }
        resolution.SelectionChanged+=(_,_)=>SyncPresetCards();
        customResolution.TextChanged+=(_,_)=>SyncPresetCards();
        fps.SelectionChanged+=(_,_)=>SyncPresetCards();
        quality.SelectionChanged+=(_,_)=>SyncPresetCards();
        SyncPresetCards();
        fields=new StackPanel{Margin=new Thickness(0,8,0,0),Visibility=Visibility.Collapsed};
        var advancedFields=fields;
        var advanced=new ToggleButton{Content="Show advanced encoding",HorizontalAlignment=HorizontalAlignment.Left};
        AutomationProperties.SetAutomationId(advanced,"GameProfileAdvanced");
        advanced.Checked+=(_,_)=>{advancedFields.Visibility=Visibility.Visible;advanced.Content="Hide advanced encoding";};
        advanced.Unchecked+=(_,_)=>{advancedFields.Visibility=Visibility.Collapsed;advanced.Content="Show advanced encoding";};
        var advancedSection=new StackPanel();advancedSection.Children.Add(advanced);advancedSection.Children.Add(advancedFields);
        body.Children.Add(Group("ProfileAdvancedGroup",advancedSection));
        var codec=Choice("Codec",Enum.GetValues<GameRecordingCodec>().Select(x=>new Option(x,CodecLabel(x))),prior.Codec,"CodecChoice","Use encoder choice");
        var encoderChoices=new List<Option>{new("","Automatic")};
        encoderChoices.AddRange(RecordingPresets.RecordingEncoderOrder.Where(id=>available?.Contains(id)==true)
            .Select(id=>new Option(id,EncoderLabel(id))));
        if(prior.EncoderId is {Length:>0} saved&&!encoderChoices.Any(x=>Equals(x.Value,saved)))
            encoderChoices.Add(new(saved,EncoderLabel(saved)+" (saved, unavailable)"));
        var encoder=Choice("Exact recording encoder",encoderChoices,prior.EncoderId,"EncoderChoice","Use global · "+EncoderLabel(global.RecordEncoder??""));
        encoder.SelectionChanged+=(_,_)=>{if(encoder.SelectedIndex>0)codec.SelectedIndex=0;};
        codec.SelectionChanged+=(_,_)=>{if(codec.SelectedIndex>0)encoder.SelectedIndex=0;};
        var speed=Choice("NVENC preset",Enum.GetValues<CaptureEngine.NvencSpeed>().Select(x=>new Option(x,SpeedLabel(x))),prior.NvencPreset,
            "NvencPresetChoice","Use global · "+SpeedLabel(global.NvencPreset));
        var supportedRates=new List<GameRateControl>{GameRateControl.Automatic,GameRateControl.CustomBitrate};
        if(prior.Bitrate is {} savedRate&&!supportedRates.Contains(savedRate.Mode))supportedRates.Add(savedRate.Mode);
        var bitrateMode=Choice("Bitrate mode",supportedRates.Select(x=>new Option(x,RateLabel(x))),prior.Bitrate?.Mode,"BitrateModeChoice","Use global · Automatic");
        var initialBitrateValue=prior.Bitrate?.Mode switch
        {
            GameRateControl.Cqp=>prior.Bitrate.Quantizer?.ToString(CultureInfo.InvariantCulture)??"",
            GameRateControl.CustomBitrate or GameRateControl.Cbr or GameRateControl.Vbr=>prior.Bitrate.Kbps?.ToString(CultureInfo.InvariantCulture)??"",
            _=>""
        };
        var bitrateValueLabel=Label("Bitrate value");
        var bitrateValue=new TextBox{Text=initialBitrateValue,Height=32};
        AutomationProperties.SetName(bitrateValue,"Bitrate value");
        AutomationProperties.SetAutomationId(bitrateValue,"BitrateValueBox");
        Field(bitrateValueLabel,bitrateValue);
        void SyncBitrateValueState(bool clearWhenDisabled)
        {
            var mode=Selected(bitrateMode) as GameRateControl?;
            var needsValue=mode is GameRateControl.CustomBitrate or GameRateControl.Cbr or GameRateControl.Vbr or GameRateControl.Cqp;
            bitrateValue.IsEnabled=needsValue;
            if(!needsValue&&clearWhenDisabled)bitrateValue.Text="";
            var (labelText,tipText)=mode switch
            {
                GameRateControl.CustomBitrate=>("Target bitrate (Kbps)","Custom target video bitrate in Kbps."),
                GameRateControl.Cbr=>("CBR bitrate (Kbps)","Constant bitrate in Kbps (1500–250000)."),
                GameRateControl.Vbr=>("VBR bitrate (Kbps)","Variable bitrate in Kbps (1500–250000)."),
                GameRateControl.Cqp=>("CQP quantizer","Constant quantizer value (0–63)."),
                GameRateControl.Automatic=>("Bitrate value (Automatic)","Automatic rate control uses no explicit value."),
                _=>("Bitrate value (Use global)","Uses the global Automatic bitrate.")
            };
            bitrateValueLabel.Text=labelText;
            bitrateValue.ToolTip=tipText;
            AutomationProperties.SetName(bitrateValue,labelText);
        }
        SyncBitrateValueState(false);
        bitrateMode.SelectionChanged+=(_,_)=>SyncBitrateValueState(true);
        if(prior.Bitrate is {Mode:not (GameRateControl.Automatic or GameRateControl.CustomBitrate)})
            body.Children.Add(Callout("This saved rate-control mode is not supported by the recorder. Choose Automatic, Target bitrate or Use global before saving."));
        DockPanel.SetDock(error,Dock.Bottom);
        var footer=new Grid{Margin=new Thickness(0,16,0,0)};
        footer.ColumnDefinitions.Add(new ColumnDefinition{Width=GridLength.Auto});
        footer.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(1,GridUnitType.Star)});
        var reset=Button("Reset overrides","GhostButton","ResetButton");
        reset.ToolTip="Use global values for editable fields, including advanced encoding.";
        footer.Children.Add(reset);
        var actions=new StackPanel{Orientation=Orientation.Horizontal,HorizontalAlignment=HorizontalAlignment.Right};Grid.SetColumn(actions,1);
        var cancel=Button("Cancel","GhostButton","CancelButton");cancel.Margin=new Thickness(8,0,0,0);
        var save=Button("Save profile","PrimaryButton","SaveButton");save.Margin=new Thickness(8,0,0,0);save.IsDefault=true;
        actions.Children.Add(cancel);actions.Children.Add(save);footer.Children.Add(actions);DockPanel.SetDock(footer,Dock.Bottom);outer.Children.Add(footer);outer.Children.Add(error);
        outer.Children.Add(new ScrollViewer{Content=body,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled,Focusable=false});
        void ShowError(string text)
        {
            error.Text=text;error.Visibility=text.Length==0?Visibility.Collapsed:Visibility.Visible;
            if(text.Length>0&&AutomationPeer.ListenerExists(AutomationEvents.LiveRegionChanged))
                UIElementAutomationPeer.CreatePeerForElement(error)?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
        }
        reset.Click+=(_,_)=>{
            foreach(var t in new[]{replay,customResolution,bitrateValue,customAspect})t.Text="";
            foreach(var c in new[]{resolution,aspect,fps,quality,codec,encoder,speed,bitrateMode})c.SelectedIndex=0;
        };
        cancel.Click+=(_,_)=>overlay.RequestDismiss(false);
        save.Click+=(_,_)=>{
            Control? invalid=null;
            ArgumentException Invalid(Control control,string message){invalid=control;return new ArgumentException(message);}
            try
            {
                if(!ResolutionValue(out var resolutionValue))
                    throw Invalid(customResolution,"Custom short side must be a whole number from 256 to 32768.");
                if(!AspectValue(out var aspectValue))
                    throw Invalid(customAspect,"Custom ratio must be two positive whole numbers up to 32768, such as 32:9.");
                int? replayValue=null;
                if(!string.IsNullOrWhiteSpace(replay.Text))
                {
                    if(!ReplayValue(out int seconds))
                        throw Invalid(replay,replayMinutes?"Replay length must be minutes that make a whole number of seconds, such as 1.5.":
                            "Replay length must be a whole number of seconds.");
                    if(!RecordingPresets.ValidCustomBufferSeconds(seconds))
                        throw Invalid(replay,"A numeric override is outside its supported range.");
                    replayValue=seconds;
                }
                int? OptionalInt(TextBox t)
                {
                    if(string.IsNullOrWhiteSpace(t.Text))return null;
                    if(!int.TryParse(t.Text.Trim(),NumberStyles.Integer,CultureInfo.InvariantCulture,out var n))throw Invalid(t,"Bitrate value must be a whole number.");
                    return n;
                }
                T? Value<T>(ComboBox c) where T:struct=>Selected(c) is T value?value:null;
                var selectedCodec=Value<GameRecordingCodec>(codec);
                var selectedRateControl=Value<GameRateControl>(bitrateMode);
                if(selectedRateControl is not (null or GameRateControl.Automatic or GameRateControl.CustomBitrate))
                    throw Invalid(bitrateMode,"The recorder supports only Automatic and Target bitrate. Select one or use global.");
                var selectedEncoder=Selected(encoder) as string;
                if(selectedCodec is {} family&&family!=GameRecordingCodec.Automatic&&family!=prior.Codec&&available!=null&&
                    !available.Any(id=>string.Equals(VideoEncoders.Find(id)?.Family,family.ToString(),StringComparison.OrdinalIgnoreCase)))
                    throw Invalid(codec,"No verified hardware recording encoder supports the selected codec.");
                GameBitrate? selectedBitrate=selectedRateControl switch
                {
                    null=>null,
                    GameRateControl.Automatic=>new GameBitrate(GameRateControl.Automatic),
                    GameRateControl.Cqp=>new GameBitrate(GameRateControl.Cqp,Quantizer:OptionalInt(bitrateValue)),
                    var rc=>new GameBitrate(rc.Value,Kbps:OptionalInt(bitrateValue))
                };
                if(selectedBitrate is {Mode:GameRateControl.CustomBitrate}&&
                    selectedBitrate.Kbps is not (>=RecordingPresets.MinTargetVideoKbps and <=RecordingPresets.MaxTargetVideoKbps))
                    throw Invalid(bitrateValue,$"Target bitrate must be {RecordingPresets.MinTargetVideoKbps}–{RecordingPresets.MaxTargetVideoKbps} Kbps.");
                var candidate=prior with{
                    ReplaySeconds=replayValue,
                    ResolutionShortSide=resolutionValue,Fps=Value<int>(fps),
                    Quality=Value<RecordingQuality>(quality),Codec=selectedCodec,
                    EncoderId=selectedCodec!=null?null:selectedEncoder,
                    NvencPreset=Value<CaptureEngine.NvencSpeed>(speed),
                    Bitrate=selectedBitrate,
                    Aspect=aspectValue
                };
                candidate.Validate();_ = RecordingVideoOptions.Resolve(AppSettings.Current,candidate);
                string? label=string.IsNullOrWhiteSpace(profileName.Text)?null:profileName.Text.Trim();
                if(label!=null&&!GameRecordingPolicy.IsId(label,GameProfileDocument.MaxNameLength))
                    throw Invalid(profileName,"Use a profile name of up to 64 characters without control characters.");
                ShowError("");accept(new(candidate,label));overlay.Complete();
            }
            catch(ArgumentException ex)
            {
                // The field that needs correcting must not stay hidden in the collapsed section.
                if(ReferenceEquals(invalid,codec)||ReferenceEquals(invalid,bitrateMode)||ReferenceEquals(invalid,bitrateValue))advanced.IsChecked=true;
                ShowError(ex.Message);invalid?.Focus();
            }
        };
        // An outside press only dismisses an untouched editor; Escape and Cancel always discard without saving.
        // Switching the replay unit alone is presentation, not an edit.
        string Snapshot()=>string.Join("\n",new[]{profileName.Text,
            ReplayValue(out int seconds)?seconds.ToString(CultureInfo.InvariantCulture):replay.Text,
            customResolution.Text,customAspect.Text,bitrateValue.Text}
            .Concat(new[]{resolution,aspect,fps,quality,codec,encoder,speed,bitrateMode}.Select(c=>c.SelectedIndex.ToString(CultureInfo.InvariantCulture))));
        var pristine=Snapshot();
        if(preset!=null)ApplyPreset(preset);
        overlay.AllowOutsideDismiss=()=>Snapshot()==pristine;
        overlay.InitialFocus=profileName;
        return outer;

        static object? Selected(ComboBox c)=>c.SelectedItem is Option option?option.Value:c.SelectedItem;
        static TextBlock Label(string text)=>Text(text,12,false,"Fg2");
        Grid Field(TextBlock label,FrameworkElement control)
        {
            var row=new Grid{Margin=new Thickness(0,fields.Children.Count==0?0:8,0,0)};
            row.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(1,GridUnitType.Star)});
            row.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(1.25,GridUnitType.Star),MinWidth=120});
            label.VerticalAlignment=VerticalAlignment.Center;label.Margin=new Thickness(0,0,10,0);
            row.Children.Add(label);Grid.SetColumn(control,1);control.VerticalAlignment=VerticalAlignment.Center;row.Children.Add(control);
            fields.Children.Add(row);return row;
        }
        TextBox TextField(string text,string value,string automationId,out Grid row)
        {
            var t=new TextBox{Text=value,Height=32};
            AutomationProperties.SetName(t,text);
            AutomationProperties.SetAutomationId(t,automationId);row=Field(Label(text),t);return t;
        }
        ComboBox Choice(string text,IEnumerable<object> values,object? value,string automationId,string inherit)
        {
            var c=new ComboBox{Height=32,MinWidth=0};
            // Long names can be clipped at narrow widths.
            c.SelectionChanged+=(_,_)=>c.ToolTip=c.SelectedItem?.ToString();
            c.Items.Add(new Option(null,inherit));foreach(var v in values)c.Items.Add(v);
            c.SelectedIndex=0;
            if(value!=null&&c.Items.Cast<object>().FirstOrDefault(x=>Equals(x is Option option?option.Value:x,value)) is {} match)c.SelectedItem=match;
            AutomationProperties.SetName(c,text);
            AutomationProperties.SetAutomationId(c,automationId);Field(Label(text),c);return c;
        }
    }
    private static TextBlock Text(string text,double size,bool bold,string key="Fg1")
    {
        var t=new TextBlock{Text=text,FontSize=size,FontWeight=bold?FontWeights.SemiBold:FontWeights.Normal,TextWrapping=TextWrapping.Wrap};
        t.SetResourceReference(TextBlock.ForegroundProperty,key);return t;
    }
    private static Button Button(string text,string style,string automationId)
    {
        var b=new Button{Content=text,Height=32,Padding=new Thickness(12,0,12,0)};
        b.SetResourceReference(FrameworkElement.StyleProperty,style);
        AutomationProperties.SetAutomationId(b,automationId);AutomationProperties.SetName(b,text);return b;
    }
    private static Border Callout(string text)
    {
        var callout=new Border{CornerRadius=new CornerRadius(10),Padding=new Thickness(12,10,12,10),Margin=new Thickness(0,10,0,0)};
        callout.SetResourceReference(Border.BackgroundProperty,"Sunken");AutomationProperties.SetAutomationId(callout,"ProfileRateWarning");
        var dock=new DockPanel();
        var glyph=new VIcon("alert",16){VerticalAlignment=VerticalAlignment.Top,Margin=new Thickness(0,1,10,0)};glyph.SetResourceReference(VIcon.InkProperty,"Warn");
        DockPanel.SetDock(glyph,Dock.Left);dock.Children.Add(glyph);dock.Children.Add(Text(text,12,false,"Fg2"));
        callout.Child=dock;return callout;
    }
}
