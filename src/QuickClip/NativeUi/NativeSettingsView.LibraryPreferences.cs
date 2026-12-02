using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using ComboBox = System.Windows.Controls.ComboBox;
using ListBox = System.Windows.Controls.ListBox;

namespace QuickClip.NativeUi;

internal sealed partial class NativeSettingsView
{
    private Action BuildShareOrder(GroupUi group,AppSettings settings,Action refreshDefaults)
    {
        var panel = new StackPanel();
        var list = new ListBox { MaxHeight = 180, MinWidth = 180, Margin = new Thickness(0,0,0,4), BorderThickness = new Thickness(1) };
        list.SetResourceReference(BackgroundProperty, "Sunken");
        list.SetResourceReference(ForegroundProperty, "Fg1");
        list.SetResourceReference(BorderBrushProperty, "Line");
        ScrollViewer.SetHorizontalScrollBarVisibility(list, ScrollBarVisibility.Disabled);
        var itemStyle = new Style(typeof(ListBoxItem));
        itemStyle.Setters.Add(new Setter(Control.ForegroundProperty, new DynamicResourceExtension("Fg1")));
        itemStyle.Setters.Add(new Setter(Control.PaddingProperty, new Thickness(8, 5, 8, 5)));
        itemStyle.Setters.Add(new Setter(Control.HorizontalContentAlignmentProperty, HorizontalAlignment.Stretch));
        itemStyle.Setters.Add(new Setter(FrameworkElement.FocusVisualStyleProperty, new DynamicResourceExtension("FocusRing")));
        var surface = new FrameworkElementFactory(typeof(Border), "Surface");
        surface.SetValue(Border.CornerRadiusProperty, new CornerRadius(5));
        surface.SetValue(Border.BorderThicknessProperty, new Thickness(1));
        surface.SetValue(Border.BackgroundProperty, System.Windows.Media.Brushes.Transparent);
        surface.SetValue(Border.BorderBrushProperty, System.Windows.Media.Brushes.Transparent);
        surface.SetBinding(Border.PaddingProperty, new System.Windows.Data.Binding("Padding") { RelativeSource = System.Windows.Data.RelativeSource.TemplatedParent });
        surface.AppendChild(new FrameworkElementFactory(typeof(ContentPresenter)));
        var template = new ControlTemplate(typeof(ListBoxItem)) { VisualTree = surface };
        var hover = new Trigger { Property = IsMouseOverProperty, Value = true };
        hover.Setters.Add(new Setter(Border.BackgroundProperty, new DynamicResourceExtension("Raised2"), "Surface"));
        template.Triggers.Add(hover);
        var selected = new Trigger { Property = ListBoxItem.IsSelectedProperty, Value = true };
        selected.Setters.Add(new Setter(Border.BackgroundProperty, new DynamicResourceExtension("AccentTint"), "Surface"));
        selected.Setters.Add(new Setter(Border.BorderBrushProperty, new DynamicResourceExtension("AccentFg"), "Surface"));
        template.Triggers.Add(selected);
        itemStyle.Setters.Add(new Setter(Control.TemplateProperty, template));
        list.ItemContainerStyle = itemStyle;
        AutomationProperties.SetAutomationId(list,"ShareProfileOrder");
        AutomationProperties.SetName(list,"Sharing profile order");
        var up = ActionButton("Move up","ShareProfileUp");
        var down = ActionButton("Move down","ShareProfileDown");
        var buttons = new WrapPanel();
        buttons.Children.Add(up);buttons.Children.Add(down);
        var name=new System.Windows.Controls.TextBox{MaxLength=64,MinWidth=140,Margin=new Thickness(0,4,0,4)};
        var cap=new System.Windows.Controls.TextBox{MaxLength=24,MinWidth=100,Margin=new Thickness(0,4,0,4)};
        AutomationProperties.SetAutomationId(name,"ShareProfileName");AutomationProperties.SetName(name,"Profile name");
        AutomationProperties.SetAutomationId(cap,"ShareProfileLimit");AutomationProperties.SetName(cap,"Maximum size (MB)");
        var add=ActionButton("Add profile","ShareProfileAdd");
        var edit=ActionButton("Save changes","ShareProfileEdit");
        var delete=ActionButton("Delete profile","ShareProfileDelete");
        buttons.Children.Add(add);buttons.Children.Add(edit);buttons.Children.Add(delete);
        bool CanChange()=>NativeWindow.LiveRecorderAllowed||(AppSettings.SaveDisabled&&!settings.RecordingEnabled);
        void FillFields()
        {
            if(list.SelectedItem is not SharingProfile selected)return;
            name.Text=selected.Name;
            cap.Text=selected.LimitMB.ToString("R",System.Globalization.CultureInfo.CurrentCulture);
        }
        void UpdateButtons()
        {
            up.IsEnabled=list.SelectedIndex>0;
            down.IsEnabled=list.SelectedIndex>=0 && list.SelectedIndex<list.Items.Count-1;
            add.IsEnabled=list.Items.Count<SharingProfiles.MaxProfiles;
            edit.IsEnabled=list.SelectedIndex>=0;
            delete.IsEnabled=list.SelectedIndex>=0&&list.Items.Count>1;
            AutomationProperties.SetHelpText(up,"Move the selected profile earlier. Unavailable at the beginning.");
            AutomationProperties.SetHelpText(down,"Move the selected profile later. Unavailable at the end.");
        }
        void Refresh(Guid? selected)
        {
            var rows=SharingProfiles.Get(settings);
            list.ItemsSource=rows;
            list.SelectedIndex=Math.Max(0,Array.FindIndex(rows,r=>r.Id==selected));
            UpdateButtons();FillFields();
        }
        void Move(int delta)
        {
            if(list.SelectedItem is not SharingProfile selected)return;
            if(!NativeWindow.LiveRecorderAllowed && (!AppSettings.SaveDisabled||settings.RecordingEnabled))return;
            Report("Share profile order",SharingProfiles.TryMove(settings,selected.Id,delta));
            Refresh(selected.Id);refreshDefaults();
        }
        void SaveProfile(bool create)
        {
            if(!CanChange())return;
            Guid? id=create?null:(list.SelectedItem as SharingProfile)?.Id;
            if(!create&&id==null)return;
            if(!SharingProfiles.TryLimit(cap.Text,out double mb)||
                !SharingProfiles.TryUpsert(settings,id,name.Text,mb))
            {Report("Profile name or size (unique name, positive MB up to 4000)",false);return;}
            var selected=SharingProfiles.Get(settings).Single(p=>string.Equals(p.Name,name.Text.Trim(),StringComparison.OrdinalIgnoreCase));
            Refresh(selected.Id);refreshDefaults();Report("Sharing profile",true);
        }
        list.SelectionChanged+=(_,_)=>{UpdateButtons();FillFields();};
        up.Click+=(_,_)=>Move(-1);
        down.Click+=(_,_)=>Move(1);
        add.Click+=(_,_)=>SaveProfile(true);
        edit.Click+=(_,_)=>SaveProfile(false);
        delete.Click+=(_,_)=>{
            if(!CanChange()||list.SelectedItem is not SharingProfile selected)return;
            if(!SharingProfiles.TryDelete(settings,selected.Id)){Report("Delete profile",false);return;}
            Refresh(SharingProfiles.Default(settings).Id);refreshDefaults();Report("Delete profile",true);
        };
        panel.Children.Add(list);
        panel.Children.Add(new TextBlock{Text="Profile name"});panel.Children.Add(name);
        panel.Children.Add(new TextBlock{Text="Maximum size (MB)"});panel.Children.Add(cap);
        panel.Children.Add(buttons);
        Refresh(null);
        Row(group,"Sharing profiles","Add or edit a named size limit, delete unused profiles, and move profiles up or down. The first five appear in Share.",panel);
        return () => Refresh((list.SelectedItem as SharingProfile)?.Id);
    }

