// Standalone, source-free test for the OBS consumer display authority.
// No display, window or GPU is touched: a scripted probe stands in for
// MonitorFromWindow / GetMonitorInfoW / EnumDisplayDevicesW and counts calls.
#include "../../src/Muninn.Capture/ObsDisplayAuthority.h"
#include <cstdlib>
#include <iostream>
#include <map>

namespace
{
    int failures = 0;
    void Check(bool condition, const char* what)
    {
        if (condition) return;
        ++failures;
        std::cerr << "FAIL: " << what << "\n";
    }

    const HMONITOR A = reinterpret_cast<HMONITOR>(static_cast<uintptr_t>(0x1001));
    const HMONITOR B = reinterpret_cast<HMONITOR>(static_cast<uintptr_t>(0x1002));
    const HMONITOR C = reinterpret_cast<HMONITOR>(static_cast<uintptr_t>(0x1003));
    const HWND Game = reinterpret_cast<HWND>(static_cast<uintptr_t>(0x2001));

    struct SpyProbe
    {
        HMONITOR monitor = nullptr;
        std::map<HMONITOR, std::wstring> devices;
        std::map<std::wstring, std::wstring> physical;
        std::map<std::wstring, bool> cloned;
        mutable long long monitorCalls = 0, deviceCalls = 0, identityCalls = 0;

        HMONITOR MonitorOf(HWND window) const noexcept
        {
            ++monitorCalls;
            return window == Game ? monitor : nullptr;
        }
        bool DeviceOf(HMONITOR value, std::wstring& device) const
        {
            ++deviceCalls;
            const auto it = devices.find(value);
            if (it == devices.end()) return false;
            device = it->second;
            return true;
        }
        bool Identity(const std::wstring& device, DWORD index, std::wstring& identity) const
        {
            ++identityCalls;
            if (index == 0)
            {
                const auto it = physical.find(device);
                if (it == physical.end()) return false;
                identity = it->second;
                return true;
            }
            const auto it = cloned.find(device);
            if (it == cloned.end() || !it->second) return false;
            identity = L"clone";
            return true;
        }
    };

    using Authority = qc::ObsDisplayAuthority<SpyProbe>;

    std::vector<qc::ObsDisplayGrantEntry> Grants()
    {
        return { {L"\\\\.\\DISPLAY1", L"MONITOR\\AAA0001"}, {L"\\\\.\\DISPLAY2", L"MONITOR\\BBB0002"} };
    }

    void Topology(SpyProbe& probe)
    {
        probe.devices = { {A, L"\\\\.\\DISPLAY1"}, {B, L"\\\\.\\DISPLAY2"}, {C, L"\\\\.\\DISPLAY3"} };
        probe.physical = { {L"\\\\.\\DISPLAY1", L"MONITOR\\AAA0001"}, {L"\\\\.\\DISPLAY2", L"MONITOR\\BBB0002"},
                           {L"\\\\.\\DISPLAY3", L"MONITOR\\CCC0003"} };
        probe.cloned.clear();
        probe.monitor = A;
    }

