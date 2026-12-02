using System.Reflection;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Media;
using QuickClip.NativeUi;

namespace QuickClip.Tests;

[Collection("WPF controls")]
public sealed class NativeUtilityOverlayTests
{
    [Fact]
    public void Literal_plus_and_alternatives_are_preserved()
    {
        Assert.Equal(new[]{"+","/","-","/","0"},NativeWindow.ShortcutKeyParts("+ / - / 0"));
        Assert.Equal(new[]{"Ctrl","Z","/","Ctrl","Y"},NativeWindow.ShortcutKeyParts("Ctrl+Z / Ctrl+Y"));
    }

    [Theory]
    [InlineData(1440,900,900)]
    [InlineData(900,620,868)]
    public Task Keys_and_jobs_are_centered_without_replacing_workspace(double width,double height,double keysWidth)=>NativeOverlayTests.Sta(async()=>
    {
        var window=new NativeWindow();
        try
        {
            window.Width=width;window.Height=height;
            var flags=BindingFlags.Instance|BindingFlags.NonPublic;
            typeof(NativeWindow).GetMethod("ApplyViewport",flags)!.Invoke(window,[false]);
            var root=(Grid)window.Content;
            var underlying=root.Children.Cast<UIElement>().ToArray();
            var workspace=(ContentControl)window.FindName("OtherWorkspace");
            var original=workspace.Content;
            var page=typeof(NativeWindow).GetField("page",flags)!;
            var previousPage=page.GetValue(window);
            var method=typeof(NativeWindow).GetMethod("ShowNativeWorkspaceAsync",flags)!;
            var sessionField=typeof(NativeWindow).GetField("activeOverlay",flags)!;
            void Layout(){root.Measure(new Size(width,height));root.Arrange(new Rect(0,0,width,height));root.UpdateLayout();}
            foreach(var target in new[]{"Keys","Jobs"})
            {
                var task=(Task)method.Invoke(window,[target])!;
                Layout();
                var overlay=Assert.IsType<NativeOverlaySession>(sessionField.GetValue(window));
                var card=Find<NativeDialogBorder>(root,"InWindowDialog")!;
                Assert.NotNull(card);
                Assert.Equal(AutomationControlType.Group,UIElementAutomationPeer.CreatePeerForElement(card)!.GetAutomationControlType());
                Assert.Equal(previousPage,page.GetValue(window));Assert.Same(original,workspace.Content);
                Assert.All(underlying,child=>Assert.False(child.IsEnabled));
                var bounds=card.TransformToAncestor(root).TransformBounds(new Rect(0,0,card.ActualWidth,card.ActualHeight));
                double expected=target=="Keys"?keysWidth:Math.Min(820,width-32);
                Assert.InRange(bounds.Width,expected-1,expected+1);
                Assert.InRange(Math.Abs(bounds.X+bounds.Width/2-width/2),0,1);
                Assert.InRange(Math.Abs(bounds.Y+bounds.Height/2-height/2),0,1);
                Assert.InRange(bounds.Top,23,height-24);
                Assert.InRange(bounds.Bottom,24,height-23);
                if(target=="Keys")
                {
                    var search=Find<TextBox>(card,"KeysSearch")!;
                    Assert.Same(search,overlay.InitialFocus);
                    search.Text="fullscreen";Layout();
                    Assert.Same(search,Find<TextBox>(card,"KeysSearch"));
                    Assert.True(ContainsText(card,"Toggle fullscreen"));
                    Assert.False(ContainsText(card,"Rename selected clip"));
                    search.Text="__none__";Layout();
                    Assert.True(ContainsText(card,"No shortcuts match."));
                    Assert.True(overlay.RequestDismiss(true));
                }
                else
                {
                    Assert.NotNull(Find<TabItem>(card,"JobsActiveTab"));
                    Assert.NotNull(Find<TabItem>(card,"JobsRetainedTab"));
                    Assert.NotNull(Find<Button>(card,"CloseJobs"));
                    overlay.Busy=true;Assert.False(overlay.RequestDismiss(false));overlay.Busy=false;
                    Assert.True(overlay.RequestDismiss(false));
                }
                await task;
                Assert.Equal(underlying,root.Children.Cast<UIElement>().ToArray());
                Assert.All(underlying,child=>Assert.True(child.IsEnabled));
                Assert.Equal(previousPage,page.GetValue(window));Assert.Same(original,workspace.Content);
            }
        }
        finally{typeof(NativeWindow).GetMethod("DisposeWindow",BindingFlags.Instance|BindingFlags.NonPublic)!.Invoke(window,null);}
    });
    private static T? Find<T>(DependencyObject node,string id)where T:FrameworkElement
    {
        if(node is T value&&AutomationProperties.GetAutomationId(value)==id)return value;
        for(int i=0;i<VisualTreeHelper.GetChildrenCount(node);i++)if(Find<T>(VisualTreeHelper.GetChild(node,i),id) is {} result)return result;
        return null;
    }
    private static bool ContainsText(DependencyObject node,string text)
    {
        if(node is TextBlock block&&block.Text.Contains(text,StringComparison.OrdinalIgnoreCase))return true;
        for(int i=0;i<VisualTreeHelper.GetChildrenCount(node);i++)if(ContainsText(VisualTreeHelper.GetChild(node,i),text))return true;
        return false;
    }
}
