// Replay-buffer recorder: GPU screen capture + encode, audio tracks, packets kept in RAM, saved on demand.
#pragma once

#include <array>

#include "Audio.h"
#include "AppAudio.h"
#include "ObsContentSnapshot.h"
#include "QcGameWindow.h"
#include "DiscordSource.h"
#include "VoiceTap.h"
#include "RecordingSink.h"
#include <deque>
#include <map>
#include <memory>
#include <shared_mutex>

struct QcCameraLayout;
namespace qc { enum class CameraConfiguration : int; class ObsTransportLease; }

extern "C"
{
    // Layouts are mirrored in Muninn/Recording/CaptureEngine.cs.
    struct QcConfig
    {
        const wchar_t* monitorDevice;   // e.g. \\.\DISPLAY1
        int fps;
        int outWidth;                   // 0 = the recorded area's native size
        int outHeight;
        int aspectWidth, aspectHeight;  // record only the centered part with this shape (0 = the whole monitor)
        const char* encoder;            // FFmpeg encoder name, e.g. av1_amf
        int videoKbps;
        int audioKbps;
        int bufferSeconds;
        int captureCursor;
        int splitChat;                  // separate Chat track
        int splitMusic;                 // separate Music track
        int micCount;                   // microphones to record (0 = none)
        const wchar_t* const* micDeviceIds; // one per microphone, null/empty for the default microphone
        const wchar_t* const* micTitles;    // one per microphone, its track's title when each has its own
        int micSeparate;                // each microphone on its own track instead of all on one Mic track
    };

    struct QcStats
    {
        int running;
        int width;
        int height;
        double fps;
        int64_t bufferBytes;
        double bufferSeconds;
        int64_t droppedFrames;
    };

    struct QcReplayMemoryStats
    {
        int64_t videoPayloadBytes, audioPayloadBytes, videoPackets, audioPackets;
        int64_t retainedSpanUs, videoSpanUs, referencedBufferBytes, sideDataBytes;
    };
    constexpr int GameWindowGraphicsBackend = 6;
    constexpr int GameDisplayFallbackBackend = 7;
    constexpr int ObsGameBackend = 8;

    struct QcVideoOptions
    {
        int backend; // 0 = legacy Auto, 1 = DDA, 2 = WGC, 3 = monitor-only DDA, 4 = monitor-only WGC, 5 = Discord DWM, 6 = fixed HWND WGC, 7 = authorized game-display DDA fallback
        int nvencPreset; // 0 = p4, 1 = p3, 2 = p2
        int diagnostics;
    };

struct QcReplayPosition
    {
        int64_t session, eventUs, frameUs, sequence, firstSequence, source;
    };

    // Fixed-window Graphics Capture only. quietUs: time since its last real frame while the worker keeps
    // verifying the window, -1 when that cannot be vouched for. retainedUs: decodable video of this
    // source still in memory, -1 for none. Status only: never a permission to save or mark.
    struct QcWindowCaptureStatus
    {
        int64_t session, source, frames, quietUs, retainedUs;
    };
    static_assert(sizeof(QcWindowCaptureStatus) == 40, "QcWindowCaptureStatus layout is part of the managed ABI.");

    struct QcReplaySpan
    {
        int64_t firstUs, lastUs, availableUs, durationUs, firstSource, lastSource;
    };

    struct QcReplayAnchor
    {
        int64_t sequence, offsetUs;
    };

    struct QcReplayVideo
    {
        int width, height, fpsNumerator, fpsDenominator;
    };

    struct QcEndpointStatus
    {
        int flow, stage, error, mixRate, mixChannels, captureRate;
        int64_t packets, millisecondsSincePacket;
        float lastPacketPeak;
    };

    struct QcOutput
    {
        int adapter;
        int output;
        int left, top, right, bottom;
        wchar_t deviceName[32];
        wchar_t adapterName[128];
    };

    struct QcAudioDevice
    {
        wchar_t id[256];
        wchar_t name[256];
        int isDefault;
    };

    struct QcEndpointTrack
    {
        int flow;                       // eRender or eCapture
        const wchar_t* deviceId;
        const wchar_t* title;
    };

    using QcEndpointCallback = void(__stdcall*)(int flow, const wchar_t* id, const wchar_t* name, int isDefault);
}

namespace qc
{
    std::string DisplayDiagnostics();