    void SteadyStateHasNoEnumerationOnWorker()
    {
        Authority authority(Grants());
        auto& probe = authority.TestProbe();
        Topology(probe);
        Check(authority.Verify(Game, 0) == qc::ObsDisplayVerdict::Verified, "admission verifies");
        Check(probe.identityCalls == 2, "admission: identity + clone enumeration");
        uint64_t nextSelf = 0;
        long long watchIdentity = probe.identityCalls, gateProceed = 0, gateCalls = 0;
        // 10 s at 60 fps with the 250 ms WatchLoop refreshing the proof.
        uint64_t nextWatch = 250;
        for (uint64_t now = 0; now <= 10'000; now += 16)
        {
            if (now >= nextWatch)
            {
                const auto before = probe.identityCalls;
                Check(authority.Verify(Game, now) == qc::ObsDisplayVerdict::Verified, "watchdog verifies");
                watchIdentity += probe.identityCalls - before;
                nextWatch += 250;
            }
            ++gateCalls;
            if (authority.Gate(Game, now, nextSelf) == qc::ObsFrameGate::Proceed) ++gateProceed;
        }
        Check(gateProceed == gateCalls, "steady state: every slot attempt proceeds");
        Check(nextSelf == 0, "steady state: worker never self-verifies");
        Check(probe.identityCalls == watchIdentity, "steady state: zero EnumDisplayDevicesW from the worker gate");
        Check(watchIdentity == 2 + 2 * 40, "watchdog: two enumerations per 250 ms tick");
        // One MonitorFromWindow per gate call and per verification; no GetMonitorInfoW per frame.
        Check(probe.deviceCalls == 41, "GetMonitorInfoW only during full verification");
    }

    void StaleProofSelfVerifiesOnceAndIsBounded()
    {
        Authority authority(Grants());
        auto& probe = authority.TestProbe();
        Topology(probe);
        Check(authority.Verify(Game, 1'000) == qc::ObsDisplayVerdict::Verified, "initial verify");
        Check(authority.Cached(Game, 1'000 + Authority::FreshnessMs), "cached until freshness bound");
        Check(!authority.Cached(Game, 1'001 + Authority::FreshnessMs), "never accepted beyond freshness bound");
        uint64_t nextSelf = 0;
        const auto before = probe.identityCalls;
        Check(authority.Gate(Game, 2'001, nextSelf) == qc::ObsFrameGate::Proceed, "stale proof: self-verified");
        Check(probe.identityCalls - before == 2 && nextSelf == 2'001 + Authority::VerifyIntervalMs,
            "stale proof: exactly one full verification, rate-limited");
        Check(authority.Gate(Game, 2'002, nextSelf) == qc::ObsFrameGate::Proceed && probe.identityCalls - before == 2,
            "fresh proof again: no further enumeration");
        // A clock that goes backwards never extends a proof.
        Check(!authority.Cached(Game, 1'500), "earlier clock never accepted");
    }

    void MoveAmongGrantedDisplays()
    {
        Authority authority(Grants());
        auto& probe = authority.TestProbe();
        Topology(probe);
        Check(authority.Verify(Game, 0) == qc::ObsDisplayVerdict::Verified, "verify on A");
        probe.monitor = B;
        Check(!authority.Cached(Game, 10), "a moved window is not proven by A's proof");
        uint64_t nextSelf = 0;
        Check(authority.Gate(Game, 10, nextSelf) == qc::ObsFrameGate::Proceed, "granted B verified immediately");
        Check(authority.Cached(Game, 11), "B now cached");
        probe.monitor = A;
        // Rate-limited: back to A within the interval waits for the next verification.
        Check(authority.Gate(Game, 20, nextSelf) == qc::ObsFrameGate::Wait, "second move inside interval waits");
        Check(authority.Gate(Game, 10 + Authority::VerifyIntervalMs, nextSelf) == qc::ObsFrameGate::Proceed,
            "verified on next interval");
        Check(!authority.Failed(), "granted moves never fail");
    }

    void DefiniteMismatchesLatch()
    {
        {
            Authority authority(Grants());
            auto& probe = authority.TestProbe();
            Topology(probe);
            Check(authority.Verify(Game, 0) == qc::ObsDisplayVerdict::Verified, "verify");
            probe.monitor = C;
            uint64_t nextSelf = 0;
            Check(authority.Gate(Game, 5, nextSelf) == qc::ObsFrameGate::End, "non-granted display ends");
            probe.monitor = A;
            Check(authority.Verify(Game, 300) == qc::ObsDisplayVerdict::Mismatch, "mismatch is latched");
            Check(!authority.Cached(Game, 300) && authority.Failed(), "never revived");
        }
        {
            Authority authority(Grants());
            auto& probe = authority.TestProbe();
            Topology(probe);
            Check(authority.Verify(Game, 0) == qc::ObsDisplayVerdict::Verified, "verify");
            probe.cloned[L"\\\\.\\DISPLAY1"] = true;
            Check(authority.Verify(Game, 250) == qc::ObsDisplayVerdict::Mismatch, "clone refused by watchdog");
            Check(!authority.Cached(Game, 251), "clone stops frames immediately");
        }
        {
            // Device name reused by a different physical monitor.
            Authority authority(Grants());
            auto& probe = authority.TestProbe();
            Topology(probe);
            Check(authority.Verify(Game, 0) == qc::ObsDisplayVerdict::Verified, "verify");
            probe.physical[L"\\\\.\\DISPLAY1"] = L"MONITOR\\ZZZ9999";
            Check(authority.Verify(Game, 250) == qc::ObsDisplayVerdict::Mismatch, "physical identity reuse refused");
        }
        {
            // HMONITOR value reused for a non-granted device after a topology change:
            // accepted at most until the next watchdog verification (<= 250 ms, never > FreshnessMs).
            Authority authority(Grants());
            auto& probe = authority.TestProbe();
            Topology(probe);
            Check(authority.Verify(Game, 0) == qc::ObsDisplayVerdict::Verified, "verify");
            probe.devices[A] = L"\\\\.\\DISPLAY3";
            Check(authority.Cached(Game, 100), "documented bound: cached until next verification");
            Check(authority.Verify(Game, 250) == qc::ObsDisplayVerdict::Mismatch, "watchdog detects reuse");
            Check(!authority.Cached(Game, 251), "reuse refused after watchdog");
        }
    }

    void RestoreRechecksPhysicalIdentity()
    {
        for (int variant = 0; variant < 5; ++variant)
        {
            Authority authority(Grants());
            auto& probe = authority.TestProbe();
            Topology(probe);
            Check(authority.Verify(Game, 0) == qc::ObsDisplayVerdict::Verified, "admit original display");
            uint64_t nextSelf = 0;
            probe.monitor = nullptr;
            Check(authority.Gate(Game, 100, nextSelf) == qc::ObsFrameGate::Wait, "parked during restore");
            Check(nextSelf == 100 + Authority::VerifyIntervalMs, "normal retry scheduled");
            probe.monitor = A;
            if (variant == 1) probe.physical[probe.devices[A]] = L"other";
            if (variant == 2) probe.cloned[probe.devices[A]] = true;
            if (variant == 3) probe.physical.erase(probe.devices[A]);
            if (variant == 4) probe.devices[A] = L"unknown";
            const auto before = probe.identityCalls;
            const auto gate = authority.Gate(Game, 105, nextSelf);
            if (!variant)
            {
                Check(gate == qc::ObsFrameGate::Proceed, "first restored slot re-verified inside cooldown");
                Check(probe.identityCalls == before + 2, "fresh identity and clone checks required");
                probe.monitor = nullptr;
                authority.Verify(Game, 107);
                probe.monitor = A;
                Check(authority.Gate(Game, 108, nextSelf) == qc::ObsFrameGate::Wait &&
                    probe.identityCalls == before + 2, "monitor flapping cannot force unbounded enumeration");
            }
            else if (variant == 3)
            {
                Check(gate == qc::ObsFrameGate::Wait, "detached monitor cannot resume");
                const auto count = probe.identityCalls;
                Check(authority.Gate(Game, 106, nextSelf) == qc::ObsFrameGate::Wait &&
                    count == probe.identityCalls, "persistent detach still rate-limited");
            }
            else Check(gate == qc::ObsFrameGate::End && authority.Failed(), "restore refuses changed display");
        }
    }

    void TransientUnavailabilityIsBounded()
    {
        {
            Authority authority(Grants());
            auto& probe = authority.TestProbe();
            Topology(probe);
            probe.monitor = nullptr;
            uint64_t nextSelf = 0;
            Check(authority.Gate(Game, 1, nextSelf) == qc::ObsFrameGate::Wait, "no monitor");
            probe.monitor = A;
            Check(authority.Gate(Game, 1 + Authority::TransientGraceMs, nextSelf) == qc::ObsFrameGate::End,
                "a late return cannot revive expired grace");
        }
        {
            Authority authority(Grants());
            auto& probe = authority.TestProbe();
            Topology(probe);
            Check(authority.Verify(Game, 0) == qc::ObsDisplayVerdict::Verified, "verify");
            probe.monitor = nullptr; // window on no monitor (topology flux)
            Check(authority.Verify(Game, 250) == qc::ObsDisplayVerdict::Unavailable, "no monitor is transient");
            Check(!authority.Failed() && !authority.Cached(Game, 251), "transient: no frames, not failed");
            uint64_t nextSelf = 0;
            long long selfChecks = 0;
            const auto monitorBefore = probe.monitorCalls;
            for (uint64_t now = 251; now < 1'251; ++now)
            {
                const auto scheduled = nextSelf;
                Check(authority.Gate(Game, now, nextSelf) == qc::ObsFrameGate::Wait, "transient waits");
                if (nextSelf != scheduled) ++selfChecks;
            }
            Check(selfChecks == 4, "transient: self-verification rate-limited to one per interval");
            Check(probe.monitorCalls - monitorBefore == 1'000 + 4, "one MonitorFromWindow per attempt plus verifications");
            probe.monitor = A; // restored within grace
            Check(authority.Gate(Game, 5'000, nextSelf) == qc::ObsFrameGate::Proceed, "recovers within grace");
            Check(!authority.TransientExpired(20'000), "recovery clears the transient clock");
        }
        {
            Authority authority(Grants());
            auto& probe = authority.TestProbe();
            Topology(probe);
            Check(authority.Verify(Game, 0) == qc::ObsDisplayVerdict::Verified, "verify");
            probe.physical.erase(L"\\\\.\\DISPLAY1"); // no attached monitor behind the device
            Check(authority.Verify(Game, 1'000) == qc::ObsDisplayVerdict::Unavailable, "detached monitor is transient");
            Check(!authority.TransientExpired(1'000 + Authority::TransientGraceMs - 1), "inside grace");
            Check(authority.TransientExpired(1'000 + Authority::TransientGraceMs), "grace exhausted");
            uint64_t nextSelf = 0;
            Check(authority.Gate(Game, 1'000 + Authority::TransientGraceMs, nextSelf) == qc::ObsFrameGate::End,
                "exhausted grace ends");
        }
    }

    void OrderingAndCase()
    {
        Authority authority(Grants());
        auto& probe = authority.TestProbe();
        Topology(probe);
        probe.devices[A] = L"\\\\.\\display1";
        probe.physical[L"\\\\.\\display1"] = L"monitor\\aaa0001";
        Check(authority.Verify(Game, 200) == qc::ObsDisplayVerdict::Verified, "case-insensitive grant match");
        probe.monitor = nullptr;
        Check(authority.Verify(Game, 100) == qc::ObsDisplayVerdict::Unavailable, "older observation reported");
        probe.monitor = A;
        Check(authority.Cached(Game, 201), "older observation never replaces a newer proof");
        probe.monitor = C;
        Check(authority.Verify(Game, 50) == qc::ObsDisplayVerdict::Mismatch && authority.Failed(),
            "a definite mismatch latches regardless of order");
        Authority empty;
        empty.TestProbe().monitor = A;
        Topology(empty.TestProbe());
        Check(empty.Verify(Game, 0) == qc::ObsDisplayVerdict::Mismatch, "no grants: nothing is verified");
    }
}

int main()
{
    SteadyStateHasNoEnumerationOnWorker();
    StaleProofSelfVerifiesOnceAndIsBounded();
    MoveAmongGrantedDisplays();
    DefiniteMismatchesLatch();
    RestoreRechecksPhysicalIdentity();
    TransientUnavailabilityIsBounded();
    OrderingAndCase();
    if (failures)
    {
        std::cerr << failures << " OBS display authority check(s) failed\n";
        return EXIT_FAILURE;
    }
    std::cout << "OBS display authority PASS\n";
    return EXIT_SUCCESS;
}
