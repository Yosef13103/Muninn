using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using QuickClip.Discovery;

namespace QuickClip.NativeUi;

/// <summary>Complete native catalogue presentation. Mutations delegated to authoritative host.
/// Geometry follows the owner-approved v2 Games capture: 248-DIP sidebar (an overlay drawer at or below
/// 1032 view DIP), 52-DIP header, 32-DIP table head and 48-DIP rows on the V2.2 seven-column grid
/// (gap 10; compact preserves Record), and a 340-DIP detail docked with 12-DIP margins or overlaid
/// 10 DIP from the edges when the workspace is narrow. Identical refreshes keep rows, containers,
/// artwork, details, selection and focus; only real changes update in place.</summary>
internal sealed class NativeGamesView:UserControl
{
    internal const double SidebarWidth=248,DetailWidth=340,DetailColumn=352,DrawerBreakpoint=1032,DockedDetailMinimum=900;
    internal static int StoreColumns(double available)=>Math.Clamp((int)(Math.Max(0,available)/190),1,5);
    private const string ReadyHelp="Games marked Ready record when replay is on and their display is allowed.";

    /// <summary>Stable per-game projection. Identity survives identical refreshes so realized containers and
    /// decoded artwork stay in place; changed catalogue data updates the same instance.</summary>
    internal sealed class Row:INotifyPropertyChanged
    {
        private NativeGameRow game;private string providerLabel,recording;private bool compact,canRecord;private ImageSource? artwork;
        internal Row(NativeGameRow game,string providerLabel,string recording){this.game=game;this.providerLabel=providerLabel;this.recording=recording;}
        public NativeGameRow Game=>game;
        public string Id=>game.Id;
        public string Name=>game.Name;
        public string Provider=>game.Provider;
        public string ProviderLabel=>providerLabel;
        public string Recording=>recording;
        public bool CaptureEnabled=>game.CaptureEnabled;
        public string RecordId=>"GameRowRecord:"+Id;
        public string RecordLabel=>"Record "+Name;
        public bool CanRecord{get=>canRecord;set{if(canRecord==value)return;canRecord=value;Changed(nameof(CanRecord));}}
        public string State=>StateLabel(game);
        public string StateKey=>!game.CaptureEnabled?"muted":game.Ready?"ok":"warn";
        public string Reason=>ReasonText(game,providerLabel);
        public string SubLine=>compact?JoinParts(providerLabel,Reason):Reason;
        public bool HasSubLine=>SubLine.Length>0;
        public string Initial=>InitialOf(game.Name);
        public Brush Swatch=>SwatchFor(game.Id);
        public bool Compact{get=>compact;set{if(compact==value)return;compact=value;Changed(nameof(Compact));Changed(nameof(SubLine));Changed(nameof(HasSubLine));}}
        public ImageSource? Artwork{get=>artwork;set{if(ReferenceEquals(artwork,value))return;artwork=value;Changed(nameof(Artwork));Changed(nameof(HasArtwork));}}
        public bool HasArtwork=>artwork!=null;
        public string AccessibleName=>$"{Name}, {State}";
        public string HelpText=>string.Join(". ",new[]{"Found via "+providerLabel,"Profile: "+recording,Reason}.Where(x=>x.Length>0));
        internal bool Update(NativeGameRow next,string label,string profile)
        {
            if(next==game&&label==providerLabel&&profile==recording)return false;
            game=next;providerLabel=label;recording=profile;Changed(string.Empty);return true;
        }
        public override string ToString()=>AccessibleName;
        public event PropertyChangedEventHandler? PropertyChanged;
        private void Changed(string name)=>PropertyChanged?.Invoke(this,new PropertyChangedEventArgs(name));
    }

    /// <summary>Canonical .gtr grid shared by the table head and every row, so header labels and cells align exactly.</summary>
    internal sealed class GameTablePanel:Panel
    {
        public static readonly DependencyProperty CompactProperty=DependencyProperty.Register(nameof(Compact),typeof(bool),typeof(GameTablePanel),
            new FrameworkPropertyMetadata(false,FrameworkPropertyMetadataOptions.AffectsMeasure|FrameworkPropertyMetadataOptions.AffectsArrange));
        public bool Compact{get=>(bool)GetValue(CompactProperty);set=>SetValue(CompactProperty,value);}
        // Approved .gtr.g22: 32 | minmax(140,1.4fr) | minmax(90,.8fr) |
        // minmax(120,1fr) | 120 | 72 | 20, with 10-DIP gaps.
        internal const double Gap=10;
        internal static double[] Columns(double width,bool compact)
        {
            width=Math.Max(0,width);
            if(compact)
            {
                // Preserve the recording switch and detail affordance at narrow widths.
                double status=Math.Clamp(width-32-36-20-4*Gap-100,0,120);
                return [32,Math.Max(0,width-(32+status+36+20+4*Gap)),0,0,status,36,20];
            }
            var available=Math.Max(0,width-(32+120+72+20+6*Gap));
            double[] flex=[140,90,120],weights=[1.4,.8,1];
            if(available<350)for(int i=0;i<3;i++)flex[i]*=available/350;
            else
            {
                var remaining=available;var total=3.2;var fixedColumns=new bool[3];
                for(int pass=0;pass<3;pass++)
                {
                    bool changed=false;
                    for(int i=0;i<3;i++)if(!fixedColumns[i]&&remaining*weights[i]/total<flex[i])
                    {fixedColumns[i]=true;remaining-=flex[i];total-=weights[i];changed=true;}
                    if(!changed)break;
                }
                for(int i=0;i<3;i++)if(!fixedColumns[i])flex[i]=remaining*weights[i]/total;
            }
            return [32,flex[0],flex[1],flex[2],120,72,20];
        }
        protected override Size MeasureOverride(Size availableSize)
        {
            double width=double.IsFinite(availableSize.Width)?availableSize.Width:720;
            var columns=Columns(width,Compact);double height=0;
            for(int i=0;i<InternalChildren.Count;i++)
            {
                var child=InternalChildren[i];if(child==null)continue;
                child.Measure(new Size(i<columns.Length?columns[i]:0,availableSize.Height));
                height=Math.Max(height,child.DesiredSize.Height);
            }
            return new Size(width,height);
        }
        protected override Size ArrangeOverride(Size finalSize)
        {
            var columns=Columns(finalSize.Width,Compact);double x=0;
            for(int i=0;i<InternalChildren.Count;i++)
            {
                var child=InternalChildren[i];if(child==null)continue;
                double width=i<columns.Length?columns[i]:0;
                if(width<=0){child.Arrange(new Rect(x,0,0,finalSize.Height));continue;}
                child.Arrange(new Rect(x,0,width,finalSize.Height));x+=width+Gap;
            }
            return finalSize;
        }
    }

    /// <summary>Keep search and at least one game row reachable while the management section
    /// scrolls at short heights. Measure actual wrapped controls before allocating the catalogue.</summary>
    internal sealed class CataloguePanel:Panel
    {
        private const double MinimumCatalogue=80;
        protected override Size MeasureOverride(Size available)
        {
            if(InternalChildren.Count!=4)return available;
            double width=double.IsFinite(available.Width)?available.Width:720;
            var management=InternalChildren[0];var controls=InternalChildren[1];var message=InternalChildren[2];var table=InternalChildren[3];
            controls.Measure(new Size(width,double.PositiveInfinity));message.Measure(new Size(width,double.PositiveInfinity));
            double fixedHeight=controls.DesiredSize.Height+message.DesiredSize.Height;
            double budget=double.IsFinite(available.Height)?Math.Max(0,available.Height-fixedHeight-MinimumCatalogue):double.PositiveInfinity;
            management.Measure(new Size(width,budget));
            double used=management.DesiredSize.Height+fixedHeight;
            table.Measure(new Size(width,double.IsFinite(available.Height)?Math.Max(0,available.Height-used):double.PositiveInfinity));
            return new Size(width,used+table.DesiredSize.Height);
        }
        protected override Size ArrangeOverride(Size final)
        {
            if(InternalChildren.Count!=4)return final;
            double fixedHeight=InternalChildren[1].DesiredSize.Height+InternalChildren[2].DesiredSize.Height;
            double managementHeight=Math.Min(InternalChildren[0].DesiredSize.Height,Math.Max(0,final.Height-fixedHeight-MinimumCatalogue));
            double y=0;
            for(int i=0;i<4;i++)
            {
                double h=i==0?managementHeight:i==3?Math.Max(0,final.Height-y):Math.Min(InternalChildren[i].DesiredSize.Height,Math.Max(0,final.Height-y));
                InternalChildren[i].Arrange(new Rect(0,y,final.Width,h));y+=h;
            }
            return final;
        }
    }

    /// <summary>Reports container realization so artwork is requested only for visible rows and released when recycled.</summary>
    internal sealed class GameList:ListBox
    {
        internal event Action<Row>? Realized;
        internal event Action<Row>? Cleared;
        protected override void PrepareContainerForItemOverride(DependencyObject element,object item)
        {
            base.PrepareContainerForItemOverride(element,item);
            if(element is not ListBoxItem container||item is not Row row)return;
            container.SetBinding(AutomationProperties.NameProperty,new Binding(nameof(Row.AccessibleName)));
            container.SetBinding(AutomationProperties.HelpTextProperty,new Binding(nameof(Row.HelpText)));
            container.SetBinding(AutomationProperties.ItemStatusProperty,new Binding(nameof(Row.State)));
            AutomationProperties.SetAutomationId(container,"GameRow:"+row.Id);
            Realized?.Invoke(row);
        }
        protected override void ClearContainerForItemOverride(DependencyObject element,object item)
        {
            if(item is Row row)Cleared?.Invoke(row);
            base.ClearContainerForItemOverride(element,item);
        }
    }

    /// <summary>Canonical .sw switch that stays a Button (Invoke for automation) and also exposes Toggle state.</summary>
    internal sealed class SwitchButton:Button
    {
        public static readonly DependencyProperty IsOnProperty=DependencyProperty.Register(nameof(IsOn),typeof(bool),typeof(SwitchButton),
            new FrameworkPropertyMetadata(false,(d,e)=>((SwitchButton)d).OnIsOnChanged((bool)e.OldValue,(bool)e.NewValue)));
        private readonly Border track=new(){Width=36,Height=20,CornerRadius=new CornerRadius(10)};
        private readonly Border hover=new(){Width=36,Height=20,CornerRadius=new CornerRadius(10),Opacity=0,IsHitTestVisible=false};
        private readonly System.Windows.Shapes.Ellipse thumb=new(){Width=14,Height=14,Margin=new Thickness(3,3,0,0),HorizontalAlignment=HorizontalAlignment.Left,VerticalAlignment=VerticalAlignment.Top};
        private readonly TranslateTransform shift=new();
        public bool IsOn{get=>(bool)GetValue(IsOnProperty);set=>SetValue(IsOnProperty,value);}
        public SwitchButton()
        {
            Template=new ControlTemplate(typeof(Button)){VisualTree=new FrameworkElementFactory(typeof(ContentPresenter))};
            Width=36;Height=20;MinWidth=0;MinHeight=0;Padding=new Thickness(0);Background=Brushes.Transparent;Cursor=Cursors.Hand;
            HorizontalAlignment=HorizontalAlignment.Left;VerticalAlignment=VerticalAlignment.Center;
            SetResourceReference(FocusVisualStyleProperty,"FocusRing");
            hover.SetResourceReference(Border.BackgroundProperty,"OnAccent");
            thumb.RenderTransform=shift;
            var face=new Grid{Width=36,Height=20};face.Children.Add(track);face.Children.Add(thumb);face.Children.Add(hover);
            Content=face;
            MouseEnter+=(_,_)=>hover.Opacity=IsEnabled?0.08:0;MouseLeave+=(_,_)=>hover.Opacity=0;
            IsEnabledChanged+=(_,_)=>Opacity=IsEnabled?1:0.4;
            Apply(false);
        }
        private void OnIsOnChanged(bool old,bool value)
        {
            Apply(true);
            if(UIElementAutomationPeer.FromElement(this) is SwitchPeer peer)peer.RaiseToggle(old,value);
        }
        private void Apply(bool animate)
        {
            track.SetResourceReference(Border.BackgroundProperty,IsOn?"Accent":"Press");
            thumb.SetResourceReference(System.Windows.Shapes.Shape.FillProperty,IsOn?"OnAccent":"Fg2");
            double from=shift.X,to=IsOn?16:0;
            shift.BeginAnimation(TranslateTransform.XProperty,null);shift.X=to;
            if(animate&&IsLoaded&&!LayoutMotion.ReducedMotion&&Math.Abs(from-to)>.5)
                shift.BeginAnimation(TranslateTransform.XProperty,new DoubleAnimation(from,to,TimeSpan.FromMilliseconds(120))
                    {EasingFunction=new CubicEase{EasingMode=EasingMode.EaseOut},FillBehavior=FillBehavior.Stop});
        }
        protected override AutomationPeer OnCreateAutomationPeer()=>new SwitchPeer(this);
        private sealed class SwitchPeer:ButtonAutomationPeer,IToggleProvider
        {
            internal SwitchPeer(SwitchButton owner):base(owner){}
            public override object GetPattern(PatternInterface patternInterface)=>patternInterface==PatternInterface.Toggle?this:base.GetPattern(patternInterface);
            public ToggleState ToggleState=>((SwitchButton)Owner).IsOn?ToggleState.On:ToggleState.Off;
            public void Toggle()
            {
                if(!IsEnabled())throw new ElementNotEnabledException();
                ((IInvokeProvider)this).Invoke();
            }
            internal void RaiseToggle(bool old,bool value)=>
                RaisePropertyChangedEvent(TogglePatternIdentifiers.ToggleStateProperty,old?ToggleState.On:ToggleState.Off,value?ToggleState.On:ToggleState.Off);
        }
    }

    private static readonly Brush[] Swatches=CreateSwatches();
    private static readonly Brush SwatchInk=Frozen(Color.FromArgb(0xA6,0,0,0)),DiscordBrand=Frozen(Color.FromRgb(88,101,242));
    private static readonly Geometry ChevronGeometry=FrozenPath("M5.25,3.5 L8.75,7 L5.25,10.5"),RowTileClip=FrozenRect(28,8),DetailTileClip=FrozenRect(80,11);

