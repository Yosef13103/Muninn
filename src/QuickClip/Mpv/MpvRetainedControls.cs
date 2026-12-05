using System.Globalization;

namespace QuickClip.Mpv;

// A bounded transport mailbox. Only the decoder worker touches libmpv;
// the UI cannot load another path, export, or issue arbitrary commands.
internal sealed class MpvRetainedControls
{
    internal sealed record View(bool Ready, bool Playing, double Position, double Duration, bool Ended);
    private readonly object gate = new();
    private View view = new(false, false, 0, 0, false);
    private double? seek, volume, speed;
    private bool? pause, mute;
    internal View Snapshot() { lock (gate) return view; }
    internal void Toggle()
    {
        lock (gate)
        {
            if (!view.Ready) return;
            if (view.Ended) { seek = 0; pause = false; }
            else pause = !(pause ?? !view.Playing);
        }
    }
    internal void Seek(double position)
    {
        if (!double.IsFinite(position)) return;
        lock (gate) if (view.Ready) seek = Math.Clamp(position, 0, view.Duration);
    }
    internal void Volume(double value) { if (double.IsFinite(value)) lock (gate) volume = Math.Clamp(value, 0, 100); }
    internal void Speed(double value) { if (double.IsFinite(value)) lock (gate) speed = Math.Clamp(value, .25, 4); }
    internal void Mute(bool value) { lock (gate) mute = value; }

    internal void Pump(MpvPlayer player, bool ready)
    {
        double? requestedSeek, requestedVolume, requestedSpeed;
        bool? requestedPause, requestedMute;
        lock (gate)
        {
            (requestedSeek, requestedVolume, requestedSpeed, requestedPause, requestedMute) =
                (seek, volume, speed, pause, mute);
            seek = volume = speed = null;
            pause = mute = null;
        }
        if (requestedSeek is double s)
            player.Command("seek", s.ToString("0.######", CultureInfo.InvariantCulture), "absolute+exact");
        if (requestedVolume is double v) player.SetProperty("volume", v);
        if (requestedSpeed is double rate) player.SetProperty("speed", rate);
        if (requestedMute is bool m) player.SetProperty("mute", m);
        if (requestedPause is bool p) player.SetProperty("pause", p);
        if (!ready) return;
        double duration = player.GetDouble("duration") ?? 0;
        if (!double.IsFinite(duration) || duration <= 0) return;
        double position = player.GetDouble("time-pos") ?? 0;
        if (!double.IsFinite(position)) position = 0;
        bool ended = player.GetString("eof-reached") == "yes";
        bool playing = player.GetString("pause") == "no" && !ended;
        lock (gate) view = new(true, playing, Math.Clamp(position, 0, duration), duration, ended);
    }
}
