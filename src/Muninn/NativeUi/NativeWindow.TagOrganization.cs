using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using Muninn.Gallery;
using Muninn.Library;
using Muninn.Web;

namespace Muninn.NativeUi;

public partial class NativeWindow
{
    private static ComboBox OrganizationColorPicker(string id,string label)
    {
        // Show the color itself next to its name; the choice converts to its label for type-ahead and readers.
        var row=new FrameworkElementFactory(typeof(DockPanel));
        row.AppendChild(OrganizationSwatch(new Binding(nameof(TagColorChoice.Hex)){TargetNullValue=Brushes.Transparent}));
        var text=new FrameworkElementFactory(typeof(TextBlock));text.SetBinding(TextBlock.TextProperty,new Binding(nameof(TagColorChoice.Label)));row.AppendChild(text);
        var picker=new ComboBox{ItemsSource=TagPalette.Choices,ItemTemplate=new DataTemplate{VisualTree=row},SelectedIndex=0,MinHeight=34,ToolTip=label};
        Auto(picker,id,label);return picker;
    }
    private static void SelectOrganizationColor(ComboBox picker,string? hex)=>
        picker.SelectedItem=TagPalette.Choices.FirstOrDefault(c=>c.Hex==hex)??TagPalette.Choices[0];
    private static string? ChosenOrganizationColor(ComboBox picker)=>
        (picker.SelectedItem as TagColorChoice??TagPalette.Choices[0]).Hex;

    // Main owns Gallery chrome/refresh. Capture exactly once for both initial and
    // offset-correction queries; other consumers retain the unfiltered overload.
    private LibraryTagDefinition[] galleryTagDefinitions=[];
    private bool galleryMatchAllTags=true;
    private Button? galleryTagFilterButton;
    private (GalleryTagFilter[] Tags,bool MatchAll) CaptureGalleryTagFilters()=>
        (galleryTagDefinitions.Select(t=>new GalleryTagFilter(t.Id,t.Name)).ToArray(),galleryMatchAllTags);

    private void ResetGalleryTagFilters()
    {
        galleryTagDefinitions=[];galleryMatchAllTags=true;UpdateGalleryTagFilterButton();
    }
    private Button CreateGalleryTagFilterButton()
    {
        galleryTagFilterButton??=Btn(OrganizeText.Get("filter.button"),async()=>await ShowGalleryTagFilterAsync(),"tag","SmallTextActionButton",26,"GalleryTagFilter");
        UpdateGalleryTagFilterButton();return galleryTagFilterButton;
    }
    private void UpdateGalleryTagFilterButton()
    {
        if(galleryTagFilterButton is not {} button)return;
        string label=galleryTagDefinitions.Length==0?OrganizeText.Get("filter.button"):OrganizeText.Plural(galleryMatchAllTags?"filter.button.all":"filter.button.any",galleryTagDefinitions.Length);
        if(button.Content is StackPanel panel)
        {
            var text=panel.Children.OfType<TextBlock>().SingleOrDefault();
            if(text!=null)text.Text=label;
        }
        else button.Content=label;
        Auto(button,"GalleryTagFilter",label);
        button.ToolTip=galleryTagDefinitions.Length==0?OrganizeText.Get("filter.button.tip"):string.Join(", ",galleryTagDefinitions.Select(FilterTagLabel));
        button.IsEnabled=libraryReady&&!libraryMutation&&!session.MutationActive;
    }
    private string FilterTagLabel(LibraryTagDefinition tag)=>
        tag.GameId==null?OrganizeText.Format("tags.row.global",tag.Name):OrganizeText.Format("tags.row.game",tag.Name,OrganizationGameName(tag.GameId));

