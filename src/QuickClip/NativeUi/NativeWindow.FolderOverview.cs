using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using QuickClip.Web;

namespace QuickClip.NativeUi;

public partial class NativeWindow
{
    private FrameworkElement FolderArtwork(NativeDiskFacet disk,string fallback)=>GameFolderArtwork(disk.Games,fallback);

    private FrameworkElement GameFolderArtwork(IReadOnlyList<NativeFolderGame> identities,string fallback)
    {
        var panel=new Grid{Width=18,Height=18,VerticalAlignment=VerticalAlignment.Center,IsHitTestVisible=false};
        var games=identities.Take(2).ToArray();
        if(games.Length==0)
        {
            panel.Children.Add(Glyph(fallback,16,"Fg3"));return panel;
        }
        // A static two-icon stack communicates a shared folder without
        // timers, animation, or recurring artwork work. Exact ID wins.
        for(int i=0;i<games.Length;i++)
        {
            var game=games[i];double size=games.Length==1?16:13;
            var host=new Border{Width=size,Height=size,CornerRadius=new CornerRadius(3),
                HorizontalAlignment=games.Length==1?HorizontalAlignment.Center:i==0?HorizontalAlignment.Left:HorizontalAlignment.Right,
                VerticalAlignment=games.Length==1?VerticalAlignment.Center:i==0?VerticalAlignment.Top:VerticalAlignment.Bottom,
                Child=Glyph(GalleryIdentityGlyph(game.Name,game.Id,fallback),size,"Fg2"),ClipToBounds=true};
            Res(host,Border.BackgroundProperty,"Sunken");
            panel.Children.Add(host);
            AttachGalleryGameArtwork(host,game.Name,game.Id);
        }
        panel.ToolTip=string.Join(" · ",identities.Select(g=>g.Name));
        return panel;
    }

    private NativeDiskFacet? SelectedDiskFolder()=>filter is "physical-folder" or "disk-folder"
        ?summary.NativeDiskFolders.FirstOrDefault(f=>f.Id==filterValue):null;

    private void AddFolderOverviewRow(List<NativeGalleryRow> rows,double width,int columns)
    {
        if(SelectedDiskFolder() is not {} folder)return;
        var children=summary.NativeDiskFolders.Where(f=>f.ParentId==folder.Id).OrderBy(f=>f.Name,StringComparer.OrdinalIgnoreCase).ToArray();
        double share=summary.Total==0?0:100d*folder.Count/summary.Total;
        string facts=$"{folder.Count:N0} clips  ·  {Bytes(folder.IndexedBytes)} indexed file size  ·  {share:0.#}% of library";
        if(folder.ManifestCount>0)facts+="  ·  shared replay backing excluded";
        // Include the child list in the row signature so changed counts and
        // names recreate only this row, not every existing date/card row.
        string meta=facts+"\n"+string.Join("\n",children.Select(c=>$"{c.Id}:{c.Name}:{c.Count}"))+
            "\n"+string.Join("\n",folder.Games.Select(g=>$"{g.Id}:{g.Name}:{g.Count}"));
        rows.Add(new(this,"folder-overview",folder.Id,meta,[],width,118+(children.Length>0?38:0)+(folder.Games.Length>0?38:0),columns));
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
        var facts=T(row.Meta.Split('\n')[0],13,"Fg1",true);facts.TextWrapping=TextWrapping.Wrap;body.Children.Add(facts);
        PresentFolderBacking(body);
        var path=T(folder.Directory,11,"Fg2");path.ToolTip=folder.Directory;path.Margin=new Thickness(0,3,0,5);body.Children.Add(path);
        var children=summary.NativeDiskFolders.Where(f=>f.ParentId==folder.Id).OrderBy(f=>f.Name,StringComparer.OrdinalIgnoreCase).ToArray();
        if(children.Length>0)
        {
            var chips=H();
            foreach(var child in children)
            {
                string breadcrumb=folder.Depth==0?child.Name:filterLabel+" / "+child.Name;
                var button=Btn($"{child.Name} · {child.Count:N0}",()=>SelectFilter("physical-folder",child.Id,breadcrumb),
                    "folder","StandardButton",28,"FolderChild:"+child.Id);
                button.ToolTip=child.Directory;button.Margin=new Thickness(0,0,6,0);chips.Children.Add(button);
            }
            var scroll=new ScrollViewer{Content=chips,HorizontalScrollBarVisibility=ScrollBarVisibility.Auto,
                VerticalScrollBarVisibility=ScrollBarVisibility.Disabled,Focusable=false};
            body.Children.Add(scroll);
        }
        if(folder.Games.Length>0)
        {
            var identities=H();
            var caption=T("Recorded as:",11,"Fg2");caption.VerticalAlignment=VerticalAlignment.Center;Append(identities,caption,0);
            foreach(var game in folder.Games)
            {
                string key=game.Id==null?"game-legacy":"game-id",value=game.Id??game.Name;
                var button=Btn(game.Name,()=>SelectFilter(key,value,game.Name),GalleryIdentityGlyph(game.Name,game.Id,"pad"),"GhostButton",28,"FolderIdentity:"+value);
                button.ToolTip="Open this capture identity across all folders, including its library labels.";
                Append(identities,button,6);
            }
            body.Children.Add(new ScrollViewer{Content=identities,HorizontalScrollBarVisibility=ScrollBarVisibility.Auto,
                VerticalScrollBarVisibility=ScrollBarVisibility.Disabled,Focusable=false});
        }
        return card;
    }
}
