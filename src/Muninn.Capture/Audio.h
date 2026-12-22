// Audio capture (WASAPI) and per-track mixing for the replay buffer.
#pragma once

#include "Common.h"
#include <array>
#include <atomic>
#include <deque>
#include <map>
#include <memory>
#include <mutex>
#include <optional>
#include <set>
#include <thread>
#include <vector>

struct SwrContext;
struct QcEndpointStatus;

// Mirrored by CaptureEngine.NativeAudioSignal. Endpoint IDs are only returned to local callers.
struct QcAudioSignal
{
    int flow, actualFlow, stage, error, trackIndex;
    int mixError, mixRate, mixChannels, mixTag, mixBits, mixValidBits, mixChannelMask, mixSubtype;
    int requestedRate, requestedChannels, captureRate, captureChannels, meterError;
    int64_t packets, silentPackets, nonzeroPackets, timestampFallbacks, discontinuities;
    int64_t millisecondsSincePacket, nonzeroMixerBlocks;
    float lastPeak, lastRms, recentPeak, windowsPeak, maxPeak, maxRms, maxWindowsPeak;
    wchar_t selectedId[512], resolvedId[512], defaultCaptureId[512];
};

namespace qc
{
    /// Collects one output track (Desktop, Chat, Music or Mic) on the engine timeline. Sources add samples at the
    /// position their capture timestamp says; the encoder takes finished blocks in order. Gaps stay silent.
    class TrackMixer
    {
    public:
        explicit TrackMixer(int64_t t0Us, bool measureSignal = false, bool measureTiming = false);

        struct Cursor
        {
            float gain = 1.f;
            int64_t next = -1; // expected start used for timestamp jitter
            int64_t writtenThrough = 0; // exclusive end of this source's last contribution
        };

        /// Adds interleaved stereo float frames captured at timeUs (null data = silence).
        void Add(Cursor& cursor, const float* data, uint32_t frames, int64_t timeUs);

        /// Removes and returns all samples before sample index `upTo` (zero where nothing was captured).
        void Take(int64_t upTo, std::vector<float>& out);

        /// Sample index up to which audio has been handed to the encoder.
        int64_t Position() const { return base_; }
        int64_t NonzeroBlocks() const { return nonzeroBlocks_.load(std::memory_order_relaxed); }
        int64_t LateFrames() const { return lateFrames_.load(std::memory_order_relaxed); }
        int64_t OverlapFrames() const { return overlapFrames_.load(std::memory_order_relaxed); }
        int64_t AheadFrames() const { return aheadFrames_.load(std::memory_order_relaxed); }
        /// Diagnostics: capture timestamp minus frame-counted position (frames), and clock re-anchors.
        int64_t MinClockDrift() const { return minDrift_.load(std::memory_order_relaxed); }
        int64_t MaxClockDrift() const { return maxDrift_.load(std::memory_order_relaxed); }
        int64_t LastClockDrift() const { return lastDrift_.load(std::memory_order_relaxed); }
        int64_t ClockReanchors() const { return reanchors_.load(std::memory_order_relaxed); }
        float MaxPeak() const { return maxPeak_.load(std::memory_order_relaxed); }

    private:
        static constexpr int64_t Capacity = SampleRate * 4; // frames
        std::mutex lock_;
        std::vector<float> ring_;
        std::atomic<int64_t> base_{ 0 };
        std::atomic<int64_t> nonzeroBlocks_{ 0 };
        std::atomic<int64_t> lateFrames_{ 0 }, overlapFrames_{ 0 }, aheadFrames_{ 0 };
        std::atomic<int64_t> minDrift_{ 0 }, maxDrift_{ 0 }, lastDrift_{ 0 }, reanchors_{ 0 };
        std::atomic<float> maxPeak_{ 0 };
        const bool measureSignal_, measureTiming_;
        int64_t t0Us_;
    };

