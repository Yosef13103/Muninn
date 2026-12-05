#pragma once

#include "Engine.h"
#include <d3d11.h>
#include <wrl/client.h>
#include <atomic>
#include <algorithm>
#include <cmath>
#include <cstring>
#include <vector>
extern "C" {
#include <libavutil/hwcontext_d3d11va.h>
}

namespace qc
{
    // Only the existing encoder-input texture is sampled. Two thumbnail-sized
    // textures, one CPU mailbox, no full-sized staging, encoder or replay refs.
    // All GPU work stays on the capture thread; a busy mailbox drops the sample.
    class RecordingPreviewTap
    {
    public:
        enum Status { Busy = -1, Ended = 0, Waiting = 1, Live = 2, Unsupported = 3 };
        static constexpr int Edge = 320;
        static constexpr int Capacity = Edge * Edge * 4;
        static constexpr uint64_t GraceMs = 5000, IntervalMs = 100, FreshMs = 1500;
        struct Identity
        {
            int generation;
            int64_t source;
            int revision;
            bool operator==(const Identity&) const = default;
        };

        ~RecordingPreviewTap() { ClearLocked(); } // Shared has no remaining readers/workers

        static std::pair<int, int> Dimensions(int w, int h)
        {
            if (w <= 0 || h <= 0) return {};
            const double scale = std::min(1., static_cast<double>(Edge) / std::max(w, h));
            return { std::max(1, static_cast<int>(std::lround(w * scale))),
                     std::max(1, static_cast<int>(std::lround(h * scale))) };
        }

        // Never change an existing lease to a different source. A fresh explicit
        // open is required after invalidation; reading cannot create a lease.
        int Open(int64_t token, Identity source, uint64_t now = GetTickCount64())
        {
            if (token <= 0 || source.source <= 0) return Ended;
            std::unique_lock guard(lock_, std::try_to_lock);
            if (!guard) return Busy;
            ExpireLocked(now);
            if (token_ && (token_ != token || identity_ != source)) return Ended;
            if (!token_)
            {
                if (token <= lastToken_) return Ended;
                token_ = lastToken_ = token; identity_ = source; leaseEpoch_ = epoch_.load();
                retained_ = true;
            }
            if (failed_) return Unsupported;
            deadline_ = now + GraceMs;
            sampling_ = true;
            return Waiting;
        }

        int Dismiss(int64_t token, uint64_t now = GetTickCount64())
        {
            if (!token) return Ended;
            dismissAt_ = now;
            dismissRequest_ = token;
            std::unique_lock guard(lock_, std::try_to_lock);
            if (!guard) return Busy;
            ExpireLocked(now);
            return token_ == token ? Waiting : Ended;
        }

        int Read(int64_t token, uint8_t* destination, int capacity, int* info, uint64_t now = GetTickCount64())
        {
            std::unique_lock guard(lock_, std::try_to_lock);
            if (!guard) return Busy;
            ExpireLocked(now);
            if (!token || token_ != token || !sampling_) return failed_ && token_ == token ? Unsupported : Ended;
            deadline_ = now + GraceMs; // A dead or closed UI cannot retain the tap.
            if (failed_) return Unsupported;
            if (!validPixels_ || pixels_.empty() || now - published_ > FreshMs) return Waiting;
            if (!destination || !info || capacity < static_cast<int>(pixels_.size())) return Waiting;
            std::memcpy(destination, pixels_.data(), pixels_.size());
            if (leaseEpoch_ != epoch_.load())
            {
                std::memset(destination,0,pixels_.size());
                ClearLocked();
                return Ended;
            }
            info[0] = width_; info[1] = height_; info[2] = sourceWidth_; info[3] = sourceHeight_;
            return Live;
        }

        void Release(int64_t token)
        {
            if (!token) return;
            releaseRequest_ = token;
            std::unique_lock guard(lock_, std::try_to_lock);
            if (guard) ExpireLocked(GetTickCount64());
        }

        void Revoke()
        {
            // Privacy/source revocation must not wait on a driver call. Readers
            // immediately lose the epoch; cleanup is deferred only if in flight.
            ++epoch_;
            sampling_ = false;
            std::unique_lock guard(lock_, std::try_to_lock);
            if (guard) ExpireLocked(GetTickCount64());
        }

        void Expire(uint64_t now = GetTickCount64())
        {
            if (!sampling_ && !retained_) return;
            std::unique_lock guard(lock_, std::try_to_lock);
            if (guard) ExpireLocked(now);
        }

        bool IsSampling() const noexcept { return sampling_.load(); }

