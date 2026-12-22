using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Muninn.Recording;

namespace Muninn.Shell;

internal enum RecordingBadge { Off, Standby, Game, Desktop, Companion, Manual }

internal static class RecordingStatusIcon
{
    internal static RecordingBadge From(bool enabled, RecorderState state, FullRecordingPhase phase = FullRecordingPhase.Idle) =>
        phase == FullRecordingPhase.Recording ? RecordingBadge.Manual :
        !enabled ? RecordingBadge.Off : !state.Running ? RecordingBadge.Standby :
        state.Mode == RecordingMode.ManualDesktop ? RecordingBadge.Desktop :
        state.Mode is RecordingMode.Companion or RecordingMode.Utility ? RecordingBadge.Companion :
        state.Mode == RecordingMode.GameTriggered ? RecordingBadge.Game : RecordingBadge.Standby;

    internal static string BrushKey(RecordingBadge badge) => badge switch
    {
        RecordingBadge.Game => "RecordingRed",
        RecordingBadge.Companion => "AccentBrush",
        RecordingBadge.Desktop => "RecordingDesktopBrush",
        RecordingBadge.Standby => "RecordingStandbyBrush",
        _ => "SecondaryTextBrush"
    };

    internal static Color ColorFor(RecordingBadge badge) => badge switch
    {
        RecordingBadge.Manual => Colors.Turquoise,
        RecordingBadge.Game => Color.FromRgb(239, 72, 85),
        RecordingBadge.Desktop => Color.FromRgb(67, 169, 255),
        RecordingBadge.Companion => Color.FromRgb(135, 115, 255),
        _ => Color.FromRgb(250, 194, 70)
    };

    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, BitmapSource> BrandIcons = new();
    internal static BitmapSource? BrandIcon(RecordingBadge badge, bool overlay = false)
    {
        if (!AppProfile.IsPersonal) return null;
        string name = "Muninn.Brand." + (overlay ? "overlay-" : "state-") + badge.ToString().ToLowerInvariant() + ".ico";
        try
        {
            return BrandIcons.GetOrAdd(name, key =>
            {
                using var stream = typeof(RecordingStatusIcon).Assembly.GetManifestResourceStream(key)
                    ?? throw new IOException("Recording icon resource missing.");
                var decoder = new IconBitmapDecoder(stream, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
                var frame = decoder.Frames.OrderBy(f => Math.Abs(f.PixelWidth - (overlay ? 16 : 32))).First();
                frame.Freeze();
                return frame;
            });
        }
        catch (Exception ex) { Log.Failure(DiagnosticCategory.General, "Recording brand icon unavailable", ex); return null; }
    }

    // WPF centers a bitmap smaller than its requested native icon.
    // At 125% DPI the old 32px source occupied only 30 of 40 shell pixels.
    // Supply a high-resolution image for Window.Icon; render the same
    // composition directly at tray size rather than adding another overlay.
    internal const int WindowIconPixels=256;
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<(RecordingBadge Badge,int Pixels),BitmapSource> StatusIcons = new();
    private static readonly Lazy<BitmapSource?> FullRaven = new(() =>
    {
        if(!AppProfile.IsPersonal)return null;
        using var stream=typeof(RecordingStatusIcon).Assembly.GetManifestResourceStream("Muninn.Brand.state-off.ico");
        if(stream==null)return null;
        var decoder=new IconBitmapDecoder(stream,BitmapCreateOptions.PreservePixelFormat,BitmapCacheOption.OnLoad);
        var frame=decoder.Frames.OrderByDescending(f=>f.PixelWidth).First();
        var crop=new CroppedBitmap(frame,VisibleBounds(frame));crop.Freeze();return crop;
    });

    internal static Int32Rect VisibleBounds(BitmapSource source)
    {
        var straight=new FormatConvertedBitmap(source,PixelFormats.Bgra32,null,0);
        int width=straight.PixelWidth,height=straight.PixelHeight,stride=width*4;
        var pixels=new byte[stride*height];straight.CopyPixels(pixels,stride,0);
        int left=width,top=height,right=-1,bottom=-1;
        for(int y=0;y<height;y++)
        for(int x=0;x<width;x++)
            if(pixels[y*stride+x*4+3]!=0)
            {left=Math.Min(left,x);top=Math.Min(top,y);right=Math.Max(right,x);bottom=Math.Max(bottom,y);}
        return right<left ? new Int32Rect(0,0,width,height) : new Int32Rect(left,top,right-left+1,bottom-top+1);
    }

    internal static BitmapSource? StatusIcon(RecordingBadge badge,int pixels=WindowIconPixels)
    {
        if(!AppProfile.IsPersonal)return null;
        if(pixels is <16 or >WindowIconPixels)throw new ArgumentOutOfRangeException(nameof(pixels));
        BitmapSource? raven;
        try{raven=FullRaven.Value;}
        catch(Exception ex){Log.Failure(DiagnosticCategory.General,"Recording brand icon unavailable",ex);return null;}
        if(raven==null)return null;
        return StatusIcons.GetOrAdd((badge,pixels), key =>
        {
            int size=key.Pixels;
            var visual=new DrawingVisual();
            RenderOptions.SetBitmapScalingMode(visual,BitmapScalingMode.HighQuality);
            double scale=Math.Min((double)size/raven.PixelWidth,(double)size/raven.PixelHeight);
            double width=raven.PixelWidth*scale,height=raven.PixelHeight*scale;
            using(var dc=visual.RenderOpen())
            {
                dc.DrawImage(raven,new Rect((size-width)/2,(size-height)/2,width,height));
                if(key.Badge!=RecordingBadge.Off)
                {
                    dc.PushTransform(new ScaleTransform(size/32d,size/32d));
                    DrawBadge(dc,key.Badge,new Point(25.5,6.5),4.5);
                    dc.Pop();
                }
            }
            var rendered=new RenderTargetBitmap(size,size,96,96,PixelFormats.Pbgra32);
            rendered.Render(visual);rendered.Freeze();return rendered;
        });
    }

    private static void DrawBadge(DrawingContext dc, RecordingBadge badge, Point center, double radius)
    {
        dc.DrawEllipse(new SolidColorBrush(ColorFor(badge)), new Pen(new SolidColorBrush(Color.FromRgb(27, 32, 40)), 1.5),
            center, radius, radius);
    }

    internal static ImageSource? Overlay(RecordingBadge badge)
    {
        // Pinned buttons can retain the launcher icon. Only the tray bakes status into the raven.
        if (badge is not (RecordingBadge.Off or RecordingBadge.Manual) && BrandIcon(badge, overlay: true) is { } branded) return branded;
        if (badge == RecordingBadge.Off) return null;
        var group = new DrawingGroup();
        using (var dc = group.Open())
        {
            dc.DrawRectangle(Brushes.Transparent, null, new Rect(0, 0, 16, 16));
            DrawBadge(dc, badge, new Point(8, 8), 6.5);
        }
        var image = new DrawingImage(group);
        image.Freeze();
        return image;
    }

    // Native 32-bit icon resource (BITMAPINFOHEADER, bottom-up BGRA, AND mask).
    // Called once per badge, never on a frame or sampling loop.
    internal static IntPtr MakeTrayIcon(IntPtr original, RecordingBadge badge)
    {
        if (original == IntPtr.Zero) return IntPtr.Zero;
        try
        {
            const int size = 32, stride = size * 4;
            var source = Imaging.CreateBitmapSourceFromHIcon(original, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
            var visual = new DrawingVisual();
            using (var dc = visual.RenderOpen())
            {
                var branded = StatusIcon(badge,size);
                dc.DrawImage(branded ?? source, new Rect(0, 0, size, size));
                if (branded == null && badge != RecordingBadge.Off) DrawBadge(dc, badge, new Point(25.5, 6.5), 4.5);
            }
            var rendered = new RenderTargetBitmap(size, size, 96, 96, PixelFormats.Pbgra32);
            rendered.Render(visual);
            var straight = new FormatConvertedBitmap(rendered, PixelFormats.Bgra32, null, 0);
            var pixels = new byte[stride * size];
            straight.CopyPixels(pixels, stride, 0);
            using var buffer = new MemoryStream();
            using var writer = new BinaryWriter(buffer);
            writer.Write(40); writer.Write(size); writer.Write(size * 2);
            writer.Write((ushort)1); writer.Write((ushort)32);
            writer.Write(0); writer.Write(pixels.Length); writer.Write(0); writer.Write(0); writer.Write(0); writer.Write(0);
            for (int y = size - 1; y >= 0; y--) writer.Write(pixels, y * stride, stride);
            for (int y = size - 1; y >= 0; y--)
            {
                uint unused = 0;
                for (int x = 0; x < size; x++)
                    if (pixels[y * stride + x * 4 + 3] == 0) unused |= 1u << (31 - x);
                for (int shift = 24; shift >= 0; shift -= 8) writer.Write((byte)(unused >> shift));
            }
            var bytes = buffer.ToArray();
            return CreateIconFromResourceEx(bytes, (uint)bytes.Length, true, 0x00030000, size, size, 0);
        }
        catch (Exception ex)
        {
            Log.Failure(DiagnosticCategory.General, "Status tray icon unavailable", ex);
            return IntPtr.Zero;
        }
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr CreateIconFromResourceEx(byte[] bits, uint length, [MarshalAs(UnmanagedType.Bool)] bool icon,
        uint version, int width, int height, uint flags);
}
