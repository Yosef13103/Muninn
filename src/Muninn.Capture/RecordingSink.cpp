#include "RecordingSink.h"
#include <algorithm>
#include <chrono>
#include <ctime>

namespace qc
{
    namespace
    {
        constexpr int64_t AudioSlackUs = 22'000; // one AAC frame; the packet that contains the video start
        constexpr AVRational Micro{ 1, 1'000'000 };

        bool Exists(const std::wstring& path) { return GetFileAttributesW(path.c_str()) != INVALID_FILE_ATTRIBUTES; }

        int64_t UtcNowUs()
        {
            FILETIME ft;
            GetSystemTimeAsFileTime(&ft);
            const int64_t ticks = (static_cast<int64_t>(ft.dwHighDateTime) << 32) | ft.dwLowDateTime;
            return (ticks - 116444736000000000LL) / 10;
        }
    }

    std::shared_ptr<RecordingSink> RecordingSink::Create(const Options& options, std::vector<RecordingStream> streams,
        std::string& error)
    {
        if (streams.empty() || !streams[0].params || streams[0].params->codec_type != AVMEDIA_TYPE_VIDEO ||
            options.finalPath.empty() || options.session <= 0 || options.source <= 0 || options.queueLimitBytes < (1 << 20))
        {
            error = "Invalid recording request.";
            return nullptr;
        }
        for (const auto& stream : streams)
            if (!stream.params) { error = "Invalid recording request."; return nullptr; }
        std::shared_ptr<RecordingSink> sink(new RecordingSink(options));
        sink->partPath_ = options.finalPath + L".part";
        // Never overwrite or adopt an existing file: the caller owns unique naming. The part file is created exclusively
        // (CREATE_NEW fails on any existing file, link or junction), so two callers racing for one name cannot both
        // win and an existing file is never truncated. The handle stays open, without delete sharing, until FFmpeg has
        // its own, so the name cannot be swapped in between.
        if (Exists(options.finalPath))
        {
            error = "The recording file already exists.";
            return nullptr;
        }
        HANDLE reserved = CreateFileW(sink->partPath_.c_str(), GENERIC_WRITE, FILE_SHARE_READ | FILE_SHARE_WRITE, nullptr,
            CREATE_NEW, FILE_ATTRIBUTE_NORMAL | FILE_FLAG_OPEN_REPARSE_POINT, nullptr);
        if (reserved == INVALID_HANDLE_VALUE)
        {
            const DWORD last = GetLastError();
            error = last == ERROR_FILE_EXISTS || last == ERROR_ALREADY_EXISTS
                ? "The recording file already exists."
                : "Couldn't create the recording file (Windows error " + std::to_string(last) + ").";
            return nullptr;
        }
        // From here the part file is ours alone and is the only file this function may ever delete.
        auto release = [&] { if (reserved != INVALID_HANDLE_VALUE) { CloseHandle(reserved); reserved = INVALID_HANDLE_VALUE; } };
        const std::string utf8 = Narrow(sink->partPath_);
        int ret = avformat_alloc_output_context2(&sink->out_, nullptr, "matroska", utf8.c_str());
        auto fail = [&](const std::string& message, int code) {
            error = message + AvError(code);
            if (sink->out_)
            {
                if (sink->out_->pb) avio_closep(&sink->out_->pb);
                avformat_free_context(sink->out_);
                sink->out_ = nullptr;
            }
            release();
            DeleteFileW(sink->partPath_.c_str());
            return std::shared_ptr<RecordingSink>();
        };
        if (ret < 0) return fail("Couldn't create the recording: ", ret);
        bool firstAudio = true;
        for (auto& stream : streams)
        {
            AVStream* out = avformat_new_stream(sink->out_, nullptr);
            if (!out) return fail("Couldn't create the recording: ", AVERROR(ENOMEM));
            ret = avcodec_parameters_copy(out->codecpar, stream.params);
            if (ret < 0) return fail("Couldn't create the recording: ", ret);
            out->codecpar->codec_tag = 0;
            out->time_base = stream.sourceBase;
            if (out->codecpar->codec_type == AVMEDIA_TYPE_VIDEO)
            {
                out->avg_frame_rate = AVRational{ std::max(1, options.fps), 1 };
                out->disposition = AV_DISPOSITION_DEFAULT;
            }
            else
            {
                out->disposition = firstAudio ? AV_DISPOSITION_DEFAULT : 0;
                firstAudio = false;
                ++sink->audioStreams_;
            }
            if (!stream.title.empty())
            {
                av_dict_set(&out->metadata, "title", stream.title.c_str(), 0);
                av_dict_set(&out->metadata, "handler_name", stream.title.c_str(), 0);
            }
            sink->sourceBase_.push_back(stream.sourceBase);
            sink->drained_.push_back(out->codecpar->codec_type == AVMEDIA_TYPE_VIDEO);
        }
        if (!options.title.empty()) av_dict_set(&sink->out_->metadata, "title", options.title.c_str(), 0);
        av_dict_set(&sink->out_->metadata, "comment", "Recorded with Muninn", 0);
        sink->startedUtcUs_ = UtcNowUs();
        std::time_t created = static_cast<std::time_t>(sink->startedUtcUs_ / 1'000'000);
        std::tm utc{};
        char stamp[32];
        if (gmtime_s(&utc, &created) == 0 && std::strftime(stamp, sizeof stamp, "%Y-%m-%dT%H:%M:%SZ", &utc) > 0)
            av_dict_set(&sink->out_->metadata, "creation_time", stamp, 0);

        // truncate=0: even if something replaced the reserved name, existing content is never cut to zero.
        AVDictionary* fileOptions = nullptr;
        av_dict_set(&fileOptions, "truncate", "0", 0);
        ret = avio_open2(&sink->out_->pb, utf8.c_str(), AVIO_FLAG_WRITE, nullptr, &fileOptions);
        av_dict_free(&fileOptions);
        if (ret < 0) return fail("Couldn't open the recording file: ", ret);
        release();
        AVDictionary* muxer = nullptr;
        // Small clusters: whatever has been recorded is on disk within about a second, so an interrupted
        // recording stays playable up to that point.
        av_dict_set(&muxer, "cluster_time_limit", "1000", 0);
        av_dict_set(&muxer, "cluster_size_limit", "2097152", 0);
        ret = avformat_write_header(sink->out_, &muxer);
        av_dict_free(&muxer);
        if (ret < 0) return fail("Couldn't start the recording: ", ret);
        avio_flush(sink->out_->pb);
        sink->phase_ = Arming;
        sink->lastFlushMs_ = static_cast<int64_t>(GetTickCount64());
        sink->writer_ = std::thread([raw = sink.get()] { raw->WriterLoop(); });
        return sink;
    }

