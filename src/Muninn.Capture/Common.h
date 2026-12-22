// Shared helpers for the Muninn capture engine.
#pragma once

#define WIN32_LEAN_AND_MEAN
#define NOMINMAX
#include <windows.h>
#include <cstdint>
#include <cstring>
#include <string>

extern "C" {
#include <libavcodec/avcodec.h>
#include <libavfilter/avfilter.h>
#include <libavfilter/buffersink.h>
#include <libavformat/avformat.h>
#include <libavutil/channel_layout.h>
#include <libavutil/hwcontext.h>
#include <libavutil/opt.h>
}

namespace qc
{
    constexpr int SampleRate = 48000;
    constexpr int Channels = 2;

    // The encoder's packet is reusable. Transfer its buffer and side data without cloning them.
    inline AVPacket* MoveEncodedPacket(AVPacket* packet)
    {
        AVPacket* owned = av_packet_alloc();
        if (!owned) return nullptr;
        av_packet_move_ref(owned, packet);

        // Some encoders return a maximum-sized allocation even for tiny frames.
        // Replay, snapshots and the recording queue all share this buffer. Compact
        // it once before publication, keeping packet properties and side data intact.
        if (!owned->buf || !owned->data || owned->size <= 0) return owned;
        const size_t needed = size_t(owned->size) + AV_INPUT_BUFFER_PADDING_SIZE;
        if (owned->buf->size < needed + 16 * 1024 || owned->buf->size < 2 * needed) return owned;

        // Allocation failure must not drop an encoded reference frame.
        if (auto* tight = av_buffer_alloc(needed))
        {
            std::memcpy(tight->data, owned->data, owned->size);
            std::memset(tight->data + owned->size, 0, AV_INPUT_BUFFER_PADDING_SIZE);
            av_buffer_unref(&owned->buf);
            owned->buf = tight;
            owned->data = tight->data;
        }
        return owned;
    }

    /// Microseconds on the performance counter. Every timestamp in the engine uses this clock, which is also
    /// the clock WASAPI reports packet times in, so audio and video line up without drift.
    inline int64_t NowUs()
    {
        static const int64_t freq = [] { LARGE_INTEGER f; QueryPerformanceFrequency(&f); return f.QuadPart; }();
        LARGE_INTEGER c;
        QueryPerformanceCounter(&c);
        return c.QuadPart / freq * 1000000 + c.QuadPart % freq * 1000000 / freq;
    }

    // Values shared with the managed diagnostics bridge.
    enum class LogCategory : int { Capture = 1, Audio = 4 };
    enum class LogSeverity : int { Information, Warning, Error };
    // Source-controlled literal messages only. Keep paths, process identities and device IDs out.
    void Log(LogCategory category, const char* message, LogSeverity severity = LogSeverity::Information, int code = 0);

    std::string AvError(int err);
    std::string Narrow(const std::wstring& s);
    std::wstring Widen(const std::string& s);
}
