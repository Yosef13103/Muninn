using System.Reflection;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using QuickClip.NativeUi;

namespace QuickClip.Tests;

[Collection("Exclusive routing settings file")]
public sealed class V22GalleryReturnTests
{
    private const BindingFlags Hidden = BindingFlags.Instance | BindingFlags.NonPublic;
    private static void Set(NativeWindow window,string name,object value) =>
        typeof(NativeWindow).GetField(name,Hidden)!.SetValue(window,value);
    private static object? Call(NativeWindow window,string name,params object[] args) =>
        typeof(NativeWindow).GetMethod(name,Hidden)!.Invoke(window,args);

    // Keep the older partial-seam test untouched. This exercises the current
    // production destination method over a real, empty disposable index.
    [Fact]
    public Task P8_actual_return_from_collapsed_editor_header_restores_geometry_and_instances() =>
        NativeOverlayTests.Sta(async () =>
    {
        Assert.True(AppSettings.SaveDisabled);
        Assert.False(NativeWindow.LiveRecorderAllowed);
        Assert.Equal("1",Environment.GetEnvironmentVariable("QUICKCLIP_CI"));
        var settings=AppSettings.Current;
        var prior=(settings.ClipsFolder,settings.AdditionalClipSources,settings.LibraryExclusions,settings.EnableLibraryIndex);
        var scratch=Directory.CreateTempSubdirectory("v22-gallery-");
        NativeWindow? window=null;
        try
        {
            settings.ClipsFolder=scratch.FullName;
            settings.AdditionalClipSources=[];
            settings.LibraryExclusions=[];
            settings.EnableLibraryIndex=true;
            window=new NativeWindow();
            Set(window,"libraryReady",true);
            await window.RefreshAsync(true);
            window.Width=1440;window.Height=900;
            var root=(FrameworkElement)window.Content;
            var header=(FrameworkElement)window.FindName("GalleryHeader");
            var actions=(Panel)window.FindName("GalleryActions");
            var heading=(Panel)window.FindName("Heading");
            void Arrange()
            {
                root.Measure(new Size(1440,900));
                root.Arrange(new Rect(0,0,1440,900));
                root.UpdateLayout();
            }
            Call(window,"ApplyViewport",false);Arrange();
            var original=actions.Children.Cast<UIElement>().ToArray();
            var originalHeading=heading.Children.Cast<UIElement>().ToArray();
            Assert.True(header.ActualWidth>0 && header.ActualHeight>0);
            Assert.NotEmpty(original);
            Set(window,"page","Editor");
            Call(window,"ShowMediaHeader",true);
            heading.Children.Clear();actions.Children.Clear();
            Call(window,"ApplyViewport",false);Arrange();
            Assert.Equal(Visibility.Collapsed,header.Visibility);
            Assert.Equal(0,header.ActualHeight);
            // No real decoder/active clip is opened; production return itself
            // performs the destination visibility, layout and real index refresh.
            await (Task)Call(window,"ReturnToLibraryAsync")!;
            Arrange();
            Assert.Equal(Visibility.Visible,header.Visibility);
            Assert.True(header.ActualWidth>0 && header.ActualHeight>0);
            Assert.Equal(original,actions.Children.Cast<UIElement>().ToArray());
            Assert.Equal(originalHeading,heading.Children.Cast<UIElement>().ToArray());
            Assert.Equal("",typeof(NativeWindow).GetField("error",Hidden)!.GetValue(window));
            var a=actions.TransformToAncestor(header).TransformBounds(new Rect(actions.RenderSize));
            var h=heading.TransformToAncestor(header).TransformBounds(new Rect(heading.RenderSize));
            Assert.True(a.Width>0 && h.Width>0 && a.Right<=header.ActualWidth+1);
            Assert.True(Rect.Intersect(a,h).IsEmpty || Rect.Intersect(a,h).Width<=1 || Rect.Intersect(a,h).Height<=1);
        }
        finally
        {
            if(window!=null)Call(window,"DisposeWindow");
            (settings.ClipsFolder,settings.AdditionalClipSources,settings.LibraryExclusions,settings.EnableLibraryIndex)=prior;
            scratch.Delete(true);
        }
    });
}
