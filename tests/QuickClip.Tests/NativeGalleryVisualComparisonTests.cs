using QuickClip.NativeUi;
using QuickClip.Discovery;
using QuickClip.Web;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Rectangle = System.Windows.Shapes.Rectangle;

namespace QuickClip.Tests;

[Collection("WPF controls")]
public sealed class NativeGalleryVisualComparisonTests
{
    [Fact]
    public Task Actual_card_geometry_is_unchanged_by_optional_outline_and_cached_artwork()=>NativeOverlayTests.Sta(async()=>
    {
        var scratch=Directory.CreateTempSubdirectory("ui-art-");
        var window=new NativeWindow();
        try
        {
            // Deliberately synthetic local game artwork, decoded through the production bounded cache.
            string artworkPath=Path.Combine(scratch.FullName,"fixture-art.png");
            byte[] pixels=new byte[48*32*4];
            for(int y=0;y<32;y++)for(int x=0;x<48;x++)
            {
                int i=(y*48+x)*4;bool diamond=Math.Abs(x-24)+Math.Abs(y-16)<15;
                pixels[i]=(byte)(diamond?70:210);pixels[i+1]=(byte)(diamond?233:75);
                pixels[i+2]=(byte)(diamond?255:110);pixels[i+3]=255;
            }
            var source=BitmapSource.Create(48,32,96,96,PixelFormats.Bgra32,null,pixels,48*4);
            var encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(source));
            using(var stream=File.Create(artworkPath))encoder.Save(stream);
            var service=new NativeGameArtwork(scratch.FullName,true);
            var entry=new CatalogEntry("fixture:visual","Fixture arena",CatalogSource.Manual,[],[],new());
            await service.SetAsync(entry,artworkPath,CancellationToken.None);
            var icon=Assert.IsAssignableFrom<BitmapSource>(await service.GetAsync(entry,32,CancellationToken.None));
            Assert.True(icon.IsFrozen);Assert.Same(icon,await service.GetAsync(entry,32,CancellationToken.None));
            Assert.Equal(1.5,(double)icon.PixelWidth/icon.PixelHeight,1);
            string? dir=Environment.GetEnvironmentVariable("MUNINN_ENG_SCREENSHOTS");
            ImageSource? poster=null;
            if(Directory.Exists(dir)&&File.Exists(Path.Combine(dir!,"wave3-fixture-poster.png")))
            {
                var bitmap=new BitmapImage();bitmap.BeginInit();bitmap.CacheOption=BitmapCacheOption.OnLoad;
                bitmap.UriSource=new Uri(Path.Combine(dir!,"wave3-fixture-poster.png"));bitmap.EndInit();bitmap.Freeze();poster=bitmap;
            }

            var sheet=new StackPanel{Background=Brushes.White};
            var setTheme=typeof(NativeWindow).GetMethod("SetTheme",BindingFlags.Instance|BindingFlags.NonPublic)!;
            var selection=(HashSet<string>)typeof(NativeWindow).GetField("selection",BindingFlags.Instance|BindingFlags.NonPublic)!.GetValue(window)!;
            const double width=220;
            foreach(var theme in new[]{"Dark","Light","Onyx"})
            {
                setTheme.Invoke(window,[theme]);
                // Snapshot theme brushes per row, since window resources will change again.
                var row=new StackPanel{Orientation=Orientation.Horizontal,Margin=new Thickness(0,0,0,2)};
                var scope=new Border{Padding=new Thickness(14),Background=(Brush)window.FindResource("Panel"),Child=row};
                foreach(var key in new[]{"Frame","Side","Panel","Raised","Raised2","Press","Sunken","Line","Line2","Fg1","Fg2","Fg3","AccentFg","Ok","Warn","Err","Skel","Viewer","Accent","AccentTint","OnAccent","UiFont","MonoFont"})
                    if(window.TryFindResource(key) is {} value)scope.Resources[key]=value;
                scope.Resources.MergedDictionaries.Add(window.Resources.MergedDictionaries[0]);
                sheet.Children.Add(scope);
                for(int variant=0;variant<5;variant++)
                {
                    var clip=new ClipDto("fixture-"+variant,"Fixture arena","Fixture arena","2026-11-29T00:00:00Z",15,12_000_000,false,false,["fixture"],null)
                        {FileCreatedAtUtc=DateTime.UtcNow.AddDays(-2)};
                    selection.Clear();if(variant==4)selection.Add(clip.Id);
                    var actual=(Grid)window.RenderRow(new NativeGalleryRow(window,"cards","Fixture","",[clip],width,210,1));
                    var card=Assert.IsType<StackPanel>(actual.Children[0]);
                    var thumb=Assert.IsType<Grid>(card.Children[0]);
                    var open=Assert.IsType<Button>(thumb.Children[0]);
                    if(poster!=null)Assert.IsType<Rectangle>(open.Content).Fill=new ImageBrush(poster){Stretch=Stretch.UniformToFill};
                    var meta=Assert.IsType<Grid>(card.Children[1]);
                    var artwork=meta.Children.OfType<Border>().Single();
                    if(variant>=2)artwork.Child=new Image{Source=icon,Stretch=Stretch.Uniform};
                    // The candidate stroke is deliberately an overlay, not extra layout padding.
                    if(variant is 1 or 2 or 3)
                    {
                        var stroke=new Border{BorderThickness=new Thickness(1),CornerRadius=new CornerRadius(10),IsHitTestVisible=false};
                        stroke.SetResourceReference(Border.BorderBrushProperty,"Line2");thumb.Children.Insert(1,stroke);
                    }
                    if(variant==3)
                    {
                        // Deliberate comparison state only; not a simulated physical hover assertion.
                        foreach(var tools in thumb.Children.OfType<StackPanel>().Where(p=>p.VerticalAlignment==VerticalAlignment.Top))tools.Opacity=1;
                        foreach(var check in thumb.Children.OfType<Button>().Where(b=>b.Width==24))check.Opacity=1;
                    }
                    string label=variant switch{0=>"Borderless / generic",1=>"Outline / generic",2=>"Outline / cached icon",3=>"Hover appearance",_=>"Selected / cached icon"};
                    var box=new StackPanel{Width=width,Margin=new Thickness(0,0,12,0)};
                    var heading=new TextBlock{Text=theme+" · "+label,FontSize=11,Margin=new Thickness(0,0,0,6)};
                    heading.SetResourceReference(TextBlock.ForegroundProperty,"Fg2");box.Children.Add(heading);box.Children.Add(actual);row.Children.Add(box);
                    box.Measure(new Size(width,250));box.Arrange(new Rect(0,0,width,250));box.UpdateLayout();
                    Assert.InRange(thumb.ActualWidth,width-1,width+1);
                    Assert.InRange(thumb.ActualHeight,width*9/16-1,width*9/16+1);
                    Assert.Equal(16,artwork.ActualWidth);Assert.Equal(16,artwork.ActualHeight);
                    if(variant>=2)Assert.Equal(Stretch.Uniform,Assert.IsType<Image>(artwork.Child).Stretch);
                }
            }
            selection.Clear();
            if(Directory.Exists(dir))
            {
                sheet.Measure(new Size(1188,800));sheet.Arrange(new Rect(0,0,1188,sheet.DesiredSize.Height));sheet.UpdateLayout();
                var bmp=new RenderTargetBitmap(1188,(int)Math.Ceiling(sheet.ActualHeight),96,96,PixelFormats.Pbgra32);bmp.Render(sheet);
                var png=new PngBitmapEncoder();png.Frames.Add(BitmapFrame.Create(bmp));
                using var file=File.Create(Path.Combine(dir!,"wave3-gallery-comparison.png"));png.Save(file);
            }
        }
        finally
        {
            typeof(NativeWindow).GetMethod("DisposeWindow",BindingFlags.Instance|BindingFlags.NonPublic)!.Invoke(window,null);
            scratch.Delete(true);
        }
    });
}
