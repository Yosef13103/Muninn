// SPDX-License-Identifier: GPL-3.0-or-later
// The D3D11 copy/resolve operation is adapted from OBS Studio
// plugins/win-capture/graphics-hook/d3d11-capture.cpp (archived 33.0.0 source).
// OBS Studio contributors, GPL-2.0-or-later; see OBS-COPYING and README.md.
// All admission, IPC and synchronization here are separate from stock OBS.
#define MUNINN_PRODUCER_BUILD
#include "Producer.h"
#include <dxgi1_2.h>
#include <wrl/client.h>
#include <memory>
#include <new>
#include <atomic>

using Microsoft::WRL::ComPtr;
namespace muninn::producer
{
    namespace
    {
        struct Handle
        {
            HANDLE value = nullptr;
            ~Handle() { if (value) CloseHandle(value); }
            Handle() = default;
            Handle(const Handle&) = delete;
            Handle& operator=(const Handle&) = delete;
        };
        uint64_t Created(HANDLE process) noexcept
        {
            FILETIME c{}, e{}, k{}, u{};
            return GetProcessTimes(process, &c, &e, &k, &u)
                ? (static_cast<uint64_t>(c.dwHighDateTime) << 32) | c.dwLowDateTime : 0;
        }
        bool Own(HANDLE input, DWORD rights, Handle& output) noexcept
        {
            return input && input != INVALID_HANDLE_VALUE &&
                DuplicateHandle(GetCurrentProcess(), input, GetCurrentProcess(),
                    &output.value, rights, FALSE, 0);
        }
        bool SourceDescriptor(const D3D11_TEXTURE2D_DESC& d) noexcept
        {
            return d.Width >= 16 && d.Width <= 8192 && d.Height >= 16 && d.Height <= 4320 &&
                !(d.Width & 7) && !(d.Height & 1) &&
                (d.Format == DXGI_FORMAT_B8G8R8A8_UNORM ||
                    (d.Format == DXGI_FORMAT_B8G8R8A8_TYPELESS && d.SampleDesc.Count == 1)) &&
                d.MipLevels == 1 && d.ArraySize == 1 && d.Usage == D3D11_USAGE_DEFAULT &&
                d.CPUAccessFlags == 0 && d.MiscFlags == 0 && d.SampleDesc.Count > 0 &&
                (d.BindFlags & D3D11_BIND_RENDER_TARGET) != 0;
        }
        bool AdapterLuid(ID3D11Device* device, LUID& luid) noexcept
        {
            ComPtr<IDXGIDevice> dxgi;
            ComPtr<IDXGIAdapter> adapter;
            DXGI_ADAPTER_DESC desc{};
            if (!device || FAILED(device->QueryInterface(IID_PPV_ARGS(&dxgi))) ||
                FAILED(dxgi->GetAdapter(&adapter)) || FAILED(adapter->GetDesc(&desc))) return false;
            luid = desc.AdapterLuid;
            return true;
        }
    }

    struct Session
    {
        Handle consumer, stop, resource;
        ComPtr<ID3D11Texture2D> source, shared;
        ComPtr<IUnknown> identity;
        ComPtr<ID3D11Device> device;
        ComPtr<ID3D11DeviceContext> context;
        ComPtr<IDXGIKeyedMutex> keyed;
        D3D11_TEXTURE2D_DESC desc{};
        LUID adapter{};
        DWORD thread = GetCurrentThreadId();
        DWORD pid = GetCurrentProcessId();
        uint64_t created = Created(GetCurrentProcess()), epoch = 0, sequence = 0;
        std::atomic<bool> ended{false};

        bool Current() noexcept
        {
            if (ended || GetCurrentThreadId() != thread ||
                WaitForSingleObject(consumer.value, 0) != WAIT_TIMEOUT ||
                WaitForSingleObject(stop.value, 0) != WAIT_TIMEOUT ||
                device->GetDeviceRemovedReason() != S_OK)
            {
                ended = true;
                return false;
            }
            return true;
        }

        Result Revoke() noexcept { ended = true; return Result::Revoked; }
    };

