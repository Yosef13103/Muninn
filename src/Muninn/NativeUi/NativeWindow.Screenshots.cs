using System.Collections.Specialized;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Muninn.Gallery;
using Muninn.Library;
using Muninn.Media;
using Muninn.Web;

namespace Muninn.NativeUi;

public partial class NativeWindow
{
    private bool frameCaptureBusy;
    private Button? frameCapture;

    private async Task CaptureFrameAsync()
    {
        if (closed || transition || modalDepth>0 || frameCaptureBusy || !Ready || player==null ||
            activeClip is not { IndexId: {} id } clip || standaloneMedia!=null || scrubbing || settleTarget!=null ||
            NativePreviewGate.Protected || Application.Current is not App { NativeProduction: true }) return;
        RunCommand(PlaybackAction.Pause);
        if (playback?.Paused!=true || !player.TryReadSettledPosition(clip.Id,out double seconds))
        { Notify("Pause on a settled frame first."); return; }
        frameCaptureBusy=true;
        try
        {
            var (source,details)=await session.Library.ResolveEditAsync(clip.Id,lifetime.Token);
            if(details.IndexId!=id)throw new ExportException("The source clip changed.");
            string root=SavedRecordingFolders.RootFor(AppSettings.Current,source.Path)
                ?? throw new ExportException("Source is outside the configured library.");
            var relative=Path.GetRelativePath(root,source.Path).Split(Path.DirectorySeparatorChar);
            string gameDir=Path.Combine(root,relative.Length>1?relative[0]:ClipNaming.SafeComponent(clip.Game));
            var row=await FrameScreenshots.CaptureAsync(source,id,clip.Game,clip.Title,seconds,
                Path.Combine(gameDir,"Screenshots"),lifetime.Token);
            if(!closed)Notify($"Screenshot saved: {row.Width} x {row.Height}");
        }
        catch(OperationCanceledException){if(!closed)Notify("Frame capture cancelled or timed out.");}
        catch(ExportException ex){if(!closed)Notify(ex.Message);}
        catch(Exception){if(!closed)Notify("Could not save the verified source frame.");}
        finally{frameCaptureBusy=false;}
    }

