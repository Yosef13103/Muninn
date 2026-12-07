#pragma once

#include "QcGameWindow.h"
#include "ObsDisplayAuthority.h"
#include <d3d11_1.h>
#include <dxgi1_2.h>
#include <wrl/client.h>
#include <atomic>
#include <cstddef>
#include <string>
#include <vector>

namespace qc
{
    // Handles are already transferred into this process by the trusted broker.
    // Process stamps are unsigned Windows creation FILETIME values.
    struct ObsNtGrantV1
    {
        DWORD producerPid;
        uint64_t producerCreated;
        QcGameWindow window;
        LUID adapter;
        UINT width, height;
    };

    static_assert(sizeof(ObsNtGrantV1) == 64 && offsetof(ObsNtGrantV1, producerCreated) == 8 &&
        offsetof(ObsNtGrantV1, window) == 16 && offsetof(ObsNtGrantV1, adapter) == 48 &&
        offsetof(ObsNtGrantV1, width) == 56);

    class ObsTransportLease final
    {
        struct Handle
        {
            HANDLE value = nullptr;
            ~Handle() { if (value) CloseHandle(value); }
            Handle() = default;
            Handle(const Handle&) = delete;
            Handle& operator=(const Handle&) = delete;

            bool Duplicate(HANDLE input, DWORD access, DWORD options = 0) noexcept
            {
                return input && input != INVALID_HANDLE_VALUE &&
                    DuplicateHandle(GetCurrentProcess(), input, GetCurrentProcess(), &value,
                        access, FALSE, options);
            }
        };

        static bool RetainProcess(Handle& handle, HANDLE input, DWORD pid, uint64_t stamp) noexcept
        {
            FILETIME created{}, exited{}, kernel{}, user{};
            return pid > 4 && stamp &&
                handle.Duplicate(input, PROCESS_QUERY_LIMITED_INFORMATION | SYNCHRONIZE) &&
                GetProcessId(handle.value) == pid &&
                GetProcessTimes(handle.value, &created, &exited, &kernel, &user) &&
                ((static_cast<uint64_t>(created.dwHighDateTime) << 32) | created.dwLowDateTime) == stamp &&
                WaitForSingleObject(handle.value, 0) == WAIT_TIMEOUT;
        }

        static bool Fresh(uint64_t captured, uint64_t now) noexcept
        {
            return captured && captured <= now && now - captured <= 2000;
        }

    public:
        ObsTransportLease(HANDLE producer, HANDLE source, HANDLE resource, HANDLE revoked,
            const ObsNtGrantV1& grant, const wchar_t* device, const wchar_t* identity, uint64_t captured,
            const wchar_t* const* displays = nullptr, int displayCount = 0)
            : window(grant.window), adapter(grant.adapter), width(grant.width), height(grant.height),
              displayDevice(device), displayIdentity(identity), captured_(captured)
        {
            if (!SetDisplayGrants(displays, displayCount) || window.started <= 0 ||
                !RetainProcess(producer_, producer, grant.producerPid, grant.producerCreated) ||
                !RetainProcess(source_, source, window.process, static_cast<uint64_t>(window.started)) ||
                !revoked_.Duplicate(revoked, SYNCHRONIZE) ||
                !resource_.Duplicate(resource, 0, DUPLICATE_SAME_ACCESS)) return;
            ended_ = false;
        }

        // OBS exports a DXGI shared resource value, not a closeable NT handle.
        ObsTransportLease(HANDLE producer, HANDLE source, HANDLE revoked, const ObsNtGrantV1& grant,
            uint32_t sharedTexture, const wchar_t* device, const wchar_t* identity,
            const wchar_t* const* displays, int displayCount)
            : window(grant.window), adapter{}, width(grant.width), height(grant.height),
              displayDevice(device), displayIdentity(identity), sharedTexture_(sharedTexture), captured_(0)
        {
            if (!SetDisplayGrants(displays, displayCount) || window.started <= 0 ||
                !RetainProcess(producer_, producer, grant.producerPid, grant.producerCreated) ||
                !RetainProcess(source_, source, window.process, static_cast<uint64_t>(window.started)) ||
                !revoked_.Duplicate(revoked, SYNCHRONIZE)) return;
            ended_ = false;
        }

