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
    private Action? previewAction;
    private string resourceDescription="Resource measurements unavailable";
    internal NativeCaptureStatus()
    {
        AutomationProperties.SetAutomationId(this,"CaptureStatus");
        AutomationProperties.SetLiveSetting(this,AutomationLiveSetting.Polite);

    }
    internal void SetPreviewAction(Action? action)
    {
        bool wasInteractive=previewAction!=null;
        previewAction=action;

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
        RefreshToolTip();
        if(UIElementAutomationPeer.FromElement(this) is {} peer)
        {
            peer.RaisePropertyChangedEvent(AutomationElementIdentifiers.NameProperty,before,description);
            peer.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
        }
    }
    internal void SetResourceDescription(string description)
    {
        if(resourceDescription==description)return;
        resourceDescription=description;
        RefreshToolTip();
    }
    private void RefreshToolTip()
    {
        var description=AutomationProperties.GetName(this);
        ToolTip=string.IsNullOrWhiteSpace(description)?resourceDescription:description+"\n"+resourceDescription;
    }
    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonDown(e);
        if(previewAction==null)return;
        Focus();CaptureMouse();e.Handled=true;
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
        {e.Handled=true;previewAction();}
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
