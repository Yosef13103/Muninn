using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using QuickClip.Web;

namespace QuickClip.NativeUi;

// Browse the authoritative library from an already-open project, without
// discarding its order or requiring a trip back through Gallery selection.
internal sealed class NativeProjectClipChooser : Expander
{
    private readonly Func<LibraryPageQuery,CancellationToken,Task<LibraryPageDto>> read;
    private readonly Func<string[],CancellationToken,Task<int>> add;
    private readonly Func<Func<CancellationToken,Task>,Task> run;
    private readonly TextBox search=new(){MaxLength=LibraryPageQuery.MaxQuery,MinWidth=0,Margin=new Thickness(0,4,0,4)};
    private readonly ListBox list=new(){SelectionMode=SelectionMode.Extended,MaxHeight=240,MinHeight=100};
    private readonly TextBlock status=Text("Expand to browse library clips.","Fg2");
    private readonly TextBlock selection=Text("No clips selected on this page.","Fg2");
    private readonly Button previous,next,append,find,clear,selectPage,clearSelection;
    private sealed record Choice(string Id,string Title,string Details)
    {
        public string Label=>$"{Title}. {Details}";
    }
    private int offset,total,searchVersion;
    private string query="";
    private bool loaded,busy;

    internal NativeProjectClipChooser(Func<LibraryPageQuery,CancellationToken,Task<LibraryPageDto>> read,
        Func<string[],CancellationToken,Task<int>> add,Func<Func<CancellationToken,Task>,Task> run)
    {
        this.read=read;this.add=add;this.run=run;
        Header="Browse library clips";Margin=new Thickness(0,8,0,4);
        AutomationProperties.SetAutomationId(this,"ProjectBrowseClips");
        var body=new StackPanel();
        body.Children.Add(Text("Search library clips","Fg1"));
        AutomationProperties.SetAutomationId(search,"ProjectClipSearch");AutomationProperties.SetName(search,"Search library clips");
        body.Children.Add(search);
        var tools=new WrapPanel();body.Children.Add(tools);
        find=Button("Search","ProjectClipFind",()=>LoadPageAsync(0,search.Text));
        clear=Button("Clear search","ProjectClipClearSearch",()=>{
            search.Clear();return LoadPageAsync(0,"");
        });
        tools.Children.Add(find);tools.Children.Add(clear);
        previous=Button("Previous","ProjectClipPrevious",()=>LoadPageAsync(Math.Max(0,Math.Min(offset-LibraryPageQuery.MaxLimit,LastPageOffset(total))),query));
        next=Button("Next","ProjectClipNext",()=>LoadPageAsync(offset+LibraryPageQuery.MaxLimit,query));
        tools.Children.Add(previous);tools.Children.Add(next);
        AutomationProperties.SetAutomationId(status,"ProjectClipChooserStatus");AutomationProperties.SetLiveSetting(status,AutomationLiveSetting.Polite);body.Children.Add(status);
        list.SetResourceReference(Control.BackgroundProperty,"Sunken");
        list.SetResourceReference(Control.BorderBrushProperty,"Line");
        list.SetResourceReference(Control.ForegroundProperty,"Fg1");
        list.ItemContainerStyle=RowStyle();list.ItemTemplate=RowTemplate();
        ScrollViewer.SetHorizontalScrollBarVisibility(list,ScrollBarVisibility.Disabled);
        ScrollViewer.SetVerticalScrollBarVisibility(list,ScrollBarVisibility.Auto);
        AutomationProperties.SetAutomationId(list,"ProjectClipChoices");AutomationProperties.SetName(list,"Select library clips to add");
        body.Children.Add(list);
        body.Children.Add(Text("Ctrl+click or Space toggles a clip; Shift+click selects a range. Add this page's selection before browsing another page.","Fg2"));
        var selections=new WrapPanel();body.Children.Add(selections);
        selectPage=Button("Select page","ProjectClipSelectPage",()=>{list.SelectAll();return Task.CompletedTask;});
        clearSelection=Button("Clear selection","ProjectClipClearSelection",()=>{list.UnselectAll();return Task.CompletedTask;});
        selections.Children.Add(selectPage);selections.Children.Add(clearSelection);
        AutomationProperties.SetAutomationId(selection,"ProjectClipSelectionStatus");AutomationProperties.SetLiveSetting(selection,AutomationLiveSetting.Polite);body.Children.Add(selection);
        append=Button("Add chosen clips","ProjectAddChosenClips",AddSelectedAsync);
        body.Children.Add(append);append.HorizontalAlignment=HorizontalAlignment.Left;
        Content=body;
        list.SelectionChanged+=(_,_)=>Update();
        list.PreviewKeyDown+=(_,e)=>{
            if(e.Key!=Key.Space||busy||e.OriginalSource is not DependencyObject origin||
                ItemsControl.ContainerFromElement(list,origin) is not ListBoxItem item)return;
            item.IsSelected=!item.IsSelected;e.Handled=true;
        };
        search.TextChanged+=(_,_)=>{
            searchVersion++;loaded=false;list.ItemsSource=null;
            status.Text="Search changed. Press Enter or Search to show matching clips.";Update();
        };
        search.KeyDown+=async(_,e)=>{
            if(e.Key==Key.Enter){e.Handled=true;await LoadPageAsync(0,search.Text);}
            else if(e.Key==Key.Down&&loaded&&!busy&&list.Items.Count>0)
            {
                list.ScrollIntoView(list.Items[0]);list.UpdateLayout();
                if(list.ItemContainerGenerator.ContainerFromIndex(0) is ListBoxItem first)first.Focus();
                e.Handled=true;
            }
        };
        Expanded+=async(_,_)=>{if(!loaded)await LoadPageAsync(0,search.Text);};
        Update();
    }

