// Included only by the test DLL's Engine.cpp, where Engine::Shared is complete.
namespace replay_stop
{
    bool Source::Seed(qc::Engine& engine, const wchar_t* input, int64_t session)
    {
        AVFormatContext* raw = nullptr;
        if (avformat_open_input(&raw, qc::Narrow(input).c_str(), nullptr, nullptr) < 0) return false;
        const std::unique_ptr<AVFormatContext, void(*)(AVFormatContext*)> demux(
            raw, [](AVFormatContext* p) { avformat_close_input(&p); });
        if (raw->nb_streams != 1) return false;
        const auto* stream = raw->streams[0];
        if (stream->codecpar->codec_id != AV_CODEC_ID_H264 || stream->codecpar->width != 320 ||
            stream->codecpar->height != 180) return false;
        state = engine.ReplayStopState();
        state->replaySession = session;
        state->generation = 1;
        state->nextSource = 1;
        state->video = std::make_shared<qc::StreamInfo>();
        state->video->params = avcodec_parameters_alloc();
        if (!state->video->params || avcodec_parameters_copy(state->video->params, stream->codecpar) < 0) return false;
        state->video->timeBase = stream->time_base;

        const std::unique_ptr<AVPacket, void(*)(AVPacket*)> packet(
            av_packet_alloc(), [](AVPacket* p) { av_packet_free(&p); });
        if (!packet) return false;
        for (int i = 0; i <= 10; ++i)
        {
            if (av_read_frame(raw, packet.get()) < 0 || packet->stream_index != 0 ||
                av_rescale_q(packet->pts, stream->time_base, AVRational{1, 1'000'000}) != i * 100'000) return false;
            if (i == 10)
            {
                next = qc::MoveEncodedPacket(packet.get());
                return next != nullptr;
            }
            std::lock_guard guard(state->videoLock);
            const bool key = (packet->flags & AV_PKT_FLAG_KEY) != 0;
            auto* owned = qc::MoveEncodedPacket(packet.get());
            if (!owned || !state->PushVideoLocked(owned, i * 100'000, key, 1, 1, qc::NowUs())) return false;
        }
        return false;
    }

    void Source::AnchorClock()
    {
        // Frame 9 is current at admission. Keep the production freshness check.
        state->t0 = qc::NowUs() - 900'000;
    }

    bool Source::Push(int generation, int64_t source)
    {
        std::lock_guard guard(state->videoLock);
        auto* owned = av_packet_clone(next);
        if (!owned) throw std::bad_alloc();
        return state->PushVideoLocked(owned, 1'000'000, (owned->flags & AV_PKT_FLAG_KEY) != 0,
            generation, source, qc::NowUs());
    }

    bool Source::Closed() const { return state->stop.load(); }
    void Source::Revoke() { state->InvalidateVideo(); }
    void Source::ChangeGeneration()
    {
        // Only the generation transition from RestartVideo, never its acquisition thread.
        std::lock_guard guard(state->videoLock);
        ++state->generation;
    }
}