    RecordingSink::~RecordingSink()
    {
        Finish(Reason::EngineStopped);
        if (writer_.joinable() && writer_.get_id() != std::this_thread::get_id()) writer_.join();
    }

    void RecordingSink::RequestClose(Reason reason)
    {
        std::lock_guard guard(mutex_);
        if (!closing_)
        {
            closing_ = true;
            closeReason_ = reason;
        }
        wake_.notify_all();
    }

    void RecordingSink::Abort(Reason reason) { RequestClose(reason); }

    void RecordingSink::Finish(Reason reason)
    {
        std::lock_guard guard(finishLock_);
        RequestClose(reason);
        if (writer_.joinable() && writer_.get_id() != std::this_thread::get_id()) writer_.join();
    }

    void RecordingSink::LimitToStop(int64_t stopUs)
    {
        std::lock_guard guard(mutex_);
        if (stopUs_ == INT64_MAX) stopUs_ = stopUs;
    }

    bool RecordingSink::AudioDrained() const
    {
        std::lock_guard guard(mutex_);
        if (closing_) return true;
        for (bool drained : drained_) if (!drained) return false;
        return true;
    }

    void RecordingSink::OfferVideo(const AVPacket* packet, int64_t timeUs, bool key, int64_t source)
    {
        if (!packet || done_.load(std::memory_order_acquire)) return;
        std::lock_guard guard(mutex_);
        if (closing_) return;
        if (source != options_.source)
        {
            // A new encoder epoch (size, display or window change). This file's stream parameters and its
            // authorization belonged to the old one: finalize rather than splice or broaden.
            closing_ = true;
            closeReason_ = Reason::SourceChanged;
            wake_.notify_all();
            return;
        }
        if (timeUs >= stopUs_) return;
        if (phase_.load() == Arming)
        {
            if (!key) return; // never start on a frame that cannot be decoded
            startUs_ = timeUs;
            phase_ = Recording;
        }
        EnqueueLocked(packet, 0, timeUs);
    }

    void RecordingSink::OfferAudio(const AVPacket* packet, int stream, int64_t timeUs)
    {
        if (!packet || done_.load(std::memory_order_acquire)) return;
        std::lock_guard guard(mutex_);
        if (closing_ || stream < 1 || stream >= static_cast<int>(sourceBase_.size())) return;
        // Audio arrives in order per stream. A mixer position alone does not
        // account for the encoder queue or the optional playback mix.
        if (timeUs >= stopUs_) { drained_[stream] = true; return; }
        if (phase_.load() != Recording) return;
        if (timeUs < 0 || timeUs < startUs_ - AudioSlackUs) return; // before the first video frame
        EnqueueLocked(packet, stream, timeUs);
    }

