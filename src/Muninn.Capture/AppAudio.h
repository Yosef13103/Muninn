#pragma once

#include <cstdint>
#include <array>
#include <string>
#include <algorithm>

// Mirrored in CaptureEngine. The role is independent of the enabled stream index.
// started is the exact process creation FILETIME, not a rounded timestamp.
struct QcAppAudioV1
{
    uint32_t role, pid;
    int64_t started;
};
static_assert(sizeof(QcAppAudioV1) == 16);

namespace qc
{
    struct MixerSource
    {
        int track, pid;
        int64_t started;
        int gain;
        auto operator<=>(const MixerSource&) const = default;
    };

    struct AppAudioRequest
    {
        const QcAppAudioV1* roots;
        int count;
    };

    struct AppAudioPlan
    {
        static constexpr const char* Names[] = { "Game", "Chat", "Music" };
        std::array<QcAppAudioV1, 3> roots{};
        int count = 0;
        int64_t mixerId = 0;
        std::array<std::wstring,7> titles{};

        bool Assign(const AppAudioRequest& request, uint32_t self)
        {
            count = 0;
            if (!request.roots || request.count < 1 || request.count > static_cast<int>(roots.size())) return false;
            std::copy_n(request.roots, request.count, roots.begin());
            for (int i = 0; i < request.count; ++i)
            {
                const auto& root = roots[i];
                if (!root.role || root.role > std::size(Names) || (i && roots[i - 1].role >= root.role) ||
                    !root.pid || root.pid == 4 || root.pid == self || root.started <= 0) return false;
                for (int j = 0; j < i; ++j)
                    if (root.pid == roots[j].pid) return false;
            }
            count = request.count;
            return true;
        }

        // Trace only as far as a process older than every selected root. A
        // missing/reused parent or cycle before that boundary is ambiguous.
        // Include Muninn itself in this check to prevent capturing our preview.
        template<class Parent>
        bool Disjoint(uint32_t self, int64_t selfStarted, Parent parent) const
        {
            if (!count || selfStarted <= 0) return false;
            int64_t earliest = roots[0].started;
            for (int i = 1; i < count; ++i) earliest = std::min(earliest, roots[i].started);
            for (int i = 0; i <= count; ++i)
            {
                auto pid = i == count ? self : roots[i].pid;
                auto created = i == count ? selfStarted : roots[i].started;
                for (int depth = 0; created >= earliest; ++depth)
                {
                    uint32_t ancestor = 0;
                    int64_t started = 0;
                    if (depth == 128 || !parent(pid, ancestor, started)) return false;
                    if (ancestor == 0 || ancestor == 4) break;
                    if (started <= 0 || started > created || ancestor == self) return false;
                    for (int j = 0; j < count; ++j)
                        if (roots[j].pid == ancestor) return false;
                    pid = ancestor;
                    created = started;
                }
            }
            return true;
        }
    };
}
