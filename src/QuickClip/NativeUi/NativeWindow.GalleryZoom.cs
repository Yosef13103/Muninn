using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;

namespace QuickClip.NativeUi;

public partial class NativeWindow
{
    private int? customGalleryWidth;
    private double displayedGalleryWidth;
    private int? requestedGalleryWidth;
    private bool galleryZoomPending;
    private readonly DispatcherTimer zoomFrame=new(){Interval=TimeSpan.FromMilliseconds(65)};
    private readonly DispatcherTimer zoomSettle=new(){Interval=TimeSpan.FromMilliseconds(180)};
    private int galleryAnchorGeneration;
    private GalleryAnchor? activeZoomAnchor;
    private sealed record GalleryAnchor(string ClipId,Guid? IndexId,string Kind,double HiddenFraction);
    private void InitializeGalleryZoom()
    {
        int stored=Math.Clamp(AppSettings.Current.GalleryThumbnailWidth,180,800);
        if(stored is not (220 or 440 or 660))customGalleryWidth=stored;
        zoomFrame.Tick+=(_,_)=>{zoomFrame.Stop();PreviewGalleryZoom();};
        zoomSettle.Tick+=(_,_)=>{zoomSettle.Stop();zoomFrame.Stop();ApplyGalleryZoom();CommitGalleryZoom();galleryZoomPending=false;activeZoomAnchor=null;StopGalleryScroll(true);};
    }
    // Owner override: fixed preset targets and continuous zoom use identical packing.
    // A narrow viewport may reduce one card, never stretch cards at column boundaries.
    internal static (int Columns,double Width) GalleryDimensions(double inner,double gap,double minimum,int? customWidth)
    {
        double preferred=Math.Clamp(customWidth??minimum,180,800);
        int columns=Math.Clamp((int)Math.Floor((inner+gap)/(preferred+gap)),1,8);
        return(columns,Math.Max(1,Math.Min(preferred,(inner-gap*(columns-1))/columns)));
    }
    private void ZoomGalleryWheel(int delta)
    {
        if(!IsGallery||closed||loading||delta==0)return;
        int before=requestedGalleryWidth??customGalleryWidth??440;
        var next=QuickClip.Views.GalleryView.ZoomCardWidth(displayedGalleryWidth,before,delta);
        if(next is 220 or 660)next+=Math.Sign(delta); // reserved persisted preset values
        if(next==before)return;
        if(!galleryZoomPending){activeZoomAnchor=CaptureGalleryAnchor();StopGalleryScroll(true);StopGalleryHover();}
        requestedGalleryWidth=next;galleryZoomPending=true;
        if(!zoomFrame.IsEnabled)zoomFrame.Start();
        zoomSettle.Stop();zoomSettle.Start();
    }
    private GalleryAnchor? CaptureGalleryAnchor()
    {
        if(galleryZoomPending)return activeZoomAnchor; // resize during the same burst shares its original anchor
        var scroll=GalleryScroll();
        if(scroll==null||scroll.VerticalOffset<=0||scroll.ViewportHeight<=0)return null;
        ListBoxItem? first=null;double top=double.PositiveInfinity;
        // WPF recycling means only realized containers exist in the visual tree.
        foreach(var item in Descendants<ListBoxItem>(GalleryList))
        {
            if(item.DataContext is not NativeGalleryRow {Kind:"cards" or "heading",Clips.Length:>0}||item.ActualHeight<=0)continue;
            var y=item.TranslatePoint(new Point(),scroll).Y;
            if(y+item.ActualHeight<=0||y>=scroll.ViewportHeight||y>=top)continue;
            first=item;top=y;
        }
        return first?.DataContext is NativeGalleryRow row
            ?new(row.Clips[0].Id,row.Clips[0].IndexId,row.Kind,Math.Clamp(-top/first.ActualHeight,-1,1)):null;
    }
    private void RestoreGalleryAnchor(GalleryAnchor? anchor)
    {
        int generation=++galleryAnchorGeneration;
        if(anchor==null)return;
        var rows=GalleryList.ItemsSource;
        var match=GalleryList.Items.Cast<NativeGalleryRow>().FirstOrDefault(r=>r.Kind==anchor.Kind&&r.Clips.Any(c=>c.Id==anchor.ClipId||(anchor.IndexId is Guid id&&c.IndexId==id)));
        if(match==null)return;
        GalleryList.ScrollIntoView(match);
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded,new Action(()=>{
            if(closed||!IsGallery||generation!=galleryAnchorGeneration||!ReferenceEquals(rows,GalleryList.ItemsSource))return;
            var scroll=GalleryScroll();
            if(scroll==null||GalleryList.ItemContainerGenerator.ContainerFromItem(match) is not ListBoxItem item)return;
            double top=item.TranslatePoint(new Point(),scroll).Y;
            scroll.ScrollToVerticalOffset(Math.Max(0,scroll.VerticalOffset+top+anchor.HiddenFraction*item.ActualHeight));
        }));
    }
    // Match the original Gallery gesture: resize existing cards during the
    // burst, then change row membership at most once at settlement.
    private bool ResizeGalleryRows(int columns,double target)
    {
        if(GalleryList.ItemsSource is not IEnumerable<NativeGalleryRow> source)return false;
        var rows=source.ToArray();
        if(rows.Length==0||rows.Any(row=>row.Columns!=columns||row.Kind is not ("cards" or "heading")))return false;
        foreach(var row in rows)
        {
            double height=row.Kind=="cards"?target*9/16+(row.Height-row.Width*9/16):row.Height;
            row.Resize(target,height);
        }
        displayedGalleryWidth=target;
        return true;
    }
    private void PreviewGalleryZoom()
    {
        if(requestedGalleryWidth is not int next||closed||!IsGallery||loading)return;
        if(GalleryList.ItemsSource is not IEnumerable<NativeGalleryRow> rows||rows.FirstOrDefault() is not {} first)return;
        double gap=dense?10:16;
        double inner=Math.Max(1,width-RailColumn.Width.Value-SidebarColumn.Width.Value-(dense?28:40)-1);
        double target=Math.Max(1,Math.Min(next,(inner-gap*(first.Columns-1))/first.Columns));
        ResizeGalleryRows(first.Columns,target);
    }
    private void ApplyGalleryZoom()
    {
        if(requestedGalleryWidth is not int next||closed||!IsGallery){requestedGalleryWidth=null;return;}
        requestedGalleryWidth=null;
        var anchor=galleryZoomPending?activeZoomAnchor:CaptureGalleryAnchor();
        customGalleryWidth=next;size=next<=300?"S":next<=550?"M":"L";
        BuildHeader();
        var (columns,width)=CurrentGalleryDimensions();
        if(!ResizeGalleryRows(columns,width))BuildRows(false);
        else GalleryList.UpdateLayout();
        RestoreGalleryAnchor(anchor);
    }
    private void CommitGalleryZoom()
    {
        if(!galleryZoomPending||customGalleryWidth is not int next)return;
        if(NativeSettingCommit.Change(()=>AppSettings.Current.GalleryThumbnailWidth,v=>AppSettings.Current.GalleryThumbnailWidth=v,next,valid:v=>v>=180&&v<=800))return;
        var stored=Math.Clamp(AppSettings.Current.GalleryThumbnailWidth,180,800);
        customGalleryWidth=stored is 220 or 440 or 660?null:stored;
        size=stored<=300?"S":stored<=550?"M":"L";
        if(IsGallery&&!closed){BuildHeader();BuildRows(false);RestoreGalleryAnchor(activeZoomAnchor);Notify("Could not save Gallery zoom.");}
    }
    private void StopGalleryZoom(bool keepRequested)
    {
        zoomFrame.Stop();zoomSettle.Stop();
        if(keepRequested)ApplyGalleryZoom();
        else if(galleryZoomPending&&requestedGalleryWidth is int last)
        {
            // Navigation can end the gesture before its settlement tick.
            customGalleryWidth=last;size=last<=300?"S":last<=550?"M":"L";
        }
        CommitGalleryZoom();
        requestedGalleryWidth=null;galleryZoomPending=false;activeZoomAnchor=null;
        StopGalleryScroll(true);
        galleryAnchorGeneration++;
    }
}