    private static TextBlock Text(string value,string color)
    {
        var text=new TextBlock{Text=value,TextWrapping=TextWrapping.Wrap,FontSize=12,Margin=new Thickness(0,4,0,4)};
        text.SetResourceReference(TextBlock.ForegroundProperty,color);return text;
    }

    private static Style RowStyle()
    {
        var style=new Style(typeof(ListBoxItem));
        style.Setters.Add(new Setter(Control.HorizontalContentAlignmentProperty,HorizontalAlignment.Stretch));
        style.Setters.Add(new Setter(Control.PaddingProperty,new Thickness(6)));
        style.Setters.Add(new Setter(Control.BackgroundProperty,new DynamicResourceExtension("Sunken")));
        style.Setters.Add(new Setter(Control.BorderBrushProperty,new DynamicResourceExtension("Line")));
        style.Setters.Add(new Setter(Control.BorderThicknessProperty,new Thickness(2)));
        style.Setters.Add(new Setter(AutomationProperties.NameProperty,new Binding(nameof(Choice.Label))));
        var border=new FrameworkElementFactory(typeof(Border));
        foreach(var property in new[]{Control.BackgroundProperty,Control.BorderBrushProperty,Control.BorderThicknessProperty,Control.PaddingProperty})
        {
            var target=property==Control.BackgroundProperty?Border.BackgroundProperty:property==Control.BorderBrushProperty?Border.BorderBrushProperty:
                property==Control.BorderThicknessProperty?Border.BorderThicknessProperty:Border.PaddingProperty;
            border.SetBinding(target,new Binding(property.Name){RelativeSource=RelativeSource.TemplatedParent});
        }
        var content=new FrameworkElementFactory(typeof(ContentPresenter));
        border.AppendChild(content);style.Setters.Add(new Setter(Control.TemplateProperty,new ControlTemplate(typeof(ListBoxItem)){VisualTree=border}));
        var selected=new Trigger{Property=ListBoxItem.IsSelectedProperty,Value=true};
        selected.Setters.Add(new Setter(Control.BackgroundProperty,new DynamicResourceExtension("AccentTint")));
        selected.Setters.Add(new Setter(Control.BorderBrushProperty,new DynamicResourceExtension("AccentLine")));style.Triggers.Add(selected);
        var focused=new Trigger{Property=IsKeyboardFocusWithinProperty,Value=true};
        focused.Setters.Add(new Setter(Control.BorderBrushProperty,new DynamicResourceExtension("AccentFg")));style.Triggers.Add(focused);
        return style;
    }

