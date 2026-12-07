using QuickClip.NativeUi;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace QuickClip.Tests;

[Collection("WPF controls")]
public sealed class XiGalleryIdentityArtworkTests
{
    [Theory]
    [InlineData("Discord",null,"discord")]
    [InlineData("discord",null,"discord")]
    [InlineData("Desktop",null,"monitor")]
    [InlineData("Discord","steam:123","pad")]
    [InlineData("Desktop","manual:123","pad")]
    [InlineData("Desktop Dungeons",null,"pad")]
    [InlineData("Discord Adventure",null,"pad")]
    public void Built_in_contexts_have_exact_vector_identity(string name,string? id,string expected)
        =>Assert.Equal(expected,NativeWindow.GalleryIdentityGlyph(name,id,"pad"));

    [Fact]
    public async Task Both_vectors_render_nonempty_at_sidebar_size()
    {
        var done=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread=new Thread(()=>{
            try
            {
                foreach(var key in new[]{"discord","monitor"})
                {
                    Assert.True(VIcon.Has(key));
                    var icon=new VIcon(key,16){Ink=Brushes.White};
                    icon.Measure(new Size(16,16));icon.Arrange(new Rect(0,0,16,16));icon.UpdateLayout();
                    var image=new RenderTargetBitmap(16,16,96,96,PixelFormats.Pbgra32);
                    image.Render(icon);var pixels=new byte[16*16*4];image.CopyPixels(pixels,16*4,0);
                    Assert.True(Enumerable.Range(0,256).Count(i=>pixels[i*4+3]>0)>10);
                }
                done.SetResult();
            }
            catch(Exception ex){done.SetException(ex);}
        }){IsBackground=true};
        thread.SetApartmentState(ApartmentState.STA);thread.Start();await done.Task.WaitAsync(TimeSpan.FromSeconds(20));
    }
}