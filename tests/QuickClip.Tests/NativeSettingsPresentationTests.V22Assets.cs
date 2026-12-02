using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using QuickClip.NativeUi;
using QuickClip.Shell;
using Button = System.Windows.Controls.Button;

namespace QuickClip.Tests;

public sealed partial class NativeSettingsPresentationTests
{
    // Real image decoder and actual picker event/validation path with a
    // disposable persistence callback. No OS picker or hardware opened.
    [Fact]
    public Task P8_rejected_image_keeps_previous_persisted_choice_and_recovers_picker() => NativeOverlayTests.Sta(async () =>
    {
        Assert.True(AppSettings.SaveDisabled);
        Assert.False(NativeWindow.LiveRecorderAllowed);
        var scratch = Directory.CreateTempSubdirectory("v22-asset-");
        try
        {
            string old = Path.Combine(scratch.FullName,"old.png");
            string next = Path.Combine(scratch.FullName,"next.png");
            string bad = Path.Combine(scratch.FullName,"oversize.png");
            string profile = Path.Combine(scratch.FullName,"settings.json");
            void WritePng(string path,int width)
            {
                var bitmap=BitmapSource.Create(width,8,96,96,PixelFormats.Bgra32,null,new byte[width*8*4],width*4);
                var encoder=new PngBitmapEncoder();
                encoder.Frames.Add(BitmapFrame.Create(bitmap));
                using var file=File.Create(path);
                encoder.Save(file);
            }
            WritePng(old,16);WritePng(next,24);
            using(var file=File.Create(bad))file.SetLength(ClipOverlayImage.MaxBytes+1);
            var settings = new AppSettings { ClipOverlay = new ClipOverlayOptions { ImagePath=old } };
            File.WriteAllText(profile,settings.ToJson());
            byte[] before=File.ReadAllBytes(profile);
            int writes=0,decodes=0;
            string selected=bad;
            bool Commit(string? path) => NativeSettingCommit.TrySet(()=>settings.ClipOverlay,
                value=>settings.ClipOverlay=value,settings.ClipOverlay with { ImagePath=path },()=>{
                    File.WriteAllText(profile,settings.ToJson());writes++;return true;
                });
            var view=View();
            var panel=view.CreateFeedbackAssetPicker("Custom image",()=>true,()=>settings.ClipOverlay.ImagePath,
                ()=>selected,async path=>{
                    decodes++;
                    var asset=await ClipOverlayImage.LoadAssetAsync(path);
                    return asset==null?null:()=>Commit(path);
                },()=>Commit(null),_=>{});
            var choose=Find<Button>(panel,"Customimage:Choose");
            var reset=Find<Button>(panel,"Customimage:Reset");
            var status=Find<TextBlock>(panel,"Customimage:Status");
            async Task Pick()
            {
                choose.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                var end=DateTime.UtcNow+TimeSpan.FromSeconds(5);
                while(!choose.IsEnabled && DateTime.UtcNow<end)
                {await Task.Delay(10);await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);}
                Assert.True(choose.IsEnabled && reset.IsEnabled);
            }
            await Pick();
            Assert.Equal(1,decodes);
            Assert.Equal(0,writes);
            Assert.Equal(before,File.ReadAllBytes(profile));
            Assert.Equal(old,settings.ClipOverlay.ImagePath);
            Assert.Contains("rejected",status.Text,StringComparison.OrdinalIgnoreCase);
            selected=next;
            await Pick();
            Assert.Equal(2,decodes);
            Assert.Equal(1,writes);
            Assert.Equal(next,AppSettings.Parse(File.ReadAllText(profile)).ClipOverlay.ImagePath);
            Assert.True(File.Exists(old) && File.Exists(next) && File.Exists(bad));
        }
        finally { scratch.Delete(true); }
    });
}
