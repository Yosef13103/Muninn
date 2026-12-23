#pragma once

#ifndef NOMINMAX
#define NOMINMAX
#endif
#include <windows.h>
#include <cstdint>
#include <cwchar>
#include <mutex>
#include <string>
#include <utility>
#include <vector>

namespace qc
{
    // Result of one full physical-display verification of the OBS game window.
    //  Verified    - on an explicitly granted display whose physical identity
    //                matches the grant and that is not a cloned source.
    //  Unavailable - topology in flux (no monitor for the window, monitor handle
    //                vanished, or the device has no attached physical monitor).
    //                Nothing may be captured; bounded by TransientGraceMs.
    //  Mismatch    - definite: a non-granted display, a different physical
    //                monitor behind a granted device name, or a clone. Latched.
    enum class ObsDisplayVerdict : uint8_t { Verified, Unavailable, Mismatch };

    // Video worker decision before each keyed-slot attempt.
    //  Proceed - the window's current monitor is proven; acquire and copy.
    //  Wait    - not proven right now (moved, stale, topology in flux); do not
    //            touch the slot, keep the authorized replay, try again later.
    //  End     - definite mismatch, failed lease or transient grace exhausted.
    enum class ObsFrameGate : uint8_t { Proceed, Wait, End };

    struct ObsDisplayGrantEntry { std::wstring device, identity; };

    // Production probe; each member maps to exactly one Win32 call.
    struct Win32ObsDisplayProbe
    {
        HMONITOR MonitorOf(HWND window) const noexcept
        {
            return MonitorFromWindow(window, MONITOR_DEFAULTTONULL);
        }
        bool DeviceOf(HMONITOR monitor, std::wstring& device) const
        {
            MONITORINFOEXW info{}; info.cbSize = sizeof info;
            if (!GetMonitorInfoW(monitor, &info)) return false;
            device.assign(info.szDevice);
            return true;
        }
        // EnumDisplayDevicesW(device, index, EDD_GET_DEVICE_INTERFACE_NAME).
        bool Identity(const std::wstring& device, DWORD index, std::wstring& identity) const
        {
            DISPLAY_DEVICEW physical{}; physical.cb = sizeof physical;
            if (!EnumDisplayDevicesW(device.c_str(), index, &physical, EDD_GET_DEVICE_INTERFACE_NAME)) return false;
            identity.assign(physical.DeviceID);
            return true;
        }
    };

    // Cached display membership for the OBS consumer (Muninn DXGI
    // work placement). The full identity + clone check (two display
    // enumerations) runs only in Verify: at admission, from the existing 250 ms
    // WatchLoop, at Save boundaries, and on the video worker only when the cache
    // is stale or the window changed monitor - never under videoLock or a keyed
    // mutex hold. The per-frame Cached check is one MonitorFromWindow plus a
    // comparison with the monitor proven by the latest full verification, which
    // must be at most FreshnessMs old. Topology changes (hotplug, clone, device
    // name or HMONITOR reuse) are therefore observed within one verification
    // interval and can never be accepted for longer than FreshnessMs.
    template <class Probe>
    class ObsDisplayAuthority final
    {
    public:
        static constexpr uint64_t VerifyIntervalMs = 250;
        static constexpr uint64_t FreshnessMs = 1000;
        static constexpr uint64_t TransientGraceMs = 10000;

        ObsDisplayAuthority() = default;
        explicit ObsDisplayAuthority(std::vector<ObsDisplayGrantEntry> grants) : grants_(std::move(grants)) {}
        ObsDisplayAuthority(const ObsDisplayAuthority&) = delete;
        ObsDisplayAuthority& operator=(const ObsDisplayAuthority&) = delete;

        // Construction only; grants are immutable once the lease is shared.
        void SetGrants(std::vector<ObsDisplayGrantEntry> grants) { grants_ = std::move(grants); }
        const std::vector<ObsDisplayGrantEntry>& Grants() const noexcept { return grants_; }
        Probe& TestProbe() noexcept { return probe_; }

