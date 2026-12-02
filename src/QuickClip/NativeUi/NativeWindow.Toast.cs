using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;

namespace QuickClip.NativeUi;

public partial class NativeWindow
{
    private Popup? mediaToast;
    private TextBlock? mediaToastText;
    // The native decoder owns an HWND. A regular WPF overlay cannot draw
    // above it; use a separate non-focusable popup for informational media
    // notifications. Modal dialogs still invalidate the video independently.
    private void Notify(string text)
    {
        if(closed||modalDepth>0)return;
        toastTimer.Stop();
        if(watch!=null&&page is "Player" or "Editor")
        {
            if(WindowState==WindowState.Minimized){HideToast();return;}
            if(TryShowInWindowMediaToast(text))
            {
                if(mediaToast!=null)mediaToast.IsOpen=false;
                toastTimer.Start();return;
            }
            if(!IsActive){HideToast();return;}
            Toast.Visibility=Visibility.Collapsed;
            if(mediaToast==null)
            {
                mediaToastText=T("",13,"Fg1");mediaToastText.TextWrapping=TextWrapping.Wrap;
                mediaToastText.TextTrimming=TextTrimming.None;mediaToastText.MaxWidth=360;
                AutomationProperties.SetLiveSetting(mediaToastText,AutomationLiveSetting.Polite);
                var border=Surface("Raised2",10);border.Padding=new Thickness(12);
                border.BorderThickness=new Thickness(1);Res(border,Border.BorderBrushProperty,"Line2");
                border.Child=mediaToastText;border.Focusable=false;border.IsHitTestVisible=false;
                mediaToast=new Popup{PlacementTarget=Root,Placement=PlacementMode.Custom,
                    AllowsTransparency=true,StaysOpen=true,Focusable=false,IsHitTestVisible=false,Child=border};
                mediaToast.Opened+=(_,_)=>MakeToastInputTransparent(border);
                LocationChanged+=(_,_)=>HideToast();
                SizeChanged+=(_,e)=>{if(ReferenceEquals(e.Source,this))HideToast();};
                StateChanged+=(_,_)=>HideToast();
                mediaToast.CustomPopupPlacementCallback=(popup,target,_)=>[
                    new CustomPopupPlacement(new Point(Math.Max(0,(target.Width-popup.Width)/2),
                        Math.Max(0,target.Height-popup.Height-22)),PopupPrimaryAxis.None)];
            }
            mediaToastText!.Text=text;if(!mediaToast.IsOpen)mediaToast.IsOpen=true;
        }
        else{if(mediaToast!=null)mediaToast.IsOpen=false;ToastText.Text=text;Toast.Visibility=Visibility.Visible;}
        toastTimer.Start();
    }
    // Prefer a regular in-window notification when its measured bounds do not
    // intersect the native video slot. It does not change any media row/column size.
    private bool TryShowInWindowMediaToast(string text)
    {
        if(watch?.VideoSlot is not {IsVisible:true} slot||Workspace.ActualWidth<=0||Workspace.ActualHeight<=0)return false;
        ToastText.Text=text;Toast.Visibility=Visibility.Visible;
        try
        {
            Toast.Measure(new Size(Workspace.ActualWidth,Workspace.ActualHeight));
            var m=Toast.Margin;var size=Toast.DesiredSize;
            var bounds=new Rect((Workspace.ActualWidth-size.Width)/2+m.Left,Workspace.ActualHeight-size.Height+m.Top,
                Math.Max(0,size.Width-m.Left-m.Right),Math.Max(0,size.Height-m.Top-m.Bottom));
            var video=slot.TransformToAncestor(Workspace).TransformBounds(new Rect(0,0,slot.ActualWidth,slot.ActualHeight));
            if(bounds.Width>0&&bounds.Height>0&&bounds.Top>=0&&!video.IntersectsWith(bounds))return true;
        }
        catch(InvalidOperationException){}
        Toast.Visibility=Visibility.Collapsed;return false;
    }
    // Modify only the owned popup HWND, never the decoder/parent or foreground window.
    private static void MakeToastInputTransparent(Visual child)
    {
        if(PresentationSource.FromVisual(child) is not HwndSource source||source.Handle==IntPtr.Zero)return;
        const int exStyle=-20,noActivate=0x08000000,transparent=0x20;
        int old=GetToastWindowLong(source.Handle,exStyle);
        SetToastWindowLong(source.Handle,exStyle,old|noActivate|transparent);
    }
    [DllImport("user32.dll",EntryPoint="GetWindowLongW")]private static extern int GetToastWindowLong(IntPtr hwnd,int index);
    [DllImport("user32.dll",EntryPoint="SetWindowLongW")]private static extern int SetToastWindowLong(IntPtr hwnd,int index,int style);
    private void HideToast()
    {
        toastTimer.Stop();Toast.Visibility=Visibility.Collapsed;
        if(mediaToast!=null)mediaToast.IsOpen=false;
    }
}
