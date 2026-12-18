using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;

namespace QuickClip.NativeUi;

public partial class NativeWindow
{
    private bool syncingDate;
    private double DateRailWidth=>IsGallery&&galleryWindow is { Dates.Length:>1 }?24:0;

    private void InitializeDateRail()
    {
        GalleryDates.ValueChanged+=(_,_)=>{
            if(syncingDate)return;
            ShowDate();
            if(!GalleryDates.IsMouseCaptureWithin&&Mouse.LeftButton!=MouseButtonState.Pressed)
                _=JumpToDateAsync();
        };
        GalleryDates.AddHandler(Mouse.PreviewMouseUpEvent,new MouseButtonEventHandler((_,e)=>{
            if(e.ChangedButton==MouseButton.Left)_=JumpToDateAsync();
        }),true);
        GalleryDates.MouseEnter+=(_,_)=>ShowDate();
        GalleryDates.GotKeyboardFocus+=(_,_)=>ShowDate();
        GalleryDates.MouseLeave+=(_,_)=>{if(!GalleryDates.IsMouseCaptureWithin)DatePreview.Visibility=Visibility.Collapsed;};
        GalleryDates.LostMouseCapture+=(_,_)=>DatePreview.Visibility=Visibility.Collapsed;
        GalleryDates.LostKeyboardFocus+=(_,_)=>DatePreview.Visibility=Visibility.Collapsed;
    }

    private void UpdateDateRail()
    {
        GalleryList.Margin=new Thickness(dense?14:20,0,DateRailWidth,0);
        GalleryDates.Visibility=DateRailWidth>0?Visibility.Visible:Visibility.Collapsed;
        DatePreview.Visibility=Visibility.Collapsed;
        syncingDate=true;
        GalleryDates.Maximum=Math.Max(0,(galleryWindow?.Dates.Length??0)-1);
        if(GalleryScroll()?.VerticalOffset is null or 0)GalleryDates.Value=0;
        syncingDate=false;
    }

    private void ShowDate()
    {
        if(!GalleryDates.IsVisible||galleryWindow is not {} window||GalleryDates.Value>=window.Dates.Length)return;
        var day=window.Dates[(int)GalleryDates.Value].Day;
        DatePreviewLabel.Text=day.ToString("ddd, d MMM yyyy");
        AutomationProperties.SetItemStatus(GalleryDates,DatePreviewLabel.Text);
        DatePreview.Margin=new Thickness(0,Math.Max(0,GalleryDates.ActualHeight-32)*GalleryDates.Value/Math.Max(1,GalleryDates.Maximum),32,0);
        DatePreview.Visibility=Visibility.Visible;
    }

    private void SyncDateRail()
    {
        if(!GalleryDates.IsVisible||GalleryDates.IsMouseCaptureWithin||galleryWindow is not {} window)return;
        var scroll=GalleryScroll();
        if(scroll==null)return;
        if(Descendants<VirtualizingStackPanel>(GalleryList).FirstOrDefault() is not {} panel)return;
        var first=panel.Children.OfType<ListBoxItem>()
            .Where(i=>i.DataContext is NativeGalleryRow {Kind:"heading" or "cards",Clips.Length:>0})
            .Select(i=>(Row:(NativeGalleryRow)i.DataContext,Y:i.TranslatePoint(new Point(),scroll).Y,i.ActualHeight))
            .Where(x=>x.Y+x.ActualHeight>0).MinBy(x=>x.Y).Row;
        if(first==null)return;
        var day=LocalDate(first.Clips[0]).Date;
        int index=Array.FindIndex(window.Dates,d=>d.Day==day);
        if(index<0)return;
        syncingDate=true;GalleryDates.Value=index;syncingDate=false;
        if(GalleryDates.IsMouseOver||GalleryDates.IsKeyboardFocused)ShowDate();
    }

    private async Task JumpToDateAsync()
    {
        if(closed||!IsGallery||loading||galleryAppending||backgroundGalleryRefresh||libraryMutation||
            session.MutationActive||galleryWindow is not {} window||GalleryDates.Value>=window.Dates.Length)return;
        var (day,start)=window.Dates[(int)GalleryDates.Value];
        StopGalleryScroll(true);
        if(start>=window.Scanned)
        {
            int expected=queryGeneration+1;
            await LoadMoreGalleryAsync(start);
            if(closed||!IsGallery||queryGeneration!=expected||galleryAppendFailed)return;
        }
        var heading=GalleryList.Items.Cast<NativeGalleryRow>().FirstOrDefault(row=>
            row.Kind=="heading"&&row.Clips.Length>0&&LocalDate(row.Clips[0]).Date==day);
        if(heading==null){Notify("No available clips on this date.");return;}
        // Virtualization estimates unrealized row heights. Correct the offset
        // against the realized heading after the viewport has recycled its rows.
        int generation=++galleryAnchorGeneration;
        GalleryList.ScrollIntoView(heading);
        for(int pass=0;pass<6;pass++)
        {
            await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.ContextIdle);
            if(closed||!IsGallery||generation!=galleryAnchorGeneration||GalleryScroll() is not {} scroll)return;
            GalleryList.UpdateLayout();
            if(GalleryList.ItemContainerGenerator.ContainerFromItem(heading) is not ListBoxItem item)continue;
            double top=item.TranslatePoint(new Point(),scroll).Y;
            if(Math.Abs(top)<1){if(pass>0)return;continue;}
            scroll.ScrollToVerticalOffset(Math.Max(0,scroll.VerticalOffset+top));
        }
    }
}
