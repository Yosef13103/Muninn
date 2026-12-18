using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Automation.Peers;
using System.Windows.Shell;
using System.Windows.Threading;

namespace QuickClip.NativeUi;

/// <summary>One in-window modal session. Explicit completion is separate from dismiss requests:
/// outside click and Escape cannot commit or interrupt an active transaction.</summary>
internal sealed class NativeOverlaySession
{
    private readonly TaskCompletionSource<bool?> completion=new(TaskCreationOptions.RunContinuationsAsynchronously);
    internal Task<bool?> Completion=>completion.Task;
    private readonly TaskCompletionSource dismissed=new(TaskCreationOptions.RunContinuationsAsynchronously);
    internal Task Dismissed=>dismissed.Task;
    internal void MarkDismissed()=>dismissed.TrySetResult();
    internal Func<bool>? AllowQuitDismiss{get;set;}
    internal bool RequestQuitDismiss()=>!Busy&&(AllowQuitDismiss??AllowOutsideDismiss)?.Invoke()==true&&RequestDismiss(false);
    internal FrameworkElement? InitialFocus{get;set;}
    internal bool Busy{get;set;}
    internal Func<bool>? AllowOutsideDismiss{get;set;}
    // Optional dialog-local guard, including Cancel and Escape dismissal.
    internal Func<bool>? AllowDismiss{get;set;}
    // Callers opt in without changing existing local dialog content contracts.
    internal FrameworkElement? FixedHeader{get;set;}
    internal FrameworkElement? FixedActions{get;set;}
    internal Action<Border>? StyleCard{get;set;}
    internal bool RequestDismiss(bool outside)
    {
        if(Busy||outside&&AllowOutsideDismiss?.Invoke()!=true||AllowDismiss?.Invoke()==false)return false;
        return completion.TrySetResult(false);
    }
    internal void Complete()=>completion.TrySetResult(true);
    internal void CancelLifetime()=>completion.TrySetCanceled();
}

internal sealed class NativeDialogBorder:Border
{
    protected override AutomationPeer OnCreateAutomationPeer()=>new DialogPeer(this);
    private sealed class DialogPeer(NativeDialogBorder owner):FrameworkElementAutomationPeer(owner)
    {
        protected override string GetClassNameCore()=>"InWindowDialog";
        protected override AutomationControlType GetAutomationControlTypeCore()=>AutomationControlType.Group;
        protected override bool IsControlElementCore()=>true;
        protected override bool IsContentElementCore()=>true;
    }
}

public partial class NativeWindow
{
    private NativeOverlaySession? activeOverlay;
    private long overlayFocusRevision;

    // Shared semantic dialog actions: callers supply intent and content, while the host
    // supplies in-window focus, dismissal, bounds, and the same themed control roles.
    internal Task<bool> ConfirmOperationOverlayAsync(string title,string message,string accept,bool destructive=false,bool warning=false,string confirmId="ConfirmOperation")
        =>ConfirmOperationCoreAsync(title,message,accept,destructive,warning,confirmId);
    private async Task<bool> ConfirmOperationCoreAsync(string title,string message,string accept,bool destructive,bool warning,string confirmId)
    {
        return await ShowInWindowOverlayAsync(title,480,overlay=>{
            var body=new StackPanel();
            overlay.FixedHeader=T(title,18,"Fg1",true);
            var text=T(message,13,"Fg2");text.TextWrapping=TextWrapping.Wrap;text.Margin=new Thickness(0,12,0,16);body.Children.Add(text);
            var actions=new WrapPanel{HorizontalAlignment=HorizontalAlignment.Right};
            var cancel=Btn("Cancel",()=>overlay.RequestDismiss(false),null,"StandardButton",32,"CancelOperation");
            actions.Children.Add(cancel);
            var confirm=Btn(accept,overlay.Complete,null,destructive?"OutlineButton":"PrimaryButton",32,confirmId);
            if(destructive&&confirm.Content is Panel content)
                foreach(var label in content.Children.OfType<TextBlock>())Res(label,TextBlock.ForegroundProperty,"Err");
            confirm.Margin=new Thickness(8,0,0,0);actions.Children.Add(confirm);
            overlay.InitialFocus=cancel;overlay.AllowOutsideDismiss=()=>!destructive&&!warning;
            // Explicit Quit may cancel a pending confirmation, never accept it. Backdrop clicks remain restricted.
            overlay.AllowQuitDismiss=()=>true;
            overlay.FixedActions=actions;return body;
        })==true;
    }
    internal async Task<string?> PromptTextOverlayAsync(string title,string initial,string accept,int maximum=256,bool allowEmpty=false)
    {
        string? result=null;
        var accepted=await ShowInWindowOverlayAsync(title,420,overlay=>{
            var panel=new StackPanel();overlay.FixedHeader=T(title,18,"Fg1",true);
            var input=new TextBox{Text=initial,MaxLength=maximum,MinHeight=32,Margin=new Thickness(0,12,0,8)};
            Auto(input,"OperationTextInput",title);panel.Children.Add(input);
            overlay.InitialFocus=input;input.SelectAll();overlay.AllowOutsideDismiss=()=>input.Text==initial;
            var feedback=T("",12,"Err");feedback.TextWrapping=TextWrapping.Wrap;panel.Children.Add(feedback);
            void Save()
            {
                var value=input.Text.Trim();
                if((!allowEmpty && string.IsNullOrWhiteSpace(value))||value.Length>maximum)
                {feedback.Text=$"Enter a name of 1 to {maximum} characters.";return;}
                result=value;overlay.Complete();
            }
            var actions=new WrapPanel{HorizontalAlignment=HorizontalAlignment.Right,Margin=new Thickness(0,12,0,0)};
            actions.Children.Add(Btn("Cancel",()=>overlay.RequestDismiss(false),null,"StandardButton",32,"CancelOperation"));
            var save=Btn(accept,Save,null,"PrimaryButton",32,"AcceptOperationText");save.Margin=new Thickness(8,0,0,0);actions.Children.Add(save);overlay.FixedActions=actions;
            input.KeyDown+=(_,e)=>{if(e.Key==Key.Enter){e.Handled=true;Save();}};
            return panel;
        });
        return accepted==true?result:null;
    }

