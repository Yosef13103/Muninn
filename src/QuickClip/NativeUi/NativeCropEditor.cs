using System;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Input;
using System.Windows.Media;
using QuickClip.Media;

namespace QuickClip.NativeUi;

internal enum CropPart { Move, NW, NE, SW, SE }

internal static class NativeCropMath
{
    internal static bool Valid(EditCrop c,int width,int height) =>
        c.X>=0 && c.Y>=0 && c.W>=2 && c.H>=2 &&
        ((c.X|c.Y|c.W|c.H)&1)==0 &&
        (long)c.X+c.W<=width && (long)c.Y+c.H<=height;

    internal static Rect Fit(Size area,int width,int height)
    {
        if(width<2||height<2||!double.IsFinite(area.Width)||!double.IsFinite(area.Height)||
            area.Width<=0||area.Height<=0)return Rect.Empty;
        double scale=Math.Min(area.Width/width,area.Height/height);
        double w=width*scale,h=height*scale;
        return new Rect((area.Width-w)/2,(area.Height-h)/2,w,h);
    }

    // Match Math.round(n/2)*2 in the existing React crop contract, including negative ties.
    private static long Even(double n) => (long)(Math.Floor(Math.Clamp(n,-2d*int.MaxValue,2d*int.MaxValue)/2+.5)*2);

    internal static EditCrop Drag(EditCrop c,CropPart part,double dx,double dy,int width,int height)
    {
        if(!Valid(c,width,height))throw new ArgumentException("Invalid source crop",nameof(c));
        if(!double.IsFinite(dx)||!double.IsFinite(dy))return c;
        long w=width-width%2,h=height-height%2, x=c.X,y=c.Y,r=x+c.W,b=y+c.H;
        long a=Even(dx),d=Even(dy);
        if(part==CropPart.Move)return c with{X=(int)Math.Clamp(x+a,0,w-c.W),Y=(int)Math.Clamp(y+d,0,h-c.H)};
        if(part is not (CropPart.NW or CropPart.NE or CropPart.SW or CropPart.SE))throw new ArgumentOutOfRangeException(nameof(part));
        if(part is CropPart.NW or CropPart.SW)x=Math.Clamp(x+a,0,r-2);
        else r=Math.Clamp(r+a,x+2,w);
        if(part is CropPart.NW or CropPart.NE)y=Math.Clamp(y+d,0,b-2);
        else b=Math.Clamp(b+d,y+2,h);
        return new((int)x,(int)y,(int)(r-x),(int)(b-y));
    }
}

/// <summary>Native thumbnail crop interaction. Host supplies authoritative crop and source;
/// commits once per gesture through Changed. No HWND overlay or independent draft persistence.</summary>
internal sealed class NativeCropEditor : FrameworkElement
{
    private const double HandleRadius=4.5,HitRadius=10;
    private int sourceWidth,sourceHeight;
    private EditCrop? crop,draft,original;
    private ImageSource? thumbnail;
    private Rect dragImage;
    private Point dragStart;
    private CropPart part;
    private static readonly Brush Shade=Frozen(Color.FromArgb(155,0,0,0));
    private static readonly Brush Back=Frozen(Color.FromRgb(16,16,20));
    private static Brush Frozen(Color c){var b=new SolidColorBrush(c);b.Freeze();return b;}
    private Brush Theme(string key,Brush fallback)=>TryFindResource(key) as Brush??fallback;
    internal event Action<EditCrop>? Changed;
    internal EditCrop? DisplayCrop=>draft??crop;
    internal bool IsDragging=>original!=null;

    internal NativeCropEditor()
    {
        Focusable=true;ClipToBounds=true;MinHeight=90;
        AutomationProperties.SetAutomationId(this,"NativeCropEditor");
        AutomationProperties.SetName(this,"Crop preview. Arrow keys move crop; Shift arrows resize lower right corner; Ctrl increases step; Escape cancels.");
        IsEnabledChanged+=(_,_)=>{if(!IsEnabled)CancelGesture();InvalidateVisual();};
        SizeChanged+=(_,_)=>{if(IsDragging)CancelGesture();};
    }

    internal void SetSource(int width,int height,EditCrop? value,ImageSource? image)
    {
        if(width<2||height<2||value!=null&&!NativeCropMath.Valid(value,width,height))
            throw new ArgumentException("Invalid crop source");
        if(width!=sourceWidth||height!=sourceHeight||value!=crop)CancelGesture();
        sourceWidth=width;sourceHeight=height;crop=value;thumbnail=image;InvalidateVisual();
    }

    protected override Size MeasureOverride(Size available)
    {
        if(sourceWidth<2||sourceHeight<2)return new Size(0,90);
        double w=Math.Min(double.IsFinite(available.Width)?available.Width:280,280);
        double h=Math.Min(double.IsFinite(available.Height)?available.Height:160,160);
        var fit=NativeCropMath.Fit(new Size(Math.Max(0,w),Math.Max(0,h)),sourceWidth,sourceHeight);
        return fit.IsEmpty?new Size(0,0):fit.Size;
    }

    private Rect ImageRect=>NativeCropMath.Fit(RenderSize,sourceWidth,sourceHeight);
    private Rect CropRect(EditCrop c,Rect img)=>new(img.X+c.X*img.Width/sourceWidth,img.Y+c.Y*img.Height/sourceHeight,c.W*img.Width/sourceWidth,c.H*img.Height/sourceHeight);
    private static Point Corner(Rect r,CropPart p)=>p switch{
        CropPart.NW=>r.TopLeft,CropPart.NE=>r.TopRight,CropPart.SW=>r.BottomLeft,CropPart.SE=>r.BottomRight,_=>r.Location};
    private static readonly CropPart[] Corners=[CropPart.NW,CropPart.NE,CropPart.SW,CropPart.SE];