    // The default listening mix has its own encoder. Keep every raw stem intact.
    // Deterministic soft knee, unlike a hard clamp which creates its own crackle.
    float SoftLimitPlaybackSample(float value);
    /// Encoded packets of all streams for the last N seconds.
    class PacketRing
    {
    public:
        struct Entry
        {
            AVPacket* packet;
            int stream;
            int64_t timeUs;
            bool key;
            int64_t sequence;
            int64_t source;
            std::shared_ptr<const DiscordFrameLayout> discordLayout;
            bool heldWindowFrame = false; // contributes to playback, never a live marker
        };

        static constexpr int MaxAudioStreams = 17;
        // At most the packet containing the video start and its predecessor.
        using AudioHistory = std::array<std::array<Entry, 2>, MaxAudioStreams>;

        explicit PacketRing(int64_t windowUs) : windowUs_(windowUs) {}
        ~PacketRing() { Clear(); }

        void Push(AVPacket* packet, int stream, int64_t timeUs, bool key, int64_t source = 0,
            std::shared_ptr<const DiscordFrameLayout> discordLayout = {}, bool keepWindowAudio = false,
            bool heldWindowFrame = false);
        bool VideoThrough(int64_t timeUs);
        /// New packet references, aligned to a keyframe. Bounded requests round the start forward.
        std::vector<Entry> Snapshot(int64_t fromUs, int64_t toUs, int64_t& startUs,
            QcReplaySpan* span = nullptr, QcReplayAnchor* anchors = nullptr, int count = 0,
            int64_t boundedFrameUs = 0, bool* shortenedAtSessionStart = nullptr, int64_t requiredSource = 0,
            AudioHistory* audioHistory = nullptr);
        void Position(QcReplayPosition& position, int64_t* sourceStartUs = nullptr, int64_t* retainedStartUs = nullptr);
        // Saving retained video is not a live-frame marker. Only the current
        // decodable source is eligible; the caller retains authorization checks.
        void RetainedPosition(QcReplayPosition& position, int64_t* sourceStartUs, int64_t* retainedStartUs = nullptr);
        void Stats(int64_t& bytes, double& seconds);
        bool TryMemoryStats(QcReplayMemoryStats& stats);
        void Clear();

    private:
        std::mutex lock_;
        std::deque<Entry> entries_;
        int64_t bytes_ = 0;
        int64_t windowUs_;
        int64_t newestVideoUs_ = -1;
        int64_t latestSource_ = 0;
        int64_t sourceFirstKeyUs_ = -1;
        bool sourceFirstKeyStartsSession_ = false;
        int64_t newestAudioUs_ = -1;
        int64_t nextWindowTrimUs_ = 0;
        int64_t sequence_ = 0; // keep increasing even when incompatible video clears the ring
    };

    /// Codec parameters of one output stream, captured once its encoder is open.
    struct StreamInfo
    {
        AVCodecParameters* params = nullptr;
        AVRational timeBase{ 1, 1 };
        std::string title;
        ~StreamInfo() { avcodec_parameters_free(&params); }
    };

