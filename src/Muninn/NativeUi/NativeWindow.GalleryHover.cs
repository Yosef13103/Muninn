using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using Muninn.Web;

namespace Muninn.NativeUi;

public partial class NativeWindow
{
    private sealed class HoverRequest(Rectangle target,string id,FrameworkElement hitRegion,bool qualification)
    {
        internal readonly Rectangle Target=target;
        internal readonly string Id=id;
        internal readonly FrameworkElement HitRegion=hitRegion;
        internal readonly bool Qualification=qualification;
        internal int Frames;
        internal System.Collections.Concurrent.ConcurrentQueue<double>? QualificationPositions=qualification?new():null;
    }
    private GalleryHoverLifetime<HoverRequest>? hoverLifetime;
    private HoverRequest? galleryHover=>hoverLifetime?.Current;
    private Task hoverDrain=>hoverLifetime?.Drain??Task.CompletedTask;
    private long galleryHoverSuppressedUntil;
    // The one decoder currently reading a clip, including one already told to stop.
    private (string Path,Task Finished)? hoverReading;
    private void AttachGalleryHover(FrameworkElement card,Grid poster,ClipDto clip)
    {
        if(clip.ThumbnailUrl==null)return;
        AttachGalleryPosterRetention(poster,clip);
        var layer=new Rectangle{RadiusX=10,RadiusY=10,IsHitTestVisible=false,Opacity=0};
        Auto(layer,"HoverVideo"+clip.Id,"Muted clip preview");
        poster.Children.Add(layer); // above poster button, BELOW ring/badges/tools
        card.MouseEnter+=(_,_)=>StartGalleryHover(layer,clip.Id,card,false);
        card.MouseLeave+=(_,_)=>{if(galleryHover?.Target==layer)StopGalleryHover();};
        layer.Unloaded+=(_,_)=>{if(galleryHover?.Target==layer)StopGalleryHover();};
    }
    private bool HoverAllowed(FrameworkElement hitRegion,bool qualification)
        =>!closed&&!closingPending&&IsGallery&&libraryReady&&!loading&&!transition&&!libraryMutation&&!session.MutationActive&&
          !selectMode&&selection.Count==0&&modalDepth==0&&activeGalleryMenu==null&&animatedGalleryScroll==null&&!galleryZoomPending&&
          hitRegion.IsVisible&&hitRegion.IsLoaded&&(qualification||IsActive&&hitRegion.IsMouseOver&&Environment.TickCount64>=galleryHoverSuppressedUntil);
    private void StartGalleryHover(Rectangle target,string id,FrameworkElement hitRegion,bool qualification)
    {
        if(galleryHover?.Target==target||!HoverAllowed(hitRegion,qualification))return;
        hoverLifetime??=new(Dispatcher,lifetime.Token,RenderGalleryHoverAsync,
            request=>{request.Target.Opacity=0;request.Target.Fill=null;},
            ex=>Log.Failure(DiagnosticCategory.Library,"Gallery hover unavailable",ex));
        hoverLifetime.Start(new(target,id,hitRegion,qualification));
    }
    private async Task RenderGalleryHoverAsync(HoverRequest request,CancellationToken token)
    {
        if(!ReferenceEquals(galleryHover,request)||!HoverAllowed(request.HitRegion,request.Qualification))return;
        // A preview would hold a file that is about to be replaced.
        var file=HoverFile(request.Id);
        if(file!=null&&Muninn.Media.ClipProcessing.IsClaimed(file))return;
        var finished=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        if(file!=null)hoverReading=(file,finished.Task);
        try
        {
        await session.RunHoverAsync(request.Id,frame=>{
            // At most one publication queued. Wait only on worker,
            // never on UI. Cancellation unblocks a pending dispatch.
            Dispatcher.InvokeAsync(()=>{
                if(!ReferenceEquals(galleryHover,request))return;
                if(!HoverAllowed(request.HitRegion,request.Qualification)){StopGalleryHover();return;}
                // Keep just one brush for this request; the frozen frame is replaced.
                if(request.Target.Fill is ImageBrush brush)brush.ImageSource=frame;
                else request.Target.Fill=new ImageBrush(frame){Stretch=Stretch.UniformToFill};
                request.Target.Opacity=1;request.Frames++;
            },DispatcherPriority.Background,token).Task.GetAwaiter().GetResult();
        },token,request.QualificationPositions is {} samples?pos=>{if(samples.Count<1024)samples.Enqueue(pos);}:null);
        }
        finally{finished.SetResult();}
    }
    private string? HoverFile(string id)=>
        session.Library.Registry.TryGetBinding(id,out _,out var binding)&&binding is Muninn.Media.MediaSource media?media.Path:null;
    // A preview already playing on the clip's card holds its file like a viewer does.
    private async Task ReleaseHoverForProcessingAsync(string path)
    {
        if(galleryHover is {} request&&string.Equals(HoverFile(request.Id),path,StringComparison.OrdinalIgnoreCase))StopGalleryHover();
        if(hoverReading is {} reading&&string.Equals(reading.Path,path,StringComparison.OrdinalIgnoreCase))await reading.Finished;
    }
    // Clicking the favorite star is a metadata-only operation. Do not
    // retire the decoder underneath the pointer for that one card action.
    private bool IsCurrentHoverFavorite(DependencyObject? source,System.Windows.Input.MouseButton button)
        =>button==System.Windows.Input.MouseButton.Left&&galleryHover is {} request&&
          Ancestor<Button>(source) is {} action&&request.HitRegion.IsAncestorOf(action)&&
          System.Windows.Automation.AutomationProperties.GetAutomationId(action)=="Favorite"+request.Id;
    private void StopGalleryHover()=>hoverLifetime?.Stop();
    private void SuppressGalleryHover()
    {
        galleryHoverSuppressedUntil=Environment.TickCount64+300;StopGalleryHover();
    }
    private async Task DrainGalleryHoverAsync(){StopGalleryHover();await hoverDrain;}
}
