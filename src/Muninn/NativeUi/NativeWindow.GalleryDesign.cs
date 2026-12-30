using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Animation;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Input;
using System.Diagnostics;
using Muninn.Web;
using Muninn.Gallery;

namespace Muninn.NativeUi;

public partial class NativeWindow
{
    private static readonly Dictionary<int,BitmapSource> brandImages=new();
    internal static BitmapSource BrandBitmap(double scale)
    {
        int pixels=new[]{20,24,32,40,48,64}.FirstOrDefault(n=>n>=20*scale);
        if(pixels==0)pixels=64;
        lock(brandImages)
        {
            if(!brandImages.TryGetValue(pixels,out var bitmap))
            {
                using var stream=typeof(NativeWindow).Assembly.GetManifestResourceStream($"Muninn.Brand.app-{pixels}.png")
                    ??throw new InvalidOperationException("Approved Muninn brand resource missing.");
                var frame=BitmapFrame.Create(stream,BitmapCreateOptions.PreservePixelFormat,BitmapCacheOption.OnLoad);
                frame.Freeze();brandImages[pixels]=bitmap=frame;
            }
            return bitmap;
        }
    }
    private Image CreateBrandImage()
    {
        var bitmap=BrandBitmap(VisualTreeHelper.GetDpi(this).DpiScaleX*interfaceScale);
        var image=new Image{Source=bitmap,Width=20,Height=20,Stretch=Stretch.Uniform,VerticalAlignment=VerticalAlignment.Center};
        Auto(image,"MuninnBrand","Muninn");return image;
    }
    internal static DateTimeOffset? GalleryCaptureInstant(ClipDto clip)=>clip.CaptureInstant??
        (DateTimeOffset.TryParse(clip.CapturedAt,System.Globalization.CultureInfo.InvariantCulture,System.Globalization.DateTimeStyles.AssumeUniversal,out var instant)?instant:null);
    internal static string GalleryAge(ClipDto clip,DateTime utcNow)=>GalleryCaptureInstant(clip) is {} instant?TimeAgo.Format(instant.UtcDateTime,utcNow):"Unknown age";
    internal static bool GalleryIsNew(ClipDto clip,DateTime utcNow)=>Muninn.Library.LibraryNewBadgePolicy.IsNew(clip.FileCreatedAtUtc,clip.NewSeen,utcNow);
    private readonly Dictionary<FrameworkElement,Action<DateTime>> visibleAges=new();
    private void TrackGalleryAge(FrameworkElement element,Action<DateTime> update)
    {
        update(DateTime.UtcNow);
        element.Loaded+=(_,_)=>{visibleAges[element]=update;update(DateTime.UtcNow);};
        element.Unloaded+=(_,_)=>visibleAges.Remove(element);
    }
    private void RefreshVisibleGalleryAges()
    {
        var now=DateTime.UtcNow;
        foreach(var update in visibleAges.Values.ToArray())update(now);
    }
    private void AttachGalleryAge(TextBlock text,ClipDto clip)
    {
        text.ToolTip=clip.FileCreatedAtUtc==default?InterfaceText.Format("gallery.age.recorded",LocalDate(clip)):InterfaceText.Format("gallery.age.both",LocalDate(clip),clip.FileCreatedAtUtc.ToLocalTime());
        TrackGalleryAge(text,now=>{var value=$"{clip.Game} \u00b7 {GalleryAge(clip,now)} \u00b7 {ClipSize(clip)}";if(text.Text!=value)text.Text=value;});
    }
    private void AttachNewBadge(Border badge,ClipDto clip)=>TrackGalleryAge(badge,now=>badge.Visibility=GalleryIsNew(clip,now)&&!(clip.IndexId is {} id&&seenThisWindow.Contains(id))?Visibility.Visible:Visibility.Collapsed);

    // A reflow replaces card visuals, not the verified media identity. Reuse a
    // decoded poster from the bounded cache while the exact-size request loads.
    private void AttachGalleryPosterRetention(Grid poster,ClipDto clip)
    {
        if(poster.Children.Count==0||poster.Children[0] is not Button {Content:System.Windows.Shapes.Rectangle view})return;
        void Retain()
        {
            if(closed||view.Fill is ImageBrush)return;
            var key=images.Keys.Where(k=>k.Item1==clip.Id).OrderByDescending(k=>k.Item2).FirstOrDefault();
            if(key.Item1==null||!images.TryGetValue(key,out var bitmap))return;
            imageLru.Remove(key);imageLru.AddLast(key);
            view.Fill=new ImageBrush(bitmap){Stretch=Stretch.UniformToFill};
        }
        Retain();
        view.Loaded+=(_,_)=>Retain();
    }

