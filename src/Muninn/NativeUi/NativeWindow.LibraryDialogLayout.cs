using System.Windows;
using System.Windows.Controls;

namespace Muninn.NativeUi;

public partial class NativeWindow
{
    // Local content layout only. The shared overlay owns the scrim, card bounds,
    // focus, Escape and busy dismissal. Canonical dlg-h / dlg-b / dlg-f:
    // only the middle row scrolls, even in the narrow/short viewport.
    private sealed class LibraryDialogLayout
    {
        internal Grid Root { get; }=new();
        internal StackPanel Header { get; }=new(){Margin=new Thickness(0,0,0,10)};
        internal StackPanel Body { get; }=new(){Margin=new Thickness(0,0,8,0)};
        internal ScrollViewer Scroll { get; }
        internal StackPanel Footer { get; }=new();
        internal WrapPanel Actions { get; }=new(){HorizontalAlignment=HorizontalAlignment.Right};
        internal LibraryDialogLayout(string id)
        {
            Auto(Root,id+"Layout","Dialog content");
            Root.RowDefinitions.Add(new RowDefinition{Height=GridLength.Auto});
            Root.RowDefinitions.Add(new RowDefinition{Height=new GridLength(1,GridUnitType.Star)});
            Root.RowDefinitions.Add(new RowDefinition{Height=GridLength.Auto});
            Auto(Header,id+"Header","Dialog heading");Root.Children.Add(Header);
            Scroll=new ScrollViewer{Content=Body,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled,Focusable=false,MinHeight=0};
            Auto(Scroll,id+"Body","Scrollable dialog content");Grid.SetRow(Scroll,1);Root.Children.Add(Scroll);
            var border=new Border{Child=Footer,BorderThickness=new Thickness(0,1,0,0),
                Padding=new Thickness(0,10,0,0),Margin=new Thickness(0,10,0,0)};
            Res(border,Border.BorderBrushProperty,"Line");
            Auto(border,id+"Footer","Dialog actions");Grid.SetRow(border,2);Root.Children.Add(border);
        }
        internal void Finish(FrameworkElement status)
        {
            var bar=new DockPanel();
            DockPanel.SetDock(Actions,Dock.Bottom);
            status.VerticalAlignment=VerticalAlignment.Center;
            Actions.Margin=new Thickness(0,6,0,0);
            bar.Children.Add(Actions);bar.Children.Add(status);Footer.Children.Add(bar);
            bar.SizeChanged+=(_,e)=>{
                if(!e.WidthChanged)return;
                bool wide=e.NewSize.Width>=640;
                DockPanel.SetDock(Actions,wide?Dock.Right:Dock.Bottom);
                Actions.MaxWidth=wide?e.NewSize.Width*.62:double.PositiveInfinity;
                Actions.Margin=wide?new Thickness(12,0,0,0):new Thickness(0,6,0,0);
            };
        }
    }

    // These managers save explicit individual operations, not a dialog-wide
    // transaction. A name/color draft is never implicitly applied by closing.
    private Action BindLibraryDialogDismiss(NativeOverlaySession overlay,LibraryDialogLayout layout,
        Func<bool> dirty,Action discard,string closeId,Func<bool>? armed=null)
    {
        var discardButton=Btn(OrganizeText.Get("organize.discard"),()=>{if(!overlay.Busy)discard();},null,"GhostButton",32,closeId+"DiscardDraft");
        Append(layout.Actions,discardButton,6);
        var done=Btn(OrganizeText.Get("organize.done"),()=>overlay.RequestDismiss(false),null,"StandardButton",32,closeId);
        Append(layout.Actions,done,6);
        overlay.AllowOutsideDismiss=()=>!dirty()&&armed?.Invoke()!=true;
        void Update()
        {
            bool pending=dirty();
            discardButton.Visibility=pending?Visibility.Visible:Visibility.Collapsed;
            discardButton.IsEnabled=done.IsEnabled=!overlay.Busy;
            string label=OrganizeText.Get(pending?"organize.discardclose":"organize.done");
            if(done.Content is Panel panel&&panel.Children.OfType<TextBlock>().FirstOrDefault() is {} text)text.Text=label;
            System.Windows.Automation.AutomationProperties.SetName(done,label);
        }
        Update();return Update;
    }
}