    // Library/Editor callers own content, validation and mutations. This host owns only
    // dimming, responsive bounds, focus, input isolation and the existing modal media seam.
    internal async Task<bool?> ShowInWindowOverlayAsync(string title,double desiredWidth,
        Func<NativeOverlaySession,FrameworkElement> build,IInputElement? returnFocus=null,bool contentOwnsScroll=false)
    {
        Dispatcher.VerifyAccess();
        if(closed||modalDepth!=0||activeOverlay!=null)return false;
        var overlay=new NativeOverlaySession();
        var content=build(overlay);
        var previous=returnFocus??Keyboard.FocusedElement;
        var revision=++overlayFocusRevision;
        var previousPage=page;
        var previousWorkspace=OtherWorkspace.Content;
        CloseGalleryMenu();
        var siblings=Root.Children.OfType<UIElement>().Select(c=>(Element:c,Enabled:c.IsEnabled)).ToArray();
        var layer=new Grid{Focusable=true};
        Auto(layer,"InWindowOverlay",title);
        WindowChrome.SetIsHitTestVisibleInChrome(layer,true);
        Grid.SetRowSpan(layer,Root.RowDefinitions.Count);Panel.SetZIndex(layer,100);
        var scrim=new Border();
        Res(scrim,Border.BackgroundProperty,"DialogScrim");
        layer.Children.Add(scrim);
        var card=new NativeDialogBorder{CornerRadius=new CornerRadius(16)};Res(card,Border.BackgroundProperty,"Panel");
        card.Margin=new Thickness(16,24,16,24);card.MaxWidth=desiredWidth;
        card.HorizontalAlignment=HorizontalAlignment.Stretch;card.VerticalAlignment=VerticalAlignment.Center;
        card.BorderThickness=new Thickness(1);Res(card,Border.BorderBrushProperty,"Line2");
        card.Padding=new Thickness(23,19,23,17);card.Focusable=true;
        overlay.StyleCard?.Invoke(card);
        Auto(card,"InWindowDialog",title);
        KeyboardNavigation.SetTabNavigation(card,KeyboardNavigationMode.Cycle);
        KeyboardNavigation.SetControlTabNavigation(card,KeyboardNavigationMode.Cycle);
        var body=new ScrollViewer{Content=content,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled,Focusable=false};
        FrameworkElement scrollContent=body;
        if(contentOwnsScroll){body.Content=null;scrollContent=content;}
        if(overlay.FixedHeader!=null||overlay.FixedActions!=null)
        {
            var shell=new Grid();
            shell.RowDefinitions.Add(new RowDefinition{Height=GridLength.Auto});
            shell.RowDefinitions.Add(new RowDefinition{Height=new GridLength(1,GridUnitType.Star)});
            shell.RowDefinitions.Add(new RowDefinition{Height=GridLength.Auto});
            if(overlay.FixedHeader is {} header){Grid.SetRow(header,0);shell.Children.Add(header);}
            Grid.SetRow(scrollContent,1);shell.Children.Add(scrollContent);
            if(overlay.FixedActions is {} actions){Grid.SetRow(actions,2);shell.Children.Add(actions);}
            card.Child=shell;
        }
        else card.Child=scrollContent;
        layer.Children.Add(card);
        // A drag from dialog content to the scrim is not a backdrop click.
        bool backdropPressed=false;
        layer.PreviewMouseDown+=(_,e)=>{
            if(e.ChangedButton!=MouseButton.Left)return;
            backdropPressed=ReferenceEquals(e.OriginalSource,scrim);
            if(backdropPressed)e.Handled=true;
        };
        layer.PreviewMouseUp+=(_,e)=>{
            if(e.ChangedButton!=MouseButton.Left)return;
            bool outside=ReferenceEquals(e.OriginalSource,scrim);
            bool dismiss=backdropPressed&&outside;backdropPressed=false;
            if(outside)e.Handled=true;
            if(dismiss)overlay.RequestDismiss(true);
        };
        // Escape must work even before the queued initial focus reaches the layer.
        // The existing window shortcut handler returns while modalDepth is nonzero.
        KeyEventHandler dismissKey=(_,e)=>{
            if(e.Key==Key.Escape&&ReferenceEquals(activeOverlay,overlay))
            {e.Handled=true;overlay.RequestDismiss(false);}
        };
        // Activity uses a separate Popup surface; disabling the root siblings does not disable it.
        // Cancel pending pinned restoration as well so a modal owns all input until dismissal.
        CloseActivityHistory(restoreFocus:false);
        RetireRecordingPreview();activeOverlay=overlay;modalDepth++;
        StopGalleryHover();HideToast();InvalidateMediaLayout();
        try
        {
            PreviewKeyDown+=dismissKey;
            foreach(var sibling in siblings)sibling.Element.SetCurrentValue(IsEnabledProperty,false);
            Root.Children.Add(layer);
            if(IsLoaded&&!LayoutMotion.ReducedMotion)
            {
                var span=TimeSpan.FromMilliseconds(150);var ease=new CubicEase{EasingMode=EasingMode.EaseOut};
                scrim.BeginAnimation(OpacityProperty,new DoubleAnimation(0,1,span){FillBehavior=FillBehavior.Stop});
                card.RenderTransform=new TranslateTransform();
                ((TranslateTransform)card.RenderTransform).BeginAnimation(TranslateTransform.YProperty,new DoubleAnimation(8,0,span){EasingFunction=ease,FillBehavior=FillBehavior.Stop});
                card.BeginAnimation(OpacityProperty,new DoubleAnimation(0,1,span){FillBehavior=FillBehavior.Stop});
            }
            using var cancel=lifetime.Token.Register(()=>Dispatcher.BeginInvoke(new Action(overlay.CancelLifetime)));
            _=Dispatcher.BeginInvoke(DispatcherPriority.Input,new Action(()=>{
                if(!ReferenceEquals(activeOverlay,overlay)||overlay.Completion.IsCompleted||layer.IsKeyboardFocusWithin)return;
                if(overlay.InitialFocus is not {} initial||!initial.Focus())card.Focus();
            }));
            return await overlay.Completion;
        }
        catch(OperationCanceledException)when(lifetime.IsCancellationRequested){return false;}
        finally
        {
            PreviewKeyDown-=dismissKey;
            scrim.BeginAnimation(OpacityProperty,null);card.BeginAnimation(OpacityProperty,null);
            if(card.RenderTransform is TranslateTransform move)move.BeginAnimation(TranslateTransform.YProperty,null);
            Root.Children.Remove(layer);
            foreach(var sibling in siblings)sibling.Element.SetCurrentValue(IsEnabledProperty,sibling.Enabled);
            activeOverlay=null;modalDepth--;overlay.MarkDismissed();QueueMediaLayout();
            if(!closed)_=Dispatcher.BeginInvoke(DispatcherPriority.Input,new Action(()=>{
                if(closed||activeOverlay!=null||modalDepth!=0||revision!=overlayFocusRevision||
                    page!=previousPage||!ReferenceEquals(previousWorkspace,OtherWorkspace.Content))return;
                if(previous is UIElement element&&element.IsVisible&&element.IsEnabled&&element is Visual v&&Root.IsAncestorOf(v))
                    Keyboard.Focus(previous);
                else if(IsGallery&&Search.IsVisible)Search.Focus();
                else Focus();
            }));
        }
    }
}
