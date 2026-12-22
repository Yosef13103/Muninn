// No device activation or live inputs. Build alongside MuninnCapture.lib.
#include "../../src/Muninn.Capture/Engine.h"
#include <cassert>
#include <string_view>

extern "C" __declspec(dllimport) int qc_start_with_source_apps_v1(const QcConfig*, const QcEndpointTrack*, int,
    const QcAppAudioV1*, int, const QcVideoOptions*, const wchar_t*, const QcGameWindow*, wchar_t*, int);
extern "C" __declspec(dllimport) int qc_app_audio_current_v1();

int main()
{
    static_assert(!qc::SupportsAppAudioBuild(19041) && !qc::SupportsAppAudioBuild(20347));
    static_assert(qc::SupportsAppAudioBuild(20348) && qc::SupportsAppAudioBuild(22631));
    qc::AppAudioPlan plan;
    QcAppAudioV1 roots[] = { {1, 101, 1000}, {2, 202, 2000}, {3, 303, 3000} };
    constexpr uint32_t self = 404;
    for (int count : { -1, 0, 4, INT_MAX })
        assert(!plan.Assign({roots, count}, self));
    assert(!plan.Assign({nullptr, 1}, self));
    for (auto invalid : { QcAppAudioV1{0, 99, 100}, {4, 99, 100}, {1, 0, 100}, {1, 4, 100},
        {1, self, 100}, {1, 99, 0}, {1, 99, -1} })
        assert(!plan.Assign({&invalid, 1}, self));
    QcAppAudioV1 invalid[] = { roots[0], roots[0] };
    assert(!plan.Assign({invalid, 2}, self));
    invalid[1] = {2, 101, 2000};
    assert(!plan.Assign({invalid, 2}, self));
    invalid[0] = roots[2];
    assert(!plan.Assign({invalid, 2}, self));
    assert(plan.Assign({roots + 1, 2}, self));
    assert(std::string_view(plan.Names[plan.roots[0].role - 1]) == "Chat");
    assert(std::string_view(plan.Names[plan.roots[1].role - 1]) == "Music");
    assert(plan.Assign({roots, 3}, self));
    roots[1].pid = self;
    assert(plan.roots[1].pid == 202); // caller cannot mutate the accepted snapshot
    auto separate = [](uint32_t, uint32_t& parent, int64_t& stamp) {
        parent = 77; stamp = 500; return true;
    };
    assert(plan.Disjoint(self, 4000, separate));
    for (uint32_t descendant : {202u, 303u, self})
        assert(!plan.Disjoint(self, 4000, [&](uint32_t pid, uint32_t& parent, int64_t& stamp) {
            if (pid == descendant) { parent = 55; stamp = 1500; return true; }
            if (pid == 55) { parent = 101; stamp = 1000; return true; }
            return separate(pid, parent, stamp);
        }));
    assert(!plan.Disjoint(self, 4000, [](auto, auto&, auto&) { return false; }));
    assert(!plan.Disjoint(self, 4000, [](auto, auto& p, auto& s) { p = 55; s = 6000; return true; }));
    assert(!plan.Disjoint(self, 4000, [](auto, auto& p, auto& s) { p = 55; s = 1000; return true; }));

    // Exercise the actual product entry point. Every request is invalid before
    // probing capabilities or replacing a graph. No source is activated.
    QcConfig config{};
    config.bufferSeconds = 30;
    QcVideoOptions video{};
    QcAppAudioV1 bad{1, GetCurrentProcessId(), 1};
    QcEndpointTrack output{0, L"fake", L"Playback"};
    QcEndpointTrack mic{1, L"fake", L"Microphone"};
    auto refused = [&](const QcAppAudioV1* app, int n, const QcEndpointTrack* endpoint, int count) {
        wchar_t error[256]{};
        assert(qc_start_with_source_apps_v1(&config, endpoint, count, app, n, &video, nullptr, nullptr, error, 256) == 0);
        assert(std::wstring_view(error).starts_with(L"Application audio requires"));
        assert(!qc_app_audio_current_v1());
    };
    refused(nullptr, 0, nullptr, 0);
    refused(&bad, 1, &mic, 1);
    refused(roots, 1, &output, 1);
    refused(roots, 1, nullptr, -1);
    config.micCount = 1;
    refused(roots, 1, nullptr, 0);
    config.micCount = 0;
    config.splitMusic = 1;
    refused(roots, 1, nullptr, 0);
}