    private NativeGameBindings? bindings;
    private NativeGameRow[] rows=[];
    private readonly Dictionary<string,Row> rowCache=new(StringComparer.Ordinal);
    private ObservableCollection<Row> items=new();
    private readonly HashSet<Row> realized=new();
    // Retain a small number of recently recycled row images across measure/reflow.
    // The artwork service still owns the authoritative decoded cache.
    private readonly LinkedList<Row> recycledArtwork=new();
    private readonly HashSet<Row> artworkResolved=new();
    private const int RecycledArtworkLimit=64;
    private readonly Dictionary<Row,CancellationTokenSource> artworkLoads=new();
    private IReadOnlyDictionary<string,string> profileLabels=new Dictionary<string,string>();
    private Dictionary<string,string> providerLabels=new(StringComparer.OrdinalIgnoreCase);
    private readonly TextBox search=new(){MinWidth=0,Width=240,Height=28,MaxLength=256};
    private readonly TextBlock status=Txt("",12,"Fg3",false,18),count=Txt("",12,"Fg3",false,18,TextWrapping.NoWrap),message=Txt("",12,"Fg2");
    private readonly GameList list=new();
    private readonly ComboBox providers=new(){MinWidth=0,Height=32};
    private readonly Grid shell=new();
    private readonly StackPanel sidebar=new(){Margin=new Thickness(8,8,8,12)};
    private readonly Border sidebarPanel=new(),sidebarRing=new(){IsHitTestVisible=false};
    private readonly TranslateTransform sidebarSlide=new();
    private readonly Dictionary<string,(Grid Tile,ToggleButton Enable,Button Refresh,Button Filter)> storeTiles=new(StringComparer.OrdinalIgnoreCase);
    private readonly UniformGrid sourceRows=new(){Columns=2,Margin=new Thickness(-4,0,-4,0)};
    private readonly ScrollViewer sourceScroll=new(){VerticalScrollBarVisibility=ScrollBarVisibility.Auto,HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled,Focusable=false};
    private readonly ScrollViewer managementScroll=new(){VerticalScrollBarVisibility=ScrollBarVisibility.Auto,HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled,Focusable=false};
    private readonly StackPanel storeSection=new(){Margin=new Thickness(0,0,0,12)};
    private readonly Border storeFilterBar=new(){CornerRadius=new CornerRadius(8),BorderThickness=new Thickness(1),Padding=new Thickness(10,6,10,6),Margin=new Thickness(0,4,0,0),Visibility=Visibility.Collapsed};
    private readonly TextBlock storeFilterText=Txt("",12,"Fg1",false,18);
    private readonly TextBlock storeCount=Txt("",12,"Fg3",false,18,TextWrapping.NoWrap);
    private readonly Button storesCollapse,enableStores,disableStores;
    private bool storesOpen=true;
    private readonly StackPanel folderRows=new();
    private NativeGameRoot[] renderedRoots=[];
    private readonly List<(SwitchButton Enable,Button Refresh,Button Remove,TextBlock Kind)> folderActions=[];
    private NativeGameSource[] renderedSources=[];
    private readonly Grid header=new();
    private readonly WrapPanel headerActions=new(){HorizontalAlignment=HorizontalAlignment.Right,VerticalAlignment=VerticalAlignment.Center};
    private readonly Button sidebarToggle,closeFilters,allSources,addFolder,scan,pause,refresh,add,closeDetails;
    private readonly ToggleButton discordToggle=new(){Width=36,Height=20},desktopToggle=new(){Width=36,Height=20},autoScan=new(){Width=36,Height=20};
    private readonly Button discordSettings,utilitySettings;
    private Action? openUtilitySettings;
    private Action? openDiscordSettings;
    private readonly ContentControl discordPill=new(),desktopPill=new();
    private readonly Grid appGrid=new(){HorizontalAlignment=HorizontalAlignment.Left};
    private readonly Grid discoveryGrid=new(){VerticalAlignment=VerticalAlignment.Center};
    private readonly Grid discoverySearch=new();
    private readonly Border discordCard,desktopCard;
    private readonly Border tableHeader=new(){Height=32,Padding=new Thickness(12,0,12,0)};
    private readonly GameTablePanel tableHeaderCells=new(){VerticalAlignment=VerticalAlignment.Center};
    private readonly TextBlock headerSource,headerRecording;
    private readonly StackPanel estate=new(){HorizontalAlignment=HorizontalAlignment.Center,VerticalAlignment=VerticalAlignment.Top,Margin=new Thickness(20,62,20,0),IsHitTestVisible=false};
    private readonly TextBlock estateTitle=Txt("",18,"Fg1",true,18),estateText=Txt("",13,"Fg2",false,20);
    private readonly DispatcherTimer appStatusTimer=new(){Interval=TimeSpan.FromSeconds(1)};
    private sealed record ProviderChoice(string? Provider,string Label){public override string ToString()=>Label;}
    private readonly Grid body=new();
    private readonly Border details=new(),detailRing=new(){IsHitTestVisible=false},detailTile=new();
    private readonly TranslateTransform detailSlide=new();
    private readonly ScrollViewer detailScroll=new();
    private readonly Grid detailHeader=new();
    private readonly StackPanel detailBody=new(){Margin=new Thickness(16,0,16,16)};
    private readonly TextBlock detailName=Txt("",16,"Fg1",true,20),detailSub=Txt("",12,"Fg2",false,18),detailInitial=new();
    private readonly Image detailImage=new(){Stretch=Stretch.Uniform,StretchDirection=StretchDirection.DownOnly,IsHitTestVisible=false};
    private readonly List<UIElement> detailActions=[];
    private Action? syncProfileActions,syncExecutablePaging;
    private int executablePage;
    private const int ExecutablePageSize=100;
    private Row? detailRow;private NativeGameRow? detailGame;private NativeGameDetails? detailData;
    private string? detailError,detailLabels;private bool detailBound,detailArtworkStale,detailHasPreferredArtwork;
    private readonly Dictionary<string,(Button Button,VIcon Icon,TextBlock Count)> filterButtons=new();
    private readonly CancellationTokenSource lifetime=new();
    private CancellationTokenSource? detailArtwork;
    private string? selectedId;
    private bool busy,refreshing,wide=true,scanning,disposed,compactTable,drawerOpen,initialLoad=true;
    private string filter="all";
    internal Border SetupGuideSlot { get; } = new() { MaxWidth = 900, Margin = new Thickness(20, 0, 16, 0) };