    void RecordingSink::EnqueueLocked(const AVPacket* packet, int stream, int64_t timeUs)
    {
        // A clone pins the whole encoder allocation and copies side data. Count
        // both even when compaction was skipped or could not allocate a buffer.
        int64_t charge = sizeof(Item) + sizeof(AVPacket) + sizeof(AVBufferRef);
        charge += packet->buf ? packet->buf->size : size_t(packet->size) + AV_INPUT_BUFFER_PADDING_SIZE;
        for (int i = 0; i < packet->side_data_elems; ++i)
            charge += sizeof(AVPacketSideData) + packet->side_data[i].size + AV_INPUT_BUFFER_PADDING_SIZE;
        if (charge > options_.queueLimitBytes - queuedBytes_)
        {
            closing_ = true;
            closeReason_ = Reason::QueueOverflow;
            wake_.notify_all();
            return;
        }
        AVPacket* clone = av_packet_clone(packet);
        if (clone)
        {
            try { queue_.push_back({ clone, stream, timeUs, stream == 0, charge }); }
            catch (const std::bad_alloc&) { av_packet_free(&clone); }
        }
        if (!clone)
        {
            closing_ = true;
            closeReason_ = Reason::WriteFailed;
            error_ = AVERROR(ENOMEM);
            wake_.notify_all();
            return;
        }
        if (stream == 0) lastVideoUs_ = timeUs;
        else if (firstAudioUs_ == INT64_MIN) firstAudioUs_ = timeUs;
        queuedBytes_ += charge;
        peakQueuedBytes_ = std::max(peakQueuedBytes_, queuedBytes_);
        wake_.notify_one();
    }

    bool RecordingSink::WriteOne(Item& item)
    {
        AVPacket* p = item.packet;
        const AVRational src = sourceBase_[item.stream];
        const int64_t offset = av_rescale_q(startUs_, Micro, src);
        p->stream_index = item.stream;
        if (p->pts != AV_NOPTS_VALUE) p->pts -= offset;
        if (p->dts != AV_NOPTS_VALUE) p->dts -= offset;
        av_packet_rescale_ts(p, src, out_->streams[item.stream]->time_base);
        int ret;
        if (options_.testFailWriteAfter > 0 && ++writes_ > options_.testFailWriteAfter) ret = AVERROR(ENOSPC);
        else ret = av_interleaved_write_frame(out_, p);
        av_packet_free(&item.packet);
        if (ret < 0)
        {
            Fail(Reason::WriteFailed, ret);
            return false;
        }
        const int64_t now = static_cast<int64_t>(GetTickCount64());
        lastWriteMs_ = now;
        if (item.video)
        {
            ++videoPackets_;
            durationUs_ = item.timeUs - startUs_ + 1'000'000 / std::max(1, options_.fps);
        }
        else ++audioPackets_;
        if (now - lastFlushMs_ >= 1000)
        {
            avio_flush(out_->pb);
            lastFlushMs_ = now;
        }
        bytesWritten_ = avio_tell(out_->pb);
        return true;
    }

    void RecordingSink::Fail(Reason reason, int error)
    {
        std::lock_guard guard(mutex_);
        writeFailed_ = true;
        error_ = error;
        reason_ = reason;
        closing_ = true;
        if (closeReason_ == Reason::None) closeReason_ = reason;
        FreeQueueLocked();
    }

    void RecordingSink::FreeQueueLocked()
    {
        for (auto& item : queue_) av_packet_free(&item.packet);
        queue_.clear();
        queuedBytes_ = 0;
    }

    void RecordingSink::WriterLoop()
    {
        if (options_.testHoldWriterUntilClosing)
        {
            // Tests only: nothing is written before a close was requested, so a failure is certain to come after the stop.
            std::unique_lock lock(mutex_);
            wake_.wait(lock, [&] { return closing_; });
        }
        for (;;)
        {
            Item item{};
            {
                std::unique_lock lock(mutex_);
                wake_.wait(lock, [&] { return !queue_.empty() || closing_; });
                if (queue_.empty()) break;
                item = queue_.front();
                queue_.pop_front();
                queuedBytes_ -= item.charge;
            }
            if (writeFailed_) { av_packet_free(&item.packet); continue; }
            if (options_.testWriteDelayMs > 0) Sleep(options_.testWriteDelayMs);
            WriteOne(item);
        }
        FinalizeFile();
    }

