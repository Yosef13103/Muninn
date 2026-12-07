#define WIN32_LEAN_AND_MEAN
#define NOMINMAX
#include "../../src/QuickClip.Capture/ObsContentSampler.h"
#include <cassert>
#include <iostream>
#include <array>

static void Policy()
{
    using H = qc::ObsContentHealth;
    H h;
    assert(h.Assess(0) == H::State::Waiting);
    h.Copy(0, 0); h.Sample(0, 7);
    for (int i = 1; i <= 12; ++i) {
        h.Copy(i * H::IntervalUs, i == 1 ? 2 : 0);
        h.Sample(i * H::IntervalUs, 7);
    }
    assert(h.Assess(H::SuspectUs) == H::State::SuspectStatic);
    assert(h.copies == 13 && h.missingSlots == 2 && h.samples == 13 && h.changes == 0);
    assert(h.Assess(H::SuspectUs + H::MaxGapUs + 1) == H::State::Waiting);
    assert(h.Assess(2 * H::SuspectUs) == H::State::DeliveryStall);
    h.Copy(3'250'000, 0); h.Sample(3'250'000, 8);
    assert(h.Assess(3'250'000) == H::State::Sampling && h.changes == 1);
    h.Copy(4'250'000, 0); h.Sample(4'250'000, 8);
    assert(h.sameSinceUs == 4'250'000);
    h.Sample(4'000'000, 9);
    assert(h.samples == 15 && h.changes == 1);
    h.unavailable = true;
    assert(h.Assess(4'250'000) == H::State::Unavailable);
    assert(h.Format(4'250'000).find("fingerprint") == std::string::npos);
    assert(h.Assess(7'250'000) == H::State::DeliveryStall);
    std::cout << "OBS content health policy PASS\n";
}

static void Gpu()
{
    using Microsoft::WRL::ComPtr;
    using H = qc::ObsContentHealth;
    ComPtr<ID3D11Device> dev;
    ComPtr<ID3D11DeviceContext> ctx;
    assert(SUCCEEDED(D3D11CreateDevice(nullptr, D3D_DRIVER_TYPE_HARDWARE, nullptr,
        0, nullptr, 0, D3D11_SDK_VERSION, &dev, nullptr, &ctx)));
    D3D11_TEXTURE2D_DESC desc{};
    desc.Width = desc.Height = 64; desc.MipLevels = 1; desc.ArraySize = 2;
    desc.Format = DXGI_FORMAT_B8G8R8A8_UNORM; desc.SampleDesc.Count = 1;
    desc.Usage = D3D11_USAGE_DEFAULT;
    ComPtr<ID3D11Texture2D> tex;
    assert(SUCCEEDED(dev->CreateTexture2D(&desc, nullptr, &tex)));
    std::array<uint32_t,64*64> pixels{};
    qc::ObsContentSampler sampler;
    // Only generated pixels, no window, encoder, capture or user data.
    for (int i = 0; i < 20; ++i)
    {
        pixels.fill(i < 16 ? 0xff203040 : 0xffa09080);
        ctx->UpdateSubresource(tex.Get(), 1, nullptr, pixels.data(), 64 * 4, 0);
        const auto now = i * H::IntervalUs;
        sampler.health.Copy(now, 0);
        sampler.Sample(dev.Get(), ctx.Get(), tex.Get(), 1, now);
        // Flush is only in the synthetic test harness, never the sampler.
        ctx->Flush(); Sleep(40);
        if (i == 15) {
            assert(sampler.health.Assess(now) == H::State::SuspectStatic);
            assert(sampler.health.changes == 0);
        }
    }
    assert(!sampler.health.unavailable && sampler.health.samples >= 16);
    assert(sampler.health.changes == 1);
    assert(sampler.health.Assess(19 * H::IntervalUs) == H::State::Sampling);
    std::cout << sampler.health.Format(19 * H::IntervalUs) << "\n";
    std::cout << "OBS content health GPU synthetic texture PASS\n";
}
int main() { Policy(); Gpu(); }