    internal NativeGamesView(Action onScan,Action onPause,Action refreshAction)
    {
        Resources.MergedDictionaries.Add(new ResourceDictionary{Source=new Uri("/Muninn;component/NativeUi/GameStoreControls.xaml",UriKind.Relative)});
        AutomationProperties.SetAutomationId(this,"NativeGamesWorkspace");
        var root=new Grid();
        shell.ColumnDefinitions.Add(new(){Width=new GridLength(SidebarWidth)});
        shell.ColumnDefinitions.Add(new(){Width=new GridLength(1,GridUnitType.Star)});

        // Sidebar (.side): 48-DIP top row, 8-DIP scroll padding, 32-DIP items, 28-DIP section titles.
        AutomationProperties.SetAutomationId(sidebarPanel,"GameSidebar");AutomationProperties.SetName(sidebarPanel,"Game filters");
        sidebarPanel.CornerRadius=new CornerRadius(12,0,0,0);sidebarPanel.SetResourceReference(Border.BackgroundProperty,"Side");
        sidebarRing.CornerRadius=sidebarPanel.CornerRadius;sidebarRing.BorderThickness=new Thickness(1,1,0,0);sidebarRing.SetResourceReference(Border.BorderBrushProperty,"Line");
        var sideDock=new DockPanel{RenderTransform=sidebarSlide};
        var sideTop=new Border{Height=48,Padding=new Thickness(14,12,10,6)};
        var sideTitle=Txt("Games & apps",14,"Fg1",true,18,TextWrapping.NoWrap);sideTitle.VerticalAlignment=VerticalAlignment.Center;
        var sideHeader=new DockPanel();closeFilters=Btn("","GameCloseFilters",()=>SetDrawer(false,true),"SmallGhostButton","Close game filters","x");closeFilters.Width=26;closeFilters.Padding=new Thickness(0);closeFilters.Visibility=Visibility.Collapsed;DockPanel.SetDock(closeFilters,Dock.Right);sideHeader.Children.Add(closeFilters);sideHeader.Children.Add(sideTitle);sideTop.Child=sideHeader;
        DockPanel.SetDock(sideTop,Dock.Top);sideDock.Children.Add(sideTop);
        sideDock.Children.Add(new ScrollViewer{Content=sidebar,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled,Focusable=false});
        var sideLayer=new Grid();sideLayer.Children.Add(sideDock);sideLayer.Children.Add(sidebarRing);sidebarPanel.Child=sideLayer;
        foreach(var (key,label,icon) in new[]{("all","All","grid"),("on","Ready","checkc"),("needs","Needs attention","alert"),("off","Not recorded","eye")})
        {
            var item=FilterItem(key,label,icon);filterButtons[key]=item;sidebar.Children.Add(item.Button);
        }
        AutomationProperties.SetHelpText(filterButtons["on"].Button,ReadyHelp);filterButtons["on"].Button.ToolTip=ReadyHelp;
        // Preserve source filtering for manual and folder entries, independently of discovery.
        sidebar.Children.Add(SectionTitle("Catalogue source"));
        AutomationProperties.SetAutomationId(providers,"GameProvider");AutomationProperties.SetName(providers,"Game provider");
        providers.SelectionChanged+=(_,_)=>{if(!refreshing)Filter();};
        providers.Margin=new Thickness(0,0,0,8);providers.HorizontalAlignment=HorizontalAlignment.Stretch;sidebar.Children.Add(providers);
        sidebar.Children.Add(SectionTitle("Folders and collections"));
        sidebar.Children.Add(folderRows);
        addFolder=SidebarAction("Add folder or collection…","folderplus","GameAddFolder",ShowFolderMenu);
        AutomationProperties.SetName(addFolder,"Add folder or collection");addFolder.ToolTip="Add one game folder or a collection folder containing several games";
        sidebar.Children.Add(addFolder);
        shell.Children.Add(sidebarPanel);Grid.SetColumn(root,1);shell.Children.Add(root);

        // Header (.hdr): 52 DIP, padding 0 16 0 20, title 16/600, summary 12 fg3 after an 8-DIP gap, sm actions.
        root.RowDefinitions.Add(new(){Height=GridLength.Auto,MinHeight=52});
        root.RowDefinitions.Add(new(){Height=new GridLength(1,GridUnitType.Star)});
        AutomationProperties.SetAutomationId(header,"GameWorkspaceHeader");header.Margin=new Thickness(20,0,16,0);header.MinHeight=52;
        header.RowDefinitions.Add(new(){Height=GridLength.Auto,MinHeight=52});header.RowDefinitions.Add(new(){Height=GridLength.Auto});
        header.ColumnDefinitions.Add(new(){Width=new GridLength(1,GridUnitType.Star)});header.ColumnDefinitions.Add(new(){Width=GridLength.Auto});
        var title=new DockPanel{LastChildFill=true,VerticalAlignment=VerticalAlignment.Center};
        sidebarToggle=Btn("","GameSidebarToggle",()=>SetDrawer(!drawerOpen,true),"GhostButton","Show game filters","menu");
        sidebarToggle.Width=32;sidebarToggle.MinWidth=32;sidebarToggle.Padding=new Thickness(0);sidebarToggle.Margin=new Thickness(0,0,8,0);
        sidebarToggle.ToolTip="Show or hide game filters";DockPanel.SetDock(sidebarToggle,Dock.Left);title.Children.Add(sidebarToggle);
        var heading=Txt("Games & apps",16,"Fg1",true,18,TextWrapping.NoWrap);heading.VerticalAlignment=VerticalAlignment.Center;
        AutomationProperties.SetAutomationId(heading,"GameWorkspaceTitle");DockPanel.SetDock(heading,Dock.Left);title.Children.Add(heading);
        count.Margin=new Thickness(8,0,0,0);count.VerticalAlignment=VerticalAlignment.Center;count.TextTrimming=TextTrimming.CharacterEllipsis;
        AutomationProperties.SetAutomationId(count,"GameCatalogueSummary");title.Children.Add(count);header.Children.Add(title);
        scan=Btn("Scan now","ScanGames",onScan,"StandardButton",null,"refresh",true);scan.ToolTip="Scan enabled stores and folders now";
        pause=Btn("Pause scan","PauseGames",onPause,"GhostButton",null,null,true);
        refresh=Btn("Refresh","RefreshGames",refreshAction,"GhostButton","Refresh game list",null,true);refresh.ToolTip="Reload the list from the current catalogue";
        add=Btn("Add game…","AddGame",ShowAddMenu,"PrimaryButton","Add game","plus",true);
        foreach(var button in new[]{scan,pause,refresh,add}){if(headerActions.Children.Count>0)button.Margin=new Thickness(8,0,0,0);headerActions.Children.Add(button);}
        Grid.SetColumn(headerActions,1);header.Children.Add(headerActions);root.Children.Add(header);

        // Catalogue column (.gm-list): padding 0 20 24; Apps, Games, discovery row, table.
        body.ColumnDefinitions.Add(new(){Width=new GridLength(1,GridUnitType.Star)});
        body.ColumnDefinitions.Add(new(){Width=new GridLength(0)});
        var left=new CataloguePanel{Margin=new Thickness(20,4,20,24)};
        var apps=new StackPanel();
        var appHeading=new DockPanel();
        utilitySettings=Btn("Manage utilities","GameUtilitySettings",()=>{if(!busy&&!disposed)openUtilitySettings?.Invoke();},"SmallGhostButton","Manage recordable applications and priority","sliders",true);
        utilitySettings.Visibility=Visibility.Collapsed;utilitySettings.ToolTip="Open Recording settings at Utility priority. No recording starts here.";
        DockPanel.SetDock(utilitySettings,Dock.Right);appHeading.Children.Add(utilitySettings);
        var appTitle=Txt("Apps",13,"Fg1",true,18);appTitle.VerticalAlignment=VerticalAlignment.Center;appHeading.Children.Add(appTitle);apps.Children.Add(appHeading);
        appGrid.Margin=new Thickness(0,8,0,18);
        appGrid.ColumnDefinitions.Add(new(){Width=GridLength.Auto});appGrid.ColumnDefinitions.Add(new(){Width=GridLength.Auto});
        appGrid.RowDefinitions.Add(new(){Height=GridLength.Auto});appGrid.RowDefinitions.Add(new(){Height=GridLength.Auto});
        discordSettings=Btn("Settings","GameDiscordSettings",()=>{if(!busy&&!disposed)openDiscordSettings?.Invoke();},
            "SmallGhostButton","Open Discord capture settings");
        discordSettings.ToolTip="Configure Discord capture edition and mode";discordSettings.Visibility=Visibility.Collapsed;
        discordCard=AppCard("Discord","Records authorized Discord windows; eligible games take priority.","headset",true,discordPill,discordToggle,discordSettings);
        AutomationProperties.SetAutomationId(discordCard,"DiscordAppCard");appGrid.Children.Add(discordCard);
        discordToggle.SetResourceReference(StyleProperty,"MuninnSettingsSwitch");
        AutomationProperties.SetAutomationId(discordToggle,"GameDiscordCapture");AutomationProperties.SetName(discordToggle,"Discord capture");
        AutomationProperties.SetHelpText(discordToggle,"Discord edition and capture mode stay in Recording settings.");
        discordToggle.Click+=(_,_)=>{if(!refreshing)Run(new(NativeGameCommandKind.SetDiscord,Value:(discordToggle.IsChecked==true).ToString()));};
        AutomationProperties.SetAutomationId(discordPill,"GameDiscordStatus");
        desktopCard=AppCard("Desktop recording","Manual only. Uses an explicitly allowed display.","display",false,desktopPill,desktopToggle);
        desktopToggle.SetResourceReference(StyleProperty,"MuninnSettingsSwitch");
        AutomationProperties.SetAutomationId(desktopToggle,"GameDesktopCapture");AutomationProperties.SetName(desktopToggle,"Desktop capture eligibility");
        AutomationProperties.SetHelpText(desktopToggle,"Enabling permits a later manual request; it does not start recording or allow displays.");
        desktopToggle.Click+=(_,_)=>{if(!refreshing)Run(new(NativeGameCommandKind.SetDesktopCaptureEnabled,Value:(desktopToggle.IsChecked==true).ToString()));};
        AutomationProperties.SetAutomationId(desktopCard,"DesktopAppCard");Grid.SetRow(desktopCard,1);desktopCard.Margin=new Thickness(0,10,0,0);appGrid.Children.Add(desktopCard);
        AutomationProperties.SetAutomationId(desktopPill,"GameDesktopStatus");
        apps.Children.Add(appGrid);
        // V2.1 .gsec/.stores: independent discovery, batch actions and catalogue filtering.
        storesCollapse=Btn("Game stores","GameStoresCollapse",()=>SetStoresOpen(!storesOpen),"SmallGhostButton","Collapse game stores","chevd");
        storesCollapse.ToolTip="Expand or collapse stores without changing discovery";
        enableStores=Btn("Enable all","GameStoresEnableAll",()=>Run(new(NativeGameCommandKind.SetAllProviders,Value:"True")),"SmallGhostButton");
        disableStores=Btn("Disable all","GameStoresDisableAll",()=>Run(new(NativeGameCommandKind.SetAllProviders,Value:"False")),"SmallGhostButton");
        enableStores.ToolTip="Enable discovery for all supported stores";
        disableStores.ToolTip="Disable discovery for all supported stores; existing games remain";
        var storesHeader=new WrapPanel{Margin=new Thickness(0,0,0,4)};storeCount.MinWidth=40;
        foreach(var e in new FrameworkElement[]{storesCollapse,storeCount,enableStores,disableStores})
        {e.Margin=new Thickness(0,0,6,4);e.VerticalAlignment=VerticalAlignment.Center;storesHeader.Children.Add(e);}
        storeSection.Children.Add(storesHeader);
        sourceScroll.Content=sourceRows;AutomationProperties.SetAutomationId(sourceScroll,"GameStoresCards");
        storeSection.Children.Add(sourceScroll);
        allSources=Btn("Clear filter","GameSourceFilterAll",()=>providers.SelectedIndex=0,"SmallGhostButton","Clear source filter","x");
        allSources.ToolTip="Show games from every source without changing discovery";
        storeFilterBar.SetResourceReference(Border.BackgroundProperty,"AccentTint");
        storeFilterBar.SetResourceReference(Border.BorderBrushProperty,"AccentLine");
        var filterLine=new DockPanel();DockPanel.SetDock(allSources,Dock.Right);filterLine.Children.Add(allSources);
        storeFilterText.VerticalAlignment=VerticalAlignment.Center;storeFilterText.Margin=new Thickness(0,0,8,0);filterLine.Children.Add(storeFilterText);
        storeFilterBar.Child=filterLine;storeSection.Children.Add(storeFilterBar);
        AutomationProperties.SetAutomationId(storeSection,"GameStoresSection");
        AutomationProperties.SetAutomationId(storeFilterBar,"GameActiveSourceFilter");
        SetStoresOpen(true);
        apps.Children.Add(storeSection);
        managementScroll.Content=apps;
        AutomationProperties.SetAutomationId(managementScroll,"GameManagementScroll");
        managementScroll.ScrollChanged+=(_,e)=>{if(e.ViewportWidthChange!=0)ApplyManagementWidth();};
        left.Children.Add(managementScroll);
        var catalogueControls=new StackPanel();catalogueControls.Children.Add(Txt("Games",13,"Fg1",true,18));
        var discovery=Surface();AutomationProperties.SetAutomationId(discovery,"GameDiscoveryBar");AutomationProperties.SetHelpText(discovery,ReadyHelp);
        discovery.Padding=new Thickness(14,12,14,12);discovery.Margin=new Thickness(0,8,0,10);discovery.MinHeight=78;
        autoScan.SetResourceReference(StyleProperty,"MuninnSettingsSwitch");autoScan.VerticalAlignment=VerticalAlignment.Center;autoScan.Margin=new Thickness(0,0,8,0);
        AutomationProperties.SetName(autoScan,"Automatically discover installed games");AutomationProperties.SetAutomationId(autoScan,"GameAutoScan");
        AutomationProperties.SetHelpText(autoScan,"Checks the stores turned on in the sidebar and your added folders.");
        autoScan.Click+=(_,_)=>{if(!refreshing)Run(new(NativeGameCommandKind.SetAutoScan,Value:(autoScan.IsChecked==true).ToString().ToLowerInvariant()));};
        Grid.SetRowSpan(autoScan,2);discoveryGrid.Children.Add(autoScan);
        var discText=new StackPanel{VerticalAlignment=VerticalAlignment.Center};
        discText.Children.Add(Txt("Discover installed games automatically",13,"Fg1",true,18));
        AutomationProperties.SetAutomationId(status,"GameDiscoveryStatus");discText.Children.Add(status);
        Grid.SetColumn(discText,1);discoveryGrid.Children.Add(discText);
        discoveryGrid.ColumnDefinitions.Add(new(){Width=GridLength.Auto});discoveryGrid.ColumnDefinitions.Add(new(){Width=new GridLength(1,GridUnitType.Star)});discoveryGrid.ColumnDefinitions.Add(new(){Width=GridLength.Auto});
        discoveryGrid.RowDefinitions.Add(new(){Height=GridLength.Auto});discoveryGrid.RowDefinitions.Add(new(){Height=GridLength.Auto});
        search.SetResourceReference(StyleProperty,"SearchTextBox");
        search.Tag="Search games";search.Padding=new Thickness(32,0,6,0);search.HorizontalAlignment=HorizontalAlignment.Stretch;
        AutomationProperties.SetName(search,"Search games");AutomationProperties.SetAutomationId(search,"GameSearch");
        search.ToolTip="Search game name, source or status";search.TextChanged+=(_,_)=>Filter();
        search.PreviewKeyDown+=(_,e)=>{if(e.Key==Key.Escape&&search.Text.Length>0){search.Clear();e.Handled=true;}};
        discoverySearch.Children.Add(search);
        var searchIcon=new VIcon("search",14){HorizontalAlignment=HorizontalAlignment.Left,VerticalAlignment=VerticalAlignment.Center,Margin=new Thickness(11,0,0,0),IsHitTestVisible=false};
        searchIcon.SetResourceReference(VIcon.InkProperty,"Fg3");discoverySearch.Children.Add(searchIcon);
        discoverySearch.Margin=new Thickness(8,0,0,0);discoverySearch.VerticalAlignment=VerticalAlignment.Center;Grid.SetColumn(discoverySearch,2);discoveryGrid.Children.Add(discoverySearch);
        discovery.Child=discoveryGrid;catalogueControls.Children.Add(discovery);left.Children.Add(catalogueControls);
        message.Margin=new Thickness(0,0,0,8);message.Visibility=Visibility.Collapsed;
        AutomationProperties.SetAutomationId(message,"GameActionMessage");AutomationProperties.SetLiveSetting(message,AutomationLiveSetting.Polite);
        left.Children.Add(message);

        // Table (.gtable): content-sized raised surface clipped to radius 12, 32-DIP head, 48-DIP rows.
        var tableHost=new Grid();
        var listPanel=Surface();listPanel.VerticalAlignment=VerticalAlignment.Top;
        AutomationProperties.SetAutomationId(listPanel,"GameTable");AutomationProperties.SetName(listPanel,"Games");
        listPanel.SizeChanged+=(_,e)=>listPanel.Clip=new RectangleGeometry(new Rect(e.NewSize),12,12);
        var layer=new Grid();listPanel.Child=layer;
        layer.RowDefinitions.Add(new(){Height=GridLength.Auto});layer.RowDefinitions.Add(new(){Height=new GridLength(1,GridUnitType.Star)});
        AutomationProperties.SetAutomationId(tableHeader,"GameTableHeader");
        headerSource=HeaderLabel("Found via");headerRecording=HeaderLabel("Profile");
        tableHeaderCells.Children.Add(new Border());tableHeaderCells.Children.Add(HeaderLabel("Name"));tableHeaderCells.Children.Add(headerSource);
        tableHeaderCells.Children.Add(headerRecording);tableHeaderCells.Children.Add(HeaderLabel("Status"));tableHeaderCells.Children.Add(HeaderLabel("Record"));tableHeaderCells.Children.Add(new Border());
        tableHeader.Child=tableHeaderCells;layer.Children.Add(tableHeader);
        list.Template=ListTemplate();
        list.SetResourceReference(ItemsControl.ItemContainerStyleProperty,"MuninnGameRow");
        list.Background=Brushes.Transparent;list.BorderThickness=new Thickness(0);list.Padding=new Thickness(0);
        list.ItemTemplate=CreateRowTemplate();list.ItemsSource=items;
        list.HorizontalContentAlignment=HorizontalAlignment.Stretch;
        ScrollViewer.SetCanContentScroll(list,true);ScrollViewer.SetHorizontalScrollBarVisibility(list,ScrollBarVisibility.Disabled);
        VirtualizingPanel.SetIsVirtualizing(list,true);VirtualizingPanel.SetVirtualizationMode(list,VirtualizationMode.Recycling);VirtualizingPanel.SetScrollUnit(list,ScrollUnit.Pixel);
        TextSearch.SetTextPath(list,nameof(Row.Name));
        AutomationProperties.SetName(list,"Detected games");AutomationProperties.SetAutomationId(list,"GameList");
        list.Realized+=RowRealized;list.Cleared+=RowCleared;
        list.SelectionChanged+=(_,_)=>ListSelectionChanged();
        list.AddHandler(ScrollViewer.ScrollChangedEvent,new ScrollChangedEventHandler(ListScrolled));
        Grid.SetRow(list,1);layer.Children.Add(list);tableHost.Children.Add(listPanel);
        estateTitle.TextAlignment=TextAlignment.Center;estateText.TextAlignment=TextAlignment.Center;estateText.MaxWidth=440;estateText.Margin=new Thickness(0,10,0,0);
        estate.Children.Add(estateTitle);estate.Children.Add(estateText);estate.Visibility=Visibility.Collapsed;
        AutomationProperties.SetAutomationId(estate,"GameEmptyState");AutomationProperties.SetLiveSetting(estate,AutomationLiveSetting.Polite);
        tableHost.Children.Add(estate);left.Children.Add(tableHost);body.Children.Add(left);

        // Detail (.gm-detail.panel-c): fixed identity header (artwork, name, source, close) over a scrolling body.
        AutomationProperties.SetAutomationId(details,"GameDetailsPanel");AutomationProperties.SetName(details,"Game details");
        details.SetResourceReference(Border.BackgroundProperty,"Raised");details.CornerRadius=new CornerRadius(12);
        detailRing.CornerRadius=new CornerRadius(12);detailRing.BorderThickness=new Thickness(1);detailRing.SetResourceReference(Border.BorderBrushProperty,"Line2");
        detailHeader.Margin=new Thickness(16,16,16,8);
        detailHeader.ColumnDefinitions.Add(new(){Width=GridLength.Auto});detailHeader.ColumnDefinitions.Add(new(){Width=new GridLength(1,GridUnitType.Star)});detailHeader.ColumnDefinitions.Add(new(){Width=GridLength.Auto});
        detailTile.Width=80;detailTile.Height=80;detailTile.CornerRadius=new CornerRadius(11);detailTile.Clip=DetailTileClip;detailTile.VerticalAlignment=VerticalAlignment.Center;
        AutomationProperties.SetAutomationId(detailTile,"GameDetailArtworkTile");
        detailInitial.FontSize=28;detailInitial.FontWeight=FontWeights.ExtraBold;detailInitial.Foreground=SwatchInk;
        detailInitial.HorizontalAlignment=HorizontalAlignment.Center;detailInitial.VerticalAlignment=VerticalAlignment.Center;
        RenderOptions.SetBitmapScalingMode(detailImage,BitmapScalingMode.HighQuality);AutomationProperties.SetAutomationId(detailImage,"GameDetailArtwork");
        detailImage.HorizontalAlignment=HorizontalAlignment.Center;detailImage.VerticalAlignment=VerticalAlignment.Center;
        var tileLayer=new Grid();tileLayer.Children.Add(detailInitial);tileLayer.Children.Add(detailImage);detailTile.Child=tileLayer;detailHeader.Children.Add(detailTile);
        var identity=new StackPanel{VerticalAlignment=VerticalAlignment.Center,Margin=new Thickness(12,0,10,0)};
        detailName.TextTrimming=TextTrimming.CharacterEllipsis;detailName.MaxHeight=40;detailSub.TextTrimming=TextTrimming.CharacterEllipsis;detailSub.MaxHeight=36;
        AutomationProperties.SetAutomationId(detailName,"GameDetailName");AutomationProperties.SetAutomationId(detailSub,"GameDetailSource");
        identity.Children.Add(detailName);identity.Children.Add(detailSub);Grid.SetColumn(identity,1);detailHeader.Children.Add(identity);
        closeDetails=Btn("","CloseGameDetails",CloseDetails,"SmallGhostButton","Close game details","x");
        closeDetails.Width=26;closeDetails.Padding=new Thickness(0);closeDetails.VerticalAlignment=VerticalAlignment.Center;closeDetails.ToolTip="Close details";
        Grid.SetColumn(closeDetails,2);detailHeader.Children.Add(closeDetails);
        DockPanel.SetDock(detailHeader,Dock.Top);
        detailScroll.VerticalScrollBarVisibility=ScrollBarVisibility.Auto;detailScroll.HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled;
        detailScroll.Focusable=false;detailScroll.Content=detailBody;
        var detailDock=new DockPanel{RenderTransform=detailSlide};detailDock.Children.Add(detailHeader);detailDock.Children.Add(detailScroll);
        var detailLayer=new Grid();detailLayer.Children.Add(detailDock);detailLayer.Children.Add(detailRing);details.Child=detailLayer;
        details.Visibility=Visibility.Collapsed;body.Children.Add(details);
        Grid.SetRow(body,1);root.Children.Add(body);
        var workspace = new DockPanel();
        DockPanel.SetDock(SetupGuideSlot, Dock.Top);
        workspace.Children.Add(SetupGuideSlot);
        workspace.Children.Add(shell);
        Content = workspace;

        SizeChanged+=(_,_)=>ApplyLayout();
        PreviewMouseDown+=OnPreviewMouseDown;
        KeyDown+=OnKeyDown;
        appStatusTimer.Tick+=(_,_)=>RefreshAppStatus();
        Loaded+=(_,_)=>{if(!disposed)appStatusTimer.Start();};
        Unloaded+=(_,_)=>{appStatusTimer.Stop();disposed=true;lifetime.Cancel();CancelAllArtwork();detailArtwork?.Cancel();foreach(var row in rowCache.Values)row.Artwork=null;recycledArtwork.Clear();artworkResolved.Clear();detailImage.Source=null;};
        PresentCore([],"Loading catalogue…",false,false);
    }

    // The recording owner supplies the real popup/navigation callback. Do not
    // expose a dead settings action before the host has bound that contract.
    internal FrameworkElement DiscordSettingsAnchor => discordSettings;
    internal void BindDiscordSettings(Action? open)
    {
        openDiscordSettings=open;
        discordSettings.Visibility=open==null?Visibility.Collapsed:Visibility.Visible;
        discordSettings.IsEnabled=open!=null&&!busy&&!disposed;
        InvalidateMeasure();
    }

    internal void BindUtilitySettings(Action? open)
    {
        openUtilitySettings=open;
        utilitySettings.Visibility=open==null?Visibility.Collapsed:Visibility.Visible;
        utilitySettings.IsEnabled=open!=null&&!busy&&!disposed;
    }

