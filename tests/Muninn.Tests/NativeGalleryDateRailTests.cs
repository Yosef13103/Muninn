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
    public void Projected_range_reserves_the_unloaded_suffix_and_targets_the_last_clip()
    {
        Assert.Equal(9500d,NativeWindow.DateRailRange(2000,500,100,500));
        Assert.Equal(9500d,NativeWindow.DateRailRange(6000,500,300,500));
        Assert.Equal(9500d,NativeWindow.DateRailRange(10000,500,500,500));
        Assert.Equal(0d,NativeWindow.DateRailRange(200,500,7,7));
        Assert.Equal(0,NativeWindow.DateRailClip(0,500));
        Assert.Equal(250,NativeWindow.DateRailClip(.5,500));
        Assert.Equal(499,NativeWindow.DateRailClip(1,500));
    }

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
            // The synthetic rows below replace startup. Enter its completed state so date jumps
            // are admitted while exercising the same busy guard as the production gallery.
            typeof(NativeWindow).GetField("loading",Flags)!.SetValue(window,false);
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
            Assert.False(rail.IsSnapToTickEnabled);
            Assert.InRange(rail.Value,.00001,.1);
            Assert.Equal(viewport.VerticalOffset/viewport.ScrollableHeight,rail.Value,5);
            rail.Value=.25;
            await Dispatcher.Yield(DispatcherPriority.ContextIdle);
            Layout();
            Assert.InRange(viewport.VerticalOffset/viewport.ScrollableHeight,.245,.255);
            Assert.Equal(firstLabel,label.Text);
            viewport.ScrollToBottom();
            await Dispatcher.Yield(DispatcherPriority.ContextIdle);
            Layout();
            Assert.Equal(1d,rail.Value);
            Assert.NotEqual(firstLabel,label.Text);

            // The final viewport spans several sparse dates. Its top row belongs to the
            // second of four groups, but the bottom of the rail must track the final date.
            var dates=new[]{new DateTime(2026,3,1),new DateTime(2026,2,23),new DateTime(2024,8,8),new DateTime(2024,8,6)};
            var sparse=Enumerable.Range(0,80).Select(i=>new ClipDto($"sparse-{i}","Fixture","Fixture",
                new DateTimeOffset(dates[i<40?0:i<78?1:i-76]).ToString("O"),1,1,false,false,[],null)).ToArray();
            var ordered=new Muninn.Gallery.ClipItem[sparse.Length];
            var sparseState=new NativeGalleryWindow(new LibrarySnapshot(ordered,1),null!,[],ordered,80,sparse)
                {Dates=[(dates[0],0),(dates[1],40),(dates[2],78),(dates[3],79)]};
            windowState.SetValue(window,sparseState);
            list.ItemsSource=sparse.Select((clip,i)=>new NativeGalleryRow(window,"heading",$"Day {i}","",[clip],700,50,1)).ToArray();
            Layout();
            viewport.ScrollToBottom();
            await Dispatcher.Yield(DispatcherPriority.ContextIdle);
            Layout();
            Assert.Equal(1d,rail.Value);
            Assert.Equal(dates[^1].ToString("D",CultureInfo.CurrentCulture),label.Text);
            rail.Value=.75;
            await Dispatcher.Yield(DispatcherPriority.ContextIdle);
            Layout();
            Assert.InRange(viewport.VerticalOffset/viewport.ScrollableHeight,.745,.755);
            Assert.Equal(dates[1].ToString("D",CultureInfo.CurrentCulture),label.Text);
            rail.Value=1;
            await Dispatcher.Yield(DispatcherPriority.ContextIdle);
            Layout();
            Assert.Equal(viewport.ScrollableHeight,viewport.VerticalOffset,3);
            Assert.Equal(dates[^1].ToString("D",CultureInfo.CurrentCulture),label.Text);
            rail.Value=0;
            await Dispatcher.Yield(DispatcherPriority.ContextIdle);
            Layout();
            Assert.Equal(0d,viewport.VerticalOffset);
            Assert.Equal(dates[0].ToString("D",CultureInfo.CurrentCulture),label.Text);

            // Hold a synthetic continuation in flight. The end of its prefix is not the end of
            // the gallery, and the most recent drag must win when the remaining rows arrive.
            var appending=typeof(NativeWindow).GetField("galleryAppending",Flags)!;
            appending.SetValue(window,true);
            var fullRows=list.ItemsSource.Cast<NativeGalleryRow>().ToArray();
            windowState.SetValue(window,sparseState with {Scanned=40,Items=sparse[..40]});
            list.ItemsSource=fullRows[..40];
            Layout();
            viewport.ScrollToBottom();
            await Dispatcher.Yield(DispatcherPriority.ContextIdle);
            Layout();
            Assert.InRange(rail.Value,.1,.5);
            rail.Value=1;
            Assert.Equal(dates[^1].ToString("D",CultureInfo.CurrentCulture),label.Text);
            rail.Value=.75;
            windowState.SetValue(window,sparseState);
            list.ItemsSource=fullRows;
            Layout();
            appending.SetValue(window,false);
            Invoke("ResumePendingDateJump");
            await Dispatcher.Yield(DispatcherPriority.ContextIdle);
            Layout();
            Assert.InRange(viewport.VerticalOffset/viewport.ScrollableHeight,.745,.755);
            Assert.Equal(dates[1].ToString("D",CultureInfo.CurrentCulture),label.Text);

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