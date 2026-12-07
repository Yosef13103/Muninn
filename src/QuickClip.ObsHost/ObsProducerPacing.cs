using System.Diagnostics;

namespace QuickClip.ObsHost;

// Single render-callback writer; read only after the callback is unregistered.
// All durations are CPU wall-clock ticks, not GPU execution time.
// "admission" is the per-publication gate (revocation event + hook epoch); the
// selector walk no longer runs on the render callback. interrupted: no frame
// because the hook delivered no texture while not minimized; hook-pending: no
// frame until a re-hook is proven; surface-refused: target surface unverified or
// re-initialized during the copy. unhooks/rehooks: hook signals over the lease.
internal sealed class ObsProducerPacing
{
    private readonly long _started = Stopwatch.GetTimestamp();
    private long _callbacks, _callbackTicks, _maxCallbackTicks;
    private long _admissions, _admissionTicks, _maxAdmissionTicks;
    private long _holds, _holdTicks, _maxHoldTicks;
    private long _slotUnavailable, _initialUnavailable, _real, _placeholder, _failed;
    private long _interrupted, _hookPending, _surfaceRefused, _unhooks, _rehooks;

    internal void Callback(long ticks)
    {
        ++_callbacks; _callbackTicks += ticks; _maxCallbackTicks = Math.Max(_maxCallbackTicks, ticks);
    }
    internal void Admission(long ticks)
    {
        ++_admissions; _admissionTicks += ticks; _maxAdmissionTicks = Math.Max(_maxAdmissionTicks, ticks);
    }
    internal void Hold(long ticks)
    {
        ++_holds; _holdTicks += ticks; _maxHoldTicks = Math.Max(_maxHoldTicks, ticks);
    }
    internal void SlotUnavailable() => ++_slotUnavailable;
    internal void InitialUnavailable() => ++_initialUnavailable;
    internal void FailedPublication() => ++_failed;
    internal void Interrupted() => ++_interrupted;
    internal void HookPending() => ++_hookPending;
    internal void SurfaceRefused() => ++_surfaceRefused;
    internal void Hooks(long unhooks, long rehooks) => (_unhooks, _rehooks) = (Math.Max(0, unhooks), Math.Max(0, rehooks));
    internal void Published(bool placeholder)
    {
        if (placeholder) ++_placeholder; else ++_real;
    }
    internal string Counts() => FormattableString.Invariant(
        $"game-producer-pacing counts callbacks={_callbacks} admissions={_admissions} holds={_holds} slot-unavailable={_slotUnavailable} initial-unavailable={_initialUnavailable} real={_real} placeholder={_placeholder} failed-publication={_failed} interrupted={_interrupted} hook-pending={_hookPending} surface-refused={_surfaceRefused} unhooks={_unhooks} rehooks={_rehooks}");
    internal string Timing(long end) => FormattableString.Invariant(
        $"game-producer-pacing timing frequency={Stopwatch.Frequency} elapsed={Math.Max(0,end-_started)} callback-total={_callbackTicks} callback-max={_maxCallbackTicks} admission-total={_admissionTicks} admission-max={_maxAdmissionTicks} hold-total={_holdTicks} hold-max={_maxHoldTicks}");
}
