using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace QuickClip.NativeUi;

/// <summary>
/// Workspace selector (.seg.ws) that lives for the whole clip session: the active background is one indicator
/// that slides between Watch, Quick edit and Advanced (interruptible, reduced-motion aware) instead of each
/// button repainting. Buttons stay invokable commands (UIA InvokePattern) with stable Mode* automation ids.
/// </summary>
internal sealed class ModeSelector : Border
{
    internal const double SlideMs=200;
    private readonly Grid grid=new();
    private readonly Border indicator=new(){HorizontalAlignment=HorizontalAlignment.Left,VerticalAlignment=VerticalAlignment.Stretch,CornerRadius=new CornerRadius(6),Margin=new Thickness(1),IsHitTestVisible=false};
    private readonly TranslateTransform shift=new();
    private readonly StackPanel strip=new(){Orientation=Orientation.Horizontal};
    private readonly Dictionary<string,(Button Button,TextBlock Label)> items=new();
    private string? selected;
    private (double X,double Width)? target;
    internal event Action<string>? Requested;
    internal ModeSelector()
    {
        SetResourceReference(StyleProperty,"EdSegHost");
        indicator.SetResourceReference(Border.BackgroundProperty,"Raised2");indicator.RenderTransform=shift;indicator.Width=0;
        grid.Children.Add(indicator);grid.Children.Add(strip);Child=grid;
        AutomationProperties.SetName(this,"Workspace");
        Loaded+=(_,_)=>Place(false);
        foreach(var (mode,label,icon,tip) in new[]{("Watch","Watch","play","Watch"),("Quick Edit","Quick edit","scissors","Trim, crop, levels"),("Advanced","Advanced","sliders","Timeline, parts, stems, export")})
        {
            var b=new Button{ToolTip=tip,MinWidth=0};b.SetResourceReference(StyleProperty,"EdSegCommandFlat");
            var p=new StackPanel{Orientation=Orientation.Horizontal};p.Children.Add(NativeEditView.Ink(new VIcon(icon,14)));
            var text=new TextBlock{Text=label,Margin=new Thickness(6,0,0,0),VerticalAlignment=VerticalAlignment.Center};p.Children.Add(text);
            b.Content=p;AutomationProperties.SetAutomationId(b,"Mode"+mode.Replace(" ",""));AutomationProperties.SetName(b,label);
            string m=mode;b.Click+=(_,_)=>Requested?.Invoke(m);b.SizeChanged+=(_,_)=>Place(false);
            items[mode]=(b,text);strip.Children.Add(b);
        }
    }
    internal void SetCompact(bool compact)
    {
        foreach(var (_,(_,label)) in items)label.Visibility=compact?Visibility.Collapsed:Visibility.Visible;
    }
    internal void Select(string mode,bool animate)
    {
        bool changed=selected!=mode;selected=mode;
        foreach(var (m,(b,_)) in items)
        {
            b.Tag=m==mode?"on":null;
            AutomationProperties.SetItemStatus(b,m==mode?"Current workspace":"");
        }
        Place(animate&&changed);
    }
    private void Place(bool animate)
    {
        if(selected==null||!items.TryGetValue(selected,out var item))return;
        var b=item.Button;
        if(b.ActualWidth<=0||!b.IsLoaded)return;
        double x=b.TranslatePoint(new Point(0,0),grid).X-indicator.Margin.Left,width=b.ActualWidth;
        bool reduced=LayoutMotion.ReducedMotion;
        if(target is {} prior&&Math.Abs(prior.X-x)<.1&&Math.Abs(prior.Width-width)<.1&&!reduced)return;
        bool hadTarget=target.HasValue;target=(x,width);
        double fromX=shift.X,fromWidth=indicator.Width;
        shift.BeginAnimation(TranslateTransform.XProperty,null);shift.X=x;
        indicator.BeginAnimation(WidthProperty,null);indicator.Width=width;
        if(animate&&hadTarget&&!reduced)
        {
            var ease=new CubicEase{EasingMode=EasingMode.EaseOut};var span=TimeSpan.FromMilliseconds(SlideMs);
            shift.BeginAnimation(TranslateTransform.XProperty,new DoubleAnimation(fromX,x,span){EasingFunction=ease,FillBehavior=FillBehavior.Stop});
            indicator.BeginAnimation(WidthProperty,new DoubleAnimation(fromWidth,width,span){EasingFunction=ease,FillBehavior=FillBehavior.Stop});
        }
    }
}
