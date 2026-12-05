using QuickClip.NativeUi;
using QuickClip.Web;
using System.Windows;
using System.Windows.Media.Imaging;
using System.Windows.Media;
using System.Windows.Controls;
using System.Windows.Automation;
using System.Reflection;

namespace QuickClip.Tests;

[Collection("WPF controls")]
public sealed class NativeOwnerFeedbackTests
{
    [Theory]
    [InlineData(0,"just now",true)]
    [InlineData(59,"just now",true)]
    [InlineData(60,"1 minute ago",true)]
    [InlineData(120,"2 minutes ago",true)]
    [InlineData(3600,"1 hour ago",true)]
    [InlineData(7200,"2 hours ago",true)]
    [InlineData(86399,"23 hours ago",true)]
    [InlineData(86400,"yesterday",false)]
    [InlineData(172800,"2 days ago",false)]
    public void Relative_age_uses_capture_time_and_badge_uses_file_creation_time(int seconds,string expected,bool fresh)
    {
        var now=new DateTime(2026,11,28,10,0,0,DateTimeKind.Utc);
        var captured=new DateTimeOffset(now.AddSeconds(-seconds));
        var clip=new ClipDto("id","title","Game",captured.ToString("O"),2,100,false,false,[],null){FileCreatedAtUtc=now.AddSeconds(-seconds),CaptureInstant=captured};
        Assert.Equal(expected,NativeWindow.GalleryAge(clip with {FileCreatedAtUtc=now.AddDays(-9)},now));
        Assert.Equal(expected,NativeWindow.GalleryAge(clip,now));
        Assert.Equal(fresh,NativeWindow.GalleryIsNew(clip,now));
        Assert.False(NativeWindow.GalleryIsNew(clip with {FileCreatedAtUtc=default},now));
        Assert.False(NativeWindow.GalleryIsNew(clip with {FileCreatedAtUtc=now.AddMinutes(1)},now));
    }

    [Fact]
    public async Task Approved_brand_resources_decode_at_small_and_scaled_sizes()
    {
        var done=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread=new Thread(()=>
        {
            try
            {
                foreach(var (scale,expected) in new[]{(1d,20),(1.25,32),(1.5,32),(2d,40),(2.5,64),(3d,64)})
                {
                    var image=NativeWindow.BrandBitmap(scale);
                    Assert.Equal(expected,image.PixelWidth);Assert.Equal(expected,image.PixelHeight);Assert.True(image.IsFrozen);
                    Assert.Same(image,NativeWindow.BrandBitmap(scale));
                }
                Assert.True(VIcon.Has("refresh"));done.SetResult();
            }
            catch(Exception ex){done.SetException(ex);}
        }){IsBackground=true};
        thread.SetApartmentState(ApartmentState.STA);thread.Start();
        await done.Task.WaitAsync(TimeSpan.FromSeconds(20));
    }

