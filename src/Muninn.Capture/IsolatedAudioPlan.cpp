#include "IsolatedAudioPlan.h"
#include "Engine.h"
#include <cstring>

namespace qc
{
    bool ValidIsolatedAudioPlan(const IsolatedAudioPlanV1& p)
    {
        const auto& d = p.desktop;
        const auto& a = p.application;
        return p.size == sizeof(p) && p.version == 1 && p.graph > 0 &&
            p.generation > 0 && p.treeRevision > 0 && p.flags == 0 && p.reserved == 0 &&
            d.kind == static_cast<uint32_t>(SourceKind::ProcessExclude) && d.track == 0 &&
            a.kind == static_cast<uint32_t>(SourceKind::ProcessInclude) && a.track == 1 &&
            d.reserved == 0 && a.reserved == 0 && d.pid != 0 && d.pid != 4 &&
            d.pid == a.pid && d.started > 0 && d.started == a.started;
    }

    IsolatedAudioPairGate::IsolatedAudioPairGate(const IsolatedAudioPlanV1& plan) : plan_(plan)
    {
        if (ValidIsolatedAudioPlan(plan_))
            root_ = std::make_unique<ProcessAudioLease>(plan_.desktop.pid, plan_.desktop.started);
        // Even an invalid initial lease goes through TryUse/Revoke so the
        // owner receives the terminal invalidation callback.
    }

    IsolatedAudioState IsolatedAudioPairGate::State() const
    {
        std::lock_guard guard(lock_);
        return state_;
    }

    bool IsolatedAudioPairGate::Current(const IsolatedAudioPairReceipt& r) const
    {
        auto valid = [](const IsolatedAudioSourceReceipt& s, const IsolatedAudioSourceV1& expected)
        {
            return s.source == expected && s.strict && s.lifetimeCurrent && !s.endpointFallback &&
                s.error == S_OK && s.packets >= 0 &&
                s.stage >= AudioStage::Pending && s.stage <= AudioStage::Streaming &&
                (s.stage == AudioStage::Streaming || s.packets == 0);
        };
        return root_ && root_->Current() && r.graph == plan_.graph &&
            r.generation == plan_.generation && r.treeRevision == plan_.treeRevision &&
            r.observation > observation_ && r.authorizationCurrent && r.treeCurrent &&
            r.runtimeQualified && r.selfPlaybackExcluded &&
            r.desktop.packets >= desktopPackets_ && r.application.packets >= applicationPackets_ &&
            valid(r.desktop, plan_.desktop) && valid(r.application, plan_.application);
    }

    bool IsolatedAudioPairGate::Streaming(const IsolatedAudioSourceReceipt& source)
    {
        // A successful start alone is not packet readiness. A genuine silent
        // packet counts; this does not require somebody to speak/play audio.
        return source.stage == AudioStage::Streaming && source.packets > 0;
    }
}

