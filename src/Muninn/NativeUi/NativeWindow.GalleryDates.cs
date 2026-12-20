using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using Muninn.Web;

namespace Muninn.NativeUi;

public partial class NativeWindow
{
    private bool syncingDate;
    private readonly DispatcherTimer datePreviewIdle=new(){Interval=TimeSpan.FromMilliseconds(750)};
    private double DateRailWidth=>IsGallery&&galleryWindow is { Dates.Length:>1 }?24:0;

    private void InitializeDateRail()
    {
        GalleryDates.ValueChanged+=(_,_)=>{
            if(syncingDate)return;
            ShowDate();
            if(GalleryDates.IsMouseCaptureWithin||Mouse.LeftButton==MouseButtonState.Pressed)
            {
                if(GalleryScroll() is {} scroll&&galleryWindow is {} window)
                {
                    double target=GalleryDates.Value*DateRange(scroll,window);
                    if(target<=scroll.ScrollableHeight)scroll.ScrollToVerticalOffset(target);
                }
            }
            else _=JumpToDateAsync(GalleryDates.Value);
        };
        GalleryDates.AddHandler(Mouse.PreviewMouseUpEvent,new MouseButtonEventHandler((_,e)=>{
            if(e.ChangedButton==MouseButton.Left)_=JumpToDateAsync(GalleryDates.Value);
        }),true);
        GalleryDates.MouseEnter+=(_,_)=>ShowDate();
        GalleryDates.GotKeyboardFocus+=(_,_)=>ShowDate();
        datePreviewIdle.Tick+=(_,_)=>{datePreviewIdle.Stop();DismissDateUnlessInteracting();};
        GalleryDates.MouseLeave+=(_,_)=>DismissDateUnlessInteracting();
        GalleryDates.LostMouseCapture+=(_,_)=>DismissDateUnlessInteracting();
        GalleryDates.LostKeyboardFocus+=(_,_)=>DismissDateUnlessInteracting();
        GalleryList.IsVisibleChanged+=(_,_)=>{if(!GalleryList.IsVisible)HideDate();};
    }

    private void UpdateDateRail()
    {
        GalleryList.Margin=new Thickness(dense?14:20,0,DateRailWidth,0);
        bool hasDateRail=DateRailWidth>0;
        // Hide only the built-in scrollbar chrome; Hidden preserves extent, offsets and virtualization.
        ScrollViewer.SetVerticalScrollBarVisibility(GalleryList,hasDateRail?ScrollBarVisibility.Hidden:ScrollBarVisibility.Auto);
        GalleryDates.Visibility=hasDateRail?Visibility.Visible:Visibility.Collapsed;
        if(!hasDateRail)HideDate();
        else UpdateDatePosition();
    }

    private void ShowDate()
    {
        if(!GalleryDates.IsVisible||galleryWindow is not { Dates.Length:>0 } window||GalleryScroll() is not {} scroll)return;
        var day=PreviewDay(scroll,window);
        DatePreviewLabel.Text=day.ToString("D",CultureInfo.CurrentCulture);
        AutomationProperties.SetItemStatus(GalleryDates,DatePreviewLabel.Text);
        DatePreview.Margin=new Thickness(0,GalleryDates.Margin.Top+Math.Max(0,GalleryDates.ActualHeight-32)*GalleryDates.Value/Math.Max(1,GalleryDates.Maximum),32,0);
        if(DatePreview.Visibility==Visibility.Visible)return;
        DatePreview.Visibility=Visibility.Visible;
        if(LayoutMotion.ReducedMotion||SystemParameters.HighContrast||!DatePreview.IsLoaded)return;
        var time=TimeSpan.FromMilliseconds(155);
        var easing=new QuadraticEase{EasingMode=EasingMode.EaseOut};
        DatePreview.BeginAnimation(OpacityProperty,new DoubleAnimation(0,1,time){EasingFunction=easing,FillBehavior=FillBehavior.Stop});
        DatePreviewOffset.BeginAnimation(TranslateTransform.XProperty,new DoubleAnimation(8,0,time){EasingFunction=easing,FillBehavior=FillBehavior.Stop});
    }

    private void DismissDateUnlessInteracting()
    {
        if(!datePreviewIdle.IsEnabled&&!GalleryDates.IsMouseOver&&!GalleryDates.IsMouseCaptureWithin&&!GalleryDates.IsKeyboardFocusWithin)
            HideDate();
    }

    private void HideDate()
    {
        datePreviewIdle.Stop();
        DatePreview.BeginAnimation(OpacityProperty,null);
        DatePreviewOffset.BeginAnimation(TranslateTransform.XProperty,null);
        DatePreview.Visibility=Visibility.Collapsed;
    }

    // Pixel scrolling includes the whole viewport. Dates are unevenly spaced, and several groups
    // can fit in the final viewport. Reserve estimated space only for the unscanned suffix.
    internal static double DateRailRange(double extent,double viewport,int scanned,int total)=>
        Math.Max(0,(scanned>0&&scanned<total?extent*total/scanned:extent)-viewport);

