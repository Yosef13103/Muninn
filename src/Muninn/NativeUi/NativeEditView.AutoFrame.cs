using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using Muninn.Media;

namespace Muninn.NativeUi;

internal sealed partial class NativeEditView
{
    internal event Action<bool>? AutoFrameRequested;
    internal event Action? FramingChanged;

    internal void FrameProgress(double value)
    {
        if (!cropSampling) return;
        string label = $"Cancel analysis · {value:P0}";
        aspectLabel.Text = label;
        if (automaticCrop?.Content is StackPanel panel)
            panel.Children.OfType<TextBlock>().Last().Text = label;
    }

    private void ShowFrameChoices()
    {
        if (cropSampling) { AutoFrameRequested?.Invoke(false); return; }
        var menu = new ContextMenu { PlacementTarget=automaticCrop, Placement=PlacementMode.Bottom };
        AddFrameChoices(menu.Items);
        automaticCrop!.ContextMenu = menu;
        menu.Closed += (_,_) => automaticCrop.ContextMenu = null;
        menu.IsOpen = true;
    }

    internal void SetFraming(PartFraming? framing, string? gesture = null)
    {
        FramingChanged?.Invoke();
        var parts = Parts with { Parts = Parts.Parts.Select(p => p.Id == Parts.SelectedId ?
            p with { Framing = framing } : p).ToArray() };
        Commit(parts.Project(selection),gesture);
        if (!previewEdits) SetPreview(true);
    }

    private void AddFrameChoices(ItemCollection items, ItemCollection? quickMenu = null)
    {
        var part = Parts.Selected;
        bool manual = part.Framing is { Dynamic:null };
        MenuItem Choice(string title, string detail, string id, Action? click = null)
        {
            var item = new MenuItem { Header=TallHeader(title,detail) };
            AutomationProperties.SetAutomationId(item,id);
            AutomationProperties.SetName(item,title);
            if (click != null) item.Click += (_,_) => { if (Parts.SelectedId == part.Id) click(); };
            if (quickMenu != null && id == "FrameCropBars") quickMenu.Insert(1,item);
            else items.Add(item);
            return item;
        }
        Choice(UiText.Get("fit.export"),part.Crop != null ? UiText.Get("fit.clear") :
            manual ? UiText.Get("fit.manual") : UiText.Get("fit.export.hint"),
            "FrameCropBars",()=>AutoFrameRequested?.Invoke(false)).IsEnabled = part.Crop == null && !manual;
        Choice("Dynamic Zoom",manual ? "Turn off Manual Zoom first" : "Fit scenes inside the crop · encodes video",
            "FrameDynamic",()=>AutoFrameRequested?.Invoke(true)).IsEnabled = !manual;
        var zoom = Choice("Manual Zoom","Inside the crop · replaces Dynamic Zoom","FrameManual");
        zoom.Items.Add(new MenuItem { Header=ManualControls(part), StaysOpenOnClick=true });
        Choice("Off · reset zoom","Keep this Part’s crop","FrameOff",()=>SetFraming(null)).IsEnabled = part.Framing != null;
        Choice(previewEdits ? "Before · show source" : "After · preview edits","Compare without changing the draft",
            "FrameCompare",()=>SetPreview(!previewEdits));
    }

    private FrameworkElement ManualControls(EditorPart part)
    {
        var current = part.Framing is { Dynamic:null } manual ? manual : new PartFraming(new(1));
        var panel = new StackPanel { Width=238, Margin=new Thickness(6) };
        var mode = new ComboBox { ItemsSource=new[]{"Whole Part","Start","End"}, SelectedIndex=current.End==null?0:1 };
        AutomationProperties.SetName(mode,"Zoom keyframe");
        panel.Children.Add(mode);
        bool updating = false;
        Slider Control(string name, double min, double max)
        {
            var label = Label(name,12,"Fg2");
            panel.Children.Add(label);
            var slider = new Slider { Minimum=min, Maximum=max, TickFrequency=.01, IsMoveToPointEnabled=true };
            AutomationProperties.SetName(slider,name);
            slider.ValueChanged += (_,_) => label.Text = $"{name}   {slider.Value:P0}";
            panel.Children.Add(slider);
            return slider;
        }
        var scale = Control("Zoom",1,3);
        var x = Control("Pan horizontal",-1,1);
        var y = Control("Pan vertical",-1,1);
        void Load(ZoomPoint point)
        {
            updating=true;
            scale.Value=point.Scale; x.Value=point.X; y.Value=point.Y;
            updating=false;
        }
        void Apply(string? gesture=null)
        {
            if (updating || disposed || Parts.SelectedId != part.Id) return;
            var point = new ZoomPoint(scale.Value,x.Value,y.Value);
            current = mode.SelectedIndex switch
            {
                1 => new(point,current.End ?? current.Start),
                2 => new(current.Start,point),
                _ => new(point)
            };
            SetFraming(current,gesture);
        }
        Load(current.Start);
        foreach (var slider in new[]{scale,x,y})
            slider.ValueChanged += (_,_)=>Apply($"frame-{part.Id}-{mode.SelectedIndex}-{AutomationProperties.GetName(slider)}");
        mode.SelectionChanged += (_,_) =>
        {
            if (Parts.SelectedId != part.Id) return;
            if (mode.SelectedIndex == 0) { Apply(); return; }
            bool end = mode.SelectedIndex == 2;
            Load(end ? current.End ?? current.Start : current.Start);
            Scrub?.Invoke(end ? Math.Max(part.Range.Start,part.Range.End-.04) : part.Range.Start,true);
        };
        panel.Children.Add(Action(null,"Recenter",()=>{Load(new(scale.Value));Apply();},"FrameCenter","EdSmallButton"));
        panel.Children.Add(Action(null,"Reset zoom",()=>
        {
            if (Parts.SelectedId != part.Id) return;
            current=new(new(1)); Load(current.Start); SetFraming(null);
        },"FrameReset","EdSmallButton"));
        return panel;
    }
}
