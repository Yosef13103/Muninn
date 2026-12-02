using System.Reflection;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using QuickClip.NativeUi;
using QuickClip.Themes;

namespace QuickClip.Tests;

[Collection("WPF controls")]
public sealed class AcceptanceKeycapRenderTests
{
    private static void Arrange(FrameworkElement e,double width,double height)
    {e.Measure(new Size(width,height));e.Arrange(new Rect(0,0,width,height));e.UpdateLayout();}
    private static IEnumerable<T> Tree<T>(DependencyObject e) where T:DependencyObject
    {
        if(e is T t)yield return t;
        for(int i=0;i<VisualTreeHelper.GetChildrenCount(e);i++)foreach(var child in Tree<T>(VisualTreeHelper.GetChild(e,i)))yield return child;
    }
    private static readonly string[] Labels="ABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789".Select(c=>c.ToString()).Concat(
        new[]{"Ctrl+K","Ctrl","Shift","Alt","F2","F11","Esc","Space","Left","Right","Home","End","+","-","[","]",".","Tab","Drag","Drag a range edge","drag","wheel","1 to 9"}).Distinct().ToArray();
    private static RenderTargetBitmap Render(Visual visual,double width,double height,double scale)
    {
        var b=new RenderTargetBitmap((int)Math.Ceiling(width*scale),(int)Math.Ceiling(height*scale),96*scale,96*scale,PixelFormats.Pbgra32);
                b.Render(visual);b.Freeze();return b;
    }
    private static byte[] Pixels(BitmapSource b)
    {var p=new byte[b.PixelWidth*b.PixelHeight*4];b.CopyPixels(p,b.PixelWidth*4,0);return p;}
    private static void Save(BitmapSource b,string name)
    {
        if(Environment.GetEnvironmentVariable("MUNINN_ENG_SCREENSHOTS") is not {Length:>0} path)return;
        var encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(b));
        using var f=System.IO.File.Create(System.IO.Path.Combine(path,name));encoder.Save(f);
    }
    private static void CheckInk(FrameworkElement root,Border[] caps,double scale,string context,List<string> evidence,List<string> failures)
    {
        var rendered=Render(root,root.ActualWidth,root.ActualHeight,scale);
        var a=Pixels(rendered);
        foreach(var cap in caps){var g=(TextBlock)cap.Child;g.Foreground=Brushes.Transparent;g.InvalidateVisual();}
        root.UpdateLayout();
        var blank=Render(root,root.ActualWidth,root.ActualHeight,scale);var b=Pixels(blank);
        foreach(var cap in caps)((TextBlock)cap.Child).ClearValue(TextBlock.ForegroundProperty);
        root.UpdateLayout();
        foreach(var cap in caps)
        {
            var glyph=(TextBlock)cap.Child;
            var box=cap.TransformToAncestor(root).TransformBounds(new Rect(0,0,cap.ActualWidth,cap.ActualHeight));
            var line=glyph.TransformToAncestor(root).TransformBounds(new Rect(0,0,glyph.ActualWidth,glyph.ActualHeight));
            int minX=rendered.PixelWidth,minY=rendered.PixelHeight,maxX=-1,maxY=-1;
            for(int y=Math.Max(0,(int)Math.Floor(box.Top*scale));y<Math.Min(rendered.PixelHeight,(int)Math.Ceiling(box.Bottom*scale));y++)
            for(int x=Math.Max(0,(int)Math.Floor(box.Left*scale));x<Math.Min(rendered.PixelWidth,(int)Math.Ceiling(box.Right*scale));x++)
            {
                int i=(y*rendered.PixelWidth+x)*4;
                if(Math.Max(Math.Abs(a[i]-b[i]),Math.Max(Math.Abs(a[i+1]-b[i+1]),Math.Abs(a[i+2]-b[i+2])))<24)continue;
                minX=Math.Min(minX,x);minY=Math.Min(minY,y);maxX=Math.Max(maxX,x);maxY=Math.Max(maxY,y);
            }
            Assert.True(maxX>=minX&&maxY>=minY,context+" no visible ink "+glyph.Text+" box="+box+" line="+line);
            var ink=new Rect(minX/scale,minY/scale,(maxX-minX+1)/scale,(maxY-minY+1)/scale);
            double dx=ink.X+ink.Width/2-(box.X+box.Width/2),dy=ink.Y+ink.Height/2-(box.Y+box.Height/2);
            var note=$"{context} glyph={glyph.Text} font={glyph.FontFamily.Source}/{glyph.FontSize} box={box} line={line} ink={ink} dx={dx:F2} dy={dy:F2}";
            evidence.Add(note);
            if(Math.Abs(line.X+line.Width/2-(box.X+box.Width/2))>1.1||Math.Abs(line.Y+line.Height/2-glyph.RenderTransform.Value.OffsetY-(box.Y+box.Height/2))>1.1)failures.Add("line "+note);
            if(ink.Left<box.Left+.5||ink.Top<box.Top+.5||ink.Right>box.Right-.5||ink.Bottom>box.Bottom-.5)failures.Add("clipped "+note);
            if(Math.Abs(dx)>2||((glyph.Text.Length>1||char.IsLetterOrDigit(glyph.Text[0]))&&Math.Abs(dy)>2))failures.Add("ink "+note);
        }
    }

    [Theory]
    [InlineData("Dark")]
    [InlineData("Light")]
    [InlineData("Onyx")]
    [InlineData("Custom")]
    public Task Shared_and_editor_keycaps_render_centered_ink(string theme)=>NativeOverlayTests.Sta(()=>{
        var window=new NativeWindow();
        var evidence=new List<string>();var failures=new List<string>();
        try
        {
            if(theme=="Custom")foreach(var (key,brush) in NativeThemePreferences.BrushesFor(new ThemeDocument("Fixture",ThemePalette.Get(ThemeChoice.Slate))))window.Resources[key]=brush;
            else typeof(NativeWindow).GetMethod("SetTheme",BindingFlags.Instance|BindingFlags.NonPublic)!.Invoke(window,[theme]);
            var sample=new WrapPanel{Background=(Brush)window.FindResource("Panel"),UseLayoutRounding=true,SnapsToDevicePixels=true};
            foreach(var name in new[]{"Design","EditorControls"})sample.Resources.MergedDictionaries.Add(new ResourceDictionary{Source=new Uri("/Muninn;component/NativeUi/"+name+".xaml",UriKind.Relative)});
            foreach(var key in new[]{"Panel","Sunken","Line2","Fg2","Fg1","Raised","MonoFont","FontTiny"})sample.Resources[key]=window.FindResource(key);
            foreach(bool editor in new[]{false,true})
            foreach(var label in Labels)
            {
                var cap=new Border{Margin=new Thickness(3),Style=(Style)sample.FindResource(editor?"EdKbd":"ShellKeycap")};
                var text=new TextBlock{Text=label,Style=(Style)sample.FindResource(editor?"EdKbdText":"ShellKeycapText")};cap.Child=text;
                sample.Children.Add(cap);
            }
            Arrange(sample,760,220);
            foreach(double dpi in new[]{1d,1.15,1.25,1.3,1.5,2})
            {
                VisualTreeHelper.SetRootDpi(sample,new DpiScale(dpi,dpi));foreach(var element in Tree<UIElement>(sample))element.InvalidateMeasure();Arrange(sample,760,220);
                CheckInk(sample,sample.Children.OfType<Border>().ToArray(),dpi,$"{theme} raster={dpi}",evidence,failures);
                Save(Render(sample,760,220,dpi),$"keycaps-{theme}-{dpi}.png");
            }
            // Real Watch Trim [E] control, no HWND or playback.
            var watch=new WatchView();
            foreach(var key in new[]{"Panel","Sunken","Line2","Fg2","Fg1","Raised","MonoFont","FontTiny"})watch.Resources[key]=window.FindResource(key);
            foreach(var name in new[]{"Design","EditorControls"})watch.Resources.MergedDictionaries.Add(new ResourceDictionary{Source=new Uri("/Muninn;component/NativeUi/"+name+".xaml",UriKind.Relative)});
            Arrange(watch,920,650);
            var trim=Tree<Button>(watch).Single(x=>AutomationProperties.GetAutomationId(x)=="Playbackquick");
            var actual=Tree<Border>(trim).Single(x=>x.Child is TextBlock {Text:"E"});
            Assert.Same(((Style)watch.FindResource("EdKbd")).BasedOn,actual.Style.BasedOn);
            foreach(double dpi in new[]{1d,1.15,1.25,1.3,1.5,2}){VisualTreeHelper.SetRootDpi(watch,new DpiScale(dpi,dpi));foreach(var element in Tree<UIElement>(watch))element.InvalidateMeasure();Arrange(watch,920,650);CheckInk(watch,[actual],dpi,$"{theme} actual Trim dpi={dpi}",evidence,failures);}
            Save(Render(watch,watch.ActualWidth,watch.ActualHeight,1),$"trim-{theme}.png");
        }
        finally
        {
            if(Environment.GetEnvironmentVariable("MUNINN_ENG_SCREENSHOTS") is {Length:>0} path)
                System.IO.File.WriteAllLines(System.IO.Path.Combine(path,$"keycap-geometry-{theme}.txt"),evidence.Concat(failures));
            typeof(NativeWindow).GetMethod("DisposeWindow",BindingFlags.Instance|BindingFlags.NonPublic)!.Invoke(window,null);
        }
        Assert.True(failures.Count==0,string.Join("\n",failures.Take(12)));
        return Task.CompletedTask;
    });
}