    Session* Start(const Grant& grant, ID3D11Texture2D* source) noexcept
    {
        if (!source || grant.version != 1 || grant.bytes != sizeof(Grant) ||
            !grant.epoch || grant.reserved || !grant.consumerPid ||
            grant.consumerPid == GetCurrentProcessId() || !grant.consumerCreated)
            return nullptr;
        std::unique_ptr<Session> s(new (std::nothrow) Session);
        if (!s || !s->created ||
            !Own(grant.consumer, PROCESS_QUERY_LIMITED_INFORMATION | SYNCHRONIZE, s->consumer) ||
            !Own(grant.stop, SYNCHRONIZE, s->stop) ||
            GetProcessId(s->consumer.value) != grant.consumerPid ||
            Created(s->consumer.value) != grant.consumerCreated ||
            WaitForSingleObject(s->consumer.value, 0) != WAIT_TIMEOUT ||
            WaitForSingleObject(s->stop.value, 0) != WAIT_TIMEOUT) return nullptr;
        s->epoch = grant.epoch;
        s->source = source;
        if (FAILED(s->source.As(&s->identity))) return nullptr;
        source->GetDesc(&s->desc);
        if (!SourceDescriptor(s->desc)) return nullptr;
        source->GetDevice(&s->device);
        if (!AdapterLuid(s->device.Get(), s->adapter)) return nullptr;
        s->device->GetImmediateContext(&s->context);
        if (!s->context) return nullptr;
        auto d = s->desc;
        d.Format = DXGI_FORMAT_B8G8R8A8_UNORM;
        d.SampleDesc = {1, 0};
        d.BindFlags = D3D11_BIND_SHADER_RESOURCE | D3D11_BIND_RENDER_TARGET;
        d.MiscFlags = D3D11_RESOURCE_MISC_SHARED_NTHANDLE | D3D11_RESOURCE_MISC_SHARED_KEYEDMUTEX;
        ComPtr<IDXGIResource1> resource;
        if (FAILED(s->device->CreateTexture2D(&d, nullptr, &s->shared)) ||
            FAILED(s->shared.As(&resource)) || FAILED(s->shared.As(&s->keyed)) ||
            FAILED(resource->CreateSharedHandle(nullptr, DXGI_SHARED_RESOURCE_READ | DXGI_SHARED_RESOURCE_WRITE,
                nullptr, &s->resource.value)) || !s->Current()) return nullptr;
        return s.release();
    }

    Result Publish(Session* s, ID3D11Texture2D* source, Frame& frame) noexcept
    {
        frame = {};
        if (!s || !s->Current()) return Result::Revoked;
        ComPtr<IUnknown> identity;
        if (!source || FAILED(source->QueryInterface(IID_PPV_ARGS(&identity))) ||
            identity.Get() != s->identity.Get()) return s->Revoke();
        if (s->sequence == UINT64_MAX) return s->Revoke();
        const HRESULT acquired = s->keyed->AcquireSync(0, 0);
        if (acquired == WAIT_TIMEOUT) return Result::Busy;
        if (acquired != S_OK) return s->Revoke();
        // OBS d3d11_copy_texture: resolve MSAA, otherwise GPU-to-GPU copy.
        // Source is the retained exact render resource, never the next window
        // selected by title, process enumeration or an untrusted handle.
        if (!s->Current())
        {
            s->keyed->ReleaseSync(0);
            return s->Revoke();
        }
        if (s->desc.SampleDesc.Count > 1)
            s->context->ResolveSubresource(s->shared.Get(), 0, s->source.Get(), 0, s->desc.Format);
        else
            s->context->CopyResource(s->shared.Get(), s->source.Get());
        s->context->Flush();
        if (!s->Current())
        {
            s->keyed->ReleaseSync(0);
            return s->Revoke();
        }
        if (s->keyed->ReleaseSync(1) != S_OK || !s->Current()) return s->Revoke();
        frame.epoch = s->epoch;
        frame.sequence = ++s->sequence;
        frame.capturedAtMs = GetTickCount64();
        frame.producerCreated = s->created;
        frame.producerPid = s->pid;
        frame.resource = reinterpret_cast<uintptr_t>(s->resource.value);
        frame.adapter = s->adapter;
        frame.width = s->desc.Width;
        frame.height = s->desc.Height;
        return Result::Published;
    }

    void Stop(Session* s) noexcept { delete s; }
}

// In-process COM surface adapter for the pinned libobs scene renderer.
// This ABI takes a real ID3D11Texture2D, NEVER a legacy KMT shared handle.
// The caller holds the OBS graphics context and owns the admitted scene.
extern "C" __declspec(dllexport) void* qc_obs_scene_nt_start_v1(
    const muninn::producer::Grant* grant, ID3D11Texture2D* surface) noexcept
{
    return grant ? muninn::producer::Start(*grant, surface) : nullptr;
}
extern "C" __declspec(dllexport) uint32_t qc_obs_scene_nt_publish_v1(
    void* session, ID3D11Texture2D* surface, muninn::producer::Frame* frame) noexcept
{
    if (!frame) return static_cast<uint32_t>(muninn::producer::Result::Revoked);
    return static_cast<uint32_t>(muninn::producer::Publish(
        static_cast<muninn::producer::Session*>(session), surface, *frame));
}
extern "C" __declspec(dllexport) void qc_obs_scene_nt_stop_v1(void* session) noexcept
{
    muninn::producer::Stop(static_cast<muninn::producer::Session*>(session));
}
