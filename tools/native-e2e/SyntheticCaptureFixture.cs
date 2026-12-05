using System.IO;
using System.Windows;
using System.Windows.Media;

namespace MuninnE2E;

/// <summary>Offline rendering and PCM calibration for a future broker-owned source.
/// No live window or playback entry point in this revision. Offscreen calibration
/// does not emit audio or create a recording.</summary>
internal static class SyntheticCaptureFixture
{
    internal static byte[] Tone(int hz,int samples=48000)
    {
        if(hz is <100 or >4000||samples<=0)throw new ArgumentOutOfRangeException(nameof(hz));
        using var stream=new MemoryStream();using var writer=new BinaryWriter(stream);
        void Four(string s)=>writer.Write(System.Text.Encoding.ASCII.GetBytes(s));
        Four("RIFF");writer.Write(36+samples*2);Four("WAVE");Four("fmt ");writer.Write(16);writer.Write((short)1);writer.Write((short)1);
        writer.Write(48000);writer.Write(96000);writer.Write((short)2);writer.Write((short)16);Four("data");writer.Write(samples*2);
        for(int n=0;n<samples;n++)writer.Write((short)Math.Round(Math.Sin(2*Math.PI*hz*n/48000)*8192));
        return stream.ToArray();
    }
    internal static void Draw(DrawingContext dc,double w,double h,int phase,int sourceCode=0)
    {
        void Cell(double x,double y,double width,double height,Brush color)=>dc.DrawRectangle(color,null,new Rect(x*w,y*h,width*w,height*h));
        dc.DrawRectangle(Brushes.Black,null,new Rect(0,0,w,h));
        Cell(.05,.05,.12,.12,Brushes.Red);Cell(.83,.05,.12,.12,Brushes.Lime);
        Cell(.05,.83,.12,.12,Brushes.Blue);Cell(.83,.83,.12,.12,Brushes.Yellow);
        // 16-bit increasing phase at 10 Hz; repeated frames are legitimate.
        for(int bit=0;bit<16;bit++)
            Cell(.15+(bit%8)*.09,.30+(bit/8)*.30,.06,.13,(phase&(1<<bit))!=0?Brushes.White:Brushes.Black);
        Cell(.05,.45,.05,.10,Brushes.White);
        // Optional source marker; nonzero broker-selected code required for live evidence.
        for(int bit=0;bit<16;bit++)
            Cell(.18+bit*.04,.78,.03,.08,(sourceCode&(1<<bit))!=0?Brushes.White:Brushes.Black);
    }
    // Live playback is intentionally absent until an authenticated broker supplies
    // an explicit isolated render endpoint and owns the graphical session.
    // Owner-operated source only: no recorder, input injection, screen inspection,
    // audio playback, desktop enumeration, or admission grant. Fullscreen on F11
    // after the owner moves the window to the intentionally selected test display.
    internal static int OwnerVisiblePattern(int sourceCode)
    {
        if (sourceCode is < 1 or > 65535) throw new ArgumentOutOfRangeException(nameof(sourceCode));
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try
            {
                var pattern = new OwnerPatternElement(sourceCode);
                var window = new Window { Title = "Muninn generated capture source - F11 fullscreen, Esc close",
                    Width = 640, Height = 400, Content = pattern, Background = Brushes.Black,
                    WindowStartupLocation = WindowStartupLocation.CenterScreen };
                var clock = System.Diagnostics.Stopwatch.StartNew();
                var timer = new System.Windows.Threading.DispatcherTimer(
                    System.Windows.Threading.DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(50) };
                timer.Tick += (_, _) =>
                {
                    if (clock.Elapsed >= TimeSpan.FromMinutes(3)) { window.Close(); return; }
                    pattern.Phase = (int)(clock.ElapsedMilliseconds / 100) & 65535;
                    pattern.InvalidateVisual();
                };
                window.KeyDown += (_, args) =>
                {
                    if (args.Key == System.Windows.Input.Key.Escape) window.Close();
                    else if (args.Key == System.Windows.Input.Key.F11)
                    {
                        if (window.WindowStyle == WindowStyle.None)
                        {
                            window.WindowState = WindowState.Normal;
                            window.WindowStyle = WindowStyle.SingleBorderWindow;
                        }
                        else
                        {
                            window.WindowStyle = WindowStyle.None;
                            window.WindowState = WindowState.Maximized;
                        }
                    }
                };
                window.Closed += (_, _) => { timer.Stop(); window.Dispatcher.BeginInvokeShutdown(System.Windows.Threading.DispatcherPriority.Normal); };
                window.Show(); timer.Start();
                System.Windows.Threading.Dispatcher.Run();
                done.SetResult();
            }
            catch (Exception ex) { done.SetException(ex); }
        });
        thread.SetApartmentState(ApartmentState.STA); thread.Start();
        done.Task.GetAwaiter().GetResult(); thread.Join(); return 0;
    }

    private sealed class OwnerPatternElement(int sourceCode) : FrameworkElement
    {
        internal int Phase { get; set; }
        protected override void OnRender(DrawingContext dc) =>
            Draw(dc, ActualWidth, ActualHeight, Phase, sourceCode);
    }

