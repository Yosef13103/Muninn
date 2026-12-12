using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using QuickClip.Web;

namespace QuickClip.NativeUi;

public partial class NativeWindow
{
    /// <summary>
    /// One meaningful sidebar icon per physical folder. Nested folders stay
    /// folders. A game folder shows real artwork only for its single capture
    /// identity, or the one identity named exactly like the folder; mixed or
    /// ambiguous folders keep the fallback glyph instead of a guessed game.
    /// </summary>
    private FrameworkElement FolderArtwork(NativeDiskFacet disk,string fallback)
    {
        if(disk.Depth!=1)return GameFolderArtwork(null,fallback);
        var named=disk.Games.Where(g=>string.Equals(g.Name,disk.Name,StringComparison.OrdinalIgnoreCase)).Take(2).ToArray();
        var identity=disk.Games.Length==1?disk.Games[0]:named.Length==1?named[0]:null;
        return GameFolderArtwork(identity,identity==null?GalleryIdentityGlyph(disk.Name,null,fallback):fallback);
    }

    private FrameworkElement GameFolderArtwork(NativeFolderGame? game,string fallback)
    {
        var panel=new Grid{Width=18,Height=18,VerticalAlignment=VerticalAlignment.Center,IsHitTestVisible=false};
        if(game==null){panel.Children.Add(Glyph(fallback,16,"Fg3"));return panel;}
        // Desktop and Discord keep their built-in glyphs; catalogue games load
        // artwork by exact ID, or by a display name only when it is unique.
        var host=new Border{Width=16,Height=16,CornerRadius=new CornerRadius(3),HorizontalAlignment=HorizontalAlignment.Center,
            VerticalAlignment=VerticalAlignment.Center,Child=Glyph(GalleryIdentityGlyph(game.Name,game.Id,fallback),16,"Fg2"),ClipToBounds=true};
        Res(host,Border.BackgroundProperty,"Sunken");
        panel.Children.Add(host);
        AttachGalleryGameArtwork(host,game.Name,game.Id);
        return panel;
    }

    private NativeDiskFacet? SelectedDiskFolder()=>filter is "physical-folder" or "disk-folder"
        ?summary.NativeDiskFolders.FirstOrDefault(f=>f.Id==filterValue):null;

    private void AddFolderOverviewRow(List<NativeGalleryRow> rows,double width,int columns)
    {
        if(SelectedDiskFolder() is not {} folder)return;
        double share=summary.Total==0?0:100d*folder.Count/summary.Total;
        string facts=$"{folder.Count:N0} clips  ·  {Bytes(folder.IndexedBytes)} indexed file size  ·  {share:0.#}% of library";
        if(folder.ManifestCount>0)facts+="  ·  shared replay backing excluded";
        // Include the breadcrumb chain in the row signature so renamed
        // ancestors recreate only this row, not every existing date/card row.
        string meta=facts+"\n"+string.Join("\n",FolderCrumbs(folder).Select(c=>$"{c.Folder.Id}:{c.Label}:{c.Breadcrumb}"));
        rows.Add(new(this,"folder-overview",folder.Id,meta,[],width,146,columns));
    }

    /// <summary>
    /// Physical ancestry of the selected folder, root game first, with the
    /// same labels and filter breadcrumbs as the sidebar entries (including
    /// the library-root suffix that separates duplicate game folder names).
    /// The sidebar always opens the selected branch, so the chain is visible.
    /// </summary>
    private (NativeDiskFacet Folder,string Label,string Breadcrumb)[] FolderCrumbs(NativeDiskFacet folder)
    {
        if(filter!="physical-folder"||folder.Depth<1)return [(folder,folder.Name,folder.Name)];
        var byId=summary.NativeDiskFolders.ToDictionary(f=>f.Id,StringComparer.Ordinal);
        var chain=new HashSet<string>(StringComparer.Ordinal);
        for(NativeDiskFacet? f=folder;f is {Depth:>=1};f=f.ParentId==null?null:byId.GetValueOrDefault(f.ParentId))chain.Add(f.Id);
        var crumbs=VisiblePhysicalGameFolders().Where(x=>chain.Contains(x.Folder.Id)).OrderBy(x=>x.Folder.Depth).ToArray();
        return crumbs.Length>0&&crumbs[^1].Folder.Id==folder.Id?crumbs:[(folder,folder.Name,folder.Name)];
    }

    private FrameworkElement FolderBreadcrumb(NativeDiskFacet folder)
    {
        var crumbs=FolderCrumbs(folder);
        var bar=new DockPanel{LastChildFill=true,Margin=new Thickness(0,0,0,4),Height=24};
        Auto(bar,"FolderBreadcrumb",string.Join(" › ",crumbs.Select(c=>c.Label)));
        // Ancestors share a bounded width budget so the current folder keeps
        // the remaining space in narrow layouts; long names trim with a tooltip.
        double max=crumbs.Length>1?Math.Clamp(480d/(crumbs.Length-1),56,200):0;
        foreach(var item in crumbs[..^1])
        {
            var text=T(item.Label,13,"Fg2");
            var crumb=new Button{Content=text,Height=24,MinHeight=0,MinWidth=0,MaxWidth=max,Padding=new Thickness(4,0,4,0),
                VerticalAlignment=VerticalAlignment.Center,ToolTip=item.Folder.Directory};
            if(TryFindResource("TextActionButton") is Style style)crumb.Style=style;
            text.SetBinding(TextBlock.ForegroundProperty,new System.Windows.Data.Binding(nameof(Control.Foreground)){Source=crumb});
            crumb.Click+=(_,_)=>SelectFilter("physical-folder",item.Folder.Id,item.Breadcrumb);
            Auto(crumb,"FolderCrumb:"+item.Folder.Id,"Open "+item.Label);
            DockPanel.SetDock(crumb,Dock.Left);bar.Children.Add(crumb);
            var separator=T("›",13,"Fg3");separator.Margin=new Thickness(2,0,2,0);
            DockPanel.SetDock(separator,Dock.Left);bar.Children.Add(separator);
        }
        var current=T(crumbs[^1].Label,13,"Fg1",true);current.Margin=new Thickness(4,0,0,0);current.ToolTip=folder.Directory;
        Auto(current,"FolderCrumbCurrent",crumbs[^1].Label);
        bar.Children.Add(current);
        return bar;
    }

    private FrameworkElement RenderFolderOverview(NativeGalleryRow row)
    {
        var card=Surface("Raised",10);
        card.Margin=new Thickness(0,4,12,8);card.Padding=new Thickness(12,8,12,8);
        card.BorderThickness=new Thickness(1);Res(card,Border.BorderBrushProperty,"Line");
        var body=new StackPanel();card.Child=body;
        var folder=summary.NativeDiskFolders.FirstOrDefault(f=>f.Id==row.Label);
        if(folder==null)return card;
        Auto(card,"GalleryFolderOverview","Folder summary");
        body.Children.Add(FolderBreadcrumb(folder));
        var facts=T(row.Meta.Split('\n')[0],13,"Fg1");facts.TextWrapping=TextWrapping.Wrap;body.Children.Add(facts);
        PresentFolderBacking(body);
        var path=T(folder.Directory,11,"Fg2");path.ToolTip=folder.Directory;path.Margin=new Thickness(0,3,0,5);body.Children.Add(path);
        return card;
    }
}