    private ScrollViewer? animatedGalleryScroll;
    private double galleryScrollTarget;
    private long galleryScrollTick;
    private readonly Dictionary<FrameworkElement,Action> deferredGalleryImages=new();
    private void GalleryWheel(object sender,MouseWheelEventArgs e)
    {
        if(!IsGallery||closed||loading)return;
        CloseGalleryMenu();SuppressGalleryHover();
        if(Keyboard.Modifiers==ModifierKeys.Control){ZoomGalleryWheel(e.Delta);e.Handled=true;return;}
        // Use the ScrollViewer's native wheel handling; no delayed inertia.
        StopGalleryScroll(true);
    }
    private void GalleryScrollFrame(object? sender,EventArgs e)
    {
        var scroll=animatedGalleryScroll;
        if(scroll==null||closed||!IsGallery||!GalleryList.IsVisible){StopGalleryScroll(false);return;}
        if(!SystemParameters.ClientAreaAnimation){scroll.ScrollToVerticalOffset(galleryScrollTarget);StopGalleryScroll(true);return;}
        long now=Stopwatch.GetTimestamp();
        double dt=(now-galleryScrollTick)/(double)Stopwatch.Frequency;galleryScrollTick=now;
        galleryScrollTarget=Math.Clamp(galleryScrollTarget,0,scroll.ScrollableHeight);
        // Reuse the production Muninn response curve.
        double next=Muninn.Views.GalleryView.SmoothGalleryOffset(scroll.VerticalOffset,galleryScrollTarget,dt);
        scroll.ScrollToVerticalOffset(next);
        if(Math.Abs(galleryScrollTarget-next)<.55){scroll.ScrollToVerticalOffset(galleryScrollTarget);StopGalleryScroll(true);}
    }
    private bool DeferGalleryImage(FrameworkElement element,Action load)
    {
        if(animatedGalleryScroll==null&&!galleryZoomPending)return false;
        deferredGalleryImages[element]=load;return true;
    }
    private void StopGalleryScroll(bool flush)
    {
        if(animatedGalleryScroll!=null)CompositionTarget.Rendering-=GalleryScrollFrame;
        animatedGalleryScroll=null;
        var pending=deferredGalleryImages.ToArray();deferredGalleryImages.Clear();
        if(!flush||closed)return;
        if(galleryZoomPending){foreach(var (element,load) in pending)if(element.IsLoaded)deferredGalleryImages[element]=load;return;}
        foreach(var (element,load) in pending)
            if(element.IsLoaded&&element.IsVisible)load();
    }

    private FrameworkElement GallerySkeleton(double width)
    {
        var tile=new StackPanel{Width=width,VerticalAlignment=VerticalAlignment.Top,IsHitTestVisible=false};
        var image=Surface("Skel",10);image.Height=width*9/16;tile.Children.Add(image);
        var title=Surface("Skel",6);title.Width=width*.7;title.Height=12;title.HorizontalAlignment=HorizontalAlignment.Left;title.Margin=new Thickness(0,12,0,0);tile.Children.Add(title);
        var meta=Surface("Skel",6);meta.Width=width*.45;meta.Height=10;meta.HorizontalAlignment=HorizontalAlignment.Left;meta.Margin=new Thickness(0,8,0,0);tile.Children.Add(meta);
        return tile;
    }

    private bool HasGalleryFilters=>Search.Text.Length>0||favoritesOnly||filter!="all"||galleryTagDefinitions.Length>0;
    private async Task ClearGalleryFiltersAsync()
    {
        if(closed||!IsGallery)return;
        ResetGalleryTagFilters();filter="all";filterValue="";filterLabel="All clips";
        favoritesOnly=false;offset=0;selection.Clear();Search.Clear();searchTimer.Stop();
        await RefreshAsync(false);
    }

    private FrameworkElement RenderGalleryEmpty(NativeGalleryRow row)
    {
        var panel=new StackPanel{MinHeight=210,HorizontalAlignment=HorizontalAlignment.Stretch,Margin=new Thickness(20,56,20,24)};
        var icon=Surface(error.Length>0?"Raised2":"Raised",16);icon.Width=icon.Height=56;icon.HorizontalAlignment=HorizontalAlignment.Center;
        icon.Child=Glyph(error.Length>0?"x":HasGalleryFilters?"search":"grid",24,error.Length>0?"Err":"Fg2");panel.Children.Add(icon);
        var title=T(row.Label,18,"Fg1",true);title.HorizontalAlignment=HorizontalAlignment.Center;title.Margin=new Thickness(0,16,0,0);panel.Children.Add(title);
        var body=T(row.Meta,13,"Fg2");body.MaxWidth=440;body.TextWrapping=TextWrapping.Wrap;body.TextAlignment=TextAlignment.Center;body.HorizontalAlignment=HorizontalAlignment.Center;body.Margin=new Thickness(0,10,0,0);panel.Children.Add(body);
        // Wrap instead of clipping at large interface scales. The most useful action leads: retry after an
        // error, otherwise clear what hides the clips, otherwise add one.
        var actions=new WrapPanel{HorizontalAlignment=HorizontalAlignment.Center,Margin=new Thickness(0,14,0,0)};panel.Children.Add(actions);
        void Offer(Button action){action.Margin=new Thickness(4);actions.Children.Add(action);}
        bool failed=error.Length>0;
        if(failed)Offer(Refresh("PrimaryButton"));
        if(Search.Text.Length>0)Offer(Btn("Clear search",()=>Search.Clear(),"x",failed?"GhostButton":"PrimaryButton",32,"GalleryClearSearch"));
        if(HasGalleryFilters)Offer(Btn("Clear filters",async()=>await ClearGalleryFiltersAsync(),"x",failed||Search.Text.Length>0?"GhostButton":"PrimaryButton",32,"GalleryClearFilters"));
        else if(!failed){var import=Btn("Import clip",async()=>await ImportAsync(),"plus","PrimaryButton",32,"GalleryEmptyImport");import.IsEnabled=libraryReady&&!libraryMutation;Offer(import);}
        if(!failed)Offer(Refresh("GhostButton"));
        Button Refresh(string style)=>Btn("Refresh",async()=>await ReloadLibraryAsync(),"refresh",style,32,"GalleryRefresh");
        return panel;
    }

