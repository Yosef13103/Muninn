using System.Collections.Immutable;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using QuickClip.Discovery;
using QuickClip.NativeUi;
using QuickClip.Recording;

namespace QuickClip.Tests;

/// <summary>Detached editor content only: no window is shown and no capture, display or encoder is read.</summary>
[Collection("WPF controls")]
public sealed class NativeGameProfileDialogTests
{
    private sealed class Editor
    {
        internal readonly NativeOverlaySession Overlay=new();
        internal NativeGameProfileDialog.Draft? Accepted;
        private readonly Border root=new();
        internal Editor(GameRecordingPolicy prior,double width=474)
        {
            foreach(var name in new[]{"Design","SettingsControls"})
                root.Resources.MergedDictionaries.Add(new ResourceDictionary{Source=new Uri("/Muninn;component/NativeUi/"+name+".xaml",UriKind.Relative)});
            root.Child=NativeGameProfileDialog.Build(Overlay,"Fixture",new(prior),new HashSet<string>{"hevc_nvenc"},draft=>Accepted=draft);
            Layout(width);
        }
        internal void Layout(double width=474)
        {
            root.Measure(new Size(width,1200));root.Arrange(new Rect(0,0,width,1200));root.UpdateLayout();
        }
        internal T Get<T>(string id) where T:FrameworkElement=>
            Descendants(root).OfType<T>().Single(x=>AutomationProperties.GetAutomationId(x)==id);
        internal Rect Bounds(string id)
        {
            var element=Get<FrameworkElement>(id);
            return element.TransformToAncestor(root).TransformBounds(new Rect(0,0,element.ActualWidth,element.ActualHeight));
        }
        internal void Pick(string id,string label)
        {
            var choice=Get<ComboBox>(id);
            choice.SelectedItem=choice.Items.Cast<object>().Single(x=>x.ToString()==label);
        }
        internal string Picked(string id)=>Get<ComboBox>(id).SelectedItem.ToString()!;
        internal GameRecordingPolicy? Save()
        {
            Accepted=null;
            Get<Button>("SaveButton").RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            return Accepted?.Policy;
        }
        private static IEnumerable<DependencyObject> Descendants(DependencyObject element)
        {
            yield return element;
            for(int i=0;i<VisualTreeHelper.GetChildrenCount(element);i++)
                foreach(var child in Descendants(VisualTreeHelper.GetChild(element,i)))yield return child;
        }
    }

    private static Task Run(Action action)=>NativeOverlayTests.Sta(()=>{action();return Task.CompletedTask;});

    [Theory]
    [InlineData("32:9",true,"32:9")]
    [InlineData(" 21 : 9 ",true,"21:9")]
    [InlineData("032:18",true,"32:18")]
    [InlineData("",false,"")]
    [InlineData("16",false,"")]
    [InlineData("16:0",false,"")]
    [InlineData("-16:9",false,"")]
    [InlineData("16:9:1",false,"")]
    [InlineData("1.5:1",false,"")]
    [InlineData("32769:1",false,"")]
    public void Custom_ratio_is_canonical_but_not_reduced(string text,bool valid,string expected)
    {
        Assert.Equal(valid,NativeGameProfileDialog.TryAspect(text,out var aspect));
        Assert.Equal(expected,aspect);
    }

    [Theory]
    [InlineData("90",false,true,90)]
    [InlineData("1.5",true,true,90)]
    [InlineData("5",true,true,300)]
    [InlineData("1.33",true,false,0)]
    [InlineData("1.5",false,false,0)]
    [InlineData("-1",true,false,0)]
    [InlineData("1,5",true,false,0)]
    [InlineData("abc",false,false,0)]
    [InlineData("79228162514264337593543950336",true,false,0)]
    [InlineData("99999999999",false,false,0)]
    public void Duration_converts_only_to_whole_seconds(string text,bool minutes,bool valid,int expected)
    {
        Assert.Equal(valid,NativeGameProfileDialog.TryDuration(text,minutes,out int seconds));
        Assert.Equal(expected,seconds);
    }

    [Fact]
    public void Recorded_size_uses_recorder_arithmetic_and_never_upscales()
    {
        Assert.Equal((1920,1080),NativeGameProfileDialog.RecordedSize(1920,1080,"",2160));
        Assert.Equal((1280,720),NativeGameProfileDialog.RecordedSize(1920,1080,"",720));
        Assert.Equal((2560,1440),NativeGameProfileDialog.RecordedSize(3440,1440,"16:9",0));
        Assert.Equal((1440,1080),NativeGameProfileDialog.RecordedSize(1920,1080,"4:3",0));
        Assert.Null(NativeGameProfileDialog.RecordedSize(1920,1080,"1000:1",0));
    }