        // Full verification. Never call while holding videoLock or a keyed mutex.
        ObsDisplayVerdict Verify(HWND window, uint64_t nowMs) const
        {
            const HMONITOR monitor = probe_.MonitorOf(window);
            std::wstring device, identity;
            ObsDisplayVerdict verdict = ObsDisplayVerdict::Unavailable;
            if (monitor && probe_.DeviceOf(monitor, device))
            {
                const ObsDisplayGrantEntry* grant = nullptr;
                for (const auto& candidate : grants_)
                    if (_wcsicmp(candidate.device.c_str(), device.c_str()) == 0) { grant = &candidate; break; }
                if (!grant) verdict = ObsDisplayVerdict::Mismatch;
                else if (!probe_.Identity(device, 0, identity)) verdict = ObsDisplayVerdict::Unavailable;
                else if (_wcsicmp(identity.c_str(), grant->identity.c_str()) != 0) verdict = ObsDisplayVerdict::Mismatch;
                // Reject ambiguous/cloned display sources rather than widening consent.
                else if (probe_.Identity(device, 1, identity)) verdict = ObsDisplayVerdict::Mismatch;
                else verdict = ObsDisplayVerdict::Verified;
            }
            std::lock_guard guard(lock_);
            if (verdict == ObsDisplayVerdict::Mismatch)
            {
                failed_ = true;
                verified_ = nullptr;
                return verdict;
            }
            if (failed_) return ObsDisplayVerdict::Mismatch;
            // Concurrent verifiers may finish out of order; an older
            // observation never replaces a newer one.
            if (observed_ && nowMs < observedAtMs_) return verdict;
            observed_ = true;
            observedAtMs_ = nowMs;
            missingMonitor_ = !monitor;
            if (verdict == ObsDisplayVerdict::Verified)
            {
                verified_ = monitor;
                verifiedAtMs_ = nowMs;
                unavailable_ = false;
            }
            else
            {
                verified_ = nullptr;
                if (!unavailable_) { unavailable_ = true; unavailableSinceMs_ = nowMs; }
            }
            return verdict;
        }

        // Per-frame check: one MonitorFromWindow, no display enumeration.
        // False means "not proven now" (stale, moved, unverifiable or failed),
        // never a reason by itself to revoke.
        bool Cached(HWND window, uint64_t nowMs, bool* monitorReturned = nullptr) const
        {
            const HMONITOR monitor = probe_.MonitorOf(window);
            std::lock_guard guard(lock_);
            if (monitorReturned) *monitorReturned = monitor && missingMonitor_ && !failed_ &&
                nowMs >= observedAtMs_ && nowMs >= nextRecoveryMs_;
            return !failed_ && monitor && monitor == verified_ &&
                nowMs >= verifiedAtMs_ && nowMs - verifiedAtMs_ <= FreshnessMs;
        }

        // Video worker policy. Steady state (WatchLoop keeps the proof fresh and
        // the window stays on its monitor) performs no display enumeration here.
        // A stale proof, a move to another monitor or a topology change triggers
        // one self-verification per interval, plus at most one recovery check
        // when a missing monitor returns. Enumeration stays outside the lock.
        // nextSelfVerifyMs is owned by the calling worker.
        ObsFrameGate Gate(HWND window, uint64_t nowMs, uint64_t& nextSelfVerifyMs) const
        {
            // During restore Windows can report no monitor for a single poll.
            // Do not keep a returned monitor behind the missing-monitor cooldown.
            // Only a new full identity and clone check can reopen the frame gate.
            bool returned = false;
            if (Cached(window, nowMs, &returned)) return ObsFrameGate::Proceed;
            if (returned || nowMs >= nextSelfVerifyMs)
            {
                {
                    std::lock_guard guard(lock_);
                    if (failed_ || (unavailable_ && nowMs >= unavailableSinceMs_ &&
                        nowMs - unavailableSinceMs_ >= TransientGraceMs)) return ObsFrameGate::End;
                    if (nowMs < nextSelfVerifyMs) nextRecoveryMs_ = nowMs + VerifyIntervalMs;
                }
                nextSelfVerifyMs = nowMs + VerifyIntervalMs;
                const auto verdict = Verify(window, nowMs);
                if (verdict == ObsDisplayVerdict::Verified) return ObsFrameGate::Proceed;
                if (verdict == ObsDisplayVerdict::Mismatch) return ObsFrameGate::End;
            }
            return Failed() || TransientExpired(nowMs) ? ObsFrameGate::End : ObsFrameGate::Wait;
        }

        // Continuous unverifiable topology beyond the grace bound.
        bool TransientExpired(uint64_t nowMs) const
        {
            std::lock_guard guard(lock_);
            return unavailable_ && nowMs >= unavailableSinceMs_ && nowMs - unavailableSinceMs_ >= TransientGraceMs;
        }

        bool Failed() const
        {
            std::lock_guard guard(lock_);
            return failed_;
        }

    private:
        std::vector<ObsDisplayGrantEntry> grants_;
        mutable Probe probe_{};
        mutable std::mutex lock_;
        mutable HMONITOR verified_ = nullptr;
        mutable uint64_t verifiedAtMs_ = 0, observedAtMs_ = 0, unavailableSinceMs_ = 0;
        mutable bool observed_ = false, unavailable_ = false, failed_ = false;
        mutable bool missingMonitor_ = false;
        mutable uint64_t nextRecoveryMs_ = 0;
    };
}
