using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using QuickClip.Media;

namespace QuickClip.NativeUi;

public partial class NativeWindow
{
    private bool fileDropActive;
    private bool GalleryDragAllowed()=>!closed&&!closingPending&&IsGallery&&libraryReady&&!loading&&!transition&&
        !libraryMutation&&!session.MutationActive&&modalDepth==0&&!NativePreviewGate.Protected;

    private void AttachGalleryDrag(Button poster,string id)
    {
        AttachFileDropGesture(poster,GalleryDragAllowed,ct=>{
            string[] ids=selection.Contains(id)?selection.ToArray():[id];
            return session.OpenGalleryDragAsync(ids,ct);
        });
    }

    private void AttachPreparedDrag(Button grip,Guid id,Func<bool> allowed)=>
        AttachFileDropGesture(grip,allowed,ct=>Task.FromResult(NativeLibrarySession.OpenPreparedDrag(id,ct)));

    internal static bool FileDropThreshold(Point start,Point current,double horizontal,double vertical)=>
        Math.Abs(current.X-start.X)>=horizontal||Math.Abs(current.Y-start.Y)>=vertical;

    private void AttachFileDropGesture(Button button,Func<bool> allowed,Func<CancellationToken,Task<NativeFileDropLease>> prepare)
    {
        Point? start=null;
        CancellationTokenSource? pending=null;
        bool consumed=false;
        void Cancel(){start=null;pending?.Cancel();}
        button.PreviewMouseLeftButtonDown+=(_,e)=>{
            Cancel();consumed=false;
            if(!fileDropActive&&allowed()&&e.ClickCount==1)start=e.GetPosition(this);
        };
        button.PreviewMouseLeftButtonUp+=(_,e)=>{
            Cancel();
            if(consumed){e.Handled=true;button.ReleaseMouseCapture();consumed=false;}
        };
        button.LostMouseCapture+=(_,_)=>Cancel();
        button.Unloaded+=(_,_)=>Cancel();
        button.PreviewMouseMove+=async(_,e)=>{
            if(start is not {} origin||pending!=null||fileDropActive||!allowed()||e.LeftButton!=MouseButtonState.Pressed||
                !FileDropThreshold(origin,e.GetPosition(this),SystemParameters.MinimumHorizontalDragDistance,SystemParameters.MinimumVerticalDragDistance))return;
            start=null;consumed=true;e.Handled=true;fileDropActive=true;
            using var work=CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
            pending=work;
            try
            {
                await DrainGalleryHoverAsync();
                work.Token.ThrowIfCancellationRequested();
                using var offer=await prepare(work.Token);
                // No late drag after release, capture loss, navigation or recycled card.
                if(!allowed()||!button.IsLoaded||Mouse.LeftButton!=MouseButtonState.Pressed||
                    !ReferenceEquals(Mouse.Captured,button)||work.IsCancellationRequested)return;
                pending=null;button.ReleaseMouseCapture();
                QueryContinueDragEventHandler cancelDrag=(_,args)=>{
                    if(work.IsCancellationRequested||!allowed()){args.Action=DragAction.Cancel;args.Handled=true;}
                };
                button.QueryContinueDrag+=cancelDrag;
                try{offer.Offer((data,effects)=>DragDrop.DoDragDrop(button,data,effects),work.Token);}
                finally{button.QueryContinueDrag-=cancelDrag;}
            }
            catch(OperationCanceledException){}
            catch(Exception ex)
            {
                Log.Failure(DiagnosticCategory.Library,"External drag-out unavailable",ex);
                if(!closed&&!work.IsCancellationRequested)Notify(ex is ExportException?ex.Message:"Drag unavailable. Refresh Clips or prepare a new video.");
            }
            finally
            {
                if(ReferenceEquals(pending,work))pending=null;
                fileDropActive=false;
            }
        };
    }

    private async Task PrepareGalleryDragAsync(string id)
    {
        if(!GalleryDragAllowed())return;
        try
        {
            await session.PrepareDragVideoAsync(id,lifetime.Token);
            if(!closed)Notify("Playable video queued. When ready, drag the video from Jobs.");
        }
        catch(OperationCanceledException){}
        catch(Exception ex)
        {
            Log.Failure(DiagnosticCategory.Library,"Drag video preparation unavailable",ex);
            if(!closed)Notify(ex is ExportException?ex.Message:"Could not prepare the selected recording.");
        }
    }
}