    [Fact]
    public Task Untouched_profile_keeps_every_saved_value()=>Run(()=>
    {
        foreach(var prior in new[]
        {
            new GameRecordingPolicy(),
            new GameRecordingPolicy{ResolutionShortSide=800,Aspect="32:18",ReplaySeconds=100,Fps=144,Quality=RecordingQuality.Ultra,
                EncoderId="",NvencPreset=CaptureEngine.NvencSpeed.FasterP3,Bitrate=new(GameRateControl.CustomBitrate,24000),SaveSeconds=20,
                Tags=ImmutableArray.Create("kept")},
            new GameRecordingPolicy{ResolutionShortSide=0,Aspect="",Codec=GameRecordingCodec.Av1,Bitrate=new(GameRateControl.Automatic)}
        })
        {
            var editor=new Editor(prior);
            Assert.True(editor.Overlay.AllowOutsideDismiss!());
            Assert.Equal(prior,editor.Save());
        }
    });

    [Fact]
    public Task Global_original_automatic_and_own_are_distinct_choices()=>Run(()=>
    {
        var editor=new Editor(new());
        foreach(var id in new[]{"ResolutionChoice","AspectChoice","FpsChoice","QualityChoice","EncoderChoice","NvencPresetChoice","BitrateModeChoice"})
            Assert.StartsWith("Use global · ",editor.Picked(id));
        editor.Pick("AspectChoice","Original");editor.Pick("ResolutionChoice","Source size");editor.Pick("EncoderChoice","Automatic");
        var saved=Assert.IsType<GameRecordingPolicy>(editor.Save());
        Assert.Equal("",saved.Aspect);Assert.Equal(0,saved.ResolutionShortSide);Assert.Equal("",saved.EncoderId);
        Assert.Null(saved.Fps);Assert.Null(saved.ReplaySeconds);Assert.Null(saved.Bitrate);
        editor.Get<Button>("ResetButton").RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        Assert.Equal(new GameRecordingPolicy(),editor.Save());
    });

    [Fact]
    public Task Custom_ratio_and_size_validate_update_dimensions_and_persist()=>Run(()=>
    {
        var editor=new Editor(new());
        editor.Pick("AspectChoice","Custom ratio…");editor.Pick("ResolutionChoice","Custom short side…");editor.Layout();
        Assert.True(editor.Bounds("ResolutionShortSideBox").Height>0);
        Assert.Null(editor.Save());
        foreach(var bad in new[]{"0","255","32769","x"})
        {
            editor.Get<TextBox>("ResolutionShortSideBox").Text=bad;
            Assert.Null(editor.Save());
        }
        editor.Get<TextBox>("ResolutionShortSideBox").Text="800";
        foreach(var bad in new[]{"","16:0","abc"})
        {
            editor.Get<TextBox>("AspectBox").Text=bad;
            Assert.Null(editor.Save());
            Assert.Equal(Visibility.Visible,editor.Get<TextBlock>("ErrorText").Visibility);
            Assert.Equal("Recorded size: enter a ratio such as 32:9.",editor.Get<TextBlock>("RecordedDimensions").Text);
        }
        editor.Get<TextBox>("AspectBox").Text="5:4";
        var size=NativeGameProfileDialog.RecordedSize(1920,1080,"5:4",800)!.Value;
        Assert.Contains($"{size.Width} × {size.Height} from a 1920 × 1080 display",editor.Get<TextBlock>("RecordedDimensions").Text);
        var saved=Assert.IsType<GameRecordingPolicy>(editor.Save());
        Assert.Equal(800,saved.ResolutionShortSide);Assert.Equal("5:4",saved.Aspect);

        var fixture=System.IO.Directory.CreateTempSubdirectory("muninn-profile-dialog-");
        try
        {
            new GameProfileStore(fixture.FullName).Save(new(){Profiles=ImmutableDictionary<string,GameRecordingPolicy>.Empty.Add("fixture",saved)});
            var reopened=new GameProfileStore(fixture.FullName).Load();
            Assert.Equal(GameProfileLoadStatus.Loaded,reopened.Status);
            Assert.Equal(saved,reopened.Document.Profiles["fixture"]);
            Assert.Equal("5:4",new Editor(reopened.Document.Profiles["fixture"]).Get<TextBox>("AspectBox").Text);
        }
        finally{fixture.Delete(true);}
    });

