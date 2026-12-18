#pragma once
#include <cstdint>
#include <cstdio>
#include <string>

namespace qc
{
    // Worker-local diagnostics. Fingerprints never leave this object.
    // Repeated content is suspicion, never proof of source failure.
    struct ObsContentHealth
    {
        static constexpr int64_t IntervalUs = 250'000, MaxGapUs = 750'000, SuspectUs = 3'000'000;
        int64_t lastCopyUs = -1, lastSampleUs = -1, sameSinceUs = -1;
        uint64_t copies = 0, missingSlots = 0, samples = 0, changes = 0, misses = 0, fingerprint = 0;
        bool unavailable = false;
        void Copy(int64_t now, uint64_t missing) { lastCopyUs = now; ++copies; missingSlots += missing; }
        void Sample(int64_t at, uint64_t hash)
        {
            if (at < 0 || at <= lastSampleUs) return;
            if (lastSampleUs < 0 || at - lastSampleUs > MaxGapUs || hash != fingerprint)
            {
                if (lastSampleUs >= 0 && hash != fingerprint) ++changes;
                sameSinceUs = at;
            }
            fingerprint = hash; lastSampleUs = at; ++samples;
        }
        enum class State { Waiting, Unavailable, Sampling, SuspectStatic, DeliveryStall };
        State Assess(int64_t now) const
        {
            if (lastCopyUs >= 0 && now >= lastCopyUs && now - lastCopyUs >= SuspectUs)
                return State::DeliveryStall;
            if (unavailable) return State::Unavailable;
            if (lastSampleUs < 0 || now < lastSampleUs || now - lastSampleUs > MaxGapUs)
                return State::Waiting;
            return lastSampleUs - sameSinceUs >= SuspectUs ? State::SuspectStatic : State::Sampling;
        }
        std::string Format(int64_t now) const
        {
            const char* state = "waiting";
            switch (Assess(now)) {
            case State::Unavailable: state = "unavailable"; break;
            case State::Sampling: state = "sampling"; break;
            case State::SuspectStatic: state = "suspect-static"; break;
            case State::DeliveryStall: state = "delivery-stall"; break;
            default: break;
            }
            char buf[512];
            std::snprintf(buf, sizeof buf,
                "OBS content health: state=%s copies=%llu missing-slots=%llu samples=%llu changes=%llu misses=%llu static-us=%lld sample-age-us=%lld",
                state, static_cast<unsigned long long>(copies), static_cast<unsigned long long>(missingSlots),
                static_cast<unsigned long long>(samples), static_cast<unsigned long long>(changes),
                static_cast<unsigned long long>(misses),
                static_cast<long long>(lastSampleUs < 0 ? 0 : lastSampleUs - sameSinceUs),
                static_cast<long long>(lastSampleUs < 0 || now < lastSampleUs ? -1 : now - lastSampleUs));
            return buf;
        }
    };
}