    /// Where a capture's audio goes: interleaved stereo float frames at the capture's rate (null data = silence)
    /// captured at timeUs. `restart`: the first frames of a new capture stream, which don't follow on from before.
    class AudioSink
    {
    public:
        virtual ~AudioSink() = default;
        virtual void Push(const float* data, uint32_t frames, int64_t timeUs, bool restart) = 0;
    };

    /// Places audio on a track, converted to the track's rate when it was captured at another.
    class MixerSink final : public AudioSink
    {
    public:
        MixerSink(TrackMixer& mixer, int rate, float gain = 1.f);
        ~MixerSink() override;
        void Push(const float* data, uint32_t frames, int64_t timeUs, bool restart) override;

    private:
        TrackMixer& mixer_;
        int rate_;
        TrackMixer::Cursor cursor_;
        SwrContext* swr_ = nullptr;
        std::vector<float> silence_, converted_;
    };

    /// Hands audio to its own sink and to another one it doesn't own (Desktop's subtraction).
    class TeeSink final : public AudioSink
    {
    public:
        TeeSink(std::unique_ptr<AudioSink> own, AudioSink* other) : own_(std::move(own)), other_(other) {}
        void Push(const float* data, uint32_t frames, int64_t timeUs, bool restart) override
        {
            if (own_) own_->Push(data, frames, timeUs, restart);
            if (other_) other_->Push(data, frames, timeUs, restart);
        }

    private:
        std::unique_ptr<AudioSink> own_;
        AudioSink* other_;
    };

    /// Desktop as everything Windows plays (one capture) with other apps' audio taken out sample for sample, since
    /// Windows can leave only one app out of a capture. Every capture comes from the same audio engine at the
    /// output's own rate, so an app's samples are identical in each, just at a different offset that's found by
    /// matching the app's sound in both, and checked as it goes on. Until it's found, that app stays in.
    class Canceller
    {
    public:
        Canceller(int rate, std::unique_ptr<AudioSink> out);
        Canceller(const Canceller&) = delete;
        Canceller& operator=(const Canceller&) = delete;

        /// Where the capture of everything goes.
        AudioSink& Everything() { return everythingInput_; }
        /// Where the capture of an app to take out goes (made on first use).
        AudioSink& Reference(DWORD pid);
        void RemoveReference(DWORD pid);
        /// Subtracts and passes on what's been captured up to a moment ago. Call regularly.
        void Process();
        /// Tests: the offset an app was found at, or INT64_MIN while it isn't.
        int64_t OffsetOf(DWORD pid);

    private:
        struct Stream
        {
            std::deque<float> samples;  // interleaved stereo
            int64_t base = 0;           // frame index of samples.front()
            int64_t anchorIndex = -1;   // a frame whose capture time is known...
            int64_t anchorUs = 0;       // ...and that time
            int64_t lastPushUs = 0;
            int64_t End() const { return base + static_cast<int64_t>(samples.size() / 2); }
        };
        struct Ref
        {
            DWORD pid = 0;
            Stream stream;
            bool locked = false;
            int64_t offset = 0;         // Everything's frame index = this app's frame index + offset
            int64_t nextSearchUs = 0, nextCheckUs = 0;
            bool failureLogged = false;
            int64_t sinceUs = 0;        // when it was last found, or its capture started, not found
            bool waitLogged = false;
        };
        class Input final : public AudioSink
        {
        public:
            Input(Canceller& owner, DWORD pid) : owner_(owner), pid_(pid) {}
            void Push(const float* data, uint32_t frames, int64_t timeUs, bool restart) override { owner_.Append(pid_, data, frames, timeUs, restart); }

        private:
            Canceller& owner_;
            DWORD pid_; // 0 = everything
        };