        void Sample(AVFrame* frame, Identity source) noexcept
        {
            if (!sampling_) return; // idle path: no allocation, clock or GPU command
            const uint64_t now = GetTickCount64();
            std::unique_lock guard(lock_, std::try_to_lock);
            if (!guard) return;
            ExpireLocked(now);
            if (!sampling_ || identity_ != source || failed_) return;
            try
            {
                if (now < nextSample_) return;
                nextSample_ = now + IntervalMs;
                if (!frame || frame->format != AV_PIX_FMT_D3D11 || !frame->hw_frames_ctx || !frame->data[0])
                { FailLocked(); return; }
                auto* frames = reinterpret_cast<AVHWFramesContext*>(frame->hw_frames_ctx->data);
                auto* hardware = reinterpret_cast<AVHWDeviceContext*>(frames->device_ref->data);
                auto* device = static_cast<AVD3D11VADeviceContext*>(hardware->hwctx);
                auto* texture = reinterpret_cast<ID3D11Texture2D*>(frame->data[0]);
                D3D11_TEXTURE2D_DESC desc{};
                texture->GetDesc(&desc);
                const auto slice = static_cast<UINT>(reinterpret_cast<uintptr_t>(frame->data[1]));
                if (desc.SampleDesc.Count != 1 || desc.MipLevels != 1 || slice >= desc.ArraySize ||
                    (desc.Format != DXGI_FORMAT_B8G8R8A8_UNORM && desc.Format != DXGI_FORMAT_NV12) ||
                    frame->width <= 0 || frame->height <= 0 ||
                    static_cast<UINT>(frame->width) > desc.Width || static_cast<UINT>(frame->height) > desc.Height)
                { FailLocked(); return; }

                // No full-size texture is retained by this service.
                if (device_ && (device_ != device || sourceWidth_ != frame->width || sourceHeight_ != frame->height ||
                    inputWidth_ != desc.Width || inputHeight_ != desc.Height || format_ != desc.Format))
                { ClearLocked(); return; } // changed output; explicit reopen
                DeviceGuard deviceGuard(device);
                if (!device_ && !Initialize(frames->device_ref, device, desc, frame->width, frame->height))
                { FailLocked(); return; }
                auto* context = device_->device_context;
                if (pending_)
                {
                    D3D11_MAPPED_SUBRESOURCE mapped{};
                    HRESULT hr = context->Map(staging_.Get(), 0, D3D11_MAP_READ, D3D11_MAP_FLAG_DO_NOT_WAIT, &mapped);
                    if (hr == DXGI_ERROR_WAS_STILL_DRAWING) return; // never wait for GPU
                    if (FAILED(hr)) { FailLocked(); return; }
                    const size_t row = static_cast<size_t>(width_) * 4;
                    // Allocate before Map (Initialize) so the mapped resource is
                    // always unmapped, even under memory pressure.
                    if (mapped.RowPitch < row || !mapped.pData) { context->Unmap(staging_.Get(), 0); FailLocked(); return; }
                    for (int y = 0; y < height_; ++y)
                        std::memcpy(pixels_.data() + y * row, static_cast<const uint8_t*>(mapped.pData) + y * mapped.RowPitch, row);
                    context->Unmap(staging_.Get(), 0);
                    published_ = pendingAt_;
                    validPixels_ = true;
                    pending_ = false;
                }
                if (leaseEpoch_ != epoch_.load()) { ClearLocked(); return; }
                if (dismissRequest_ == token_ || releaseRequest_ == token_) { ExpireLocked(now); return; }
                D3D11_VIDEO_PROCESSOR_INPUT_VIEW_DESC inputDesc{};
                inputDesc.ViewDimension = D3D11_VPIV_DIMENSION_TEXTURE2D;
                inputDesc.Texture2D.ArraySlice = slice;
                Microsoft::WRL::ComPtr<ID3D11VideoProcessorInputView> input;
                if (FAILED(video_->CreateVideoProcessorInputView(texture, enumerator_.Get(), &inputDesc, &input)))
                { FailLocked(); return; }
                D3D11_VIDEO_PROCESSOR_STREAM stream{};
                stream.Enable = TRUE; stream.pInputSurface = input.Get();
                if (FAILED(videoContext_->VideoProcessorBlt(processor_.Get(), output_.Get(), 0, 1, &stream)))
                { FailLocked(); return; }
                context->CopyResource(staging_.Get(), thumbnail_.Get());
                pending_ = true;
                pendingAt_ = now;
                ExpireLocked(GetTickCount64());
            }
            catch (...) { FailLocked(); }
        }

