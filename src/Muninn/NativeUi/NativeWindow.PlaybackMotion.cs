using System.Diagnostics;
using System.Windows.Media;
using Muninn.Media;
using Muninn.Web;

namespace Muninn.NativeUi;

/// <summary>Bounded, opt-in timing trace for qualification only (no per-frame logging in normal use).</summary>
internal sealed class ScrubTrace
{
    internal bool Enabled;
    private readonly Stopwatch clock=Stopwatch.StartNew();
    internal readonly List<(double Ms,string Kind,double Value)> Events=new();
    internal void Add(string kind,double value){if(Enabled&&Events.Count<20000)Events.Add((clock.Elapsed.TotalMilliseconds,kind,value));}
    internal double Now=>clock.Elapsed.TotalMilliseconds;
    internal void Clear()=>Events.Clear();
}

public partial class NativeWindow
{
    private long seekPendingUntil;
    private double? latestNativePosition;
    private bool renderingPlayback;
    private TimeSpan? lastPresentationFrame;
    private double lastPresentedPosition=double.NaN;
    // Interactive scrub from the ruler, stem lanes and the Watch seek bar.
    // Safety bound only: re-issuing while a slow exact decode (long GOP) is in flight would abort it and starve presentation.
    private const long ScrubStallMs=600;
    private const long SeekDeadlineMs=8000;
    private const double SettleTolerance=.08;
    // An exact decoder seek lands on a real frame, not an arbitrary fractional timestamp.
    // Keep zero-start strict; otherwise allow one verified source frame interval plus
    // small container/audio timestamp rounding, never a blanket one-second tolerance.
    internal static double SeekFrameTolerance(double target,double frameRate) =>
        target<=.001 ? .04 : double.IsFinite(frameRate)&&frameRate>=1
            ? Math.Max(SettleTolerance,1.0/frameRate+.025) : SettleTolerance;
    private bool SeekFrameMatches(double target,double position) =>
        Math.Abs(position-target)<=SeekFrameTolerance(target,info?.FrameRate??0);
    private bool scrubbing,scrubInFlight;
    private double scrubTarget,scrubIssued;
    private long scrubIssuedAt;
    private double? settleTarget;
    private bool resumeAfterSettle;
    private bool PlayingIntent=>initialCursor!=null?initialPlaying:resumeAfterSettle||playback?.Paused==false;
    private long scrubGeneration;
    private double? confirmedScrub;
    internal readonly ScrubTrace scrubTrace=new();

    private void ResetPresentationSample()
    {
        latestNativePosition=null;
        lastPresentedPosition=double.NaN;
    }

    /// <summary>While scrubbing the target owns presentation; after release, samples far from the final target are stale.</summary>
    private bool AcceptNativeSample(double position)
    {
        if(scrubbing||settleTarget!=null){scrubTrace.Add("stale",position);return false;}
        // A queued pre-seek property event may arrive after authoritative
        // settlement. While still paused, only the confirmed frame is valid.
        if(confirmedScrub is double at&&playback?.Paused!=false&&Math.Abs(position-at)>SettleTolerance)
        {scrubTrace.Add("stale",position);return false;}
        return true;
    }

    private void OnNativePosition(double position)
    {
        if(closed||!Ready||watch==null||player==null)return;
        scrubTrace.Add("sample",position);
        // time-pos reports the seek target while mpv is still seeking, so it never completes a scrub seek;
        // only the decoder restart (a presented frame) or the bounded stall interval does.
        if(!AcceptNativeSample(position))return;
        scrubTrace.Add("accept",position);
        latestNativePosition=position;
        // Paused seeks and frame steps settle asynchronously. Polling remains
        // bounded until settlement; never synthesize position from a requested seek.
        if(playback?.Paused!=false)
        {
            // Keep the bounded authoritative readback window even if an earlier
            // event arrives after the seek command.
            playback=playback! with{PositionSeconds=position};
            PresentNativePosition(position);
        }
    }