        void Append(DWORD pid, const float* data, uint32_t frames, int64_t timeUs, bool restart);
        void Search(Ref& ref, int64_t nowUs);
        void Check(Ref& ref, int64_t nowUs);
        /// How much of the app's sound over its frames [j0, j1) is in everything at an offset: 1 when it's all there,
        /// about 0 when it isn't. Compares changes from frame to frame, which pins the exact frame down.
        double Match(const Stream& app, int64_t j0, int64_t j1, int64_t offset) const;
        /// Both channels added, for frames [from, to) (which must be held).
        std::vector<float> Mono(const Stream& s, int64_t from, int64_t to) const;
        int64_t TimeToIndex(const Stream& s, int64_t timeUs) const;
        int64_t TimeOf(const Stream& s, int64_t index) const;

        const int rate_;
        std::unique_ptr<AudioSink> out_;
        Input everythingInput_;
        std::mutex lock_;
        Stream everything_;
        int64_t emitted_ = -1;          // next frame of everything to pass on
        bool restartOut_ = true;
        std::vector<float> outBuffer_;
        std::map<DWORD, std::unique_ptr<Ref>> refs_;
        std::map<DWORD, std::unique_ptr<Input>> inputs_;
    };

    enum class SourceKind { ProcessInclude, ProcessExclude, Microphone, RenderLoopback };

    // Legacy split flags request isolation but carry no initial, lifetime-bound
    // complementary plan. Refuse before touching an existing graph. Endpoint
    // graphs ignore dormant split preferences, as before.
    inline const char* IsolatedAudioGraphRefusal(bool endpointMode, bool splitChat, bool splitMusic)
    {
        return !endpointMode && (splitChat || splitMusic)
            ? "Application-isolated audio requires a qualified lifetime-bound complementary source plan."
            : nullptr;
    }

    // The legacy PID-only API has no process lifetime or generation evidence.
    // Only the ordinary Desktop request is admissible. Zero means remove all
    // legacy playback sources, including any already running Desktop source.
    inline DWORD LegacyDesktopExclusion(DWORD pid, bool hasProcessLists)
    {
        return !hasProcessLists && pid == GetCurrentProcessId() ? pid : 0;
    }

    inline bool AllowsProcessEndpointFallback(SourceKind kind, bool isolated, HRESULT result)
    {
        return !isolated && kind == SourceKind::ProcessExclude && FAILED(result);
    }

    // Only legacy Desktop excludes the recorder itself. An unstamped exclusion
    // of another app must never turn into a recording of that app on failure.
    inline bool AllowsDesktopEndpointFallback(SourceKind kind, DWORD pid, bool isolated, HRESULT result)
    {
        return AllowsProcessEndpointFallback(kind, isolated, result) && pid == GetCurrentProcessId();
    }

    // Holds the process object, not merely a PID. The expected creation
    // stamp must originate from the admitted plan, never from a late PID lookup.
    // This is a root-lifetime prerequisite, not proof of process-tree isolation.
    class ProcessAudioLease
    {
    public:
        ProcessAudioLease(DWORD pid, int64_t expectedStarted);
        ~ProcessAudioLease();
        ProcessAudioLease(const ProcessAudioLease&) = delete;
        ProcessAudioLease& operator=(const ProcessAudioLease&) = delete;
        bool Current() const;
        HANDLE Handle() const { return process_; }
    private:
        HANDLE process_ = nullptr;
        DWORD pid_;
        int64_t started_;
    };
    enum class AudioStage { Pending, Com, EndpointLookup, EndpointFlow, Activate, Initialize, Event, Start, Streaming, Read, Complete };

    float AudioPacketPeak(const float* samples, size_t count);
    struct AudioLevels { float peak, rms; };
    AudioLevels MeasureAudioLevels(const float* samples, size_t count);

    /// Whether Windows can capture single apps: build 19041 or later (Windows 10 2004+, Windows 11) and a process
    /// loopback stream of this process activates and initializes (checked once, nothing played). Without it,
    /// Desktop records everything the speakers play and the Chat and Music tracks stay silent.
    bool PerAppCaptureAvailable();
    // The product route follows Microsoft's documented minimum for
    // AUDIOCLIENT_PROCESS_LOOPBACK_PARAMS. Legacy probes keep their own gate.
    constexpr bool SupportsAppAudioBuild(int build) { return build >= 20348; }
    bool AppAudioAvailable();