    [Fact]
    public Task Replay_units_round_trip_exactly_and_keep_existing_bounds()=>Run(()=>
    {
        var editor=new Editor(new(){ReplaySeconds=100});
        var box=editor.Get<TextBox>("ReplaySecondsBox");var unit=editor.Get<ComboBox>("ReplayUnitChoice");
        unit.SelectedIndex=1;
        Assert.Equal("1.67",box.Text);
        Assert.True(editor.Overlay.AllowOutsideDismiss!());
        Assert.Equal(100,editor.Save()!.ReplaySeconds);
        unit.SelectedIndex=0;
        Assert.Equal("100",box.Text);
        unit.SelectedIndex=1;
        foreach(var (text,expected) in new (string,int?)[]{("1.5",90),("5",300),("0.5",30),("5.5",null),("0.1",null),("1.33",null),("99",null)})
        {
            box.Text=text;
            Assert.Equal(expected,editor.Save()?.ReplaySeconds);
            Assert.Equal(expected==null,editor.Accepted==null);
        }
        box.Text="";unit.SelectedIndex=0;
        foreach(var (text,expected) in new (string,int?)[]{("10",10),("300",300),("9",null),("301",null)})
        {
            box.Text=text;
            Assert.Equal(expected,editor.Save()?.ReplaySeconds);
            Assert.Equal(expected==null,editor.Accepted==null);
        }
        box.Text="";
        var inherited=editor.Save();
        Assert.NotNull(inherited);Assert.Null(inherited!.ReplaySeconds);
    });

    [Fact]
    public Task Advanced_starts_collapsed_and_opens_for_an_invalid_bitrate()=>Run(()=>
    {
        var editor=new Editor(new());
        var advanced=editor.Get<ToggleButton>("GameProfileAdvanced");
        Assert.False(advanced.IsChecked);
        var collapsed=editor.Get<Border>("ProfileAdvancedGroup").ActualHeight;
        editor.Pick("BitrateModeChoice","Target bitrate");
        foreach(var bad in new[]{"","499","250001","x"})
        {
            advanced.IsChecked=false;
            editor.Get<TextBox>("BitrateValueBox").Text=bad;
            Assert.Null(editor.Save());
            Assert.True(advanced.IsChecked);
        }
        editor.Layout();
        Assert.True(editor.Get<Border>("ProfileAdvancedGroup").ActualHeight>collapsed+100);
        editor.Get<TextBox>("BitrateValueBox").Text="24000";
        Assert.Equal(new GameBitrate(GameRateControl.CustomBitrate,24000),editor.Save()!.Bitrate);
    });

    [Theory]
    [InlineData(474)]
    [InlineData(340)]
    public Task Fields_align_and_preset_cards_fit(double width)=>Run(()=>
    {
        var editor=new Editor(new(),width);
        editor.Get<ToggleButton>("GameProfileAdvanced").IsChecked=true;editor.Layout(width);
        var first=editor.Bounds("ResolutionChoice");
        foreach(var id in new[]{"ProfileNameBox","AspectChoice","FpsChoice","QualityChoice","CodecChoice","EncoderChoice","BitrateValueBox"})
        {
            var bounds=editor.Bounds(id);
            Assert.Equal(first.X,bounds.X,1);Assert.Equal(first.Width,bounds.Width,1);Assert.Equal(32,bounds.Height,1);
        }
        Assert.True(first.Bottom<editor.Bounds("AspectChoice").Top);
        var box=editor.Bounds("ReplaySecondsBox");var unit=editor.Bounds("ReplayUnitChoice");
        Assert.Equal(first.X,box.X,1);Assert.Equal(first.Right,unit.Right,1);Assert.True(box.Right<=unit.Left);
        Assert.True(first.Right<=width);
        foreach(var preset in GameRecordingPreset.All)
        {
            var card=editor.Get<RadioButton>("GameProfilePreset:"+preset.Id);
            Assert.True(card.ActualHeight>=58,$"{preset.Id} height: {card.ActualHeight} DIP; min: {card.MinHeight}; width: {width}");
            card.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            Assert.True(card.IsChecked);
            Assert.Equal(new Thickness(2),card.BorderThickness);
            Assert.True(preset.Matches(editor.Save()));
        }
        editor.Pick("QualityChoice","Low");
        Assert.All(GameRecordingPreset.All,preset=>Assert.False(editor.Get<RadioButton>("GameProfilePreset:"+preset.Id).IsChecked));
    });
}