        bool Current() const noexcept
        {
            if (ended_) return false;
            DWORD pid = 0;
            if ((!sharedTexture_ && !Fresh(captured_.load(), GetTickCount64())) ||
                WaitForSingleObject(revoked_.value, 0) != WAIT_TIMEOUT ||
                WaitForSingleObject(producer_.value, 0) != WAIT_TIMEOUT ||
                WaitForSingleObject(source_.value, 0) != WAIT_TIMEOUT ||
                !window.thread || GetWindowThreadProcessId(window.handle, &pid) != window.thread ||
                pid != window.process)
                ended_ = true;
            return !ended_;
        }

        // The broker serializes receipts. A refresh cannot revive an expired or revoked lease.
        bool Refresh(uint64_t captured) noexcept
        {
            if (!Current()) return false;
            const auto previous = captured_.load();
            if (captured < previous || !Fresh(captured, GetTickCount64()))
            {
                Revoke();
                return false;
            }
            captured_.store(captured);
            if (!Fresh(previous, GetTickCount64())) Revoke();
            return Current();
        }

        void Revoke() noexcept { ended_ = true; }
        // Latched flag only: set by Revoke or by any failed liveness/display check.
        bool Ended() const noexcept { return ended_; }
        bool Claim() noexcept { return Current() && !claimed_.exchange(true) && Current(); }
        HANDLE Resource() const noexcept { return resource_.value; }
        uint32_t SharedTexture() const noexcept { return sharedTexture_; }

        bool Matches(const QcGameWindow& game, const wchar_t* device, const wchar_t* identity,
            UINT w, UINT h) const noexcept
        {
            return device && identity && game.handle == window.handle && game.thread == window.thread &&
                game.process == window.process && game.started == window.started &&
                _wcsicmp(device, displayDevice.c_str()) == 0 && _wcsicmp(identity, displayIdentity.c_str()) == 0 &&
                w == width && h == height;
        }

        // The window may move among the immutable, explicitly granted
        // physical displays. No display pixels are captured and the producer's
        // resource/adapter and native replay generation do not change.
        //
        // Full physical identity + clone verification (two display
        // enumerations). Admission, WatchLoop watchdog and Save boundaries only;
        // never under videoLock or a keyed-mutex hold. A definite mismatch
        // (non-granted display, different physical monitor, clone) or a failed
        // lifetime check revokes permanently; Unavailable is transient and
        // bounded by DisplayTransientExpired.
        ObsDisplayVerdict VerifyDisplay() const
        {
            if (!Current()) return ObsDisplayVerdict::Mismatch;
            const auto verdict = display_.Verify(window.handle, GetTickCount64());
            if (verdict == ObsDisplayVerdict::Mismatch) ended_ = true;
            return verdict;
        }

        // Admission: a positive, current full verification is required.
        bool DisplayCurrent() const { return VerifyDisplay() == ObsDisplayVerdict::Verified; }

        // Cheap: lifetime + window monitor equals the monitor proven by a full
        // verification at most FreshnessMs ago. No display enumeration.
        bool DisplayCached() const { return Current() && display_.Cached(window.handle, GetTickCount64()); }

        bool DisplayTransientExpired() const { return display_.TransientExpired(GetTickCount64()); }

        // Video worker gate before each keyed-slot attempt; see ObsDisplayAuthority::Gate.
        ObsFrameGate FrameGate(uint64_t& nextSelfVerifyMs) const
        {
            if (!Current()) return ObsFrameGate::End;
            const auto gate = display_.Gate(window.handle, GetTickCount64(), nextSelfVerifyMs);
            if (gate == ObsFrameGate::End) ended_ = true;
            return gate;
        }

        const QcGameWindow window;
        const LUID adapter;
        const UINT width, height;
        const std::wstring displayDevice, displayIdentity;