    /// Process loopback streams are opened as 32-bit float 7.1 (as Kairos does: a stereo request from a 7.1
    /// device came out about 13 dB quieter) and folded to stereo with ITU-R BS.775 weights; LFE is dropped.
    constexpr int ProcessLoopbackChannels = 8;
    constexpr DWORD ProcessLoopbackChannelMask = 0x63F; // FL FR FC LFE BL BR SL SR
    void DownmixSurround71ToStereo(const float* surround, uint32_t frames, float* stereo);

    /// Tests: plays generated noise from this process and captures it through process loopback, including `pid`'s
    /// tree (0 = this process) or everything but it. Mirrored by CaptureEngine.ProcessLoopbackProbe.
    struct ProcessLoopbackProbe
    {
        int build, gate;
        HRESULT activate, initialize, start, read;
        int64_t packets, nonzeroPackets;
        float peak;
    };
    ProcessLoopbackProbe TestProcessLoopback(DWORD pid, bool include, int milliseconds, float amplitude);

    /// The default output's own sample rate, which per-app captures keep exactly when they're made at it.
    int DefaultOutputRate();

    // One registry per legacy graph. Explicit selections retain priority even
    // while disconnected or while their capture thread is waiting to retry.
    class LegacyMicEndpointClaims
    {
        struct CompareId
        {
            bool operator()(const std::wstring& left, const std::wstring& right) const
            {
                return _wcsicmp(left.c_str(), right.c_str()) < 0;
            }
        };
        using Ids = std::set<std::wstring, CompareId>;
    public:
        explicit LegacyMicEndpointClaims(const std::vector<std::wstring>& explicitIds)
            : explicitIds_(explicitIds.begin(), explicitIds.end()) {}

        class Lease
        {
        public:
            explicit Lease(LegacyMicEndpointClaims* claims) : claims_(claims) {}
            ~Lease()
            {
                if (!entry_) return;
                std::lock_guard guard(claims_->lock_);
                claims_->active_.erase(*entry_);
            }
            Lease(const Lease&) = delete;
            Lease& operator=(const Lease&) = delete;

            bool TryClaim(const std::wstring& resolvedId, bool useDefault)
            {
                if (!claims_) return true;
                if (entry_ || resolvedId.empty()) return false;
                std::lock_guard guard(claims_->lock_);
                if (useDefault && claims_->explicitIds_.find(resolvedId) != claims_->explicitIds_.end()) return false;
                const auto [entry, inserted] = claims_->active_.insert(resolvedId);
                if (inserted) entry_ = entry;
                return inserted;
            }
        private:
            LegacyMicEndpointClaims* const claims_;
            std::optional<Ids::iterator> entry_;
        };
    private:
        const Ids explicitIds_;
        std::mutex lock_;
        Ids active_;
    };

    /// One WASAPI capture stream at `rate` feeding a sink. Reconnects by itself if the device goes away.
    class AudioSource
    {
    public:
        AudioSource(SourceKind kind, DWORD pid, std::wstring deviceId, int rate, std::unique_ptr<AudioSink> sink, int track = -1,
            bool logSignal = false, DWORD testDurationMs = 0,
            std::optional<int64_t> isolatedProcessStarted = std::nullopt,
            std::shared_ptr<LegacyMicEndpointClaims> legacyMicClaims = {}, bool singleActivation = false);
        ~AudioSource();
        AudioSource(const AudioSource&) = delete;
        AudioSource& operator=(const AudioSource&) = delete;
        QcEndpointStatus Status() const;
        QcAudioSignal SignalStatus() const;
        /// Diagnostics: packet arrival minus the end of its capture timestamp (us): min, max, last.
        std::array<int64_t, 3> ArrivalLagUs() const
        {
            std::lock_guard guard(signalLock_);
            return { minLagUs_, maxLagUs_, lastLagUs_ };
        }
        void RequestStop() const { SetEvent(stop_); }
        bool TestFinished() const { return testFinished_.load(); }
        bool Streaming() const { return stage_ == AudioStage::Streaming && SUCCEEDED(error_) && !testFinished_ && ProcessCurrent(); }