    class Engine
    {
    public:
        Engine(const QcConfig& config, bool endpointMode, const QcEndpointTrack* endpoints, int endpointCount,
            QcVideoOptions video, const wchar_t* displayIdentity, const QcGameWindow* game,
            const QcGameWindow* companion = nullptr, int companionCount = 0, HWND companionMain = nullptr,
            const QcDiscordConfig* discord = nullptr, std::shared_ptr<ObsTransportLease> obsLease = nullptr,
            AppAudioPlan apps = {});
        static bool CheckAppAudio(const AppAudioPlan& apps);
        bool AppAudioCurrent() const;
        bool UpdateMixer(int64_t id, const MixerSource* sources, int count);
        int64_t AudioSession() const;
        // 0 rejects a stale graph, 1 applies, 2 lacks a requested track, 3 mutes all.
        int ReplaceAudio(int64_t session, int mode, const QcEndpointTrack* endpoints, int count,
            const QcAppAudioV1* roots, int rootCount);
        static bool TestAudioReplace(std::shared_ptr<RecordingSink> recording = {});
        ~Engine();
        static int DisplayAdapterIndex(const wchar_t* device);
        bool Start(std::string& error, bool& windowUnavailable);
        // The API writer closes capture before draining saves and destroying the graph.
        void RequestStop();
        /// Desktop records everything but `desktopExclude`'s process tree (nothing when that is 0) plus the trees of
        /// `desktopInclude`, less the sound of `desktopSubtract`'s trees (some of the Chat and Music processes), taken
        /// out sample for sample. Chat and Music record their processes' trees.
        void SetAudioProcesses(DWORD desktopExclude, const std::vector<DWORD>& desktopInclude,
            const std::vector<DWORD>& chat, const std::vector<DWORD>& music, const std::vector<DWORD>& desktopSubtract);
        /// Exact packet-proof ownership: identity of the file this save's CREATE_NEW handle
        /// created (status 1), never a later path lookup. 0 none, 2 refused occupant,
        /// 3 discarded through the exact identity, 4 created but not removable.
        struct ProofOwnership
        {
            int32_t status = 0;
            uint32_t reserved = 0;
            uint64_t volumeSerial = 0;
            uint64_t fileIdLow = 0;
            uint64_t fileIdHigh = 0;
            int64_t bytes = 0;
        };
        // Per-save metadata only; existing native callers default to upstream.
        enum class MetadataProfile : int32_t { Legacy = 0, Muninn = 1 };
        bool Save(const std::wstring& path, int seconds, const std::wstring& title, std::string& error,
            QcReplaySpan* span = nullptr, QcReplayAnchor* anchors = nullptr, int count = 0, int64_t requestUs = -1,
            QcReplayVideo* savedVideo = nullptr, int64_t requestedFromUs = -1,
            bool* shortenedAtSessionStart = nullptr, int64_t requiredSource = 0, bool roundStartForward = false,
            const wchar_t* packetProof = nullptr, ProofOwnership* proofOwnership = nullptr,
            MetadataProfile metadata = MetadataProfile::Legacy);
        /// Starts an explicit recording of the CURRENT authorized capture epoch (session and source must still match).
        /// The returned sink only receives packets of that epoch; it never starts capture or widens it.
        std::shared_ptr<RecordingSink> StartRecording(RecordingSink::Options options, std::string& error);
        /// Waits (bounded, like Save) until every audio track has encoded up to now, so a stop keeps the audio tail.
        void AwaitAudioTail(RecordingSink& sink);
        void GetReplayPosition(QcReplayPosition& position, int64_t* sourceStartUs = nullptr, int64_t* retainedStartUs = nullptr,
            int64_t requestClockUs = -1, bool forSave = false);
        bool IsDiscordReplayEpochCurrent(int64_t session, int64_t source) const;
        bool IsDesktopPublicationEpochCurrent(int64_t session, int64_t source) const;
        void GetStats(QcStats& stats);
        bool TryReplayMemoryStats(QcReplayMemoryStats& stats);
        bool TryObsContentHealth(QcObsContentHealth& health);
        int GetEndpointStatus(QcEndpointStatus* statuses, int capacity) const;
        int GetAudioSignals(QcAudioSignal* signals, int capacity) const;
        std::string VideoDiagnostics();
        /// Starts capture again on the next frame (the display changed; the old capture may be stale).
        void RequestRebuild();
        bool VideoSourceLost() const;
        bool ReplaySourceLost() const;
        int VideoSourceLoss() const;
        void SetGameWindowGrace(int seconds);
        bool HasVideoOutput() const;
        static bool TestAuthorizedVideoInvalidation(int backend, bool stall);
        static int TestStillRepeat();
        bool GetWindowCaptureStatus(QcWindowCaptureStatus& status) const;
        bool MayProbeQuietWindow(const QcGameWindow& owner, int64_t session, int64_t source) const;
        static int TestQuietWindowCapture();
        static bool TestStoppedReplayOwnership();
        static bool TestDiscordReplayLayout(const std::wstring& inputPath, const std::wstring& outputPath,
            const wchar_t* secondOutput = nullptr, const wchar_t* firstProof = nullptr, const wchar_t* secondProof = nullptr,
            MetadataProfile metadata = MetadataProfile::Legacy);
        /// Records `window` (a game's) instead of the monitor, at this size and bitrate; null goes back to the monitor.
        void SetCaptureWindow(HWND window, int width, int height, int videoKbps);
        bool UpdateCompanionWindows(const QcGameWindow* windows, int count, HWND main);
        bool GetDiscordLayout(QcDiscordLayout& layout) const;
        CameraConfiguration ConfigureCamera(std::wstring device, bool enabled, bool visible, const QcCameraLayout& layout);
        int ReadCameraPreview(uint8_t* destination, int capacity, int* info);
        int OpenRecordingPreview(int64_t token);
        int DismissRecordingPreview(int64_t token);
        int ReadRecordingPreview(int64_t token, uint8_t* destination, int capacity, int* info);
        void ReleaseRecordingPreview(int64_t token);
        static bool TestRecordingPreview();
        /// Tests: makes the capture thread hang for this long, as a stuck capture call would.
        void TestFreezeVideo(int ms);
        /// Tests: for this long the source yields no new frames (0 ends it), as an unchanging display would.
        void TestQuietVideo(int ms);
        /// Tests: counts keyframes smaller than this as a flat picture (0 = the normal limit).
        void TestFlatBelow(int bytes);
        /// Tests: where a subtracted process's sound was found in Desktop's capture, or INT64_MIN while it isn't.
        int64_t TestSubtractOffset(DWORD pid) { return canceller_ ? canceller_->OffsetOf(pid) : INT64_MIN; }
        /// Tests only: arms the next Engine for an endpoint-free graph whose stems ("Game", "Chat", "Music", in this
        /// order) are strict process-loopback INCLUDE captures of generated fixture processes, bound to their creation
        /// stamps. Never a system, endpoint or microphone capture. One-shot (taken by the next Engine), stale after
        /// 30 s, and refused by any graph with endpoints, legacy routing or a companion. count 0 disarms.
        static bool ArmFixtureAudio(const uint32_t* pids, const int64_t* started, int count);
        /// Tests only: source-free check of the arming rules above (no engine, audio activation or process access).
        static bool TestFixtureAudioArming();
        /// The selected microphone track the voice listener may copy, or -1 when no microphone is recorded.
        int VoiceTrack() const { return voiceTrack_; }
        VoiceTap& Voice() { return voiceTap_; }

