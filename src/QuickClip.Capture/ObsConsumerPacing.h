#pragma once

#include <cstdint>
#include <cstdio>
#include <string>

namespace qc
{
    // Optional CPU wall-clock diagnostics, owned only by the OBS video worker.
    // The explicit authorization calls are a lower bound: nested replay and
    // audio-thread checks are intentionally outside these counters.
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
        long long slotTimeouts=0, timelineWaits=0, copies=0, missingSlots=0, submitted=0, packets=0;
        Timing explicitCurrent, slotHold, submitPath, drainPath;

        void Reset(int64_t now) { *this = {}; startedUs = now; }
        bool Ready(int64_t now) const { return now - startedUs >= 5'000'000; }
        std::string Format(int64_t now) const
        {
            char text[896];
            std::snprintf(text, sizeof text,
                "OBS consumer pacing: interval-us=%lld slot-timeouts=%lld timeline-waits=%lld copies=%lld missing-slots=%lld submitted=%lld replay-packets=%lld\n"
                "CPU wall us: explicit-current-count=%lld explicit-current-total=%lld explicit-current-max=%lld "
                "hold-count=%lld hold-total=%lld hold-max=%lld submit-path-count=%lld submit-path-total=%lld submit-path-max=%lld "
                "drain-path-count=%lld drain-path-total=%lld drain-path-max=%lld",
                static_cast<long long>(now-startedUs),slotTimeouts,timelineWaits,copies,missingSlots,submitted,packets,
                explicitCurrent.count,explicitCurrent.totalUs,explicitCurrent.maxUs,
                slotHold.count,slotHold.totalUs,slotHold.maxUs,
                submitPath.count,submitPath.totalUs,submitPath.maxUs,
                drainPath.count,drainPath.totalUs,drainPath.maxUs);
            return text;
        }
    };
}
