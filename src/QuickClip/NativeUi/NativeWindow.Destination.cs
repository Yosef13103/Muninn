using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using QuickClip.Media;

namespace QuickClip.NativeUi;

public partial class NativeWindow
{
    private async Task<SharingProfile?> PickDestinationFramingAsync(SharingProfile profile)
    {
        if (profile.Destination == ShareDestination.X)
        {
            string? text = await PromptTextOverlayAsync("Post text or link for X (optional)", "", "Prepare and open X", 280, allowEmpty: true);
            return text == null ? null : profile with { PostText = text };
        }
        if(!ShareDestinations.OffersVertical(profile.Destination))return profile;
        SharingProfile? selected=null;
        await ShowInWindowOverlayAsync("Share format",460,overlay=>{
            var panel=new StackPanel();
            overlay.FixedHeader=T("Prepare for "+ShareDestinations.Label(profile.Destination),18,"Fg1",true);
            var help=T("Choose the aspect ratio for this copy. Your clip and draft stay unchanged.",13,"Fg2");
            help.TextWrapping=TextWrapping.Wrap;panel.Children.Add(help);
            var choices=new ComboBox{Margin=new Thickness(0,12,0,8),ItemsSource=new[]{"Original aspect","9:16 center crop","9:16 fit with padding"},SelectedIndex=0};
            Auto(choices,"DestinationFraming","Aspect ratio");panel.Children.Add(choices);
            var preview=new Grid{Height=126,ClipToBounds=true,Margin=new Thickness(0,4,0,8)};
            var background=new Border{Width=210,Height=118,HorizontalAlignment=HorizontalAlignment.Center,VerticalAlignment=VerticalAlignment.Center};
            background.Background=System.Windows.Media.Brushes.DimGray;preview.Children.Add(background);
            var frame=new Border{BorderThickness=new Thickness(2),HorizontalAlignment=HorizontalAlignment.Center,VerticalAlignment=VerticalAlignment.Center};
            Res(frame,Border.BorderBrushProperty,"AccentFg");preview.Children.Add(frame);panel.Children.Add(preview);
            var detail=T("",12,"Fg2");detail.TextWrapping=TextWrapping.Wrap;panel.Children.Add(detail);
            void Refresh()
            {
                int i=choices.SelectedIndex;
                double ratio=info is {} v&&v.Height>0?v.Width/(double)v.Height:16d/9;
                background.Width=Math.Min(210,118*ratio);background.Height=Math.Min(118,210/ratio);
                frame.Width=i==0?background.Width:66;frame.Height=i==0?background.Height:118;
                if(i==2){background.Width=Math.Min(66,118*ratio);background.Height=Math.Min(118,66/ratio);}
                detail.Text=i switch{1=>"Framing diagram: center crop removes footage outside the vertical frame. Preview the prepared copy before posting.",2=>"Framing diagram: fit keeps the entire picture and adds black padding as needed.",_=>"Original keeps the aspect ratio; incompatible destinations will ask you to choose a different format."};
            }
            choices.SelectionChanged+=(_,_)=>Refresh();Refresh();
            var actions=new WrapPanel{HorizontalAlignment=HorizontalAlignment.Right};
            actions.Children.Add(Btn("Cancel",()=>overlay.RequestDismiss(false),null,"StandardButton",32,"CancelDestinationFraming"));
            actions.Children.Add(Btn("Prepare copy",()=>{selected=profile with{Framing=(ShareFraming)choices.SelectedIndex};overlay.Complete();},null,"PrimaryButton",32,"ConfirmDestinationFraming"));
            overlay.FixedActions=actions;overlay.InitialFocus=choices;return panel;
        });
        return selected;
    }

    private async Task CompleteDestinationAsync(Guid[] ids, SharingProfile profile, Func<bool>? copyRequest)
    {
        if(ids.Length!=1||NativePreviewGate.Protected||Application.Current is not App {NativeProduction:true})return;
        string? url = ShareDestinations.BrowserUrl(profile.Destination, profile.PostText);
        if (url == null && copyRequest == null) return;
        try
        {
            var completion=MediaJobs.Current.CompletionFor(ids[0]);
            if(completion==null)return;
            var result=await completion.WaitAsync(lifetime.Token);
            if(closed||closingPending||result.State!=MediaJobState.Completed||!result.CanReveal)return;
            if (NativePreviewGate.Protected || Application.Current is not App { NativeProduction: true }) return;
            if (copyRequest != null)
            {
                bool copied = result.Share && result.Output != null &&
                    await ClipSharing.CopyVerifiedShareAsync(result.Output, copyRequest);
                Notify(copied ? "Video copied. Paste it into Discord or another app."
                    : "Clipboard unchanged. Use Copy share in Jobs to try again.");
                return;
            }
            if(!MediaJobs.Current.TryRevealOutputs(ids,paths=>
            {
                // The user's Share gesture selected this fixed HTTPS route.
                // No file or token is sent to the browser or platform.
                MediaJobReveal.Open(paths[0]);
                using var opened=Process.Start(new ProcessStartInfo(url!){UseShellExecute=true});
            })) { Notify("Prepared file changed. Open Jobs to inspect the result.");return; }
            Notify($"Copy ready. Attach it in {ShareDestinations.Label(profile.Destination)} and publish when ready.");
        }
        catch(OperationCanceledException)when(lifetime.IsCancellationRequested){}
        catch(Exception){if(!closed)Notify("Open Jobs to check the share and copy or reveal the file.");}
    }
}
