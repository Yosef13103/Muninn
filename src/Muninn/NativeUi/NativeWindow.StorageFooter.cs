using System.Windows;
using System.Windows.Controls;
using Muninn.Library;

namespace Muninn.NativeUi;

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

    private readonly StorageFooterState storageFooterState=new();
    internal void ApplyStorageFooter(ShellStorageValue? value,string destination,bool refreshing=true)
    {
        if(footerClips==null||footerFree==null||footerBar==null||footerPath==null||footerLegend==null)return;
        // Resolve the whole card first, then write every control: a refresh never shows a half-updated card.
        var view=storageFooterState.Next(value,destination,refreshing);
        footerClips.Text=view.Clips;
        footerFree.Text=view.Free;
        footerPath.Text=destination;
        footerPath.ToolTip=destination;
        footerBar.ColumnDefinitions[0].Width=new GridLength(view.Split.Clips,GridUnitType.Star);
        footerBar.ColumnDefinitions[1].Width=new GridLength(view.Split.Other,GridUnitType.Star);
        footerBar.ColumnDefinitions[2].Width=new GridLength(view.Split.Free,GridUnitType.Star);
        footerLegend.Text=view.Legend;
        footerBar.ToolTip=view.BarTip;
        footerLegend.ToolTip=view.BarTip;
        Res(footerFree,TextBlock.ForegroundProperty,view.LowSpace?"Warn":view.Stale?"Fg3":"Fg2");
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
        ApplyStorageFooter(sample.Value,sample.Destination,sample.Refreshing);
        return sample;
    }

    private void DisposeShellStorage()
    {
        shellStorageFeed?.Dispose();
        shellStorageFeed=null;
    }
}
