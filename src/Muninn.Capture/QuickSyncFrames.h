#pragma once

extern "C" {
#include <libavutil/hwcontext.h>
#include <libswscale/swscale.h>
}

namespace qc
{
    // The bundled QSV encoders accept NV12, not AV_PIX_FMT_D3D11. Read back
    // after scaling and composition, keeping the original GPU frame for preview.
    class QuickSyncFrames
    {
        AVFrame* downloaded = nullptr;
        AVFrame* nv12 = nullptr;
        SwsContext* converter = nullptr;
        AVPixelFormat source = AV_PIX_FMT_NONE;
    public:
        QuickSyncFrames() = default;
        QuickSyncFrames(const QuickSyncFrames&) = delete;
        QuickSyncFrames& operator=(const QuickSyncFrames&) = delete;
        ~QuickSyncFrames() { Close(); }
        void Close()
        {
            av_frame_free(&downloaded);
            av_frame_free(&nv12);
            sws_freeContext(converter);
            converter = nullptr;
            source = AV_PIX_FMT_NONE;
        }

        bool Open(AVPixelFormat format, int width, int height)
        {
            Close();
            if ((format != AV_PIX_FMT_BGRA && format != AV_PIX_FMT_NV12) ||
                width <= 0 || height <= 0 || (width & 1) || (height & 1)) return false;
            source = format;
            downloaded = av_frame_alloc();
            if (!downloaded) return false;
            downloaded->format = format;
            downloaded->width = width;
            downloaded->height = height;
            if (av_frame_get_buffer(downloaded, 32) < 0) return false;
            if (format == AV_PIX_FMT_NV12) return true;
            nv12 = av_frame_alloc();
            if (!nv12) return false;
            nv12->format = AV_PIX_FMT_NV12;
            nv12->width = width;
            nv12->height = height;
            if (av_frame_get_buffer(nv12, 32) < 0) return false;
            converter = sws_getContext(width, height, format, width, height, AV_PIX_FMT_NV12,
                SWS_BILINEAR, nullptr, nullptr, nullptr);
            const int* bt709 = sws_getCoefficients(SWS_CS_ITU709);
            return converter && sws_setColorspaceDetails(converter, bt709, 1, bt709, 0, 0, 1 << 16, 1 << 16) >= 0;
        }

        AVFrame* Prepare(const AVFrame* frame)
        {
            if (!downloaded || frame->width != downloaded->width || frame->height != downloaded->height ||
                frame->format != AV_PIX_FMT_D3D11 || !frame->hw_frames_ctx) return nullptr;
            auto* context = reinterpret_cast<const AVHWFramesContext*>(frame->hw_frames_ctx->data);
            if (context->sw_format != source || av_frame_make_writable(downloaded) < 0 ||
                av_hwframe_transfer_data(downloaded, frame, 0) < 0) return nullptr;
            AVFrame* result = downloaded;
            if (source == AV_PIX_FMT_BGRA)
            {
                if (av_frame_make_writable(nv12) < 0 ||
                    sws_scale(converter, downloaded->data, downloaded->linesize, 0, frame->height,
                        nv12->data, nv12->linesize) != frame->height) return nullptr;
                result = nv12;
            }
            result->pts = frame->pts;
            result->pict_type = frame->pict_type;
            result->color_range = AVCOL_RANGE_MPEG;
            result->colorspace = AVCOL_SPC_BT709;
            return result;
        }
    };
}