    private static DataTemplate RowTemplate()
    {
        var row=new FrameworkElementFactory(typeof(DockPanel));
        var check=new FrameworkElementFactory(typeof(Border));
        check.SetValue(FrameworkElement.WidthProperty,18d);check.SetValue(FrameworkElement.HeightProperty,18d);
        check.SetValue(FrameworkElement.VerticalAlignmentProperty,VerticalAlignment.Center);
        check.SetValue(FrameworkElement.MarginProperty,new Thickness(0,0,10,0));
        check.SetValue(Border.BorderThicknessProperty,new Thickness(1));check.SetValue(Border.CornerRadiusProperty,new CornerRadius(3));
        check.SetResourceReference(Border.BackgroundProperty,"Sunken");check.SetResourceReference(Border.BorderBrushProperty,"Fg2");
        var mark=new FrameworkElementFactory(typeof(TextBlock),"SelectionMark");
        mark.SetValue(TextBlock.TextProperty,"✓");mark.SetValue(UIElement.VisibilityProperty,Visibility.Hidden);
        mark.SetValue(FrameworkElement.HorizontalAlignmentProperty,HorizontalAlignment.Center);
        mark.SetResourceReference(TextBlock.ForegroundProperty,"AccentFg");check.AppendChild(mark);
        row.AppendChild(check);
        var text=new FrameworkElementFactory(typeof(StackPanel));row.AppendChild(text);
        var title=new FrameworkElementFactory(typeof(TextBlock));
        title.SetBinding(TextBlock.TextProperty,new Binding(nameof(Choice.Title)));
        title.SetBinding(FrameworkElement.ToolTipProperty,new Binding(nameof(Choice.Label)));
        title.SetValue(TextBlock.FontSizeProperty,14d);title.SetValue(TextBlock.FontWeightProperty,FontWeights.SemiBold);
        title.SetValue(TextBlock.TextTrimmingProperty,TextTrimming.CharacterEllipsis);title.SetResourceReference(TextBlock.ForegroundProperty,"Fg1");text.AppendChild(title);
        var details=new FrameworkElementFactory(typeof(TextBlock));
        details.SetBinding(TextBlock.TextProperty,new Binding(nameof(Choice.Details)));
        details.SetValue(TextBlock.FontSizeProperty,12d);details.SetValue(TextBlock.TextWrappingProperty,TextWrapping.Wrap);
        details.SetResourceReference(TextBlock.ForegroundProperty,"Fg2");text.AppendChild(details);
        var template=new DataTemplate{VisualTree=row};
        var selected=new DataTrigger{Binding=new Binding(nameof(ListBoxItem.IsSelected)){
            RelativeSource=new RelativeSource(RelativeSourceMode.FindAncestor,typeof(ListBoxItem),1)},Value=true};
        selected.Setters.Add(new Setter(UIElement.VisibilityProperty,Visibility.Visible,"SelectionMark"));template.Triggers.Add(selected);
        return template;
    }

    private static Choice ToChoice(ClipDto clip)
    {
        string date=clip.CaptureInstant?.ToLocalTime().ToString("g")??
            (DateTimeOffset.TryParse(clip.CapturedAt,CultureInfo.InvariantCulture,DateTimeStyles.AssumeUniversal,out var captured)?
                captured.ToLocalTime().ToString("g"):"Date unavailable");
        string duration=clip.DurationSeconds is double seconds&&double.IsFinite(seconds)&&seconds>=0?
            seconds>=3600?$"{Math.Floor(seconds/3600):0}:{Math.Floor(seconds/60)%60:00}:{Math.Floor(seconds%60):00}":
                $"{Math.Floor(seconds/60):0}:{Math.Floor(seconds%60):00}":"Duration unavailable";
        return new(clip.Id,string.IsNullOrWhiteSpace(clip.Title)?"Untitled clip":clip.Title,
            $"{(string.IsNullOrWhiteSpace(clip.Game)?"Unknown game":clip.Game)} · {date} · {duration}");
    }

    private static Button Button(string label,string id,Func<Task> action)
    {
        var button=new Button{Content=label,MinHeight=30,Margin=new Thickness(0,4,6,4),Padding=new Thickness(8,3,8,3)};
        button.SetResourceReference(StyleProperty,"GhostButton");
        AutomationProperties.SetAutomationId(button,id);button.Click+=async(_,_)=>{if(button.IsEnabled)await action();};return button;
    }

