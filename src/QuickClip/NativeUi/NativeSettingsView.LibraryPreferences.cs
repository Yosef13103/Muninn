using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using ComboBox = System.Windows.Controls.ComboBox;
using ListBox = System.Windows.Controls.ListBox;

namespace QuickClip.NativeUi;

internal sealed partial class NativeSettingsView
{
    private void BuildShareOrder(GroupUi group,AppSettings settings)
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
        surface.SetValue(Border.BorderThicknessProperty, new Thickness(1,1,1,2));
        surface.SetValue(Border.BackgroundProperty, System.Windows.Media.Brushes.Transparent);
        surface.SetValue(Border.BorderBrushProperty, System.Windows.Media.Brushes.Transparent);
        surface.SetBinding(Border.PaddingProperty, new System.Windows.Data.Binding("Padding") { RelativeSource = System.Windows.Data.RelativeSource.TemplatedParent });
        surface.AppendChild(new FrameworkElementFactory(typeof(ContentPresenter)));
        var template = new ControlTemplate(typeof(ListBoxItem)) { VisualTree = surface };
        var hover = new Trigger { Property = IsMouseOverProperty, Value = true };
        hover.Setters.Add(new Setter(Border.BackgroundProperty, new DynamicResourceExtension("Raised2"), "Surface"));
        template.Triggers.Add(hover);
        var selected = new Trigger { Property = ListBoxItem.IsSelectedProperty, Value = true };
        selected.Setters.Add(new Setter(Border.BackgroundProperty, new DynamicResourceExtension("Raised2"), "Surface"));
        selected.Setters.Add(new Setter(Border.BorderBrushProperty, new DynamicResourceExtension("Fg2"), "Surface"));
        template.Triggers.Add(selected);
        itemStyle.Setters.Add(new Setter(Control.TemplateProperty, template));
        list.AlternationCount=SharingProfiles.MaxProfiles;
        var first = new MultiDataTrigger();
        first.Conditions.Add(new System.Windows.Condition(new System.Windows.Data.Binding
        {
            RelativeSource = System.Windows.Data.RelativeSource.Self,
            Path = new PropertyPath("(0)", ItemsControl.AlternationIndexProperty)
        }, 0));
        first.Conditions.Add(new System.Windows.Condition(new System.Windows.Data.Binding("Tag")
        {
            RelativeSource = new System.Windows.Data.RelativeSource(System.Windows.Data.RelativeSourceMode.FindAncestor, typeof(ListBox), 1)
        }, true));