    private void SynchronizePresentation(PlaybackStateDto state)
    {
        // A no-op seek may not emit PlaybackRestart. Bounded existing polling
        // can confirm settlement, but never treats a requested timestamp as proof.
        if(settleTarget!=null){if(TryFinishScrub())return;}
        else if(scrubbing&&scrubInFlight&&Environment.TickCount64-scrubIssuedAt>=ScrubStallMs)CompleteIntermediate();
        if(state.PositionSeconds is double position&&AcceptNativeSample(position))
        {
            if(state.Paused||latestNativePosition==null)latestNativePosition=position;
            PresentNativePosition(state.Paused?position:latestNativePosition.Value);
        }
        bool running=state.Status==PlaybackStateDto.Ready&&!state.Paused;
        if(running&&!renderingPlayback)
        {
            renderingPlayback=true;
            lastPresentationFrame=null;
            CompositionTarget.Rendering+=RenderPlaybackPosition;
        }
        else if(!running&&renderingPlayback)
        {
            CompositionTarget.Rendering-=RenderPlaybackPosition;
            renderingPlayback=false;
            lastPresentationFrame=null;
        }
    }

    private void RenderPlaybackPosition(object? sender,EventArgs args)
    {
        if(args is not RenderingEventArgs frame||frame.RenderingTime==lastPresentationFrame)return;
        lastPresentationFrame=frame.RenderingTime;
        if(latestNativePosition is double position&&!scrubbing&&settleTarget==null)PresentNativePosition(position);
    }

    // Decoder/frame position and the logical stopped endpoint are distinct.
    // Manual paused seeks outside the part still show the actual source frame.
    private double ScopePresentationPosition(double position)
    {
        if(scrubbing||settleTarget!=null)return position;
        if(player?.NativeStoppedScopeEnd is double end)return end;
        return playback?.Paused==false&&ActiveScope is {} scope?Math.Clamp(position,scope.Start,scope.End):position;
    }

    private void PresentNativePosition(double position)
    {
        if(watch==null||playback==null||!double.IsFinite(position))return;
        position=ScopePresentationPosition(position);
        if(position==lastPresentedPosition)return;
        lastPresentedPosition=position;
        watch.PresentPosition(position,playback.DurationSeconds??info?.Duration??0);
        edit?.SetPosition(position);
        if(playback.Paused==false)edit?.Follow(position);
    }

    private void PresentScrub(double position)
    {
        lastPresentedPosition=position;scrubTrace.Add("present",position);
        watch?.PresentPosition(position,playback?.DurationSeconds??info?.Duration??0);
        edit?.SetPosition(position);
    }