    private void Update()
    {
        search.IsEnabled=find.IsEnabled=list.IsEnabled=!busy;
        clear.IsEnabled=!busy&&(search.Text.Length>0||query.Length>0);
        previous.IsEnabled=!busy&&loaded&&offset>0;
        next.IsEnabled=!busy&&loaded&&(long)offset+LibraryPageQuery.MaxLimit<total;
        append.IsEnabled=clearSelection.IsEnabled=!busy&&loaded&&list.SelectedItems.Count>0;
        selectPage.IsEnabled=!busy&&loaded&&list.Items.Count>list.SelectedItems.Count;
        selection.Text=list.SelectedItems.Count==0?"No clips selected on this page.":
            $"{list.SelectedItems.Count:N0} clips selected on this page. Added in displayed order.";
    }

    private async Task ExecuteAsync(Func<CancellationToken,Task> work,string failure)
    {
        if(busy)return;
        busy=true;Update();bool entered=false,reported=false;
        try
        {
            await run(async ct=>{
                entered=true;
                try{await work(ct);}
                catch(OperationCanceledException){reported=true;status.Text="Cancelled. Completed project changes are retained.";throw;}
                catch{reported=true;status.Text=failure;throw;}
            });
            if(!entered)status.Text="Project is busy. Try again.";
        }
        catch(OperationCanceledException){if(!reported)status.Text="Cancelled. Completed project changes are retained.";}
        catch(Exception ex){Log.Failure(DiagnosticCategory.Library,"Project clip chooser failed",ex);if(!reported)status.Text=failure;}
        finally{busy=false;Update();}
    }

    private static int LastPageOffset(int count)=>count<=0?0:(count-1)/LibraryPageQuery.MaxLimit*LibraryPageQuery.MaxLimit;

    private async Task LoadPageAsync(int at,string text)
    {
        int version=searchVersion;string requested=text.Trim();bool applied=false;
        await ExecuteAsync(async ct=>{
            loaded=false;list.ItemsSource=null;status.Text="Reading library clips…";
            var page=await read(new(at,LibraryPageQuery.MaxLimit,requested,true,false),ct);
            ct.ThrowIfCancellationRequested();
            // A shrinking library may invalidate the last page. Recover once,
            // never loop or load the entire library to find a usable boundary.
            if(at>0&&at>=page.Total&&page.Total>0)
            {
                at=LastPageOffset(page.Total);
                page=await read(new(at,LibraryPageQuery.MaxLimit,requested,true,false),ct);
                ct.ThrowIfCancellationRequested();
            }
            if(version!=searchVersion)return;
            if(page.Total<0||page.Items.Length>LibraryPageQuery.MaxLimit)throw new InvalidDataException("Invalid library page.");
            offset=page.Total==0?0:at;query=requested;total=page.Total;
            list.ItemsSource=page.Items.Select(ToChoice).ToArray();loaded=true;applied=true;
            status.Text=page.Items.Length==0?(total>0?"No clips on this page. Search again to refresh the library.":
                requested.Length==0?"No library clips available.":"No matching library clips. Clear search to browse all clips."):
                $"{at+1:N0}–{at+page.Items.Length:N0} of {total:N0} clips{(requested.Length==0?"":$" matching “{requested}”")}.";
        },"Could not read library clips. Search again to retry.");
        if(version!=searchVersion)status.Text="Search changed. Press Enter or Search to show matching clips.";
        if(applied&&IsExpanded){search.Focus();search.SelectAll();}
    }

    private async Task AddSelectedAsync()
    {
        // Capture the exact currently selected page entries in displayed order.
        var ids=list.Items.Cast<Choice>().Where(c=>list.SelectedItems.Contains(c)).Select(c=>c.Id).ToArray();
        if(ids.Length==0)return;
        bool completed=false;
        await ExecuteAsync(async ct=>{
            status.Text=$"Adding {ids.Length:N0} chosen clips…";
            int count=await add(ids,ct);
            list.UnselectAll();status.Text=$"{count:N0} clips added to the project order.";completed=true;
        },"Add incomplete. Reopen the project to verify completed changes before retrying.");
        if(completed&&IsExpanded)list.Focus();
    }
}
