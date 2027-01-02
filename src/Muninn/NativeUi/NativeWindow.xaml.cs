using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using System.Windows.Threading;
using Muninn.Web;

namespace Muninn.NativeUi;

// Rows have reference identity: mutable presentation geometry must not change
// a WPF item key's equality/hash while its container is realized.
internal sealed class NativeGalleryRow(NativeWindow owner,string kind,string label,string meta,ClipDto[] clips,double width,double height,int columns)
{
    public NativeWindow Owner {get;}=owner;
    public string Kind {get;}=kind;
    public string Label {get;}=label;
    public string Meta {get;}=meta;
    public ClipDto[] Clips {get;}=clips;
    public int Columns {get;}=columns;
    /// <summary>The newest day's first row: clip 0 covers two columns and two card lines, the others fill in beside it.
    /// Columns counts cells on a line, so a zoom burst reflows this row instead of stretching it.</summary>
    public bool Lead {get;init;}
    public string AccessibleName=>Kind=="cards" ? string.Join(", ",Clips.Select(c=>c.Title)) : Label;
    public double Width {get;private set;}=width;
    public double Height {get;private set;}=height;
    internal event Action? GeometryChanged;
    internal void Resize(double width,double height)
    {
        if(Width.Equals(width)&&Height.Equals(height))return;
        Width=width;Height=height;GeometryChanged?.Invoke();
    }
}
public sealed class GalleryRowPresenter : ContentControl
{
    public GalleryRowPresenter()
    {
        HorizontalContentAlignment=HorizontalAlignment.Stretch;
        VerticalContentAlignment=VerticalAlignment.Stretch;
        Focusable=false;
        DataContextChanged+=(_,e)=>Content=e.NewValue is NativeGalleryRow row ? row.Owner.RenderRow(row):null;
    }
}

/// <summary>Measure actions before allocating the identity lane. Never derive the
/// title cap from an unclipped previous RenderSize. At the narrowest supported
/// widths, the action strip can occupy a separate measured row.</summary>
public sealed class NativeGalleryHeaderLayout : Panel
{
    internal Func<double,double>? Prepare {get;set;}
    internal Action<double>? ConstrainHeading {get;set;}
    private const double Gap=12,SingleHeight=52,HeadingRow=38,ActionRow=40;
    private readonly record struct Slots(double HeadingWidth,double ActionWidth,double ActionHeight,bool Stacked,double Height);
    private Slots MeasureSlots(double width)
    {
        var heading=InternalChildren[0];var actions=InternalChildren[1];
        double minimum=Prepare?.Invoke(width)??0;
        // Finite width lets even a very narrow action strip wrap, rather than
        // arrange hit targets beyond its parent. Normally it remains one row.
        actions.Measure(new Size(width,double.PositiveInfinity));
        double aw=Math.Min(width,actions.DesiredSize.Width);
        double ah=actions.DesiredSize.Height;
        bool stacked=aw>0&&(ah>ActionRow||aw+Gap+minimum>width);
        double hw=stacked?width:Math.Max(0,width-aw-(aw>0?Gap:0));
        ConstrainHeading?.Invoke(hw);
        heading.Measure(new Size(hw,stacked?HeadingRow:SingleHeight));
        return new(hw,aw,ah,stacked,stacked?HeadingRow+Math.Max(ActionRow,ah+6):SingleHeight);
    }
    protected override Size MeasureOverride(Size available)
    {
        if(InternalChildren.Count!=2)return new Size();
        double width=double.IsFinite(available.Width)?Math.Max(0,available.Width):1440;
        var slots=MeasureSlots(width);
        return new Size(width,slots.Height);
    }
    protected override Size ArrangeOverride(Size finalSize)
    {
        if(InternalChildren.Count!=2)return finalSize;
        var slots=MeasureSlots(finalSize.Width);
        InternalChildren[0].Arrange(new Rect(0,0,slots.HeadingWidth,slots.Stacked?HeadingRow:finalSize.Height));
        double top=slots.Stacked?HeadingRow:0;
        InternalChildren[1].Arrange(new Rect(Math.Max(0,finalSize.Width-slots.ActionWidth),top,slots.ActionWidth,Math.Max(0,finalSize.Height-top)));
        return finalSize;
    }
}

public partial class NativeWindow : Window
{
    private readonly NativeLibrarySession session=new();
    private readonly CancellationTokenSource lifetime=new();
    private CancellationTokenSource? queryLifetime;
    private int queryGeneration;
    private Task? diskRefresh;
    private readonly DispatcherTimer ageTimer=new(){Interval=TimeSpan.FromSeconds(15)};
    private LibrarySummaryDto summary=new(0,false);
    private ClipDto[] clips=[];
    // offset is the size of the additional requested prefix, not a page start.
    private int total,offset;
    private NativeGalleryWindow? galleryWindow;
    private bool galleryAppendScheduled,galleryAppendFailed,galleryAppending;
    private string filter="all",filterValue="",filterLabel="All clips";
    private bool favoritesOnly,newest=true,selectMode,loading=true,closed,drawer,dense;
    private readonly HashSet<string> selection=new(StringComparer.Ordinal);
    private readonly Dictionary<string,bool> expanded=new(){{"Games",true},{"Folders",true},{"Collections",true},{"Tags",false}};
    private string size="M",theme="Dark",page="Clips",error="";
    private readonly Dictionary<string,Button> rails=new();
    private readonly DispatcherTimer searchTimer=new(){Interval=TimeSpan.FromMilliseconds(180)};
    private readonly DispatcherTimer resizeTimer=new(){Interval=TimeSpan.FromMilliseconds(80)};
    private ContextMenu? activeGalleryMenu;
    private Action<bool>? dismissGalleryMenu;
    private bool galleryKeyboardInput=true;
    private readonly HashSet<Action> visibleGalleryReveals=new();
    private readonly Dictionary<string,Action<ClipDto>> visibleFavoriteCards=new(StringComparer.Ordinal);
    private readonly HashSet<Action> visibleSelectionUpdates=new();
    private readonly HashSet<string> favoriteWrites=new(StringComparer.Ordinal);
    private TextBlock? sidebarFavoriteCount;
    private int favoriteSummaryGeneration;
    private bool gallerySkeletonVisible=true;
    private bool? compactTitleActions;
    private FrameworkElement? titleActivityStrip;
    private readonly DispatcherTimer toastTimer=new(){Interval=TimeSpan.FromSeconds(4)};
    private readonly Dictionary<(string,int),BitmapImage> images=new();
    private readonly LinkedList<(string,int)> imageLru=new();
    private string? imagePolicy;
    private readonly SemaphoreSlim imageSlots=new(4,4);
    private double width=1440,height=900,interfaceScale=1.0;
    private (double Width,double Height,double DpiX,double DpiY,WindowState State,string Page,bool Drawer,bool Dense,double Scale,bool Fullscreen)? appliedViewport;
    private int viewportApplications;
    internal bool IsGallery=>page=="Clips";
    internal NativeWindow()
    {
        InitializeComponent();
        SourceInitialized += (_, _) =>
        {
            var hwnd = new System.Windows.Interop.WindowInteropHelper(this).Handle;
            System.Windows.Interop.HwndSource.FromHwnd(hwnd)?.AddHook(MaximizeBounds);
        };
        size=AppSettings.Current.GalleryThumbnailWidth<=300?"S":AppSettings.Current.GalleryThumbnailWidth<=550?"M":"L";InitializeGalleryZoom();
        SearchIcon.Content=Glyph("search",14,"Fg3");
        Search.MaxLength=LibraryPageQuery.MaxQuery;
        Search.TextChanged+=(_,_)=>{SearchHint.Visibility=Search.Text.Length==0?Visibility.Visible:Visibility.Collapsed;searchTimer.Stop();searchTimer.Start();};
        searchTimer.Tick+=async(_,_)=>{searchTimer.Stop();if(closed||!IsGallery)return;offset=0;selection.Clear();await RefreshAsync(false);};
        resizeTimer.Tick+=(_,_)=>{resizeTimer.Stop();ApplyViewport(resizeEvent:true);};
        SizeChanged+=(_,e)=>{if(!ReferenceEquals(e.Source,this))return;CloseGalleryMenu();HideToast();InvalidateMediaLayout();if(!resizeTimer.IsEnabled)resizeTimer.Start();};
        DpiChanged+=(_,_)=>{CloseGalleryMenu();HideToast();InvalidateMediaLayout();resizeTimer.Stop();resizeTimer.Start();};
        StateChanged+=(_,_)=>{CloseGalleryMenu();if(WindowState==WindowState.Minimized)badgeCohorts.Reset();else ObserveNewBadges();HideToast();UpdateChrome();InvalidateMediaLayout();resizeTimer.Stop();resizeTimer.Start();};
        toastTimer.Tick+=(_,_)=>HideToast();
        InitializeShellChrome();
        GalleryHeader.Prepare=PrepareGalleryHeader;
        GalleryHeader.ConstrainHeading=ConstrainGalleryHeading;
        AddHandler(Mouse.PreviewMouseDownEvent,new MouseButtonEventHandler((_,e)=>{
            SetGalleryKeyboardInput(false);
            if(activeGalleryMenu==null||!ReferenceEquals(Ancestor<ContextMenu>(e.OriginalSource as DependencyObject),activeGalleryMenu))CloseGalleryMenu();
        }),true);
        InitializeDateRail();
        GalleryList.PreviewMouseWheel+=GalleryWheel;
        GalleryList.PreviewMouseDown+=(_,e)=>{if(!IsCurrentHoverFavorite(e.OriginalSource as DependencyObject,e.ChangedButton))SuppressGalleryHover();StopGalleryScroll(true);};
        GalleryList.AddHandler(ScrollViewer.ScrollChangedEvent,new ScrollChangedEventHandler((_,e)=>{
            if(e.VerticalChange!=0)SyncDateRail();
            else if(e.ExtentHeightChange!=0||e.ViewportHeightChange!=0)
            {
                UpdateDatePosition();
                if(DatePreview.Visibility==Visibility.Visible)ShowDate();
            }
            if(e.VerticalChange!=0||e.HorizontalChange!=0){CloseGalleryMenu();SuppressGalleryHover();}
            if(e.VerticalChange>0||e.ExtentHeightChange!=0||e.ViewportHeightChange!=0)QueueGalleryContinuation();
        }));
        Deactivated+=(_,_)=>{SetGalleryKeyboardInput(false);CloseGalleryMenu();SuppressGalleryHover();HideToast();};
        Activated+=(_,_)=>ObserveNewBadges();
        GalleryList.PreviewKeyDown+=(_,_)=>StopGalleryScroll(true);
        GalleryList.IsVisibleChanged+=(_,_)=>{if(!GalleryList.IsVisible){CloseGalleryMenu();ObserveNewBadges();gameStatisticsCancellation?.Cancel();StopGalleryHover();StopGalleryZoom(false);StopGalleryScroll(false);}};
        PreviewKeyDown+=OnKey;
        session.Published+=OnPublished;Muninn.Recording.ReplayAutoConsolidation.Current.Combined+=OnAutomaticCombination;
        Loaded += async (_, _) =>
        {
            ConnectPendingTransfers();
            ApplyViewport();
            if (LiveRecorderAllowed) AnnounceInstalledUpdate();
            if (LiveRecorderAllowed && AppSettings.Current.ShouldStartSetupTour && IsGallery)
                await StartSetupTourAsync();
            await InitializeLibraryAsync();
        };
        Closing+=OnClosing;
        ageTimer.Tick+=async(_,_)=>{if(IsGallery&&!closed)RefreshVisibleGalleryAges();await TickNewBadgesAsync();};
        Loaded+=(_,_)=>{ageTimer.Start();StartRecorderView();};
        Closed+=(_,_)=>{EndMediaTour();DisposeWindow();};
        Muninn.Media.ClipProcessing.Releasing+=ReleaseForProcessingAsync;
        Muninn.Media.ClipProcessing.Settled+=OnProcessingSettled;
        if(LiveRecorderAllowed)
        {
            Title="Muninn";var settings=AppSettings.Current;
            dense=settings.NativeDenseLayout;
            defaultOpenMode=settings.NativeOpenMode is "Watch" or "Quick Edit" or "Advanced"?settings.NativeOpenMode:"Watch";
            if(settings.NativeInterfaceScale is 1 or 1.15 or 1.3){interfaceScale=settings.NativeInterfaceScale;Root.LayoutTransform=interfaceScale==1?Transform.Identity:new ScaleTransform(interfaceScale,interfaceScale);}
            SetTheme(settings.Theme ?? "Dark");
        }
        ApplyWorkspaceSizing(AppSettings.Current.NativeSettingsScale);
        BuildBrand();BuildReplayDashboard();BuildTitleActions();BuildRail();BuildSidebar();BuildHeader();ApplyViewport();
        Rail.SizeChanged+=(_,_)=>AlignRailIndicator(false);
        RailTop.SizeChanged+=(_,_)=>AlignRailIndicator(false);
        RailBottom.SizeChanged+=(_,_)=>AlignRailIndicator(false);
        RailIndicator.SizeChanged+=(_,_)=>AlignRailIndicator(false);
    }
    private int publicationRefreshPosted;
    private bool publicationRefreshRunning, publicationRefreshDirty;
    private void OnPublished()
    {
        if(Interlocked.Exchange(ref publicationRefreshPosted,1)!=0)return;
        Dispatcher.BeginInvoke(DispatcherPriority.Background,new Action(()=>_ = RefreshAfterPublicationAsync()));
    }

