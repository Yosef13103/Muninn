// Explicit, open-ended recording sink. The replay ring keeps a rolling window of encoded packets; this sink instead
// tees the SAME already-encoded, already-authorized packets of one capture epoch into a Matroska file on a bounded
// writer thread. It never starts capture, never opens a source and never encodes. It ends, explicitly and reported,
// when the epoch changes, the engine stops, the queue limit is exceeded or a write fails. It never drops a packet
// silently and never keeps more than `queueLimitBytes` of undelivered packets in memory.
#pragma once

#include "Common.h"
#include <atomic>
#include <condition_variable>
#include <deque>
#include <memory>
#include <mutex>
#include <string>
#include <thread>
#include <vector>

extern "C"
{
    // Mirrored in Muninn/Recording/CaptureEngine.cs (sequential layout, 8-byte fields).
    struct QcRecordingStatus
    {
        int32_t phase;                  // qc::RecordingSink::Phase
        int32_t reason;                 // qc::RecordingSink::Reason: why it ended (None while it runs)
        int32_t error;                  // AVERROR for OpenFailed / WriteFailed, else 0
        int32_t streams;
        int64_t id, session, source;
        int64_t videoPackets, audioPackets;
        int64_t bytesWritten;           // bytes handed to the file so far (final size once finished)
        int64_t durationUs;             // first video frame to the end of the last written video frame
        int64_t queuedBytes, peakQueuedBytes, queueLimitBytes;
        int64_t millisecondsSinceWrite; // -1 until the first packet is written
        int64_t startedUtcUs;           // wall clock of Create
        int32_t width, height;
        int32_t fpsNumerator, fpsDenominator;
        int64_t audioLeadUs, audioLagUs; // first audio start relative to first video start (sync evidence)
    };
}

namespace qc
{
    struct RecordingStream
    {
        AVCodecParameters* params = nullptr; // owned
        AVRational sourceBase{ 1, 1 };       // time base of the engine's packets for this stream
        std::string title;
        bool isDefault = false;
        RecordingStream() = default;
        RecordingStream(const RecordingStream&) = delete;
        RecordingStream(RecordingStream&& other) noexcept
            : params(other.params), sourceBase(other.sourceBase), title(std::move(other.title)), isDefault(other.isDefault)
        { other.params = nullptr; }
        RecordingStream& operator=(RecordingStream&&) = delete;
        ~RecordingStream() { avcodec_parameters_free(&params); }
    };

    class RecordingSink
    {
    public:
        enum Phase : int { Idle = 0, Arming = 1, Recording = 2, Finalizing = 3, Finished = 4, Failed = 5 };
        enum Reason : int
        {
            None = 0, UserStop = 1, SourceChanged = 2, EngineStopped = 3, WriteFailed = 4, QueueOverflow = 5,
            OpenFailed = 6, NothingRecorded = 7, VerifyFailed = 8, RenameFailed = 9
        };

        struct Options
        {
            std::wstring finalPath;      // the verified file appears here only after finalization; data goes to finalPath + L".part"
            std::string title;
            int64_t id = 0, session = 0, source = 0;
            int64_t queueLimitBytes = 128LL << 20;
            int fps = 60;
            int width = 0, height = 0;
            // Tests only: fail the Nth muxer write as a full disk would (0 = never).
            int testFailWriteAfter = 0;
            // Tests only: a slow disk, so the bounded queue can be shown to refuse rather than grow.
            int testWriteDelayMs = 0;
            // Tests only: the writer waits for a close request before it writes anything.
            bool testHoldWriterUntilClosing = false;
        };

        static std::shared_ptr<RecordingSink> Create(const Options& options, std::vector<RecordingStream> streams,
            std::string& error);
        ~RecordingSink();
        RecordingSink(const RecordingSink&) = delete;
        RecordingSink& operator=(const RecordingSink&) = delete;

        /// Capture-thread entry points. They only clone and enqueue; they never touch the disk.
        void OfferVideo(const AVPacket* packet, int64_t timeUs, bool key, int64_t source);
        void OfferAudio(const AVPacket* packet, int stream, int64_t timeUs);

        /// Non-blocking: ask the writer to finalize with this reason (first reason wins).
        void Abort(Reason reason);
        /// Pin the exclusive engine-clock boundary for a manual stop. First request wins.
        void LimitToStop(int64_t stopUs);
        bool AudioDrained() const;
        /// Blocking: finalize and join the writer. Idempotent.
        void Finish(Reason reason);
        bool Done() const { return done_.load(std::memory_order_acquire); }
        bool Active() const { return !Done(); }
        QcRecordingStatus Status() const;
        int64_t Id() const { return options_.id; }

    private:
        struct Item { AVPacket* packet; int stream; int64_t timeUs; bool video; int64_t charge; };
        void EnqueueLocked(const AVPacket* packet, int stream, int64_t timeUs);
        explicit RecordingSink(const Options& options) : options_(options) {}
        void WriterLoop();
        bool WriteOne(Item& item);
        void FinalizeFile();
        void Settle(Phase phase, Reason reason, int error = 0);
        void Fail(Reason reason, int error = 0);
        void RequestClose(Reason reason);
        void FreeQueueLocked();

        Options options_;
        std::wstring partPath_;
        AVFormatContext* out_ = nullptr;
        std::vector<AVRational> sourceBase_;
        int audioStreams_ = 0;
        std::vector<bool> drained_; // one flag per stream, updated under mutex_

        mutable std::mutex mutex_;
        std::condition_variable wake_;
        std::deque<Item> queue_;
        int64_t queuedBytes_ = 0, peakQueuedBytes_ = 0;
        bool closing_ = false;
        int64_t stopUs_ = INT64_MAX; // mutex_
        Reason closeReason_ = Reason::None;
        int64_t startUs_ = INT64_MIN;           // time of the first retained key frame (engine clock)
        int64_t firstAudioUs_ = INT64_MIN;
        int64_t lastVideoUs_ = INT64_MIN;

        std::atomic<int> phase_{ Idle };
        std::atomic<int> reason_{ None };
        std::atomic<int> error_{ 0 };
        std::atomic<bool> done_{ false };
        std::atomic<int64_t> videoPackets_{ 0 }, audioPackets_{ 0 }, bytesWritten_{ 0 }, durationUs_{ 0 };
        std::atomic<int64_t> lastWriteMs_{ -1 };
        int64_t startedUtcUs_ = 0;
        int writes_ = 0;
        bool writeFailed_ = false;
        int64_t lastFlushMs_ = 0;
        std::thread writer_;
        std::mutex finishLock_;
    };

    /// Tests only: drives a sink with deterministic synthetic packets. See qc_test_recording_sink_v1.
    int TestRecordingSink(const wchar_t* path, int scenario, QcRecordingStatus* result, int64_t* extra, int extraCount);
}