    protected override void OnRender(DrawingContext dc)
    {
        base.OnRender(dc);
        var img=ImageRect;if(img.IsEmpty)return;
        dc.DrawRectangle(Back,null,img);
        if(thumbnail!=null)dc.DrawImage(thumbnail,img);
        if(DisplayCrop is not {} c)return;
        var r=CropRect(c,img);
        var shade=new GeometryGroup{FillRule=FillRule.EvenOdd};
        shade.Children.Add(new RectangleGeometry(img));shade.Children.Add(new RectangleGeometry(r));
        dc.DrawGeometry(Shade,null,shade);
        Brush accent=Theme("AccentFg",Brushes.MediumPurple);
        dc.DrawRectangle(null,new Pen(accent,2),r);
        if(IsEnabled)foreach(var p in Corners)
        {
            var point=Corner(r,p);
            // Keep handles visible when crop edge equals source edge.
            point.X=Math.Clamp(point.X,img.Left+Math.Min(HandleRadius,img.Width/2),img.Right-Math.Min(HandleRadius,img.Width/2));
            point.Y=Math.Clamp(point.Y,img.Top+Math.Min(HandleRadius,img.Height/2),img.Bottom-Math.Min(HandleRadius,img.Height/2));
            dc.DrawRoundedRectangle(Brushes.White,new Pen(accent,1),new Rect(point.X-HandleRadius,point.Y-HandleRadius,HandleRadius*2,HandleRadius*2),2,2);
        }
        if(IsKeyboardFocused)dc.DrawRectangle(null,new Pen(accent,1){DashStyle=DashStyles.Dot},new Rect(0,0,ActualWidth,ActualHeight));
    }

    internal CropPart? Hit(Point point)
    {
        var img=ImageRect;if(!IsEnabled||img.IsEmpty||DisplayCrop is not {} c)return null;
        var r=CropRect(c,img);double best=double.PositiveInfinity;CropPart? hit=null;
        foreach(var p in Corners)
        {
            var corner=Corner(r,p);double d=(point-corner).Length;
            if(d<=HitRadius&&d<best){best=d;hit=p;}
        }
        return hit??(r.Contains(point)?CropPart.Move:null);
    }

    internal bool BeginGesture(Point point,CropPart target)
    {
        if(!IsEnabled||crop is not {} c||IsDragging||ImageRect.IsEmpty)return false;
        original=c;draft=c;dragStart=point;dragImage=ImageRect;part=target;return true;
    }

    internal void UpdateGesture(Point point)
    {
        if(original is not {} c)return;
        var delta=point-dragStart;
        draft=NativeCropMath.Drag(c,part,delta.X/dragImage.Width*sourceWidth,delta.Y/dragImage.Height*sourceHeight,sourceWidth,sourceHeight);
        InvalidateVisual();
    }

    internal void FlushGesture()
    {
        if(original is not {} before)return;
        var result=draft??before;original=null;draft=null;
        if(IsMouseCaptured)ReleaseMouseCapture();
        if(result!=before){crop=result;Changed?.Invoke(result);}
        InvalidateVisual();
    }

    internal void CancelGesture()
    {
        original=null;draft=null;
        if(IsMouseCaptured)ReleaseMouseCapture();
        InvalidateVisual();
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonDown(e);
        var pt=e.GetPosition(this);
        if(Hit(pt) is not {} target||!BeginGesture(pt,target))return;
        Focus();
        if(!CaptureMouse()){CancelGesture();return;}
        e.Handled=true;
    }
    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if(IsDragging&&IsMouseCaptured){UpdateGesture(e.GetPosition(this));e.Handled=true;return;}
        Cursor=Hit(e.GetPosition(this)) switch{
            CropPart.NW or CropPart.SE=>Cursors.SizeNWSE,
            CropPart.NE or CropPart.SW=>Cursors.SizeNESW,
            CropPart.Move=>Cursors.SizeAll,_=>Cursors.Arrow};
    }
    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonUp(e);if(!IsDragging)return;
        UpdateGesture(e.GetPosition(this));FlushGesture();e.Handled=true;
    }
    protected override void OnLostMouseCapture(MouseEventArgs e)
    {base.OnLostMouseCapture(e);if(IsDragging)CancelGesture();}
    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if(e.Key==Key.Escape&&IsDragging){CancelGesture();e.Handled=true;return;}
        if(!IsEnabled||crop is not {} c||IsDragging)return;
        int step=Keyboard.Modifiers.HasFlag(ModifierKeys.Control)?10:2;
        double dx=0,dy=0;
        switch(e.Key){case Key.Left:dx=-step;break;case Key.Right:dx=step;break;case Key.Up:dy=-step;break;case Key.Down:dy=step;break;default:return;}
        var next=NativeCropMath.Drag(c,Keyboard.Modifiers.HasFlag(ModifierKeys.Shift)?CropPart.SE:CropPart.Move,dx,dy,sourceWidth,sourceHeight);
        if(next!=c){crop=next;Changed?.Invoke(next);InvalidateVisual();}
        e.Handled=true;
    }
    protected override AutomationPeer OnCreateAutomationPeer()=>new CropPeer(this);
    private sealed class CropPeer(NativeCropEditor owner):FrameworkElementAutomationPeer(owner)
    {
        protected override string GetClassNameCore()=>nameof(NativeCropEditor);
        protected override AutomationControlType GetAutomationControlTypeCore()=>AutomationControlType.Custom;
    }
}
