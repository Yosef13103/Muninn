using System.Collections.Specialized;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using QuickClip.Gallery;
using QuickClip.Library;
using QuickClip.Media;
using QuickClip.Web;

namespace QuickClip.NativeUi;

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

    private async Task ShowScreenshotsAsync()
    {
        if(!IsGallery||closed||transition||modalDepth>0||NativePreviewGate.Protected||
            Application.Current is not App { NativeProduction:true })return;
        FrameScreenshot? jump=null, send=null;
        var rows=await Task.Run(()=>FrameScreenshots.List()
            .Where(r=>SavedRecordingFolders.RootFor(AppSettings.Current,r.Path)!=null).ToArray());
        if(closed||!IsGallery)return;
        await ShowInWindowOverlayAsync("Screenshots",850,overlay=>
        {
            var body=new StackPanel();
            var filter=new TextBox{MinWidth=160,Margin=new Thickness(0,0,6,8)};
            Auto(filter,"ScreenshotFilter","Filter by game or clip title");
            var sort=new ComboBox{ItemsSource=new[]{"Newest","Oldest","Game"},SelectedIndex=0,Width=120,Margin=new Thickness(0,0,0,8)};
            var header=new StackPanel{Orientation=Orientation.Horizontal};
            header.Children.Add(filter);header.Children.Add(sort);body.Children.Add(header);
            var list=new ListBox{Height=180,DisplayMemberPath="Title",Margin=new Thickness(0,0,0,8)};
            Auto(list,"ScreenshotList","Saved screenshots");
            body.Children.Add(list);
            var image=new Image{Height=300,Stretch=Stretch.Uniform};
            body.Children.Add(image);
            var status=T("",12,"Fg2");status.TextWrapping=TextWrapping.Wrap;body.Children.Add(status);
            var actions=new WrapPanel();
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
            },null,"StandardButton",32,"CopyScreenshot");
            var reveal=Btn("Reveal",()=>
            {
                if(current is not {} row)return;
                try{using var handle=new MediaSource(row.Path,row.ImageStamp).OpenVerified();MediaJobReveal.Open(row.Path);}
                catch{status.Text="Screenshot is no longer available.";}
            },null,"StandardButton",32,"RevealScreenshot");
            var source=Btn("Jump to source",()=>{if(current!=null){jump=current;overlay.Complete();}},null,"StandardButton",32,"ScreenshotSource");
            var phone=Btn("Send to phone",()=>{if(current!=null){send=current;overlay.Complete();}},null,"StandardButton",32,"ScreenshotPhone");
            foreach(var b in new[]{copy,reveal,source,phone}){b.IsEnabled=false;Append(actions,b,4);}
            Append(actions,Btn("Close",()=>overlay.RequestDismiss(false),null,"StandardButton",32,"CloseScreenshots"),4);
            overlay.FixedActions=actions;
            void Refresh()
            {
                var query=rows.Where(r=>(r.Game+" "+r.Title).Contains(filter.Text,StringComparison.CurrentCultureIgnoreCase));
                list.ItemsSource=sort.SelectedIndex switch{1=>query.OrderBy(r=>r.CreatedAt).ToArray(),2=>query.OrderBy(r=>r.Game).ThenByDescending(r=>r.CreatedAt).ToArray(),_=>query.OrderByDescending(r=>r.CreatedAt).ToArray()};
                status.Text=list.Items.Count+" screenshots";list.SelectedIndex=list.Items.Count>0?0:-1;
            }
            list.SelectionChanged+=(_,_)=>{
                current=null;image.Source=null;
                foreach(var b in new[]{copy,reveal,source,phone})b.IsEnabled=false;
                if(list.SelectedItem is not FrameScreenshot row)return;
                try
                {
                    image.Source=FrameScreenshots.ReadImage(new MediaSource(row.Path,row.ImageStamp));current=row;
                    status.Text=$"{row.Game} - {row.Width} x {row.Height} - {TimeSpan.FromSeconds(row.SourceSeconds):g} - {row.CreatedAt.ToLocalTime():g}";
                    foreach(var b in new[]{copy,reveal,source,phone})b.IsEnabled=true;
                }
                catch{status.Text="Screenshot missing or changed.";}
            };
            filter.TextChanged+=(_,_)=>Refresh();sort.SelectionChanged+=(_,_)=>Refresh();Refresh();
            overlay.InitialFocus=filter;return body;
        });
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