        static bool TestLifecycle()
        {
            RecordingPreviewTap tap;
            Identity a{0,1,0}, b{0,2,0};
            int info[4]{};
            uint8_t bytes[4]{};
            if (Dimensions(3440,1440) != std::pair{320,134} ||
                Dimensions(1080,1920) != std::pair{180,320} || Dimensions(40,20) != std::pair{40,20}) return false;
            if (tap.IsSampling() || tap.Read(7, bytes, 4, info, 1) != Ended ||
                tap.Open(7,a,10) != Waiting || !tap.IsSampling()) return false;
            if (tap.Open(7,b,11) != Ended || tap.Open(8,a,11) != Ended) return false;
            if (tap.Dismiss(7,20) != Waiting || tap.IsSampling() || tap.Read(7,bytes,4,info,21) != Ended ||
                tap.Open(7,a,5019) != Waiting || !tap.IsSampling()) return false;
            tap.Expire(10019);
            if (tap.Read(7,bytes,4,info,10020) != Ended || tap.token_ || tap.retained_ || tap.sampling_) return false;
            if (tap.Open(7,a,10021) != Ended || tap.Open(8,b,10021) != Waiting) return false;
            // Stale release does not disturb a new lease (fake monotonic clock).
            tap.releaseRequest_ = 7;
            if (tap.Read(8,bytes,4,info,10022) != Waiting) return false;
            tap.Revoke();
            return tap.Read(8,bytes,4,info,10023) == Ended && !tap.retained_ && !tap.IsSampling();
        }

