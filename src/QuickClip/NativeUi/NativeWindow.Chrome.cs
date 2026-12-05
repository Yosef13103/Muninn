using System.Windows;
using System.Windows.Shell;
using System.Windows.Controls;

namespace QuickClip.NativeUi;

/// <summary>Three persistent title slots. The search can never occupy the action slot,
/// even on the first layout pass of a resize or a scale change. No resize timer participates.</summary>
public sealed class NativeTitleLayout:Panel
{
    internal Action<double>? Prepare {get;set;}
    internal Func<bool>? ShowSearch {get;set;}
    internal Func<double,double>? SearchBoundary {get;set;}
    internal Action<NativeWindow.SearchGeometry>? ConfigureSearch {get;set;}
    private (double Brand,double Actions,NativeWindow.SearchGeometry Search) MeasureSlots(double width,double height)
    {
        Prepare?.Invoke(width);
        var unbounded=new Size(double.PositiveInfinity,height);
        InternalChildren[0].Measure(unbounded);InternalChildren[2].Measure(unbounded);
        double actions=Math.Min(width,InternalChildren[2].DesiredSize.Width);
        double brand=Math.Min(Math.Max(0,width-actions),InternalChildren[0].DesiredSize.Width);
        var search=NativeWindow.ComputeSearchGeometry(width,Math.Max(brand+18,SearchBoundary?.Invoke(width)??0),actions+12,ShowSearch?.Invoke()==true);
        ConfigureSearch?.Invoke(search);
        InternalChildren[1].Measure(new Size(search.LaneVisible?search.Field:0,height));
        return (brand,actions,search);
    }
    protected override Size MeasureOverride(Size available)
    {
        if(InternalChildren.Count!=3)return new Size();
        double w=double.IsFinite(available.Width)?Math.Max(0,available.Width):1440;
        double h=double.IsFinite(available.Height)?Math.Max(0,available.Height):40;
        MeasureSlots(w,h);return new Size(w,h);
    }
    protected override Size ArrangeOverride(Size finalSize)
    {
        if(InternalChildren.Count!=3)return finalSize;
        // Arrange may receive a different constraint without a new measure (e.g. parent clipping).
        var slots=MeasureSlots(finalSize.Width,finalSize.Height);
        InternalChildren[0].Arrange(new Rect(0,0,slots.Brand,finalSize.Height));
        var g=slots.Search;
        InternalChildren[1].Arrange(new Rect(g.LaneVisible?g.LaneLeft:0,0,g.LaneVisible?g.Field:0,finalSize.Height));
        InternalChildren[2].Arrange(new Rect(finalSize.Width-slots.Actions,0,slots.Actions,finalSize.Height));
        return finalSize;
    }
}

// Reserve the trailing caption buttons even when WPF carries a stale desired
// size through a rapid arrange-only transition. Never clip the Close affordance.
public sealed class NativeTitleActionsLayout:Panel
{
    protected override Size MeasureOverride(Size available)
    {
        double height=double.IsFinite(available.Height)?available.Height:40,width=0;
        foreach(UIElement child in InternalChildren){child.Measure(new Size(double.PositiveInfinity,height));width+=child.DesiredSize.Width;}
        return new Size(width,height);
    }
    protected override Size ArrangeOverride(Size finalSize)
    {
        double x=finalSize.Width;
        for(int i=InternalChildren.Count-1;i>=0;i--)
        {
            var child=InternalChildren[i];
            child.Measure(new Size(double.PositiveInfinity,finalSize.Height));
            double width=child.DesiredSize.Width;x-=width;
            child.Arrange(new Rect(x,0,width,finalSize.Height));
        }
        return finalSize;
    }
}

// Shell caption: the OS owns HTCAPTION via WindowChrome, so drag-to-restore, Aero snap, double-click maximize,
// system menu and edge resize/DPI behave natively. No manual DragMove or fake snap. Interactive title content
// opts out with WindowChrome.IsHitTestVisibleInChrome in XAML (SearchChrome, TitleActions; inherited by buttons).
public partial class NativeWindow
{
    private TextBlock? brandWordmark;
    private TextBlock? saveClipLabel;
    private Button? maximizeButton;