    private async Task RefreshAfterPublicationAsync()
    {
        Volatile.Write(ref publicationRefreshPosted,0);
        if(closed||!IsGallery)return; // the next gallery entry reads the invalidated catalog
        // The queued Published event can arrive after the mutation releases
        // its cancellation source, while recovery still awaits its gallery read.
        if(recoveryIdle!=null){recoveryPublicationPending=true;return;}
        publicationRefreshDirty=true;
        if(publicationRefreshRunning)return;
        publicationRefreshRunning=true;
        try
        {
            while(publicationRefreshDirty&&!closed&&IsGallery)
            {
                publicationRefreshDirty=false;
                if(recoveryIdle!=null){recoveryPublicationPending=true;return;}
                await RefreshAsync(true,preserveScroll:true,background:libraryReady&&!loading);
            }
        }
        finally { publicationRefreshRunning=false; }
    }
    private static T? Ancestor<T>(DependencyObject? d)where T:DependencyObject
    {
        while(d!=null){if(d is T t)return t;d=d is Visual or System.Windows.Media.Media3D.Visual3D?VisualTreeHelper.GetParent(d):LogicalTreeHelper.GetParent(d);}return null;
    }
    private static Brush B(string hex){var b=new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex)!);b.Freeze();return b;}
    private static void Res(FrameworkElement o,DependencyProperty p,string k)=>o.SetResourceReference(p,k);
    // Scale ordinary workspace styles, not the fixed outer shell, media surface or overlay pixels.
    private void ApplyWorkspaceSizing(InterfaceScale value)=>NativeSettingsView.ApplySizingResources(ContentPanel.Resources,value);
    private static TextBlock T(string text,double font=13,string ink="Fg1",bool semi=false)
    {
        var t=new TextBlock{Text=text,FontSize=font,FontWeight=semi?FontWeights.SemiBold:FontWeights.Normal,VerticalAlignment=VerticalAlignment.Center,TextTrimming=TextTrimming.CharacterEllipsis};
        if(NativeSettingsView.HasSizingText(font))Res(t,TextBlock.FontSizeProperty,NativeSettingsView.SettingsTextKey(font));
        Res(t,TextBlock.ForegroundProperty,ink);return t;
    }

    internal sealed class SidebarMarquee : Grid
    {
        private readonly TextBlock label;
        private readonly TextBlock scrolling;
        private readonly TranslateTransform shift = new();

        internal SidebarMarquee(string text, bool active)
        {
            ClipToBounds = true;
            VerticalAlignment = VerticalAlignment.Center;
            ToolTip = text;
            string ink = active ? "Fg1" : "Fg2";
            label = T(text, 13, ink);
            scrolling = T(text, 13, ink);
            label.FontWeight = scrolling.FontWeight = active ? FontWeights.Medium : FontWeights.Normal;
            scrolling.TextTrimming = TextTrimming.None;
            scrolling.RenderTransform = shift;
            scrolling.Opacity = 0;
            var overlay = new Canvas { IsHitTestVisible = false };
            overlay.Children.Add(scrolling);
            Children.Add(label);
            Children.Add(overlay);
            SizeChanged += (_, _) => Stop();
            Unloaded += (_, _) => Stop();
        }

        internal bool Start()
        {
            double excess = scrolling.DesiredSize.Width - ActualWidth;
            if (ActualWidth <= 0 || excess <= 0) return false;
            label.Opacity = 0;
            scrolling.Opacity = 1;
            shift.BeginAnimation(TranslateTransform.XProperty,
                new System.Windows.Media.Animation.DoubleAnimation(0, -excess, TimeSpan.FromSeconds(Math.Max(1, excess / 30)))
                {
                    BeginTime = TimeSpan.FromMilliseconds(450)
                });
            return true;
        }

        internal void Stop()
        {
            shift.BeginAnimation(TranslateTransform.XProperty, null);
            label.Opacity = 1;
            scrolling.Opacity = 0;
        }
    }
    private static VIcon Glyph(string key,double dim=16,string ink="Fg3"){var i=new VIcon(key,dim);Res(i,VIcon.InkProperty,ink);return i;}
    private static StackPanel H()=>new(){Orientation=Orientation.Horizontal,VerticalAlignment=VerticalAlignment.Center};
    private static void Append(Panel p,FrameworkElement e,double before=0){if(before>0)e.Margin=new Thickness(before,0,0,0);p.Children.Add(e);}
    private static Border Surface(string brush,double radius=8){var b=new Border{CornerRadius=new CornerRadius(radius)};Res(b,Border.BackgroundProperty,brush);return b;}
    private static void Auto(DependencyObject e,string id,string name){AutomationProperties.SetAutomationId(e,id);AutomationProperties.SetName(e,name);}
    private Button Btn(string text,Action a,string? icon=null,string style="GhostButton",double h=32,string? id=null)
    {
        var b=new Button{Height=h,MinHeight=0,MinWidth=0,Padding=new Thickness(10,0,10,0),VerticalContentAlignment=VerticalAlignment.Center,HorizontalContentAlignment=HorizontalAlignment.Center,VerticalAlignment=VerticalAlignment.Center};
        if(text.Length>0&&style=="GhostButton")style="TextActionButton";
        if(text.Length>0&&NativeSettingsView.HasSizingHeight(h))Res(b,HeightProperty,"NativeSettingsHeight"+h.ToString(System.Globalization.CultureInfo.InvariantCulture));
        if(TryFindResource(style) is Style s)b.Style=s;
        if(style=="SidebarButton")b.HorizontalContentAlignment=HorizontalAlignment.Left;
        var p=H();if(icon!=null){var glyph=Glyph(icon,16);glyph.SetBinding(VIcon.InkProperty,new System.Windows.Data.Binding(nameof(Control.Foreground)){Source=b});Append(p,glyph);}
        if(text.Length>0){var label=T(text,13,"Fg1",style=="PrimaryButton");label.SetBinding(TextBlock.ForegroundProperty,new System.Windows.Data.Binding(nameof(Control.Foreground)){Source=b});Append(p,label,icon!=null?6:0);}
        b.Content=p;b.Click+=(_,_)=>a();Auto(b,id??text,text.Length>0?text:icon??id??"Action");return b;
    }
    private Button IconBtn(string icon,Action a,string label,double w=32,double h=32,string style="GhostButton")
    {var b=Btn("",a,icon,style,h,label.Replace(" ",""));b.Width=w;b.Padding=new Thickness(0);b.ToolTip=label;Auto(b,label.Replace(" ",""),label);return b;}

    internal static void SetGalleryCountBadge(Button button,int? count,string id)
    {
        if(button.Content is not StackPanel panel)return;
        Border? badge=panel.Children.OfType<Grid>().SelectMany(g=>g.Children.OfType<Border>())
            .FirstOrDefault(b=>AutomationProperties.GetAutomationId(b)==id);
        if(badge==null)
        {
            if(panel.Children.OfType<VIcon>().FirstOrDefault() is not {} glyph)return;
            int index=panel.Children.IndexOf(glyph);panel.Children.Remove(glyph);
            var grid=new Grid{MinHeight=20,VerticalAlignment=VerticalAlignment.Center,IsHitTestVisible=false};
            glyph.HorizontalAlignment=HorizontalAlignment.Left;glyph.VerticalAlignment=VerticalAlignment.Bottom;
            grid.Children.Add(glyph);
            var number=new TextBlock{FontSize=10,FontWeight=FontWeights.SemiBold,VerticalAlignment=VerticalAlignment.Center,
                HorizontalAlignment=HorizontalAlignment.Center,TextAlignment=TextAlignment.Center};
            badge=new Border{Child=number,CornerRadius=new CornerRadius(6),MinWidth=14,MinHeight=14,
                Padding=new Thickness(3,0,3,0),HorizontalAlignment=HorizontalAlignment.Right,
                VerticalAlignment=VerticalAlignment.Top,Margin=new Thickness(14,0,0,0),IsHitTestVisible=false};
            AutomationProperties.SetAutomationId(badge,id);grid.Children.Add(badge);panel.Children.Insert(index,grid);
        }
        var label=(TextBlock)badge.Child;
        badge.Visibility=count.HasValue?Visibility.Visible:Visibility.Collapsed;
        label.Text=count?.ToString("N0")??"";
        badge.SetResourceReference(Border.BackgroundProperty,count>0?"AccentTint":"Raised2");
        label.SetResourceReference(TextBlock.ForegroundProperty,count>0?"AccentFg":"Fg3");
        AutomationProperties.SetName(badge,count.HasValue?label.Text:"Count unavailable");
    }

    internal static Point ClampGalleryMenu(Point anchor,Size menu,Size viewport)
    {
        return new Point(Math.Clamp(anchor.X,0,Math.Max(0,viewport.Width-menu.Width)),
            Math.Clamp(anchor.Y,0,Math.Max(0,viewport.Height-menu.Height)));
    }
    // Creation is separate from popup presentation so the same lifecycle can be qualified
    // in a headless WPF tree without opening a native popup on an owner desktop.
    internal ContextMenu PrepareGalleryMenu(FrameworkElement target,IEnumerable<(string,Action)> actions,bool atPointer,Action<bool> active,bool aboveTarget=false)
    {
        CloseGalleryMenu();
        SuppressGalleryHover();
        var anchor=atPointer?Mouse.GetPosition(Root):target.TranslatePoint(new Point(0,aboveTarget?0:target.ActualHeight),Root);
        var cm=new ContextMenu{PlacementTarget=Root,Placement=PlacementMode.Custom,StaysOpen=false,MinWidth=236,MaxHeight=Math.Max(80,Root.ActualHeight)};
        cm.CustomPopupPlacementCallback=(menuSize,targetSize,_)=>{
            var point=new Point(anchor.X*targetSize.Width/Math.Max(1,Root.ActualWidth),anchor.Y*targetSize.Height/Math.Max(1,Root.ActualHeight));
            if(aboveTarget)point.Y-=menuSize.Height+4;
            return [new CustomPopupPlacement(ClampGalleryMenu(point,menuSize,targetSize),PopupPrimaryAxis.None)];
        };
        bool retired=false;
        RoutedEventHandler? unloaded=null;
        unloaded=(_,_)=>Retire(false);
        void Retire(bool keyboardDismiss)
        {
            if(retired)return;retired=true;
            target.Unloaded-=unloaded;
            if(ReferenceEquals(activeGalleryMenu,cm)){activeGalleryMenu=null;dismissGalleryMenu=null;}
            if(ReferenceEquals(target.ContextMenu,cm))target.ContextMenu=null;
            active(false);SuppressGalleryHover();
            if(cm.IsOpen)cm.IsOpen=false;
            // Outside clicks, scrolling, recycling and deactivation must not
            // steal focus. Escape alone restores the originating control.
            if(keyboardDismiss&&IsLoaded&&IsActive&&IsGallery&&target.IsLoaded&&target.IsVisible)
            {
                SetGalleryKeyboardInput(true);
                if(target.Focusable&&target.IsEnabled)target.Focus();
                else target.MoveFocus(new TraversalRequest(FocusNavigationDirection.First));
            }
        }
        int? previousGroup=null;
        foreach(var (label,a) in actions)
        {
            var (icon,group,destructive)=GalleryMenuAppearance(label);
            if(previousGroup.HasValue&&previousGroup.Value!=group)cm.Items.Add(new Separator());
            previousGroup=group;
            var item=MenuEntry(label,icon,()=>{if(retired)return;Retire(false);a();});
            if(destructive)
            {
                item.SetResourceReference(Control.ForegroundProperty,"Err");
                if(item.Icon is VIcon glyph)glyph.SetResourceReference(VIcon.InkProperty,"Err");
            }
            cm.Items.Add(item);
        }
        target.Unloaded+=unloaded;
        cm.Closed+=(_,_)=>Retire(false);
        cm.PreviewMouseDown+=(_,_)=>SetGalleryKeyboardInput(false);
        cm.PreviewKeyDown+=(_,e)=>{
            if(e.Key==Key.Escape){Retire(true);e.Handled=true;}
            else SetGalleryKeyboardInput(true);
        };
        target.ContextMenu=cm;activeGalleryMenu=cm;dismissGalleryMenu=Retire;active(true);return cm;
    }
    internal static (string Icon,int Group,bool Destructive) GalleryMenuAppearance(string label)=>label switch
    {
        "Watch"=>("play",0,false),"Quick edit"=>("scissors",0,false),"Advanced"=>("sliders",0,false),
        "Favorite" or "Remove favorite"=>("star",1,false),"Rename"=>("edit",1,false),
        "Edit details"=>("info",1,false),"Assign game folder"=>("folder",2,false),
        "Cross-game collections"=>("layers",2,false),"Show in Explorer"=>("folder",2,false),
        "Copy to folder"=>("copy",2,false),"Undo combination"=>("undo",3,false),
        "Select loaded clips"=>("select",-1,false),
        "Add to favorites" or "Remove from favorites"=>("star",4,false),
        "Physical folder tag" or "Assign to game folder"=>("folder",5,false),
        "Manage cross-game collections"=>("layers",5,false),
        "Remux to MP4"=>("refresh",6,false),"Montage" or "Find overlaps"=>("layers",6,false),
        "Send to phone"=>("share",7,false),"Copy selected clips to folder"=>("copy",7,false),
        "Move to deleted"=>("trash",3,true),_=>("more",0,false)
    };
    internal void CloseGalleryMenu(bool keyboardDismiss=false)=>dismissGalleryMenu?.Invoke(keyboardDismiss);
    internal static bool RevealGalleryActions(bool menuOpen,bool pointerOver,bool keyboardFocus,bool keyboardInput)
        =>menuOpen||pointerOver||(keyboardInput&&keyboardFocus);
    private void SetGalleryKeyboardInput(bool value)
    {
        if(galleryKeyboardInput==value)return;
        galleryKeyboardInput=value;
        foreach(var reveal in visibleGalleryReveals.ToArray())reveal();
    }
    private void BuildBrand(double? availableWidth=null)
    {
        if(brandWordmark==null)
        {
            Brand.Children.Add(CreateBrandImage());
            brandWordmark=T("Muninn",14,"Fg1",true);Append(Brand,brandWordmark,8);
        }
        var markVisibility=(availableWidth??width)>1100?Visibility.Visible:Visibility.Collapsed;
        if(brandWordmark.Visibility!=markVisibility){brandWordmark.Visibility=markVisibility;Brand.InvalidateMeasure();}
        if(Brand.Children[0] is Image image)
        {
            var bitmap=BrandBitmap(VisualTreeHelper.GetDpi(this).DpiScaleX*interfaceScale);
            if(!ReferenceEquals(image.Source,bitmap))image.Source=bitmap;
        }
    }
    private void BuildTitleActions(double? availableWidth=null)
    {
        bool compact=(availableWidth??width)<=1100;
        if(captureSave==null)
        {
            var state=new NativeCaptureStatus{CornerRadius=new CornerRadius(15)};Res(state,Border.BackgroundProperty,"Raised");state.Height=30;state.VerticalAlignment=VerticalAlignment.Center;state.Padding=new Thickness(10,0,10,0);state.BorderThickness=new Thickness(1);Res(state,Border.BorderBrushProperty,"Line");var p=H();
            titleActivityStrip = BuildTitleActivityStrip();
            TitleActions.Children.Add(titleActivityStrip);
            capturePill=state;state.ToolTipOpening+=(_,e)=>{if(recordingPreview?.IsOpen==true||activityPopup?.IsOpen==true)e.Handled=true;};captureMark=new Grid{Width=14,Height=14,VerticalAlignment=VerticalAlignment.Center};p.Children.Add(captureMark);
            captureTime=T("",13,"Fg1",true);System.Windows.Documents.Typography.SetNumeralAlignment(captureTime,FontNumeralAlignment.Tabular);AutomationProperties.SetAutomationId(captureTime,"ReplayTimeLabel");captureTime.Visibility=Visibility.Collapsed;Append(p,captureTime,8);
            captureLabel=T("",12,"Fg2");System.Windows.Automation.AutomationProperties.SetAutomationId(captureLabel,"ReplayStatusLabel");captureLabel.MaxWidth=125;captureLabel.TextTrimming=TextTrimming.CharacterEllipsis;Append(p,captureLabel,8);
            captureFill=new ProgressBar{Width=64,Height=6,Maximum=1,FlowDirection=FlowDirection.RightToLeft,Visibility=Visibility.Hidden,Focusable=false,IsHitTestVisible=false,VerticalAlignment=VerticalAlignment.Center};
            Res(captureFill,Control.ForegroundProperty,"AccentFg");Append(p,captureFill,8);
            state.Child=p;Append(TitleActions,state,8);
            BuildRecordLane(p);Append(TitleActions,recordLane!,0);JoinCapturePill();
            liveResourceLabel=T("CPU N/A  RAM N/A  GPU N/A",11,"Fg2");liveResourceLabel.Width=205;liveResourceLabel.ToolTip="Resource measurements unavailable";liveResourceLabel.ToolTipOpening+=(_,e)=>{if(recordingPreview?.IsOpen==true||activityPopup?.IsOpen==true)e.Handled=true;};liveResourceLabel.Visibility=Visibility.Collapsed;Auto(liveResourceLabel,"LiveResources","Muninn resource usage");Append(p,liveResourceLabel,8);
            captureTransfer=Glyph("export",14,"Warn");captureTransfer.VerticalAlignment=VerticalAlignment.Center;captureTransfer.Visibility=Visibility.Collapsed;Auto(captureTransfer,"PendingTransferMark",UiText.Get("transfer.pending"));Append(p,captureTransfer,8);
            captureSave=Btn("Save clip",async()=>await SaveRecordingAsync(),"save","PrimaryButton",32,"SaveClip");Append(TitleActions,captureSave,8);
            saveClipLabel=((StackPanel)captureSave.Content).Children.OfType<TextBlock>().Single();
            Append(TitleActions,IconBtn("min",()=>SystemCommands.MinimizeWindow(this),"Minimize",46,40,"CaptionButton"),12);
            maximizeButton=IconBtn("max",ToggleMaximize,"Maximize",46,40,"CaptionButton");
            Append(TitleActions,maximizeButton);UpdateMaximizeButton(WindowState);
            Append(TitleActions,IconBtn("close",Close,"Close",46,40,"CaptionCloseButton"));
            UpdateCaptureChrome();
        }
        LayoutActivitySlot(availableWidth??width);
        bool showTitleTools = page != "Setup";
        titleActivityStrip!.Visibility = Shown(showTitleTools);
        ShowTitleStatus();
        if(liveResourceLabel!=null)liveResourceLabel.Visibility=showTitleTools&&(availableWidth??width)>=1500&&LiveRecorderAllowed?Visibility.Visible:Visibility.Collapsed;
        if(compactTitleActions==compact)return;
        compactTitleActions=compact;
        captureLabel!.Visibility=saveClipLabel!.Visibility=compact?Visibility.Collapsed:Visibility.Visible;
        captureFill!.Visibility=compact?Visibility.Collapsed:Visibility.Hidden;
        UpdateRecordLabelVisibility();
        UpdateCaptureChrome();
        // A layout pass may be in progress: invalidate every affected measurement owner,
        // rather than relying on deferred child desired-size notifications.
        ((FrameworkElement)capturePill!.Child).InvalidateMeasure();capturePill.InvalidateMeasure();
        ((FrameworkElement)captureSave.Content).InvalidateMeasure();captureSave.InvalidateMeasure();TitleActions.InvalidateMeasure();
        // Keep the same automation name and button instance at every responsive tier.
    }
    private void ToggleMaximize(){if(WindowState==WindowState.Maximized)SystemCommands.RestoreWindow(this);else SystemCommands.MaximizeWindow(this);}
    private void UpdateChrome()
    {
        if(WindowState!=WindowState.Maximized||fullscreen!=null){Root.Margin=new Thickness(0);return;}
        var hwnd=new System.Windows.Interop.WindowInteropHelper(this).Handle;
        var mi=new MonitorInfo{Size=System.Runtime.InteropServices.Marshal.SizeOf<MonitorInfo>()};
        if(hwnd==IntPtr.Zero||!GetClientRect(hwnd,out var client)||!GetMonitorInfo(MonitorFromWindow(hwnd,2),ref mi))
        {Root.Margin=SystemParameters.WindowResizeBorderThickness;return;}
        var tl=new NativePoint{X=mi.Work.Left,Y=mi.Work.Top};var br=new NativePoint{X=mi.Work.Right,Y=mi.Work.Bottom};
        if(!ScreenToClient(hwnd,ref tl)||!ScreenToClient(hwnd,ref br))return;
        var dpi=VisualTreeHelper.GetDpi(this);
        Root.Margin=new Thickness(Math.Max(0,tl.X-client.Left)/dpi.DpiScaleX,Math.Max(0,tl.Y-client.Top)/dpi.DpiScaleY,
            Math.Max(0,client.Right-br.X)/dpi.DpiScaleX,Math.Max(0,client.Bottom-br.Y)/dpi.DpiScaleY);
    }
    private bool? railCompact;
    private double? railIndicatorTarget;
    private void BuildRail()
    {
        bool compact=width<=950;
        if(rails.Count==0)
        {
            void Add(Panel panel,string name,string icon)
            {
                var button=RailItem(name,icon,name=="Jobs"?()=>OpenJobsPageFrom(Keyboard.FocusedElement):()=>Navigate(name));
                panel.Children.Add(button);
                rails.Add(name,button);
            }
            Add(RailTop,"Clips","grid");
            Add(RailTop,"Player","play");
            Add(RailTop,"Editor","scissors");
            Add(RailTop,"Games","pad");
            Add(RailBottom,"Deleted","trash");
            Add(RailBottom,"Jobs","export");
            Add(RailBottom,"Settings","gear");
        }
        UpdateTrashRail();
        if(railCompact==compact)return;
        railCompact=compact;
        foreach(var button in RailTop.Children.OfType<Button>().Concat(RailBottom.Children.OfType<Button>()))
            SizeRailItem(button,compact);
        // Responsive tier changes are immediate; no focus or navigation identity is lost.
        SetRail(false);
    }
    private static void SizeRailItem(Button button,bool compact)
    {
        button.Width=compact?44:56;button.Height=compact?44:50;button.MinHeight=0;
        if(button.Content is StackPanel p&&p.Children.OfType<TextBlock>().FirstOrDefault() is {} label)
            label.Visibility=compact?Visibility.Collapsed:Visibility.Visible;
    }
    private Button RailItem(string n,string icon,Action action)
    {
        var b=Btn("",action,null,"RailButton",50,"Nav"+n);b.Width=56;b.Margin=new Thickness(0,0,0,2);b.Padding=new Thickness(0);
        var p=new StackPanel{HorizontalAlignment=HorizontalAlignment.Center,VerticalAlignment=VerticalAlignment.Center};
        var ic=Glyph(icon,20,n==page?"Fg1":"Fg3");ic.HorizontalAlignment=HorizontalAlignment.Center;
        p.Children.Add(n switch { "Jobs" => BuildJobsRailGlyph(ic), "Settings" => BuildSettingsRailGlyph(ic), _ => ic });
        var text=T(n,11,n==page?"Fg1":"Fg3");text.HorizontalAlignment=HorizontalAlignment.Center;text.Margin=new Thickness(0,3,0,0);p.Children.Add(text);
        b.Content=p;b.ToolTip=n;Auto(b,"Nav"+n,n);
        // The first-run tour can be inserted after the initial layout.
        if(railCompact is bool compact)SizeRailItem(b,compact);
        return b;
    }
    private TextBlock? settingsAudioWarning;
    private VIcon? settingsRailGlyph;

    private Grid BuildSettingsRailGlyph(VIcon glyph)
    {
        settingsRailGlyph = glyph;
        var grid = new Grid { Width = 36, Height = 20, IsHitTestVisible = false };
        grid.Children.Add(glyph);
        var mark = T("!", 14, "Warn", true);
        mark.HorizontalAlignment = HorizontalAlignment.Right;
        mark.VerticalAlignment = VerticalAlignment.Top;
        mark.Margin = new Thickness(0, -4, 0, 0);
        mark.IsHitTestVisible = false;
        mark.Visibility = Visibility.Collapsed;
        AutomationProperties.SetAutomationId(mark, "SettingsAudioWarning");
        grid.Children.Add(mark);
        settingsAudioWarning = mark;
        return grid;
    }

    private bool settingsAudioAttention;
    private string? settingsUpdateVersion;

    private void ShowSettingsAudioWarning(bool warn)
    {
        if (settingsAudioAttention == warn) return;
        settingsAudioAttention = warn;
        RefreshSettingsRailMark();
    }

    /// <summary>Marks Settings and its General category while an update is available; null clears both.</summary>
    private void ShowSettingsUpdate(string? version)
    {
        if (settingsUpdateVersion == version) return;
        settingsUpdateVersion = version;
        RefreshSettingsRailMark();
        if (OtherWorkspace.Content is NativeSettingsView view) view.ShowUpdateAttention(version);
    }

    private void RefreshSettingsRailMark()
    {
        if (settingsAudioWarning == null) return;
        var attention = SettingsAttention();
        settingsAudioWarning.Visibility = attention.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        var button = rails["Settings"];
        button.ToolTip = attention.Length > 0 ? "Settings — " + attention : "Settings";
        AutomationProperties.SetItemStatus(button, SettingsRailStatus());
    }

    private string SettingsAttention() => string.Join(", ", new[]
    {
        settingsAudioAttention ? "Audio needs attention" : null,
        settingsUpdateVersion is { } version ? $"Update {version} available" : null,
    }.OfType<string>());

    private string SettingsRailStatus()
    {
        var attention = SettingsAttention();
        var current = RailPage == "Settings" ? "Current workspace" : "";
        return current.Length > 0 && attention.Length > 0 ? current + ", " + attention : current + attention;
    }

    private void UpdateTrashRail()
    {
        if(rails.TryGetValue("Deleted",out var deleted))
            deleted.Visibility=AppSettings.Current.TrashRetentionDays==0?Visibility.Collapsed:Visibility.Visible;
    }
    private void SetRail(bool animate)
    {
        UpdateRailSelection(animate);
        if(page!="Clips")EndMediaTour();
        else OfferMediaTour();
    }
    private void UpdateRailSelection(bool animate)
    {
        UpdateTrashRail();
        if (settingsRailGlyph != null) Res(settingsRailGlyph, VIcon.InkProperty, RailPage == "Settings" ? "Fg1" : "Fg3");
        if (railJobGlyph != null) Res(railJobGlyph, VIcon.InkProperty, JobsPageOpen ? "Fg1" : "Fg3");
        foreach(var (n,b) in rails)
        {
            bool current=n==RailPage;
            AutomationProperties.SetItemStatus(b,n=="Settings"?SettingsRailStatus():current?"Current workspace":"");
            if(current)Res(b,Control.BackgroundProperty,"Raised");else b.ClearValue(Control.BackgroundProperty);
            if(b.Content is StackPanel p)foreach(var child in p.Children)
            {
                if(child is VIcon i)Res(i,VIcon.InkProperty,current?"Fg1":"Fg3");
                if(child is TextBlock t)Res(t,TextBlock.ForegroundProperty,current?"Fg1":"Fg3");
            }
        }
        AlignRailIndicator(animate);
        UpdateLiveStatusSurface(); // Jobs opens and closes over Clips without a viewport change.
    }
    private void AlignRailIndicator(bool animate)
    {
        var tr=(TranslateTransform)RailIndicator.RenderTransform;
        if(!rails.TryGetValue(RailPage,out var active))
        {
            RailIndicator.Visibility=Visibility.Collapsed;
            tr.BeginAnimation(TranslateTransform.YProperty,null);railIndicatorTarget=null;
            return;
        }
        RailIndicator.Visibility=Visibility.Visible;
        // Both rail groups can move at fractional DPI. The lower group also tracks window height.
        if(active.ActualHeight<=0||RailIndicator.ActualHeight<=0)return;
        var center=active.TranslatePoint(new Point(0,active.ActualHeight/2),Rail);
        double old=tr.Y,end=center.Y-VisualTreeHelper.GetOffset(RailIndicator).Y-RailIndicator.ActualHeight/2;
        if(!double.IsFinite(end))return;
        if(railIndicatorTarget==end&&animate&&!LayoutMotion.ReducedMotion)return;
        bool hadTarget=railIndicatorTarget.HasValue;railIndicatorTarget=end;
        tr.BeginAnimation(TranslateTransform.YProperty,null);tr.Y=end;
        if(animate&&IsLoaded&&hadTarget&&!LayoutMotion.ReducedMotion&&Math.Abs(old-end)>.1)
            tr.BeginAnimation(TranslateTransform.YProperty,new DoubleAnimation(old,end,TimeSpan.FromMilliseconds(150)){EasingFunction=new CubicEase{EasingMode=EasingMode.EaseOut},FillBehavior=FillBehavior.Stop});
    }
    private async void Navigate(string target)
    {
        if(!CanNavigateWorkspace(target))return;
        CloseGalleryMenu();
        if(JobsPageOpen){if(target=="Jobs"){FocusJobsPage();return;}if(!DismissJobsPage())return;}
        if(target=="Deleted"){if(page!="Recently Deleted")await ShowNativeWorkspaceAsync("Recently Deleted");return;}
        if(target==page&&target is "Clips" or "Settings" or "Games" or "Jobs" or "Keys")return;
        if(target is "Settings" or "Games" or "Jobs" or "Keys"){await ShowNativeWorkspaceAsync(target);return;}
        if(target=="Clips"){if((page is "Player" or "Editor")&&!await LeaveMediaAsync(rememberEditor:true))return;await ReturnToLibraryAsync();return;}
        if(activeClip!=null){await ChangeModeAsync(target=="Editor"?EditorEntryMode:"Watch");return;}
        if(target=="Editor"&&editorReturn is {} resume)
        {
            await OpenClipAsync(clips.FirstOrDefault(c=>c.Id==resume.Clip.Id)??resume.Clip,resume.Mode??AppSettings.Current.NativeDefaultEditorMode,resume);return;
        }
        if(clips.FirstOrDefault() is { } first)await OpenClipAsync(first,target=="Editor"?AppSettings.Current.NativeDefaultEditorMode:"Watch");
        else if(target=="Editor")
        {
            if(page!="Editor")await ChangeNativeWorkspaceAsync("Editor");
        }
        else ShowNavigationToast(GuideText.Get("player.empty"));
    }
    private void SetScale(double s){interfaceScale=s;Root.LayoutTransform=s==1?Transform.Identity:new ScaleTransform(s,s);ApplyViewport();}
    private void ApplyViewport(bool resizeEvent=false)
    {
        if(closed||WindowState==WindowState.Minimized)return;UpdateChrome();
        double nextWidth=Math.Max(1,(ActualWidth>0?ActualWidth:Width)-Root.Margin.Left-Root.Margin.Right)/interfaceScale;
        double nextHeight=Math.Max(1,(ActualHeight>0?ActualHeight:Height)-Root.Margin.Top-Root.Margin.Bottom)/interfaceScale;
        var dpi=VisualTreeHelper.GetDpi(this);
        var next=(Width:nextWidth,Height:nextHeight,DpiX:dpi.DpiScaleX,DpiY:dpi.DpiScaleY,State:WindowState,Page:page,Drawer:drawer,Dense:dense,Scale:interfaceScale,Fullscreen:fullscreen!=null);
        if(resizeEvent&&appliedViewport is {} previous&&
            Math.Abs(previous.Width-next.Width)<.5&&Math.Abs(previous.Height-next.Height)<.5&&
            previous.DpiX==next.DpiX&&previous.DpiY==next.DpiY&&previous.State==next.State&&previous.Page==next.Page&&
            previous.Drawer==next.Drawer&&previous.Dense==next.Dense&&previous.Scale==next.Scale&&previous.Fullscreen==next.Fullscreen)return;
        var priorViewport=appliedViewport;
        appliedViewport=next;viewportApplications++;
        Log.Event(DiagnosticCategory.Library,"Native viewport apply");width=nextWidth;height=nextHeight;
        Rail.Visibility = page == "Setup" ? Visibility.Collapsed : Visibility.Visible;
        RailColumn.Width=new GridLength(fullscreen!=null||page=="Setup"?0:width<=950?56:68);
        BuildTitleActions(width);
        bool sidebarWasVisible=Sidebar.Visibility==Visibility.Visible;
        bool sidebarHadFocus=Sidebar.IsKeyboardFocusWithin;
        SidebarColumn.Width=new GridLength(page=="Clips"&&(width>1100||drawer)?(dense?228:248):0);
        Sidebar.Visibility=SidebarColumn.Width.Value>0?Visibility.Visible:Visibility.Collapsed;
        if(sidebarWasVisible!=(Sidebar.Visibility==Visibility.Visible))
            NativeShellEntrance.Apply(Sidebar,false); // Commit drawer geometry without an entrance shift.
        if(Sidebar.Visibility!=Visibility.Visible&&sidebarHadFocus&&IsGallery&&galleryDrawer is {IsVisible:true})
            galleryDrawer.Focus();
        UpdateLiveStatusSurface();
        if(!resizeEvent)SearchLane.Visibility=IsGallery?Visibility.Visible:Visibility.Collapsed;
        TitleBar.InvalidateMeasure();UpdateCaptionHeight();
        UpdateDateRail();GalleryHeader.Margin=new Thickness(dense?14:20,0,16,0);
        // Gallery owns the variable-height row only while it is active. Keep
        // the native media/fullscreen and other workspace row contracts intact.
        if(fullscreen==null)
        {
            Workspace.RowDefinitions[0].Height=IsGallery?GridLength.Auto:new GridLength(52);
            GalleryHeader.Visibility=IsGallery?Visibility.Visible:Visibility.Collapsed;
            UpdateTransferVisibility();
        }
        // The destination, not discovery teardown, owns workspace geometry.
        if(page is "Player" or "Editor"){Grid.SetRow(OtherWorkspace,1);Grid.SetRowSpan(OtherWorkspace,1);}
        GalleryHeader.InvalidateMeasure();
        BuildRail();
        if(IsGallery)
        {
            bool refreshHeader=!resizeEvent||priorViewport is not {} p||p.Page!=page||p.Dense!=dense||p.Drawer!=drawer||
                (p.Width>950)!=(width>950)||(p.Width>1100)!=(width>1100);
            if(refreshHeader)BuildHeader();
            var (columns,cardWidth)=CurrentGalleryDimensions();
            var oldRow=GalleryList.ItemsSource is IEnumerable<NativeGalleryRow> oldRows?oldRows.FirstOrDefault():null;
            if(!resizeEvent||oldRow==null||oldRow.Columns!=columns||Math.Abs(oldRow.Width-cardWidth)>.1||
                priorViewport is not {} before||before.Dense!=dense||before.DpiX!=next.DpiX||before.DpiY!=next.DpiY||before.Scale!=interfaceScale)
            {
                var anchor=resizeEvent?CaptureGalleryAnchor():null;BuildRowsCore(false,true);RestoreGalleryAnchor(anchor);
            }
        }
        else{if(watch!=null&&activeClip!=null){watch.SetTier(TierFor());edit?.SetTier(TierFor());BuildMediaHeader();}UpdateMediaLayout();}
        // The media surface owns its own geometry and transitions. Do not fade or
        // translate the media workspace, even during a resize or rapid reversal.
        // Keep every destination fixed. The rail indicator carries navigation motion.
        if(galleryDrawer!=null)
        {
            AutomationProperties.SetItemStatus(galleryDrawer,drawer&&width<=1100?"Expanded":"Collapsed");
            AutomationProperties.SetName(galleryDrawer,drawer&&width<=1100?"Hide library sidebar":"Show library sidebar");
            galleryDrawer.ToolTip=AutomationProperties.GetName(galleryDrawer);
        }
    }
    private void UpdateWorkspaceClip(object sender, SizeChangedEventArgs args)
    {
        // A Border clips to its rectangle, so opaque pages could cover the rounded stroke.
        var grid = (Grid)sender;
        var corner = ContentPanel.CornerRadius.TopLeft;
        grid.Clip = corner > 0 ? new RectangleGeometry(
            new Rect(0, 0, grid.ActualWidth + corner, grid.ActualHeight + corner), corner, corner) : null;
    }

    private void SetTheme(string name)
    {
        if(name=="Custom" && Muninn.Themes.ThemeResources.ResolveSavedTheme(AppSettings.Current) is (Muninn.Themes.ThemeChoice.Custom, { } document))
        {
            theme=name;
            foreach(var (key,brush) in NativeThemePreferences.BrushesFor(document,SystemParameters.HighContrast))Resources[key]=brush;
            if(System.Windows.Application.Current is App customApp)customApp.Themes.Apply(customApp,AppSettings.Current);
            BuildRail();return;
        }
        if(name=="Slate")
        {
            theme=name;
            var slate=new Muninn.Themes.ThemeDocument("Slate",Muninn.Themes.ThemePalette.Get(Muninn.Themes.ThemeChoice.Slate));
            foreach(var (key,brush) in NativeThemePreferences.BrushesFor(slate,SystemParameters.HighContrast))Resources[key]=brush;
            if(System.Windows.Application.Current is App slateApp)slateApp.Themes.Apply(slateApp,AppSettings.Current);
            BuildRail();return;
        }
        if(name is "Amoled" or "Broadcast")name="Onyx";
        if(name=="Custom")name="Dark";
        theme=name;
        foreach(var key in new[]{"Accent","AccentHover","AccentPressed","AccentLine","AccentTint","OnAccent"})Resources.Remove(key);
        if(System.Windows.Application.Current is App app)app.Themes.Apply(app,AppSettings.Current);
        string[] keys=["Frame","Side","Panel","Raised","Raised2","Press","Sunken","Line","Line2","Fg1","Fg2","Fg3","AccentFg","Ok","Warn","Err","Skel","Viewer"];
        string[] values=name switch{
            "Light"=>["#e9e9ec","#f2f2f4","#ffffff","#f3f3f5","#eaeaee","#e0e0e6","#f6f6f8","#12000000","#21000000","#18181b","#46464e","#62626b","#6223d0","#0b7d55","#8f5400","#c4262e","#ececf0","#08080a"],
            "Onyx"=>["#000000","#08080a","#000000","#18181b","#1f1f23","#26262b","#0a0a0c","#0fffffff","#1cffffff","#f1f1f3","#b6b6bd","#91919a","#b9a0ff","#3ecf8e","#f0b44c","#ff6b6b","#1a1a1d","#08080a"],
            _=>["#0e0e10","#131315","#19191c","#212125","#28282d","#303036","#141416","#0fffffff","#1cffffff","#ededef","#b4b4bb","#8f8f98","#b9a0ff","#3ecf8e","#f0b44c","#ff6b6b","#232327","#08080a"]};
        for(int i=0;i<keys.Length;i++)Resources[keys[i]]=B(values[i]);
        Resources["WorkspaceSharedPaint"] = Brushes.Transparent;
        Resources["WorkspaceCanvas"] = Resources["Panel"];
        Resources["WorkspaceSidebar"] = Resources["WorkspaceDrawer"] = Resources["Side"];
        Resources["DialogScrim"]=B(name switch{"Light"=>"#5214141e","Onyx"=>"#b3000000",_=>"#99050508"});BuildRail();
    }
    private async Task ReloadLibraryAsync(string[]? scopes=null,bool background=false,LibraryPageService.GalleryRetry? retry=null)
    {
        if(closed||!IsGallery||libraryMutation||session.MutationActive||diskRefresh is {IsCompleted:false})return;
        var task=session.RefreshFromDiskAsync(background&&galleryDrain!=null?galleryDrain.Token:lifetime.Token,scopes,retry);diskRefresh=task;
        try {await RefreshAsync(true,preserveScroll:true,background:background);}
        finally
        {
            try{await task;}catch(OperationCanceledException){}catch(Exception ex){Log.Failure(DiagnosticCategory.Library,"Explicit library reconciliation failed",ex);}
            if(ReferenceEquals(diskRefresh,task))diskRefresh=null;
        }
    }
    private bool HasOlderGalleryClips => galleryWindow!=null&&galleryWindow.Scanned<total;

    private void QueueGalleryContinuation()
    {
        if(galleryAppendScheduled||galleryAppendFailed||galleryAppending||loading||backgroundGalleryRefresh||
            closed||!IsGallery||!GalleryList.IsVisible||libraryMutation||session.MutationActive||!HasOlderGalleryClips||
            galleryZoomPending||error.Length!=0)return;
        var scroll=GalleryScroll();
        if(scroll==null||scroll.ViewportHeight<=0||scroll.ScrollableHeight-scroll.VerticalOffset>Math.Max(240,scroll.ViewportHeight))return;
        galleryAppendScheduled=true;
        _=Dispatcher.InvokeAsync(async ()=>{
            galleryAppendScheduled=false;
            if(!galleryAppendFailed)await LoadMoreGalleryAsync();
        },DispatcherPriority.Background);
    }

    private async Task LoadMoreGalleryAsync(int? dateStart=null)
    {
        if(closed||!IsGallery||!GalleryList.IsVisible||loading||backgroundGalleryRefresh||galleryAppending||
            libraryMutation||session.MutationActive||galleryZoomPending||!HasOlderGalleryClips)return;
        galleryAppendFailed=false;
        offset=dateStart??(int)Math.Min((long)total-1,(long)offset+LibraryPageQuery.MaxLimit);
        galleryAppending=true;
        try{await RefreshGalleryWindowAsync(false,preserveScroll:true,background:true,append:true);}
        finally
        {
            galleryAppending=false;
            ResumePendingDateJump();
            if(!closed&&IsGallery){BuildHeader();QueueGalleryContinuation();}
        }
    }

    internal Task RefreshAsync(bool refreshSummary,bool preserveScroll=false,bool background=false)=>
        RefreshGalleryWindowAsync(refreshSummary,preserveScroll,background,false);

    private async Task RefreshGalleryWindowAsync(bool refreshSummary,bool preserveScroll,bool background,bool append)
    {
        if(closed||!IsGallery)return;
        if(!append)galleryAppendFailed=false;
        var originalSummary=summary;
        var originalWindow=galleryWindow;
        var generation=++queryGeneration;queryLifetime?.Cancel();
        int watcher=watcherGeneration;
        using var ct=CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);queryLifetime=ct;
        if(!background)StopGalleryHover();
        double? priorScroll=preserveScroll&&!background?GalleryScroll()?.VerticalOffset:null;
        backgroundGalleryRefresh=background;loading=!background;error="";
        if(!background)
        {
            if(GalleryList.ItemsSource==null){gallerySkeletonVisible=true;BuildRows(true);}
            else if(!gallerySkeletonVisible)_=RevealGalleryLoadingAsync(generation,ct.Token);
        }
        if(background||gallerySkeletonVisible)BuildHeader();
        try
        {
            var refresh=diskRefresh;if(refresh!=null)await refresh.WaitAsync(ct.Token);
            var newSummary=refreshSummary||refresh!=null||!summary.Available?await session.SummaryAsync(ct.Token):summary;
            var tagFilters=CaptureGalleryTagFilters();
            int requested=(int)Math.Min(int.MaxValue,(long)offset+LibraryPageQuery.MaxLimit);
            var result=await session.GalleryWindowAsync(requested,Search.Text,newest,favoritesOnly||filter=="favorites",
                filter=="favorites"?"all":filter,filterValue,tagFilters.Tags,tagFilters.MatchAll,
                append?galleryWindow:null,ct.Token);
            if(closed||generation!=queryGeneration)return;
            if(append&&galleryWindow!=null&&!ReferenceEquals(galleryWindow.Snapshot,result.Snapshot))
                newSummary=await session.SummaryAsync(ct.Token);
            if(closed||generation!=queryGeneration)return;
            galleryWindow=result;
            offset=Math.Max(0,result.Scanned-LibraryPageQuery.MaxLimit);
            summary=newSummary;total=result.Total;
            // Catalog identity survives verified remux/restore, while media
            // capability IDs remain bound to the current verified file stamp.
            if(selection.Count!=0)
            {
                var selectedIndexIds=clips.Where(c=>selection.Contains(c.Id)).Select(c=>c.IndexId).OfType<Guid>().ToHashSet();
                selection.IntersectWith(result.Items.Select(c=>c.Id));
                foreach(var clip in result.Items)if(clip.IndexId is Guid id&&selectedIndexIds.Contains(id))selection.Add(clip.Id);
            }
            clips=result.Items;
            ObserveNewBadges();QueueGameStatistics();
            if(watcher==watcherGeneration)galleryRetry=session.Library.PendingGalleryRetry;
        }
        catch(OperationCanceledException)when(ct.IsCancellationRequested){return;}
        catch(Exception ex)
        {
            if(generation!=queryGeneration||closed)return;
            if(watcher==watcherGeneration)
                galleryRetry=ex is LibraryPageService.IncompleteScanException?session.Library.PendingGalleryRetry:null;
            Log.Failure(DiagnosticCategory.Library,"Native library read failed",ex);
            if(append&&galleryWindow!=null&&CurrentGalleryScope(galleryWindow))
            {
                offset=Math.Max(0,galleryWindow.Scanned-LibraryPageQuery.MaxLimit);
                galleryAppendFailed=true; // Keep the already visible clips; explicit retry remains available.
            }
            else if(ex is LibraryPageService.IncompleteScanException&&galleryWindow!=null&&CurrentGalleryScope(galleryWindow)&&clips.Length>0)
                Notify("Indexing incomplete. Showing the last verified clips.");
            else{galleryWindow=null;clips=[];total=0;error="Library unavailable. Refresh to retry.";if(Environment.GetCommandLineArgs().Contains("--native-preview-test"))error=ex.ToString();}
        }
        finally
        {
            if(ReferenceEquals(queryLifetime,ct))queryLifetime=null;
            if(generation==queryGeneration&&!closed)
            {
                bool replacedBySkeleton=gallerySkeletonVisible;
                loading=false;gallerySkeletonVisible=false;backgroundGalleryRefresh=false;
                // A pure continuation changes the loaded prefix, not any
                // sidebar facets or filter state. Keep existing artwork hosts,
                // focus and sidebar scroll rather than recreating every game.
                if(!append||!ReferenceEquals(summary,originalSummary)||
                    originalWindow==null||galleryWindow==null||
                    !originalWindow.Matches(galleryWindow.Snapshot,galleryWindow.Query,galleryWindow.Roots))
                    BuildSidebar();
                BuildHeader();BuildRowsCore(!preserveScroll,true);
                // A background refresh keeps the user's current scroll, not
                // the offset captured before an asynchronous query. A foreground
                // skeleton, however, may already have discarded that position.
                if(replacedBySkeleton&&priorScroll is double old&&error.Length==0)
                    GalleryScroll()?.ScrollToVerticalOffset(old);
                if(error.Length==0){QueueOverlapContext();QueueGalleryContinuation();}
                if(watcher==watcherGeneration)ScheduleGalleryChanges();
            }
        }
    }
    private async Task RevealGalleryLoadingAsync(int generation,CancellationToken token)
    {
        try{await Task.Delay(200,token);}
        catch(OperationCanceledException){return;}
        if(token.IsCancellationRequested||closed||!IsGallery||!loading||gallerySkeletonVisible||generation!=queryGeneration)return;
        // Keep the interactive row mounted while a keyboard user waits for the query.
        if(clips.Length!=0||FocusedGalleryAction()!=null){BuildHeader();return;}
        gallerySkeletonVisible=true;BuildHeader();BuildRows(true);
    }
    private async void SelectFilter(string f,string v,string label){filter=f;filterValue=v;filterLabel=label;offset=0;selection.Clear();if(width<=1100){drawer=false;ApplyViewport();}await RefreshAsync(false);}
    private void BuildSidebar()
    {
        SideHeader.Children.Clear();var refresh=IconBtn("refresh",async()=>await ReloadLibraryAsync(),"Refresh library",26,26);refresh.IsEnabled=!loading&&!libraryMutation&&!session.MutationActive;DockPanel.SetDock(refresh,Dock.Right);SideHeader.Children.Add(refresh);SideHeader.Children.Add(T("Library",14,"Fg1",true));
        var focused=SideItems.IsKeyboardFocusWithin?Keyboard.FocusedElement as FrameworkElement:null;
        string? focusId=focused==null?null:AutomationProperties.GetAutomationId(focused);
        double priorScroll=SideScroll.VerticalOffset;
        SideItems.Children.Clear();sidebarFavoriteCount=null;
        Panel items=SideItems;
        var parentsWithChildren=summary.NativeDiskFolders.Select(f=>f.ParentId).OfType<string>().ToHashSet(StringComparer.Ordinal);
        void Item(string key,string value,string label,string icon,int n,int indent=0,bool unseen=false,string? breadcrumb=null,NativeDiskFacet? disk=null,NativeGameFacet? game=null)
        {
            bool active=filter==key&&filterValue==value;
            var b=Btn("",()=>SelectFilter(key,value,breadcrumb??label),null,"SidebarButton",dense?28:32,"Filter"+key+(value.Length>0?value:""));b.HorizontalContentAlignment=HorizontalAlignment.Stretch;b.Padding=new Thickness(10+indent,0,8,0);
            if(disk!=null)b.ToolTip=disk.Directory;
            else if(breadcrumb!=null)b.ToolTip=breadcrumb;
            var g=new Grid();g.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(18)});g.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(1,GridUnitType.Star)});g.ColumnDefinitions.Add(new ColumnDefinition{Width=GridLength.Auto});
            if(disk!=null)g.Children.Add(FolderArtwork(disk,icon));
            else if(game!=null)g.Children.Add(GameFolderArtwork(new(game.GameId,game.Name,game.Count),icon));
            else g.Children.Add(Glyph(icon,16,active?"Fg1":"Fg3"));
            var viewport=new SidebarMarquee(label,active){Margin=new Thickness(10,0,5,0)};
            Grid.SetColumn(viewport,1);g.Children.Add(viewport);
            b.MouseEnter+=(_,_)=>{if(!LayoutMotion.ReducedMotion)viewport.Start();};
            b.MouseLeave+=(_,_)=>viewport.Stop();
            var count=T(n.ToString("N0"),12,"Fg3");if(key=="favorites")sidebarFavoriteCount=count;
            var trailing=H();if(unseen){var dot=new System.Windows.Shapes.Ellipse{Width=6,Height=6,VerticalAlignment=VerticalAlignment.Center,Margin=new Thickness(0,0,6,0)};Res(dot,System.Windows.Shapes.Shape.FillProperty,"Accent");trailing.Children.Add(dot);}trailing.Children.Add(count);
            if(disk!=null&&parentsWithChildren.Contains(disk.Id))
            {
                var indicator=Glyph("folder",12,"Fg3");indicator.ToolTip="Contains subfolders";indicator.Margin=new Thickness(0,0,5,0);
                trailing.Children.Insert(0,indicator);
            }
            Grid.SetColumn(trailing,2);g.Children.Add(trailing);b.Content=g;Auto(b,"Filter"+key+value,label);if(active)Res(b,Control.BackgroundProperty,"Raised2");AutomationProperties.SetItemStatus(b,(active?"Current Library filter. ":"")+(unseen?"New clips":""));items.Children.Add(b);
        }
        void Section(string name,Action populate)
        {
            var group=new NativeShellSection(name,expanded[name],value=>expanded[name]=value);
            SideItems.Children.Add(group);
            items=group.Items;
            populate();
            items=SideItems;
        }
        Item("all","","All clips","grid",summary.Total);Item("favorites","","Favorites","star",summary.Favorites);Item("combined","","Combined","layers",summary.Combined);
        Section("Games",()=>{
            items.Children.Add(Btn(BetaLibraryPresentation.GameSortLabels[gameSidebarSort],()=>{gameSidebarSort=(gameSidebarSort+1)%BetaLibraryPresentation.GameSortLabels.Length;BuildSidebar();},"sort","SidebarButton",28,"SortLibraryGames"));
            if(summary.NativeDiskDiscoveryLimited||summary.NativeDiskDiscoveryUnavailable)
            {
                var notice=T("Some folders could not be listed.",11,"Fg2");
                notice.TextWrapping=TextWrapping.Wrap;
                notice.ToolTip="Indexed clips remain available. "+
                    (summary.NativeDiskDiscoveryLimited?"The additional folder scan reached its safety limit. ":"")+
                    (summary.NativeDiskDiscoveryUnavailable?"Some locations were inaccessible. ":"")+
                    "Refresh the library to retry discovery.";
                Auto(notice,"FolderDiscoveryPartial","Additional folder discovery incomplete");
                items.Children.Add(notice);
            }
            bool physical=summary.NativeDiskFolders.Any(folder=>folder.Depth==1);
            foreach(var (folder,label,breadcrumb) in VisiblePhysicalGameFolders())
                Item("physical-folder",folder.Id,label,folder.Depth==1?"pad":"folder",folder.Count,
                    Math.Min(folder.Depth-1,5)*12,unseen:folder.NewIds.Any(id=>!seenThisWindow.Contains(id)),breadcrumb:breadcrumb,disk:folder);
            var unfiled=physical?summary.NativeUnfolderedGames:summary.NativeGames;
            if(physical&&unfiled.Length>0)items.Children.Add(T("Clips outside game folders",11,"Fg3"));
            foreach(var game in BetaLibraryPresentation.SortGames(unfiled,gameSidebarSort))
            {
                string key=game.GameId==null?(physical?"unfoldered-legacy":"game-legacy"):(physical?"unfoldered-game-id":"game-id"),value=game.GameId??game.Name;
                string label=GameOrganizationLabel(game,summary.NativeGames);
                Item(key,value,label,"pad",game.Count,unseen:game.NewIds.Any(id=>!seenThisWindow.Contains(id)),game:game);
                if(physical||!IsOrganizationGameOpen(game))continue;
                if(game.Folders.Length>0||game.RootCount!=game.Count)
                    Item(game.GameId==null?"legacy-root":"game-root",value,"Uncategorized","folder",game.RootCount,16);
                foreach(var folder in game.Folders)Item("folder",folder.Id,folder.Name,"folder",folder.Count,16);
                foreach(var tag in game.Tags)Item("tag-definition",tag.Id.ToString(System.Globalization.CultureInfo.InvariantCulture),"#"+tag.Name,"tag",tag.Count,16);
            }
            if(!physical&&summary.NativeGames.Length==0)
                foreach(var x in summary.Games)Item("game",x.Name,x.Name,GalleryIdentityGlyph(x.Name,null,"pad"),x.Count);
            // Preserve navigation to scoped metadata folders/tags when an
            // exact game was opened from Games & Apps or a clip's menu.
            if(physical&&CurrentOrganizationGame() is {} scoped&&filter is not ("unfoldered-game-id" or "unfoldered-legacy"))
            {
                if(scoped.Folders.Length>0||scoped.Tags.Length>0)items.Children.Add(T("Library labels · "+scoped.Name,11,"Fg3"));
                if(scoped.Folders.Length>0||scoped.RootCount!=scoped.Count)
                    Item(scoped.GameId==null?"legacy-root":"game-root",scoped.GameId??scoped.Name,"Uncategorized","folder",scoped.RootCount,16);
                foreach(var folder in scoped.Folders)Item("folder",folder.Id,folder.Name,"folder",folder.Count,16);
                foreach(var tag in scoped.Tags)Item("tag-definition",tag.Id.ToString(System.Globalization.CultureInfo.InvariantCulture),"#"+tag.Name,"tag",tag.Count,16);
            }
        });
        Section("Collections",()=>{
            items.Children.Add(Btn("Manage collections",async()=>await ManageReferenceCollectionsAsync(),"plus","SidebarButton",28,"ManageReferenceCollections"));
            foreach(var x in summary.ReferenceCollections)Item("reference",x.Id,x.Name,"folder",x.Count);
        });
        Section("Folders",()=>{
            items.Children.Add(Btn("Manage game folders",async()=>await ManageCollectionsAsync(),"plus","SidebarButton",28,"ManageCollections"));
            foreach(var x in summary.NativeGlobalFolders)Item("folder",x.Id,x.Name,"folder",x.Count);
            // Preserve direct source-root navigation without duplicating
            // the game subtree already shown under Games.
            var sources=summary.NativeDiskFolders.Where(f=>f.Depth==0).OrderBy(f=>f.Name,StringComparer.OrdinalIgnoreCase).ToArray();
            if(sources.Length>0)items.Children.Add(T("Library sources",11,"Fg3"));
            foreach(var source in sources)
                Item("disk-folder",source.Id,source.Name,"folder",source.Count,breadcrumb:source.Name);
        });
        AddMarkAllSeenAction();
        SideItems.Children.Add(Btn("Projects",async()=>await ManageProjectsAsync(),"layers","SidebarButton",32,"OpenProjects"));
        if(AppSettings.Current.TrashRetentionDays!=0)SideItems.Children.Add(Btn("Undo last deletion",async()=>await UndoTrashAsync(),"undo","SidebarButton",28,"UndoLastTrash"));
        Section("Tags",()=>{
            items.Children.Add(Btn("Manage tags",async()=>await BulkTagsAsync(),"plus","SidebarButton",28,"ManageTags"));
            foreach(var x in summary.NativeTags.Where(t=>t.GameId==null))
                Item("tag-definition",x.Id.ToString(System.Globalization.CultureInfo.InvariantCulture),"#"+x.Name,"tag",x.Count);
            // Name-only legacy metadata has no definition identity; retain its
            // name filter rather than making historical tags unreachable.
            foreach(var x in summary.Tags.Where(t=>!summary.NativeTags.Any(d=>string.Equals(d.Name,t.Name,StringComparison.OrdinalIgnoreCase))))
                Item("tag",x.Name,"#"+x.Name,"tag",x.Count);
        });
        // Deleted is a dedicated rail workspace, not a sidebar filter.
        // Keep the existing viewport across data refresh; WPF clamps if the list shrinks.
        SideScroll.ScrollToVerticalOffset(priorScroll);
        // Actual data refresh may replace groups, but never steal unrelated focus.
        if(!string.IsNullOrEmpty(focusId)&&IsLoaded&&IsGallery)
        {
            IEnumerable<FrameworkElement> Elements(Panel panel)
            {
                foreach(var element in panel.Children.OfType<FrameworkElement>())
                {
                    yield return element;
                    if(element is NativeShellSection section)
                    {
                        yield return section.Header;
                        if(section.Expanded)foreach(var item in Elements(section.Items))yield return item;
                    }
                }
            }
            var replacement=Elements(SideItems).FirstOrDefault(e=>AutomationProperties.GetAutomationId(e)==focusId);
            if(replacement is {IsEnabled:true,Focusable:true})replacement.Focus();
        }
        SideFoot.Children.Clear();PresentGameStatistics(SideFoot);AddStorageFooter();if(!LiveRecorderAllowed)SideFoot.Children.Add(T("Isolated native qualification",12,"Fg3"));
    }
    // Gallery chrome is persistent. Refreshes, empty results and viewport changes update state,
    // not controls. Keep pagination/cancel slots mounted even when they are hidden.
    private Button? galleryDrawer, galleryImport, galleryOpen, galleryOverlap, galleryScreenshots, galleryFavorite, gallerySort, gallerySelect, galleryNext;
    private TextBlock? galleryTitle, galleryCount;
    private readonly Dictionary<string,Button> gallerySizes=new(StringComparer.Ordinal);
    private Border? gallerySizeSelector;
    private UIElement[]? galleryHeadingChildren,galleryActionChildren;
    private static void RestoreGalleryChildren(Panel panel,UIElement[] children)
    {
        if(panel.Children.Cast<UIElement>().SequenceEqual(children))return;
        // Workspace headings may temporarily replace these controls. Remove
        // only foreign children; reuse original instances, handlers and state.
        for(int i=panel.Children.Count-1;i>=0;i--)
            if(!children.Contains(panel.Children[i]))panel.Children.RemoveAt(i);
        for(int i=0;i<children.Length;i++)
        {
            if(i<panel.Children.Count&&ReferenceEquals(panel.Children[i],children[i]))continue;
            int existing=panel.Children.IndexOf(children[i]);
            if(existing>=0)panel.Children.RemoveAt(existing);
            panel.Children.Insert(i,children[i]);
        }
    }
    private static string GalleryClipCount(int count)=>count==1?"1 clip":$"{count:N0} clips";
    private void BuildHeader()
    {
        if(!IsGallery)return;
        if(galleryImport==null)
        {
            galleryDrawer=IconBtn("menu",()=>{drawer=!drawer;ApplyViewport();},"Show library",30,30);
            Append(Heading,galleryDrawer);
            galleryTitle=T("",20,"Fg1",true);Auto(galleryTitle,"GalleryTitle","Library title");Append(Heading,galleryTitle,5);
            galleryCount=T("",12,"Fg3");Auto(galleryCount,"GalleryCount","Clip count");Append(Heading,galleryCount,8);
            galleryImport=Btn("Import",async()=>await ImportAsync(),"plus","TextActionButton",28,"ImportClip");Append(GalleryActions,galleryImport);
            galleryOpen=Btn("Open file",async()=>await OpenFileAsync(),"folder","TextActionButton",28,"OpenStandaloneFile");Append(GalleryActions,galleryOpen,4);
            galleryRemux=Btn("Remux to MP4",async()=>await RemuxClipsAsync(),"refresh","StandardButton",28,"RemuxClips");Append(GalleryActions,galleryRemux,4);
            AddMarkAllSeenAction();Append(GalleryActions,markAllSeenButton!,4);
            galleryOverlap=Btn("Find overlapping clips",async()=>await FindOverlapsAsync(null),"layers","StandardButton",28,"FindLibraryOverlaps");Append(GalleryActions,galleryOverlap,4);
            galleryFavorite=Btn("Favorites",async()=>{favoritesOnly=!favoritesOnly;offset=0;await RefreshAsync(false);},"star","SmallTextActionButton",26,"FavoritesOnly");Append(GalleryActions,galleryFavorite,4);
            gallerySort=Btn("Newest",async()=>{newest=!newest;offset=0;await RefreshAsync(false);},"sort","SmallTextActionButton",26,"Sort");Append(GalleryActions,gallerySort,4);
            var seg=Surface("Sunken",8);seg.Padding=new Thickness(2);var h=H();
            foreach(var n in new[]{"S","M","L"})
            {
                var b=Btn(n,()=>SetGallerySize(n),null,"SmallGhostButton",26,"Size"+n);
                b.Width=28;b.Padding=new Thickness(0);b.ToolTip="Gallery size "+n;
                gallerySizes.Add(n,b);Append(h,b,n=="S"?0:2);
            }
            seg.Child=h;gallerySizeSelector=seg;Append(GalleryActions,seg,5);
            gallerySelect=Btn("Select",()=>{selectMode=!selectMode;if(!selectMode)selection.Clear();UpdateGallerySelection();},"select","SmallTextActionButton",26,"SelectMode");Append(GalleryActions,gallerySelect,7);
            galleryNext=Btn("Retry loading",async()=>await LoadMoreGalleryAsync(),null,"SmallTextActionButton",26,"LoadMoreGallery");Append(GalleryActions,galleryNext,4);
            Append(GalleryActions,CreateGalleryTagFilterButton(),4);
            galleryScreenshots=Btn("Screenshots and shares",async()=>await ShowScreenshotsAsync(),"share","StandardButton",28,"ScreenshotsView");
            Append(GalleryActions,galleryScreenshots,4);
            AddRecoveryCancelAction();
            galleryHeadingChildren=Heading.Children.Cast<UIElement>().ToArray();
            galleryActionChildren=GalleryActions.Children.Cast<UIElement>().ToArray();
        }
        RestoreGalleryChildren(Heading,galleryHeadingChildren!);
        RestoreGalleryChildren(GalleryActions,galleryActionChildren!);
        ApplySelectionHeaderScope();
        UpdateGalleryTagFilterButton();
        galleryTitle!.Text=filterLabel;galleryTitle.ToolTip=GameStatisticsText()??filterLabel;
        galleryCount!.Text=loading?"Loading…":galleryAppending&&!galleryAppendFailed?"Loading clips…":backgroundGalleryRefresh?"Refreshing…":
            galleryWindow is { } window&&window.Scanned<total?$"{clips.Length:N0} / {GalleryClipCount(total)}":
            clips.Length<total?$"{clips.Length:N0} / {total:N0} available":GalleryClipCount(total);
        galleryCount.ToolTip=galleryCount.Text;
        AutomationProperties.SetName(galleryTitle,filterLabel);
        AutomationProperties.SetName(galleryCount,galleryCount.Text);
        galleryImport.IsEnabled=libraryReady&&!libraryMutation;
        galleryOpen!.IsEnabled=libraryReady&&!libraryMutation;
        UpdateRemuxAction();
        void Selection(Button b,bool selected)
        {
            if(selected)Res(b,Control.BackgroundProperty,"AccentTint");else b.ClearValue(Control.BackgroundProperty);
            AutomationProperties.SetItemStatus(b,selected?"Selected":"");
        }
        Selection(galleryFavorite!,favoritesOnly);
        Selection(gallerySelect!,selectMode);
        AutomationProperties.SetItemStatus(gallerySelect!,selectMode?"Selection mode on":"Selection mode off");
        foreach(var (key,b) in gallerySizes)
        {
            if(key==size&&customGalleryWidth==null)Res(b,Control.BackgroundProperty,"Raised2");else b.ClearValue(Control.BackgroundProperty);
            AutomationProperties.SetItemStatus(b,key==size&&customGalleryWidth==null?"Selected":"");
        }
        galleryNext!.Visibility=galleryAppendFailed&&HasOlderGalleryClips?Visibility.Visible:Visibility.Collapsed;
        galleryNext.IsEnabled=HasOlderGalleryClips&&!galleryAppending&&!loading&&!backgroundGalleryRefresh&&!libraryMutation&&!session.MutationActive;
        galleryNext.ToolTip="Couldn't load older clips. Retry without losing the current list.";
        // The destination, not discovery teardown, owns workspace geometry.
        if(page is "Player" or "Editor"){Grid.SetRow(OtherWorkspace,1);Grid.SetRowSpan(OtherWorkspace,1);}
        GalleryHeader.InvalidateMeasure();
    }
    private void ApplySelectionHeaderScope()
    {
        var visibility=selectMode||selection.Count>0?Visibility.Collapsed:Visibility.Visible;
        if(gallerySizeSelector!=null)gallerySizeSelector.Visibility=visibility;
        foreach(var button in GalleryActions.Children.OfType<Button>())
            if(AutomationProperties.GetAutomationId(button) is "ImportClip" or "OpenStandaloneFile" or
                "RemuxClips" or "MarkAllNewSeen" or "FindLibraryOverlaps" or "ScreenshotsView")
                button.Visibility=visibility;
        GalleryHeader.InvalidateMeasure();
    }
    private double PrepareGalleryHeader(double available)
    {
        if(galleryImport==null||!IsGallery)return 0;
        galleryDrawer!.Visibility=SidebarColumn.Width.Value==0||drawer?Visibility.Visible:Visibility.Collapsed;
        galleryTitle!.Margin=new Thickness(galleryDrawer.Visibility==Visibility.Visible?5:0,0,0,0);
        // Optional labels fold before the minimum heading lane becomes tight.
        // The measured action width, not this breakpoint, decides row allocation.
        double extra=380+(galleryNext!.Visibility==Visibility.Visible?100:0)+
            (recoveryCancelButton?.Visibility==Visibility.Visible?70:0);
        bool expanded=available>=710+extra,importExpanded=available>=820+extra;
        void Label(Button b,string text,bool show)
        {
            var label=((StackPanel)b.Content).Children.OfType<TextBlock>().Single();
            if(label.Text!=text)label.Text=text;
            label.Visibility=show?Visibility.Visible:Visibility.Collapsed;
            b.ToolTip=text;AutomationProperties.SetName(b,text);
            b.Padding=show?new Thickness(10,0,10,0):new Thickness(5,0,5,0);
            b.MinWidth=show?0:b.Height;
        }
        Label(galleryImport,"Import",importExpanded);
        Label(galleryOpen!,"Open file",importExpanded);
        galleryOpen!.ToolTip="Open a local file without copying (Ctrl+O)";
        Label(galleryRemux!,"Remux to MP4",expanded);
        UpdateRemuxAction();
        Label(markAllSeenButton!,"Mark all as seen",expanded);
        UpdateMarkAllSeenAction(); // Preserve the global-scope help text after label folding.
        Label(galleryOverlap!,"Find overlapping clips",expanded);
        Label(galleryScreenshots!,"Screenshots and shares",available>=900);
        Label(galleryFavorite!,"Favorites",expanded);
        Label(gallerySort!,newest?"Newest":"Oldest",expanded);
        Label(gallerySelect!,selectMode?"Done":"Select",expanded||selectMode);
        if(galleryTagFilterButton is {} tagButton)
        {
            if(tagButton.Content is StackPanel tagPanel&&tagPanel.Children.OfType<TextBlock>().SingleOrDefault() is {} tagLabel)
                tagLabel.Visibility=expanded?Visibility.Visible:Visibility.Collapsed;
            tagButton.Padding=expanded?new Thickness(10,0,10,0):new Thickness(5,0,5,0);
            tagButton.MinWidth=expanded?0:tagButton.Height;
        }
        return GalleryHeadingReserve()+48;
    }
    private double GalleryHeadingReserve()
    {
        if(galleryTitle==null||galleryCount==null||galleryDrawer==null)return 0;
        var unconstrained=new Size(double.PositiveInfinity,40);
        galleryCount.Measure(unconstrained);
        galleryDrawer.Measure(unconstrained);
        // DesiredSize includes the count margin; MaxWidth excludes the title
        // margin. Leave two DIPs for rounding at fractional monitor scales.
        return galleryCount.DesiredSize.Width+galleryDrawer.DesiredSize.Width+galleryTitle.Margin.Left+galleryTitle.Margin.Right+2;
    }
    private void ConstrainGalleryHeading(double allocatedWidth)
    {
        if(!IsGallery||galleryTitle==null)return;
        galleryTitle.MaxWidth=Math.Max(0,allocatedWidth-GalleryHeadingReserve());
    }
    private void SetGallerySize(string value)
    {
        if(value is not ("S" or "M" or "L"))return;
        var anchor=IsGallery?CaptureGalleryAnchor():null;StopGalleryZoom(false);
        if(!NativeSettingCommit.Change(()=>AppSettings.Current.GalleryThumbnailWidth,v=>AppSettings.Current.GalleryThumbnailWidth=v,value=="S"?220:value=="M"?440:660)){Notify("Could not save Gallery size.");return;}
        customGalleryWidth=null;size=value;
        if(IsGallery){BuildHeader();BuildRowsCore(false,true);RestoreGalleryAnchor(anchor);}
    }
    private static string ClipSize(ClipDto clip)=>clip.SizeBytes==0&&clip.Combined?"Shared media":Bytes(clip.SizeBytes);
    internal static string Bytes(long b)=>b>=1024L*1024*1024?$"{b/1073741824.0:0.0} GB":$"{b/1048576.0:0.#} MB";
    private static string Time(double? d)=>d is double n&&double.IsFinite(n)&&n>=0?$"{(long)n/60}:{(long)n%60:00}":"—";
    private static DateTime LocalDate(ClipDto c)=>GalleryCaptureInstant(c)?.LocalDateTime??DateTime.MinValue;
    private ScrollViewer? GalleryScroll()=>Descendants<ScrollViewer>(GalleryList).FirstOrDefault();
    private static IEnumerable<T> Descendants<T>(DependencyObject d)where T:DependencyObject
    {for(int i=0;i<VisualTreeHelper.GetChildrenCount(d);i++){var x=VisualTreeHelper.GetChild(d,i);if(x is T t)yield return t;foreach(var c in Descendants<T>(x))yield return c;}}
    private (int Columns,double Width) CurrentGalleryDimensions()
    {
        double inner=Math.Max(1,width-RailColumn.Width.Value-SidebarColumn.Width.Value-(dense?28:40)-DateRailWidth-1);
        double preferred=size switch {"S"=>190,"L"=>330,_=>250};
        return GalleryDimensions(inner,dense?10:16,preferred,customGalleryWidth);
    }
    private void BuildRows(bool reset)=>BuildRowsCore(reset,false);
    private sealed record GalleryAction(string ClipId,Guid? IndexId,string Action)
    {
        internal bool Matches(ClipDto clip)=>clip.Id==ClipId||(IndexId.HasValue&&clip.IndexId==IndexId);
    }
    private GalleryAction? galleryLaunchCard;
    private UIElement? WindowFocus=>(IsActive?Keyboard.FocusedElement:FocusManager.GetFocusedElement(this)) as UIElement;
    private void FocusInWindow(UIElement target)
    {
        if(IsActive)target.Focus();
        else FocusManager.SetFocusedElement(this,target);
    }
    private GalleryAction? FocusedGalleryAction()
    {
        if(WindowFocus is not Button {DataContext:NativeGalleryRow {Kind:"cards"} row} button||
            !GalleryList.IsAncestorOf(button))return null;
        string id=AutomationProperties.GetAutomationId(button);
        foreach(var clip in row.Clips)
            if(id.EndsWith(clip.Id,StringComparison.Ordinal))
                return new(clip.Id,clip.IndexId,id[..^clip.Id.Length]);
        return null;
    }
    private void RestoreGalleryAction(GalleryAction action)
    {
        if(FocusedGalleryAction()==action)return;
        var row=GalleryList.Items.Cast<NativeGalleryRow>().FirstOrDefault(r=>r.Kind=="cards"&&r.Clips.Any(action.Matches));
        if(row!=null)
        {
            var id=action.Action+row.Clips.First(action.Matches).Id;
            if(GalleryList.ItemContainerGenerator.ContainerFromItem(row)==null)
            {
                ++galleryAnchorGeneration;
                GalleryList.ScrollIntoView(row);
                GalleryList.UpdateLayout();
            }
            if(GalleryList.ItemContainerGenerator.ContainerFromItem(row) is ListBoxItem container&&
                Descendants<Button>(container).FirstOrDefault(b=>AutomationProperties.GetAutomationId(b)==id) is {IsEnabled:true,IsVisible:true} button)
            {FocusInWindow(button);return;}
        }
        FocusInWindow(Search);
    }
    private void BuildRowsCore(bool reset,bool reuseUnchanged)
    {
        if(!IsGallery)return;

        double rowGap=GalleryRowGap;
        UpdateDateRail();
        var (columns,w)=CurrentGalleryDimensions();displayedGalleryWidth=w;
        double h=GalleryCardHeight(w);
        var rows=new List<NativeGalleryRow>();
        noticeSignature=NoticeSignature();
        if(loading&&gallerySkeletonVisible)
        {
            rows.Add(new(this,"skeleton-heading","","",[],w,50,columns));
            for(int i=0;i<2;i++)rows.Add(new(this,"skeleton","","",[],w,w*9/16+52+rowGap,columns));
        }
        else if(error.Length>0||clips.Length==0)
        {
            if(error.Length==0)AddFolderOverviewRow(rows,w,columns);
            rows.Add(new(this,"empty",error.Length>0?"Couldn't load clips":HasGalleryFilters?"No matching clips":"No clips yet",error.Length>0?error:HasGalleryFilters?"Try a different search or clear your filters.":"Record or import a clip to start your library.",[],w,340,columns));
        }
        else
        {
            AddFolderOverviewRow(rows,w,columns);
            AddCombinedNoticeRow(rows,w,columns);
            // The newest clip leads only the plain newest-first library; any filter or custom zoom keeps an even grid.
            bool leads=newest&&!HasGalleryFilters&&customGalleryWidth==null;
            foreach(var g in clips.GroupBy(c=>LocalDate(c).Date))
            {
                string label=g.Key==DateTime.Today?"Today · "+g.Key.ToString("dddd d MMMM"):g.Key==DateTime.Today.AddDays(-1)?"Yesterday · "+g.Key.ToString("dddd d MMMM"):g.Key==DateTime.MinValue?"Unknown date":g.Key.ToString("dddd d MMMM yyyy");
                var a=g.ToArray();rows.Add(new(this,"heading",label,$"{GalleryClipCount(a.Length)} · {Time(a.Sum(c=>c.DurationSeconds??0))} · {BetaLibraryPresentation.DateGames(a)}",a,w,50,columns));
                AddOverlapOfferRow(rows,a,w,columns);
                int remaining=a.Length,lead=leads?LeadRowClips(columns,a.Length):0;leads=false;
                if(lead>0)
                {
                    remaining-=lead;
                    rows.Add(new(this,"cards",label,"",a[..lead],w,2*h+rowGap+(remaining==0?0:rowGap),columns-1){Lead=true});
                }
                foreach(var chunk in a.Skip(lead).Chunk(columns)){remaining-=chunk.Length;rows.Add(new(this,"cards",label,"",chunk,w,h+(remaining==0?0:rowGap),columns));}
            }
        }
        if(reuseUnchanged&&GalleryList.ItemsSource is IEnumerable<NativeGalleryRow> existing&&SameGalleryRows(existing,rows))
        {
            if(reset&&FocusedGalleryAction()==null)GalleryScroll()?.ScrollToTop();
            UpdateGallerySelection();return;
        }
        var focused=FocusedGalleryAction();
        Log.Event(DiagnosticCategory.Library,"Native gallery rebuild");StopGalleryHover();StopGalleryScroll(false);
        var anchor=!reset&&reuseUnchanged?CaptureGalleryAnchor():null;
        double old=reset?0:GalleryScroll()?.VerticalOffset??0;
        if(!reset&&reuseUnchanged&&GalleryList.ItemsSource is ObservableCollection<NativeGalleryRow> existingRows)
            ReconcileGalleryRows(existingRows,rows);
        else GalleryList.ItemsSource=new ObservableCollection<NativeGalleryRow>(rows);
        var currentRows=GalleryList.ItemsSource;
        GalleryList.UpdateLayout();GalleryScroll()?.ScrollToVerticalOffset(old);
        if(!reset&&reuseUnchanged)RestoreGalleryAnchor(anchor);
        if(reset&&focused==null)
        {
            int generation=++galleryAnchorGeneration;
            Dispatcher.BeginInvoke(DispatcherPriority.Loaded,new Action(()=>{if(IsGallery&&generation==galleryAnchorGeneration&&ReferenceEquals(GalleryList.ItemsSource,currentRows))GalleryScroll()?.ScrollToTop();}));
        }
        UpdateGallerySelection();
        if(focused!=null)RestoreGalleryAction(focused);
    }
    // Reconcile virtualized rows without a collection reset. Reuse equal
    // row instances even if a delayed clip shifts their position. Changed
    // row membership/metadata is rendered afresh; unchanged rows retain
    // their visual identity and poster cache.
    internal static void ReconcileGalleryRows(ObservableCollection<NativeGalleryRow> existing,IReadOnlyList<NativeGalleryRow> next)
    {
        // Key the reusable rows by their cheap immutable identity, then
        // compare full DTOs only within a matching bucket. Continuation should
        // not search every existing row for each newly loaded row.
        static (string Kind,string Label,string First,int Count,int Columns,double Width,double Height) Key(NativeGalleryRow r)=>
            (r.Kind,r.Label,r.Clips.FirstOrDefault()?.Id??"",r.Clips.Length,r.Columns,r.Width,r.Height);
        var reusable=existing.Where(r=>r.Kind is "cards" or "heading").GroupBy(Key)
            .ToDictionary(g=>g.Key,g=>g.ToList());
        var desired=new List<NativeGalleryRow>(next.Count);
        foreach(var row in next)
        {
            if(!reusable.TryGetValue(Key(row),out var candidates)){desired.Add(row);continue;}
            int match=candidates.FindIndex(old=>SameGalleryRow(old,row));
            if(match<0){desired.Add(row);continue;}
            desired.Add(candidates[match]);candidates.RemoveAt(match);
        }
        var keep=desired.ToHashSet();
        for(int i=existing.Count-1;i>=0;i--)if(!keep.Contains(existing[i]))existing.RemoveAt(i);
        // After removals, all surviving items are in keep. Newly created rows
        // cannot be in this set; avoid a linear IndexOf per appended row.
        var survivors=existing.ToHashSet();
        for(int i=0;i<desired.Count;i++)
        {
            if(i<existing.Count&&ReferenceEquals(existing[i],desired[i]))continue;
            int current=survivors.Contains(desired[i])?existing.IndexOf(desired[i]):-1;
            if(current>=0)existing.Move(current,i);else existing.Insert(i,desired[i]);
        }
    }
    // Record equality alone compares array references; query results allocate
    // new DTO arrays even when the visible projection is unchanged.
    private static bool SameGalleryRow(NativeGalleryRow x,NativeGalleryRow y)
    {
        static bool SameClip(ClipDto a,ClipDto b)
        {
            if(ReferenceEquals(a,b))return true;
            if(ReferenceEquals(a.Tags,b.Tags)&&ReferenceEquals(a.TagDefinitions,b.TagDefinitions))return a==b;
            return a.Tags.SequenceEqual(b.Tags)&&a.TagDefinitions.SequenceEqual(b.TagDefinitions)&&
                a==(b with{Tags=a.Tags,TagDefinitions=a.TagDefinitions});
        }
        // Contextual actions on non-card rows must always be refreshed.
        if(!(x.Kind is "cards" or "heading")||x.Kind!=y.Kind||x.Label!=y.Label||x.Meta!=y.Meta||
            x.Columns!=y.Columns||x.Lead!=y.Lead||!x.Width.Equals(y.Width)||!x.Height.Equals(y.Height)||x.Clips.Length!=y.Clips.Length)return false;
        for(int i=0;i<x.Clips.Length;i++)if(!SameClip(x.Clips[i],y.Clips[i]))return false;
        return true;
    }
    internal static bool SameGalleryRows(IEnumerable<NativeGalleryRow> existing,IEnumerable<NativeGalleryRow> next)
    {
        if(existing.TryGetNonEnumeratedCount(out int oldCount)&&next.TryGetNonEnumeratedCount(out int newCount)&&oldCount!=newCount)return false;
        using var a=existing.GetEnumerator();using var b=next.GetEnumerator();
        while(a.MoveNext())if(!b.MoveNext()||!SameGalleryRow(a.Current,b.Current))return false;
        return !b.MoveNext();
    }
    internal FrameworkElement RenderRow(NativeGalleryRow row)
    {
        if(row.Kind=="empty")return RenderGalleryEmpty(row);
        if(row.Kind=="folder-overview")return RenderFolderOverview(row);
        if(RenderOverlapNotice(row) is {} notice)return notice;
        if(row.Kind=="skeleton-heading")return new Border{Height=row.Height,IsHitTestVisible=false};
        if(row.Kind=="heading")
        {
            var panel=H();panel.Height=40;panel.Margin=new Thickness(0,6,0,4);panel.Background=Brushes.Transparent;
            var all=row.Clips.All(c=>selection.Contains(c.Id));var some=row.Clips.Any(c=>selection.Contains(c.Id));
            var check=IconBtn(all?"check":some?"min":"select",()=>{
                var ids=row.Clips.Select(c=>c.Id);if(ids.All(selection.Contains))selection.ExceptWith(ids);else selection.UnionWith(ids);
                selectMode=true;UpdateGallerySelection();
            },"Select group",24,24);
            void Reveal(){bool visible=selectMode||some||panel.IsMouseOver||panel.IsKeyboardFocusWithin;check.IsHitTestVisible=visible;AnimateGalleryOpacity(check,visible);}
            void UpdateGroup(){all=row.Clips.All(c=>selection.Contains(c.Id));some=row.Clips.Any(c=>selection.Contains(c.Id));check.Content=Glyph(all?"check":some?"min":"select",16,"Fg2");Auto(check,"SelectGroup"+row.Label,(all?"Deselect ":"Select ")+row.Label);System.Windows.Automation.AutomationProperties.SetItemStatus(check,all?"Selected":some?"Partially selected":"Not selected");Reveal();}
            TrackGallerySelection(panel,UpdateGroup);
            panel.MouseEnter+=(_,_)=>Reveal();panel.MouseLeave+=(_,_)=>Reveal();panel.IsKeyboardFocusWithinChanged+=(_,_)=>Reveal();
            panel.Children.Add(check);Append(panel,T(row.Label,14,"Fg1",true),10);Append(panel,T(row.Meta,12,"Fg3"),10);
            return panel;
        }
        if(row.Lead)return RenderLeadRow(row);
        var grid=new Grid{Height=row.Height};
        for(int i=0;i<row.Columns;i++)
        {
            grid.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(row.Width)});
            if(i<row.Columns-1)grid.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(GalleryGap)});
        }
        if(row.Kind=="skeleton")
        {
            for(int i=0;i<row.Columns;i++)
            {
                var tile=GallerySkeleton(row.Width);Grid.SetColumn(tile,i*2);grid.Children.Add(tile);
            }
            return grid;
        }
        for(int i=0;i<row.Clips.Length;i++){var c=Card(row.Clips[i],row.Width);Grid.SetColumn(c,i*2);grid.Children.Add(c);}
        void ResizeCards()
        {
            grid.Height=row.Height;
            for(int i=0;i<row.Columns;i++)grid.ColumnDefinitions[i*2].Width=new GridLength(row.Width);
            foreach(StackPanel card in grid.Children)
            {
                card.Width=row.Width;
                var poster=(Grid)card.Children[0];
                poster.Height=((Button)poster.Children[0]).Height=row.Width*9/16;
            }
        }
        grid.Loaded+=(_,_)=>{row.GeometryChanged+=ResizeCards;ResizeCards();};
        grid.Unloaded+=(_,_)=>row.GeometryChanged-=ResizeCards;
        return grid;
    }
    // V2.2 .chk is an empty outline until selected, not a second checked box inside it.
    // Keep the check glyph instance and use theme-derived contrast on the selected fill.
    internal static void ApplyGallerySelectionMark(Button button,bool selected)
    {
        if(button.Content is not VIcon mark||mark.TagKey()!="check")button.Content=mark=new VIcon("check",16);
        mark.Visibility=selected?Visibility.Visible:Visibility.Hidden;
        if(selected){Res(button,Control.BackgroundProperty,"Accent");Res(button,Control.BorderBrushProperty,"Accent");Res(mark,VIcon.InkProperty,"OnAccent");}
        else{button.Background=B("#660A0A0C");button.BorderBrush=B("#E6FFFFFF");}
    }

    private FrameworkElement Card(ClipDto clip,double w)
    {
        var card=new StackPanel{Width=w,VerticalAlignment=VerticalAlignment.Top,Background=Brushes.Transparent};var thumb=new Grid{Height=w*9/16};
        var fill=new Rectangle{RadiusX=10,RadiusY=10};Res(fill,Shape.FillProperty,"Skel");
        var open=Btn("",async()=>{if(selectMode||Keyboard.Modifiers.HasFlag(ModifierKeys.Control)){if(!selection.Add(clip.Id))selection.Remove(clip.Id);selectMode=true;UpdateGallerySelection();}else await OpenGalleryClipAsync(clip,defaultOpenMode);},null,"CardButton",w*9/16,"Clip"+clip.Id);
        open.Padding=new Thickness(0);open.BorderThickness=new Thickness(0);open.HorizontalContentAlignment=HorizontalAlignment.Stretch;open.VerticalContentAlignment=VerticalAlignment.Stretch;open.Content=fill;Auto(open,"Clip"+clip.Id,clip.Title);thumb.Children.Add(open);
        AttachThumbnail(fill,clip,w,dynamicWidth:true);AttachGalleryHover(card,thumb,clip);AttachGalleryDrag(open,clip.Id);
        var ring=new Border{CornerRadius=new CornerRadius(10),BorderThickness=new Thickness(selection.Contains(clip.Id)?2:0),IsHitTestVisible=false};Res(ring,Border.BorderBrushProperty,"AccentFg");thumb.Children.Add(ring);
        Border Badge(string text){var b=new Border{Background=B("#C70A0A0C"),CornerRadius=new CornerRadius(6),Height=18,Padding=new Thickness(6,0,6,0),IsHitTestVisible=false};b.Child=new TextBlock{Text=text,Foreground=Brushes.White,FontSize=11,FontWeight=FontWeights.SemiBold,VerticalAlignment=VerticalAlignment.Center};return b;}
        var duration=Badge(Time(clip.DurationSeconds));duration.VerticalAlignment=VerticalAlignment.Bottom;duration.HorizontalAlignment=HorizontalAlignment.Right;duration.Margin=new Thickness(0,0,8,8);thumb.Children.Add(duration);
        var badges=H();badges.VerticalAlignment=VerticalAlignment.Bottom;badges.HorizontalAlignment=HorizontalAlignment.Left;badges.Margin=new Thickness(8,0,0,8);
        var fresh=Badge("NEW");((TextBlock)fresh.Child).FontSize=10;Res(fresh,Border.BackgroundProperty,"Accent");badges.Children.Add(fresh);
        if(clip.Combined)Append(badges,CombinedBadge(clip),4);
        thumb.Children.Add(badges);AttachNewBadge(fresh,clip);
        var tools=H();tools.VerticalAlignment=VerticalAlignment.Top;tools.HorizontalAlignment=HorizontalAlignment.Right;tools.Margin=new Thickness(0,8,8,0);
        Button Tool(string icon,Action a,string name,bool gold=false){var b=IconBtn(icon,a,name,28,28,"CardButton");b.Content=new VIcon(icon,16){Ink=gold?B("#ffd166"):Brushes.White};b.Background=B("#9E0a0a0c");if(TryFindResource("ButtonTemplateR8") is ControlTemplate template)b.Template=template;return b;}
        var favorite=Tool(clip.Favorite?"starf":"star",async()=>await ChangeFavoriteAsync(clip),"Favorite "+clip.Id,clip.Favorite);tools.Children.Add(favorite);
        var editAction=Tool("scissors",async()=>await OpenGalleryClipAsync(clip,AppSettings.Current.NativeDefaultEditorMode),"Edit "+clip.Id);
        Auto(editAction,"Edit"+clip.Id,"Edit "+clip.Title);editAction.ToolTip="Edit clip";
        Append(tools,editAction,4);
        bool menuActive=false;
        Button? more=null;tools.Opacity=clip.Favorite?1:0;thumb.Children.Add(tools);
        var selected=selection.Contains(clip.Id);
        var chk=Tool("check",()=>{if(!selection.Add(clip.Id))selection.Remove(clip.Id);selectMode=true;UpdateGallerySelection();},"Select "+clip.Id);
        chk.Width=24;chk.Height=24;Auto(chk,"Select"+clip.Id,(selected?"Deselect ":"Select ")+clip.Title);chk.ToolTip="Select clip";chk.HorizontalAlignment=HorizontalAlignment.Left;chk.VerticalAlignment=VerticalAlignment.Top;chk.Margin=new Thickness(8,8,0,0);
        chk.BorderThickness=new Thickness(1.5);
        ApplyGallerySelectionMark(chk,selected);
        chk.Opacity=selectMode||selected?1:0;thumb.Children.Add(chk);
        more=Tool("more",()=>CardMenu(more!,clip,false,MenuActive),"More "+clip.Id);
        Auto(more,"More"+clip.Id,"More actions for "+clip.Title);more.ToolTip="Clip actions";
        Append(tools,more,4);
        void Reveal()
        {
            bool hover=RevealGalleryActions(menuActive,card.IsMouseOver,card.IsKeyboardFocusWithin,galleryKeyboardInput);
            bool showTools=hover||clip.Favorite,showCheck=hover||selectMode||selected;
            tools.IsHitTestVisible=showTools;chk.IsHitTestVisible=showCheck;
            AnimateGalleryOpacity(tools,showTools);AnimateGalleryOpacity(chk,showCheck);
        }
        void UpdateSelection()
        {
            bool next=selection.Contains(clip.Id);
            if(selected!=next){selected=next;ring.BorderThickness=new Thickness(selected?2:0);}
            ApplyGallerySelectionMark(chk,selected);
            Auto(chk,"Select"+clip.Id,(selected?"Deselect ":"Select ")+clip.Title);
            System.Windows.Automation.AutomationProperties.SetItemStatus(chk,selected?"Selected":"Not selected");System.Windows.Automation.AutomationProperties.SetItemStatus(open,selected?"Selected":"Not selected");Reveal();
        }
        TrackGallerySelection(card,UpdateSelection);
        void UpdateFavorite(ClipDto updated)
        {
            clip=updated;
            favorite.Content=new VIcon(clip.Favorite?"starf":"star",16){Ink=clip.Favorite?B("#ffd166"):Brushes.White};
            Auto(favorite,"Favorite"+clip.Id,(clip.Favorite?"Remove favorite from ":"Favorite ")+clip.Title);
            favorite.ToolTip=clip.Favorite?"Remove favorite":"Favorite";Reveal();
        }
        Action<ClipDto> updateFavorite=UpdateFavorite;
        card.Loaded+=(_,_)=>{
            visibleFavoriteCards[clip.Id]=updateFavorite;
            if(clips.FirstOrDefault(c=>c.Id==clip.Id) is {} latest&&latest.Favorite!=clip.Favorite)UpdateFavorite(latest);
        };
        card.Unloaded+=(_,_)=>{if(visibleFavoriteCards.TryGetValue(clip.Id,out var update)&&ReferenceEquals(update,updateFavorite))visibleFavoriteCards.Remove(clip.Id);};
        Auto(favorite,"Favorite"+clip.Id,(clip.Favorite?"Remove favorite from ":"Favorite ")+clip.Title);
        favorite.ToolTip=clip.Favorite?"Remove favorite":"Favorite";
        void MenuActive(bool value){menuActive=value;AutomationProperties.SetItemStatus(more!,value?"Menu open":"");Reveal();}
        card.Loaded+=(_,_)=>{visibleGalleryReveals.Add(Reveal);Reveal();};
        card.Unloaded+=(_,_)=>{visibleGalleryReveals.Remove(Reveal);menuActive=false;};
        card.MouseEnter+=(_,_)=>Reveal();card.MouseLeave+=(_,_)=>Reveal();card.IsKeyboardFocusWithinChanged+=(_,_)=>Reveal();
        card.MouseRightButtonUp+=(_,e)=>{CardMenu(card,clip,true,MenuActive);e.Handled=true;};
        card.PreviewKeyDown+=(_,e)=>{
            if(e.Key==Key.Apps||e.Key==Key.F10&&Keyboard.Modifiers.HasFlag(ModifierKeys.Shift))
            {CardMenu(more!,clip,false,MenuActive);e.Handled=true;}
        };
        card.Children.Add(thumb);
        var meta=new Grid{Margin=new Thickness(2,10,2,0)};
        meta.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(16)});
        meta.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(1,GridUnitType.Star)});
        var game=Surface("Raised2",5);game.Width=game.Height=16;game.Margin=new Thickness(0,1,0,0);game.VerticalAlignment=VerticalAlignment.Top;game.Child=Glyph(GalleryIdentityGlyph(clip.Game,clip.GameId,"pad"),12,"Fg2");
        meta.Children.Add(game);AttachGalleryGameArtwork(game,clip.Game,clip.GameId);
        var p=new StackPanel{Margin=new Thickness(10,0,0,0)};
        var title=T(clip.Title,dense?13:14,"Fg1",true);title.Height=19;title.ToolTip=clip.Title;title.MouseLeftButtonDown+=(_,e)=>{if(e.ClickCount==2)Rename(clip,open);};p.Children.Add(title);
        var line=T("",12,"Fg3");line.Height=18;line.Margin=new Thickness(0,1,0,0);p.Children.Add(line);
        AttachGalleryAge(line,clip);
        if(!dense)
        {
            var tags=new StackPanel{Orientation=Orientation.Horizontal,Height=20,Margin=new Thickness(0,6,0,0),ClipToBounds=true};
            AppendGalleryOrganizationBadges(tags,clip);
            p.Children.Add(tags);
        }
        Grid.SetColumn(p,1);meta.Children.Add(p);card.Children.Add(meta);return card;
    }
    private void AttachThumbnail(Rectangle view,ClipDto clip,double w,Action<BitmapImage>? decoded=null,bool dynamicWidth=false)
    {
        if(clip.ThumbnailUrl==null)return;CancellationTokenSource? pending=null;int loadedDecode=0,pendingDecode=0;string? loadedPolicy=null,pendingPolicy=null;
        int DecodeWidth()=>Math.Clamp((int)Math.Ceiling((dynamicWidth&&view.ActualWidth>0?view.ActualWidth:w)*VisualTreeHelper.GetDpi(this).DpiScaleX/80)*80,80,480);
        async void LoadThumbnail(){
            if(closed||!view.IsLoaded)return;
            string policy=Muninn.Library.GalleryReadScope.PolicyKey(AppSettings.Current);
            if(imagePolicy!=policy){images.Clear();imageLru.Clear();imagePolicy=policy;}
            if(!session.TryBoundSource(clip.Id,out var binding))
            {pending?.Cancel();loadedDecode=0;loadedPolicy=null;Res(view,Shape.FillProperty,"Skel");return;}
            bool Current()=>!closed&&policy==Muninn.Library.GalleryReadScope.PolicyKey(AppSettings.Current)&&
                session.TryBoundSource(clip.Id,out var current)&&current==binding;
            if(loadedPolicy!=policy){loadedDecode=0;Res(view,Shape.FillProperty,"Skel");}
            int decode=DecodeWidth();var key=(clip.Id,decode);
            if(loadedDecode==decode&&view.Fill is ImageBrush){if(pendingDecode!=decode||pendingPolicy!=policy)pending?.Cancel();return;}
            if(pending!=null&&pendingDecode==decode&&pendingPolicy==policy&&!pending.IsCancellationRequested)return;
            if(galleryZoomPending&&DeferGalleryImage(view,LoadThumbnail)){pending?.Cancel();return;}
            if(!images.ContainsKey(key)&&DeferGalleryImage(view,LoadThumbnail))return;
            pending?.Cancel();using var cts=CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);pending=cts;pendingDecode=decode;pendingPolicy=policy;
            try{
                if(!images.TryGetValue(key,out var bitmap)){
                    using var holds=new ThumbnailReadLeases();
                    await imageSlots.WaitAsync(cts.Token);
                    holds.Add(()=>imageSlots.Release());
                    cts.Token.ThrowIfCancellationRequested();
                    bitmap=await session.ThumbnailAsync(clip.Id,decode,cts.Token,leases:holds);
                    if(bitmap!=null&&!cts.IsCancellationRequested&&Current()){images[key]=bitmap;imageLru.Remove(key);imageLru.AddLast(key);while(imageLru.Count>64){images.Remove(imageLru.First!.Value);imageLru.RemoveFirst();}}
                }else if(imageLru.Find(key) is {} hit){imageLru.Remove(hit);imageLru.AddLast(hit);}
                if(bitmap!=null&&view.IsLoaded&&!cts.IsCancellationRequested&&Current()){loadedDecode=decode;loadedPolicy=policy;view.Fill=new ImageBrush(bitmap){Stretch=Stretch.UniformToFill};decoded?.Invoke(bitmap);}
            }catch(OperationCanceledException){}catch(Exception ex){Log.Failure(DiagnosticCategory.Library,"Native thumbnail unavailable",ex);}
            finally{if(ReferenceEquals(pending,cts))pending=null;}
        }
        view.Loaded+=(_,_)=>LoadThumbnail();
        if(dynamicWidth)view.SizeChanged+=(_,e)=>{if(e.WidthChanged)LoadThumbnail();};
        view.Unloaded+=(_,_)=>{deferredGalleryImages.Remove(view);pending?.Cancel();loadedDecode=0;Res(view,Shape.FillProperty,"Skel");};
    }
    internal static bool FavoriteCanStayInPlace(ClipDto before,ClipDto after,bool favoritesFilter)
        =>!favoritesFilter&&before.Id==after.Id&&before.Title==after.Title&&before.Game==after.Game&&before.Tags.SequenceEqual(after.Tags);

    // A favorite-only completion must not replace newer metadata or NewSeen
    // with fields from the request snapshot. A reused opaque ID is not enough.
    internal static ClipDto? MergeFavoriteProjection(ClipDto requested,ClipDto current,bool favorite)
        =>requested.Id==current.Id&&requested.IndexId==current.IndexId?current with{Favorite=favorite}:null;

    private void UpdateFavoriteProjection(ClipDto updated)
    {
        if(GalleryList.ItemsSource is IEnumerable<NativeGalleryRow> rows)
            foreach(var row in rows)
                for(int i=0;i<row.Clips.Length;i++)
                    if(row.Clips[i].Id==updated.Id)row.Clips[i]=updated;
        if(visibleFavoriteCards.TryGetValue(updated.Id,out var update))update(updated);
    }

    private async Task ChangeFavoriteAsync(ClipDto c)
    {
        if(closed||libraryMutation||session.MutationActive||!favoriteWrites.Add(c.Id))return;
        int generation=queryGeneration;
        var before=clips.FirstOrDefault(x=>x.Id==c.Id)??c;
        try
        {
            var saved=await session.ChangeFavoriteAsync(c.Id,lifetime.Token);
            if(closed)return;
            if(!IsGallery)
            {
                if(activeClip is {} current&&MergeFavoriteProjection(before,current,saved.Favorite) is {} mediaUpdated)
                {
                    activeClip=mediaUpdated;BuildMediaHeader();UpdateClipFacts();UpdatePlayback();
                }
                return;
            }
            var latest=clips.FirstOrDefault(x=>x.Id==c.Id);
            var updated=latest==null?null:MergeFavoriteProjection(before,latest,saved.Favorite);
            if(updated==null||generation!=queryGeneration||loading||backgroundGalleryRefresh||
                !FavoriteCanStayInPlace(latest!,updated,favoritesOnly||filter=="favorites"))
            {await RefreshAsync(true,preserveScroll:true,background:true);return;}
            clips=clips.Select(x=>x.Id==updated.Id?updated:x).ToArray();
            UpdateFavoriteProjection(updated);
            int summaryGeneration=++favoriteSummaryGeneration;
            var refreshed=await session.SummaryAsync(lifetime.Token);
            if(!closed&&IsGallery&&generation==queryGeneration&&summaryGeneration==favoriteSummaryGeneration)
            {
                summary=refreshed;
                if(sidebarFavoriteCount!=null)sidebarFavoriteCount.Text=summary.Favorites.ToString("N0");
            }
        }
        catch(OperationCanceledException){}
        catch(Exception ex){Log.Failure(DiagnosticCategory.Library,"Native annotation failed",ex);Notify("Favorite change could not be refreshed; reload the clip.");}
        finally{favoriteWrites.Remove(c.Id);}
    }
    private async void Rename(ClipDto c,IInputElement? returnFocus=null)
    {
        if(closed||libraryMutation||session.MutationActive||modalDepth>0)return;
        try
        {
            var saved=await ShowInWindowOverlayAsync("Rename clip",420,overlay=>{
                var stack=new StackPanel();
                stack.Children.Add(T("Rename clip",18,"Fg1",true));
                var input=new TextBox{Text=c.Title,MaxLength=256,Margin=new Thickness(0,12,0,8)};
                Auto(input,"RenameInput","Clip title");stack.Children.Add(input);overlay.InitialFocus=input;
                input.SelectAll();overlay.AllowOutsideDismiss=()=>input.Text==c.Title;
                var feedback=T("",12,"Err");feedback.TextWrapping=TextWrapping.Wrap;stack.Children.Add(feedback);
                var h=H();h.HorizontalAlignment=HorizontalAlignment.Right;h.Margin=new Thickness(0,12,0,0);
                var cancel=Btn("Cancel",()=>overlay.RequestDismiss(false),null,"GhostButton",32,"CancelRename");
                Button? save=null;
                async void Save()
                {
                    if(overlay.Busy||libraryMutation||session.MutationActive)return;
                    if(string.IsNullOrWhiteSpace(input.Text)){feedback.Text="Enter a clip title.";return;}
                    overlay.Busy=libraryMutation=true;input.IsEnabled=cancel.IsEnabled=save!.IsEnabled=false;
                    try{await session.RenameAsync(c.Id,input.Text,lifetime.Token);overlay.Complete();}
                    catch(OperationCanceledException){}
                    catch(Exception ex){Log.Failure(DiagnosticCategory.Library,"Native rename failed",ex);feedback.Text="Rename failed. Recheck the title or cancel and reload.";}
                    finally{overlay.Busy=libraryMutation=false;input.IsEnabled=cancel.IsEnabled=save.IsEnabled=true;}
                }
                save=Btn("Save",Save,null,"PrimaryButton",32,"SaveRename");
                h.Children.Add(cancel);Append(h,save,6);stack.Children.Add(h);
                input.KeyDown+=(_,e)=>{if(e.Key==Key.Enter){e.Handled=true;Save();}};
                return stack;
            },returnFocus);
            if(saved==true&&!closed)await RefreshAsync(true,preserveScroll:true,background:true);
        }
        catch(OperationCanceledException){}
        catch(Exception ex){Log.Failure(DiagnosticCategory.Library,"Native rename overlay failed",ex);Notify("Rename unavailable.");}
    }
    private void CardMenu(FrameworkElement target,ClipDto c,bool atPointer,Action<bool> active) =>
        PrepareCardMenu(target,c,atPointer,active).IsOpen=true;

    internal ContextMenu PrepareCardMenu(FrameworkElement target,ClipDto c,bool atPointer,Action<bool> active)
    {
        var actions=new List<(string,Action)>{("Watch",async()=>await OpenGalleryClipAsync(c,"Watch")),("Quick edit",async()=>await OpenGalleryClipAsync(c,"Quick Edit")),("Advanced",async()=>await OpenGalleryClipAsync(c,"Advanced")),(c.Favorite?"Remove favorite":"Favorite",async()=>await ChangeFavoriteAsync(c)),("Rename",()=>Rename(c,target is Control{Focusable:true}?target:Descendants<Button>(target).FirstOrDefault())),("Edit details",async()=>await EditAnnotationsAsync(c)),("Assign game folder",async()=>await ManageCollectionsAsync(c.Id)),("Manage tags",async()=>await BulkTagsAsync(c.Id)),("Cross-game collections",async()=>await ManageReferenceCollectionsAsync(c.Id))};
        if(Muninn.Library.PersonalLibrary.Enabled&&c.IndexId.HasValue)actions.Add(("Physical folder tag…",async()=>await PhysicalFolderTagAsync(c.Id)));
        actions.Add(("Show in Explorer",async()=>await RevealGalleryClipAsync(c)));
        actions.Add(("Copy to folder",async()=>await CopyGalleryClipsAsync([c.Id])));
        if(c.RequiresDragPreparation)actions.Add(("Prepare video for dragging",async()=>await PrepareGalleryDragAsync(c.Id)));
        if(c.Combined&&c.IndexId is Guid combinedId)
        {
            var info=combinedSummaries.FirstOrDefault(s=>s.ResultId==combinedId);
            actions.Add(("Review combination",async()=>await ReviewCombinedAsync(combinedId)));
            if(info?.UndoAvailable==true)actions.Add(("Undo combination",async()=>await UndoCombinedAsync(c)));
            if(info is {CleanupSupported:true,CleanupComplete:false})actions.Add(("Delete retained originals",async()=>await DeleteCombinedOriginalsAsync(combinedId)));
        }
        actions.Add(("Move to deleted",async()=>await TrashClipsAsync([c.Id])));
        var menu=PrepareGalleryMenu(target,actions,atPointer,active);
        bool Claim()=>ClaimGalleryMenu(menu);
        var share=new MenuItem { Header="Share", Icon=Glyph("share",16) };
        Auto(share,"GalleryShare","Share");
        foreach(var item in BuildShareMenuItems(AppSettings.Current,c,Claim))share.Items.Add(item);
        var copy=MenuEntry("Copy share to clipboard","copy",async()=>{
            if (Claim()) await ShareSavedOriginalAsync(c,ClipboardProfile(AppSettings.Current));
        },id:"GalleryShareClipboard");
        int position=menu.Items.IndexOf(menu.Items.OfType<Separator>().First());
        menu.Items.Insert(position++,new Separator());
        menu.Items.Insert(position++,share);
        menu.Items.Insert(position,copy);
        return menu;
    }
    private bool ClaimGalleryMenu(ContextMenu menu)
    {
        if(!ReferenceEquals(activeGalleryMenu,menu))return false;
        CloseGalleryMenu();
        return true;
    }
    private async Task RevealGalleryClipAsync(ClipDto clip)
    {
        if(closed||!IsGallery||libraryMutation||session.MutationActive||loading||transition||modalDepth>0)return;
        try { await session.RevealClipAsync(clip.Id,lifetime.Token); }
        catch(OperationCanceledException){}
        catch(Exception ex)
        {
            Log.Failure(DiagnosticCategory.Library,"Reveal saved clip failed",ex);
            if(!closed)Notify("The saved clip is unavailable. Refresh Clips and try again.");
        }
    }
    private void BuildSelection()
    {
        SelectionActions.Children.Clear();
        SelectionBar.Visibility=IsGallery&&!loading&&error.Length==0&&selection.Count>0?Visibility.Visible:Visibility.Collapsed;
        if(SelectionBar.Visibility!=Visibility.Visible)return;
        Append(SelectionActions,IconBtn("x",()=>{
            selection.Clear();selectMode=false;UpdateGallerySelection();
            gallerySelect?.Focus();
        },"Clear selection",28,28));
        Append(SelectionActions,T($"{selection.Count} selected",13,"Fg1",true),8);
        Append(SelectionActions,Btn("Tags",async()=>await BulkTagsAsync(),null,"GhostButton",28,"BulkTags"),4);
        Button? more=null;
        more=Btn("More",()=>{
            if(more!=null)PrepareSelectedClipMenu(more).IsOpen=true;
        },"more","GhostButton",28,"SelectedClipMore");
        AutomationProperties.SetName(more,"More selected clip actions");
        Append(SelectionActions,more,4);
        if(NativeTrashSelection.CanConfirm(selection.Count))
            Append(SelectionActions,Btn("Delete",async()=>await TrashClipsAsync(selection.ToArray()),"trash","GhostButton",28,"TrashSelected"),4);
        else
        {
            var limit=T("Delete limit reached",12,"Fg2");
            limit.ToolTip=NativeTrashSelection.LimitMessage;
            AutomationProperties.SetName(limit,NativeTrashSelection.LimitMessage);
            Append(SelectionActions,limit,4);
        }
    }
    internal ContextMenu PrepareSelectedClipMenu(FrameworkElement target)
    {
        var ids=selection.ToArray();
        var actions=new List<(string,Action)>();
        void Add(string name,Action action)=>actions.Add((name,()=>{
            if(!closed&&IsGallery&&!loading&&error.Length==0&&selection.SetEquals(ids))action();
        }));
        if(clips.Any(c=>!selection.Contains(c.Id)))
            Add("Select loaded clips",()=>{selection.UnionWith(clips.Select(c=>c.Id));UpdateGallerySelection();});
        Add("Add to favorites",async()=>await BulkFavoriteAsync(true));
        Add("Remove from favorites",async()=>await BulkFavoriteAsync(false));
        if(Muninn.Library.PersonalLibrary.Enabled&&ids.Length<=64)
            Add("Physical folder tag",async()=>await PhysicalFolderTagAsync());
        Add("Manage cross-game collections",async()=>await ManageReferenceCollectionsAsync());
        Add("Assign to game folder",async()=>await ManageCollectionsAsync());
        if(Muninn.Library.PersonalLibrary.Enabled&&clips.Any(SelectedMkv))
            Add("Remux to MP4",async()=>await RemuxClipsAsync(selectedOnly:true));
        if(BetaLibraryPresentation.MontageAvailable&&ids.Length is >=2 and <=16&&clips.Count(c=>selection.Contains(c.Id))==ids.Length)
            Add("Montage",async()=>await CombineSelectedAsync());
        if(ids.Length is >=2 and <=128)Add("Find overlaps",async()=>await FindOverlapsAsync(ids));
        if(ids.Length is >=1 and <=32)
        {
            if(!NativePreviewGate.Protected&&Application.Current is App {NativeProduction:true})
                Add("Send to phone",async()=>await SendToPhoneAsync(ids));
            Add("Copy selected clips to folder",async()=>await CopyGalleryClipsAsync(ids));
        }
        return PrepareGalleryMenu(target,actions,false,_=>{},aboveTarget:true);
    }
    private void OnKey(object sender,KeyEventArgs e)
    {
        if(e.Handled||modalDepth>0||JobsPageOpen)return;
        if(IsGallery&&e.Key==Key.Escape&&activeGalleryMenu!=null){CloseGalleryMenu(keyboardDismiss:true);e.Handled=true;return;}
        if(MediaTourActive && e.Key==Key.Escape && fullscreen==null && videoCrop==null &&
            Ancestor<ComboBox>(e.OriginalSource as DependencyObject)?.IsDropDownOpen!=true)
        {
            EndMediaTour();
            e.Handled=true;
            return;
        }
        if(MediaTourActive)
        {
            if(e.Key is not (Key.Tab or Key.Enter or Key.Space or Key.System))e.Handled=true;
            return;
        }
        if(IsGallery&&e.Key==Key.Escape&&drawer&&width<=1100){drawer=false;ApplyViewport();galleryDrawer?.Focus();e.Handled=true;return;}
        if(IsGallery)SetGalleryKeyboardInput(true);
        if(Ancestor<Button>(e.OriginalSource as DependencyObject)?.Tag as string=="NativeHotkeyCapture")return;if(Ancestor<System.Windows.Controls.Primitives.Thumb>(e.OriginalSource as DependencyObject)!=null)return;if(IsGallery&&Keyboard.Modifiers.HasFlag(ModifierKeys.Control)&&e.Key==Key.K){Search.Focus();Search.SelectAll();e.Handled=true;return;}
        if(e.OriginalSource is TextBoxBase||Ancestor<TextBoxBase>(e.OriginalSource as DependencyObject)!=null||Ancestor<ComboBox>(e.OriginalSource as DependencyObject)!=null)return;
        if((IsGallery||page is "Player" or "Editor")&&e.Key==Key.O&&Keyboard.Modifiers==ModifierKeys.Control)
        {e.Handled=true;if(!e.IsRepeat)_=OpenFileAsync();return;}
        if(!IsGallery){if(page is "Player" or "Editor")HandleMediaKey(e);return;}
        if(e.Key==Key.D0&&Keyboard.Modifiers==ModifierKeys.Control){SetGallerySize("M");e.Handled=true;}
        else if(e.Key==Key.Escape){selection.Clear();selectMode=false;UpdateGallerySelection();e.Handled=true;}else if(e.Key==Key.A&&Keyboard.Modifiers.HasFlag(ModifierKeys.Control)){selectMode=true;selection.UnionWith(clips.Select(c=>c.Id));UpdateGallerySelection();e.Handled=true;}
        else if(e.Key==Key.Delete&&selection.Count>0){if(!e.IsRepeat)_=TrashClipsAsync(selection.ToArray());e.Handled=true;}
        else if(e.Key==Key.F2&&selection.Count==1&&clips.FirstOrDefault(c=>selection.Contains(c.Id)) is {} c){Rename(c);e.Handled=true;}
    }
    private void DisposeWindow()
    {
        PendingSource.Changed -= QueueTransferRefresh;
        if(closed)return;closed=true;CloseGalleryMenu();visibleGalleryReveals.Clear();StopRecorderView();StopTitleActivity();DisposeShellStorage();StopGalleryHover();StopGalleryZoom(false);StopGalleryWatcher();StopGalleryScroll(false);visibleAges.Clear();visibleFavoriteCards.Clear();visibleSelectionUpdates.Clear();StopDiscoveryView();searchTimer.Stop();resizeTimer.Stop();HideToast();ageTimer.Stop();queryLifetime?.Cancel();lifetime.Cancel();session.Published-=OnPublished;Muninn.Recording.ReplayAutoConsolidation.Current.Combined-=OnAutomaticCombination;Muninn.Media.ClipProcessing.Releasing-=ReleaseForProcessingAsync;Muninn.Media.ClipProcessing.Settled-=OnProcessingSettled;System.Diagnostics.Debug.Assert(player==null&&surface==null&&edit==null,"Native close must await media release.");images.Clear();imageLru.Clear();GalleryList.ItemsSource=null;session.Dispose();lifetime.Dispose();
    }
}
