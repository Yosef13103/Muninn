using System.Windows;
using System.Windows.Media;

namespace Muninn.NativeUi;

/// <summary>
/// Render-driven layout transitions (row heights, column widths). Each track is keyed, so a new transition
/// for the same key starts from the current value (interruptible). One <see cref="Frame"/> per rendered frame
/// lets the host re-place the native video surface to the live geometry. Reduced motion applies targets at once.
/// </summary>
internal sealed class LayoutMotion
{
    internal const double DefaultMs=220;
    private sealed class Track
    {
        internal required object Key;
        internal required Action<double> Apply;
        internal Action? Done;
        internal double From,To,Value,StartMs,DurationMs;
    }
    private readonly List<Track> tracks=new();
    private readonly System.Diagnostics.Stopwatch clock=System.Diagnostics.Stopwatch.StartNew();
    private bool hooked;
    /// <summary>Raised once per rendered frame after all tracks applied their value (and once when tracks finish).</summary>
    internal event Action? Frame;
    internal bool Active=>tracks.Count>0;
    // WPF can retain the startup value after Windows changes it. Read at transition
    // boundaries, never from the rendering loop, and keep the WPF fallback.
    internal static bool ReducedMotion =>
        SystemParametersInfo(0x1042 /* SPI_GETCLIENTAREAANIMATION */, 0, out int enabled, 0)
            ? enabled == 0 : !SystemParameters.ClientAreaAnimation;

    [System.Runtime.InteropServices.DllImport("user32.dll", EntryPoint = "SystemParametersInfoW")]
    private static extern bool SystemParametersInfo(uint action, uint parameter, out int value, uint flags);
    internal double? Current(object key)=>tracks.FirstOrDefault(t=>ReferenceEquals(t.Key,key))?.Value;

    internal void Animate(object key,double from,double to,Action<double> apply,Action? done=null,double ms=DefaultMs)
    {
        var existing=tracks.FirstOrDefault(t=>ReferenceEquals(t.Key,key));
        if(existing!=null){from=existing.Value;tracks.Remove(existing);}
        if(ReducedMotion||ms<=0||Math.Abs(to-from)<.5||!double.IsFinite(from)||!double.IsFinite(to))
        {
            apply(to);done?.Invoke();Frame?.Invoke();return;
        }
        tracks.Add(new Track{Key=key,Apply=apply,Done=done,From=from,To=to,Value=from,StartMs=clock.Elapsed.TotalMilliseconds,DurationMs=ms});
        apply(from);
        if(!hooked){hooked=true;CompositionTarget.Rendering+=OnRendering;}
    }
    /// <summary>Finishes every running transition immediately (mode change during teardown, fullscreen).</summary>
    internal void Complete()
    {
        foreach(var t in tracks.ToArray()){t.Apply(t.To);t.Done?.Invoke();}
        tracks.Clear();Unhook();Frame?.Invoke();
    }
    internal void Cancel(object key)
    {
        var existing=tracks.FirstOrDefault(t=>ReferenceEquals(t.Key,key));
        if(existing!=null)tracks.Remove(existing);
        if(tracks.Count==0)Unhook();
    }
    private void Unhook(){if(hooked){CompositionTarget.Rendering-=OnRendering;hooked=false;}}
    private void OnRendering(object? sender,EventArgs e)
    {
        double now=clock.Elapsed.TotalMilliseconds;
        foreach(var t in tracks.ToArray())
        {
            double p=Math.Clamp((now-t.StartMs)/t.DurationMs,0,1);
            double eased=1-Math.Pow(1-p,3);
            t.Value=t.From+(t.To-t.From)*eased;
            t.Apply(t.Value);
            if(p>=1){tracks.Remove(t);t.Done?.Invoke();}
        }
        if(tracks.Count==0)Unhook();
        Frame?.Invoke();
    }
}