    internal FrameworkElement ScreenshotBrowser(NativeOverlaySession overlay,FrameScreenshot[] rows,
        Action<FrameScreenshot> jump,Action<FrameScreenshot> send)
    {
        var body=new Grid();
        body.ColumnDefinitions.Add(new(){Width=new GridLength(1,GridUnitType.Star)});
        body.ColumnDefinitions.Add(new(){Width=new GridLength(2,GridUnitType.Star)});
        var library=new StackPanel{Margin=new Thickness(0,0,16,0)};
        body.Children.Add(library);
        var header=new DockPanel{Margin=new Thickness(0,0,0,10)};
        var sort=new ComboBox{ItemsSource=new[]{"Newest","Oldest","Game"},SelectedIndex=0,Width=118};
        Auto(sort,"ScreenshotSort","Sort screenshots");
        DockPanel.SetDock(sort,Dock.Right);header.Children.Add(sort);
        var count=T("",13,"Fg1",true);count.VerticalAlignment=VerticalAlignment.Center;
        header.Children.Add(count);library.Children.Add(header);
        var filter=new TextBox{Padding=new Thickness(10,6,10,6)};
        Auto(filter,"ScreenshotFilter","Filter by game or clip title");
        var search=new Grid{Margin=new Thickness(0,0,0,12)};
        search.Children.Add(filter);
        var hint=T("Search games or clips",13,"Fg2");
        hint.Margin=new Thickness(12,0,0,0);hint.VerticalAlignment=VerticalAlignment.Center;
        hint.IsHitTestVisible=false;search.Children.Add(hint);library.Children.Add(search);
        var list=new ListBox{Height=274,BorderThickness=new Thickness(0),Padding=new Thickness(0),
            ItemTemplate=(DataTemplate)FindResource("ScreenshotRow"),ItemContainerStyle=(Style)FindResource("MuninnGameRow")};
        ScrollViewer.SetHorizontalScrollBarVisibility(list,ScrollBarVisibility.Disabled);
        VirtualizingPanel.SetVirtualizationMode(list,VirtualizationMode.Recycling);
        Res(list,BackgroundProperty,"Sunken");Auto(list,"ScreenshotList","Saved screenshots");
        library.Children.Add(list);
        var preview=new StackPanel();Grid.SetColumn(preview,1);body.Children.Add(preview);
        var image=new Image{Stretch=Stretch.Uniform};
        var canvas=new Border{Height=300,CornerRadius=new CornerRadius(10),Padding=new Thickness(5),Child=image};
        Res(canvas,Border.BackgroundProperty,"Viewer");preview.Children.Add(canvas);
        var title=T("",16,"Fg1",true);title.Margin=new Thickness(0,12,0,4);
        title.TextTrimming=TextTrimming.CharacterEllipsis;preview.Children.Add(title);
        var status=T("",13,"Fg2");status.TextWrapping=TextWrapping.Wrap;preview.Children.Add(status);
        var actions=new WrapPanel{Margin=new Thickness(0,16,0,0)};
        FrameScreenshot? current=null;
        var copy=Btn("Copy file",()=>
        {
            if(current is not {} row)return;
            try
            {
                using var handle=new MediaSource(row.Path,row.ImageStamp).OpenVerified();
                var files=new StringCollection();files.Add(row.Path);Clipboard.SetFileDropList(files);
                status.Text="Screenshot file copied.";
            }
            catch{status.Text="Screenshot is no longer available.";}
        },null,"PrimaryButton",32,"CopyScreenshot");
        var reveal=Btn("Reveal",()=>
        {
            if(current is not {} row)return;
            try{using var handle=new MediaSource(row.Path,row.ImageStamp).OpenVerified();MediaJobReveal.Open(row.Path);}
            catch{status.Text="Screenshot is no longer available.";}
        },null,"StandardButton",32,"RevealScreenshot");
        var source=Btn("Jump to source",()=>{if(current!=null){jump(current);overlay.Complete();}},null,"StandardButton",32,"ScreenshotSource");
        var phone=Btn("Send to phone",()=>{if(current!=null){send(current);overlay.Complete();}},null,"StandardButton",32,"ScreenshotPhone");
        foreach(var b in new[]{copy,reveal,source,phone}){b.IsEnabled=false;Append(actions,b,4);}
        Append(actions,Btn("Close",()=>overlay.RequestDismiss(false),null,"StandardButton",32,"CloseScreenshots"),4);
        overlay.FixedActions=actions;
        void Refresh()
        {
            hint.Visibility=filter.Text.Length==0?Visibility.Visible:Visibility.Collapsed;
            var prior=list.SelectedItem;
            var term=filter.Text.Trim();
            var query=rows.Where(r=>(r.Game+" "+r.Title).Contains(term,StringComparison.CurrentCultureIgnoreCase));
            list.ItemsSource=sort.SelectedIndex switch
            {
                1=>query.OrderBy(r=>r.CreatedAt).ToArray(),
                2=>query.OrderBy(r=>r.Game).ThenByDescending(r=>r.CreatedAt).ToArray(),
                _=>query.OrderByDescending(r=>r.CreatedAt).ToArray()
            };
            count.Text=list.Items.Count==1?"1 screenshot":$"{list.Items.Count:N0} screenshots";
            if(list.Items.Count>0)
            {
                list.SelectedItem=prior!=null&&list.Items.Contains(prior)?prior:list.Items[0];
                list.ScrollIntoView(list.SelectedItem);
            }
            else
            {
                title.ToolTip=null;title.Text=rows.Length==0?"No screenshots yet":"No matching screenshots";
                status.Text=rows.Length==0?"Capture a frame while watching a clip.":"Try another game or clip title.";
            }
        }
        int revision=0;
        list.SelectionChanged+=async (_,_)=>{
            int request=++revision;
            current=null;image.Source=null;
            foreach(var b in new[]{copy,reveal,source,phone})b.IsEnabled=false;
            if(list.SelectedItem is not FrameScreenshot row)return;
            title.Text=row.Title;title.ToolTip=row.Title;status.Text="Loading preview…";
            try
            {
                await Task.Delay(75);
                if(request!=revision||overlay.Completion.IsCompleted)return;
                var bitmap=await Task.Run(()=>FrameScreenshots.ReadImage(new MediaSource(row.Path,row.ImageStamp)));
                if(request!=revision||overlay.Completion.IsCompleted)return;
                image.Source=bitmap;current=row;
                status.Text=$"{row.Game}  ·  {row.Width} × {row.Height}  ·  {Time(row.SourceSeconds)}  ·  {row.CreatedAt.ToLocalTime():g}";
                foreach(var b in new[]{copy,reveal,source,phone})b.IsEnabled=true;
            }
            catch{if(request==revision)status.Text="Screenshot missing or changed.";}
        };
        filter.TextChanged+=(_,_)=>Refresh();sort.SelectionChanged+=(_,_)=>Refresh();Refresh();
        overlay.InitialFocus=filter;return body;
    }