    void RecordingSink::Settle(Phase phase, Reason reason, int error)
    {
        if (error) error_ = error;
        reason_ = reason;
        phase_ = phase;
        done_.store(true, std::memory_order_release);
    }

    void RecordingSink::FinalizeFile()
    {
        phase_ = Finalizing;
        Reason reason;
        {
            std::lock_guard guard(mutex_);
            reason = closeReason_ == Reason::None ? Reason::UserStop : closeReason_;
            // A failed write is the outcome even when a stop, an epoch change or an overflow was already queued: Fail()
            // recorded the real reason, and closeReason_ only names whichever close request arrived first.
            if (writeFailed_) reason = Reason::WriteFailed;
            else if (reason == Reason::WriteFailed) writeFailed_ = true;
            if (writeFailed_) { reason_ = reason; FreeQueueLocked(); }
        }
        const bool anyVideo = videoPackets_.load() > 0;
        int trailer = 0;
        if (out_)
        {
            // A trailer after a failed write usually fails too; try anyway, the part file stays for recovery.
            if (anyVideo) trailer = av_write_trailer(out_);
            if (out_->pb) trailer = std::min(trailer, avio_closep(&out_->pb));
            avformat_free_context(out_);
            out_ = nullptr;
        }
        if (writeFailed_)
        {
            if (!anyVideo) DeleteFileW(partPath_.c_str());
            Settle(Failed, static_cast<Reason>(reason_.load()), error_.load());
            return;
        }
        if (!anyVideo)
        {
            DeleteFileW(partPath_.c_str());
            Settle(Failed, Reason::NothingRecorded);
            return;
        }
        if (trailer < 0)
        {
            Settle(Failed, Reason::WriteFailed, trailer);
            return;
        }
        // Verify the closed file before publishing it under its real name.
        {
            AVFormatContext* check = nullptr;
            const std::string utf8 = Narrow(partPath_);
            bool ok = avformat_open_input(&check, utf8.c_str(), nullptr, nullptr) >= 0 &&
                avformat_find_stream_info(check, nullptr) >= 0 &&
                check->nb_streams == static_cast<unsigned>(sourceBase_.size());
            if (ok)
            {
                bool video = false;
                for (unsigned i = 0; i < check->nb_streams; ++i)
                    video |= check->streams[i]->codecpar->codec_type == AVMEDIA_TYPE_VIDEO;
                ok = video;
            }
            avformat_close_input(&check);
            if (!ok)
            {
                Settle(Failed, Reason::VerifyFailed);
                return;
            }
        }
        if (!MoveFileExW(partPath_.c_str(), options_.finalPath.c_str(), 0))
        {
            Settle(Failed, Reason::RenameFailed, static_cast<int>(GetLastError()));
            return;
        }
        WIN32_FILE_ATTRIBUTE_DATA data{};
        if (GetFileAttributesExW(options_.finalPath.c_str(), GetFileExInfoStandard, &data))
            bytesWritten_ = (static_cast<int64_t>(data.nFileSizeHigh) << 32) | data.nFileSizeLow;
        Settle(Finished, reason);
    }

    QcRecordingStatus RecordingSink::Status() const
    {
        QcRecordingStatus status{};
        status.phase = phase_.load();
        status.reason = reason_.load();
        status.error = error_.load();
        status.streams = static_cast<int32_t>(sourceBase_.size());
        status.id = options_.id;
        status.session = options_.session;
        status.source = options_.source;
        status.videoPackets = videoPackets_.load();
        status.audioPackets = audioPackets_.load();
        status.bytesWritten = bytesWritten_.load();
        status.durationUs = durationUs_.load();
        status.queueLimitBytes = options_.queueLimitBytes;
        const int64_t last = lastWriteMs_.load();
        status.millisecondsSinceWrite = last < 0 ? -1 : std::max<int64_t>(0, static_cast<int64_t>(GetTickCount64()) - last);
        status.startedUtcUs = startedUtcUs_;
        status.width = options_.width;
        status.height = options_.height;
        status.fpsNumerator = std::max(1, options_.fps);
        status.fpsDenominator = 1;
        {
            std::lock_guard guard(mutex_);
            status.queuedBytes = queuedBytes_;
            status.peakQueuedBytes = peakQueuedBytes_;
            if (firstAudioUs_ != INT64_MIN && startUs_ != INT64_MIN) status.audioLeadUs = firstAudioUs_ - startUs_;
        }
        return status;
    }
}