#if OWNED_WINDOW_CAPTURE_ADAPTER
    // Called by the broker's source executable on its STA, after authentication.
    internal static int RunBrokerSource(int sourceCode, Action requireCurrent)
    {
        if (sourceCode is < 1 or > 65535) throw new ArgumentOutOfRangeException(nameof(sourceCode));
        if (Thread.CurrentThread.GetApartmentState() != ApartmentState.STA)
            throw new InvalidOperationException("Owned pattern source requires an STA.");
        requireCurrent();
        var pattern = new OwnerPatternElement(sourceCode);
        var window = new Window
        {
            Title = "Muninn owned synthetic capture source",
            Width = 640, Height = 360, Content = pattern, Background = Brushes.Black,
            WindowStyle = WindowStyle.None, ResizeMode = ResizeMode.NoResize,
            WindowStartupLocation = WindowStartupLocation.CenterScreen,
            ShowActivated = false, ShowInTaskbar = true,
        };
        var clock = System.Diagnostics.Stopwatch.StartNew();
        var timer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(50) };
        bool failed = false;
        timer.Tick += (_, _) =>
        {
            try { requireCurrent(); }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                failed = true;
                window.Close();
                return;
            }
            if (clock.Elapsed >= TimeSpan.FromSeconds(45)) { window.Close(); return; }
            pattern.Phase = (int)(clock.ElapsedMilliseconds / 100);
            pattern.InvalidateVisual();
        };
        window.Closed += (_, _) =>
        {
            timer.Stop();
            window.Dispatcher.BeginInvokeShutdown(System.Windows.Threading.DispatcherPriority.Normal);
        };
        try
        {
            window.Show();
            var hwnd = new System.Windows.Interop.WindowInteropHelper(window).Handle;
            Console.WriteLine(FormattableString.Invariant($"OWNED_PATTERN_READY {hwnd.ToInt64()}"));
            Console.Out.Flush();
            timer.Start();
            System.Windows.Threading.Dispatcher.Run();
            return failed ? 1 : 0;
        }
        finally
        {
            timer.Stop();
            if (window.IsVisible) window.Close();
        }
    }
#endif

    internal static int Calibrate(string directory)
    {
        directory=Path.GetFullPath(directory);
        if(Directory.Exists(directory)||File.Exists(directory))throw new IOException("New calibration evidence required");
        Directory.CreateDirectory(directory);
        var done=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread=new Thread(()=>{
            try{
                foreach(int phase in new[]{0,1,17,257,65535})
                {
                    var visual=new DrawingVisual();using(var dc=visual.RenderOpen())Draw(dc,640,360,phase);
                    var bmp=new System.Windows.Media.Imaging.RenderTargetBitmap(640,360,96,96,PixelFormats.Pbgra32);bmp.Render(visual);
                    var encoder=new System.Windows.Media.Imaging.PngBitmapEncoder();encoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bmp));
                    using var stream=File.Create(Path.Combine(directory,$"phase-{phase}.png"));encoder.Save(stream);
                }
                // Real offscreen moving-source frames; not a recorded desktop.
                for(int phase=0;phase<40;phase++)
                {
                    var visual=new DrawingVisual();using(var dc=visual.RenderOpen())Draw(dc,640,360,phase,1707);
                    var bmp=new System.Windows.Media.Imaging.RenderTargetBitmap(640,360,96,96,PixelFormats.Pbgra32);bmp.Render(visual);
                    var encoder=new System.Windows.Media.Imaging.PngBitmapEncoder();encoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bmp));
                    using var stream=File.Create(Path.Combine(directory,$"moving-{phase:D3}.png"));encoder.Save(stream);
                }
                foreach(int hz in new[]{440,880,1320})File.WriteAllBytes(Path.Combine(directory,$"tone-{hz}.wav"),Tone(hz));
                done.SetResult();
            }catch(Exception ex){done.SetException(ex);}
        });thread.SetApartmentState(ApartmentState.STA);thread.Start();done.Task.GetAwaiter().GetResult();thread.Join();return 0;
    }
}