        struct Shared;
#ifdef QC_REPLAY_STOP_FIXTURE
        std::shared_ptr<Shared> ReplayStopState() const { return shared_; }
#endif

    private:
        void AudioLoop();
        void WatchLoop();
        void RestartVideo();

        std::shared_ptr<Shared> shared_;
        std::wstring monitor_;
        bool splitChat_, splitMusic_, micSeparate_, endpointMode_;
        int audioKbps_;

        struct Endpoint
        {
            SourceKind kind;
            std::wstring deviceId;      // empty = the default microphone
            std::string title;
        };
        std::vector<Endpoint> mics_, endpoints_;
        std::vector<int> EndpointSlots(const QcEndpointTrack* endpoints, int count) const;

        // Audio tracks are Desktop, then Chat and Music when enabled, then one Mic track or one per microphone.
        struct Track
        {
            std::string title;
            std::unique_ptr<TrackMixer> mixer;
            AudioEncoder encoder;
            std::atomic<int64_t> encodedPackets{ 0 };
            std::atomic<int64_t> lastEncodedUs{ -1 };
        };
        std::vector<std::unique_ptr<Track>> tracks_;
        AudioEncoder playbackMixEncoder_;
        std::atomic<int64_t> lastMixUs_{ -1 };
        bool hybridAudio_ = false;
        int chatTrack_ = -1, musicTrack_ = -1;
        std::atomic<int> voiceTrack_{ -1 };
        VoiceTap voiceTap_;

        // App capture streams by what they record. When the apps change, only the streams that differ are
        // stopped or started, so the other tracks keep recording without a gap.
        struct SourceKey
        {
            SourceKind kind;
            DWORD pid;
            int track;
            bool subtract;              // also goes to Desktop's subtraction (everything, or an app taken out of it)
            auto operator<=>(const SourceKey&) const = default;
        };
        mutable std::mutex sourcesLock_;
        bool audioMuted_ = false;
        size_t expectedAppSources_ = 0;
        // Taking apps out of Desktop works at the output's own rate, where their sound is identical in every capture.
        int nativeRate_ = SampleRate;
        std::unique_ptr<Canceller> canceller_;
        std::map<SourceKey, std::unique_ptr<AudioSource>> sources_;
        std::vector<std::unique_ptr<AudioSource>> endpointSources_;
        const AppAudioPlan apps_;
        std::map<MixerSource,std::unique_ptr<AudioSource>> mixerSources_;

        // Generated fixture stems taken from ArmFixtureAudio at construction (tests only).
        struct FixtureStem
        {
            DWORD pid = 0;
            int64_t started = 0;
            int track = -1;
        };
        std::vector<FixtureStem> fixtureStems_;
        bool fixtureArmed_ = false;
        static bool TakeArmedFixtureAudio(std::vector<FixtureStem>& stems, ULONGLONG now);

        std::mutex videoRestartLock_;
        std::thread videoThread_, audioThread_, watchThread_;
    };

    int EnumOutputs(QcOutput* outputs, int max);
    int EnumMicrophones(QcAudioDevice* devices, int max);
    bool EnumAudioEndpoints(QcEndpointCallback callback);
}