    private void TrackGallerySelection(FrameworkElement element,Action update)
    {
        update();element.Loaded+=(_,_)=>{visibleSelectionUpdates.Add(update);update();};
        element.Unloaded+=(_,_)=>visibleSelectionUpdates.Remove(update);
    }
    private void UpdateGallerySelection()
    {
        if(!IsGallery||closed)return;
        if(selectMode||selection.Count>0)StopGalleryHover();
        foreach(var update in visibleSelectionUpdates.ToArray())update();
        if(GalleryActions.Children.OfType<Button>().FirstOrDefault(b=>System.Windows.Automation.AutomationProperties.GetAutomationId(b)=="SelectMode") is {} select)
        {
            if(selectMode)Res(select,Control.BackgroundProperty,"AccentTint");else select.ClearValue(Control.BackgroundProperty);
            System.Windows.Automation.AutomationProperties.SetItemStatus(select,selectMode?"Selection mode on":"Selection mode off");
        }
        ApplySelectionHeaderScope();
        BuildSelection();
        UpdateRemuxAction();
    }
    private static void AnimateGalleryOpacity(FrameworkElement element,bool visible)
    {
        double target=visible?1:0;
        if(!SystemParameters.ClientAreaAnimation||!element.IsLoaded){element.BeginAnimation(OpacityProperty,null);element.Opacity=target;return;}
        if(Math.Abs((double)element.GetAnimationBaseValue(OpacityProperty)-target)<.01)return;
        var old=element.Opacity;
        element.BeginAnimation(OpacityProperty,null);element.Opacity=target;
        if(Math.Abs(old-target)>.01)element.BeginAnimation(OpacityProperty,new DoubleAnimation(old,target,TimeSpan.FromMilliseconds(120)){FillBehavior=FillBehavior.Stop},HandoffBehavior.SnapshotAndReplace);
    }

    internal static string GalleryIdentityGlyph(string name,string? exactId,string fallback)
    {
        // Built-in recording contexts have no catalogue game ID.
        if(!string.IsNullOrEmpty(exactId))return fallback;
        if(string.Equals(name,"Discord",StringComparison.OrdinalIgnoreCase))return "discord";
        if(string.Equals(name,"Desktop",StringComparison.OrdinalIgnoreCase))return "monitor";
        return fallback;
    }

    private void AttachGalleryGameArtwork(Border host,string name,string? exactId=null)
    {
        if(string.IsNullOrWhiteSpace(name))return;
        if(GalleryIdentityGlyph(name,exactId,"pad")!="pad")return;
        var fallback=host.Child;
        CancellationTokenSource? pending=null;
        async void LoadArtwork(){
            if(closed||!host.IsLoaded)return;if(DeferGalleryImage(host,LoadArtwork))return;pending?.Cancel();
            using var ct=CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);pending=ct;
            try
            {
                gameActions??=new NativeGameActions(this,RefreshGamesAsync,ShowGameClipsAsync);
                await imageSlots.WaitAsync(ct.Token);
                try
                {
                    ct.Token.ThrowIfCancellationRequested();var artwork=await gameActions.GetGalleryArtworkAsync(name,ct.Token,exactId);
                    if(artwork!=null&&!ct.IsCancellationRequested&&host.IsLoaded&&!closed)
                        host.Child=new Image{Source=artwork,Stretch=System.Windows.Media.Stretch.Uniform,StretchDirection=StretchDirection.DownOnly,IsHitTestVisible=false};
                }
                finally{imageSlots.Release();}
            }
            catch(OperationCanceledException){}
            catch(Exception ex){Log.Failure(DiagnosticCategory.Library,"Native gallery artwork unavailable",ex);}
            finally{if(ReferenceEquals(pending,ct))pending=null;}
        }
        host.Loaded+=(_,_)=>LoadArtwork();
        host.Unloaded+=(_,_)=>{deferredGalleryImages.Remove(host);pending?.Cancel();host.Child=fallback;};
    }
}