    /// <summary>
    /// Interactive seek: intermediate targets are queued to mpv without blocking (one in flight, the newest
    /// replaces older pending targets, re-issued on decoder restart, or after <see cref="ScrubStallMs"/> if a restart is missed);
    /// the final target is an exact seek with bounded readback and stale-sample suppression.
    /// </summary>
    private void OnScrub(double seconds,bool final)
    {
        if(closed||!Ready||player==null||activeClip==null)return;
        double duration=playback?.DurationSeconds??info?.Duration??0;if(duration<=0||!double.IsFinite(seconds))return;
        seconds=Math.Clamp(seconds,0,duration);
        if(final){EndScrub(seconds);return;}
        if(!scrubbing)BeginScrub();
        scrubTarget=seconds;PresentScrub(seconds);
        if(!scrubInFlight)IssueScrub(seconds,duration);
    }
    private void BeginScrub()
    {
        pendingWatchPlay=null;
        scrubGeneration++;
        bool resume=PlayingIntent;
        if(playback?.Paused==false)RunCommand(PlaybackAction.Pause);
        scrubbing=true;settleTarget=null;resumeAfterSettle=resume;confirmedScrub=null;
        scrubInFlight=false;scrubTrace.Add("begin",playback?.PositionSeconds??0);
    }
    private void IssueScrub(double seconds,double duration)
    {
        if(player==null||activeClip==null)return;
        try
        {
            if(!player.Scrub(activeClip.Id,seconds,duration,exact:true))return;
            scrubInFlight=true;scrubIssued=seconds;scrubIssuedAt=Environment.TickCount64;seekPendingUntil=scrubIssuedAt+SeekDeadlineMs;scrubTrace.Add("issue",seconds);
            poll.Start();
        }
        catch(BridgeException){scrubInFlight=false;}
    }
    private void OnSeekRestarted()
    {
        if(settleTarget!=null){TryFinishScrub(fromRestart:true);return;}
        if(scrubbing&&scrubInFlight)CompleteIntermediate(fromRestart:true);
    }
    private void CompleteIntermediate(bool fromRestart=false)
    {
        if(player==null||activeClip==null||!scrubbing||!scrubInFlight)return;
        // A restart from initial load/older seek is not confirmation of this
        // request. Never abort an in-flight exact decode merely because a timer elapsed.
        if(!player.TryReadSettledPosition(activeClip.Id,out double position))return;
        if(!SeekFrameMatches(scrubIssued,position))
        {
            // The decoder is idle but landed elsewhere. Free the slot for newer input,
            // without treating this frame as confirmation or retrying the same target.
            if(Environment.TickCount64-scrubIssuedAt<ScrubStallMs)return;
            scrubTrace.Add("miss",position);
        }
        else scrubTrace.Add(fromRestart?"restart":"settled-poll",position);
        scrubInFlight=false;seekPendingUntil=0;
        if(Math.Abs(scrubTarget-scrubIssued)>1e-4)IssueScrub(scrubTarget,playback?.DurationSeconds??info?.Duration??0);
    }
    private void EndScrub(double seconds)
    {
        if(!scrubbing)BeginScrub();
        scrubInFlight=false;scrubTarget=seconds;
        scrubTrace.Add("final",seconds);PresentScrub(seconds);
        ResetPresentationSample();
        try
        {
            // One exact final command, not per-pointer synchronous seeking.
            // Mark issued only after mpv accepts the command.
            playback=player!.Command(new(activeClip!.Id,PlaybackAction.Seek,seconds));
            scrubbing=false;settleTarget=seconds;seekPendingUntil=Environment.TickCount64+SeekDeadlineMs;
            UpdatePlayback();
        }
        catch(Exception ex)
        {
            CancelScrubState();Log.Failure(DiagnosticCategory.Editor,"Final scrub seek rejected",ex);Notify("Unable to seek to the requested position.");UpdatePlayback();
        }
    }
    private bool TryFinishScrub(bool fromRestart=false)
    {
        if(settleTarget is not double target||player==null||activeClip==null)return false;
        if(player.TryReadSettledPosition(activeClip.Id,out double position)&&SeekFrameMatches(target,position))
        {
            scrubTrace.Add(fromRestart?"restart":"settled-poll",position);scrubTrace.Add("accept",position);
            settleTarget=null;seekPendingUntil=0;confirmedScrub=position;
            latestNativePosition=position;playback=playback! with{PositionSeconds=position};
            scrubTrace.Add("final-settled",position);
            PresentNativePosition(position);
            if(resumeAfterSettle)
            {
                long generation=scrubGeneration;
                Dispatcher.BeginInvoke(new Action(()=>{
                    if(!closed&&!closingPending&&generation==scrubGeneration&&resumeAfterSettle&&Ready)RunCommand(PlaybackAction.Play);
                }));
            }
            return true;
        }
        if(Environment.TickCount64<seekPendingUntil)return false;
        // Report failure rather than silently accepting an arbitrary late position.
        scrubTrace.Add("settle-timeout",target);CancelScrubState();
        Notify("Seek did not settle at the requested position.");return false;
    }
    private void CancelScrubState(){pendingWatchPlay=null;scrubGeneration++;scrubbing=false;scrubInFlight=false;seekPendingUntil=0;settleTarget=null;resumeAfterSettle=false;confirmedScrub=null;}

    /// <summary>
    /// Playback scope is independent of edited preview. The controller owns
    /// decoder boundaries and repeat, including during dispatcher stalls.
    /// </summary>
    private MediaRange? ActiveScope=>mode!="Watch"&&edit!=null&&info!=null?
        watch?.EntireSource==true?new MediaRange(0,info.Duration):edit.SelectedRange:null;
    private void ApplyPlaybackScope()
    {
        if(!Ready||player==null||activeClip==null)return;
        try { player.SetNativeScope(activeClip.Id,ActiveScope,loopPart&&mode!="Watch",info?.Duration); }
        catch(Exception ex)when(ex is not OperationCanceledException)
        {
            // Dispatcher and stem errors land here too. They are playback-scope incidents, filed once with a count.
            ReportEditorIncident("Playback scope unavailable",ex);
        }
    }
    private void StopPresentation()
    {
        if(renderingPlayback)CompositionTarget.Rendering-=RenderPlaybackPosition;
        renderingPlayback=false;lastPresentationFrame=null;ResetPresentationSample();CancelScrubState();
    }
}