    [Fact]
    public async Task Headless_native_titlebar_uses_real_brand_and_unclipped_status_across_themes()
    {
        var done=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread=new Thread(()=>
        {
            NativeWindow? window=null;
            try
            {
                window=new NativeWindow();
                var root=(FrameworkElement)window.Content;
                var themeMethod=typeof(NativeWindow).GetMethod("SetTheme",BindingFlags.Instance|BindingFlags.NonPublic)!;
                var viewportMethod=typeof(NativeWindow).GetMethod("ApplyViewport",BindingFlags.Instance|BindingFlags.NonPublic)!;
                IEnumerable<FrameworkElement> Children(DependencyObject node)
                {
                    if(node is FrameworkElement fe)yield return fe;
                    for(int i=0;i<VisualTreeHelper.GetChildrenCount(node);i++)
                        foreach(var child in Children(VisualTreeHelper.GetChild(node,i)))yield return child;
                }
                foreach(var theme in new[]{"Dark","Light","Onyx"})
                foreach(var width in new[]{1440,900})
                {
                    themeMethod.Invoke(window,new object[]{theme});
                    window.Width=width;viewportMethod.Invoke(window,new object[]{false});
                    root.Measure(new Size(width,900));root.Arrange(new Rect(0,0,width,900));root.UpdateLayout();
                    var brand=Children(root).OfType<Image>().Single(e=>AutomationProperties.GetAutomationId(e)=="MuninnBrand");
                    var state=Children(root).OfType<Border>().Single(e=>AutomationProperties.GetAutomationId(e)=="CaptureStatus");
                    Assert.Equal(20,brand.ActualWidth);Assert.Equal(20,brand.ActualHeight);
                    var dpi=VisualTreeHelper.GetDpi(state);
                    Assert.InRange(state.ActualHeight,30-1/dpi.DpiScaleY,30+1/dpi.DpiScaleY);Assert.Equal(new Thickness(10,0,10,0),state.Padding);
                    var child=(StackPanel)state.Child;
                    Assert.True(child.ActualWidth>=child.DesiredSize.Width-1);
                    Assert.True(child.ActualHeight>=child.DesiredSize.Height-1);
                    Assert.Equal(width>1100,child.Children.OfType<TextBlock>().Any(t=>t.Visibility==Visibility.Visible));
                    var rect=state.TransformToAncestor(root).TransformBounds(new Rect(0,0,state.ActualWidth,state.ActualHeight));
                    Assert.InRange(rect.Top,0,10);Assert.True(rect.Right<=width+1&&rect.Bottom<=40.1);
                    var dir=Environment.GetEnvironmentVariable("MUNINN_ENG_SCREENSHOTS");
                    if(!string.IsNullOrWhiteSpace(dir)&&Directory.Exists(dir))
                    {
                        var title=(FrameworkElement)window.FindName("TitleBar");
                        var bmp=new RenderTargetBitmap((int)Math.Ceiling(width*dpi.DpiScaleX),(int)Math.Ceiling(40*dpi.DpiScaleY),96*dpi.DpiScaleX,96*dpi.DpiScaleY,PixelFormats.Pbgra32);bmp.Render(title);
                        var encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(bmp));
                        using var stream=File.Create(Path.Combine(dir,$"shell-{theme}-{width}.png"));encoder.Save(stream);
                    }
                }
                window.Width=1440;viewportMethod.Invoke(window,new object[]{false});
                root.Measure(new Size(1440,900));root.Arrange(new Rect(0,0,1440,900));root.UpdateLayout();
                var save=Children(root).OfType<Button>().Single(e=>AutomationProperties.GetAutomationId(e)=="SaveClip");
                window.Width=1400;viewportMethod.Invoke(window,new object[]{true});
                root.Measure(new Size(1400,900));root.Arrange(new Rect(0,0,1400,900));root.UpdateLayout();
                Assert.Same(save,Children(root).OfType<Button>().Single(e=>AutomationProperties.GetAutomationId(e)=="SaveClip"));
                var search=(TextBox)window.FindName("Search");
                var lane=(FrameworkElement)window.FindName("SearchLane");
                Assert.Equal(Visibility.Visible,lane.Visibility);
                search.Text="fixture query";
                var page=typeof(NativeWindow).GetField("page",BindingFlags.Instance|BindingFlags.NonPublic)!;
                page.SetValue(window,"Games");viewportMethod.Invoke(window,new object[]{false});
                Assert.Equal(Visibility.Collapsed,lane.Visibility);
                page.SetValue(window,"Clips");viewportMethod.Invoke(window,new object[]{false});
                Assert.Equal(Visibility.Visible,lane.Visibility);Assert.Equal("fixture query",search.Text);

                var clip=new ClipDto("favorite-test","Fixture","Game","2026-11-29T00:00:00Z",2,100,false,false,[],null)
                    {IndexId=Guid.NewGuid(),FileCreatedAtUtc=DateTime.UtcNow.AddMinutes(-1)};
                var updated=clip with {Favorite=true};
                Assert.True(NativeWindow.FavoriteCanStayInPlace(clip,updated,false));
                Assert.False(NativeWindow.FavoriteCanStayInPlace(clip,updated,true));
                Assert.False(NativeWindow.FavoriteCanStayInPlace(clip,updated with{Title="Renamed"},false));
                var row=new NativeGalleryRow(window,"cards","Fixture","",[clip],250,220,1);
                var panel=window.RenderRow(row);
                var card=((Grid)panel).Children.OfType<StackPanel>().Single();
                var gallery=(ListBox)window.FindName("GalleryList");gallery.ItemsSource=new[]{row};
                card.Measure(new Size(250,220));card.Arrange(new Rect(0,0,250,220));card.UpdateLayout();
                card.RaiseEvent(new RoutedEventArgs(FrameworkElement.LoadedEvent));
                var favorite=Children(card).OfType<Button>().Single(e=>AutomationProperties.GetAutomationId(e)=="Favorite"+clip.Id);
                Assert.Equal("star",Assert.IsType<VIcon>(favorite.Content).TagKey());
                typeof(NativeWindow).GetMethod("UpdateFavoriteProjection",BindingFlags.Instance|BindingFlags.NonPublic)!.Invoke(window,new object[]{updated});
                Assert.Same(favorite,Children(card).OfType<Button>().Single(e=>AutomationProperties.GetAutomationId(e)=="Favorite"+clip.Id));
                Assert.Equal("starf",Assert.IsType<VIcon>(favorite.Content).TagKey());
                Assert.True(row.Clips[0].Favorite);
                Assert.Same(row,gallery.Items[0]);
                Assert.Same(card,((Grid)panel).Children.OfType<StackPanel>().Single());
                // The actual production badge projection must hide an acknowledged
                // identity even if a stale materialized card is recycled later.
                var fresh=Children(card).OfType<Border>().Single(e=>e.Child is TextBlock t&&t.Text=="NEW");
                fresh.RaiseEvent(new RoutedEventArgs(FrameworkElement.LoadedEvent));
                Assert.Equal(Visibility.Visible,fresh.Visibility);
                typeof(NativeWindow).GetMethod("ApplyCommittedBadgeAcknowledgement",BindingFlags.Instance|BindingFlags.NonPublic)!
                    .Invoke(window,new object[]{new[]{clip.IndexId!.Value}});
                Assert.Equal(Visibility.Collapsed,fresh.Visibility);
                fresh.RaiseEvent(new RoutedEventArgs(FrameworkElement.UnloadedEvent));
                var stalePanel=window.RenderRow(new NativeGalleryRow(window,"cards","Fixture","",[clip],250,220,1));
                var staleBadge=Children(stalePanel).OfType<Border>().Single(e=>e.Child is TextBlock t&&t.Text=="NEW");
                Assert.Equal(Visibility.Collapsed,staleBadge.Visibility);
                card.RaiseEvent(new RoutedEventArgs(FrameworkElement.UnloadedEvent));
                done.SetResult();
            }
            catch(Exception e){done.SetException(e);}
            finally
            {
                if(window!=null)typeof(NativeWindow).GetMethod("DisposeWindow",BindingFlags.Instance|BindingFlags.NonPublic)!.Invoke(window,null);
            }
        }){IsBackground=true};
        thread.SetApartmentState(ApartmentState.STA);thread.Start();
        await done.Task.WaitAsync(TimeSpan.FromSeconds(25));
    }

    [Theory]
    [InlineData("",false)]
    [InlineData("  ",false)]
    [InlineData(" Clip ",true)]
    [InlineData("Clip\nTitle",false)]
    public void Montage_title_matches_submission_contract(string title,bool expected)=>Assert.Equal(expected,NativeWindow.MontageTitleValid(title));

    [Fact]
    public void Share_size_updates_real_default_profile_not_only_legacy_field()
    {
        var a=new SharingProfile(Guid.NewGuid(),"A",30);var b=new SharingProfile(Guid.NewGuid(),"B",50);
        var s=new AppSettings{RecordingEnabled=false,ShareProfiles=[a,b],DefaultShareProfile=a.Id.ToString(),ShareSizeMB=30};
        Assert.True(AppSettings.SaveDisabled);
        Assert.True(NativeSettingsView.ApplyShareDefaults(s,b.Id,null));
        Assert.Equal(b.Id,SharingProfiles.Default(s).Id);
        Assert.True(NativeSettingsView.ApplyShareDefaults(s,b.Id,25));
        Assert.Equal(25,SharingProfiles.Default(s).LimitMB);Assert.Equal(25,s.ShareSizeMB);
        Assert.Equal(30,SharingProfiles.Get(s).Single(p=>p.Id==a.Id).LimitMB);
        Assert.False(NativeSettingsView.ApplyShareDefaults(s,b.Id,double.NaN));
        Assert.False(NativeSettingsView.ApplyShareDefaults(s,Guid.NewGuid(),30));
        s.RecordingEnabled=true;Assert.False(NativeSettingsView.ApplyShareDefaults(s,b.Id,50));
        Assert.Equal(25,SharingProfiles.Default(s).LimitMB);
    }
}
