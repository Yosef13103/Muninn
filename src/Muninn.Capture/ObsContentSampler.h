#pragma once
#include "ObsContentHealth.h"
#include <d3d11.h>
#include <wrl/client.h>
#include <array>

namespace qc
{
    // Diagnostics only, private encoder input before overlays, outside keyed
    // producer mutex. No flush, blocking Map, full-frame readback or pixel export.
    class ObsContentSampler
    {
        static constexpr UINT Tile = 8, Grid = 4, Edge = Tile * Grid;
        struct Slot { Microsoft::WRL::ComPtr<ID3D11Texture2D> texture; int64_t at = -1; };
        std::array<Slot, 3> slots_;
        size_t head_ = 0, count_ = 0;
        int64_t next_ = 0;
        bool initialized_ = false;
        UINT width_ = 0, height_ = 0;
    public:
        ObsContentHealth health;
        bool Due(int64_t now) const { return !health.unavailable && now >= next_; }
        // Caller holds the existing FFmpeg D3D11 device lock. No other lock.
        void Sample(ID3D11Device* device, ID3D11DeviceContext* ctx, ID3D11Texture2D* source,
            UINT subresource, int64_t now)
        {
            if (!Due(now)) return;
            next_ = now + ObsContentHealth::IntervalUs;
            if (!device || !ctx || !source) { health.unavailable = true; return; }
            if (!initialized_)
            {
                D3D11_TEXTURE2D_DESC desc{};
                source->GetDesc(&desc);
                if (desc.Width < Tile || desc.Height < Tile || desc.SampleDesc.Count != 1 ||
                    desc.MipLevels != 1 || subresource >= desc.ArraySize ||
                    (desc.Format != DXGI_FORMAT_B8G8R8A8_UNORM && desc.Format != DXGI_FORMAT_B8G8R8A8_TYPELESS &&
                     desc.Format != DXGI_FORMAT_R8G8B8A8_UNORM && desc.Format != DXGI_FORMAT_R8G8B8A8_TYPELESS))
                { health.unavailable = true; return; }
                width_ = desc.Width; height_ = desc.Height;
                D3D11_TEXTURE2D_DESC staging{};
                staging.Width = staging.Height = Edge;
                staging.MipLevels = staging.ArraySize = staging.SampleDesc.Count = 1;
                staging.Format = desc.Format; staging.Usage = D3D11_USAGE_STAGING;
                staging.CPUAccessFlags = D3D11_CPU_ACCESS_READ;
                for (auto& slot : slots_)
                    if (FAILED(device->CreateTexture2D(&staging, nullptr, &slot.texture)))
                    { health.unavailable = true; return; }
                initialized_ = true;
            }
            if (count_)
            {
                auto& oldest = slots_[head_];
                D3D11_MAPPED_SUBRESOURCE map{};
                HRESULT hr = ctx->Map(oldest.texture.Get(), 0, D3D11_MAP_READ, D3D11_MAP_FLAG_DO_NOT_WAIT, &map);
                if (hr == DXGI_ERROR_WAS_STILL_DRAWING) ++health.misses;
                else if (FAILED(hr)) { health.unavailable = true; return; }
                else
                {
                    uint64_t hash = 14695981039346656037ULL;
                    for (UINT y = 0; y < Edge; ++y)
                    {
                        auto* row = static_cast<const uint8_t*>(map.pData) + static_cast<size_t>(y) * map.RowPitch;
                        for (UINT x = 0; x < Edge; ++x)
                            for (UINT c = 0; c < 3; ++c)
                            { hash ^= row[x * 4 + c] >> 2; hash *= 1099511628211ULL; }
                    }
                    ctx->Unmap(oldest.texture.Get(), 0);
                    health.Sample(oldest.at, hash);
                    oldest.at = -1;
                    head_ = (head_ + 1) % slots_.size(); --count_;
                }
            }
            if (count_ == slots_.size()) { ++health.misses; return; }
            auto& slot = slots_[(head_ + count_) % slots_.size()];
            static constexpr UINT fractions[] = { 1, 10, 21, 31 };
            for (UINT y = 0; y < Grid; ++y)
                for (UINT x = 0; x < Grid; ++x)
                {
                    const UINT sx = static_cast<UINT>(static_cast<uint64_t>(width_ - Tile) * fractions[x] / 32);
                    const UINT sy = static_cast<UINT>(static_cast<uint64_t>(height_ - Tile) * fractions[y] / 32);
                    const D3D11_BOX box{sx, sy, 0, sx + Tile, sy + Tile, 1};
                    ctx->CopySubresourceRegion(slot.texture.Get(), 0, x * Tile, y * Tile, 0, source, subresource, &box);
                }
            slot.at = now; ++count_;
        }
    };
}
