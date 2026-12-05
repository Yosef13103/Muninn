#include "../../src/QuickClip.Capture/Audio.h"
#include <cassert>
#include <future>
#include <iostream>

using Registry = qc::LegacyMicEndpointClaims;

static void ExplicitPriorityOnDefaultChange()
{
    Registry claims({ L"explicit" });
    {
        Registry::Lease systemDefault(&claims);
        assert(systemDefault.TryClaim(L"initial-default", true));
        Registry::Lease explicitMic(&claims);
        assert(explicitMic.TryClaim(L"explicit", false));
    }
    Registry::Lease changedDefault(&claims);
    assert(!changedDefault.TryClaim(L"EXPLICIT", true));
    Registry::Lease reconnected(&claims);
    assert(reconnected.TryClaim(L"explicit", false));
    assert(changedDefault.TryClaim(L"another-default", true));
}

static void ReleaseOnEarlyExit()
{
    Registry claims({});
    {
        Registry::Lease attempt(&claims);
        assert(!attempt.TryClaim(L"", true));
        assert(attempt.TryClaim(L"default", true));
        assert(!attempt.TryClaim(L"other", true));
        Registry::Lease denied(&claims);
        assert(!denied.TryClaim(L"DEFAULT", true));
    }
    Registry::Lease retry(&claims);
    assert(retry.TryClaim(L"DEFAULT", true));
}

static void ConcurrentClaims()
{
    Registry claims({ L"explicit" });
    std::promise<void> start;
    std::promise<void> release;
    auto startSignal = start.get_future().share();
    auto releaseSignal = release.get_future().share();
    std::promise<bool> first;
    std::promise<bool> second;
    std::promise<bool> systemDefault;
    const auto attempt = [&](const wchar_t* id, bool useDefault, std::promise<bool>& result)
    {
        Registry::Lease lease(&claims);
        startSignal.wait();
        result.set_value(lease.TryClaim(id, useDefault));
        releaseSignal.wait();
    };
    std::thread a(attempt, L"explicit", false, std::ref(first));
    std::thread b(attempt, L"EXPLICIT", false, std::ref(second));
    std::thread c(attempt, L"explicit", true, std::ref(systemDefault));
    start.set_value();
    const bool firstWon = first.get_future().get();
    const bool secondWon = second.get_future().get();
    assert(firstWon != secondWon);
    assert(!systemDefault.get_future().get());
    release.set_value();
    a.join();
    b.join();
    c.join();
    Registry::Lease next(&claims);
    assert(next.TryClaim(L"explicit", false));
}

int main()
{
    ExplicitPriorityOnDefaultChange();
    ReleaseOnEarlyExit();
    ConcurrentClaims();
    std::cout << "LegacyMicEndpointTests: 3 passed\n";
}
