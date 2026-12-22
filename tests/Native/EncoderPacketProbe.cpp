// Standalone Windows encoder check. Use the capture build's FFmpeg include/lib
// paths and avcodec.lib avutil.lib ole32.lib. Pass one encoder name per process.
// Only generated frames enter the encoder. No display, audio or file inputs.
#include "../../src/Muninn.Capture/Common.h"
#include <objbase.h>
#include <cstdio>
#include <vector>
#include <cstdlib>

namespace
{
    void Check(int rc, const char* stage)
    {
        if (rc >= 0) return;
        char error[AV_ERROR_MAX_STRING_SIZE]{};
        av_strerror(rc, error, sizeof(error));
        std::printf("%s failed: %s (%d)\n", stage, error, rc);
        std::exit(1);
    }

    int Run(const std::string& name, int count)
    {
        const AVCodec* codec = avcodec_find_encoder_by_name(name.c_str());
        if (!codec || codec->type != AVMEDIA_TYPE_VIDEO) return 2;
        auto* enc = avcodec_alloc_context3(codec);
        if (!enc) return 1;
        const bool planar = name.starts_with("lib");
        enc->width = 1600;
        enc->height = 1024;
        enc->time_base = {1, 60};
        enc->framerate = {60, 1};
        enc->gop_size = 60;
        enc->max_b_frames = 0;
        enc->bit_rate = 12'000'000;
        // SVT-AV1 is an export-only option. Match Export.cs's uncapped VBR.
        if (name != "libsvtav1")
        {
            enc->rc_max_rate = 18'000'000;
            enc->rc_buffer_size = 24'000'000;
        }
        enc->flags |= AV_CODEC_FLAG_GLOBAL_HEADER;
        enc->pix_fmt = planar ? AV_PIX_FMT_YUV420P : AV_PIX_FMT_NV12;
        AVDictionary* options = nullptr;
        if (name.ends_with("_mf"))
        {
            av_dict_set(&options, "hw_encoding", "1", 0);
            av_dict_set(&options, "rate_control", "pc_vbr", 0);
        }
        if (name.ends_with("_nvenc"))
        {
            av_dict_set(&options, "preset", "p4", 0);
            av_dict_set(&options, "tune", "hq", 0);
            av_dict_set(&options, "rc", "vbr", 0);
        }
        if (name.ends_with("_qsv")) av_dict_set(&options, "preset", "medium", 0);
        if (name.ends_with("_amf"))
        {
            av_dict_set(&options, "usage", "transcoding", 0);
            av_dict_set(&options, "quality", "balanced", 0);
            av_dict_set(&options, "rc", "vbr_peak", 0);
        }
        if (name == "libsvtav1") av_dict_set(&options, "preset", "10", 0);
        if (name == "libvpx-vp9") av_dict_set(&options, "deadline", "realtime", 0);
        Check(avcodec_open2(enc, codec, &options), "encode open");
        av_dict_free(&options);
        auto* frame = av_frame_alloc();
        auto* packet = av_packet_alloc();
        if (!frame || !packet) return 1;
        frame->width = enc->width;
        frame->height = enc->height;
        frame->format = enc->pix_fmt;
        Check(av_frame_get_buffer(frame, 32), "frame");
        std::vector<AVPacket*> packets;
        size_t before = 0, after = 0, payload = 0;
        int compacted = 0;
        for (int i = 0; i <= count; ++i)
        {
            Check(av_frame_make_writable(frame), "writable");
            frame->pts = i;
            // Alternate static grey and moving bright bars on a dark background.
            std::memset(frame->data[0], 32, frame->linesize[0] * frame->height);
            if (i % 60 >= 30)
                for (int y = 0; y < frame->height; ++y)
                    std::memset(frame->data[0] + y * frame->linesize[0] + (i % 30) * 48, 220, 96);
            for (int p = 1; p <= (planar ? 2 : 1); ++p)
                std::memset(frame->data[p], 128, frame->linesize[p] * frame->height / 2);
            Check(avcodec_send_frame(enc, i == count ? nullptr : frame), "send");
            for (;;)
            {
                int rc = avcodec_receive_packet(enc, packet);
                if (rc == AVERROR_EOF || rc == AVERROR(EAGAIN)) break;
                Check(rc, "receive");
                if (!packet->buf) return 3;
                const size_t capacity = packet->buf->size;
                auto* observer = av_packet_clone(packet);
                auto* stored = qc::MoveEncodedPacket(packet);
                if (!stored || !observer || !stored->buf || stored->size != observer->size ||
                    std::memcmp(stored->data, observer->data, stored->size) ||
                    stored->pts != observer->pts || stored->dts != observer->dts ||
                    stored->flags != observer->flags) return 4;
                av_packet_free(&observer);
                before += capacity;
                after += stored->buf->size;
                payload += stored->size;
                compacted += capacity > stored->buf->size;
                packets.push_back(stored);
            }
        }
        av_packet_free(&packet);
        auto* params = avcodec_parameters_alloc();
        Check(avcodec_parameters_from_context(params, enc), "parameters");
        avcodec_free_context(&enc);
        av_frame_unref(frame);
        const auto* decoder = avcodec_find_decoder(params->codec_id);
        if (!decoder) return 5;
        auto* dec = avcodec_alloc_context3(decoder);
        Check(avcodec_parameters_to_context(dec, params), "decoder parameters");
        avcodec_parameters_free(&params);
        Check(avcodec_open2(dec, decoder, nullptr), "decode open");
        int decoded = 0;
        packets.push_back(nullptr);
        for (auto*& p : packets)
        {
            Check(avcodec_send_packet(dec, p), "decode send");
            av_packet_free(&p);
            for (;;)
            {
                int rc = avcodec_receive_frame(dec, frame);
                if (rc == AVERROR_EOF || rc == AVERROR(EAGAIN)) break;
                Check(rc, "decode");
                const int x = (decoded % 30) * 48 + 48;
                const int y = 512 * frame->linesize[0];
                if ((frame->data[0][y + x] > 125) != (decoded % 60 >= 30) ||
                    frame->data[0][y + (x + 400) % 1600] > 125) return 6;
                ++decoded;
            }
        }
        av_frame_free(&frame);
        avcodec_free_context(&dec);
        std::printf("%s frames=%d payload=%zu before=%zu after=%zu compacted=%d\n",
            name.c_str(), decoded, payload, before, after, compacted);
        return decoded == count && after <= before ? 0 : 7;
    }
}

int main(int argc, char** argv)
{
    if (argc != 2 && argc != 3) return 2;
    av_log_set_level(AV_LOG_ERROR);
    const auto com = CoInitializeEx(nullptr, COINIT_MULTITHREADED);
    const int result = Run(argv[1], argc == 3 && std::string(argv[2]) == "--minute" ? 3600 : 120);
    if (SUCCEEDED(com)) CoUninitialize();
    return result;
}
