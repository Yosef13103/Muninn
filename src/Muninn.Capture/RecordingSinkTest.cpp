// Deterministic fixture for RecordingSink. No encoder, audio endpoint, desktop or user media is opened:
// packets are synthetic and the container is read back with FFmpeg to prove what reached the file.
#include "RecordingSink.h"
#include "Engine.h"
#include <algorithm>
#include <atomic>
#include <future>
#include <mutex>
#include <thread>
#include <vector>

namespace qc
{
    namespace
    {
        constexpr AVRational VideoBase{ 1, 90000 };
        constexpr AVRational AudioBase{ 1, SampleRate };
        constexpr int Fps = 60;
        constexpr AVRational Micro{ 1, 1'000'000 };
        constexpr int64_t AudioSlackUs = 22'000;

        RecordingStream VideoStream()
        {
            RecordingStream stream;
            stream.params = avcodec_parameters_alloc();
            stream.params->codec_type = AVMEDIA_TYPE_VIDEO;
            stream.params->codec_id = AV_CODEC_ID_MPEG4;
            stream.params->width = 1280;
            stream.params->height = 720;
            stream.params->format = AV_PIX_FMT_YUV420P;
            stream.sourceBase = VideoBase;
            stream.title = "Video";
            return stream;
        }

        RecordingStream AudioStream(const char* title)
        {
            RecordingStream stream;
            stream.params = avcodec_parameters_alloc();
            stream.params->codec_type = AVMEDIA_TYPE_AUDIO;
            stream.params->codec_id = AV_CODEC_ID_PCM_S16LE;
            stream.params->format = AV_SAMPLE_FMT_S16;
            stream.params->sample_rate = SampleRate;
            stream.params->bits_per_coded_sample = 16;
            stream.params->block_align = 4;
            av_channel_layout_default(&stream.params->ch_layout, 2);
            stream.sourceBase = AudioBase;
            stream.title = title;
            return stream;
        }

        AVPacket* Packet(int size, int64_t timeUs, AVRational base, bool key, int64_t durationUs = 0)
        {
            AVPacket* packet = av_packet_alloc();
            av_new_packet(packet, size);
            memset(packet->data, 0x5A, static_cast<size_t>(size));
            packet->pts = packet->dts = av_rescale_q(timeUs, AVRational{ 1, 1'000'000 }, base);
            packet->duration = av_rescale_q(durationUs, AVRational{ 1, 1'000'000 }, base);
            if (key) packet->flags |= AV_PKT_FLAG_KEY;
            return packet;
        }

        void OfferVideo(RecordingSink& sink, int size, int64_t timeUs, bool key, int64_t source = 1)
        {
            AVPacket* p = Packet(size, timeUs, VideoBase, key, 1'000'000 / Fps);
            sink.OfferVideo(p, timeUs, key, source);
            av_packet_free(&p);
        }

