using System.Globalization;
using System.Reflection;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Threading;
using System.Windows.Interop;
using Muninn.NativeUi;
using Muninn.Web;

namespace Muninn.Tests;

[Collection("WPF controls")]
public sealed class NativeGalleryDateRailTests
{
    [Fact]
    public Task Date_rail_replaces_only_viewport_chrome_and_uses_localized_label()=>NativeOverlayTests.Sta(async()=>{
        Assert.True(AppSettings.SaveDisabled);
        var window=new NativeWindow();
        const BindingFlags Flags=BindingFlags.Instance|BindingFlags.NonPublic;
        void Invoke(string name)=>typeof(NativeWindow).GetMethod(name,Flags)!.Invoke(window,null);
        var visual=(FrameworkElement)window.Content;
        void Layout(){visual.Measure(new Size(960,620));visual.Arrange(new Rect(0,0,960,620));visual.UpdateLayout();}
        var culture=CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture=CultureInfo.GetCultureInfo("fr-FR");
            typeof(NativeWindow).GetField("page",Flags)!.SetValue(window,"Clips");
            var list=(ListBox)window.FindName("GalleryList");
            var rail=(Slider)window.FindName("GalleryDates");
            var label=(TextBlock)window.FindName("DatePreviewLabel");
            var bubble=(Border)window.FindName("DatePreview");
            // Render the real gallery visual tree in a hidden source without showing the
            // app window (which would run its library startup and recorder hooks).
            using var source=new HwndSource(new HwndSourceParameters("Muninn date-rail fixture",960,620){WindowStyle=0});
            window.Content=null;
            source.RootVisual=visual;
            var day=new DateTime(2026,12,19);
            var state=new NativeGalleryWindow(new LibrarySnapshot([],0),null!,[],[],0,[]){Dates=[(day,0),(day.AddDays(-1),1)]};
            var windowState=typeof(NativeWindow).GetField("galleryWindow",Flags)!;
            windowState.SetValue(window,state);
            Invoke("UpdateDateRail");
            Layout();
            var viewport=Assert.IsType<ScrollViewer>(list.Template.FindName("Viewport",list));
            Assert.Equal(Visibility.Visible,rail.Visibility);
            Assert.True(rail.Focusable);
            Assert.True(rail.IsMoveToPointEnabled);
            Assert.Equal(ScrollBarVisibility.Hidden,viewport.VerticalScrollBarVisibility);
            Assert.Equal(Visibility.Collapsed,viewport.ComputedVerticalScrollBarVisibility);
            Assert.True(viewport.CanContentScroll);
            Assert.True(VirtualizingPanel.GetIsVirtualizing(list));
            Assert.Equal(VirtualizationMode.Recycling,VirtualizingPanel.GetVirtualizationMode(list));

            var scrollContent=Enumerable.Range(0,120).Select(i=>new NativeGalleryRow(window,"heading",
                $"Day {i}","",[new ClipDto($"fixture-{i}","Fixture","Fixture",
                    new DateTimeOffset(day.AddDays(i<60?0:-1)).ToString("O"),
                    1,1,false,false,[],null)],700,65,1)).ToArray();
            list.ItemsSource=scrollContent;
            Layout();
            Assert.True(viewport.ScrollableHeight>0);
            viewport.LineDown();
            await Dispatcher.Yield(DispatcherPriority.ContextIdle);
            Layout();
            Assert.True(viewport.VerticalOffset>0);

            Invoke("ShowDate");
            Assert.Equal(day.ToString("D",CultureInfo.CurrentCulture),label.Text);
            Assert.Equal(label.Text,AutomationProperties.GetItemStatus(rail));
            Assert.Equal(Visibility.Visible,bubble.Visibility);
            string firstLabel=label.Text;
            viewport.ScrollToBottom();
            await Dispatcher.Yield(DispatcherPriority.ContextIdle);
            Layout();
            Assert.Equal(1d,rail.Value);
            Assert.NotEqual(firstLabel,label.Text);

            windowState.SetValue(window,state with {Dates=[(day,0)]});
            Invoke("UpdateDateRail");
            Layout();
            Assert.Equal(Visibility.Collapsed,rail.Visibility);
            Assert.Equal(Visibility.Collapsed,bubble.Visibility);
            Assert.Equal(ScrollBarVisibility.Auto,viewport.VerticalScrollBarVisibility);
            Assert.Equal(Visibility.Visible,viewport.ComputedVerticalScrollBarVisibility);
        }
        finally
        {
            CultureInfo.CurrentCulture=culture;
            Invoke("DisposeWindow");
        }
    });
}