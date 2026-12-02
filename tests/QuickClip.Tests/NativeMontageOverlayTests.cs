using System.Reflection;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using QuickClip.Gallery;
using QuickClip.Media;
using QuickClip.NativeUi;

namespace QuickClip.Tests;

[Collection("WPF controls")]
public sealed class NativeMontageOverlayTests
{
    private static IEnumerable<T> Children<T>(DependencyObject node) where T:DependencyObject
    {
        if(node is T found)yield return found;
        for(int i=0;i<VisualTreeHelper.GetChildrenCount(node);i++)
            foreach(var child in Children<T>(VisualTreeHelper.GetChild(node,i)))yield return child;
    }
    private static T Find<T>(DependencyObject node,string id) where T:FrameworkElement=>
        Children<T>(node).Single(x=>AutomationProperties.GetAutomationId(x)==id);
    private static void Click(DependencyObject node,string id)=>Find<Button>(node,id).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    private static async Task Wait(Func<bool> condition)
    {
        var end=DateTime.UtcNow.AddSeconds(8);
        while(!condition()&&DateTime.UtcNow<end)await Task.Delay(20);
        Assert.True(condition());
    }
    private static bool IsBlue(Image image)
    {
        if(image.Source is not BitmapSource frame)return false;
        byte[] pixel=new byte[4];
        frame.CopyPixels(new Int32Rect(frame.PixelWidth/2,frame.PixelHeight/2,1,1),pixel,4,0);
        return pixel[0]>150&&pixel[1]<85&&pixel[2]<85;
    }

    [Fact]
    public async Task Actual_projects_overlay_selection_seek_reorder_and_corrupt_open_release_decoder()
    {
        Assert.True(AppSettings.SaveDisabled);
        var scratch=Directory.CreateTempSubdirectory("montage-overlay-");
        var settings=AppSettings.Current;
        var old=(settings.ClipsFolder,settings.AdditionalClipSources,settings.LibraryExclusions,settings.EnableLibraryIndex);
        try
        {
            string root=scratch.CreateSubdirectory("clips").FullName;
            string a=Path.Combine(root,"a.mp4"),b=Path.Combine(root,"b.mp4");
            foreach(var pair in new[]{(a,"red"),(b,"blue")})
                await MediaFixture.Run(["-f","lavfi","-i",$"color=c={pair.Item2}:s=160x90:r=20","-t","2","-an","-c:v","libx264","-threads","1",pair.Item1]);
            var workspace=new ProjectWorkspace(root,()=>true);
            var good=workspace.Create("Good");await workspace.AddAsync(good,[MediaSource.Capture(a),MediaSource.Capture(b)],default);
            var bad=workspace.Create("Bad");
            string badMetadata=Path.Combine(bad.Folder,"project.json");File.WriteAllText(badMetadata,"{bad json");
            var badBytes=File.ReadAllBytes(badMetadata);
            settings.ClipsFolder=root;settings.AdditionalClipSources=[];settings.LibraryExclusions=[];settings.EnableLibraryIndex=true;
            await NativeOverlayTests.Sta(async()=>{
                var window=new NativeWindow();
                Task? pending=null;
                const BindingFlags flags=BindingFlags.Instance|BindingFlags.NonPublic;
                try
                {
                    typeof(NativeWindow).GetField("libraryReady",flags)!.SetValue(window,true);
                    var visual=(FrameworkElement)window.Content;
                    void Layout(){visual.Measure(new Size(1100,850));visual.Arrange(new Rect(0,0,1100,850));visual.UpdateLayout();}
                    pending=(Task)typeof(NativeWindow).GetMethod("ManageProjectsAsync",flags)!.Invoke(window,new object?[]{null})!;
                    await Wait(()=>{Layout();return Children<ListBox>(visual).Any(x=>AutomationProperties.GetAutomationId(x)=="ProjectList");});
                    var projects=Find<ListBox>(visual,"ProjectList");
                    var members=Find<ListBox>(visual,"ProjectClipOrder");
                    var preview=Find<NativeMontagePreview>(visual,"ProjectPreview");
                    var image=Find<Image>(visual,"ProjectPreviewVideo");
                    var seek=Find<Slider>(visual,"ProjectPreviewSeek");
                    projects.SelectedItem=projects.Items.Cast<ProjectSummary>().Single(x=>x.Folder==good.Folder);
                    await Wait(()=>preview.Snapshot is {Ready:true,Index:0}&&members.SelectedIndex==0&&image.Source!=null);
                    members.SelectedIndex=1;
                    await Wait(()=>preview.Snapshot is {Ready:true,Index:1}&&IsBlue(image));
                    seek.Value=2.7;
                    await Wait(()=>preview.Snapshot is {Ready:true,Index:1,Offset:> .55 and < .9}&&IsBlue(image));
                    Click(visual,"ProjectMoveUp");
                    await Wait(()=>members.IsEnabled&&preview.Snapshot is {Ready:true,Index:0,Offset:> .55 and < .9}&&IsBlue(image));
                    Assert.Equal(0,members.SelectedIndex);
                    Assert.Equal(new[]{"b.mp4","a.mp4"},workspace.Open(good.Folder).Clips.Select(Path.GetFileName));
                    projects.SelectedItem=projects.Items.Cast<ProjectSummary>().Single(x=>x.Folder==bad.Folder);
                    await Wait(()=>members.Items.Count==0&&preview.Snapshot==null&&image.Source==null);
                    Assert.Equal(badBytes,File.ReadAllBytes(badMetadata));
                    Click(visual,"ProjectClose");
                    await pending.WaitAsync(TimeSpan.FromSeconds(8));pending=null;
                    using var released=new FileStream(good.Clips[0],FileMode.Open,FileAccess.Read,FileShare.None);
                }
                finally
                {
                    if(pending!=null)
                    {
                        var overlay=(NativeOverlaySession?)typeof(NativeWindow).GetField("activeOverlay",flags)!.GetValue(window);
                        overlay?.CancelLifetime();await pending.WaitAsync(TimeSpan.FromSeconds(8));
                    }
                    typeof(NativeWindow).GetMethod("DisposeWindow",flags)!.Invoke(window,null);
                }
            });
        }
        finally
        {
            (settings.ClipsFolder,settings.AdditionalClipSources,settings.LibraryExclusions,settings.EnableLibraryIndex)=old;
            scratch.Delete(true);
        }
    }
}