extern "C"
{
    // Non-activating transport parser. Never opens a process, starts an engine,
    // accepts a qualification, or changes the existing graph.
    __declspec(dllexport) int qc_validate_isolated_audio_plan_v1(const void* bytes, uint32_t length)
    {
        if (!bytes || length != sizeof(qc::IsolatedAudioPlanV1)) return 0;
        qc::IsolatedAudioPlanV1 plan{};
        std::memcpy(&plan, bytes, sizeof(plan));
        return qc::ValidIsolatedAudioPlan(plan) ? 1 : 0;
    }

    // Fixture-only gate/ring exercise. Own-process lifetime only; no audio
    // endpoint, process discovery, recording, or live capture API is called.
    // Each scenario has its own native gate, synthetic packet ring and receipts.
    __declspec(dllexport) int qc_test_isolated_audio_pair_v1(int scenario)
    {
        if (scenario < 0 || scenario > 21) return 0;
        FILETIME started{}, exited{}, kernel{}, user{};
        if (!GetProcessTimes(GetCurrentProcess(), &started, &exited, &kernel, &user)) return 0;
        const auto stamp = static_cast<int64_t>((static_cast<uint64_t>(started.dwHighDateTime) << 32) | started.dwLowDateTime);
        const auto pid = GetCurrentProcessId();
        const auto include = static_cast<uint32_t>(qc::SourceKind::ProcessInclude);
        const auto exclude = static_cast<uint32_t>(qc::SourceKind::ProcessExclude);
        qc::IsolatedAudioPlanV1 plan{ sizeof(qc::IsolatedAudioPlanV1), 1, 71, 5, 9, 0, 0,
            { exclude, 0, pid, 0, stamp }, { include, 1, pid, 0, stamp } };
        // A mismatched lifetime cannot be turned into a live lease by a
        // positive synthetic receipt.
        if (scenario == 17) { ++plan.desktop.started; ++plan.application.started; }
        qc::IsolatedAudioPairGate gate(plan);
        qc::PacketRing ring(10'000'000);
        int clears = 0, uses = 0;
        auto invalidate = [&] { ++clears; ring.Clear(); };
        auto receipt = qc::IsolatedAudioPairReceipt{ plan.graph, plan.generation, plan.treeRevision, 1,
            true, true, true, true,
            { plan.desktop, qc::AudioStage::Streaming, S_OK, true, true, false, 1 },
            { plan.application, qc::AudioStage::Streaming, S_OK, true, true, false, 1 } };
        auto empty = [&] { QcReplayMemoryStats stats{}; return ring.TryMemoryStats(stats) &&
            stats.videoPackets == 0 && stats.audioPackets == 0 && stats.referencedBufferBytes == 0; };
        auto publish = [&]
        {
            ++uses;
            for (int stream = 0; stream < 3; ++stream)
            {
                AVPacket* packet = av_packet_alloc();
                if (!packet || av_new_packet(packet, 8) < 0) { av_packet_free(&packet); return false; }
                ring.Push(packet, stream, 1'000'000 + uses * 1000, true, 1);
            }
            return true;
        };
        if (scenario == 17)
            return !gate.TryUse(receipt, invalidate, publish) && clears == 1 && uses == 0 &&
                gate.State() == qc::IsolatedAudioState::Revoked && empty() ? 1 : 0;

        if (scenario == 18)
        {
            receipt.application.error = E_FAIL;
            return !gate.TryUse(receipt, invalidate, publish) && clears == 1 && uses == 0 &&
                gate.State() == qc::IsolatedAudioState::Revoked && empty() ? 1 : 0;
        }
        if (scenario == 21)
        {
            gate.Revoke(invalidate);
            return !gate.TryUse(receipt, invalidate, publish) && clears == 1 && uses == 0 && empty() ? 1 : 0;
        }
        // Both streams must deliver a packet, not just report Start/Streaming.
        receipt.application.packets = 0;
        if (gate.TryUse(receipt, invalidate, publish) || !empty() || uses || clears ||
            gate.State() != qc::IsolatedAudioState::Waiting) return 0;
        ++receipt.observation;
        receipt.application.packets = 2;
        if (!gate.TryUse(receipt, invalidate, publish) || empty() || uses != 1 ||
            gate.State() != qc::IsolatedAudioState::Ready) return 0;
        ++receipt.observation;
        if (scenario == 0)
        {
            // A fresh complete pair permits another operation, unlike a
            // cached readiness flag or repeated receipt.
            if (!gate.TryUse(receipt, invalidate, publish) || uses != 2) return 0;
            gate.Revoke(invalidate);
        }
        else if (scenario == 20)
        {
            // A failed ring callback (possibly after partial publication)
            // revokes the whole buffer instead of leaving a ready state.
            if (gate.TryUse(receipt, invalidate, [&] { publish(); return false; })) return 0;
        }
        else
        {
            switch (scenario)
            {
                case 1: receipt.application.stage = qc::AudioStage::Pending; receipt.application.packets = 0; break;
                case 2: receipt.desktop.error = E_FAIL; break;
                case 3: receipt.desktop.endpointFallback = true; break;
                case 4: receipt.application.strict = false; break;
                case 5: receipt.application.lifetimeCurrent = false; break;
                case 6: ++receipt.application.source.started; break;
                case 7: ++receipt.graph; break;
                case 8: ++receipt.generation; break;
                case 9: ++receipt.treeRevision; break;
                case 10: --receipt.observation; break;
                case 11: receipt.authorizationCurrent = false; break;
                case 12: receipt.treeCurrent = false; break;
                case 13: receipt.runtimeQualified = false; break;
                case 14: receipt.selfPlaybackExcluded = false; break;
                case 15: receipt.desktop.source.kind = include; break;
                case 16: receipt.desktop.packets = 0; break;
                case 19: receipt.application.packets = 1; break;
                default: return 0;
            }
            if (gate.TryUse(receipt, invalidate, publish) || uses != 1) return 0;
        }
        if (clears != 1 || !empty() || gate.State() != qc::IsolatedAudioState::Revoked) return 0;
        // A fresh positive observation, even for the original graph, cannot
        // revive a revoked replay. Revoke is idempotent.
        receipt = { plan.graph, plan.generation, plan.treeRevision, 100, true, true, true, true,
            { plan.desktop, qc::AudioStage::Streaming, S_OK, true, true, false, 4 },
            { plan.application, qc::AudioStage::Streaming, S_OK, true, true, false, 4 } };
        const auto before = uses;
        gate.Revoke(invalidate);
        return !gate.TryUse(receipt, invalidate, publish) && clears == 1 && uses == before && empty() ? 1 : 0;
    }
}
