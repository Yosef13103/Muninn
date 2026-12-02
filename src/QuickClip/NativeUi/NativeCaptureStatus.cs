using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Input;

namespace QuickClip.NativeUi;

/// <summary>Accessible status with an optional action admitted by the active
/// recorder. Isolated and inactive status remains noninteractive.</summary>
internal sealed class NativeCaptureStatus:Border
{
    private Action? previewAction, hoverAction;
    private readonly System.Windows.Threading.DispatcherTimer hoverTimer = new() { Interval = TimeSpan.FromMilliseconds(1500) };
    internal bool HoverPending => hoverTimer.IsEnabled;
    internal static TimeSpan HoverDelay => TimeSpan.FromMilliseconds(1500);
    internal NativeCaptureStatus()
    {
        AutomationProperties.SetAutomationId(this,"CaptureStatus");
        AutomationProperties.SetLiveSetting(this,AutomationLiveSetting.Polite);
        hoverTimer.Tick += (_, _) =>
        {
            hoverTimer.Stop();
            if (IsMouseOver && IsVisible && IsEnabled) hoverAction?.Invoke();
        };
        MouseEnter += (_, _) => { if (hoverAction != null) { hoverTimer.Stop(); hoverTimer.Start(); } };
        MouseLeave += (_, _) => hoverTimer.Stop();
        Unloaded += (_, _) => hoverTimer.Stop();
        IsVisibleChanged += (_, _) => { if (!IsVisible) hoverTimer.Stop(); };
    }
    internal void SetPreviewAction(Action? action, Action? hover = null)
    {
        bool wasInteractive=previewAction!=null;
        previewAction=action;
        hoverAction=action==null?null:hover;
        if (hoverAction==null) hoverTimer.Stop();
        bool interactive=action!=null;
        if(wasInteractive==interactive)return;
        Focusable=interactive;
        Cursor=interactive?System.Windows.Input.Cursors.Hand:null;
        AutomationProperties.SetHelpText(this,interactive?"Open recording status and available manual capture controls. Opening does not start capture.":"Recording status");
        if(UIElementAutomationPeer.FromElement(this) is {} peer)
            peer.RaisePropertyChangedEvent(AutomationElementIdentifiers.ControlTypeProperty,
                (wasInteractive?ControlType.Button:ControlType.Text).Id,(interactive?ControlType.Button:ControlType.Text).Id);
    }
    internal void UpdateDescription(string description)
    {
        var before=AutomationProperties.GetName(this);
        if(before==description)return;
        AutomationProperties.SetName(this,description);
        ToolTip=description;
        if(UIElementAutomationPeer.FromElement(this) is {} peer)
        {
            peer.RaisePropertyChangedEvent(AutomationElementIdentifiers.NameProperty,before,description);
            peer.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
        }
    }
    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonDown(e);
        if(previewAction==null)return;
        hoverTimer.Stop();Focus();CaptureMouse();e.Handled=true;
    }
    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonUp(e);
        if(!IsMouseCaptured)return;
        ReleaseMouseCapture();e.Handled=true;
        if(IsMouseOver)previewAction?.Invoke();
    }
    protected override void OnKeyDown(System.Windows.Input.KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if(previewAction!=null && !e.IsRepeat && (e.Key==Key.Enter||e.Key==Key.Space))
        {hoverTimer.Stop();e.Handled=true;previewAction();}
    }
    protected override AutomationPeer OnCreateAutomationPeer()=>new StatusPeer(this);
    private sealed class StatusPeer(NativeCaptureStatus owner):FrameworkElementAutomationPeer(owner),IInvokeProvider
    {
        protected override string GetClassNameCore()=>nameof(NativeCaptureStatus);
        protected override AutomationControlType GetAutomationControlTypeCore()=>owner.previewAction==null?AutomationControlType.Text:AutomationControlType.Button;
        protected override bool IsControlElementCore()=>true;
        protected override bool IsContentElementCore()=>true;
        public override object? GetPattern(PatternInterface patternInterface)=>patternInterface==PatternInterface.Invoke&&owner.previewAction!=null?this:base.GetPattern(patternInterface);
        void IInvokeProvider.Invoke()
        {
            if(owner.previewAction==null||!owner.IsEnabled)throw new ElementNotEnabledException();
            owner.Dispatcher.BeginInvoke(new Action(()=>owner.previewAction?.Invoke()));
        }
    }
}
