// Closed prerequisite for a future admitted, single-tree complementary audio graph.
// No graph start or device activation is provided by this contract.
#pragma once
#include "Audio.h"
#include <cstddef>

namespace qc
{
    // Fixed-width, pointer-free V1 wire format. The managed mirror is
    // CaptureEngine.IsolatedAudioPlan.cs. Unknown sizes, flags and versions
    // are rejected, not interpreted as a legacy PID-only route.
    struct IsolatedAudioSourceV1
    {
        uint32_t kind, track, pid, reserved;
        int64_t started;
        bool operator==(const IsolatedAudioSourceV1&) const = default;
    };
    struct IsolatedAudioPlanV1
    {
        uint32_t size, version;
        int64_t graph, generation, treeRevision;
        uint32_t flags, reserved;
        IsolatedAudioSourceV1 desktop, application;
        bool operator==(const IsolatedAudioPlanV1&) const = default;
    };
    static_assert(sizeof(IsolatedAudioSourceV1) == 24);
    static_assert(sizeof(IsolatedAudioPlanV1) == 88);
    static_assert(offsetof(IsolatedAudioPlanV1, desktop) == 40);
    static_assert(offsetof(IsolatedAudioPlanV1, application) == 64);

    // Only structural validation. Neither a valid plan nor a root handle is
    // evidence of containment, tree provenance, consent or native separation.
    bool ValidIsolatedAudioPlan(const IsolatedAudioPlanV1& plan);

    enum class IsolatedAudioState { Waiting, Ready, Revoked };

    struct IsolatedAudioSourceReceipt
    {
        IsolatedAudioSourceV1 source;
        AudioStage stage;
        HRESULT error;
        bool strict, lifetimeCurrent, endpointFallback;
        int64_t packets; // successful packets, including actual silent packets
    };

    // Internal receipts must come from the admitted native pair and trusted
    // broker, never settings, a PID-only update, or a cached manifest. The
    // graph owner must freshly verify tree membership, consent, runtime and
    // prevention of its own playback from entering the complement.
    struct IsolatedAudioPairReceipt
    {
        int64_t graph, generation, treeRevision, observation;
        bool authorizationCurrent, treeCurrent, runtimeQualified, selfPlaybackExcluded;
        IsolatedAudioSourceReceipt desktop, application;
    };

    // One instance per graph/generation. All publication/snapshot decisions
    // and terminal invalidation serialize on the SAME gate. No cached Ready
    // status is an authorization to publish. No re-admission after loss.
    // Callbacks are bounded, non-reentrant native ring operations only; the
    // future graph owner must also stop sources and prevent external save
    // publication using its existing replay transaction/lifetime locks.
    class IsolatedAudioPairGate
    {
    public:
        explicit IsolatedAudioPairGate(const IsolatedAudioPlanV1& plan);
        IsolatedAudioState State() const;
        template<class Invalidate, class Use>
        bool TryUse(const IsolatedAudioPairReceipt& receipt, Invalidate&& invalidate, Use&& use)
        {
            std::lock_guard guard(lock_);
            if (state_ == IsolatedAudioState::Revoked) return false;
            if (!Current(receipt))
            {
                RevokeLocked(invalidate);
                return false;
            }
            observation_ = receipt.observation;
            desktopPackets_ = receipt.desktop.packets;
            applicationPackets_ = receipt.application.packets;
            const bool ready = Streaming(receipt.desktop) && Streaming(receipt.application);
            if (!ready)
            {
                // Initial activation is not failure, but once ready any
                // readiness loss invalidates the entire pair and replay.
                if (state_ == IsolatedAudioState::Ready) RevokeLocked(invalidate);
                return false;
            }
            state_ = IsolatedAudioState::Ready;
            try
            {
                if (use() && root_->Current()) return true;
            }
            catch (...) { /* Failed ring operation cannot leave a ready graph. */ }
            RevokeLocked(invalidate);
            return false;
        }
        template<class Invalidate>
        void Revoke(Invalidate&& invalidate)
        {
            std::lock_guard guard(lock_);
            RevokeLocked(invalidate);
        }
    private:
        template<class Invalidate>
        void RevokeLocked(Invalidate& invalidate)
        {
            if (state_ == IsolatedAudioState::Revoked) return;
            state_ = IsolatedAudioState::Revoked;
            invalidate();
        }

        bool Current(const IsolatedAudioPairReceipt& receipt) const;
        static bool Streaming(const IsolatedAudioSourceReceipt& source);
        const IsolatedAudioPlanV1 plan_;
        std::unique_ptr<ProcessAudioLease> root_;
        mutable std::mutex lock_;
        IsolatedAudioState state_ = IsolatedAudioState::Waiting;
        int64_t observation_ = 0, desktopPackets_ = 0, applicationPackets_ = 0;
    };
}
