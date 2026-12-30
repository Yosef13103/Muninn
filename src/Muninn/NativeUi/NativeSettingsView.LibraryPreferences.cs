using System.Windows;
using Muninn.Media;
using System.Windows.Automation;
using System.Windows.Controls;
using ComboBox = System.Windows.Controls.ComboBox;
using ListBox = System.Windows.Controls.ListBox;

namespace Muninn.NativeUi;

internal sealed partial class NativeSettingsView
{
    private static void HideSingleGrip(DataTemplate template)
    {
        var single = new DataTrigger
        {
            Binding = new System.Windows.Data.Binding("Items.Count")
            {
                RelativeSource = new System.Windows.Data.RelativeSource(System.Windows.Data.RelativeSourceMode.FindAncestor, typeof(ListBox), 1)
            },
            Value = 1
        };
        single.Setters.Add(new Setter(VisibilityProperty, Visibility.Collapsed, "ReorderGrip"));
        template.Triggers.Add(single);
    }

    private void BuildShareOrder(GroupUi group,AppSettings settings)
    {
        var panel = new StackPanel();
        var list = new ListBox { MaxHeight = 242, MinWidth = 180, Margin = new Thickness(0, 8, 0, 6),
            Background = System.Windows.Media.Brushes.Transparent, BorderThickness = new Thickness(0) };
        list.SetResourceReference(ForegroundProperty, "Fg1");
        ScrollViewer.SetHorizontalScrollBarVisibility(list, ScrollBarVisibility.Disabled);
        var itemStyle = new Style(typeof(ListBoxItem));
        itemStyle.Setters.Add(new Setter(AutomationProperties.AutomationIdProperty,
            new System.Windows.Data.Binding(nameof(SharingProfile.Id)) { StringFormat = "ShareProfileItem:{0:N}" }));
        itemStyle.Setters.Add(new Setter(Control.ForegroundProperty, new DynamicResourceExtension("Fg1")));
        itemStyle.Setters.Add(new Setter(Control.PaddingProperty, new Thickness(12, 8, 8, 8)));
        itemStyle.Setters.Add(new Setter(Control.HorizontalContentAlignmentProperty, HorizontalAlignment.Stretch));
        itemStyle.Setters.Add(new Setter(FrameworkElement.FocusVisualStyleProperty, new DynamicResourceExtension("FocusRing")));
        var surface = new FrameworkElementFactory(typeof(Border), "Surface");
        surface.SetValue(Border.CornerRadiusProperty, new CornerRadius(9));
        surface.SetValue(Border.BorderThicknessProperty, new Thickness(1));
        surface.SetValue(Border.MarginProperty, new Thickness(0, 2, 0, 2));
        surface.SetResourceReference(Border.BackgroundProperty, "Raised");
        surface.SetValue(Border.BorderBrushProperty, System.Windows.Media.Brushes.Transparent);
        surface.SetBinding(Border.PaddingProperty, new System.Windows.Data.Binding("Padding") { RelativeSource = System.Windows.Data.RelativeSource.TemplatedParent });
        surface.AppendChild(new FrameworkElementFactory(typeof(ContentPresenter)));
        var template = new ControlTemplate(typeof(ListBoxItem)) { VisualTree = surface };
        var hover = new Trigger { Property = IsMouseOverProperty, Value = true };
        hover.Setters.Add(new Setter(Border.BackgroundProperty, new DynamicResourceExtension("Raised2"), "Surface"));
        template.Triggers.Add(hover);
        var selected = new Trigger { Property = ListBoxItem.IsSelectedProperty, Value = true };
        selected.Setters.Add(new Setter(Border.BackgroundProperty, new DynamicResourceExtension("AccentTint"), "Surface"));
        selected.Setters.Add(new Setter(Border.BorderBrushProperty, new DynamicResourceExtension("AccentLine"), "Surface"));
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
        var name=new System.Windows.Controls.TextBox{MaxLength=64,MinWidth=140,Margin=new Thickness(0,4,0,4)};
        var cap=new System.Windows.Controls.TextBox{MaxLength=24,MinWidth=100,Margin=new Thickness(0,4,0,4)};
        AutomationProperties.SetAutomationId(name,"ShareProfileName");AutomationProperties.SetName(name,"Profile name");
        AutomationProperties.SetAutomationId(cap,"ShareProfileLimit");AutomationProperties.SetName(cap,"Maximum size (MB)");
        var choices = Enum.GetValues<ShareDestination>().Select(value => new { Value = value, Label = ShareDestinations.Label(value) }).ToArray();
        var destination = new ComboBox { ItemsSource = choices, DisplayMemberPath = "Label", SelectedValuePath = "Value",
            SelectedIndex = 0, Margin = new Thickness(0, 4, 0, 4) };
        var hint = SubText("");
        hint.TextWrapping = TextWrapping.Wrap;
        AutomationProperties.SetAutomationId(hint, "ShareProfileDestinationHelp");
        var editorTitle = Text("", "Fg1", 14, FontWeights.SemiBold);
        var createNew = ActionButton("+ New profile", "ShareProfileNew");
        AutomationProperties.SetAutomationId(destination,"ShareProfileDestination");AutomationProperties.SetName(destination,"Share destination");
        var add=ActionButton("Create profile","ShareProfileAdd");
        var edit=ActionButton("Save changes","ShareProfileEdit");
        var delete=NativeLiveReorder.IconAction(ActionButton("Delete profile","ShareProfileDelete"), "✕", "Delete selected profile", true);
        var setDefault = ActionButton("Set as default", "ShareProfileSetDefault");
        var clearDefault = ActionButton("Clear default", "ShareProfileClearDefault");
        var defaultStatus = Note("");
        AutomationProperties.SetAutomationId(defaultStatus, "ShareProfileDefaultStatus");
        buttons.Children.Add(up);buttons.Children.Add(down);
        buttons.Children.Add(setDefault);buttons.Children.Add(clearDefault);buttons.Children.Add(delete);
        var fields = new NativeSettingsColumnsPanel { MinColumnWidth = 155, MaxColumns = 3, ColumnGap = 12, RowGap = 6,
            Margin = new Thickness(0, 10, 0, 0) };
        void Field(string label, FrameworkElement control)
        {
            var field = new StackPanel();
            field.Children.Add(Text(label, "Fg2", 12, FontWeights.Medium));
            field.Children.Add(control);
            fields.Children.Add(field);
        }
        Field("Profile name", name);
        Field("Send to", destination);
        Field("Maximum size (MB)", cap);
        var saveActions = new WrapPanel { Margin = new Thickness(0, 8, 0, 0) };
        edit.SetResourceReference(StyleProperty, "PrimaryButton");
        add.SetResourceReference(StyleProperty, "PrimaryButton");
        var cancel = ActionButton("Cancel", "ShareProfileCancel");
        saveActions.Children.Add(edit);
        saveActions.Children.Add(add);
        saveActions.Children.Add(cancel);
        void Describe()
        {
            if (destination.SelectedValue is not ShareDestination target) return;
            string action = target switch
            {
                ShareDestination.Local => "Keep the prepared video in Jobs. Copy it or reveal it when ready.",
                ShareDestination.Clipboard => "Copy the video file so you can paste it into Discord or another app.",
                ShareDestination.Phone => "Choose a trusted local network, then scan a temporary QR code on your phone.",
                ShareDestination.X => "Add optional post text or a link. X opens in your browser. Attach the video yourself.",
                ShareDestination.Instagram => "Open Instagram in your browser. Choose Create and select the prepared video.",
                ShareDestination.Shorts => "Choose a vertical layout for wide clips. Upload the prepared Short in YouTube Studio.",
                ShareDestination.YouTube => "Open YouTube Studio in your browser. Choose Create, then Upload videos.",
                _ => "Open TikTok in your browser and select the prepared video."
            };
            hint.Text = ShareDestinations.Get(target) is { } rule && SharingProfiles.TryLimit(cap.Text, out double mb) && mb > rule.MaxMB
                ? $"{action} This destination limits the copy to {rule.MaxMB:0.##} MB." : action;
        }
        destination.SelectionChanged += (_, _) => Describe();
        cap.TextChanged += (_, _) => Describe();
        bool CanChange()=>NativeWindow.LiveRecorderAllowed||(AppSettings.SaveDisabled&&!settings.RecordingEnabled);
        void FillFields()
        {
            var selected = list.SelectedItem as SharingProfile;
            editorTitle.Text = selected == null ? "New profile" : "Edit profile";
            name.Text = selected?.Name ?? "";
            destination.SelectedValue = selected?.Destination ?? ShareDestination.Clipboard;
            cap.Text = (selected?.LimitMB ?? 30).ToString("R", System.Globalization.CultureInfo.CurrentCulture);
            Describe();
        }
        void UpdateButtons()
        {
            var defaultId = SharingProfiles.SelectedDefaultId(settings);
            int fixedSlots = defaultId.HasValue ? 1 : 0;
            up.IsEnabled=list.SelectedIndex>fixedSlots;
            down.IsEnabled=list.SelectedIndex>=fixedSlots && list.SelectedIndex<list.Items.Count-1;
            bool creating = list.SelectedIndex < 0;
            add.Visibility = cancel.Visibility = creating ? Visibility.Visible : Visibility.Collapsed;
            edit.Visibility = buttons.Visibility = creating ? Visibility.Collapsed : Visibility.Visible;
            createNew.Visibility = creating ? Visibility.Collapsed : Visibility.Visible;
            createNew.IsEnabled = !creating && list.Items.Count < SharingProfiles.MaxProfiles && CanChange();
            up.Visibility = down.Visibility = up.IsEnabled || down.IsEnabled ? Visibility.Visible : Visibility.Collapsed;
            add.IsEnabled = list.Items.Count < SharingProfiles.MaxProfiles && CanChange();
            edit.IsEnabled = !creating && CanChange();
            setDefault.IsEnabled = list.SelectedItem is SharingProfile current && current.Id != defaultId && CanChange();
            clearDefault.IsEnabled = defaultId.HasValue && CanChange();
            clearDefault.Visibility = defaultId.HasValue && !setDefault.IsEnabled ? Visibility.Visible : Visibility.Collapsed;
            setDefault.Visibility = clearDefault.Visibility == Visibility.Visible ? Visibility.Collapsed : Visibility.Visible;
            delete.Visibility = list.Items.Count > 1 ? Visibility.Visible : Visibility.Collapsed;
            delete.IsEnabled = !creating && list.Items.Count > 1 && CanChange();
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
                : $"No selected default · Quick share saves a local {SharingProfiles.Default(settings).LimitMB:0.##} MB copy.";
            list.ItemsSource=rows;
            list.SelectedIndex=Math.Max(0,Array.FindIndex(rows,r=>r.Id==selected));
            UpdateButtons();FillFields();
            if (list.SelectedItem != null) list.ScrollIntoView(list.SelectedItem);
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
            if(destination.SelectedValue is not ShareDestination target || !SharingProfiles.TryLimit(cap.Text,out double mb))
            {Report("Profile name or size (unique name, positive MB up to 4000)",false);return;}
            var rows=SharingProfiles.GetPriorityOrder(settings).ToList();
            var profile=new SharingProfile(id??Guid.NewGuid(),name.Text.Trim(),mb,target);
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
        grip.SetBinding(AutomationProperties.AutomationIdProperty,
            new System.Windows.Data.Binding(nameof(SharingProfile.Id)) { StringFormat = "ShareProfileGrip:{0:N}" });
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
        var words = new FrameworkElementFactory(typeof(StackPanel));
        var title = new FrameworkElementFactory(typeof(TextBlock));
        title.SetBinding(TextBlock.TextProperty, new System.Windows.Data.Binding(nameof(SharingProfile.Name)));
        title.SetValue(TextBlock.FontWeightProperty, FontWeights.SemiBold);
        title.SetValue(TextBlock.TextTrimmingProperty, TextTrimming.CharacterEllipsis);
        words.AppendChild(title);
        var detail = new FrameworkElementFactory(typeof(TextBlock));
        detail.SetBinding(TextBlock.TextProperty, new System.Windows.Data.Binding(nameof(SharingProfile.Description)));
        detail.SetResourceReference(TextBlock.ForegroundProperty, "Fg2");
        detail.SetValue(TextBlock.MarginProperty, new Thickness(0, 2, 0, 0));
        detail.SetValue(TextBlock.TextTrimmingProperty, TextTrimming.CharacterEllipsis);
        words.AppendChild(detail);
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
        HideSingleGrip(profileTemplate);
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
        Guid? previous = null;
        createNew.Click += (_, _) =>
        {
            previous = (list.SelectedItem as SharingProfile)?.Id;
            list.SelectedIndex = -1;
            name.Focus();
        };
        cancel.Click += (_, _) => Refresh(previous);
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
        var top = new DockPanel();
        DockPanel.SetDock(createNew, Dock.Right);
        top.Children.Add(createNew);
        defaultStatus.VerticalAlignment = VerticalAlignment.Center;
        defaultStatus.TextWrapping = TextWrapping.Wrap;
        top.Children.Add(defaultStatus);
        panel.Children.Add(top);
        panel.Children.Add(SubText("Each profile has its own destination and size. Drag to reorder. The first five appear in Share."));
        panel.Children.Add(list);
        panel.Children.Add(buttons);
        var editor = new StackPanel();
        editor.Children.Add(editorTitle);
        editor.Children.Add(fields);
        editor.Children.Add(hint);
        editor.Children.Add(saveActions);
        var divider = new Border { Child = editor, Margin = new Thickness(0, 10, 0, 0),
            BorderThickness = new Thickness(0, 1, 0, 0), Padding = new Thickness(0, 14, 0, 0) };
        divider.SetResourceReference(Border.BorderBrushProperty, "Line");
        panel.Children.Add(divider);
        Refresh(null);
        AddRow(group,panel,"Sharing profiles","Add or edit size limits; reorder with handles and explicitly choose the default profile.");

    }

    private void BuildCompression(SectionUi section)
    {
        string name = InterfaceText.Get("compression.toggle");
        string help = InterfaceText.Get("compression.help");
        string removeLabel = InterfaceText.Get("compression.remove");
        var compression = AutomaticCompression.Current;
        var status = SubText("");
        status.TextWrapping = TextWrapping.Wrap;
        AutomationProperties.SetAutomationId(status, "CompressionResult");
        AutomationProperties.SetLiveSetting(status, AutomationLiveSetting.Polite);
        var remove = ActionButton(removeLabel, "RemoveCompressedOriginals");
        remove.HorizontalAlignment = HorizontalAlignment.Left;
        remove.Visibility = Visibility.Collapsed;
        var kept = EditorReplacement.KeptOriginals.None;
        async Task RefreshAsync()
        {
            try { kept = await Task.Run(() => compression.KeptOriginals()); }
            catch (Exception ex)
            {
                Log.Failure(DiagnosticCategory.Library, "Compressed clip status unavailable", ex);
                kept = EditorReplacement.KeptOriginals.None;
                remove.Visibility = Visibility.Collapsed;
                status.Text = InterfaceText.Get("compression.unavailable");
                return;
            }
            remove.Visibility = kept.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
            status.Text = kept.Count == 0 ? "" : InterfaceText.Format(
                kept.Count == 1 ? "compression.retained.one" : "compression.retained.many",
                kept.Count, Fmt.Size(kept.Saved), Fmt.Size(kept.Bytes));
        }
        remove.Click += async (_, _) =>
        {
            remove.IsEnabled = false;
            // Accept exactly what the prompt describes. More clips can be compressed while it is open.
            var shown = kept;
            try
            {
                if (shown.Count == 0 || Window.GetWindow(this) is not NativeWindow owner ||
                    !await owner.ConfirmLibraryOverlayAsync(InterfaceText.Get("compression.confirm"),
                        InterfaceText.Format("compression.prompt", shown.Count, Fmt.Size(shown.Bytes)),
                        InterfaceText.Get("compression.accept"))) return;
                int removed = await Task.Run(() => compression.RemoveKeptOriginals(shown));
                Report(removeLabel, removed == shown.Count);
            }
            catch (Exception ex)
            {
                Log.Failure(DiagnosticCategory.Library, "Compressed originals could not be removed", ex);
                Report(removeLabel, false);
            }
            finally
            {
                await RefreshAsync();
                remove.IsEnabled = true;
            }
        };
        status.IsVisibleChanged += async (_, _) => { if (status.IsVisible) await RefreshAsync(); };
        HeadedRow(Group(section, InterfaceText.Get("compression.title")), name, help, BoundSwitch(name, help, () => AppSettings.Current.AutoCompressClips, value =>
        {
            AppSettings.Current.AutoCompressClips = value;
            compression.SettingChanged();
        }), status, remove);
    }

    private void BuildThumbnailChoice(GroupUi group)
    {
        string description=InterfaceText.Get("library.thumbnails.help");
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
