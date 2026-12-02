using QuickClip.NativeUi;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace QuickClip.Tests;

[Collection("WPF controls")]
public sealed class NativeGalleryMenuLifecycleTests
{
    [Theory]
    [InlineData(true,false,false,false,true)]
    [InlineData(false,true,false,false,true)]
    [InlineData(false,false,true,true,true)]
    [InlineData(false,false,true,false,false)]
    [InlineData(false,false,false,true,false)]
    public void Card_action_visibility_does_not_treat_pointer_focus_as_keyboard_navigation(bool menu,bool hover,bool focused,bool keyboard,bool expected)
        =>Assert.Equal(expected,NativeWindow.RevealGalleryActions(menu,hover,focused,keyboard));

    [Fact]
    public Task Card_selection_mark_is_empty_then_checked_with_stable_glyph()=>NativeOverlayTests.Sta(()=>{
        var button=new Button();
        NativeWindow.ApplyGallerySelectionMark(button,false);
        var mark=Assert.IsType<VIcon>(button.Content);
        Assert.Equal("check",mark.TagKey());Assert.Equal(Visibility.Hidden,mark.Visibility);
        Assert.Equal(System.Windows.Media.Color.FromArgb(0x66,10,10,12),Assert.IsType<System.Windows.Media.SolidColorBrush>(button.Background).Color);
        foreach(bool selected in new[]{true,false,true,false})
        {
            NativeWindow.ApplyGallerySelectionMark(button,selected);
            Assert.Same(mark,button.Content);
            Assert.Equal(selected?Visibility.Visible:Visibility.Hidden,mark.Visibility);
        }
        return Task.CompletedTask;
    });

    [Fact]
    public Task Toolbar_count_badge_keeps_identity_and_distinguishes_unknown_zero_and_positive()=>NativeOverlayTests.Sta(()=>{
        var button=new Button{Content=new StackPanel{Orientation=Orientation.Horizontal,Children={new VIcon("check"),new TextBlock{Text="Mark all as seen"}}}};
        NativeWindow.SetGalleryCountBadge(button,null,"Badge");
        var panel=(StackPanel)button.Content;var grid=Assert.IsType<Grid>(panel.Children[0]);
        var badge=grid.Children.OfType<Border>().Single();
        Assert.Equal(Visibility.Collapsed,badge.Visibility);
        NativeWindow.SetGalleryCountBadge(button,0,"Badge");Assert.Equal(Visibility.Visible,badge.Visibility);
        Assert.Equal("0",((TextBlock)badge.Child).Text);
        NativeWindow.SetGalleryCountBadge(button,1234,"Badge");Assert.Same(badge,grid.Children.OfType<Border>().Single());
        Assert.Equal(1234.ToString("N0"),((TextBlock)badge.Child).Text);
        ((TextBlock)panel.Children[1]).Visibility=Visibility.Collapsed;
        button.Measure(new Size(200,28));button.Arrange(new Rect(0,0,button.DesiredSize.Width,28));button.UpdateLayout();
        Assert.True(badge.ActualWidth>=14&&badge.ActualHeight>=14);
        Assert.True(badge.TranslatePoint(new Point(badge.ActualWidth,badge.ActualHeight),button).X<=button.ActualWidth+1);
        NativeWindow.SetGalleryCountBadge(button,null,"Badge");Assert.Equal(Visibility.Collapsed,badge.Visibility);
        return Task.CompletedTask;
    });

    [Fact]
    public Task Clip_menu_groups_actions_and_marks_delete_as_destructive()=>NativeOverlayTests.Sta(async()=>
    {
        var window=new NativeWindow();
        try
        {
            var root=(FrameworkElement)window.Content;
            root.Measure(new Size(1440,900));root.Arrange(new Rect(0,0,1440,900));root.UpdateLayout();
            var target=(FrameworkElement)window.FindName("SearchChrome");
            string[] labels=["Watch","Quick edit","Advanced","Favorite","Rename","Edit details","Assign game folder","Cross-game collections","Move to deleted"];
            var menu=window.PrepareGalleryMenu(target,labels.Select(label=>(label,(Action)(()=>{}))),false,_=>{});
            Assert.Equal(labels,menu.Items.OfType<MenuItem>().Select(item=>(string)item.Header));
            Assert.Equal(3,menu.Items.OfType<Separator>().Count());
            Assert.All(menu.Items.OfType<MenuItem>(),item=>Assert.IsType<VIcon>(item.Icon));
            var delete=menu.Items.OfType<MenuItem>().Last();
            Assert.Equal(("trash",3,true),NativeWindow.GalleryMenuAppearance("Move to deleted"));
            Assert.NotNull(delete.ReadLocalValue(Control.ForegroundProperty));
            window.CloseGalleryMenu();
            await Task.CompletedTask;
        }
        finally{typeof(NativeWindow).GetMethod("DisposeWindow",BindingFlags.Instance|BindingFlags.NonPublic)!.Invoke(window,null);}
    });

    [Fact]
    public Task Shared_menu_lifecycle_closes_on_outside_click_recycle_and_command_without_popup_hwnd()=>NativeOverlayTests.Sta(async()=>
    {
        var window=new NativeWindow();
        try
        {
            var root=(FrameworkElement)window.Content;
            root.Measure(new Size(1440,900));root.Arrange(new Rect(0,0,1440,900));root.UpdateLayout();
            var target=(FrameworkElement)window.FindName("SearchChrome");
            var states=new List<bool>();int invoked=0;
            ContextMenu Prepare()=>window.PrepareGalleryMenu(target,[("Test",()=>invoked++)],false,states.Add);
            var first=Prepare();
            Assert.False(first.StaysOpen);
            Assert.Same(first,target.ContextMenu);
            Assert.Equal(new[]{true},states);
            // Deliver the actual routed window outside-pointer handler, without an OS event or visible popup.
            window.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice,0,MouseButton.Left){RoutedEvent=Mouse.PreviewMouseDownEvent});
            Assert.Null(target.ContextMenu);Assert.Equal(new[]{true,false},states);
            first.RaiseEvent(new RoutedEventArgs(ContextMenu.ClosedEvent));
            Assert.Equal(new[]{true,false},states);

            states.Clear();var second=Prepare();var third=Prepare();
            Assert.Equal(new[]{true,false,true},states);
            second.RaiseEvent(new RoutedEventArgs(ContextMenu.ClosedEvent));
            Assert.Same(third,target.ContextMenu);
            target.RaiseEvent(new RoutedEventArgs(FrameworkElement.UnloadedEvent));
            Assert.Null(target.ContextMenu);Assert.Equal(new[]{true,false,true,false},states);
            states.Clear();var fourth=Prepare();
            var item=Assert.IsType<MenuItem>(fourth.Items[0]);
            item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            Assert.Equal(1,invoked);Assert.Null(target.ContextMenu);
            Assert.Equal(new[]{true,false},states);

            states.Clear();Prepare();
            var overlay=window.ShowInWindowOverlayAsync("Test",300,s=>{s.Complete();return new TextBlock{Text="Test"};});
            Assert.True(await overlay);Assert.Null(target.ContextMenu);
            Assert.Equal(new[]{true,false},states);
        }
        finally{typeof(NativeWindow).GetMethod("DisposeWindow",BindingFlags.Instance|BindingFlags.NonPublic)!.Invoke(window,null);}
    });
}
