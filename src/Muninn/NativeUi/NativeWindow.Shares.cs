using System.Windows;
using System.Windows.Controls;
using Muninn.Media;

namespace Muninn.NativeUi;

public partial class NativeWindow
{
    internal FrameworkElement ScreenshotsAndShares(NativeOverlaySession overlay,FrameScreenshot[] images,
        string folder,MediaSource[]? shares,Action<FrameScreenshot> jump,Action<FrameScreenshot> send)
    {
        var body=new Grid();
        var screenshots=ScreenshotBrowser(overlay,images,jump,send);
        var imageActions=overlay.FixedActions!;
        var files=new StackPanel();
        var fileActions=new WrapPanel();
        var actions=new Grid();
        actions.Children.Add(imageActions);actions.Children.Add(fileActions);
        overlay.FixedActions=actions;
        body.Children.Add(screenshots);body.Children.Add(files);
        var tabs=H();
        var photos=Btn($"Screenshots ({images.Length})",()=>{},null,"StandardButton",32,"BrowseScreenshots");
        var videos=Btn(shares==null?"Shares":$"Shares ({shares.Length})",()=>{},null,"StandardButton",32,"BrowseShares");
        photos.Click+=(_,_)=>Show(false);
        videos.Click+=(_,_)=>Show(true);
        Append(tabs,photos,0);Append(tabs,videos,6);
        overlay.FixedHeader=tabs;
        void Show(bool video)
        {
            photos.IsEnabled=video;videos.IsEnabled=!video;
            screenshots.Visibility=imageActions.Visibility=video?Visibility.Collapsed:Visibility.Visible;
            files.Visibility=fileActions.Visibility=video?Visibility.Visible:Visibility.Collapsed;
        }
        var location=T(folder,13,"Fg2");
        location.TextWrapping=TextWrapping.Wrap;files.Children.Add(location);
        var list=new ListBox{Height=300,Margin=new Thickness(0,12,0,12),BorderThickness=new Thickness(0),
            ItemContainerStyle=(Style)FindResource("MuninnGameRow")};
        Res(list,BackgroundProperty,"Sunken");Auto(list,"ShareFiles","Local share videos");
        list.ItemsSource=shares?.Select(file=>new ShareRow(file)).ToArray();
        files.Children.Add(list);
        var status=T(shares==null?"Shares folder unavailable. Check Sharing settings.":
            shares.Length==0?"No videos in this shares folder.":NativePreviewGate.Protected?
            "Clipboard and Explorer actions are disabled in this preview.":"Select a video to copy or reveal it.",13,"Fg2");
        status.TextWrapping=TextWrapping.Wrap;files.Children.Add(status);

        async Task UseFile(bool copy)
        {
            if (list.SelectedItem is not ShareRow row || NativePreviewGate.Protected ||
                Application.Current is not App {NativeProduction:true})return;
            try
            {
                using var held=row.Source.OpenVerified();
                if(copy) status.Text=await ClipSharing.CopyAgainAsync(row.Source.Path)
                    ? "Video copied. Paste it into another app." : "Clipboard unchanged. Try again.";
                else MediaJobReveal.Open(row.Source.Path);
            }
            catch(Exception){status.Text="This share is unavailable or changed. Reopen Shares to refresh.";}
        }
        var copy=Btn("Copy file",async()=>await UseFile(true),"copy","PrimaryButton",32,"CopyLocalShare");
        var reveal=Btn("Show in folder",async()=>await UseFile(false),"folder","StandardButton",32,"RevealLocalShare");
        Append(fileActions,copy,0);Append(fileActions,reveal,6);
        Append(fileActions,Btn("Close",()=>overlay.RequestDismiss(false),null,"StandardButton",32,"CloseShares"),6);
        copy.IsEnabled=reveal.IsEnabled=false;
        list.SelectionChanged+=(_,_)=>copy.IsEnabled=reveal.IsEnabled=!NativePreviewGate.Protected && list.SelectedItem is ShareRow;
        if(list.Items.Count>0)list.SelectedIndex=0;
        bool startWithShares=images.Length==0 && list.Items.Count>0;
        Show(startWithShares);
        if(startWithShares)overlay.InitialFocus=list;
        return body;
    }

    private sealed record ShareRow(MediaSource Source)
    {
        public override string ToString() => $"{System.IO.Path.GetFileName(Source.Path)}    ·    {Bytes(Source.Stamp.Bytes)}";
    }
}