    // The Windows caption command remains OS-owned; update only its visible and accessible affordance.
    internal void UpdateMaximizeButton(WindowState state)
    {
        if(maximizeButton==null||state==WindowState.Minimized)return;
        bool restore=state==WindowState.Maximized;
        string name=restore?"Restore down":"Maximize";
        if(maximizeButton.ToolTip as string==name)return;
        var glyph=Glyph(restore?"windowrestore":"max",16);
        glyph.SetBinding(VIcon.InkProperty,new System.Windows.Data.Binding(nameof(Control.Foreground)){Source=maximizeButton});
        maximizeButton.Content=glyph;
        maximizeButton.ToolTip=name;
        System.Windows.Automation.AutomationProperties.SetName(maximizeButton,name);
    }

    private void InitializeShellChrome()
    {
        TitleBar.Prepare=PrepareTitleSlots;
        TitleBar.ShowSearch=()=>IsGallery;
        TitleBar.SearchBoundary=w=>(w<=950?56:68)+(IsGallery&&(w>1100||drawer)?(dense?228:248):0);
        TitleBar.ConfigureSearch=ApplySearchGeometry;
        TitleBar.SizeChanged+=(_,_)=>UpdateCaptionHeight();
        TitleBar.IsVisibleChanged+=(_,_)=>{if(!TitleBar.IsVisible)RetireRecordingPreview();UpdateCaptionHeight();};
        Root.SizeChanged+=(_,_)=>UpdateCaptionHeight();
        StateChanged+=(_,_)=>{UpdateCaptionHeight();UpdateMaximizeButton(WindowState);};
        DpiChanged+=(_,_)=>UpdateCaptionHeight();
        Loaded+=(_,_)=>UpdateCaptionHeight();
    }

    /// <summary>Caption band height in window DIPs; zero when the title bar is hidden (media fullscreen) so video is never draggable.</summary>
    internal static double CaptionHeightFor(bool titleVisible,double titleBottom,double resizeTop=0)
        =>titleVisible&&titleBottom>0&&double.IsFinite(titleBottom)?Math.Round(Math.Max(0,titleBottom-resizeTop),2):0;

    private void UpdateCaptionHeight()
    {
        var chrome=WindowChrome.GetWindowChrome(this);if(chrome==null)return;
        // Title row is Root row 0: caption bottom = maximized inset + scaled title height (Root.LayoutTransform scale).
        bool visible=TitleBar.Visibility==Visibility.Visible&&fullscreen==null;
        double bottom=visible?Root.Margin.Top+(TitleBar.ActualHeight>0?TitleBar.ActualHeight:Root.RowDefinitions[0].Height.Value)*interfaceScale:0;
        // WindowChrome adds the top resize border to CaptionHeight in nonclient hit-testing.
        double next=CaptionHeightFor(visible,bottom,chrome.ResizeBorderThickness.Top);
        if(Math.Abs(chrome.CaptionHeight-next)>.01)chrome.CaptionHeight=next;
    }

    internal readonly record struct SearchGeometry(double Field,double LaneLeft,bool KeyVisible,bool LaneVisible);

    /// <summary>Pure title-bar search placement: centred in the window, clamped between brand (left) and actions (right).</summary>
    internal static SearchGeometry ComputeSearchGeometry(double width,double left,double right,bool gallery)
    {
        double field=Math.Min(320,Math.Max(0,width-left-right));
        double x=left;
        return new SearchGeometry(field,x,field>=240,gallery&&field>=90);
    }

    private void PrepareTitleSlots(double availableWidth)
    {
        BuildBrand(availableWidth);BuildTitleActions(availableWidth);
    }
    private void ApplySearchGeometry(SearchGeometry g)
    {
        SearchKey.Visibility=g.KeyVisible&&g.LaneVisible?Visibility.Visible:Visibility.Collapsed;
        SearchLane.Visibility=g.LaneVisible?Visibility.Visible:Visibility.Collapsed;
    }
}
