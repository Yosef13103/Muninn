using System.Windows;
using System.Windows.Controls;
using QuickClip.Library;

namespace QuickClip.NativeUi;

public partial class NativeWindow
{
    private NativeShellStorageFeed? shellStorageFeed;
    private StackPanel? storageFooter;
    private TextBlock? footerClips,footerFree,footerPath,footerLegend;
    private Grid? footerBar;
    private readonly NativeShellActivity shellActivity = new();

    private void AddStorageFooter()
    {
        if (storageFooter == null)
        {
            storageFooter = new StackPanel { Margin = new Thickness(0,4,0,0) };
            Auto(storageFooter,"LibraryStorageFooter","Recording volume storage");
            footerClips = T("Clips · measuring",12,"Fg2");
            footerFree = T("Free space · measuring",12,"Fg2");
            footerBar = new Grid { Height = 7, Margin = new Thickness(0,7,0,5), ClipToBounds = true };
            foreach (string ink in new[]{"Accent","Line2","Ok"})
            {
                footerBar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1,GridUnitType.Star) });
                var segment = new Border();
                Res(segment,Border.BackgroundProperty,ink);
                Grid.SetColumn(segment,footerBar.Children.Count);
                footerBar.Children.Add(segment);
            }
            footerLegend=T("Allocation not measured",10,"Fg3");footerLegend.TextWrapping=TextWrapping.Wrap;
            footerPath=T("",10,"Fg3");footerPath.TextTrimming=TextTrimming.CharacterEllipsis;
            Auto(footerClips,"StorageClipBytes","Public clip bytes");
            Auto(footerFree,"StorageFreeBytes","Recording volume free space");
            Auto(footerBar,"StorageCapacityBar","Volume allocation estimate");
            Auto(footerPath,"StorageDestination","Recording destination");
            storageFooter.Children.Add(footerClips);storageFooter.Children.Add(footerFree);
            storageFooter.Children.Add(footerBar);storageFooter.Children.Add(footerLegend);storageFooter.Children.Add(footerPath);
            ApplyStorageFooter(null,AppSettings.Current.ClipsFolder);
        }
        SideFoot.Children.Add(storageFooter);
    }

    internal void ApplyStorageFooter(ShellStorageValue? value,string destination)
    {
        if(footerClips==null||footerFree==null||footerBar==null||footerPath==null||footerLegend==null)return;
        var clips=value?.Clips;
        var volume=value?.Volume;
        footerClips.Text=clips?.LogicalBytes is long bytes
            ? "Clips · "+(clips.Partial?"at least ":"")+Bytes(bytes)+" · "+clips.Files.ToString("N0")+" files"
            : "Clips · "+(value==null?"measuring":"unavailable");
        footerFree.Text=volume==null?"Free space · "+(value==null?"measuring":"unavailable")
            : $"{Bytes(volume.FreeBytes)} free · {volume.FreeFraction:P0}";
        footerPath.Text=destination;
        footerPath.ToolTip=destination;
        var split=StorageSplit(value);
        footerBar.ColumnDefinitions[0].Width=new GridLength(split.Clips,GridUnitType.Star);
        footerBar.ColumnDefinitions[1].Width=new GridLength(split.Other,GridUnitType.Star);
        footerBar.ColumnDefinitions[2].Width=new GridLength(split.Free,GridUnitType.Star);
        footerLegend.Text=value?.PublicAllocationEstimate is long
            ? $"Clips / Other / Free"
            : volume!=null?"Used / Free":"Capacity unavailable";
        footerBar.ToolTip=value?.PublicAllocationEstimate is long?"Public clips / Other used (including retained/internal) / Free · estimated allocation":footerLegend.Text;
        footerLegend.ToolTip=footerBar.ToolTip;
        Res(footerFree,TextBlock.ForegroundProperty,volume?.FreeFraction<.05?"Warn":"Fg2");
    }

    internal static (double Clips,double Other,double Free) StorageSplit(ShellStorageValue? value)
    {
        if(value?.Volume is not {TotalBytes:>0} volume)return (0,1,0);
        double free=Math.Clamp(volume.FreeFraction,0,1);
        double clips=value.PublicAllocationEstimate is long bytes?Math.Clamp((double)bytes/volume.TotalBytes,0,1-free):0;
        return (clips,Math.Max(0,1-free-clips),free);
    }

    private ShellStorageSnapshot PollShellStorage()
    {
        shellStorageFeed??=session.CreateShellStorageFeed();
        var sample=shellStorageFeed.Poll();
        ApplyStorageFooter(sample.Value,sample.Destination);
        return sample;
    }

    private void DisposeShellStorage()
    {
        shellStorageFeed?.Dispose();
        shellStorageFeed=null;
    }
}
