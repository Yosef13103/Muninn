// Compiled into Muninn (tests) and, as a linked file, into Muninn.ObsHost. Pure decision logic:
// no OBS, window, process or GPU access. The host supplies observations.
namespace Muninn.Recording.Obs;

/// <summary>The authorized target process's stock hook_info as read for one publication or proof:
/// a shared-texture surface presented by the authorized window (or its same-process child).</summary>
internal readonly record struct ObsHookSurface(uint Map, uint Width, uint Height);

// Render-thread only. A restored swap chain can briefly present its clear color
// even after hook admission succeeds. Extend an already published minimized card
// from the first eligible surface, without sampling pixels or delaying startup.
internal struct ObsRestoreGuard
{
    private long? _start;
    internal bool Pending { get; private set; }

    internal void MinimizedPublished()
    {
        Pending = true;
        _start = null;
    }

    internal bool KeepCard(long now)
    {
        if (!Pending) return false;
        _start ??= now;
        if (System.Diagnostics.Stopwatch.GetElapsedTime(_start.Value, now) < TimeSpan.FromMilliseconds(100))
            return true;
        Pending = false;
        return false;
    }
}

internal enum ObsHookProof { Current, Waiting, Proven, Refused }

/// <summary>
/// Event-driven hook identity for the pinned stock OBS 33.0.3 game_capture source in window mode with
/// title priority (priority=1: ms_find_window accepts any window whose title matches). Verified against the
/// pinned source (plugins/win-capture/game-capture.c, graphics-hook/graphics-hook.c):
/// <list type="bullet">
/// <item>While capturing, game_capture never searches windows again; capture_valid only checks IsWindow on
/// the hooked window and the hooked process.</item>
/// <item>A swapchain/device re-init inside the hooked process re-initializes its hook, advances that
/// process's hook_info.map_id and fires "hooked" again, without "unhooked" or any window search.</item>
/// <item>Only stop_capture fires "unhooked" (after closing its keepalive mutex and clearing capturing); the
/// following try_hook searches by title and could select a same-titled foreign window. The target's hook
/// only re-initializes (advancing map_id) while an OBS keepalive mutex exists for the target PID, and does
/// so before OBS starts capture and fires "hooked". game_capture reports a non-zero size only while
/// capturing, equal to the hooked process's hook_info cx/cy.</item>
/// </list>
/// Real frames therefore need one proof per hook epoch: before the first frame, and after every "unhooked".
/// Proven: "hooked" after that unhook, OBS capturing, the target keepalive present, the target's
/// shared-texture surface (presented by the authorized window) carrying a map ID different from the
/// baseline (before the scene was attached) or from the unhook, and equal sizes. The caller must have
/// verified a current, unique exact selector immediately before. Refused needs definitive evidence that
/// OBS captures something other than a fresh hook of the target: capturing without any keepalive for the
/// target, or with the target's surface still on the previous map. On the control thread that evidence
/// must persist across two consecutive proofs of the same epoch, because a concurrent stop_capture briefly
/// looks the same. Anything incomplete waits: no real frame is published meanwhile and the consumer's
/// bounded stall deadline ends a hook that never returns.
/// Signal callbacks run on the OBS graphics thread, re-hook proofs on the host control thread.
/// </summary>
internal sealed class ObsHookEpoch(uint baselineMap)
{
    private int _unhooks, _hookedFor, _verified = -1, _rehooks, _suspect = -1;
    private uint _mapAtUnhook;

    internal uint BaselineMap => baselineMap;
    internal int Unhooks => Volatile.Read(ref _unhooks);
    internal int ProvenRehooks => Volatile.Read(ref _rehooks);
    internal bool Started => Volatile.Read(ref _verified) >= 0;

    /// <summary>Graphics thread, "unhooked": real frames stop until a proven re-hook.
    /// <paramref name="mapNow"/> is the target's current map_id (0 when unreadable).</summary>
    internal void Unhooked(uint mapNow)
    {
        Volatile.Write(ref _mapAtUnhook, mapNow);
        Volatile.Write(ref _unhooks, Volatile.Read(ref _unhooks) + 1);
    }

    /// <summary>Graphics thread, "hooked". A same-process re-init fires this too and needs no proof.</summary>
    internal void Hooked() => Volatile.Write(ref _hookedFor, Volatile.Read(ref _unhooks));

    /// <summary>Per publication: the current hook epoch has been proven.</summary>
    internal bool RealAllowed => Volatile.Read(ref _verified) == Volatile.Read(ref _unhooks);

    /// <summary>
    /// Proof for the current epoch. Current: nothing pending. Waiting: not provable yet (try again; publish
    /// nothing real). Proven: real frames resume. Refused: the hook cannot belong to the authorized target.
    /// <paramref name="immediate"/>: one consistent observation on the OBS graphics thread (first frame), where
    /// no stop_capture can interleave; otherwise refusal needs two consecutive contradictory observations.
    /// </summary>
    internal ObsHookProof Prove(ObsHookSurface? surface, bool keepAlive, uint sourceWidth, uint sourceHeight, bool immediate = false)
    {
        int unhooks = Volatile.Read(ref _unhooks);
        if (Volatile.Read(ref _verified) == unhooks) return ObsHookProof.Current;
        if (unhooks != 0 && Volatile.Read(ref _hookedFor) != unhooks) return ObsHookProof.Waiting;
        uint previous = unhooks == 0 ? baselineMap : Volatile.Read(ref _mapAtUnhook);
        var verdict = Judge(surface, previous, keepAlive, sourceWidth, sourceHeight);
        if (Volatile.Read(ref _unhooks) != unhooks) return ObsHookProof.Waiting;
        if (verdict == ObsHookProof.Refused)
        {
            if (immediate || _suspect == unhooks) return ObsHookProof.Refused;
            _suspect = unhooks;
            return ObsHookProof.Waiting;
        }
        _suspect = -1;
        if (verdict != ObsHookProof.Proven) return verdict;
        if (unhooks != 0) Interlocked.Increment(ref _rehooks);
        Volatile.Write(ref _verified, unhooks);
        return ObsHookProof.Proven;
    }

    /// <summary>One observation. Waiting when incomplete; Refused only on definitive evidence.</summary>
    internal static ObsHookProof Judge(ObsHookSurface? surface, uint previousMap, bool keepAlive, uint sourceWidth, uint sourceHeight)
    {
        if (sourceWidth == 0 || sourceHeight == 0) return ObsHookProof.Waiting; // OBS is not capturing now
        if (!keepAlive) return ObsHookProof.Refused;                             // capturing, nothing holds the target
        if (surface is not { } s) return ObsHookProof.Waiting;                   // unreadable, memory or other window
        if (s.Map == 0 || s.Map == previousMap) return ObsHookProof.Refused;     // target not re-initialized
        return sourceWidth == s.Width && sourceHeight == s.Height ? ObsHookProof.Proven : ObsHookProof.Waiting;
    }
}