    private:
        ObsDisplayAuthority<Win32ObsDisplayProbe> display_;
        bool SetDisplayGrants(const wchar_t* const* values, int count)
        {
            std::vector<ObsDisplayGrantEntry> displays;
            if (!values && count == 0)
            {
                displays.push_back({displayDevice, displayIdentity});
                display_.SetGrants(std::move(displays));
                return true;
            }
            if (!values || count < 1 || count > 64) return false;
            bool initial = false;
            for (int i = 0; i < count; ++i)
            {
                const auto device = values[2*i], identity = values[2*i+1];
                if (!device || !*device || !identity || !*identity ||
                    wcsnlen_s(device, 32768) >= 32768 || wcsnlen_s(identity, 32768) >= 32768) return false;
                for (const auto& prior : displays)
                    if (_wcsicmp(prior.device.c_str(), device) == 0 ||
                        _wcsicmp(prior.identity.c_str(), identity) == 0) return false;
                if (_wcsicmp(displayDevice.c_str(), device) == 0 &&
                    _wcsicmp(displayIdentity.c_str(), identity) == 0) initial = true;
                displays.push_back({device, identity});
            }
            if (initial) display_.SetGrants(std::move(displays));
            return initial;
        }
        Handle producer_, source_, resource_, revoked_;
        const uint32_t sharedTexture_ = 0;
        std::atomic<uint64_t> captured_;
        mutable std::atomic<bool> ended_{true};
        std::atomic<bool> claimed_{false};
    };

    inline bool SameObsAdapter(LUID a, LUID b) noexcept
    {
        return a.HighPart == b.HighPart && a.LowPart == b.LowPart;
    }

    inline bool ValidObsNtSize(UINT width, UINT height) noexcept
    {
        return width >= 16 && width <= 8192 && height >= 16 && height <= 4320 &&
            !(width & 7) && !(height & 1);
    }

    inline bool ValidObsTexture(const D3D11_TEXTURE2D_DESC& d, UINT width, UINT height, bool nt) noexcept
    {
        const UINT sharing = D3D11_RESOURCE_MISC_SHARED_KEYEDMUTEX |
            (nt ? D3D11_RESOURCE_MISC_SHARED_NTHANDLE : 0);
        return ValidObsNtSize(width, height) && d.Width == width && d.Height == height &&
            (d.Format == DXGI_FORMAT_B8G8R8A8_UNORM ||
                (!nt && d.Format == DXGI_FORMAT_B8G8R8A8_TYPELESS)) && d.SampleDesc.Count == 1 &&
            d.SampleDesc.Quality == 0 && d.ArraySize == 1 && d.MipLevels == 1 &&
            d.Usage == D3D11_USAGE_DEFAULT && d.CPUAccessFlags == 0 &&
            d.BindFlags == (D3D11_BIND_SHADER_RESOURCE | D3D11_BIND_RENDER_TARGET) &&
            d.MiscFlags == sharing;
    }

    inline bool ValidObsNtTexture(const D3D11_TEXTURE2D_DESC& d, UINT width, UINT height) noexcept
    {
        return ValidObsTexture(d, width, height, true);
    }

    inline bool OpenObsTexture(ID3D11Device* device, const ObsTransportLease& lease,
        Microsoft::WRL::ComPtr<ID3D11Texture2D>& texture,
        Microsoft::WRL::ComPtr<IDXGIKeyedMutex>& keyed) noexcept
    {
        texture.Reset();
        keyed.Reset();
        Microsoft::WRL::ComPtr<IDXGIDevice> dxgi;
        Microsoft::WRL::ComPtr<IDXGIAdapter> adapter;
        Microsoft::WRL::ComPtr<ID3D11Device1> device1;
        Microsoft::WRL::ComPtr<ID3D11Texture2D> opened;
        Microsoft::WRL::ComPtr<IDXGIKeyedMutex> mutex;
        DXGI_ADAPTER_DESC desc{};
        if (!device || !lease.Current()) return false;
        const auto sharedTexture = lease.SharedTexture();
        if (sharedTexture)
        {
            if (FAILED(device->OpenSharedResource(
                reinterpret_cast<HANDLE>(static_cast<uintptr_t>(sharedTexture)), IID_PPV_ARGS(&opened)))) return false;
        }
        else if (FAILED(device->QueryInterface(IID_PPV_ARGS(&dxgi))) ||
            FAILED(dxgi->GetAdapter(&adapter)) || FAILED(adapter->GetDesc(&desc)) ||
            !SameObsAdapter(desc.AdapterLuid, lease.adapter) ||
            FAILED(device->QueryInterface(IID_PPV_ARGS(&device1))) ||
            FAILED(device1->OpenSharedResource1(lease.Resource(), IID_PPV_ARGS(&opened)))) return false;
        if (FAILED(opened.As(&mutex))) return false;
        D3D11_TEXTURE2D_DESC shape{};
        opened->GetDesc(&shape);
        if (!ValidObsTexture(shape, lease.width, lease.height, !sharedTexture) || !lease.Current()) return false;
        texture = opened;
        keyed = mutex;
        return true;
    }
}