    internal void Bind(NativeGameBindings value)
    {
        if(ReferenceEquals(bindings,value))return;
        bindings=value;
        CancelAllArtwork();artworkResolved.Clear();recycledArtwork.Clear();foreach(var row in rowCache.Values)row.Artwork=null;
        detailArtworkStale=detailRow!=null;
        if(detailRow is {} detail)
        {
            detailHasPreferredArtwork=false;var previous=detailArtwork;detailArtwork=null;previous?.Cancel();
            detailImage.Source=null;UpdateDetailTile(detail);
        }
        PresentCore(rows,status.Text,scanning,false);
        foreach(var row in realized.ToArray())if(!artworkResolved.Contains(row)&&!artworkLoads.ContainsKey(row))LoadRowArtwork(row);
    }
    internal void Present(NativeGameRow[] values,string message,bool scanning)=>PresentCore(values,message,scanning,true);
    private void PresentCore(NativeGameRow[] values,string message,bool scanning,bool catalogue)
    {
        if(disposed)return;
        if(catalogue)initialLoad=false;
        rows=values.DistinctBy(r=>r.Id,StringComparer.Ordinal).ToArray();this.scanning=scanning;
        SetText(status,string.IsNullOrWhiteSpace(message)?"Current discovery catalogue":message);
        RefreshProfileLabels();RefreshProviderLabels();SyncRows();
        var previous=(providers.SelectedItem as ProviderChoice)?.Provider;
        refreshing=true;
        try
        {
            var choices=new[]{new ProviderChoice(null,$"All sources ({rows.Length})")}.Concat(rows.Select(g=>g.Provider).Concat((bindings?.Sources()??[]).Select(s=>s.Id)).Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(p=>p,StringComparer.OrdinalIgnoreCase).Select(p=>new ProviderChoice(p,$"{p} ({rows.Count(g=>string.Equals(g.Provider,p,StringComparison.OrdinalIgnoreCase))})"))).ToArray();
            // Identical choices keep the existing items and selection; no ComboBox churn on no-op refresh.
            if(providers.ItemsSource is not ProviderChoice[] current||!current.SequenceEqual(choices))
            {
                providers.ItemsSource=choices;
                providers.SelectedItem=choices.FirstOrDefault(c=>string.Equals(c.Provider,previous,StringComparison.OrdinalIgnoreCase))??choices[0];
            }
        }finally{refreshing=false;}
        Filter();RefreshControls();PresentDetails();
    }
    private void SyncRows()
    {
        var live=new HashSet<string>(StringComparer.Ordinal);
        foreach(var g in rows)
        {
            live.Add(g.Id);
            string label=ProviderLabel(g.Provider),recording=RecordingLabel(g);
            if(rowCache.TryGetValue(g.Id,out var row)){if(row.Update(g,label,recording))ReloadRowArtwork(row);}
            else rowCache[g.Id]=new Row(g,label,recording){Compact=compactTable};
        }
        foreach(var id in rowCache.Keys.Where(id=>!live.Contains(id)).ToArray())
        {
            var gone=rowCache[id];rowCache.Remove(id);CancelRowArtwork(gone);realized.Remove(gone);recycledArtwork.Remove(gone);artworkResolved.Remove(gone);gone.Artwork=null;
        }
        if(selectedId!=null&&!rowCache.ContainsKey(selectedId))selectedId=null;
    }
    private void RefreshControls()
    {
        refreshing=true;
        try
        {
            foreach(var row in rowCache.Values)row.CanRecord=bindings!=null&&!busy&&!disposed;
            scan.IsEnabled=!scanning&&!busy;pause.IsEnabled=scanning&&!busy;refresh.IsEnabled=!busy;
            add.IsEnabled=bindings!=null&&!busy;addFolder.IsEnabled=bindings!=null&&!busy;autoScan.IsEnabled=bindings!=null&&!busy;
            var auto=bindings?.AutoScan()??false;if(autoScan.IsChecked!=auto)autoScan.IsChecked=auto;
            discordToggle.IsEnabled=bindings!=null&&!busy;desktopToggle.IsEnabled=bindings!=null&&!busy;discordSettings.IsEnabled=openDiscordSettings!=null&&!busy;utilitySettings.IsEnabled=openUtilitySettings!=null&&!busy;RefreshAppStatus();
            var sources=bindings?.Sources()??[];
            // Keep the visual tree and focus stable across enable/busy/scan updates.
            if(!renderedSources.Select(s=>s.Id).SequenceEqual(sources.Select(s=>s.Id),StringComparer.OrdinalIgnoreCase))
            {
                sourceRows.Children.Clear();storeTiles.Clear();
                foreach(var source in sources)
                {
                    var tile=new Grid{Height=48,Margin=new Thickness(4)};
                    var sw=new ToggleButton();
                    sw.SetResourceReference(StyleProperty,"MuninnStoreTile");
                    AutomationProperties.SetAutomationId(sw,"GameStore"+source.Id);
                    AutomationProperties.SetName(sw,"Discover "+source.Label);
                    sw.Click+=(_,_)=>{if(!refreshing)Run(new(NativeGameCommandKind.SetProvider,source.Id,(sw.IsChecked==true).ToString()));};
                    tile.Children.Add(sw);
                    var scanStore=new Button{HorizontalAlignment=HorizontalAlignment.Right,VerticalAlignment=VerticalAlignment.Center,Margin=new Thickness(0,0,32,0)};
                    scanStore.SetResourceReference(StyleProperty,"MuninnStoreRefresh");
                    AutomationProperties.SetAutomationId(scanStore,"GameStoreRefresh:"+source.Id);
                    AutomationProperties.SetName(scanStore,"Refresh "+source.Label);
                    scanStore.Click+=(_,_)=>Run(new(NativeGameCommandKind.RefreshProvider,source.Id));
                    tile.Children.Add(scanStore);
                    var select=Btn("","GameSourceFilter"+source.Id,()=>SelectSource(source.Id),"GhostButton","Filter games by "+source.Label,"filter");
                    select.Width=24;select.Height=24;select.MinWidth=24;select.Padding=new Thickness(0);
                    select.HorizontalAlignment=HorizontalAlignment.Right;select.VerticalAlignment=VerticalAlignment.Center;select.Margin=new Thickness(0,0,4,0);
                    tile.Children.Add(select);
                    storeTiles[source.Id]=(tile,sw,scanStore,select);sourceRows.Children.Add(tile);
                }
            }
            renderedSources=sources;
            int supported=sources.Count(s=>s.Supported),enabled=sources.Count(s=>s.Supported&&s.Enabled);
            SetText(storeCount,$"{enabled}/{supported}");
            AutomationProperties.SetName(storeCount,$"{enabled} of {supported} supported stores enabled");
            enableStores.IsEnabled=bindings!=null&&!busy&&enabled<supported;
            disableStores.IsEnabled=bindings!=null&&!busy&&enabled>0;
            foreach(var source in sources)
            {
                var tile=storeTiles[source.Id];tile.Tile.DataContext=source;
                tile.Enable.IsChecked=source.Enabled;tile.Enable.IsEnabled=source.Supported&&!busy;
                tile.Enable.ToolTip=source.Supported?"Enable or disable "+source.Label+" discovery":"Store discovery unavailable";
                AutomationProperties.SetHelpText(tile.Enable,tile.Enable.ToolTip.ToString());
                tile.Refresh.IsEnabled=source.Supported&&source.Enabled&&!busy&&!scanning;
                tile.Refresh.ToolTip=!source.Supported?"Store discovery unavailable":source.Enabled?"Refresh this store":"Enable this store first";
                AutomationProperties.SetHelpText(tile.Refresh,tile.Refresh.ToolTip.ToString());
            }
            RefreshFolderRows();
            RefreshSourceSelection();
            if(bindings==null){add.ToolTip="Game management is unavailable.";autoScan.ToolTip=add.ToolTip;addFolder.ToolTip=add.ToolTip;}
        }finally{refreshing=false;}
    }
    private void ShowAddMenu()
    {
        if(busy||bindings==null||disposed)return;
        BuildAddMenu().IsOpen=true;
    }
    internal ContextMenu BuildAddMenu()
    {
        var menu=new ContextMenu{PlacementTarget=add,Placement=PlacementMode.Bottom};
        foreach(var (label,kind) in new[]{("Exact executable or shortcut",NativeGameCommandKind.Add),
            ("One game installation folder",NativeGameCommandKind.AddGameFolder),
            ("Custom root containing multiple games",NativeGameCommandKind.AddSourceRoot)})
        {
            var item=new MenuItem{Header=label};AutomationProperties.SetAutomationId(item,"GameAdd"+kind);
            item.Click+=(_,_)=>Run(new(kind));menu.Items.Add(item);
        }
        return menu;
    }
    private void ShowFolderMenu()
    {
        if(busy||bindings==null||disposed)return;
        BuildFolderMenu().IsOpen=true;
    }
    /// <summary>Sidebar entry point for the two existing folder grants; same commands as the Add game menu.</summary>
    internal ContextMenu BuildFolderMenu()
    {
        var menu=new ContextMenu{PlacementTarget=addFolder,Placement=PlacementMode.Bottom};
        foreach(var (label,kind) in new[]{("One game installation folder",NativeGameCommandKind.AddGameFolder),
            ("Collection folder containing multiple games",NativeGameCommandKind.AddSourceRoot)})
        {
            var item=new MenuItem{Header=label};AutomationProperties.SetAutomationId(item,"GameFolderAdd"+kind);
            item.Click+=(_,_)=>Run(new(kind));menu.Items.Add(item);
        }
        return menu;
    }
    private void RefreshFolderRows()
    {
        var roots=bindings?.Roots()??[];
        if(!renderedRoots.Select(r=>(r.Key,r.Path,r.IsCollection)).SequenceEqual(roots.Select(r=>(r.Key,r.Path,r.IsCollection))))
        {
            folderRows.Children.Clear();folderActions.Clear();
            foreach(var root in roots)
            {
                var block=new StackPanel{Margin=new Thickness(0,0,0,4)};
                AutomationProperties.SetAutomationId(block,"GameRoot:"+root.Key);
                var line=new DockPanel{Height=32,Margin=new Thickness(10,0,8,0)};
                var glyph=new VIcon("folder",16){Margin=new Thickness(0,0,10,0)};glyph.SetResourceReference(VIcon.InkProperty,"Fg3");
                DockPanel.SetDock(glyph,Dock.Left);line.Children.Add(glyph);
                var path=Txt(root.Path,13,"Fg2",false,18,TextWrapping.NoWrap);path.TextTrimming=TextTrimming.CharacterEllipsis;path.VerticalAlignment=VerticalAlignment.Center;path.ToolTip=root.Path;
                var enable=new SwitchButton{HorizontalAlignment=HorizontalAlignment.Right,Margin=new Thickness(6,0,0,0)};
                AutomationProperties.SetAutomationId(enable,"GameRootEnable:"+root.Key);
                AutomationProperties.SetName(enable,"Discover "+root.Path);
                enable.Click+=(_,_)=>{if(!refreshing)Run(new(NativeGameCommandKind.SetRootEnabled,root.Key,(!enable.IsOn).ToString()));};
                DockPanel.SetDock(enable,Dock.Right);line.Children.Add(enable);
                line.Children.Add(path);block.Children.Add(line);
                var meta=new DockPanel{Margin=new Thickness(36,0,8,4)};
                var refreshRoot=Btn("Scan","GameRootScan:"+root.Key,()=>Run(new(NativeGameCommandKind.RefreshRoot,root.Key)),"SmallGhostButton","Scan "+root.Path);
                var remove=Btn("Remove","GameRootRemove:"+root.Key,()=>Run(new(NativeGameCommandKind.RemoveRoot,root.Key)),"SmallGhostButton","Remove "+root.Path);
                remove.Margin=new Thickness(4,0,0,0);remove.ToolTip="Remove discovery access to this folder. Game files are unchanged.";
                var rootActions=new StackPanel{Orientation=Orientation.Horizontal};rootActions.Children.Add(refreshRoot);rootActions.Children.Add(remove);
                DockPanel.SetDock(rootActions,Dock.Right);meta.Children.Add(rootActions);
                var kind=Txt("",11,"Fg3",false,16,TextWrapping.NoWrap);
                kind.TextTrimming=TextTrimming.CharacterEllipsis;kind.VerticalAlignment=VerticalAlignment.Center;meta.Children.Add(kind);
                block.Children.Add(meta);folderRows.Children.Add(block);folderActions.Add((enable,refreshRoot,remove,kind));
            }
        }
        renderedRoots=roots;
        if(roots.Length==0&&folderRows.Children.Count==0)
        {
            var none=Txt("No custom folders added.",12,"Fg3",false,18);none.Margin=new Thickness(10,4,8,4);folderRows.Children.Add(none);
        }
        for(int i=0;i<roots.Length;i++)
        {
            var root=roots[i];var action=folderActions[i];
            action.Enable.IsOn=root.Enabled;action.Enable.IsEnabled=!root.Excluded&&!busy;
            action.Enable.ToolTip=root.Excluded?"This folder is excluded; change its exclusion explicitly.":"Enable or disable this folder's discovery.";
            AutomationProperties.SetHelpText(action.Enable,action.Enable.ToolTip.ToString());
            action.Kind.Text=(root.IsCollection?"Collection":"Game folder")+(root.Excluded?" - excluded":root.Enabled?"":" - disabled");
            action.Refresh.IsEnabled=root.Enabled&&!busy&&!scanning;action.Remove.IsEnabled=!busy;
        }
    }
    private void SelectSource(string id)
    {
        var choice=providers.Items.Cast<ProviderChoice>().FirstOrDefault(c=>string.Equals(c.Provider,id,StringComparison.OrdinalIgnoreCase));
        if(choice!=null)providers.SelectedItem=Equals(providers.SelectedItem,choice)?providers.Items[0]:choice;
    }
    private void RefreshSourceSelection()
    {
        var selected=(providers.SelectedItem as ProviderChoice)?.Provider;
        foreach(var (id,tile) in storeTiles)
        {
            bool active=string.Equals(id,selected,StringComparison.OrdinalIgnoreCase);
            int n=rows.Count(g=>string.Equals(g.Provider,id,StringComparison.OrdinalIgnoreCase));
            var label=(tile.Tile.DataContext as NativeGameSource)?.Label??id;
            tile.Filter.ToolTip=active?$"Clear {label} catalogue filter":$"Show {label} games without changing discovery";
            if(active){tile.Filter.SetResourceReference(Control.BackgroundProperty,"Accent");tile.Filter.SetResourceReference(Control.ForegroundProperty,"OnAccent");}
            else{tile.Filter.ClearValue(Control.BackgroundProperty);tile.Filter.ClearValue(Control.ForegroundProperty);}
            AutomationProperties.SetItemStatus(tile.Filter,active?"Selected":"");
            AutomationProperties.SetName(tile.Filter,$"Filter games by {label}, {n} {(n==1?"game":"games")}"+(active?", selected":""));
        }
        bool all=selected==null;
        storeFilterBar.Visibility=all?Visibility.Collapsed:Visibility.Visible;
        storeSection.Visibility=renderedSources.Length>0||!all?Visibility.Visible:Visibility.Collapsed;
        if(!all)SetText(storeFilterText,$"Showing {ProviderLabel(selected!)} games only");
    }
    private void SetStoresOpen(bool open)
    {
        storesOpen=open;
        sourceScroll.Visibility=open?Visibility.Visible:Visibility.Collapsed;
        AutomationProperties.SetName(storesCollapse,open?"Collapse game stores":"Expand game stores");
        AutomationProperties.SetItemStatus(storesCollapse,open?"Expanded":"Collapsed");
        if(storesCollapse.Content is StackPanel row)
        {
            var glyph=new VIcon(open?"chevd":"chevr",16){Margin=new Thickness(0,0,5,0)};
            glyph.SetBinding(VIcon.InkProperty,new Binding(nameof(Control.Foreground)){Source=storesCollapse});
            row.Children.RemoveAt(0);row.Children.Insert(0,glyph);
        }
    }
    private void RefreshAppStatus()
    {
        if(disposed)return;
        var was=refreshing;refreshing=true;
        try
        {
            var apps=bindings?.Apps();
            var on=apps?.DiscordEnabled??false;if(discordToggle.IsChecked!=on)discordToggle.IsChecked=on;
            var desktopOn=apps?.DesktopEnabled??false;if(desktopToggle.IsChecked!=desktopOn)desktopToggle.IsChecked=desktopOn;
            SetPill(discordPill,apps?.DiscordStatus??"Unavailable");SetPill(desktopPill,apps?.DesktopStatus??"Manual only");
        }
        finally{refreshing=was;}
    }
    private void RefreshProfileLabels()
    {
        try{profileLabels=bindings?.ProfileLabels()??new Dictionary<string,string>();}
        catch(ArgumentException){profileLabels=new Dictionary<string,string>();}
        catch(System.IO.IOException){profileLabels=new Dictionary<string,string>();}
        catch(UnauthorizedAccessException){profileLabels=new Dictionary<string,string>();}
    }
    private void RefreshProviderLabels()
    {
        var next=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase){["Manual"]="Added manually",["Folder"]="Game folder"};
        foreach(var source in bindings?.Sources()??[])if(!string.IsNullOrWhiteSpace(source.Label))next[source.Id]=source.Label;
        providerLabels=next;
    }
    private string ProviderLabel(string provider)=>providerLabels.TryGetValue(provider,out var label)?label:provider;
    private string RecordingLabel(NativeGameRow g)=>profileLabels.GetValueOrDefault(g.Id,"—");

    private void Filter()
    {
        if(disposed)return;
        string q=search.Text.Trim();
        var provider=(providers.SelectedItem as ProviderChoice)?.Provider;
        var target=new List<Row>(rows.Length);
        foreach(var g in rows)
        {
            if(provider!=null&&!string.Equals(g.Provider,provider,StringComparison.OrdinalIgnoreCase))continue;
            bool include=filter switch{"on"=>g.CaptureEnabled&&g.Ready,"off"=>!g.CaptureEnabled,"needs"=>g.CaptureEnabled&&!g.Ready,_=>true};
            if(!include)continue;
            if(q.Length>0&&!(g.Name.Contains(q,StringComparison.OrdinalIgnoreCase)||g.Provider.Contains(q,StringComparison.OrdinalIgnoreCase)||
                g.Status.Contains(q,StringComparison.OrdinalIgnoreCase)||ProviderLabel(g.Provider).Contains(q,StringComparison.OrdinalIgnoreCase)))continue;
            if(rowCache.TryGetValue(g.Id,out var row))target.Add(row);
        }
        refreshing=true;
        try{ApplyItems(target);SyncListSelection();UpdateEmptyState(q,target.Count);UpdateCounts(target.Count);}
        finally{refreshing=false;}
        RefreshSourceSelection();ApplyLayout();
    }
    /// <summary>Minimal in-place edit of the bound collection: identical results raise no change at all,
    /// filter changes only add/remove affected rows, so realized rows keep their containers and artwork.</summary>
    private void ApplyItems(List<Row> target)
    {
        if(items.Count==target.Count)
        {
            int same=0;while(same<target.Count&&ReferenceEquals(items[same],target[same]))same++;
            if(same==target.Count)return;
        }
        var keep=new HashSet<Row>(target);
        int removals=items.Count(r=>!keep.Contains(r)),insertions=target.Count-(items.Count-removals);
        if(removals+insertions>256){items=new ObservableCollection<Row>(target);list.ItemsSource=items;return;}
        for(int i=items.Count-1;i>=0;i--)if(!keep.Contains(items[i]))items.RemoveAt(i);
        for(int i=0;i<target.Count;i++)
        {
            if(i<items.Count&&ReferenceEquals(items[i],target[i]))continue;
            int at=-1;for(int j=i+1;j<items.Count;j++)if(ReferenceEquals(items[j],target[i])){at=j;break;}
            if(at>=0)items.Move(at,i);else items.Insert(i,target[i]);
        }
    }
    private void SyncListSelection()
    {
        Row? want=selectedId!=null&&rowCache.TryGetValue(selectedId,out var row)&&items.Contains(row)?row:null;
        if(!ReferenceEquals(list.SelectedItem,want))list.SelectedItem=want;
    }
    private void ListSelectionChanged()
    {
        if(refreshing)return;
        if(list.SelectedItem is Row row){selectedId=row.Id;PresentDetails();}
        else if(selectedId!=null&&rowCache.TryGetValue(selectedId,out var current)&&items.Contains(current)){selectedId=null;PresentDetails();}
    }
    private void UpdateCounts(int shown)
    {
        int all=rows.Length,ready=0,needs=0,off=0;
        foreach(var g in rows){if(!g.CaptureEnabled)off++;else if(g.Ready)ready++;else needs++;}
        SetText(count,$"{ready:N0} ready · {needs:N0} needs attention");
        AutomationProperties.SetHelpText(list,$"{shown:N0} of {all:N0} games shown");
        count.ToolTip=$"{shown:N0} of {all:N0} games shown; {ready:N0} ready; {needs:N0} need attention.";
        if(shown!=all)SetText(count,$"{shown:N0} / {all:N0} shown · {ready:N0} ready · {needs:N0} need attention");
        foreach(var (key,label,n) in new[]{("all","All",all),("on","Ready",ready),("needs","Needs attention",needs),("off","Not recorded",off)})
        {
            var item=filterButtons[key];bool on=key==filter;
            SetText(item.Count,n.ToString("N0",CultureInfo.CurrentCulture));
            AutomationProperties.SetName(item.Button,$"{label}, {n} games"+(on?", selected":""));
            AutomationProperties.SetItemStatus(item.Button,on?"Selected":"");
            if(on)
            {
                item.Button.SetResourceReference(BackgroundProperty,"Raised2");item.Button.SetResourceReference(ForegroundProperty,"Fg1");
                item.Button.FontWeight=FontWeights.Medium;item.Icon.SetResourceReference(VIcon.InkProperty,"Fg1");
            }
            else
            {
                item.Button.ClearValue(BackgroundProperty);item.Button.ClearValue(ForegroundProperty);item.Button.ClearValue(FontWeightProperty);
                item.Icon.SetResourceReference(VIcon.InkProperty,"Fg3");
            }
        }
    }
    private void UpdateEmptyState(string query,int shown)
    {
        bool visible=shown==0;
        string heading,text;
        if(initialLoad&&rows.Length==0){heading="Loading games…";text="";}
        else if(rows.Length==0){heading="No games yet";text="Turn on a store, add a folder, or use Add game.";}
        else{heading="No games match";text=query.Length>0?"Try another name, or add it with Add game.":"No games in this view. Choose another filter or source.";}
        var visibility=visible?Visibility.Visible:Visibility.Collapsed;
        bool changed=estate.Visibility!=visibility||estateTitle.Text!=heading||estateText.Text!=text;
        estate.Visibility=visibility;SetText(estateTitle,heading);SetText(estateText,text);
        estateText.Visibility=text.Length==0?Visibility.Collapsed:Visibility.Visible;
        if(changed&&visible)Announce(estate);
    }
    private void ApplyLayout()
    {
        double width=ActualWidth;
        bool dock=width>DrawerBreakpoint;
        if(dock)drawerOpen=false;
        shell.ColumnDefinitions[0].Width=dock?new GridLength(SidebarWidth):new GridLength(0);
        Grid.SetColumn(sidebarPanel,dock?0:1);
        sidebarPanel.HorizontalAlignment=dock?HorizontalAlignment.Stretch:HorizontalAlignment.Left;
        sidebarPanel.Width=dock?double.NaN:SidebarWidth;
        Panel.SetZIndex(sidebarPanel,dock?0:25);
        sidebarPanel.CornerRadius=dock?new CornerRadius(12,0,0,0):new CornerRadius(12,12,0,0);
        sidebarRing.CornerRadius=sidebarPanel.CornerRadius;sidebarRing.BorderThickness=dock?new Thickness(1,1,0,0):new Thickness(1,1,1,0);
        sidebarPanel.Visibility=dock||drawerOpen?Visibility.Visible:Visibility.Collapsed;
        closeFilters.Visibility=!dock&&drawerOpen?Visibility.Visible:Visibility.Collapsed;
        sidebarToggle.Visibility=dock?Visibility.Collapsed:Visibility.Visible;
        AutomationProperties.SetName(sidebarToggle,drawerOpen?"Hide game filters":"Show game filters");
        AutomationProperties.SetItemStatus(sidebarToggle,drawerOpen?"Expanded":"Collapsed");
        var available=Math.Max(0,width-(dock?SidebarWidth:0));
        bool stackHeader=available<660;
        header.ColumnDefinitions[1].Width=stackHeader?new GridLength(0):GridLength.Auto;
        Grid.SetColumn(headerActions,stackHeader?0:1);Grid.SetRow(headerActions,stackHeader?1:0);
        headerActions.HorizontalAlignment=stackHeader?HorizontalAlignment.Left:HorizontalAlignment.Right;
        headerActions.Margin=stackHeader?new Thickness(0,0,0,10):new Thickness(0);
        wide=available>=DockedDetailMinimum;
        bool show=detailRow!=null;
        body.ColumnDefinitions[1].Width=wide&&show?new GridLength(DetailColumn):new GridLength(0);
        Grid.SetColumn(details,wide?1:0);
        details.HorizontalAlignment=wide?HorizontalAlignment.Stretch:HorizontalAlignment.Right;
        details.Width=wide?double.NaN:Math.Min(DetailWidth,Math.Max(0,available-20));
        details.Margin=wide?new Thickness(0,0,12,12):new Thickness(0,8,10,10);
        Panel.SetZIndex(details,wide?0:20);
        detailRing.Visibility=wide?Visibility.Collapsed:Visibility.Visible;
        details.Visibility=show?Visibility.Visible:Visibility.Collapsed;
        var listWidth=Math.Max(0,available-(wide&&show?DetailColumn:0)-40);
        // Actual catalogue has more stores than the reference. Bound scroll to keep the games list usable.
        // Latest owner review supersedes the old two-column V2.2 grid.
        // Preserve readable labels and independent actions with a 190-DIP cell.
        ApplyManagementWidth(listWidth);
                // At short heights the stacked app cards and discovery bar already consume
        // most of the viewport. Keep at least one complete store row; give the
        // catalogue the remaining vertical budget instead of an arbitrary 25%.
        double storeBudget=ActualHeight-(stackHeader?90:52)-(listWidth>=1050?126:214)-78-160;
        sourceScroll.MaxHeight=Math.Clamp(storeBudget,56,168);
        // .disc-row wraps the search below the text when switch + 240 text + 240 search no longer fit.
        bool inline=listWidth>=560;
        discoveryGrid.ColumnDefinitions[2].Width=inline?GridLength.Auto:new GridLength(0);
        Grid.SetColumn(discoverySearch,inline?2:1);Grid.SetRow(discoverySearch,inline?0:1);
        discoverySearch.Margin=inline?new Thickness(8,0,0,0):new Thickness(0,8,0,0);
        discoverySearch.HorizontalAlignment=inline?HorizontalAlignment.Right:HorizontalAlignment.Stretch;
        search.Width=inline?240:double.NaN;
        // Keep Record and Status visible; collapse secondary columns in narrow layouts.
        compactTable=!wide||listWidth<680;
        tableHeaderCells.Compact=compactTable;
        headerSource.Visibility=headerRecording.Visibility=compactTable?Visibility.Collapsed:Visibility.Visible;
        foreach(var row in rowCache.Values)row.Compact=compactTable;
    }
    private void ApplyManagementWidth(double? proposed=null)
    {
        double outer=proposed??Math.Max(0,managementScroll.ActualWidth);
        // Only reserve a scrollbar gutter when the actual management viewport has one.
        double width=managementScroll.ComputedVerticalScrollBarVisibility==Visibility.Visible&&managementScroll.ViewportWidth>0
            ?Math.Min(outer,managementScroll.ViewportWidth):outer;
        sourceRows.Columns=StoreColumns(width);
        bool sideBySide=width>=1050;
        double cardWidth=sideBySide?520:Math.Min(520,width);
        discordCard.Width=cardWidth;desktopCard.Width=cardWidth;
        Grid.SetRow(desktopCard,sideBySide?0:1);Grid.SetColumn(desktopCard,sideBySide?1:0);
        desktopCard.Margin=sideBySide?new Thickness(10,0,0,0):new Thickness(0,10,0,0);
    }
    private void ListScrolled(object sender,ScrollChangedEventArgs e)
    {
        // Keep head labels over their cells when the list reserves its vertical scrollbar column.
        if(e.OriginalSource is not ScrollViewer viewer)return;
        double bar=0;
        if(viewer.ComputedVerticalScrollBarVisibility==Visibility.Visible)
            bar=viewer.Template?.FindName("PART_VerticalScrollBar",viewer) is FrameworkElement part&&part.ActualWidth>0?part.ActualWidth:12;
        var margin=new Thickness(0,0,bar,0);
        if(tableHeader.Margin!=margin)tableHeader.Margin=margin;
    }
    private void OnPreviewMouseDown(object sender,MouseButtonEventArgs e)
    {
        // The narrow drawer closes when the catalogue is used; the press still reaches its target.
        if(!drawerOpen||e.OriginalSource is not Visual source||!IsAncestorOf(source))return;
        if(ReferenceEquals(source,sidebarPanel)||sidebarPanel.IsAncestorOf(source)||ReferenceEquals(source,sidebarToggle)||sidebarToggle.IsAncestorOf(source))return;
        SetDrawer(false,false);
    }
    private void OnKeyDown(object sender,KeyEventArgs e)
    {
        if(e.Handled||e.Key!=Key.Escape)return;
        if(drawerOpen){SetDrawer(false,true);e.Handled=true;}
        else if(detailRow!=null&&!wide){CloseDetails();e.Handled=true;}
    }
    private void SetDrawer(bool open,bool moveFocus)
    {
        if(open&&ActualWidth>DrawerBreakpoint)open=false;
        if(drawerOpen==open)return;
        drawerOpen=open;ApplyLayout();
        if(open)
        {
            sidebarPanel.BeginAnimation(OpacityProperty,null);sidebarSlide.BeginAnimation(TranslateTransform.XProperty,null);sidebarSlide.X=0;
            if(moveFocus)_=Dispatcher.BeginInvoke(DispatcherPriority.Input,new Action(()=>{if(drawerOpen&&!disposed)filterButtons[filter].Button.Focus();}));
        }
        else
        {
            sidebarPanel.BeginAnimation(OpacityProperty,null);sidebarSlide.BeginAnimation(TranslateTransform.XProperty,null);sidebarSlide.X=0;
            if(moveFocus)sidebarToggle.Focus();
        }
    }
    private void FadeDetailBody()
    {
        if(!IsLoaded||LayoutMotion.ReducedMotion)return;
        double from=detailBody.Opacity<1?detailBody.Opacity:.6;
        detailBody.BeginAnimation(OpacityProperty,new DoubleAnimation(from,1,TimeSpan.FromMilliseconds(120)){EasingFunction=new CubicEase{EasingMode=EasingMode.EaseOut},FillBehavior=FillBehavior.Stop});
    }

    private DataTemplate CreateRowTemplate()
    {
        var template=new DataTemplate(typeof(Row));
        var cells=new FrameworkElementFactory(typeof(GameTablePanel));
        cells.SetBinding(GameTablePanel.CompactProperty,new Binding(nameof(Row.Compact)));
        cells.SetValue(FrameworkElement.VerticalAlignmentProperty,VerticalAlignment.Center);
        // 28-DIP artwork column: real artwork (80-DIP decode, aspect fit, never upscaled) over a prototype swatch fallback.
        var tile=new FrameworkElementFactory(typeof(Grid));
        tile.SetValue(FrameworkElement.WidthProperty,28d);tile.SetValue(FrameworkElement.HeightProperty,28d);tile.SetValue(UIElement.ClipProperty,RowTileClip);
        tile.SetValue(FrameworkElement.HorizontalAlignmentProperty,HorizontalAlignment.Left);tile.SetValue(FrameworkElement.VerticalAlignmentProperty,VerticalAlignment.Center);
        var swatch=new FrameworkElementFactory(typeof(Border),"Swatch");swatch.SetBinding(Border.BackgroundProperty,new Binding(nameof(Row.Swatch)));tile.AppendChild(swatch);
        var initial=new FrameworkElementFactory(typeof(TextBlock),"Initial");initial.SetBinding(TextBlock.TextProperty,new Binding(nameof(Row.Initial)));
        initial.SetValue(TextBlock.FontSizeProperty,13d);initial.SetValue(TextBlock.FontWeightProperty,FontWeights.ExtraBold);initial.SetValue(TextBlock.ForegroundProperty,SwatchInk);
        initial.SetValue(FrameworkElement.HorizontalAlignmentProperty,HorizontalAlignment.Center);initial.SetValue(FrameworkElement.VerticalAlignmentProperty,VerticalAlignment.Center);tile.AppendChild(initial);
        var image=new FrameworkElementFactory(typeof(Image));image.SetBinding(Image.SourceProperty,new Binding(nameof(Row.Artwork)));
        image.SetValue(Image.StretchProperty,Stretch.Uniform);image.SetValue(Image.StretchDirectionProperty,StretchDirection.DownOnly);
        image.SetValue(RenderOptions.BitmapScalingModeProperty,BitmapScalingMode.HighQuality);
        image.SetValue(FrameworkElement.HorizontalAlignmentProperty,HorizontalAlignment.Center);image.SetValue(FrameworkElement.VerticalAlignmentProperty,VerticalAlignment.Center);tile.AppendChild(image);
        cells.AppendChild(tile);
        var artworkShown=new DataTrigger{Binding=new Binding(nameof(Row.HasArtwork)),Value=true};
        artworkShown.Setters.Add(new Setter(UIElement.VisibilityProperty,Visibility.Collapsed,"Swatch"));
        artworkShown.Setters.Add(new Setter(UIElement.VisibilityProperty,Visibility.Collapsed,"Initial"));
        template.Triggers.Add(artworkShown);
        // Name (1.6fr): 13/500 name over a 12-DIP fg3 reason line; both ellipsize.
        var text=new FrameworkElementFactory(typeof(StackPanel));text.SetValue(FrameworkElement.VerticalAlignmentProperty,VerticalAlignment.Center);
        var name=new FrameworkElementFactory(typeof(TextBlock),"GameName");name.SetBinding(TextBlock.TextProperty,new Binding(nameof(Row.Name)));name.SetValue(AutomationProperties.AutomationIdProperty,"GameName");
        name.SetValue(TextBlock.FontSizeProperty,13d);name.SetValue(TextBlock.FontWeightProperty,FontWeights.Medium);
        name.SetValue(TextBlock.TextTrimmingProperty,TextTrimming.CharacterEllipsis);name.SetValue(TextBlock.TextWrappingProperty,TextWrapping.NoWrap);
        name.SetValue(TextBlock.LineHeightProperty,18d);name.SetValue(TextBlock.LineStackingStrategyProperty,LineStackingStrategy.BlockLineHeight);text.AppendChild(name);
        var sub=new FrameworkElementFactory(typeof(TextBlock),"SubLine");sub.SetBinding(TextBlock.TextProperty,new Binding(nameof(Row.SubLine)));sub.SetValue(AutomationProperties.AutomationIdProperty,"SubLine");
        sub.SetResourceReference(TextBlock.ForegroundProperty,"Fg3");sub.SetValue(TextBlock.FontSizeProperty,12d);
        sub.SetValue(TextBlock.TextTrimmingProperty,TextTrimming.CharacterEllipsis);sub.SetValue(TextBlock.TextWrappingProperty,TextWrapping.NoWrap);
        sub.SetValue(TextBlock.LineHeightProperty,18d);sub.SetValue(TextBlock.LineStackingStrategyProperty,LineStackingStrategy.BlockLineHeight);text.AppendChild(sub);
        cells.AppendChild(text);
        var noSub=new DataTrigger{Binding=new Binding(nameof(Row.HasSubLine)),Value=false};
        noSub.Setters.Add(new Setter(UIElement.VisibilityProperty,Visibility.Collapsed,"SubLine"));template.Triggers.Add(noSub);
        cells.AppendChild(Cell("ProviderColumn",nameof(Row.ProviderLabel)));
        cells.AppendChild(Cell("RecordingColumn",nameof(Row.Recording)));
        var pill=new FrameworkElementFactory(typeof(ContentControl),"StatusPill");pill.SetBinding(ContentControl.ContentProperty,new Binding(nameof(Row.State)));pill.SetValue(AutomationProperties.AutomationIdProperty,"StatusPill");
        pill.SetResourceReference(StyleProperty,"MuninnGameStatusMuted");cells.AppendChild(pill);
        foreach(var (state,key) in new[]{("ok","MuninnGameStatusOk"),("warn","MuninnGameStatusWarn")})
        {
            var trigger=new DataTrigger{Binding=new Binding(nameof(Row.StateKey)),Value=state};
            trigger.Setters.Add(new Setter(StyleProperty,new DynamicResourceExtension(key),"StatusPill"));
            template.Triggers.Add(trigger);
        }
        var record=new FrameworkElementFactory(typeof(SwitchButton),"RowRecord");
        record.SetBinding(SwitchButton.IsOnProperty,new Binding(nameof(Row.CaptureEnabled)){Mode=BindingMode.OneWay});
        record.SetBinding(UIElement.IsEnabledProperty,new Binding(nameof(Row.CanRecord)));
        record.SetBinding(AutomationProperties.AutomationIdProperty,new Binding(nameof(Row.RecordId)));
        record.SetBinding(AutomationProperties.NameProperty,new Binding(nameof(Row.RecordLabel)));
        record.SetValue(FrameworkElement.HorizontalAlignmentProperty,HorizontalAlignment.Left);
        record.SetValue(FrameworkElement.ToolTipProperty,"Include this game in automatic recording when replay and display permission allow it.");
        record.AddHandler(Button.ClickEvent,new RoutedEventHandler(RowRecordClicked));
        cells.AppendChild(record);
        var chevron=new FrameworkElementFactory(typeof(System.Windows.Shapes.Path));
        chevron.SetValue(System.Windows.Shapes.Path.DataProperty,ChevronGeometry);chevron.SetResourceReference(System.Windows.Shapes.Shape.StrokeProperty,"Fg3");
        chevron.SetValue(System.Windows.Shapes.Shape.StrokeThicknessProperty,1.3125);
        chevron.SetValue(System.Windows.Shapes.Shape.StrokeStartLineCapProperty,PenLineCap.Round);chevron.SetValue(System.Windows.Shapes.Shape.StrokeEndLineCapProperty,PenLineCap.Round);
        chevron.SetValue(System.Windows.Shapes.Shape.StrokeLineJoinProperty,PenLineJoin.Round);
        chevron.SetValue(FrameworkElement.WidthProperty,14d);chevron.SetValue(FrameworkElement.HeightProperty,14d);
        chevron.SetValue(FrameworkElement.HorizontalAlignmentProperty,HorizontalAlignment.Left);chevron.SetValue(FrameworkElement.VerticalAlignmentProperty,VerticalAlignment.Center);
        cells.AppendChild(chevron);
        var compact=new DataTrigger{Binding=new Binding(nameof(Row.Compact)),Value=true};
        compact.Setters.Add(new Setter(UIElement.VisibilityProperty,Visibility.Collapsed,"ProviderColumn"));
        compact.Setters.Add(new Setter(UIElement.VisibilityProperty,Visibility.Collapsed,"RecordingColumn"));
        template.Triggers.Add(compact);
        template.VisualTree=cells;return template;
        static FrameworkElementFactory Cell(string elementName,string path)
        {
            var cell=new FrameworkElementFactory(typeof(TextBlock),elementName);cell.SetBinding(TextBlock.TextProperty,new Binding(path));cell.SetValue(AutomationProperties.AutomationIdProperty,elementName);
            cell.SetResourceReference(TextBlock.ForegroundProperty,"Fg3");cell.SetValue(TextBlock.FontSizeProperty,12d);
            cell.SetValue(TextBlock.TextTrimmingProperty,TextTrimming.CharacterEllipsis);cell.SetValue(TextBlock.TextWrappingProperty,TextWrapping.NoWrap);
            cell.SetValue(FrameworkElement.VerticalAlignmentProperty,VerticalAlignment.Center);return cell;
        }
    }
    private void RowRecordClicked(object sender,RoutedEventArgs e)
    {
        e.Handled=true;
        if(sender is not SwitchButton {DataContext:Row row}||!row.CanRecord||
            !rowCache.TryGetValue(row.Id,out var current)||!ReferenceEquals(row,current))return;
        Run(new(NativeGameCommandKind.ToggleCapture,row.Id));
    }

    private static ControlTemplate ListTemplate()
    {
        var template=new ControlTemplate(typeof(ListBox));
        var viewport=new FrameworkElementFactory(typeof(ScrollViewer),"Viewport");
        viewport.SetValue(UIElement.FocusableProperty,false);viewport.SetValue(ScrollViewer.CanContentScrollProperty,true);
        viewport.SetValue(ScrollViewer.HorizontalScrollBarVisibilityProperty,ScrollBarVisibility.Disabled);
        viewport.SetValue(ScrollViewer.VerticalScrollBarVisibilityProperty,ScrollBarVisibility.Auto);
        viewport.AppendChild(new FrameworkElementFactory(typeof(ItemsPresenter)));
        template.VisualTree=viewport;return template;
    }

    private void RowRealized(Row row)
    {
        realized.Add(row);recycledArtwork.Remove(row);
        if(!artworkResolved.Contains(row)&&!artworkLoads.ContainsKey(row))LoadRowArtwork(row);
    }
    private void RowCleared(Row row)
    {
        // WPF can recycle and immediately re-realize during responsive measure. Keep a bounded
        // recent set rather than restarting identical artwork requests on every reflow.
        realized.Remove(row);CancelRowArtwork(row);
        if(!rowCache.TryGetValue(row.Id,out var live)||!ReferenceEquals(live,row)){artworkResolved.Remove(row);row.Artwork=null;return;}
        recycledArtwork.Remove(row);recycledArtwork.AddLast(row);
        while(recycledArtwork.Count>RecycledArtworkLimit&&recycledArtwork.First is {} first)
        {recycledArtwork.RemoveFirst();artworkResolved.Remove(first.Value);first.Value.Artwork=null;}
    }
    private void CancelRowArtwork(Row row){if(artworkLoads.Remove(row,out var ct))ct.Cancel();}
    private void CancelAllArtwork(){foreach(var row in artworkLoads.Keys.ToArray())CancelRowArtwork(row);}
    private void ReloadRowArtwork(Row row){artworkResolved.Remove(row);if(!realized.Contains(row)){row.Artwork=null;return;}LoadRowArtwork(row);}
    private async void LoadRowArtwork(Row row)
    {
        CancelRowArtwork(row);
        if(disposed||bindings is not {} source)return;
        var ct=CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);artworkLoads[row]=ct;
        try
        {
            var image=await source.Artwork(row.Id,ct.Token);
            if(!ct.IsCancellationRequested&&ReferenceEquals(bindings,source)&&realized.Contains(row)&&rowCache.TryGetValue(row.Id,out var live)&&ReferenceEquals(live,row))
                {row.Artwork=image;artworkResolved.Add(row);ApplyDetailFallback(row);}
        }
        catch(OperationCanceledException){}
        catch(Exception){/* the swatch fallback remains visible */}
        finally
        {
            if(artworkLoads.TryGetValue(row,out var active)&&ReferenceEquals(active,ct))artworkLoads.Remove(row);
            ct.Dispose();
        }
    }
    private bool IsSelectedDetailRow(Row row)=>selectedId==row.Id&&ReferenceEquals(detailRow,row)&&
        rowCache.TryGetValue(row.Id,out var live)&&ReferenceEquals(live,row);
    private void ApplyDetailFallback(Row row)
    {
        if(disposed||detailArtworkStale||detailHasPreferredArtwork||!IsSelectedDetailRow(row))return;
        detailImage.Source=artworkResolved.Contains(row)?row.Artwork:null;
        UpdateDetailTile(row);
    }
    private void InvalidateArtwork(string id)
    {
        if(detailRow is {} detail&&detail.Id==id)
        {
            detailArtworkStale=true;detailHasPreferredArtwork=false;
            var previous=detailArtwork;detailArtwork=null;previous?.Cancel();
            detailImage.Source=null;UpdateDetailTile(detail);
        }
        if(rowCache.TryGetValue(id,out var row))
        {
            CancelRowArtwork(row);row.Artwork=null;ReloadRowArtwork(row);
        }
        // Run's existing PresentDetails call starts the replacement detail request.
        // Do not double-decode if the command also changed the catalogue row.
    }

    private void PresentDetails()
    {
        if(disposed)return;
        Row? row=selectedId!=null&&rowCache.TryGetValue(selectedId,out var found)?found:null;
        if(row==null){if(detailRow!=null)ResetDetails();ApplyLayout();return;}
        NativeGameDetails? data=null;string? error=null;
        if(bindings!=null){try{data=bindings.Details(row.Id);}catch(Exception ex){error=ex.Message;}}
        bool opening=detailRow==null,sameGame=ReferenceEquals(detailRow,row);
        var labels=row.ProviderLabel+"\u001f"+row.Recording;
        bool unchanged=sameGame&&detailGame==row.Game&&detailLabels==labels&&detailBound==(bindings!=null)&&detailError==error&&SameDetails(detailData,data);
        if(!unchanged)
        {
            var focusKey=DetailFocusKey(out var focused);
            double offset=sameGame?detailScroll.VerticalOffset:0;
            bool rowChanged=sameGame&&detailGame!=row.Game;
            if(!sameGame)executablePage=0;
            detailRow=row;detailGame=row.Game;detailLabels=labels;detailBound=bindings!=null;detailError=error;detailData=data;
            ApplyDetailIdentity(row,!sameGame);
            BuildDetailBody(row,data,error);
            detailScroll.ScrollToVerticalOffset(offset);
            if(!sameGame||rowChanged||detailArtworkStale)LoadDetailArtwork(row);
            if(focusKey is {} key)RestoreFocusLater(focused,key);
        }
        else if(detailArtworkStale)LoadDetailArtwork(row);
        UpdateDetailEnabled();ApplyLayout();
        if(opening){details.BeginAnimation(OpacityProperty,null);detailSlide.BeginAnimation(TranslateTransform.XProperty,null);detailSlide.X=0;}
        else if(!sameGame)FadeDetailBody();
    }
    private void ResetDetails()
    {
        detailArtwork?.Cancel();detailArtwork=null;
        detailRow=null;detailGame=null;detailData=null;detailError=null;detailLabels=null;detailArtworkStale=false;detailHasPreferredArtwork=false;
        detailBody.Children.Clear();detailActions.Clear();syncProfileActions=syncExecutablePaging=null;detailImage.Source=null;
        details.BeginAnimation(OpacityProperty,null);detailBody.BeginAnimation(OpacityProperty,null);
        detailSlide.BeginAnimation(TranslateTransform.XProperty,null);detailSlide.X=0;
    }
    private void CloseDetails()
    {
        var row=detailRow;selectedId=null;
        refreshing=true;try{list.SelectedItem=null;}finally{refreshing=false;}
        PresentDetails();
        // Return focus to the row that opened the details instead of losing it with the removed button.
        if(row!=null&&list.ItemContainerGenerator.ContainerFromItem(row) is ListBoxItem container)container.Focus();
        else if(list.IsVisible)list.Focus();
    }
    private void ApplyDetailIdentity(Row row,bool newGame)
    {
        SetText(detailName,row.Name);detailName.ToolTip=row.Name;
        SetText(detailSub,row.Game.CaptureEnabled&&!row.Game.Ready?row.ProviderLabel:JoinParts(row.ProviderLabel,row.Reason));
        SetText(detailInitial,row.Initial);
        if(newGame){detailHasPreferredArtwork=false;detailImage.Source=null;}
        UpdateDetailTile(row);
    }
    private void UpdateDetailTile(Row row)
    {
        bool has=detailImage.Source!=null;
        detailInitial.Visibility=has?Visibility.Collapsed:Visibility.Visible;
        detailTile.Background=has?Brushes.Transparent:row.Swatch;
    }
    private async void LoadDetailArtwork(Row row)
    {
        if(disposed||!IsSelectedDetailRow(row))return;
        var previous=detailArtwork;detailArtwork=null;previous?.Cancel();
        detailArtworkStale=false;detailHasPreferredArtwork=false;
        ApplyDetailFallback(row);
        if(bindings is not {} source)return;
        var ct=CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);detailArtwork=ct;
        try
        {
            var value=await (source.DetailArtwork??source.Artwork)(row.Id,ct.Token);
            if(value!=null&&!disposed&&!ct.IsCancellationRequested&&ReferenceEquals(detailArtwork,ct)&&
                ReferenceEquals(bindings,source)&&IsSelectedDetailRow(row))
            {
                detailHasPreferredArtwork=true;detailImage.Source=value;UpdateDetailTile(row);
            }
        }
        catch(OperationCanceledException){}catch(Exception){/* the swatch fallback remains visible */}
        finally{if(ReferenceEquals(detailArtwork,ct))detailArtwork=null;ct.Dispose();}
    }
    private void BuildDetailBody(Row row,NativeGameDetails? data,string? error)
    {
        detailBody.Children.Clear();detailActions.Clear();syncProfileActions=syncExecutablePaging=null;
        var game=row.Game;var id=row.Id;
        var pill=new ContentControl{Content=row.State,HorizontalAlignment=HorizontalAlignment.Left};
        pill.SetResourceReference(StyleProperty,!game.CaptureEnabled?"MuninnGameStatusMuted":game.Ready?"MuninnGameStatusOk":"MuninnGameStatusWarn");
        AutomationProperties.SetAutomationId(pill,"GameDetailState");AddDetail(pill);
        var reason=row.Reason;var issue=game.Detail?.Trim()??"";
        if(issue.Length>0||game.CaptureEnabled&&!game.Ready&&reason.Length>0)
        {
            var lines=new List<string>();if(reason.Length>0)lines.Add(reason);
            if(issue.Length>0&&!string.Equals(issue,reason,StringComparison.Ordinal))lines.Add(issue);
            AddDetail(Callout(string.Join("\n",lines),"GameDetailIssue"));
        }
        // Record this game: the existing automatic-targeting inclusion command (ToggleCapture), shown as the canonical switch.
        var record=new SwitchButton{IsOn=game.CaptureEnabled,HorizontalAlignment=HorizontalAlignment.Right};
        AutomationProperties.SetAutomationId(record,NativeGameCommandKind.ToggleCapture.ToString());AutomationProperties.SetName(record,"Record "+row.Name);
        AutomationProperties.SetHelpText(record,game.CaptureEnabled?"On. Automatic targeting includes this game when it is ready.":"Off. Automatic targeting ignores this game.");
        record.ToolTip=game.CaptureEnabled?"Stop automatically recording this game":"Automatically record this game when it is ready";
        record.Click+=(_,_)=>Run(new(NativeGameCommandKind.ToggleCapture,id));detailActions.Add(record);
        AddDetail(FieldRow("Record this game",record,"Fg1"));
        if(data==null)
        {
            AddDetail(Txt(error??"Game details unavailable. Refresh the catalogue.",12,error!=null?"Err":"Fg2"));
            AddDetail(ActionsRow(row,null));
            return;
        }
        AddDetail(ProfileGroup(row,data));
        AddDetail(ActionsRow(row,data));
        AddDetail(DetailSection(ExecutablesGroup(row,data)));
        if(data.Manual)AddDetail(DetailSection(RemoveRow(row)));
    }
    private static Border DetailSection(FrameworkElement child)
    {
        var section=new Border{BorderThickness=new Thickness(0,1,0,0),Padding=new Thickness(0,12,0,0),Child=child};
        section.SetResourceReference(Border.BorderBrushProperty,"Line2");
        return section;
    }
    private void AddDetail(FrameworkElement element)
    {
        if(detailBody.Children.Count>0)element.Margin=new Thickness(element.Margin.Left,12,element.Margin.Right,element.Margin.Bottom);
        detailBody.Children.Add(element);
    }
    private Border ProfileGroup(Row row,NativeGameDetails data)
    {
        var group=new Border{CornerRadius=new CornerRadius(10),Padding=new Thickness(12,10,12,10)};group.SetResourceReference(Border.BackgroundProperty,"Sunken");
        AutomationProperties.SetAutomationId(group,"GameDetailProfile");
        var stack=new StackPanel();group.Child=stack;
        var current=Txt(row.Recording,12,"Fg1",false,0,TextWrapping.NoWrap);
        current.TextTrimming=TextTrimming.CharacterEllipsis;current.TextAlignment=TextAlignment.Right;current.ToolTip=row.Recording;
        AutomationProperties.SetAutomationId(current,"GameDetailRecording");stack.Children.Add(FieldRow("Profile",current,"Fg2",true));
        var id=row.Id;
        var edit=Btn("Edit profile\u2026",NativeGameCommandKind.EditProfile.ToString(),()=>Run(new(NativeGameCommandKind.EditProfile,id)),"SmallGhostButton","Edit recording profile");
        edit.ToolTip="Name this profile and edit its recording settings.";
        edit.HorizontalAlignment=HorizontalAlignment.Right;edit.Margin=new Thickness(0,6,0,0);
        edit.IsEnabled=data.CanEditProfile;
        var profile=new ComboBox{MinWidth=0,HorizontalAlignment=HorizontalAlignment.Stretch,VerticalAlignment=VerticalAlignment.Center,
            IsEnabled=data.CanAssignProfile};
        AutomationProperties.SetName(profile,"Recording profile assignment");AutomationProperties.SetAutomationId(profile,"GameProfileAssignment");
        profile.Items.Add(new NativeGameProfileChoice(null,"Use game-specific settings"));
        foreach(var choice in data.Profiles)profile.Items.Add(choice);
        if(data.CanEditProfile)
            foreach(var preset in GameRecordingPreset.All)
                profile.Items.Add(new NativeGameProfileChoice(null,preset.Name+" (preset)",preset));
        var selected=profile.Items.OfType<NativeGameProfileChoice>().FirstOrDefault(choice=>choice.Id==data.ProfileId);
        if(selected==null)
        {
            selected=new(data.ProfileId,data.CanAssignProfile?"Missing saved profile":"Profile unavailable");
            profile.Items.Add(selected);
        }
        profile.SelectedItem=selected;
        var assign=Btn("Apply","AssignProfile",()=>
        {
            if(profile.SelectedItem is not NativeGameProfileChoice choice)return;
            if(choice.Preset is {} preset)
                Run(new(NativeGameCommandKind.EditProfile,id,preset.Id),()=>profile.SelectedItem=selected);
            else
                Run(new(NativeGameCommandKind.AssignProfile,id,choice.Id));
        },"StandardButton","Apply profile assignment",null,true);
        assign.Margin=new Thickness(6,0,0,0);assign.MinWidth=82;assign.VerticalAlignment=VerticalAlignment.Center;
        void SyncAssignment()
        {
            bool enabled=bindings!=null&&!busy;
            bool review=profile.SelectedItem is NativeGameProfileChoice {Preset:not null};
            assign.Content=review?"Review…":"Apply";
            AutomationProperties.SetName(assign,review?"Review recording preset":"Apply profile assignment");
            edit.IsEnabled=enabled&&data.CanEditProfile;
            profile.IsEnabled=enabled&&data.CanAssignProfile;
            assign.IsEnabled=profile.IsEnabled&&profile.SelectedItem!=null&&!Equals(profile.SelectedItem,selected);
        }
        profile.SelectionChanged+=(_,_)=>SyncAssignment();SyncAssignment();
        syncProfileActions=SyncAssignment;
        var picker=new Grid{Margin=new Thickness(0,6,0,0)};
        picker.ColumnDefinitions.Add(new(){Width=new GridLength(1,GridUnitType.Star)});
        picker.ColumnDefinitions.Add(new(){Width=GridLength.Auto});
        picker.Children.Add(profile);Grid.SetColumn(assign,1);picker.Children.Add(assign);stack.Children.Add(picker);stack.Children.Add(edit);
        return group;
    }
    private StackPanel ExecutablesGroup(Row row,NativeGameDetails data)
    {
        var stack=new StackPanel();AutomationProperties.SetAutomationId(stack,"GameDetailExecutables");
        var id=row.Id;
        var head=new DockPanel();
        var attach=Btn("Attach\u2026",NativeGameCommandKind.Attach.ToString(),()=>Run(new(NativeGameCommandKind.Attach,id)),"SmallGhostButton","Attach executable");
        attach.ToolTip="Attach another exact gameplay executable to this game";DockPanel.SetDock(attach,Dock.Right);head.Children.Add(attach);detailActions.Add(attach);
        var title=Txt("Executables",13,"Fg1",true,18,TextWrapping.NoWrap);title.VerticalAlignment=VerticalAlignment.Center;head.Children.Add(title);
        stack.Children.Add(head);
        if(data.Executables.Length==0)stack.Children.Add(Txt("No executable reported.",12,"Fg3",false,18));
        var pageRows=new StackPanel();
        var pageActions=new List<Button>();
        int count=data.Executables.Length;
        int lastPage=Math.Max(0,(count-1)/ExecutablePageSize);
        executablePage=Math.Clamp(executablePage,0,lastPage);
        if(lastPage>0)
        {
            var paging=new DockPanel{Margin=new Thickness(0,6,0,0)};
            var buttons=new StackPanel{Orientation=Orientation.Horizontal};
            void Move(int delta)
            {
                if(busy||disposed||detailRow!=row||detailData==null||!SameDetails(detailData,data))return;
                executablePage=Math.Clamp(executablePage+delta,0,lastPage);
                RenderPage();UpdateDetailEnabled();
            }
            var prev=Btn("Previous","GameExecutablePrevious",()=>Move(-1),"SmallGhostButton","Previous executable page");
            var next=Btn("Next","GameExecutableNext",()=>Move(1),"SmallGhostButton","Next executable page");
            next.Margin=new Thickness(4,0,0,0);buttons.Children.Add(prev);buttons.Children.Add(next);
            DockPanel.SetDock(buttons,Dock.Right);paging.Children.Add(buttons);
            var shown=Txt("",11,"Fg2",false,16);shown.VerticalAlignment=VerticalAlignment.Center;
            AutomationProperties.SetAutomationId(shown,"GameExecutableRange");paging.Children.Add(shown);stack.Children.Add(paging);
            syncExecutablePaging=()=>
            {
                int start=executablePage*ExecutablePageSize;
                SetText(shown,$"{start+1:N0}-{Math.Min(start+ExecutablePageSize,count):N0} of {count:N0}");
                prev.IsEnabled=!busy&&executablePage>0;next.IsEnabled=!busy&&executablePage<lastPage;
            };
        }
        stack.Children.Add(pageRows);
        void RenderPage()
        {
        foreach(var action in pageActions)detailActions.Remove(action);
        pageActions.Clear();pageRows.Children.Clear();bool first=true;
        foreach(var exe in data.Executables.Skip(executablePage*ExecutablePageSize).Take(ExecutablePageSize))
        {
            var block=new StackPanel();
            var frame=new Border{Child=block,Margin=new Thickness(0,8,0,0)};
            if(!first)
            {
                frame.BorderThickness=new Thickness(0,1,0,0);frame.Padding=new Thickness(0,8,0,0);
                frame.SetResourceReference(Border.BorderBrushProperty,"Line2");
            }
            first=false;
            var line=new DockPanel();
            var roles=string.Join(" \u00b7 ",new[]{exe.Blocked?"blocked":"",exe.Launcher?"launcher":"",exe.Approved?"approved":""}.Where(x=>x.Length>0));
            if(roles.Length>0){var state=Txt(roles,11,"Fg2",false,16,TextWrapping.NoWrap);state.Margin=new Thickness(8,0,0,0);DockPanel.SetDock(state,Dock.Right);line.Children.Add(state);}
            var label=Txt(exe.Label,12,"Fg1",true,16,TextWrapping.NoWrap);label.SetResourceReference(TextBlock.FontFamilyProperty,"MonoFont");
            label.TextTrimming=TextTrimming.CharacterEllipsis;label.ToolTip=exe.Path;line.Children.Add(label);block.Children.Add(line);
            var full=Txt(exe.Path,11,"Fg2",false,16);full.ToolTip=exe.Path;block.Children.Add(full);
            var actions=new WrapPanel{Margin=new Thickness(0,4,0,0)};
            void Act(string text,NativeGameCommandKind kind,string automationId,string accessibleName)
            {
                var b=Btn(text,automationId,()=>Run(new(kind,id,exe.Path)),"SmallGhostButton",accessibleName);
                b.Tag=exe.Path;AutomationProperties.SetHelpText(b,exe.Path);b.Margin=new Thickness(0,0,6,4);
                actions.Children.Add(b);detailActions.Add(b);pageActions.Add(b);
            }
            Act(exe.Blocked?"Unblock":"Block",NativeGameCommandKind.ToggleBlock,NativeGameCommandKind.ToggleBlock.ToString(),(exe.Blocked?"Unblock ":"Block ")+exe.Label);
            Act(exe.Launcher?"Use for gameplay":"Mark as launcher",NativeGameCommandKind.ToggleLauncher,NativeGameCommandKind.ToggleLauncher.ToString(),
                exe.Launcher?$"Use {exe.Label} for gameplay":$"Mark {exe.Label} as a launcher");
            if(exe.Approved||exe.CanApprove)Act(exe.Approved?"Revoke approval":"Approve detected",NativeGameCommandKind.ToggleApproval,"ToggleExecutableApproval",
                exe.Approved?$"Revoke approval for {exe.Label}":$"Approve detected {exe.Label}");
            if(exe.CanDetach)Act("Detach",NativeGameCommandKind.Detach,"DetachExecutable","Detach "+exe.Label);
            block.Children.Add(actions);pageRows.Children.Add(frame);
        }
        syncExecutablePaging?.Invoke();
        }
        RenderPage();
        return stack;
    }
    private WrapPanel ActionsRow(Row row,NativeGameDetails? data)
    {
        var wrap=new WrapPanel();AutomationProperties.SetAutomationId(wrap,"GameDetailActions");
        var id=row.Id;
        void Push(Button b){b.Margin=new Thickness(0,0,6,6);b.VerticalAlignment=VerticalAlignment.Center;wrap.Children.Add(b);detailActions.Add(b);}
        Push(Btn("Show clips",NativeGameCommandKind.ShowClips.ToString(),()=>Run(new(NativeGameCommandKind.ShowClips,id)),"StandardButton","Show clips for "+row.Name,null,true));
        Push(Btn("Rename\u2026",NativeGameCommandKind.Rename.ToString(),()=>Run(new(NativeGameCommandKind.Rename,id)),"SmallGhostButton","Rename "+row.Name));
        Push(Btn("Custom icon\u2026",NativeGameCommandKind.ChooseArtwork.ToString(),()=>Run(new(NativeGameCommandKind.ChooseArtwork,id)),"SmallGhostButton","Choose custom icon for "+row.Name));
        if(data?.HasArtworkOverride==true)
            Push(Btn("Reset icon",NativeGameCommandKind.ResetArtwork.ToString(),()=>Run(new(NativeGameCommandKind.ResetArtwork,id)),"SmallGhostButton","Reset automatic artwork for "+row.Name));
        return wrap;
    }
    private DockPanel RemoveRow(Row row)
    {
        var id=row.Id;var dock=new DockPanel();
        AutomationProperties.SetAutomationId(dock,"GameDetailRemoval");
        var remove=Btn("Remove",NativeGameCommandKind.RemoveManual.ToString(),()=>Run(new(NativeGameCommandKind.RemoveManual,id)),"SmallGhostButton","Remove "+row.Name+" from the catalogue");
        remove.SetResourceReference(ForegroundProperty,"Err");remove.ToolTip="Remove this manual entry. Game files are unchanged.";
        remove.VerticalAlignment=VerticalAlignment.Center;remove.Margin=new Thickness(10,0,0,0);
        DockPanel.SetDock(remove,Dock.Right);dock.Children.Add(remove);detailActions.Add(remove);
        var note=Txt("Manual entry. Removing it leaves game files unchanged.",12,"Fg2",false,17);
        note.VerticalAlignment=VerticalAlignment.Center;dock.Children.Add(note);
        return dock;
    }
    private void UpdateDetailEnabled()
    {
        bool enabled=bindings!=null&&!busy;
        foreach(var element in detailActions)if(element.IsEnabled!=enabled)element.IsEnabled=enabled;
        syncProfileActions?.Invoke();syncExecutablePaging?.Invoke();
    }
    private (string Id,string? Tag)? DetailFocusKey(out FrameworkElement? focused)
    {
        focused=Keyboard.FocusedElement as FrameworkElement;
        if(focused==null||!details.IsAncestorOf(focused))return null;
        return (AutomationProperties.GetAutomationId(focused),focused.Tag as string);
    }
    private void RestoreFocusLater(FrameworkElement? previous,(string Id,string? Tag) key)
    {
        _=Dispatcher.BeginInvoke(DispatcherPriority.Input,new Action(()=>
        {
            if(disposed||busy)return;
            // Respect a focus move the user made meanwhile; restore only focus lost to a disabled or rebuilt control.
            if(Keyboard.FocusedElement is FrameworkElement current&&!ReferenceEquals(current,previous)&&IsAncestorOf(current)&&current.IsVisible)return;
            FrameworkElement? target=previous!=null&&previous.IsVisible&&previous.IsEnabled&&IsAncestorOf(previous)?previous:
                key.Id.Length>0?FindFocusable(this,key.Id,key.Tag):null;
            if(target!=null)target.Focus();
            else if(detailRow!=null&&list.ItemContainerGenerator.ContainerFromItem(detailRow) is ListBoxItem item)item.Focus();
        }));
    }
    private static FrameworkElement? FindFocusable(DependencyObject root,string id,string? tag)
    {
        if(root is FrameworkElement fe&&fe.Focusable&&fe.IsVisible&&fe.IsEnabled&&AutomationProperties.GetAutomationId(fe)==id&&Equals(fe.Tag as string,tag))return fe;
        for(int i=0;i<VisualTreeHelper.GetChildrenCount(root);i++)if(FindFocusable(VisualTreeHelper.GetChild(root,i),id,tag) is {} found)return found;
        return null;
    }
    private static bool SameDetails(NativeGameDetails? a,NativeGameDetails? b)
    {
        if(ReferenceEquals(a,b))return true;
        if(a==null||b==null)return false;
        return a.Id==b.Id&&a.Manual==b.Manual&&a.ProfileId==b.ProfileId&&a.HasArtworkOverride==b.HasArtworkOverride&&
            a.CanEditProfile==b.CanEditProfile&&a.CanAssignProfile==b.CanAssignProfile&&
            a.Profiles.SequenceEqual(b.Profiles)&&a.Executables.SequenceEqual(b.Executables);
    }

    private async void Run(NativeGameCommand command,Action? onSuccess=null)
    {
        if(busy||bindings==null||disposed)return;
        var target=bindings;
        var focused=Keyboard.FocusedElement as FrameworkElement;
        (string Id,string? Tag)? focusKey=focused!=null&&IsAncestorOf(focused)?(AutomationProperties.GetAutomationId(focused),focused.Tag as string):null;
        busy=true;RefreshControls();UpdateDetailEnabled();
        bool succeeded=false;
        try
        {
            var outcome=await target.Execute(command);
            if(disposed)return;
            succeeded=outcome.Success;
            if(succeeded)onSuccess?.Invoke();
            ShowMessage(outcome.Message,outcome.Success?"Ok":"Warn");
        }
        catch(Exception ex){if(!disposed)ShowMessage(ex.Message,"Err");}
        finally
        {
            busy=false;
            if(!disposed)
            {
                if(succeeded&&command.Id!=null&&command.Kind is NativeGameCommandKind.ChooseArtwork or NativeGameCommandKind.ResetArtwork or NativeGameCommandKind.Attach or NativeGameCommandKind.Detach)
                    InvalidateArtwork(command.Id);
                RefreshControls();PresentDetails();
                if(focusKey is {} key)RestoreFocusLater(focused,key);
            }
        }
    }
    private void ShowMessage(string text,string brush)
    {
        message.Text=text;message.SetResourceReference(TextBlock.ForegroundProperty,brush);
        message.Visibility=string.IsNullOrWhiteSpace(text)?Visibility.Collapsed:Visibility.Visible;
        Announce(message);
    }
    private static void Announce(UIElement element)
    {
        if(AutomationPeer.ListenerExists(AutomationEvents.LiveRegionChanged))
            UIElementAutomationPeer.CreatePeerForElement(element)?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
    }

    internal static string StateLabel(NativeGameRow g)=>!g.CaptureEnabled?"Not recorded":g.Ready?"Ready":"Needs attention";
    /// <summary>Status text without the duplicated source prefix ("Steam · Ready to record" becomes "Ready to record").</summary>
    internal static string ReasonText(NativeGameRow g,string providerLabel)
    {
        var text=(g.Status??"").Trim();
        int split=text.IndexOf(" · ",StringComparison.Ordinal);
        if(split>0&&(Mentions(text[..split],g.Provider)||Mentions(text[..split],providerLabel)))return text[(split+3)..].Trim();
        foreach(var prefix in new[]{providerLabel,g.Provider})
        {
            if(prefix.Length==0||!text.StartsWith(prefix,StringComparison.OrdinalIgnoreCase))continue;
            var rest=text[prefix.Length..];
            if(rest.Length==0)return "";
            if(" |·—-".Contains(rest[0]))return rest.TrimStart(' ','|','·','—','-');
        }
        return text;
        static bool Mentions(string head,string value)=>value.Length>0&&head.Contains(value,StringComparison.OrdinalIgnoreCase);
    }
    private static string JoinParts(string a,string b)=>a.Length==0?b:b.Length==0?a:a+" · "+b;
    private static string InitialOf(string name)
    {
        var trimmed=(name??"").Trim();
        return trimmed.Length==0?"?":StringInfo.GetNextTextElement(trimmed).ToUpperInvariant();
    }
    internal static Brush SwatchFor(string id)
    {
        uint hash=2166136261u;
        foreach(var ch in id??""){hash^=ch;hash*=16777619u;}
        return Swatches[hash%(uint)Swatches.Length];
    }
    private static Brush[] CreateSwatches()
    {
        // Prototype swatch palette from the v2 Games capture; shown only when a game has no real artwork.
        var colors=new[]{(255,95,162),(95,194,122),(255,138,61),(127,182,232),(155,151,255),(212,154,76),(43,183,196),(139,139,150)};
        return colors.Select(c=>Frozen(Color.FromRgb((byte)c.Item1,(byte)c.Item2,(byte)c.Item3))).ToArray();
    }
    private static Brush Frozen(Color color){var brush=new SolidColorBrush(color);brush.Freeze();return brush;}
    private static Geometry FrozenPath(string data){var geometry=Geometry.Parse(data);geometry.Freeze();return geometry;}
    private static Geometry FrozenRect(double size,double radius){var geometry=new RectangleGeometry(new Rect(0,0,size,size),radius,radius);geometry.Freeze();return geometry;}
    private static void SetText(TextBlock block,string value){if(!string.Equals(block.Text,value,StringComparison.Ordinal))block.Text=value;}
    private static void SetPill(ContentControl pill,string text)
    {
        if(!Equals(pill.Content,text))pill.Content=text;
        var style=text=="Recording"?"MuninnGameStatusOk":"MuninnGameStatusMuted";
        if(!Equals(pill.Tag,style)){pill.Tag=style;pill.SetResourceReference(StyleProperty,style);}
    }
    private (Button Button,VIcon Icon,TextBlock Count) FilterItem(string key,string label,string icon)
    {
        var b=new Button{HorizontalAlignment=HorizontalAlignment.Stretch,Margin=new Thickness(0)};
        b.SetResourceReference(StyleProperty,"SidebarButton");
        var glyph=new VIcon(icon,16){Margin=new Thickness(0,0,10,0)};glyph.SetResourceReference(VIcon.InkProperty,"Fg3");
        var n=new TextBlock{FontSize=12,FontWeight=FontWeights.Normal,VerticalAlignment=VerticalAlignment.Center,Margin=new Thickness(8,0,0,0)};
        n.SetResourceReference(TextBlock.ForegroundProperty,"Fg3");
        var text=new TextBlock{Text=label,TextTrimming=TextTrimming.CharacterEllipsis,VerticalAlignment=VerticalAlignment.Center};
        var dock=new DockPanel();DockPanel.SetDock(glyph,Dock.Left);DockPanel.SetDock(n,Dock.Right);
        dock.Children.Add(glyph);dock.Children.Add(n);dock.Children.Add(text);b.Content=dock;
        AutomationProperties.SetAutomationId(b,"GameFilter"+key);AutomationProperties.SetName(b,label);
        b.Click+=(_,_)=>{filter=key;Filter();};
        return (b,glyph,n);
    }
    private static Button SidebarAction(string label,string icon,string id,Action click)
    {
        var b=new Button{HorizontalAlignment=HorizontalAlignment.Stretch,Margin=new Thickness(0)};
        b.SetResourceReference(StyleProperty,"SidebarButton");
        var glyph=new VIcon(icon,16){Margin=new Thickness(0,0,10,0)};glyph.SetResourceReference(VIcon.InkProperty,"Fg3");
        var dock=new DockPanel();DockPanel.SetDock(glyph,Dock.Left);dock.Children.Add(glyph);
        dock.Children.Add(new TextBlock{Text=label,TextTrimming=TextTrimming.CharacterEllipsis,VerticalAlignment=VerticalAlignment.Center});
        b.Content=dock;AutomationProperties.SetAutomationId(b,id);AutomationProperties.SetName(b,label);b.Click+=(_,_)=>click();return b;
    }
    private static Grid SectionTitle(string label,FrameworkElement? trailing=null)
    {
        var grid=new Grid{Height=28,Margin=new Thickness(0,10,0,0)};
        var text=Txt(label,12,"Fg3",true,18,TextWrapping.NoWrap);text.VerticalAlignment=VerticalAlignment.Center;text.Margin=new Thickness(6,0,6,0);
        text.TextTrimming=TextTrimming.CharacterEllipsis;grid.Children.Add(text);
        if(trailing!=null){trailing.HorizontalAlignment=HorizontalAlignment.Right;trailing.VerticalAlignment=VerticalAlignment.Center;grid.Children.Add(trailing);}
        return grid;
    }
    private static TextBlock HeaderLabel(string label)
    {
        var text=Txt(label,11,"Fg3",true,18,TextWrapping.NoWrap);text.TextTrimming=TextTrimming.CharacterEllipsis;text.VerticalAlignment=VerticalAlignment.Center;return text;
    }
    private static Grid FieldRow(string label,FrameworkElement value,string brush="Fg2",bool stretch=false)
    {
        var grid=new Grid{MinHeight=28};
        grid.ColumnDefinitions.Add(new(){Width=stretch?GridLength.Auto:new GridLength(1,GridUnitType.Star)});
        grid.ColumnDefinitions.Add(new(){Width=stretch?new GridLength(1,GridUnitType.Star):GridLength.Auto});
        var text=Txt(label,12,brush,false,18);text.VerticalAlignment=VerticalAlignment.Center;text.Margin=new Thickness(0,0,10,0);
        grid.Children.Add(text);Grid.SetColumn(value,1);value.VerticalAlignment=VerticalAlignment.Center;grid.Children.Add(value);
        return grid;
    }
    private static Border Callout(string text,string id)
    {
        var callout=new Border{CornerRadius=new CornerRadius(10),Padding=new Thickness(12,10,12,10)};callout.SetResourceReference(Border.BackgroundProperty,"Sunken");
        AutomationProperties.SetAutomationId(callout,id);
        var dock=new DockPanel();
        var glyph=new VIcon("alert",16){VerticalAlignment=VerticalAlignment.Top,Margin=new Thickness(0,1,10,0)};glyph.SetResourceReference(VIcon.InkProperty,"Warn");
        DockPanel.SetDock(glyph,Dock.Left);dock.Children.Add(glyph);
        dock.Children.Add(Txt(text,12,"Fg2",false,17));callout.Child=dock;return callout;
    }
    private static Border AppCard(string name,string description,string icon,bool brand,ContentControl state,ToggleButton? toggle,Button? settings=null)
    {
        var card=Surface();card.Padding=new Thickness(14,12,14,12);card.MinHeight=78;card.HorizontalAlignment=HorizontalAlignment.Left;
        var content=new DockPanel{LastChildFill=true};card.Child=content;
        var iconHost=new Border{Width=36,Height=36,CornerRadius=new CornerRadius(10),Margin=new Thickness(0,0,12,0),VerticalAlignment=VerticalAlignment.Center};
        var glyph=new VIcon(icon,16){HorizontalAlignment=HorizontalAlignment.Center,VerticalAlignment=VerticalAlignment.Center};
        if(brand){iconHost.Background=DiscordBrand;glyph.Ink=Brushes.White;}
        else{iconHost.SetResourceReference(Border.BackgroundProperty,"Raised2");glyph.SetResourceReference(VIcon.InkProperty,"Fg1");}
        iconHost.Child=glyph;DockPanel.SetDock(iconHost,Dock.Left);content.Children.Add(iconHost);
        if(toggle!=null){toggle.VerticalAlignment=VerticalAlignment.Center;toggle.Margin=new Thickness(12,0,0,0);DockPanel.SetDock(toggle,Dock.Right);content.Children.Add(toggle);}
        if(settings!=null){settings.Margin=new Thickness(8,0,0,0);settings.VerticalAlignment=VerticalAlignment.Center;DockPanel.SetDock(settings,Dock.Right);content.Children.Add(settings);}
        state.SetResourceReference(StyleProperty,"MuninnGameStatusMuted");state.Tag="MuninnGameStatusMuted";
        state.Margin=new Thickness(12,0,0,0);state.VerticalAlignment=VerticalAlignment.Center;DockPanel.SetDock(state,Dock.Right);content.Children.Add(state);
        var text=new StackPanel{VerticalAlignment=VerticalAlignment.Center};
        text.Children.Add(Txt(name,13,"Fg1",true,18));
        text.Children.Add(Txt(description,12,"Fg3",false,18));
        content.Children.Add(text);return card;
    }
    private static TextBlock Txt(string value,double size,string brush,bool bold=false,double lineHeight=0,TextWrapping wrap=TextWrapping.Wrap)
    {
        var t=new TextBlock{Text=value,FontSize=size,FontWeight=bold?FontWeights.SemiBold:FontWeights.Normal,TextWrapping=wrap};
        // Preserve explicitly tuned fixed-line-height cards; ordinary wrapping text follows the workspace size.
        if(lineHeight>0){t.LineHeight=lineHeight;t.LineStackingStrategy=LineStackingStrategy.BlockLineHeight;}
        else if(NativeSettingsView.HasSizingText(size))t.SetResourceReference(TextBlock.FontSizeProperty,NativeSettingsView.SettingsTextKey(size));
        t.SetResourceReference(TextBlock.ForegroundProperty,brush);return t;
    }
    private static Border Surface()
    {
        var b=new Border{CornerRadius=new CornerRadius(12)};b.SetResourceReference(Border.BackgroundProperty,"Raised");return b;
    }
    /// <summary>Canonical .btn / .btn.sm (26 DIP, radius 6) with an optional leading icon that follows the button foreground.</summary>
    private static Button Btn(string label,string id,Action click,string style="StandardButton",string? name=null,string? icon=null,bool small=false)
    {
        var b=new Button{Margin=new Thickness(0)};
        b.SetResourceReference(StyleProperty,label.Length>0?style switch{"GhostButton"=>"TextActionButton","SmallGhostButton"=>"SmallTextActionButton",_=>style}:style);
        if(small){b.SetResourceReference(HeightProperty,"NativeSettingsHeight26");b.MinHeight=0;b.MinWidth=26;b.Padding=new Thickness(9,0,9,0);b.SetResourceReference(FontSizeProperty,"NativeSettingsText12");b.SetResourceReference(TemplateProperty,"ButtonTemplateR6");}
        if(icon==null)b.Content=label;
        else
        {
            var glyph=new VIcon(icon,16);glyph.SetBinding(VIcon.InkProperty,new Binding(nameof(Control.Foreground)){Source=b});
            if(label.Length==0)b.Content=glyph;
            else
            {
                glyph.Margin=new Thickness(0,0,small?5:6,0);
                var row=new StackPanel{Orientation=Orientation.Horizontal};row.Children.Add(glyph);
                row.Children.Add(new TextBlock{Text=label,VerticalAlignment=VerticalAlignment.Center});b.Content=row;
            }
        }
        AutomationProperties.SetAutomationId(b,id);AutomationProperties.SetName(b,name??label);b.Click+=(_,_)=>click();return b;
    }
}
