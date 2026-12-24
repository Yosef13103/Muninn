#pragma once

#include <cstdint>
#include <cstdio>
#include <string>

namespace qc
{
    // Optional CPU wall-clock diagnostics, owned only by the OBS video worker.
    // explicit-current: worker-side lifetime/revocation checks (no display
    // enumeration). frame-gate: the per-slot cached display gate, including any
    // self-verification it ran (self-verifications; normally 0 while the
    // WatchLoop keeps the proof fresh). display-waits: slot attempts skipped
    // because the display was not proven (moved/stale/topology in flux).
    // Nested replay-publication and audio-thread checks are outside these counters.
    struct ObsConsumerPacing
    {
        struct Timing
        {
            long long count=0, totalUs=0, maxUs=0;
            void Add(int64_t elapsed)
            {
                ++count; totalUs += elapsed;
                if (elapsed > maxUs) maxUs = elapsed;
            }
        };
        int64_t startedUs=0;
        long long slotTimeouts=0, timelineWaits=0, copies=0, missingSlots=0, repeats=0, submitted=0, packets=0;
        long long displayWaits=0, selfVerifications=0;
        Timing explicitCurrent, slotHold, submitPath, drainPath, frameGate;

        void Reset(int64_t now) { *this = {}; startedUs = now; }
        bool Ready(int64_t now) const { return now - startedUs >= 5'000'000; }
        std::string Format(int64_t now) const
        {
            char text[1152];
            std::snprintf(text, sizeof text,
                "OBS consumer pacing: interval-us=%lld slot-timeouts=%lld timeline-waits=%lld copies=%lld missing-slots=%lld submitted=%lld replay-packets=%lld gap-repeats=%lld\n"
                "CPU wall us: explicit-current-count=%lld explicit-current-total=%lld explicit-current-max=%lld "
                "hold-count=%lld hold-total=%lld hold-max=%lld submit-path-count=%lld submit-path-total=%lld submit-path-max=%lld "
                "drain-path-count=%lld drain-path-total=%lld drain-path-max=%lld "
                "frame-gate-count=%lld frame-gate-total=%lld frame-gate-max=%lld display-waits=%lld self-verifications=%lld",
                static_cast<long long>(now-startedUs),slotTimeouts,timelineWaits,copies,missingSlots,submitted,packets,repeats,
                explicitCurrent.count,explicitCurrent.totalUs,explicitCurrent.maxUs,
                slotHold.count,slotHold.totalUs,slotHold.maxUs,
                submitPath.count,submitPath.totalUs,submitPath.maxUs,
                drainPath.count,drainPath.totalUs,drainPath.maxUs,
                frameGate.count,frameGate.totalUs,frameGate.maxUs,displayWaits,selfVerifications);
            return text;
        }
    };
}