        first.Setters.Add(new Setter(Border.BorderBrushProperty,new DynamicResourceExtension("Line2"),"Surface"));
        template.Triggers.Insert(0,first);
        list.ItemContainerStyle = itemStyle;
        AutomationProperties.SetAutomationId(list,"ShareProfileOrder");
        AutomationProperties.SetName(list,"Sharing profile order");
        var up = NativeLiveReorder.IconAction(ActionButton("Move up","ShareProfileUp"), "↑", "Move selected profile up");
        var down = NativeLiveReorder.IconAction(ActionButton("Move down","ShareProfileDown"), "↓", "Move selected profile down");
        var buttons = new WrapPanel();
        buttons.Children.Add(up);buttons.Children.Add(down);
        var name=new System.Windows.Controls.TextBox{MaxLength=64,MinWidth=140,Margin=new Thickness(0,4,0,4)};
        var cap=new System.Windows.Controls.TextBox{MaxLength=24,MinWidth=100,Margin=new Thickness(0,4,0,4)};
        AutomationProperties.SetAutomationId(name,"ShareProfileName");AutomationProperties.SetName(name,"Profile name");
        AutomationProperties.SetAutomationId(cap,"ShareProfileLimit");AutomationProperties.SetName(cap,"Maximum size (MB)");
        var destination=new ComboBox{ItemsSource=Enum.GetValues<QuickClip.Media.ShareDestination>(),SelectedIndex=0,MinWidth=120,Margin=new Thickness(0,4,0,4)};
        AutomationProperties.SetAutomationId(destination,"ShareProfileDestination");AutomationProperties.SetName(destination,"Share destination");
        var add=ActionButton("+ Add profile","ShareProfileAdd");
        var edit=ActionButton("Save changes","ShareProfileEdit");
        var delete=NativeLiveReorder.IconAction(ActionButton("Delete profile","ShareProfileDelete"), "✕", "Delete selected profile", true);
        var setDefault = ActionButton("Set as default", "ShareProfileSetDefault");
        var clearDefault = ActionButton("Clear default", "ShareProfileClearDefault");
        var defaultStatus = Note("");
        AutomationProperties.SetAutomationId(defaultStatus, "ShareProfileDefaultStatus");
        buttons.Children.Add(edit);buttons.Children.Add(setDefault);buttons.Children.Add(clearDefault);buttons.Children.Add(delete);
        var header=new Grid{Margin=new Thickness(0,0,0,6)};
        header.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(2,GridUnitType.Star)});
        header.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(1,GridUnitType.Star)});
        header.ColumnDefinitions.Add(new ColumnDefinition{Width=GridLength.Auto});
        var nameField=new StackPanel{Margin=new Thickness(0,0,8,0)};
        nameField.Children.Add(new TextBlock{Text="Profile name"});nameField.Children.Add(name);
        var capField=new StackPanel{Margin=new Thickness(0,0,8,0)};
        capField.Children.Add(new TextBlock{Text="Maximum size (MB)"});capField.Children.Add(cap);
        Grid.SetColumn(capField,1);Grid.SetColumn(add,2);
        add.VerticalAlignment=VerticalAlignment.Bottom;
        header.Children.Add(nameField);header.Children.Add(capField);header.Children.Add(add);
        name.MinWidth=80;cap.MinWidth=65;

        bool CanChange()=>NativeWindow.LiveRecorderAllowed||(AppSettings.SaveDisabled&&!settings.RecordingEnabled);
        void FillFields()
        {
            if(list.SelectedItem is not SharingProfile selected)return;
            name.Text=selected.Name;destination.SelectedItem=selected.Destination;
            cap.Text=selected.LimitMB.ToString("R",System.Globalization.CultureInfo.CurrentCulture);
        }
        void UpdateButtons()
        {
            int fixedSlots=SharingProfiles.SelectedDefaultId(settings).HasValue?1:0;
            up.IsEnabled=list.SelectedIndex>fixedSlots;
            down.IsEnabled=list.SelectedIndex>=fixedSlots && list.SelectedIndex<list.Items.Count-1;
            add.IsEnabled=list.Items.Count<SharingProfiles.MaxProfiles;
            edit.IsEnabled=list.SelectedIndex>=0;
            var defaultId = SharingProfiles.SelectedDefaultId(settings);
            setDefault.IsEnabled = list.SelectedItem is SharingProfile current && current.Id != defaultId && CanChange();
            clearDefault.IsEnabled = defaultId.HasValue && CanChange();
            delete.IsEnabled=list.SelectedIndex>=0&&list.Items.Count>1;
            AutomationProperties.SetHelpText(up,"Move the selected profile earlier. Unavailable at the beginning.");
            AutomationProperties.SetHelpText(down,"Move the selected profile later. Unavailable at the end.");
        }
        void Refresh(Guid? selected)
        {
            var rows=SharingProfiles.GetPriorityOrder(settings);
            // Keep equal border geometry in every slot.
            list.Tag = SharingProfiles.SelectedDefaultId(settings).HasValue;
            defaultStatus.Text = list.Tag is true
                ? "Default: " + SharingProfiles.Default(settings).Name
                : $"No selected default. Quick share uses the local {SharingProfiles.Default(settings).LimitMB:0.##} MB fallback.";
            list.ItemsSource=rows;
            list.SelectedIndex=Math.Max(0,Array.FindIndex(rows,r=>r.Id==selected));
            UpdateButtons();FillFields();
        }
        void Move(int delta)
        {
            if(list.SelectedItem is not SharingProfile selected)return;
            if(!NativeWindow.LiveRecorderAllowed && (!AppSettings.SaveDisabled||settings.RecordingEnabled))return;
            var rows=SharingProfiles.GetPriorityOrder(settings).ToList();
            int from=rows.FindIndex(row=>row.Id==selected.Id), to=from+delta;
            int fixedSlots=SharingProfiles.SelectedDefaultId(settings).HasValue?1:0;
            if(from<fixedSlots||to<fixedSlots||to>=rows.Count)return;
            rows.RemoveAt(from);rows.Insert(to,selected);
            Report("Share profile order",SaveOrder(rows));
            Refresh(selected.Id);
        }
        bool SaveOrder(IReadOnlyList<SharingProfile> rows)
        {
            return SharingProfiles.TryReorder(settings, rows);
        }
        void SaveProfile(bool create)
        {
            if(!CanChange())return;
            Guid? id=create?null:(list.SelectedItem as SharingProfile)?.Id;
            if(!create&&id==null)return;
            if(!SharingProfiles.TryLimit(cap.Text,out double mb))
            {Report("Profile name or size (unique name, positive MB up to 4000)",false);return;}
            var rows=SharingProfiles.GetPriorityOrder(settings).ToList();
            var profile=new SharingProfile(id??Guid.NewGuid(),name.Text.Trim(),mb,destination.SelectedItem is QuickClip.Media.ShareDestination target?target:QuickClip.Media.ShareDestination.Local);
            if(create)rows.Add(profile);
            else
            {
                int i=rows.FindIndex(row=>row.Id==id);
                if(i<0)return;
                rows[i]=profile;
            }
            if(!SharingProfiles.TrySaveRows(settings,rows))
            {Report("Profile name or size (unique name, positive MB up to 4000)",false);return;}
            Refresh(profile.Id);Report("Sharing profile",true);
        }

        list.SelectionChanged+=(_,_)=>{UpdateButtons();FillFields();};
        SharingProfile[] orderBeforeDrag = [];
        // A data template retains SharingProfile as the actual selected item.
        var card=new FrameworkElementFactory(typeof(DockPanel));
        var grip=new FrameworkElementFactory(typeof(NativeLiveReorder.Grip),"ReorderGrip");
        grip.SetValue(DockPanel.DockProperty,Dock.Right);card.AppendChild(grip);
        var badge=new FrameworkElementFactory(typeof(TextBlock),"DefaultBadge");
        badge.SetValue(DockPanel.DockProperty,Dock.Right);
        badge.SetValue(TextBlock.TextProperty,"DEFAULT");
        badge.SetValue(TextBlock.MarginProperty,new Thickness(8,0,8,0));
        badge.SetValue(TextBlock.VerticalAlignmentProperty,VerticalAlignment.Center);
        badge.SetValue(TextBlock.FontSizeProperty,11d);
        badge.SetResourceReference(TextBlock.ForegroundProperty,"AccentFg");
        badge.SetValue(UIElement.VisibilityProperty,Visibility.Collapsed);
        card.AppendChild(badge);
        var words=new FrameworkElementFactory(typeof(TextBlock));
        words.SetBinding(TextBlock.TextProperty,new System.Windows.Data.Binding("."));
        words.SetValue(TextBlock.TextTrimmingProperty,TextTrimming.CharacterEllipsis);
        words.SetValue(TextBlock.VerticalAlignmentProperty,VerticalAlignment.Center);
        card.AppendChild(words);
        var profileTemplate=new DataTemplate{VisualTree=card};
        var topSlot = new MultiDataTrigger();
        topSlot.Conditions.Add(new System.Windows.Condition(new System.Windows.Data.Binding
        {
            RelativeSource = new System.Windows.Data.RelativeSource(System.Windows.Data.RelativeSourceMode.FindAncestor, typeof(ListBoxItem), 1),
            Path = new PropertyPath("(0)", ItemsControl.AlternationIndexProperty)
        }, 0));
        topSlot.Conditions.Add(new System.Windows.Condition(new System.Windows.Data.Binding("Tag")
        {
            RelativeSource = new System.Windows.Data.RelativeSource(System.Windows.Data.RelativeSourceMode.FindAncestor, typeof(ListBox), 1)
        }, true));
        topSlot.Setters.Add(new Setter(UIElement.VisibilityProperty,Visibility.Visible,"DefaultBadge"));
        topSlot.Setters.Add(new Setter(UIElement.VisibilityProperty,Visibility.Hidden,"ReorderGrip"));
        profileTemplate.Triggers.Add(topSlot);
        list.ItemTemplate=profileTemplate;
        NativeLiveReorder.Attach(list, () => orderBeforeDrag = list.Items.Cast<SharingProfile>().ToArray(), (from, to) =>
        {
            if (!orderBeforeDrag.SequenceEqual(SharingProfiles.GetPriorityOrder(settings)))
            {
                Refresh((list.SelectedItem as SharingProfile)?.Id);

                return;
            }
            var rows = orderBeforeDrag.ToList();
            var profile = rows[from];
            rows.RemoveAt(from);
            rows.Insert(to, profile);
            Report("Share profile order", SaveOrder(rows));
            Refresh(profile.Id);

        }, _ => { }, CanChange, installTemplate:false, canMoveIndex:index=>index>=(SharingProfiles.SelectedDefaultId(settings).HasValue?1:0));
        NativeLiveReorder.KeyboardMove(list, Move);
        up.Click+=(_,_)=>Move(-1);
        down.Click+=(_,_)=>Move(1);
        add.Click+=(_,_)=>SaveProfile(true);
        edit.Click+=(_,_)=>SaveProfile(false);
        setDefault.Click += (_, _) =>
        {
            if (!CanChange() || list.SelectedItem is not SharingProfile selected) return;
            Report("Default profile", SharingProfiles.TrySave(settings, SharingProfiles.GetPriorityOrder(settings).OrderByDescending(row => row.Id == selected.Id).ToArray(), selected.Id));
            Refresh(selected.Id);
        };
        clearDefault.Click += (_, _) =>
        {
            if (!CanChange()) return;
            var selected = (list.SelectedItem as SharingProfile)?.Id;
            Report("Clear default", SharingProfiles.TrySave(settings, SharingProfiles.GetPriorityOrder(settings), null));
            Refresh(selected);
        };
        delete.Click+=(_,_)=>{
            if(!CanChange()||list.SelectedItem is not SharingProfile selected)return;
            var rows=SharingProfiles.GetPriorityOrder(settings).Where(row=>row.Id!=selected.Id).ToArray();
            if(!SharingProfiles.TrySaveRows(settings,rows)){Report("Delete profile",false);return;}
            Refresh(SharingProfiles.SelectedDefaultId(settings));Report("Delete profile",true);
        };
        panel.Children.Add(Note("Use Set as default to change the fixed first profile. Drag or use the arrows to reorder the other profiles. Adding, editing and deleting profiles never selects another default. The first five appear in Share."));
        panel.Children.Add(defaultStatus);
        panel.Children.Add(new TextBlock{Text="Destination (browser attachment is manual)"});panel.Children.Add(destination);
        panel.Children.Add(header);panel.Children.Add(list);


        panel.Children.Add(buttons);
        Refresh(null);
        AddRow(group,panel,"Sharing profiles","Add or edit size limits; reorder with handles and explicitly choose the default profile.");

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
