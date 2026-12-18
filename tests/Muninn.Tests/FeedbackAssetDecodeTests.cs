using System.Windows.Media;
using System.Windows.Media.Imaging;
using Muninn.Media;
using Muninn.Shell;

namespace Muninn.Tests;

/// <summary>Real decoding of every format the saved image offers, from generated fixtures only.
/// A picker accepting an extension is not evidence; a decoded frame is.</summary>
public sealed class FeedbackAssetDecodeTests : IDisposable
{
    private readonly DirectoryInfo folder = Directory.CreateTempSubdirectory("fb-asset-");
    public void Dispose() => folder.Delete(true);
    private string PathOf(string name) => System.IO.Path.Combine(folder.FullName, name);

    private async Task Generate(string name, params string[] args)
    {
        Assert.NotNull(Deps.FFmpeg);
        var (code, _, error) = await Proc.RunAsync(Deps.FFmpeg!,
            [.. new[] { "-hide_banner", "-loglevel", "error", "-nostdin", "-y" }, .. args, PathOf(name)], CancellationToken.None);
        Assert.True(code == 0, name + ": " + error);
    }

    private static void SaveStill(BitmapEncoder encoder, string path, int width, int height)
    {
        var pixels = new byte[width * height * 4];
        for (int y = 0; y < height; y++)
            for (int x = 0; x < width; x++)
            {
                int i = (y * width + x) * 4;
                pixels[i] = 200;
                pixels[i + 1] = 80;
                pixels[i + 2] = 120;
                pixels[i + 3] = (byte)(x < width / 2 ? 0 : 255);
            }
        encoder.Frames.Add(BitmapFrame.Create(BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgra32, null, pixels, width * 4)));
        using var file = File.Create(path);
        encoder.Save(file);
    }

    private static byte Alpha(BitmapSource bitmap, int x, int y)
    {
        var converted = new FormatConvertedBitmap(bitmap, PixelFormats.Bgra32, null, 0);
        var pixel = new byte[4];
        converted.CopyPixels(new System.Windows.Int32Rect(x, y, 1, 1), pixel, 4, 0);
        return pixel[3];
    }

    [Fact]
    public async Task Png_keeps_transparency_and_jpeg_decodes_as_one_bounded_opaque_frame()
    {
        SaveStill(new PngBitmapEncoder(), PathOf("still.png"), 300, 200);
        var png = Assert.IsType<ClipOverlayImage.Asset>(await ClipOverlayImage.LoadAssetAsync(PathOf("still.png")));
        Assert.Single(png.Frames);
        Assert.Equal(128, png.First.PixelWidth);
        Assert.True(png.First.IsFrozen);
        Assert.Equal(0, Alpha(png.First, 4, png.First.PixelHeight / 2));
        Assert.Equal(255, Alpha(png.First, png.First.PixelWidth - 4, png.First.PixelHeight / 2));
        foreach (string name in new[] { "still.jpg", "still.jpeg" })
        {
            SaveStill(new JpegBitmapEncoder(), PathOf(name), 200, 300);
            var jpeg = Assert.IsType<ClipOverlayImage.Asset>(await ClipOverlayImage.LoadAssetAsync(PathOf(name)));
            Assert.Single(jpeg.Frames);
            Assert.Equal(128, jpeg.First.PixelHeight);
            Assert.Equal(255, Alpha(jpeg.First, 4, 4));
        }
    }

    [Fact]
    public async Task Animated_gif_decodes_every_frame_with_its_delay_and_the_frame_budget_rejects()
    {
        await Generate("spin.gif", "-f", "lavfi", "-i", "testsrc=size=64x48:rate=5", "-frames:v", "6");
        var gif = Assert.IsType<ClipOverlayImage.Asset>(await ClipOverlayImage.LoadAssetAsync(PathOf("spin.gif")));
        Assert.Equal(6, gif.Frames.Length);
        Assert.All(gif.Frames, frame => Assert.Equal(TimeSpan.FromMilliseconds(200), frame.Delay));
        await Generate("long.gif", "-f", "lavfi", "-i", "testsrc=size=16x16:rate=25", "-frames:v", "121");
        Assert.Null(await ClipOverlayImage.LoadAssetAsync(PathOf("long.gif")));
    }

    [Fact]
    public async Task Single_frame_webp_decodes_and_animated_webp_is_refused()
    {
        await Generate("still.webp", "-f", "lavfi", "-i", "color=c=red:size=64x64", "-frames:v", "1", "-c:v", "libwebp");
        var webp = await ClipOverlayImage.LoadAssetAsync(PathOf("still.webp"));
        Assert.NotNull(webp);
        Assert.Single(webp!.Frames);
        Assert.Equal(64, webp.First.PixelWidth);
        SaveStill(new PngBitmapEncoder(), PathOf("webp-alpha.png"), 256, 128);
        await Generate("alpha.webp", "-i", PathOf("webp-alpha.png"), "-frames:v", "1", "-c:v", "libwebp", "-lossless", "1");
        var decoded = Assert.IsType<ClipOverlayImage.Asset>(await ClipOverlayImage.LoadAssetAsync(PathOf("alpha.webp")));
        Assert.Equal((128, 64), (decoded.First.PixelWidth, decoded.First.PixelHeight));
        Assert.Equal(0, Alpha(decoded.First, 8, 16));
        Assert.Equal(255, Alpha(decoded.First, 110, 16));
        await Generate("anim.webp", "-f", "lavfi", "-i", "testsrc=size=64x64:rate=5", "-frames:v", "4", "-c:v", "libwebp_anim", "-loop", "0");
        Assert.Null(await ClipOverlayImage.LoadAssetAsync(PathOf("anim.webp")));
    }

    [Fact]
    public async Task Transparent_webm_decodes_bounded_frames_and_an_opaque_webm_is_refused()
    {
        await Generate("alpha.webm", "-f", "lavfi", "-i", "color=c=blue@0.5:size=320x180:rate=10:duration=1,format=yuva420p",
            "-c:v", "libvpx-vp9", "-pix_fmt", "yuva420p", "-auto-alt-ref", "0");
        var webm = Assert.IsType<ClipOverlayImage.Asset>(await ClipOverlayImage.LoadAssetAsync(PathOf("alpha.webm")));
        Assert.InRange(webm.Frames.Length, 8, WebmOverlayAnimation.MaxFrames);
        Assert.True(Math.Max(webm.First.PixelWidth, webm.First.PixelHeight) <= WebmOverlayAnimation.MaxOutputDimension);
        Assert.InRange(Alpha(webm.First, 4, 4), (byte)1, (byte)254);
        await Generate("opaque.webm", "-f", "lavfi", "-i", "color=c=blue:size=64x64:rate=10:duration=1",
            "-c:v", "libvpx-vp9", "-pix_fmt", "yuv420p");
        Assert.Null(await ClipOverlayImage.LoadAssetAsync(PathOf("opaque.webm")));
    }

    [Fact]
    public async Task Corrupt_oversized_and_unsupported_files_are_refused()
    {
        foreach (string name in new[] { "broken.png", "broken.jpg", "broken.gif", "broken.webp", "broken.webm", "notes.bmp" })
        {
            File.WriteAllText(PathOf(name), "not an image");
            Assert.Null(await ClipOverlayImage.LoadAssetAsync(PathOf(name)));
        }
        foreach (string name in new[] { "huge.png", "huge.webm" })
        {
            using (var file = File.Create(PathOf(name))) file.SetLength(ClipOverlayImage.MaxBytes + 1);
            Assert.Null(await ClipOverlayImage.LoadAssetAsync(PathOf(name)));
        }
        Assert.Null(await ClipOverlayImage.LoadAssetAsync(PathOf("absent.gif")));
    }
}
