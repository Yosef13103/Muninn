using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace QuickClip.NativeUi;

// One lightweight, non-interactive adornment per target. Animation clocks are
// owned by the ring, never by a timer or per-frame LayoutUpdated handler.
internal sealed class NativeSetupRipple
{
    private readonly Dictionary<FrameworkElement,Target> targets=new();
    internal int TargetCount=>targets.Count;
    internal void SetTargets(IEnumerable<FrameworkElement> next)
    {
        var wanted=next.ToHashSet();
        foreach(var key in targets.Keys.Where(k=>!wanted.Contains(k)).ToArray())
        {targets[key].Dispose();targets.Remove(key);}
        foreach(var key in wanted)
            if(!targets.ContainsKey(key))targets.Add(key,new Target(key));
            else targets[key].Refresh();
    }
    internal void Clear()=>SetTargets(Array.Empty<FrameworkElement>());

    internal static bool Animate(bool loaded,bool visible,bool enabled,bool focused,bool reduced)=>
        loaded&&visible&&enabled&&!focused&&!reduced;

    private sealed class Target:IDisposable
    {
        private readonly FrameworkElement element;
        private AdornerLayer? layer;
        private Ring? ring;
        private bool listening;
        internal Target(FrameworkElement element)
        {
            this.element=element;
            element.Loaded+=Loaded;element.Unloaded+=Unloaded;
            element.IsVisibleChanged+=Changed;element.IsEnabledChanged+=Changed;element.IsKeyboardFocusWithinChanged+=Changed;
            Refresh();
        }
        private void Loaded(object sender,RoutedEventArgs e)=>Refresh();
        private void Unloaded(object sender,RoutedEventArgs e)=>Remove();
        private void Changed(object sender,DependencyPropertyChangedEventArgs e)=>Refresh();
        private void MotionChanged(object? sender,PropertyChangedEventArgs e)
        {
            if(e.PropertyName==nameof(SystemParameters.ClientAreaAnimation))Refresh();
        }
        internal void Refresh()
        {
            if(!element.IsLoaded||!element.IsVisible||!element.IsEnabled){Remove();return;}
            var next=AdornerLayer.GetAdornerLayer(element);
            if(next==null){Remove();return;}
            if(layer!=next||ring==null)
            {
                Remove();layer=next;ring=new Ring(element);layer.Add(ring);
            }
            if(!listening){SystemParameters.StaticPropertyChanged+=MotionChanged;listening=true;}
            ring.SetMotion(Animate(element.IsLoaded,element.IsVisible,element.IsEnabled,element.IsKeyboardFocusWithin,LayoutMotion.ReducedMotion));
        }
        private void Remove()
        {
            if(listening){SystemParameters.StaticPropertyChanged-=MotionChanged;listening=false;}
            if(ring!=null){ring.SetMotion(false);layer?.Remove(ring);}
            ring=null;layer=null;
        }
        public void Dispose()
        {
            Remove();
            element.Loaded-=Loaded;element.Unloaded-=Unloaded;
            element.IsVisibleChanged-=Changed;element.IsEnabledChanged-=Changed;element.IsKeyboardFocusWithinChanged-=Changed;
        }
    }

    internal sealed class Ring:Adorner
    {
        private readonly VisualCollection children;
        private readonly Border outline,pulse;
        private readonly ScaleTransform scale=new(1,1);
        internal bool Animating{get;private set;}
        internal Ring(FrameworkElement target):base(target)
        {
            outline=Make(.55);pulse=Make(0);
            pulse.RenderTransformOrigin=new Point(.5,.5);pulse.RenderTransform=scale;
            children=new VisualCollection(this){outline,pulse};
            IsHitTestVisible=false;Focusable=false;
        }
        private static Border Make(double opacity)
        {
            var border=new Border{CornerRadius=new CornerRadius(10),BorderThickness=new Thickness(1.5),Opacity=opacity,IsHitTestVisible=false};
            border.SetResourceReference(Border.BorderBrushProperty,"AccentFg");return border;
        }
        internal void SetMotion(bool animate)
        {
            if(animate==Animating)return;
            Animating=animate;
            if(!animate)
            {
                pulse.BeginAnimation(OpacityProperty,null);
                scale.BeginAnimation(ScaleTransform.ScaleXProperty,null);scale.BeginAnimation(ScaleTransform.ScaleYProperty,null);
                pulse.Opacity=0;scale.ScaleX=scale.ScaleY=1;return;
            }
            var fade=new DoubleAnimation(.35,0,TimeSpan.FromSeconds(2.2)){RepeatBehavior=RepeatBehavior.Forever};
            var spread=new DoubleAnimation(1,1.012,TimeSpan.FromSeconds(2.2)){RepeatBehavior=RepeatBehavior.Forever};
            pulse.BeginAnimation(OpacityProperty,fade);
            scale.BeginAnimation(ScaleTransform.ScaleXProperty,spread);scale.BeginAnimation(ScaleTransform.ScaleYProperty,spread);
        }
        protected override int VisualChildrenCount=>children?.Count??0;
        protected override Visual GetVisualChild(int index)=>children[index];
        protected override Size MeasureOverride(Size constraint)
        {
            var size=AdornedElement.RenderSize;outline.Measure(size);pulse.Measure(size);return size;
        }
        protected override Size ArrangeOverride(Size finalSize)
        {
            var rect=new Rect(new Point(),finalSize);outline.Arrange(rect);pulse.Arrange(rect);return finalSize;
        }
    }
}