        void OfferAudio(RecordingSink& sink, int stream, int64_t timeUs, int size = 3840)
        {
            AVPacket* p = Packet(size, timeUs, AudioBase, true, 20'000);
            sink.OfferAudio(p, stream, timeUs);
            av_packet_free(&p);
        }

        bool WaitDone(RecordingSink& sink, int ms)
        {
            for (int waited = 0; waited < ms; waited += 5)
            {
                if (sink.Done()) return true;
                Sleep(5);
            }
            return sink.Done();
        }

        bool FileExists(const std::wstring& path) { return GetFileAttributesW(path.c_str()) != INVALID_FILE_ATTRIBUTES; }

        // What a media probe finds in a closed file: packets per stream, first timestamps in microseconds, whether
        // every stream's timestamps only move forward, and whether the first video packet is a key frame.
        struct Probe
        {
            bool opened = false;
            int streams = 0;
            int64_t video = 0, audio = 0, firstVideo = INT64_MIN, firstAudio = INT64_MIN, lastVideo = INT64_MIN;
            int64_t durationMs = -1, regressions = 0;
            bool firstVideoKey = false;
        };

        Probe ProbeFile(const std::wstring& path)
        {
            Probe probe;
            AVFormatContext* in = nullptr;
            const std::string utf8 = Narrow(path);
            if (avformat_open_input(&in, utf8.c_str(), nullptr, nullptr) < 0) return probe;
            if (avformat_find_stream_info(in, nullptr) < 0) { avformat_close_input(&in); return probe; }
            probe.opened = true;
            probe.streams = static_cast<int>(in->nb_streams);
            std::vector<int64_t> lastDts(in->nb_streams, INT64_MIN);
            AVPacket* packet = av_packet_alloc();
            while (av_read_frame(in, packet) >= 0)
            {
                auto* stream = in->streams[packet->stream_index];
                const int64_t us = av_rescale_q(packet->pts, stream->time_base, AVRational{ 1, 1'000'000 });
                const int64_t dts = packet->dts != AV_NOPTS_VALUE ? packet->dts : packet->pts;
                if (lastDts[packet->stream_index] != INT64_MIN && dts < lastDts[packet->stream_index]) ++probe.regressions;
                lastDts[packet->stream_index] = dts;
                if (stream->codecpar->codec_type == AVMEDIA_TYPE_VIDEO)
                {
                    if (++probe.video == 1)
                    {
                        probe.firstVideo = us;
                        probe.firstVideoKey = (packet->flags & AV_PKT_FLAG_KEY) != 0;
                    }
                    probe.lastVideo = us;
                }
                else
                {
                    if (++probe.audio == 1) probe.firstAudio = us;
                }
                av_packet_unref(packet);
            }
            av_packet_free(&packet);
            probe.durationMs = in->duration > 0 ? in->duration / 1000 : -1;
            avformat_close_input(&in);
            return probe;
        }

        // Reads the file back into the managed-visible result slots.
        void ReadBack(const std::wstring& path, int64_t* extra, int extraCount)
        {
            if (extraCount < 16) return;
            const Probe probe = ProbeFile(path);
            if (!probe.opened) return;
            extra[0] = probe.video;
            extra[1] = probe.audio;
            extra[2] = probe.firstVideo;
            extra[3] = probe.firstAudio;
            extra[4] = probe.durationMs;
            extra[8] = probe.regressions;
            extra[9] = probe.lastVideo;
            extra[10] = probe.firstVideoKey ? 1 : 0;
            extra[11] = probe.streams;
        }

        void Describe(RecordingSink& sink, const std::wstring& path, QcRecordingStatus* result, int64_t* extra, int extraCount)
        {
            *result = sink.Status();
            if (extraCount < 16) return;
            const bool finalExists = FileExists(path);
            extra[5] = finalExists;
            extra[6] = FileExists(path + L".part");
            WIN32_FILE_ATTRIBUTE_DATA data{};
            const std::wstring read = finalExists ? path : path + L".part";
            if (GetFileAttributesExW(read.c_str(), GetFileExInfoStandard, &data))
                extra[7] = (static_cast<int64_t>(data.nFileSizeHigh) << 32) | data.nFileSizeLow;
            ReadBack(read, extra, extraCount);
        }

        // 1 s of 60 fps video with two audio tracks, one key frame every 2 s.
        void Feed(RecordingSink& sink, int64_t fromUs, int64_t toUs, int keyEveryFrames, int payload, int64_t source = 1)
        {
            const int64_t step = 1'000'000 / Fps;
            int64_t frame = 0;
            for (int64_t t = fromUs; t < toUs; t += step, ++frame)
                OfferVideo(sink, payload, t, frame % keyEveryFrames == 0, source);
        }

        // Delta (non-key) frames only: a decoder could not start on any of them.
        void FeedDelta(RecordingSink& sink, int64_t fromUs, int count, int payload)
        {
            for (int i = 0; i < count; ++i)
                OfferVideo(sink, payload, fromUs + i * (1'000'000 / Fps), false);
        }

        void FeedAudio(RecordingSink& sink, int64_t fromUs, int64_t toUs)
        {
            for (int64_t t = fromUs; t < toUs; t += 20'000)
            {
                OfferAudio(sink, 1, t);
                OfferAudio(sink, 2, t);
            }
        }

        std::vector<RecordingStream> Layout()
        {
            std::vector<RecordingStream> streams;
            streams.push_back(VideoStream());
            streams.push_back(AudioStream("Desktop"));
            streams.push_back(AudioStream("Mic"));
            return streams;
        }

        RecordingSink::Options BaseOptions(const std::wstring& target)
        {
            RecordingSink::Options options;
            options.finalPath = target;
            options.title = "Fixture";
            options.id = 7;
            options.session = 3;
            options.source = 1;
            options.fps = Fps;
            options.width = 1280;
            options.height = 720;
            return options;
        }

        bool WriteBytes(const std::wstring& path, int count)
        {
            HANDLE file = CreateFileW(path.c_str(), GENERIC_WRITE, 0, nullptr, CREATE_ALWAYS, FILE_ATTRIBUTE_NORMAL, nullptr);
            if (file == INVALID_HANDLE_VALUE) return false;
            std::string bytes(static_cast<size_t>(count), 'K');
            DWORD written = 0;
            const bool ok = WriteFile(file, bytes.data(), static_cast<DWORD>(bytes.size()), &written, nullptr) && written == bytes.size();
            CloseHandle(file);
            return ok;
        }

        int64_t SizeOf(const std::wstring& path)
        {
            WIN32_FILE_ATTRIBUTE_DATA data{};
            if (!GetFileAttributesExW(path.c_str(), GetFileExInfoStandard, &data)) return -1;
            return (static_cast<int64_t>(data.nFileSizeHigh) << 32) | data.nFileSizeLow;
        }

        // Scenario 9: an existing part file or final file is refused without being truncated, replaced or deleted.
        int ExistingFilesAreNeverTouched(const std::wstring& target, QcRecordingStatus* result, int64_t* extra)
        {
            const std::wstring part = target + L".part";
            std::string error;
            if (!WriteBytes(part, 1000)) return 0;
            auto first = RecordingSink::Create(BaseOptions(target), Layout(), error);
            extra[0] = first ? 1 : 0;                 // must be refused
            extra[1] = SizeOf(part);                  // sentinel intact
            extra[2] = FileExists(target) ? 1 : 0;    // nothing published
            DeleteFileW(part.c_str());
            if (!WriteBytes(target, 777)) return 0;
            auto second = RecordingSink::Create(BaseOptions(target), Layout(), error);
            extra[3] = second ? 1 : 0;                // must be refused
            extra[4] = SizeOf(target);                // finished recording intact
            extra[5] = FileExists(part) ? 1 : 0;      // no stray part file created
            DeleteFileW(target.c_str());
            result->phase = (first || second) ? RecordingSink::Failed : RecordingSink::Idle;
            return 1;
        }

        // Scenario 10: many callers race for one name; exactly one wins and the winner's recording is complete.
        int OneWinnerPerName(const std::wstring& target, QcRecordingStatus* result, int64_t* extra, int extraCount)
        {
            constexpr int Callers = 8;
            std::atomic<bool> go{ false };
            std::mutex lock;
            std::vector<std::shared_ptr<RecordingSink>> winners;
            std::vector<std::thread> threads;
            for (int i = 0; i < Callers; ++i)
                threads.emplace_back([&] {
                    while (!go.load()) std::this_thread::yield();
                    std::string error;
                    auto sink = RecordingSink::Create(BaseOptions(target), Layout(), error);
                    if (sink) { std::lock_guard guard(lock); winners.push_back(std::move(sink)); }
                });
            go = true;
            for (auto& thread : threads) thread.join();
            extra[12] = static_cast<int64_t>(winners.size());
            if (winners.size() != 1) return 1;
            auto& sink = *winners[0];
            Feed(sink, 1'000'000, 3'000'000, 60, 3000);
            FeedAudio(sink, 1'000'000, 3'000'000);
            sink.Finish(RecordingSink::UserStop);
            Describe(sink, target, result, extra, extraCount);
            return sink.Done() ? 1 : 0;
        }

        // Writes a replay clip from ring entries the way a replay save does: shared codec parameters, rebased timestamps.
        bool MuxClip(std::vector<PacketRing::Entry>& entries, int64_t startUs, const std::wstring& path)
        {
            AVFormatContext* out = nullptr;
            const std::string utf8 = Narrow(path);
            if (avformat_alloc_output_context2(&out, nullptr, "matroska", utf8.c_str()) < 0) return false;
            auto streams = Layout();
            for (auto& stream : streams)
            {
                AVStream* created = avformat_new_stream(out, nullptr);
                if (!created || avcodec_parameters_copy(created->codecpar, stream.params) < 0) { avformat_free_context(out); return false; }
                created->codecpar->codec_tag = 0;
                created->time_base = stream.sourceBase;
            }
            if (avio_open(&out->pb, utf8.c_str(), AVIO_FLAG_WRITE) < 0 || avformat_write_header(out, nullptr) < 0)
            {
                if (out->pb) avio_closep(&out->pb);
                avformat_free_context(out);
                return false;
            }
            bool ok = true;
            for (auto& entry : entries)
            {
                if (entry.stream > 0 && entry.timeUs < startUs - AudioSlackUs) { av_packet_free(&entry.packet); continue; }
                const AVRational base = streams[entry.stream].sourceBase;
                AVPacket* packet = entry.packet;
                entry.packet = nullptr;
                const int64_t offset = av_rescale_q(startUs, Micro, base);
                packet->stream_index = entry.stream;
                if (packet->pts != AV_NOPTS_VALUE) packet->pts -= offset;
                if (packet->dts != AV_NOPTS_VALUE) packet->dts -= offset;
                av_packet_rescale_ts(packet, base, out->streams[entry.stream]->time_base);
                ok = ok && av_interleaved_write_frame(out, packet) >= 0;
                av_packet_free(&packet);
            }
            ok = av_write_trailer(out) >= 0 && ok;
            avio_closep(&out->pb);
            avformat_free_context(out);
            return ok;
        }

        // Scenario 11: a replay ring and an explicit recording are fed the same packets by two producer threads while a
        // third keeps taking replay snapshots, the way the engine's capture and audio threads do. Afterwards both
        // closed files are probed as media: counts, forward-only timestamps and a key frame first.
        int ReplayAndRecordingCoexist(const std::wstring& target, QcRecordingStatus* result, int64_t* extra, int extraCount)
        {
            std::string error;
            auto created = RecordingSink::Create(BaseOptions(target), Layout(), error);
            if (!created) return 0;
            RecordingSink& sink = *created;
            PacketRing ring(60'000'000);
            const int64_t start = 2'000'000;
            const int frames = 1200;                        // 20 s at 60 fps, a key frame every second
            auto video = [&](int index) {
                const int64_t t = start + static_cast<int64_t>(index) * (1'000'000 / Fps);
                const bool key = index % 60 == 0;
                AVPacket* p = Packet(key ? 6000 : 900, t, VideoBase, key, 1'000'000 / Fps);
                sink.OfferVideo(p, t, key, 1);              // the engine tees first and the ring takes ownership after
                ring.Push(p, 0, t, key, 1);
            };
            video(0);                                       // arms both before the audio thread starts
            std::atomic<bool> producing{ true };
            std::atomic<int> snapshots{ 0 }, badSnapshots{ 0 };
            std::promise<void> firstSnapshot;
            auto snapshotReady = firstSnapshot.get_future();
            bool switched = false;
            std::thread videoThread([&] {
                for (int i = 1; i < frames; ++i)
                {
                    if (i == frames / 2)
                    {
                        // Keep the producer alive until the reader has run, even on a saturated test host.
                        snapshotReady.wait();
                        switched = Engine::TestAudioReplace(created);
                    }
                    video(i);
                }
            });
            std::thread audioThread([&] {
                for (int64_t t = start - 20'000; t < start + 20'000'000; t += 20'000)
                    for (int stream = 1; stream <= 2; ++stream)
                    {
                        AVPacket* p = Packet(3840, t, AudioBase, true, 20'000);
                        sink.OfferAudio(p, stream, t);
                        ring.Push(p, stream, t, true);
                    }
            });
            std::thread snapshotThread([&] {
                while (producing.load())
                {
                    int64_t first = 0;
                    auto entries = ring.Snapshot(0, 100'000'000, first);
                    bool video0 = false, ok = true;
                    for (auto& entry : entries)
                    {
                        if (entry.stream == 0 && !video0) { video0 = true; ok = entry.key; }
                        av_packet_free(&entry.packet);
                    }
                    if (!video0 || !ok) ++badSnapshots;
                    if (++snapshots == 1) firstSnapshot.set_value();
                    std::this_thread::yield();
                }
            });
            videoThread.join();
            audioThread.join();
            producing = false;
            snapshotThread.join();
            sink.Finish(RecordingSink::UserStop);
            Describe(sink, target, result, extra, extraCount);

            int64_t first = 0;
            auto entries = ring.Snapshot(0, 100'000'000, first);
            std::stable_sort(entries.begin(), entries.end(), [](const auto& a, const auto& b) { return a.timeUs < b.timeUs; });
            const std::wstring replay = target + L".replay.mkv";
            const bool muxed = MuxClip(entries, first, replay);
            for (auto& entry : entries) av_packet_free(&entry.packet);
            const Probe clip = ProbeFile(replay);
            extra[12] = muxed && clip.opened ? 1 : 0;
            extra[13] = clip.video;
            extra[14] = clip.regressions;
            extra[15] = snapshots.load() > 0 && badSnapshots.load() == 0 ? 1 : 0;
            DeleteFileW(replay.c_str());
            return switched && sink.Done() ? 1 : 0;
        }
    }

    int TestRecordingSink(const wchar_t* path, int scenario, QcRecordingStatus* result, int64_t* extra, int extraCount)
    {
        if (!path || !result || !extra || extraCount < 16) return 0;
        std::fill_n(extra, extraCount, 0);
        *result = {};
        std::wstring target(path);
        DeleteFileW(target.c_str());
        DeleteFileW((target + L".part").c_str());
        if (scenario == 9) return ExistingFilesAreNeverTouched(target, result, extra);
        if (scenario == 10) return OneWinnerPerName(target, result, extra, extraCount);
        if (scenario == 11) return ReplayAndRecordingCoexist(target, result, extra, extraCount);

        RecordingSink::Options options = BaseOptions(target);
        if (scenario == 4) { options.queueLimitBytes = 1 << 20; options.testWriteDelayMs = 40; }
        if (scenario == 13 || scenario == 14)
        {
            options.queueLimitBytes = 1 << 20;
            options.testHoldWriterUntilClosing = true;
        }
        if (scenario == 5 || scenario == 12)
        {
            options.testFailWriteAfter = 20;
            // Scenario 12 holds the writer until the stop was requested, so the failure is certain to arrive after it.
            options.testHoldWriterUntilClosing = scenario == 12;
        }
        std::string error;
        std::vector<RecordingStream> streams = Layout();
        if (scenario == 6) options.finalPath = L"Z:\\muninn-missing-directory\\recording.mkv";
        auto sink = RecordingSink::Create(options, std::move(streams), error);
        if (!sink)
        {
            result->phase = RecordingSink::Failed;
            result->reason = RecordingSink::OpenFailed;
            return scenario == 6 ? 1 : 0;
        }

        switch (scenario)
        {
        case 15: // Both encoders deliver delayed packets while Stop drains audio.
        {
            OfferVideo(*sink, 800, 1'000'000, true);
            sink->LimitToStop(1'040'000);
            sink->LimitToStop(1'200'000); // concurrent retry must not extend the file
            OfferVideo(*sink, 800, 1'016'667, false);
            OfferVideo(*sink, 800, 1'033'333, false);
            OfferVideo(*sink, 800, 1'050'000, false);
            FeedAudio(*sink, 1'000'000, 1'040'000);
            OfferAudio(*sink, 1, 1'040'000);
            if (sink->AudioDrained()) return 0; // second track still pending
            OfferAudio(*sink, 2, 1'040'000);
            if (!sink->AudioDrained()) return 0;
            break;
        }
        case 1: // normal: leading non-key video and early audio are not recorded; both tracks line up
        {
            FeedDelta(*sink, 1'000'000, 5, 800);                                   // five delta frames, no key frame yet
            FeedAudio(*sink, 1'000'000, 1'200'000);                                // audio while still arming: dropped
            const int64_t start = 2'000'000;
            Feed(*sink, start, start + 10'000'000, 120, 4000);
            FeedAudio(*sink, start - 20'000, start + 10'000'000);
            sink->Finish(RecordingSink::UserStop);
            break;
        }
        case 2: // three hours of timeline at 4 fps and 8 audio packets/s: nothing rolls off and memory stays inside the limit
        {
            const int64_t start = 5'000'000;
            const int64_t hours3 = 3LL * 3600 * 1'000'000;
            for (int64_t t = 0; t < hours3; t += 250'000)
            {
                OfferVideo(*sink, 700, start + t, (t / 250'000) % 40 == 0);
                OfferAudio(*sink, 1, start + t, 512);                       // two audio packets per frame: 8 per second
                OfferAudio(*sink, 1, start + t + 125'000, 512);
                if ((t / 250'000) % 64 == 0) std::this_thread::yield();
            }
            sink->Finish(RecordingSink::UserStop);
            break;
        }
        case 3: // the capture epoch changes: finalize what was recorded, take nothing from the new epoch
        {
            Feed(*sink, 1'000'000, 4'000'000, 60, 3000);
            FeedAudio(*sink, 1'000'000, 4'000'000);
            OfferVideo(*sink, 3000, 4'000'000, true, 2);
            Feed(*sink, 4'000'000 + 16'667, 5'000'000, 60, 3000, 2);
            if (!WaitDone(*sink, 10000)) { sink->Finish(RecordingSink::EngineStopped); }
            break;
        }
        case 4: // a stalled disk: the queue refuses at its limit instead of growing
        {
            Feed(*sink, 1'000'000, 1'000'000 + 400 * (1'000'000 / Fps), 30, 100'000);
            sink->Finish(RecordingSink::UserStop);
            break;
        }
        case 13: // Two tiny frames with large backing buffers exceed the queue limit.
        case 14: // An audio packet sharing the same queue must obey the same limit.
        {
            for (int i = 0; i < 2; ++i)
            {
                const bool audio = i == 1 && scenario == 14;
                const int64_t time = 1'000'000 + i * 20'000;
                auto* p = Packet(640 * 1024, time, audio ? AudioBase : VideoBase, true, 20'000);
                av_shrink_packet(p, 512);
                if (audio) sink->OfferAudio(p, 1, time);
                else sink->OfferVideo(p, time, true, 1);
                av_packet_free(&p);
            }
            sink->Finish(RecordingSink::UserStop);
            break;
        }
        case 5: // the disk fails: explicit failure, the partial file is kept
        case 12: // the same, with the stop requested first: the failure is still the reported reason
        {
            Feed(*sink, 1'000'000, 3'000'000, 60, 3000);
            FeedAudio(*sink, 1'000'000, 3'000'000);
            sink->Finish(RecordingSink::UserStop);
            break;
        }
        case 7: // stopped before any key frame arrived: nothing is published
        {
            FeedDelta(*sink, 1'000'000, 30, 500);
            sink->Finish(RecordingSink::UserStop);
            break;
        }
        case 8: // the engine stops under the recording
        {
            Feed(*sink, 1'000'000, 3'000'000, 60, 3000);
            FeedAudio(*sink, 1'000'000, 3'000'000);
            sink->Abort(RecordingSink::EngineStopped);
            if (!WaitDone(*sink, 10000)) sink->Finish(RecordingSink::EngineStopped);
            break;
        }
        default:
            return 0;
        }
        sink->Finish(RecordingSink::UserStop);
        Describe(*sink, target, result, extra, extraCount);
        return sink->Done() ? 1 : 0;
    }
}