    private async Task ShowGalleryTagFilterAsync()
    {
        if(closed||!IsGallery||!libraryReady||libraryMutation||session.MutationActive||activeOverlay!=null)return;
        // Read before editing: an unavailable index must not become an empty
        // selection or silently erase the currently applied filter.
        var baseFilter=filter=="favorites"?"all":filter;var baseValue=filterValue;
        LibraryTagDefinition[] available,all;
        try
        {
            available=await session.AvailableGalleryTagsAsync(baseFilter,baseValue,lifetime.Token);
            all=await session.TagsAsync(lifetime.Token);
        }
        catch(OperationCanceledException){return;}
        catch(Exception ex){Log.Failure(DiagnosticCategory.Library,"Tag filters unavailable",ex);Notify(OrganizeText.Get("filter.unavailable"));return;}
        if(closed||!IsGallery||filterValue!=baseValue||(filter=="favorites"?"all":filter)!=baseFilter||activeOverlay!=null)return;
        var byId=all.ToDictionary(t=>t.Id);
        var chosen=galleryTagDefinitions.Where(t=>byId.ContainsKey(t.Id)).Select(t=>byId[t.Id]).ToDictionary(t=>t.Id);
        bool matchAll=galleryMatchAllTags;
        var scopes=OrganizationScopes(new(0,[],0),all.Select(t=>t.GameId),null,OrganizeText.Get("tags.kind.global"));
        // Active tags open first, then shared ones, then each game together.
        var options=available.Concat(chosen.Values).DistinctBy(t=>t.Id).OrderByDescending(t=>chosen.ContainsKey(t.Id)).ThenBy(t=>t.GameId!=null)
            .ThenBy(t=>ScopeLabel(scopes,t.GameId),StringComparer.CurrentCultureIgnoreCase).ThenBy(t=>t.Name,StringComparer.CurrentCultureIgnoreCase).ThenBy(t=>t.Id).ToArray();
        // Library totals only describe the unrestricted view; elsewhere they would mislead.
        string text=Search.Text;bool favorite=favoritesOnly||filter=="favorites";
        var totals=baseFilter=="all"&&!favorite&&string.IsNullOrWhiteSpace(text)&&summary.Available
            ?summary.NativeTags.ToDictionary(t=>t.Id,t=>t.Count):null;
        using var counting=CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
        var counted=Task.CompletedTask;
        var accepted=await ShowInWindowOverlayAsync(OrganizeText.Get("filter.title"),560,overlay=>{
            var layout=new LibraryDialogLayout("GalleryTagFilter");
            OrganizationHeading(layout,"filter",OrganizeText.Get("filter.title"),OrganizeText.Get("filter.intro"));
            var labels=FolderSection(layout.Body,OrganizeText.Get("filter.available"),"","GalleryTagChoicesCard");
            var choices=new StackPanel();
            var search=OrganizationSearch(labels,"GalleryTagSearch",OrganizeText.Get("filter.search"));
            labels.Children.Add(choices);
            var behavior=FolderSection(layout.Body,OrganizeText.Get("filter.match"),"","GalleryTagMatchCard");
            var mode=new CheckBox{IsChecked=matchAll,MinHeight=32,Content=OrganizationHint(OrganizeText.Get("filter.matchall"),13,"Fg1")};
            Auto(mode,"GalleryTagMatchAll",OrganizeText.Get("filter.matchall"));behavior.Children.Add(mode);
            var meaning=OrganizationHint("");
            System.Windows.Automation.AutomationProperties.SetAutomationId(meaning,"GalleryTagMatchMeaning");behavior.Children.Add(meaning);
            var count=OrganizationStatus("GalleryTagSelectedCount");
            var result=OrganizationStatus("GalleryTagMatchCount");
            var summaryLine=new WrapPanel();Append(summaryLine,count);Append(summaryLine,result,10);layout.Finish(summaryLine);
            CancellationTokenSource? pending=null;
            // The same query Gallery will run, so the preview matches what Apply shows.
            async Task CountAsync(Task prior,CancellationTokenSource mine)
            {
                try
                {
                    await prior;await Task.Delay(200,mine.Token);
                    var tags=chosen.Values.OrderBy(t=>t.Id).Select(t=>new GalleryTagFilter(t.Id,t.Name)).ToArray();
                    int matching=await session.MatchCountAsync(text,favorite,baseFilter,baseValue,tags,matchAll,mine.Token);
                    if(mine.IsCancellationRequested)return;
                    result.Text=OrganizeText.Plural("filter.result",matching);
                }
                catch(OperationCanceledException){}
                catch(Exception ex){Log.Failure(DiagnosticCategory.Library,"Tag filter preview unavailable",ex);}
                finally{if(ReferenceEquals(pending,mine))pending=null;mine.Dispose();}
            }
            void Changed()
            {
                count.Text=chosen.Count==0?OrganizeText.Get("filter.count.none"):OrganizeText.Plural("filter.count",chosen.Count);
                meaning.Text=OrganizeText.Get(matchAll?"filter.meaning.all":"filter.meaning.any");
                pending?.Cancel();result.Text="";
                if(chosen.Count==0)return;
                var mine=pending=CancellationTokenSource.CreateLinkedTokenSource(counting.Token);counted=CountAsync(counted,mine);
            }
            CheckBox Choice(LibraryTagDefinition tag)
            {
                string kind=ScopeLabel(scopes,tag.GameId),total=totals==null?"":OrganizeText.Plural("organize.clips",totals.GetValueOrDefault(tag.Id));
                var row=new DockPanel();
                var dot=new Border{Width=10,Height=10,CornerRadius=new CornerRadius(5),BorderThickness=new Thickness(1),Margin=new Thickness(2,0,10,0),
                    VerticalAlignment=VerticalAlignment.Center,Background=tag.Color is {} hex&&TagPalette.Valid(hex)?B(hex):Brushes.Transparent};
                Res(dot,Border.BorderBrushProperty,"Fg3");DockPanel.SetDock(dot,Dock.Left);row.Children.Add(dot);
                var clipCount=T(total,12,"Fg2");clipCount.Margin=new Thickness(10,0,0,0);DockPanel.SetDock(clipCount,Dock.Right);row.Children.Add(clipCount);
                var lines=new StackPanel();lines.Children.Add(OrganizationHint(tag.Name,13,"Fg1"));lines.Children.Add(OrganizationHint(kind));row.Children.Add(lines);
                var check=new CheckBox{Content=row,IsChecked=chosen.ContainsKey(tag.Id),MinHeight=40,HorizontalContentAlignment=HorizontalAlignment.Stretch,VerticalContentAlignment=VerticalAlignment.Center,Margin=new Thickness(0,2,0,2)};
                Auto(check,"GalleryTagChoice:"+tag.Id,string.Join(", ",new[]{tag.Name,kind,total}.Where(part=>part.Length>0)));
                check.Click+=(_,_)=>{if(check.IsChecked==true)chosen[tag.Id]=tag;else chosen.Remove(tag.Id);Changed();};
                return check;
            }
            void Populate()
            {
                choices.Children.Clear();
                foreach(var tag in options.Where(t=>OrganizationMatches(search.Text,t.Name,ScopeLabel(scopes,t.GameId))))choices.Children.Add(Choice(tag));
                if(choices.Children.Count==0)choices.Children.Add(OrganizationHint(OrganizeText.Get(options.Length==0?"filter.empty":"filter.nomatch")));
            }
            mode.Click+=(_,_)=>{matchAll=mode.IsChecked==true;Changed();};
            search.TextChanged+=(_,_)=>Populate();
            search.PreviewKeyDown+=(_,e)=>{
                if(e.Key is not (Key.Down or Key.Enter))return;
                var visible=choices.Children.OfType<CheckBox>().ToArray();
                if(e.Key==Key.Down&&visible.Length>0){e.Handled=true;visible[0].Focus();}
                // Enter picks an unambiguous result, so typing a full name is enough.
                else if(e.Key==Key.Enter&&visible.Length==1)
                {
                    e.Handled=true;visible[0].IsChecked=visible[0].IsChecked!=true;visible[0].RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
                }
            };
            Append(layout.Actions,Btn(OrganizeText.Get("filter.clear"),()=>{chosen.Clear();Populate();Changed();},null,"GhostButton",32,"GalleryClearTags"));
            Append(layout.Actions,Btn(OrganizeText.Get("organize.cancel"),()=>overlay.RequestDismiss(false),null,"GhostButton",32,"GalleryCancelTags"),6);
            Append(layout.Actions,Btn(OrganizeText.Get("filter.apply"),overlay.Complete,null,"PrimaryButton",32,"GalleryApplyTags"),6);
            Populate();Changed();overlay.InitialFocus=search;overlay.AllowOutsideDismiss=()=>true;return layout.Root;
        },galleryTagFilterButton,contentOwnsScroll:true);
        counting.Cancel();await counted;
        if(accepted!=true||closed||!IsGallery)return;
        galleryTagDefinitions=chosen.Values.OrderBy(t=>t.Id).ToArray();galleryMatchAllTags=matchAll;
        offset=0;selection.Clear();UpdateGalleryTagFilterButton();
        await RefreshAsync(false);
    }