    private void BuildThumbnailChoice(GroupUi group)
    {
        const string description="Gallery presets or the current custom zoom. Use Ctrl+mouse wheel in Gallery for continuous sizing.";
        var combo=new ComboBox{MinWidth=170};
        AutomationProperties.SetName(combo,"Thumbnail size");
        AutomationProperties.SetAutomationId(combo,"Thumbnailsize");
        AutomationProperties.SetHelpText(combo,description);
        bool updating=false;
        void Refresh()
        {
            updating=true;
            try
            {
                combo.Items.Clear();
                var size=AppSettings.Current.GalleryThumbnailWidth;
                foreach(var (key,label) in new[]{("S","Small"),("M","Medium"),("L","Large")})
                {
                    var item=new ComboBoxItem{Tag=key,Content=label};
                    combo.Items.Add(item);
                    AutomationProperties.SetName(item,"Thumbnail size: "+label);
                    AutomationProperties.SetAutomationId(item,"Thumbnailsize:"+key);
                }
                if(size is 220 or 440 or 660)
                    combo.SelectedIndex=size==220?0:size==440?1:2;
                else
                {
                    var custom=new ComboBoxItem{Content=$"Custom ({size} DIP)",IsEnabled=false};
                    AutomationProperties.SetName(custom,$"Current custom width: {size} DIP");
                    AutomationProperties.SetHelpText(custom,"Adjust custom width with Ctrl+mouse wheel in Gallery.");
                    combo.Items.Add(custom);combo.SelectedItem=custom;
                }
            }
            finally{updating=false;}
        }
        combo.SelectionChanged+=(_,_)=>{
            if(updating||combo.SelectedItem is not ComboBoxItem{Tag:string requested})return;
            setThumbnailSize!(requested);
            int desired=requested=="S"?220:requested=="M"?440:660;
            Report("Thumbnail size",AppSettings.Current.GalleryThumbnailWidth==desired);
            Refresh();
        };
        Refresh();
        Row(group,"Thumbnail size",description,combo);
    }
}