    private async Task ShowScreenshotsAsync()
    {
        bool preview=NativePreviewGate.Protected;
        if(!IsGallery||closed||transition||modalDepth>0||
            (!preview && Application.Current is not App { NativeProduction:true }))return;
        FrameScreenshot? jump=null, send=null;
        FrameScreenshot[] rows=[];
        if (!preview)
        {
            try
            {
                rows=await Task.Run(()=>FrameScreenshots.List()
                    .Where(r=>SavedRecordingFolders.RootFor(AppSettings.Current,r.Path)!=null).ToArray());
            }
            catch(Exception ex)
            {
                Log.Failure(DiagnosticCategory.Library,"Could not list screenshots",ex);
                Notify("Screenshots unavailable. Check the screenshot folder.");
            }
        }
        if(closed||!IsGallery)return;
        var root=ClipSharing.Folder;
        MediaSource[]? shares=null;
        try
        {
            shares=await Task.Run(()=>ClipSharing.ListShares(ClipSharing.ValidateFolder(root,AppSettings.Current),lifetime.Token));
        }
        catch(OperationCanceledException){return;}
        catch(Exception ex) {Log.Failure(DiagnosticCategory.Library,"Could not list prepared shares",ex);}
        if(closed||!IsGallery||transition||modalDepth>0||!SavedRecordingFolders.Paths.Equals(root,ClipSharing.Folder))return;
        await ShowInWindowOverlayAsync("Screenshots and shares",1040,overlay=>
            ScreenshotsAndShares(overlay,rows,root,shares,row=>jump=row,row=>send=row));
        if(jump is {} target&&!closed)
        {
            try
            {
                var dto=await session.Library.FindIndexedFileAsync(target.SourcePath,lifetime.Token);
                if(dto?.IndexId!=target.SourceClipId)throw new ExportException("The original clip is unavailable.");
                var (verified,_)=await session.Library.ResolveEditAsync(dto.Id,lifetime.Token);
                if(verified.Stamp!=target.SourceStamp)throw new ExportException("The source clip has changed.");
                await OpenClipAsync(dto,"Watch",new EditorReturn(dto,"Watch",target.SourceSeconds,false,false,false,true));
            }
            catch(ExportException ex){Notify(ex.Message);}
            catch{Notify("Could not reopen the original source.");}
        }
        if(send is {} item&&!closed)
            await SendToPhoneAsync([], [new LanShareSession.Selection(new MediaSource(item.Path,item.ImageStamp),Path.GetFileName(item.Path))]);
    }
}