    // Called after a successful definition read. Retain choices if the read
    // fails; identity is never replaced by a same-named tag from another scope.
    private async Task ReconcileGalleryTagFiltersAsync(CancellationToken ct)
    {
        if(galleryTagDefinitions.Length==0)return;
        var definitions=(await session.TagsAsync(ct)).ToDictionary(t=>t.Id);
        galleryTagDefinitions=galleryTagDefinitions.Where(t=>definitions.ContainsKey(t.Id)).Select(t=>definitions[t.Id]).ToArray();
        UpdateGalleryTagFilterButton();
    }

    // Main card seam: replace only the old display-name tag loop, preserving
    // card height/layout. Scoped same-name definitions retain distinct colors.
    private void AppendGalleryOrganizationBadges(StackPanel panel,ClipDto clip)
    {
        void Badge(string label,string? color,string tooltip)
        {
            var text=T(label,12,"Fg2");text.ToolTip=tooltip;
            if(color!=null&&TagPalette.Valid(color))
            {
                var fill=new SolidColorBrush((Color)ColorConverter.ConvertFromString(color));fill.Freeze();
                text.Foreground=Brushes.Black;
                var badge=new Border{Background=fill,CornerRadius=new CornerRadius(4),Padding=new Thickness(4,0,4,0),Child=text,ToolTip=tooltip};
                Append(panel,badge,panel.Children.Count==0?0:6);
            }
            else Append(panel,text,panel.Children.Count==0?0:6);
        }
        if(clip.FolderDefinition is {} folder)
            Badge(folder.Name,folder.Color,folder.GameId==null?OrganizeText.Format("badge.folder.global",folder.Name):OrganizeText.Format("tags.row.game",folder.Name,OrganizationGameName(folder.GameId)));
        foreach(var tag in clip.TagDefinitions.Take(12))
            Badge("#"+tag.Name,tag.Color,FilterTagLabel(tag));
        foreach(var tag in clip.Tags.Where(name=>!clip.TagDefinitions.Any(t=>string.Equals(t.Name,name,StringComparison.OrdinalIgnoreCase))).Take(Math.Max(0,12-clip.TagDefinitions.Count)))
            Badge("#"+tag,null,tag);
    }
}
