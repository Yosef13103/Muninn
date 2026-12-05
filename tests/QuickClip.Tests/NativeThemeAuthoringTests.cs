using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using QuickClip.NativeUi;
using QuickClip.Themes;
using Button = System.Windows.Controls.Button;
using TextBox = System.Windows.Controls.TextBox;
using RadioButton = System.Windows.Controls.RadioButton;

namespace QuickClip.Tests;

public sealed partial class NativeSettingsPresentationTests
{
    [Fact]
    public Task Theme_authoring_picker_validates_and_cancels() => Sta(() =>
    {
        var session = new NativeOverlaySession();
        var original = new ThemePickedColor(Colors.Red, 80);
        var picker = new NativeThemeColorEditor(original, true, Colors.Black, session);
        var hex=Find<TextBox>(picker,"ThemePickerHex");
        hex.Text="#XX0000";
        Assert.False(picker.Valid);
        Assert.Equal(original,picker.Candidate);
        Assert.False(Find<Button>(picker,"ThemePickerAccept").IsEnabled);
        hex.Text="#123456";
        Assert.True(picker.Valid);
        Assert.Equal(Color.FromRgb(18,52,86),picker.Candidate.Color);
        var red=Find<TextBox>(picker,"ThemePickerRed");
        red.Text="256";
        Assert.False(picker.Valid);
        Assert.Equal(Color.FromRgb(18,52,86),picker.Candidate.Color);
        red.Text="90";
        Assert.True(picker.Valid);
        Assert.Equal(Color.FromRgb(90,52,86),picker.Candidate.Color);
        var alpha=Find<TextBox>(picker,"ThemePickerOpacity");
        alpha.Text="101";
        Assert.False(picker.Valid);
        Assert.Equal(80,picker.Candidate.Opacity);
        alpha.Text="27";
        Assert.True(picker.Valid);
        Assert.Equal(27,picker.Candidate.Opacity);
        ApplyTheme(picker,"Dark");
        picker.Measure(new Size(480,900));
        picker.Arrange(new Rect(0,0,480,picker.DesiredSize.Height));
        picker.UpdateLayout();
        Render(picker,"theme-color-picker",(int)picker.ActualWidth,(int)picker.ActualHeight);
        Click(picker,"ThemePickerCancel");
        Assert.Equal(false,session.Completion.GetAwaiter().GetResult());
        var accepted=new NativeOverlaySession();
        var solid=new NativeThemeColorEditor(original with {Opacity=100},false,Colors.Black,accepted);
        Find<TextBox>(solid,"ThemePickerHex").Text="#ABCDEF";
        Click(solid,"ThemePickerAccept");
        Assert.Equal(true,accepted.Completion.GetAwaiter().GetResult());
        Assert.Equal(new ThemePickedColor(Color.FromRgb(171,205,239),100),solid.Candidate);
        foreach(var color in new[]{Colors.Black,Colors.White,Colors.Red,Colors.Cyan,Color.FromRgb(83,19,231)})
        {
            var (h,s,v)=NativeThemeColorMath.ToHsv(color);
            Assert.Equal(color,NativeThemeColorMath.FromHsv(h,s,v));
        }
    });

