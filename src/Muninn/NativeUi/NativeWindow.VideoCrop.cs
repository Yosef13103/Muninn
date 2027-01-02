using Muninn.Controls;
using Muninn.Media;
using Muninn.Web;

namespace Muninn.NativeUi;

public partial class NativeWindow
{
    // Same source-coordinate controller and mpv ASS overlay as original Muninn.
    // Overlay mode reveals the source; preview audio and playback scope remain independent.
    private CropController? videoCrop;
    private NativeVideoGeometry? videoCropGeometry;
    private Guid videoCropPart;
    private EditCrop? videoCropCommitted;
    private bool videoCropLocked;
    private bool videoCropOverlayShown;

    private void StartVideoCrop()
    {
        if(videoCrop!=null){FinishVideoCrop();return;}
        if(!Ready||player==null||edit==null||info==null||mode=="Watch"||transition||fullscreen!=null)return;
        videoCrop=new CropController(2);
        videoCrop.Reset(info.Width,info.Height);
        videoCrop.SetEnabled(true);
        videoCropPart=Guid.Empty;videoCropLocked=false;videoCropGeometry=null;
        videoCrop.Changed+=DrawVideoCrop;
        SyncVideoCrop();
        watch?.SetVideoCropMode(true);
        ApplyEditPreview();
        watch?.VideoSlot.Focus();
        RefreshVideoCropGeometry();
    }

    private void SyncVideoCrop()
    {
        if(videoCrop is not {} c||edit==null||info==null)return;
        var part=edit.Parts.Selected;
        if(videoCropPart==part.Id&&videoCropCommitted==part.Crop)return;
        surface?.CancelCropInput();c.CancelDrag();
        videoCropPart=part.Id;videoCropCommitted=part.Crop;
        var crop=part.Crop;
        c.SetRect(crop?.X??0,crop?.Y??0,crop?.W??info.Width,crop?.H??info.Height);
        c.SetAspectLock(videoCropLocked?c.Rect.Width/c.Rect.Height:null);
    }

    private void ToggleVideoCropLock()
    {
        if(videoCrop is not {} c)return;
        surface?.CancelCropInput();c.CancelDrag();
        videoCropLocked=!videoCropLocked;
        c.SetAspectLock(videoCropLocked?c.Rect.Width/c.Rect.Height:null);
        watch?.SetVideoCropMode(true,videoCropLocked);
    }

    private void RefreshVideoCropGeometry()
    {
        if(videoCrop is not {} c||player==null||activeClip==null||info==null)return;
        var next=player.CropGeometry(activeClip.Id,info.Width,info.Height);
        if(next==videoCropGeometry)return;
        if(c.Dragging){surface?.CancelCropInput();c.CancelDrag();}
        videoCropGeometry=next;
        if(next is {} g)
        {
            c.SetOsd(g.W,g.H,g.Left,g.Top,g.Right,g.Bottom);
            DrawVideoCrop();
        }
        else if(videoCropOverlayShown){player.SetCropOverlay(null);videoCropOverlayShown=false;}
    }

    private void DrawVideoCrop()
    {
        if(videoCropGeometry!=null&&videoCrop?.BuildOverlay() is {} overlay&&player!=null)
            videoCropOverlayShown=player.SetCropOverlay(overlay);
    }

    private bool BeginVideoCropDrag(int x,int y)
    {
        RefreshVideoCropGeometry();
        if(videoCrop is not {} c||videoCropGeometry is not {} g||!videoCropOverlayShown)return false;
        var pt=g.Map(x,y);if(!c.HitsVideo(pt.X,pt.Y))return false;
        c.MouseDown(pt.X,pt.Y);return c.Dragging;
    }

    private void MoveVideoCropDrag(int x,int y)
    {
        if(videoCrop is not {Dragging:true} c||videoCropGeometry is not {} g)return;
        var pt=g.Map(x,y);
        c.MouseMove(pt.X,pt.Y,(System.Windows.Input.Keyboard.Modifiers&(System.Windows.Input.ModifierKeys.Shift|System.Windows.Input.ModifierKeys.Control))!=0);
    }

    private void EndVideoCropDrag(bool commit)
    {
        if(videoCrop is not {Dragging:true} c)return;
        if(!commit||edit==null||edit.Parts.SelectedId!=videoCropPart){c.CancelDrag();return;}
        bool changed=c.DragChanged;c.MouseUp();if(!changed)return;
        var crop=c.ExportRect() is {} r?new EditCrop(r.X,r.Y,r.W,r.H):null;
        edit.SetCrop(crop);videoCropPart=Guid.Empty;SyncVideoCrop();
    }

    private int? VideoCropCursor(int x,int y)
    {
        if(videoCrop is not {} c||videoCropGeometry is not {} g)return null;
        var pt=g.Map(x,y);return c.HitsVideo(pt.X,pt.Y)?c.CursorAt(pt.X,pt.Y):null;
    }

    private void FinishVideoCrop(bool restorePreview=true)
    {
        if(videoCrop is not {} c)return;
        surface?.CancelCropInput();c.CancelDrag();c.Changed-=DrawVideoCrop;
        videoCrop=null;videoCropGeometry=null;videoCropPart=Guid.Empty;videoCropCommitted=null;
        if(videoCropOverlayShown)player?.SetCropOverlay(null);
        videoCropOverlayShown=false;watch?.SetVideoCropMode(false);
        if(restorePreview)ApplyEditPreview();
    }
}