    private static double DateRange(ScrollViewer scroll,NativeGalleryWindow window)=>
        DateRailRange(scroll.ExtentHeight,scroll.ViewportHeight,window.Scanned,window.Total);

    internal static int DateRailClip(double fraction,int total)=>
        Math.Clamp((int)(fraction*total),0,Math.Max(0,total-1));

    private DateTime PreviewDay(ScrollViewer scroll,NativeGalleryWindow window)
    {
        double fraction=GalleryDates.Value;
        if(fraction<=0)return window.Dates[0].Day;
        if(fraction>=1)return window.Dates[^1].Day;
        // Sample the row under the corresponding point in the viewport, including partial rows.
        double y=fraction*(DateRange(scroll,window)+scroll.ViewportHeight)-scroll.VerticalOffset;
        if(y>=0&&y<=scroll.ViewportHeight&&Descendants<VirtualizingStackPanel>(GalleryList).FirstOrDefault() is {} panel)
        {
            NativeGalleryRow? nearest=null;
            double distance=double.PositiveInfinity;
            foreach(var item in panel.Children.OfType<ListBoxItem>())
            {
                if(item.DataContext is not NativeGalleryRow {Kind:"heading" or "cards",Clips.Length:>0} row||item.ActualHeight<=0)continue;
                double top=item.TranslatePoint(new Point(),scroll).Y;
                double gap=Math.Max(0,Math.Max(top-y,y-top-item.ActualHeight));
                if(gap>=distance)continue;
                nearest=row;distance=gap;
            }
            if(nearest!=null)return LocalDate(nearest.Clips[0]).Date;
        }
        // During a drag the target may not have been mapped into the virtualized list yet.
        int clip=DateRailClip(fraction,window.Total);
        int low=0,high=window.Dates.Length;
        while(high-low>1)
        {
            int middle=low+(high-low)/2;
            if(window.Dates[middle].Start<=clip)low=middle;else high=middle;
        }
        return window.Dates[low].Day;
    }

    private void UpdateDatePosition()
    {
        if(closed||!GalleryDates.IsVisible||GalleryDates.IsMouseCaptureWithin||pendingDateJump!=null||
            galleryWindow is not {} window||GalleryScroll() is not {} scroll)return;
        double range=DateRange(scroll,window);
        syncingDate=true;
        try{GalleryDates.Value=range>0?Math.Clamp(scroll.VerticalOffset/range,0,1):0;}
        finally{syncingDate=false;}
    }

    private void SyncDateRail()
    {
        if(closed||!GalleryDates.IsVisible)return;
        UpdateDatePosition();
        ShowDate();
        datePreviewIdle.Stop();datePreviewIdle.Start();
    }

    private int dateJumpGeneration;
    private (int Generation,double Fraction)? pendingDateJump;
    private void ResumePendingDateJump()
    {
        if(pendingDateJump is not {} pending)return;
        pendingDateJump=null;
        if(closed||!IsGallery)return;
        if(!galleryAppendFailed&&pending.Generation==queryGeneration)_=JumpToDateAsync(pending.Fraction);
        else SyncDateRail();
    }

    private async Task JumpToDateAsync(double fraction)
    {
        if(closed||!IsGallery||loading||libraryMutation||session.MutationActive||galleryWindow is not {} window)return;
        int request=++dateJumpGeneration;
        if(galleryAppending){pendingDateJump=(queryGeneration,fraction);return;}
        if(backgroundGalleryRefresh||GalleryScroll() is not {} viewport){SyncDateRail();return;}
        StopGalleryScroll(true);
        if(window.Scanned<window.Total&&fraction*DateRange(viewport,window)>viewport.ScrollableHeight)
        {
            int expected=queryGeneration+1;
            await LoadMoreGalleryAsync(Math.Max(window.Scanned,DateRailClip(fraction,window.Total)));
            if(closed||!IsGallery||request!=dateJumpGeneration)return;
            if(queryGeneration!=expected||galleryAppendFailed||galleryWindow is not {} loaded){SyncDateRail();return;}
            window=loaded;
        }

        // Recycling can revise the estimated extent after a long jump. Reapply the same fraction
        // against the settled geometry, and cancel if another gesture takes ownership.
        int generation=++galleryAnchorGeneration;
        for(int pass=0;pass<6;pass++)
        {
            if(closed||!IsGallery||request!=dateJumpGeneration||generation!=galleryAnchorGeneration||
                !ReferenceEquals(window,galleryWindow)||GalleryScroll() is not {} scroll)return;
            double offset=Math.Min(scroll.ScrollableHeight,fraction*DateRange(scroll,window));
            if(Math.Abs(scroll.VerticalOffset-offset)<.1)break;
            if(fraction>=1)scroll.ScrollToBottom();
            else scroll.ScrollToVerticalOffset(offset);
            await System.Windows.Threading.Dispatcher.Yield(DispatcherPriority.ContextIdle);
        }
        SyncDateRail();
    }
}