    [Fact]
    public Task Theme_authoring_held_gestures_update_real_brush_and_cancel() => WithSettings(settings =>
    {
        var view=View();
        Find<RadioButton>(view,"SettingsCategory:appearance").IsChecked=true;
        Find<ToggleButton>(view,"CustomThemeExpansion").IsChecked=true;
        var editor=Find<TextBox>(view,"CustomThemeJson");
        var preview=Find<Border>(view,"ThemeDraftPreview");
        var original=new ThemeGradient(0,[new(0,Colors.Black,20),new(20,Colors.Red,35),new(40,Colors.Green,50),
            new(60,Colors.Blue,65),new(80,Colors.Yellow,80),new(100,Colors.White,95)]);
        var doc=new ThemeDocument("Six stops",ThemePalette.Get(ThemeChoice.Dark)){
            Gradients=new Dictionary<ThemeColor,ThemeGradient>{{ThemeColor.Background,original}}};
        editor.Text=SavedThemes.Encode(doc);
        Click(view,"PreviewThemeJson");
        Find<System.Windows.Controls.ComboBox>(view,"ThemeColorRole").SelectedItem=ThemeColor.Background;
        Arrange(view,1212);
        var surface=Find<NativeThemeGradientSurface>(view,"ThemeGradientSurface");
        Assert.True(surface.ActualWidth>100);
        Point Stop(int n)=>new(surface.TrackBounds.X+surface.TrackBounds.Width*n/100,surface.TrackBounds.Bottom+12);
        ThemeGradient Current()=>NativeThemePreferences.Parse(editor.Text).Gradients[ThemeColor.Background];
        var before=editor.Text;
        Assert.True(surface.BeginGesture(Stop(20)));
        foreach(int position in new[]{30,55,75})
        {
            surface.UpdateGesture(Stop(position));
            Assert.True(surface.Dragging);
            Assert.Equal(before,editor.Text);
            var brush=Assert.IsType<LinearGradientBrush>(preview.Background);
            Assert.Contains(brush.GradientStops,stop=>Math.Abs(stop.Offset-position/100d)<.0001);
        }
        surface.EndGesture(Stop(75));
        var moved=Current();
        Assert.Equal(6,moved.Stops.Length);
        Assert.Equal(original.Stops[1] with {Position=75},moved.Stops.Single(stop=>stop.Position==75));
        Assert.All(original.Stops.Where(stop=>stop.Position!=20),stop=>Assert.Contains(stop,moved.Stops));
        var committed=editor.Text;
        Assert.True(surface.BeginGesture(Stop(40)));
        surface.UpdateGesture(Stop(10));
        surface.CancelGesture();
        Assert.Equal(committed,editor.Text);
        Assert.Contains(Assert.IsType<LinearGradientBrush>(preview.Background).GradientStops,stop=>stop.Offset==.4);
        var b=surface.PreviewBounds;
        var (_,end)=NativeThemeGradientMath.Direction(moved,b);
        var down=new Point(b.X+b.Width/2,b.Bottom-8);
        Assert.True(surface.BeginGesture(end));
        surface.UpdateGesture(down);
        Assert.Equal(committed,editor.Text);
        Assert.Equal(.5,Assert.IsType<LinearGradientBrush>(preview.Background).EndPoint.X,5);
        surface.EndGesture(down);
        Assert.Equal(90,Current().Angle);
        var track=surface.TrackBounds;
        Point Diamond(int percent)=>new(track.X+track.Width*percent/100,track.Top-9);
        Assert.True(surface.BeginGesture(Diamond(20)));
        surface.UpdateGesture(Diamond(10));
        Assert.Equal(7,Assert.IsType<LinearGradientBrush>(preview.Background).GradientStops.Count);
        surface.EndGesture(Diamond(10));
        Assert.Equal(25,Current().MidpointAt(0));
        Assert.Contains("\"version\": 3",editor.Text);
        var roundTrip=NativeThemePreferences.Parse(editor.Text);
        Assert.Equal(editor.Text,SavedThemes.Encode(roundTrip));
        Assert.Equal(6,Current().Stops.Length);
        Assert.False(Find<Button>(view,"AddThemeStop").IsEnabled);
        var rendered=new NativeThemeGradientSurface();
        rendered.SetState(Current(),doc.Palette[ThemeColor.Background],0);
        rendered.Measure(new Size(440,125));rendered.Arrange(new Rect(0,0,440,125));rendered.UpdateLayout();
        Render(rendered,"theme-gradient-six-stops-complete",440,125);
        Click(view,"UndoThemeGradientEdit");
        Assert.Equal(50,Current().MidpointAt(0));
        Assert.Equal(90,Current().Angle);
    });