    private:
        struct DeviceGuard
        {
            AVD3D11VADeviceContext* device;
            explicit DeviceGuard(AVD3D11VADeviceContext* d) : device(d) { d->lock(d->lock_ctx); }
            ~DeviceGuard() { device->unlock(device->lock_ctx); }
        };
        bool Initialize(AVBufferRef* deviceRef, AVD3D11VADeviceContext* device, const D3D11_TEXTURE2D_DESC& desc, int w, int h)
        {
            const auto [width,height] = Dimensions(w,h);
            if (!width || !height) return false;
            deviceRef_ = av_buffer_ref(deviceRef);
            if (!deviceRef_) return false;
            device_ = device;
            sourceWidth_ = w; sourceHeight_ = h; width_ = width; height_ = height;
            inputWidth_ = desc.Width; inputHeight_ = desc.Height; format_ = desc.Format;
            if (FAILED(device->device->QueryInterface(IID_PPV_ARGS(&video_))) ||
                FAILED(device->device_context->QueryInterface(IID_PPV_ARGS(&videoContext_)))) return false;
            D3D11_VIDEO_PROCESSOR_CONTENT_DESC content{};
            content.InputFrameFormat = D3D11_VIDEO_FRAME_FORMAT_PROGRESSIVE;
            content.InputWidth = desc.Width; content.InputHeight = desc.Height;
            content.OutputWidth = width; content.OutputHeight = height;
            content.Usage = D3D11_VIDEO_USAGE_PLAYBACK_NORMAL;
            if (FAILED(video_->CreateVideoProcessorEnumerator(&content, &enumerator_))) return false;
            UINT in = 0, out = 0;
            if (FAILED(enumerator_->CheckVideoProcessorFormat(desc.Format, &in)) || !(in & D3D11_VIDEO_PROCESSOR_FORMAT_SUPPORT_INPUT) ||
                FAILED(enumerator_->CheckVideoProcessorFormat(DXGI_FORMAT_B8G8R8A8_UNORM, &out)) || !(out & D3D11_VIDEO_PROCESSOR_FORMAT_SUPPORT_OUTPUT) ||
                FAILED(video_->CreateVideoProcessor(enumerator_.Get(), 0, &processor_))) return false;
            D3D11_TEXTURE2D_DESC outputDesc{};
            outputDesc.Width = width; outputDesc.Height = height; outputDesc.MipLevels = outputDesc.ArraySize = 1;
            outputDesc.Format = DXGI_FORMAT_B8G8R8A8_UNORM; outputDesc.SampleDesc.Count = 1;
            outputDesc.Usage = D3D11_USAGE_DEFAULT; outputDesc.BindFlags = D3D11_BIND_RENDER_TARGET;
            if (FAILED(device->device->CreateTexture2D(&outputDesc, nullptr, &thumbnail_))) return false;
            outputDesc.Usage = D3D11_USAGE_STAGING; outputDesc.BindFlags = 0; outputDesc.CPUAccessFlags = D3D11_CPU_ACCESS_READ;
            if (FAILED(device->device->CreateTexture2D(&outputDesc, nullptr, &staging_))) return false;
            D3D11_VIDEO_PROCESSOR_OUTPUT_VIEW_DESC view{};
            view.ViewDimension = D3D11_VPOV_DIMENSION_TEXTURE2D;
            if (FAILED(video_->CreateVideoProcessorOutputView(thumbnail_.Get(), enumerator_.Get(), &view, &output_))) return false;
            RECT src{0,0,w,h}, dst{0,0,width,height};
            videoContext_->VideoProcessorSetStreamSourceRect(processor_.Get(),0,TRUE,&src);
            videoContext_->VideoProcessorSetStreamDestRect(processor_.Get(),0,TRUE,&dst);
            videoContext_->VideoProcessorSetOutputTargetRect(processor_.Get(),TRUE,&dst);
            videoContext_->VideoProcessorSetStreamFrameFormat(processor_.Get(),0,D3D11_VIDEO_FRAME_FORMAT_PROGRESSIVE);
            videoContext_->VideoProcessorSetStreamAutoProcessingMode(processor_.Get(),0,FALSE);
            D3D11_VIDEO_PROCESSOR_COLOR_SPACE inputColor{}, outputColor{};
            inputColor.Nominal_Range = desc.Format == DXGI_FORMAT_NV12 ? 1 : 2;
            inputColor.YCbCr_Matrix = 1; // BT.709, matching the existing encoded path
            outputColor.Nominal_Range = 2;
            videoContext_->VideoProcessorSetStreamColorSpace(processor_.Get(),0,&inputColor);
            videoContext_->VideoProcessorSetOutputColorSpace(processor_.Get(),&outputColor);
            pixels_.resize(static_cast<size_t>(width) * height * 4);
            validPixels_ = false;
            retained_ = true;
            return true;
        }
        void ExpireLocked(uint64_t now)
        {
            const auto release = releaseRequest_.exchange(0);
            const auto dismiss = dismissRequest_.exchange(0);
            if (!token_) return;
            if (leaseEpoch_ != epoch_.load() || release == token_) { ClearLocked(); return; }
            if (dismiss == token_)
            {
                sampling_ = false; pending_ = validPixels_ = false;
                std::fill(pixels_.begin(),pixels_.end(),0);
                deadline_ = dismissAt_.load() + GraceMs;
            }
            if (now >= deadline_) ClearLocked();
        }
        void FreeLocked()
        {
            output_.Reset(); thumbnail_.Reset(); staging_.Reset(); processor_.Reset(); enumerator_.Reset();
            videoContext_.Reset(); video_.Reset(); av_buffer_unref(&deviceRef_); device_ = nullptr;
            std::vector<uint8_t>().swap(pixels_); retained_ = false;
            pending_ = validPixels_ = false; published_ = nextSample_ = 0;
        }
        void FailLocked() { FreeLocked(); failed_ = true; sampling_ = false; retained_ = true; }
        void ClearLocked()
        {
            sampling_ = false; FreeLocked(); token_ = 0; deadline_ = 0; failed_ = false;
        }
        std::mutex lock_;
        std::atomic<bool> sampling_{false}, retained_{false};
        int64_t token_ = 0, lastToken_ = 0;
        std::atomic<uint64_t> epoch_{0}, dismissAt_{0};
        std::atomic<int64_t> releaseRequest_{0}, dismissRequest_{0};
        uint64_t leaseEpoch_ = 0;
        Identity identity_{};
        uint64_t deadline_ = 0, nextSample_ = 0, pendingAt_ = 0, published_ = 0;
        bool pending_ = false, validPixels_ = false, failed_ = false;
        int width_ = 0, height_ = 0, sourceWidth_ = 0, sourceHeight_ = 0;
        UINT inputWidth_ = 0, inputHeight_ = 0;
        DXGI_FORMAT format_ = DXGI_FORMAT_UNKNOWN;
        AVBufferRef* deviceRef_ = nullptr;
        AVD3D11VADeviceContext* device_ = nullptr;
        Microsoft::WRL::ComPtr<ID3D11VideoDevice> video_;
        Microsoft::WRL::ComPtr<ID3D11VideoContext> videoContext_;
        Microsoft::WRL::ComPtr<ID3D11VideoProcessorEnumerator> enumerator_;
        Microsoft::WRL::ComPtr<ID3D11VideoProcessor> processor_;
        Microsoft::WRL::ComPtr<ID3D11VideoProcessorOutputView> output_;
        Microsoft::WRL::ComPtr<ID3D11Texture2D> thumbnail_, staging_;
        std::vector<uint8_t> pixels_;
    };
}
