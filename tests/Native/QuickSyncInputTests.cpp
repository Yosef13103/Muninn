// Synthetic GPU frames only. No screen, audio, capture graph or Intel GPU required.
#include "../../src/Muninn.Capture/QuickSyncFrames.h"
#include <cassert>
#include <cstdio>
#include <cstring>

static void check(AVBufferRef* device, AVPixelFormat format)
{
    constexpr int w = 322, h = 180;
    auto* pool = av_hwframe_ctx_alloc(device);
    assert(pool);
    auto* ctx = reinterpret_cast<AVHWFramesContext*>(pool->data);
    ctx->format = AV_PIX_FMT_D3D11;
    ctx->sw_format = format;
    ctx->width = w;
    ctx->height = h;
    assert(av_hwframe_ctx_init(pool) == 0);
    AVFrame* gpu = av_frame_alloc();
    AVFrame* cpu = av_frame_alloc();
    assert(gpu && cpu && av_hwframe_get_buffer(pool, gpu, 0) == 0);
    cpu->format = format;
    cpu->width = w;
    cpu->height = h;
    assert(av_frame_get_buffer(cpu, 32) == 0);
    qc::QuickSyncFrames converter;
    assert(!converter.Open(AV_PIX_FMT_YUV420P, w, h));
    assert(!converter.Open(format, w - 1, h));
    assert(converter.Open(format, w, h));
    assert(!converter.Prepare(cpu));
    AVFrame* held = nullptr;
    for (int i = 0; i < 3; ++i)
    {
        const bool white = i == 1;
        for (int y = 0; y < h; ++y)
        {
            auto* row = cpu->data[0] + y * cpu->linesize[0];
            if (format == AV_PIX_FMT_BGRA) memset(row, white ? 255 : 0, 4 * w);
            else
            {
                memset(row, white ? 235 : 16, w);
                if (y < h / 2) memset(cpu->data[1] + y * cpu->linesize[1], 128, w);
            }
        }
        assert(av_hwframe_transfer_data(gpu, cpu, 0) == 0);
        gpu->pts = i + 100;
        gpu->pict_type = i ? AV_PICTURE_TYPE_NONE : AV_PICTURE_TYPE_I;
        auto* out = converter.Prepare(gpu);
        assert(out && out->format == AV_PIX_FMT_NV12 && !out->hw_frames_ctx);
        assert(out->pts == gpu->pts && out->pict_type == gpu->pict_type);
        assert(out->width == w && out->height == h && gpu->format == AV_PIX_FMT_D3D11);
        assert(out->colorspace == AVCOL_SPC_BT709 && out->color_range == AVCOL_RANGE_MPEG);
        assert(out->data[0][(h - 1) * out->linesize[0] + w - 1] == (white ? 235 : 16));
        assert(out->data[1][0] == 128 && out->data[1][1] == 128);
        if (!i) held = av_frame_clone(out);
        assert(held && held->data[0][0] == 16 && held->pts == 100);
    }
    converter.Close();
    assert(!converter.Prepare(gpu));
    av_frame_free(&held);
    av_frame_free(&gpu);
    av_frame_free(&cpu);
    av_buffer_unref(&pool);
}

int main()
{
    AVBufferRef* device = nullptr;
    if (av_hwdevice_ctx_create(&device, AV_HWDEVICE_TYPE_D3D11VA, nullptr, nullptr, 0) < 0)
    {
        puts("D3D11 unavailable");
        return 77;
    }
    check(device, AV_PIX_FMT_BGRA);
    check(device, AV_PIX_FMT_NV12);
    av_buffer_unref(&device);
    puts("PASS D3D11 BGRA and NV12, aligned strides, limited range, timing and retained frame");
}