    [Fact]
    public Task Theme_authoring_midpoint_codec_and_rendering() => Sta(() =>
    {
        var original=new ThemeGradient(0,[new(0,Colors.Black,100),new(100,Colors.White,100)]);
        var adjusted=original.WithMidpoint(0,20);
        var brush=adjusted.CreateBrush(Colors.Black);
        Assert.Equal(3,brush.GradientStops.Count);
        Assert.Equal(.2,brush.GradientStops[1].Offset,6);
        Assert.Equal(.5f,brush.GradientStops[1].Color.ScR,5);
        Assert.Equal(.5f,adjusted.Sample(20,Colors.Black).ScR,5);
        Assert.Equal(2,original.CreateBrush(Colors.Black).GradientStops.Count);
        var doc=new ThemeDocument("Midpoint",ThemePalette.Get(ThemeChoice.Dark)){
            Gradients=new Dictionary<ThemeColor,ThemeGradient>{{ThemeColor.Background,adjusted}}};
        string encoded=SavedThemes.Encode(doc);
        Assert.Contains("\"version\": 3",encoded);
        Assert.Equal(encoded,SavedThemes.Encode(NativeThemePreferences.Parse(encoded)));
        Assert.Throws<InvalidDataException>(()=>NativeThemePreferences.Parse(encoded.Replace("\"version\": 3","\"version\": 2")));
        Assert.Throws<InvalidDataException>(()=>adjusted.WithMidpoint(0,0));
        Assert.Throws<InvalidDataException>(()=>adjusted.WithMidpoint(0,100));
        Assert.Throws<InvalidDataException>(()=>(adjusted with {Midpoints=[20,30]}).Validate(ThemeColor.Background));
        var reset=doc with {Gradients=new Dictionary<ThemeColor,ThemeGradient>{{ThemeColor.Background,adjusted.WithMidpoint(0,50)}}};
        Assert.Contains("\"version\": 2",SavedThemes.Encode(reset));
    });
    [Fact]
    public Task Theme_authoring_v3_disposable_disk_save_and_reload() => Sta(() =>
    {
        string path=AppSettings.FilePath;
        Assert.StartsWith(Path.GetTempPath(),path,StringComparison.OrdinalIgnoreCase);
        var previous=File.Exists(path)?File.ReadAllBytes(path):null;
        bool disabled=AppSettings.SaveDisabled;
        string export=Path.Combine(Path.GetTempPath(),"theme-v3-"+Guid.NewGuid().ToString("N")+".json");
        try
        {
            var settings=new AppSettings{Theme="Dark"};
            var gradient=new ThemeGradient(217,[
                new(0,Colors.Black,10),new(20,Colors.Black,25),new(40,Colors.Black,40),
                new(60,Colors.Black,55),new(80,Colors.Black,70),new(100,Colors.Black,85)])
                .WithMidpoint(0,19).WithMidpoint(3,83);
            var doc=new ThemeDocument("Six-stop disk fixture",ThemePalette.Get(ThemeChoice.Dark)){
                Gradients=new Dictionary<ThemeColor,ThemeGradient>{{ThemeColor.Background,gradient}}};
            string canonical=SavedThemes.Encode(doc);
            NativeThemePreferences.Export(export,doc);
            using(var file=File.OpenRead(export)) Assert.Equal(canonical,SavedThemes.Encode(ThemeDocument.Read(file)));
            AppSettings.SaveDisabled=false;
            Assert.True(NativeThemePreferences.SaveAndSelect(settings,doc,()=>settings.TrySave()));
            var loaded=AppSettings.Parse(File.ReadAllText(path));
            Assert.Equal("Custom",loaded.Theme);
            Assert.Equal(canonical,loaded.CustomThemeJson);
            Assert.Single(loaded.SavedCustomThemes);
            var restored=ThemeResources.ReadSaved(loaded.CustomThemeJson)!;
            Assert.Equal(canonical,SavedThemes.Encode(restored));
            var brush=Assert.IsType<LinearGradientBrush>(NativeThemePreferences.BrushesFor(restored)["Frame"]);
            Assert.Equal(8,brush.GradientStops.Count);
        }
        finally
        {
            AppSettings.SaveDisabled=disabled;
            if(previous!=null)File.WriteAllBytes(path,previous);
            else if(File.Exists(path))File.Delete(path);
            if(File.Exists(export))File.Delete(export);
        }
    });
}