    private:
        void Run();
        HRESULT CaptureOnce(ULONGLONG deadline, bool& receivedPacket);
        HRESULT CaptureStream(ULONGLONG deadline, bool& receivedPacket);
        bool ProcessCurrent() const { return !processLease_ || processLease_->Current(); }

        SourceKind kind_;
        DWORD pid_;
        std::wstring deviceId_;
        int rate_;
        std::unique_ptr<AudioSink> sink_;
        bool endpointFallbackLogged_ = false;
        const int track_;
        const bool logSignal_;
        const DWORD testDurationMs_;
        std::atomic<bool> testFinished_{ false };
        std::atomic<AudioStage> stage_{ AudioStage::Pending };
        std::atomic<HRESULT> error_{ S_OK };
        mutable std::mutex signalLock_;
        QcAudioSignal signal_{};
        int64_t lastPacketUs_ = 0, recentPeakUs_ = 0;
        int64_t minLagUs_ = INT64_MAX, maxLagUs_ = INT64_MIN, lastLagUs_ = 0;
        std::unique_ptr<ProcessAudioLease> processLease_;
        const std::shared_ptr<LegacyMicEndpointClaims> legacyMicClaims_;
        const bool singleActivation_;
        HANDLE stop_ = nullptr;
        std::thread thread_;
    };

    /// Tests: plays quiet noise from this process for a while, on the default output (returns at once).
    void PlayTestNoise(int milliseconds, float amplitude);

    /// AAC encoder for one track; turns mixed float samples into packets.
    class AudioEncoder
    {
    public:
        AudioEncoder() = default;
        ~AudioEncoder();
        bool Open(int bitrateKbps, std::string& error);
        /// Encodes interleaved stereo samples; calls sink(packet) for each packet produced.
        template <typename Sink> void Encode(const std::vector<float>& samples, Sink&& sink);
        const AVCodecContext* Context() const { return ctx_; }

    private:
        void EncodeFrame(AVFrame* frame);
        AVCodecContext* ctx_ = nullptr;
        AVFrame* frame_ = nullptr;
        AVPacket* packet_ = nullptr;
        std::vector<float> pending_;
        int64_t nextPts_ = 0;
        std::vector<AVPacket*> produced_;
    };

    template <typename Sink>
    void AudioEncoder::Encode(const std::vector<float>& samples, Sink&& sink)
    {
        pending_.insert(pending_.end(), samples.begin(), samples.end());
        const int frameSize = ctx_->frame_size;
        size_t offset = 0;
        while (pending_.size() - offset >= static_cast<size_t>(frameSize * Channels))
        {
            if (av_frame_make_writable(frame_) < 0) break;
            auto* left = reinterpret_cast<float*>(frame_->data[0]);
            auto* right = reinterpret_cast<float*>(frame_->data[1]);
            const float* src = pending_.data() + offset;
            for (int i = 0; i < frameSize; i++)
            {
                left[i] = src[i * 2];
                right[i] = src[i * 2 + 1];
            }
            frame_->pts = nextPts_;
            nextPts_ += frameSize;
            offset += static_cast<size_t>(frameSize * Channels);
            EncodeFrame(frame_);
            for (AVPacket* p : produced_) sink(p);
            produced_.clear();
        }
        pending_.erase(pending_.begin(), pending_.begin() + static_cast<std::ptrdiff_t>(offset));
    }
}
