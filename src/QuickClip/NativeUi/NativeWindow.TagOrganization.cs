using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using QuickClip.Gallery;
using QuickClip.Library;
using QuickClip.Web;

namespace QuickClip.NativeUi;

public partial class NativeWindow
{
    private static ComboBox OrganizationColorPicker(string id,string label)
    {
        var picker=new ComboBox{ItemsSource=TagPalette.Choices,DisplayMemberPath="Label",SelectedIndex=0,Margin=new Thickness(0,0,0,6),ToolTip=label};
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
        galleryTagFilterButton??=Btn("Tags",async()=>await ShowGalleryTagFilterAsync(),"tag","SmallTextActionButton",26,"GalleryTagFilter");
        UpdateGalleryTagFilterButton();return galleryTagFilterButton;
    }
    private void UpdateGalleryTagFilterButton()
    {
        if(galleryTagFilterButton is not {} button)return;
        string label=galleryTagDefinitions.Length==0?"Tags":$"Tags ({galleryTagDefinitions.Length} {(galleryMatchAllTags?"all":"any")})";
        if(button.Content is StackPanel panel)
        {
            var text=panel.Children.OfType<TextBlock>().SingleOrDefault();
            if(text!=null)text.Text=label;
        }
        else button.Content=label;
        Auto(button,"GalleryTagFilter",label);
        button.ToolTip=galleryTagDefinitions.Length==0?"Filter by one or more tags":string.Join(", ",galleryTagDefinitions.Select(FilterTagLabel));
        button.IsEnabled=libraryReady&&!libraryMutation&&!session.MutationActive;
    }
    private static string FilterTagLabel(LibraryTagDefinition tag)=>
        tag.Name+(tag.GameId==null?" (global)":" ("+tag.GameId+")");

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
        catch(Exception ex){Log.Failure(DiagnosticCategory.Library,"Tag filters unavailable",ex);Notify("Tag filters unavailable. Current filters retained.");return;}
        if(closed||!IsGallery||filterValue!=baseValue||(filter=="favorites"?"all":filter)!=baseFilter||activeOverlay!=null)return;
        var byId=all.ToDictionary(t=>t.Id);
        var chosen=galleryTagDefinitions.Where(t=>byId.ContainsKey(t.Id)).Select(t=>byId[t.Id]).ToDictionary(t=>t.Id);
        bool matchAll=galleryMatchAllTags;
        var options=available.Concat(chosen.Values).DistinctBy(t=>t.Id).OrderBy(FilterTagLabel,StringComparer.CurrentCultureIgnoreCase).ThenBy(t=>t.Id).ToArray();
        var accepted=await ShowInWindowOverlayAsync("Filter by tags",560,overlay=>{
            var layout=new LibraryDialogLayout("GalleryTagFilter");
            layout.Header.Children.Add(T("Filter by tags",20,"Fg1",true));
            var description=T("Choose labels available in this Gallery view. Game and global tags keep their separate identities.",13,"Fg2");
            description.TextWrapping=TextWrapping.Wrap;layout.Header.Children.Add(description);
            var behavior=FolderSection(layout.Body,"Match labels","Filter clips without changing their labels or files.","GalleryTagMatchCard");
            var mode=new CheckBox{IsChecked=matchAll,MinHeight=32,Margin=new Thickness(0,0,0,6)};
            var modeLabel=T("Require every selected tag",13,"Fg1");modeLabel.TextWrapping=TextWrapping.Wrap;mode.Content=modeLabel;
            Auto(mode,"GalleryTagMatchAll","Require every selected tag");behavior.Children.Add(mode);
            var meaning=T("",12,"Fg2");meaning.TextWrapping=TextWrapping.Wrap;
            Auto(meaning,"GalleryTagMatchMeaning","Tag matching rule");behavior.Children.Add(meaning);
            void UpdateMeaning()=>meaning.Text=matchAll?"Show clips with every selected tag. Uncheck to include clips with any selected tag.":"Show clips with at least one selected tag. Check to require every selected tag.";
            mode.Click+=(_,_)=>{matchAll=mode.IsChecked==true;UpdateMeaning();};
            var labels=FolderSection(layout.Body,"Available tags","Search by label or scope. Selection stays checked when hidden by search.","GalleryTagChoicesCard");
            var search=new TextBox{MinHeight=34,Margin=new Thickness(0,0,0,8)};
            Auto(search,"GalleryTagSearch","Search available tags and scopes");FolderField(labels,"Search tags",search);
            var choices=new StackPanel();
            labels.Children.Add(choices);
            var count=T("",12,"Fg2");count.TextWrapping=TextWrapping.Wrap;
            Auto(count,"GalleryTagSelectedCount","Selected tag count");layout.Finish(count);
            System.Windows.Automation.AutomationProperties.SetLiveSetting(count,System.Windows.Automation.AutomationLiveSetting.Polite);
            void UpdateCount()=>count.Text=$"{chosen.Count} tag(s) selected"+(chosen.Count==0?" · no tag restriction":"");
            void Populate()
            {
                choices.Children.Clear();
                foreach(var tag in options.Where(t=>FilterTagLabel(t).Contains(search.Text.Trim(),StringComparison.OrdinalIgnoreCase)))
                {
                    var label=T(FilterTagLabel(tag),13,"Fg1");label.TextWrapping=TextWrapping.Wrap;
                    var check=new CheckBox{Content=label,IsChecked=chosen.ContainsKey(tag.Id),MinHeight=32,HorizontalContentAlignment=HorizontalAlignment.Stretch,Margin=new Thickness(0,3,0,3)};
                    Auto(check,"GalleryTagChoice:"+tag.Id,FilterTagLabel(tag));
                    check.Click+=(_,_)=>{if(check.IsChecked==true)chosen[tag.Id]=tag;else chosen.Remove(tag.Id);UpdateCount();};
                    choices.Children.Add(check);
                }
                if(choices.Children.Count==0)
                {
                    var empty=T(options.Length==0?"No tags available in this view.":"No matching tags. Try another label or scope.",12,"Fg2");
                    empty.TextWrapping=TextWrapping.Wrap;choices.Children.Add(empty);
                }
                UpdateCount();
            }
            search.TextChanged+=(_,_)=>Populate();
            Append(layout.Actions,Btn("Clear tags",()=>{chosen.Clear();Populate();},null,"GhostButton",32,"GalleryClearTags"));
            Append(layout.Actions,Btn("Cancel",()=>overlay.RequestDismiss(false),null,"GhostButton",32,"GalleryCancelTags"),6);
            Append(layout.Actions,Btn("Apply",overlay.Complete,null,"PrimaryButton",32,"GalleryApplyTags"),6);
            Populate();UpdateMeaning();overlay.InitialFocus=search;overlay.AllowOutsideDismiss=()=>true;return layout.Root;
        },galleryTagFilterButton,contentOwnsScroll:true);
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
            Badge(folder.Name,folder.Color,folder.Name+(folder.GameId==null?" (global folder)":" ("+folder.GameId+")"));
        foreach(var tag in clip.TagDefinitions.Take(12))
            Badge("#"+tag.Name,tag.Color,FilterTagLabel(tag));
        foreach(var tag in clip.Tags.Where(name=>!clip.TagDefinitions.Any(t=>string.Equals(t.Name,name,StringComparison.OrdinalIgnoreCase))).Take(Math.Max(0,12-clip.TagDefinitions.Count)))
            Badge("#"+tag,null,tag);
    }
}