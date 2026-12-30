using System.Diagnostics;
using System.Runtime.InteropServices;
using Muninn.Library;
using Muninn.Media;

namespace Muninn.Recording;

// One DXGI duplication per explicitly approved output. The only FFmpeg input is
// the packed pixel buffer. No desktop rectangle, default monitor or audio input.
internal static class LabDesktopRecording
{
    internal const int Fps = 30;
    private static int active;
    internal static readonly DisplayLayoutLimits Limits = new(8192, 8192, 16_777_216, 2);

    // Labs owns an explicit, temporary selection. Desktop replay is a separate feature.
    internal static bool RecordingAllowed(AppSettings settings, int revision) =>
        settings.RecordingEnabled && revision == settings.RecordingDisableRevision;

    internal enum Block { Unavailable, Disabled, Selection, Layout }

    internal static Block? BlockedReason(bool live, AppSettings settings, int count, bool supported)
    {
        if (!live) return Block.Unavailable;
        if (!settings.RecordingEnabled) return Block.Disabled;
        if (count is < 1 or > 2) return Block.Selection;
        return supported ? null : Block.Layout;
    }

    [DllImport("MuninnCapture.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
    private static extern nint qc_lab_open(string device, int x, int y, int width, int height);
    [DllImport("MuninnCapture.dll", ExactSpelling = true)]
    private static extern int qc_lab_read(nint handle, nint data, int stride, int bytes);
    [DllImport("MuninnCapture.dll", ExactSpelling = true)]
    private static extern void qc_lab_close(nint handle);

    internal sealed class Input(DisplayLayout plan)
    {
        internal readonly MonitorInfo[] Sources = plan.Outputs.SelectMany(o => o.Tiles).Select(t => t.Source).ToArray();
        private readonly bool direct = plan.Outputs.Length == 1 &&
            plan.Outputs[0].Tiles.All(t => t.Width == t.Source.Width && t.Height == t.Source.Height);
        internal int Width => direct ? plan.Outputs[0].Width : Sources.Max(m => m.Width);
        internal int Height => direct ? plan.Outputs[0].Height : Sources.Sum(m => m.Height);
        internal int Offset(int i)
        {
            if (!direct) return i == 0 ? 0 : Sources[0].Height * Stride;
            var tile = plan.Outputs[0].Tiles[i];
            return checked(tile.Y * Stride + tile.X * 4);
        }
        internal int Bytes => checked(Width * Height * 4);
        internal int Stride => checked(Width * 4);

        // Write native composites straight into the final canvas. For scaling or
        // multiple files, stack the inputs vertically and use the planner's physical
        // offsets for the final image. Padding is black, including any desktop gaps.
        internal ProcessStartInfo Encoder(string[] paths)
        {
            var start = new ProcessStartInfo(Deps.FFmpeg ?? throw new IOException())
            {
                UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true,
                RedirectStandardError = true
            };
            void Add(params string[] args) { foreach (var arg in args) start.ArgumentList.Add(arg); }
            // DXGI desktop alpha is undefined. Treat the fourth byte as padding even when compositing.
            Add("-hide_banner","-loglevel","error","-nostats","-n","-f","rawvideo","-pixel_format","bgr0",
                "-video_size",$"{Width}x{Height}","-framerate",Fps.ToString(System.Globalization.CultureInfo.InvariantCulture),"-i","pipe:0","-filter_threads","2","-filter_complex_threads","2");
            var graph = new List<string>();
            if (!direct && Sources.Length == 2) graph.Add("[0:v]split=2[in0][in1]");
            int index = 0, y = 0;
            for (int i = 0; !direct && i < plan.Outputs.Length; i++)
            {
                var canvas = plan.Outputs[i];
                for (int j = 0; j < canvas.Tiles.Length; j++, index++)
                {
                    var tile = canvas.Tiles[j];
                    string pin = Sources.Length == 1 ? "[0:v]" : $"[in{index}]";
                    string crop = $"{pin}crop={tile.Source.Width}:{tile.Source.Height}:0:{y},scale={tile.Width}:{tile.Height}:flags=fast_bilinear,setsar=1";
                    y += tile.Source.Height;
                    if (j == 0)
                        graph.Add($"{crop},pad={canvas.Width}:{canvas.Height}:{tile.X}:{tile.Y}:black" +
                            (canvas.Tiles.Length == 1 ? $"[out{i}]" : "[base]"));
                    else
                    {
                        graph.Add(crop + "[second]");
                        graph.Add($"[base][second]overlay={tile.X}:{tile.Y}:format=rgb[out{i}]");
                    }
                }
            }
            if (!direct) Add("-filter_complex",string.Join(";", graph));
            for (int i = 0; i < paths.Length; i++)
                Add("-map",direct ? "0:v" : $"[out{i}]","-an","-c:v","libx264","-pix_fmt","yuv420p","-preset","ultrafast",
                    "-threads","3","-crf","21","-f","matroska",paths[i]);
            return start;
        }
    }

    internal static async Task<string[]> RunAsync(DisplayLayout plan, AppSettings settings, int revision,
        Action started, CancellationToken stop)
    {
        if (Interlocked.Exchange(ref active,1) != 0) throw new InvalidOperationException();
        var handles = new List<nint>();
        try
        {
            bool Allowed() => settings == AppSettings.Current && RecordingAllowed(settings, revision) &&
                settings.PublicationRevision == plan.Generation && !AppSettings.SaveDisabled;
            void Check()
            {
                if (!Allowed() || !plan.IsCurrent(settings.PublicationRevision, settings, Monitors.List()))
                    throw new InvalidOperationException();
            }
            Check();
            var input = new Input(plan);
            if (input.Sources.Length is < 1 or > 2 || input.Bytes > 128 * 1024 * 1024) throw new InvalidOperationException();
            var root = Path.Combine(LibraryFiles.RootPath(settings.ClipsFolder), "Recordings");
            var storage = new FullRecordingStorage(() => root, AppProfile.LocalDirectory);
            if ((storage.FreeBytes() ?? 0) < FullRecordingStorage.MinimumFreeBytes) throw new IOException();
            var stem = Path.ChangeExtension(storage.Allocate(DateTimeOffset.Now),null) + " Labs " + Guid.NewGuid().ToString("N")[..8];
            string[] files = plan.Outputs.Select((_,i) => $"{stem}-{i+1}.mkv").ToArray();
            var bytes = GC.AllocateArray<byte>(input.Bytes, pinned:true);
            foreach (var m in input.Sources)
            {
                stop.ThrowIfCancellationRequested();
                Check();
                var handle = qc_lab_open(m.DeviceName,m.Left,m.Top,m.Width,m.Height);
                if (handle == 0) throw new IOException();
                handles.Add(handle);
            }
            Check();
            stop.ThrowIfCancellationRequested();
            using var encoder = Process.Start(input.Encoder(files.Select(f => f + ".part").ToArray())) ?? throw new IOException();
            encoder.BeginErrorReadLine();
            try
            {
                int frames = 0;
                var clock = new Stopwatch();
                while (!stop.IsCancellationRequested)
                {
                    if (frames > 0 && frames % Fps == 0)
                    {
                        Check();
                        if ((storage.FreeBytes() ?? 0) < FullRecordingStorage.MinimumFreeBytes) throw new IOException();
                    }

                    for (int i = 0; i < handles.Count; i++)
                    {
                        if (stop.IsCancellationRequested) break;
                        if (!Allowed()) throw new InvalidOperationException();
                        int offset = input.Offset(i);
                        if (qc_lab_read(handles[i], Marshal.UnsafeAddrOfPinnedArrayElement(bytes,offset),
                            input.Stride,bytes.Length-offset) == 0) throw new IOException();

                    }
                    if (!Allowed()) throw new InvalidOperationException();
                    if (stop.IsCancellationRequested) break;
                    if (frames == 0) clock.Start();
                    await encoder.StandardInput.BaseStream.WriteAsync(bytes.AsMemory()).AsTask().WaitAsync(TimeSpan.FromSeconds(3));
                    if (++frames == 1) started();
                    var wait = TimeSpan.FromSeconds((double)frames/Fps) - clock.Elapsed;
                    if (wait.TotalSeconds < -1) throw new IOException();
                    if (wait.TotalMilliseconds > 1) await Task.Delay(wait);
                }
                encoder.StandardInput.Close();
                await encoder.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(15));
                if (encoder.ExitCode != 0 || frames == 0) throw new IOException();
                Check();
                for (int i = 0; i < files.Length; i++)
                {
                    var media = await MediaInfo.ProbeAsync(files[i]+".part",localOnly:true);
                    if (media.Video?.Width != plan.Outputs[i].Width || media.Video.Height != plan.Outputs[i].Height ||
                        !(media.Duration > 0)) throw new IOException();
                }
                Check();
                foreach (var file in files) File.Move(file+".part",file);
                return files;
            }
            finally
            {
                if (!encoder.HasExited) encoder.Kill();
                GC.KeepAlive(bytes);
            }
        }
        finally
        {
            foreach (var handle in handles) qc_lab_close(handle);
            Volatile.Write(ref active,0);
        }
    }
}
