#pragma once
#include "ObsContentHealth.h"
#include <cstdint>

// Version 1 ABI; mirrored in CaptureEngine.cs. No pixels or fingerprints.
struct QcObsContentHealth
{
    int32_t state, generation;
    int64_t session, source, publicationAgeUs, copyAgeUs, sampleAgeUs, staticUs;
    uint64_t copies, missingSlots, samples, changes, misses;
};
static_assert(sizeof(QcObsContentHealth) == 96);

namespace qc
{
    struct ObsHealthPublication
    {
        int64_t session = 0, source = 0, publishedUs = -1;
        int32_t generation = -1;
        int64_t lastCopyUs = -1, lastSampleUs = -1, sameSinceUs = -1;
        uint64_t copies = 0, missingSlots = 0, samples = 0, changes = 0, misses = 0;
        bool unavailable = false;

        static ObsHealthPublication Capture(const ObsContentHealth& health,
            int64_t session, int64_t source, int32_t generation, int64_t now) noexcept
        {
            return {session, source, now, generation,
                health.lastCopyUs, health.lastSampleUs, health.sameSinceUs,
                health.copies, health.missingSlots, health.samples, health.changes,
                health.misses, health.unavailable};
        }
        // Current epoch and fresh publication required. A stopped worker is
        // not a fresh observation of a delivery stall.
        bool Read(QcObsContentHealth& out, int64_t sessionNow, int64_t sourceNow,
            int32_t generationNow, int64_t now) const noexcept
        {
            out = {};
            if (session <= 0 || source <= 0 || generation < 0 ||
                session != sessionNow || source != sourceNow || generation != generationNow ||
                publishedUs < 0 || now < publishedUs ||
                now - publishedUs > ObsContentHealth::MaxGapUs ||
                lastCopyUs > publishedUs || lastSampleUs > publishedUs)
                return false;
            const auto age = [now](int64_t at) -> int64_t { return at < 0 ? -1 : now - at; };
            ObsContentHealth health{};
            health.lastCopyUs = lastCopyUs;
            health.lastSampleUs = lastSampleUs;
            health.sameSinceUs = sameSinceUs;
            health.unavailable = unavailable;
            out = {static_cast<int32_t>(health.Assess(now)), generation, session, source,
                now - publishedUs, age(lastCopyUs), age(lastSampleUs),
                lastSampleUs < 0 ? 0 : lastSampleUs - sameSinceUs,
                copies, missingSlots, samples, changes, misses};
            return true;
        }
    };
}
