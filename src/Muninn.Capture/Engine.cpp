#include "GroupCapture.h"
#include "Engine.h"
#include "ObsTransportLease.h"
#include "ObsConsumerPacing.h"
#include "ObsContentSampler.h"
#include "GpuScale.h"
#include "QuickSyncFrames.h"
#include "RecordingPreviewTap.h"
#include "CameraOverlay.h"
#include "ReplayUnion.h"
#include "RecordingSink.h"
#ifdef QC_REPLAY_STOP_FIXTURE
#include "../../tests/Native/ReplayStopFixture.h"
#endif

#include <dxgi1_2.h>
#include <dwmapi.h>
#include <timeapi.h>
#include <tlhelp32.h>
#include <algorithm>
#include <atomic>
#include <cmath>
#include <condition_variable>
#include <ctime>
#include <cstring>
#include <limits>
#include <locale>
#include <set>
#include <sstream>

extern "C" {
#include <libavcodec/bsf.h>
#include <libavutil/time.h>
}

namespace qc
{
    // Preserve ordinary sample values, compress only peaks above -1.9 dBFS.
    // The derivative is continuous at the knee. Finite output stays below full scale.
    float SoftLimitPlaybackSample(float value)
    {
        if (!std::isfinite(value)) return 0.f;
        constexpr float knee = 0.8f;
        const float peak = std::abs(value);
        if (peak <= knee) return value;
        return std::copysign(knee + (1.f - knee) *
            std::tanh((peak - knee) / (1.f - knee)), value);
    }

    static std::atomic<int> authorizedVideoWorkers{ 0 };
    // ---------------------------------------------------------------------------------------------
    // PacketRing
    // ---------------------------------------------------------------------------------------------

    void PacketRing::Push(AVPacket* packet, int stream, int64_t timeUs, bool key, int64_t source,
        std::shared_ptr<const DiscordFrameLayout> discordLayout, bool keepWindowAudio, bool heldWindowFrame)
    {
        std::lock_guard guard(lock_);
        entries_.push_back({ packet, stream, timeUs, key, stream == 0 ? ++sequence_ : 0, source,
            std::move(discordLayout), heldWindowFrame });
        bytes_ += packet->size;
        if (stream == 0)
        {
            newestVideoUs_ = std::max(newestVideoUs_, timeUs);
            if (source != latestSource_)
            {
                latestSource_ = source;
                sourceFirstKeyUs_ = -1;
            }
            // Keep the epoch boundary even after its first keyframe ages out.
            if (key && sourceFirstKeyUs_ < 0)
            {
                sourceFirstKeyUs_ = timeUs;
                sourceFirstKeyStartsSession_ = sequence_ == 1;
            }
        }
        else newestAudioUs_ = std::max(newestAudioUs_, timeUs);
        // Keep a little more than the window so a keyframe at or before its start is always there.
        // Without video (not started yet or invalidated) audio alone must still stay bounded.
        const int64_t reference = newestVideoUs_ >= 0 ? newestVideoUs_ : newestAudioUs_;
        int64_t cutoff = reference - windowUs_ - 2000000;
        while (!entries_.empty() && entries_.front().timeUs < cutoff)
        {
            bytes_ -= entries_.front().packet->size;
            av_packet_free(&entries_.front().packet);
            entries_.pop_front();
        }
        // Video that stalls after its first frames pins the reference above, so audio would otherwise grow
        // without bound. Audio older than its own window plus slack can never be part of a replay that
        // ends at the newest audio, so trim it independently. Video and keyframes are left untouched.
        if (stream != 0 && newestVideoUs_ >= 0 && newestAudioUs_ - newestVideoUs_ > 2000000)
        {
            // Batch the scan across audio tracks while the picture is stationary.
            if (keepWindowAudio && newestAudioUs_ < nextWindowTrimUs_) return;
            if (keepWindowAudio) nextWindowTrimUs_ = newestAudioUs_ + 250'000;
            const int64_t audioCutoff = newestAudioUs_ - windowUs_ - 2000000;
            std::erase_if(entries_, [&](Entry& entry)
            {
                // A quiet window can still save the earlier picture. Keep its matching
                // audio plus the rolling tail for resume, never the entire idle gap.
                if (entry.stream == 0 || entry.timeUs >= audioCutoff ||
                    (keepWindowAudio && entry.timeUs >= cutoff && entry.timeUs <= newestVideoUs_)) return false;
                bytes_ -= entry.packet->size;
                av_packet_free(&entry.packet);
                return true;
            });
        }
    }

    bool PacketRing::VideoThrough(int64_t timeUs)
    {
        std::lock_guard guard(lock_);
        return newestVideoUs_ >= timeUs;
    }

    void PacketRing::Position(QcReplayPosition& position, int64_t* sourceStartUs, int64_t* retainedStartUs)
    {
        std::lock_guard guard(lock_);
        if (sourceStartUs) *sourceStartUs = -1;
        if (retainedStartUs) *retainedStartUs = -1;
        // A marker represents the latest already encoded picture. Do not attach a new action to a frozen source.
        if (newestVideoUs_ < 0 || position.eventUs - newestVideoUs_ > 250'000) return;
        for (const auto& e : entries_)
            if (e.stream == 0 && e.key) { position.firstSequence = e.sequence; break; }
        if (!position.firstSequence) return;
        for (auto it = entries_.rbegin(); it != entries_.rend(); ++it)
            if (it->stream == 0 && !it->heldWindowFrame && it->timeUs <= position.eventUs &&
                position.eventUs - it->timeUs <= 250'000)
            {
                position.sequence = it->sequence;
                position.frameUs = it->timeUs;
                position.source = it->source;
                if (sourceStartUs && it->source == latestSource_) *sourceStartUs = sourceFirstKeyUs_;
                if (retainedStartUs && it->source == latestSource_)
                    for (const auto& entry : entries_)
                        if (entry.stream == 0 && entry.key && entry.source == latestSource_ &&
                            entry.timeUs < position.frameUs &&
                            (*retainedStartUs < 0 || entry.timeUs < *retainedStartUs))
                            *retainedStartUs = entry.timeUs;
                break;
            }
    }

    void PacketRing::RetainedPosition(QcReplayPosition& position, int64_t* sourceStartUs, int64_t* retainedStartUs)
    {
        std::lock_guard guard(lock_);
        *sourceStartUs = -1;
        if (retainedStartUs) *retainedStartUs = -1;
        if (latestSource_ <= 0 || sourceFirstKeyUs_ < 0) return;
        // Select only packets in the active epoch, at or before the request.
        // Require a retained keyframe strictly before the final video frame.
        // Do not create a false marker at the current time or extend video to it.
        int64_t end = -1, sequence = 0;
        for (auto it = entries_.rbegin(); it != entries_.rend(); ++it)
            if (it->stream == 0 && it->source == latestSource_ &&
                it->timeUs <= position.eventUs && it->timeUs > end)
            {
                end = it->timeUs;
                sequence = it->sequence;
            }
        if (!sequence) return;
        for (const auto& entry : entries_)
        {
            if (entry.stream != 0 || entry.source != latestSource_ ||
                !entry.key || entry.timeUs >= end) continue;
            position.firstSequence = entry.sequence;
            position.sequence = sequence;
            position.frameUs = end;
            position.source = latestSource_;
            *sourceStartUs = sourceFirstKeyUs_;
            if (retainedStartUs)
                for (const auto& key : entries_)
                    if (key.stream == 0 && key.key && key.source == latestSource_ && key.timeUs < end &&
                        (*retainedStartUs < 0 || key.timeUs < *retainedStartUs))
                        *retainedStartUs = key.timeUs;
            return;
        }
    }

    std::vector<PacketRing::Entry> PacketRing::Snapshot(int64_t fromUs, int64_t toUs, int64_t& startUs,
        QcReplaySpan* span, QcReplayAnchor* anchors, int count, int64_t boundedFrameUs,
        bool* shortenedAtSessionStart, int64_t requiredSource, AudioHistory* audioHistory)
    {
        std::lock_guard guard(lock_);
        if (requiredSource && (requiredSource != latestSource_ || sourceFirstKeyUs_ < 0)) return {};
        if (boundedFrameUs > 0) fromUs = std::max(fromUs, toUs - windowUs_);
        int64_t firstKey = -1, start = -1, firstKeyInRange = -1, latest = -1;
        bool firstKeyStartsSession = false;
        for (const auto& e : entries_)
        {
            if (e.stream != 0 || e.timeUs > toUs || (requiredSource && e.source != requiredSource)) continue;
            latest = std::max(latest, e.timeUs);
            if (!e.key) continue;
            if (firstKey < 0 || e.timeUs < firstKey)
            {
                firstKey = e.timeUs;
                // Only the initial graph's first video packet proves startup.
                // Packet sequence keeps increasing across eviction and clears.
                firstKeyStartsSession = e.sequence == 1 && e.source == 1;
            }
            if (e.timeUs <= fromUs) start = std::max(start, e.timeUs);
            if (e.timeUs >= fromUs && (firstKeyInRange < 0 || e.timeUs < firstKeyInRange)) firstKeyInRange = e.timeUs;
        }
        if (boundedFrameUs > 0) start = firstKeyInRange;
        else if (start < 0) start = firstKey;
        std::vector<Entry> result;
        startUs = start;
        if (shortenedAtSessionStart)
            *shortenedAtSessionStart = fromUs == 0 && start > 0 && start == firstKey && firstKeyStartsSession;
        if (start < 0 || (boundedFrameUs > 0 && latest < fromUs)) return result;
        if (boundedFrameUs > 0) toUs = std::min(toUs, latest + boundedFrameUs);
        if (requiredSource && std::any_of(entries_.begin(), entries_.end(), [&](const Entry& entry) {
            return entry.stream == 0 && entry.timeUs >= start && entry.timeUs <= toUs && entry.source != requiredSource;
        })) return {};
        // A partial snapshot would silently drop media; release it and report nothing retained.
        auto release = [&] { for (auto& copied : result) av_packet_free(&copied.packet); result.clear(); };
        std::map<int64_t, int64_t> offsets;
        AudioHistory retained{};
        try
        {
            for (int i = 0; i < count; ++i) offsets.emplace(anchors[i].sequence, -1);
            result.reserve(entries_.size());
        }
        catch (const std::bad_alloc&) { startUs = -1; return result; }
        if (span) *span = { start, start, latest - firstKey, -1, 0, 0 };
        for (const auto& e : entries_)
        {
            if (e.timeUs >= start && e.timeUs <= toUs)
            {
                AVPacket* clone = av_packet_clone(e.packet);
                if (!clone) { release(); return result; }
                try { result.push_back({ clone, e.stream, e.timeUs, e.key, e.sequence, e.source, e.discordLayout, e.heldWindowFrame }); }
                catch (const std::bad_alloc&) { av_packet_free(&clone); release(); return result; }
                if (!span || e.stream != 0) continue;
                if (e.timeUs == start && e.key && !span->firstSource) span->firstSource = e.source;
                if (e.timeUs >= span->lastUs)
                {
                    span->lastUs = e.timeUs;
                    span->lastSource = e.source;
                }
                if (auto offset = offsets.find(e.sequence); offset != offsets.end()) offset->second = e.timeUs - start;
            }
            else if (audioHistory && e.timeUs < start && e.stream > 0 && e.stream <= MaxAudioStreams &&
                (sourceFirstKeyStartsSession_ || e.timeUs >= sourceFirstKeyUs_))
            {
                auto& history = retained[e.stream - 1];
                // Capture submits each audio stream in encoder order.
                history[0] = history[1];
                history[1] = e;
            }
        }
        if (audioHistory)
            for (size_t s = 0; s < retained.size(); ++s)
                for (size_t i = 0; i < retained[s].size(); ++i)
                {
                    auto e = retained[s][i];
                    if (e.packet) e.packet = av_packet_clone(e.packet);
                    (*audioHistory)[s][i] = e;
                }
        for (int i = 0; i < count; ++i) anchors[i].offsetUs = offsets.at(anchors[i].sequence);
        return result;
    }

    void PacketRing::Stats(int64_t& bytes, double& seconds)
    {
        std::lock_guard guard(lock_);
        bytes = bytes_;
        int64_t oldest = -1;
        for (const auto& e : entries_)
            if (e.stream == 0) { oldest = e.timeUs; break; }
        seconds = oldest < 0 ? 0 : std::min<double>((newestVideoUs_ - oldest) / 1e6, windowUs_ / 1e6);
    }

    bool PacketRing::TryMemoryStats(QcReplayMemoryStats& stats)
    {
        std::unique_lock guard(lock_, std::try_to_lock);
        if (!guard) return false;
        stats = {};
        int64_t firstUs = INT64_MAX, lastUs = INT64_MIN, firstVideoUs = INT64_MAX;
        for (const auto& e : entries_)
        {
            const AVPacket& packet = *e.packet;
            firstUs = std::min(firstUs, e.timeUs);
            lastUs = std::max(lastUs, e.timeUs);
            if (e.stream == 0)
            {
                ++stats.videoPackets;
                stats.videoPayloadBytes += packet.size;
                firstVideoUs = std::min(firstVideoUs, e.timeUs);
            }
            else
            {
                ++stats.audioPackets;
                stats.audioPayloadBytes += packet.size;
            }
            if (packet.buf) stats.referencedBufferBytes += packet.buf->size;
            for (int i = 0; i < packet.side_data_elems; ++i)
                stats.sideDataBytes += packet.side_data[i].size;
        }
        if (!entries_.empty()) stats.retainedSpanUs = lastUs - firstUs;
        if (stats.videoPackets) stats.videoSpanUs = newestVideoUs_ - firstVideoUs;
        return true;
    }

    void PacketRing::Clear()
    {
        std::lock_guard guard(lock_);
        for (auto& e : entries_) av_packet_free(&e.packet);
        entries_.clear();
        bytes_ = 0;
        newestVideoUs_ = -1;
        latestSource_ = 0;
        sourceFirstKeyUs_ = -1;
        sourceFirstKeyStartsSession_ = false;
        newestAudioUs_ = -1;
        nextWindowTrimUs_ = 0;
    }

    // ---------------------------------------------------------------------------------------------
    // Monitors
    // ---------------------------------------------------------------------------------------------

    namespace
    {
        struct PhysicalDpi
        {
            DPI_AWARENESS_CONTEXT previous = SetThreadDpiAwarenessContext(DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2);
            ~PhysicalDpi() { if (previous) SetThreadDpiAwarenessContext(previous); }
        };

        RECT PhysicalBounds(const DXGI_OUTPUT_DESC& output)
        {
            DEVMODEW mode{};
            mode.dmSize = sizeof mode;
            if (EnumDisplaySettingsW(output.DeviceName, ENUM_CURRENT_SETTINGS, &mode) && mode.dmPelsWidth && mode.dmPelsHeight)
                return { mode.dmPosition.x, mode.dmPosition.y,
                    mode.dmPosition.x + static_cast<LONG>(mode.dmPelsWidth), mode.dmPosition.y + static_cast<LONG>(mode.dmPelsHeight) };
            return output.DesktopCoordinates;
        }
    }

    int EnumOutputs(QcOutput* outputs, int max)
    {
        IDXGIFactory1* factory = nullptr;
        if (FAILED(CreateDXGIFactory1(__uuidof(IDXGIFactory1), reinterpret_cast<void**>(&factory)))) return 0;
        int count = 0;
        IDXGIAdapter1* adapter = nullptr;
        for (UINT a = 0; factory->EnumAdapters1(a, &adapter) != DXGI_ERROR_NOT_FOUND; a++)
        {
            DXGI_ADAPTER_DESC1 ad{};
            adapter->GetDesc1(&ad);
            IDXGIOutput* output = nullptr;
            for (UINT o = 0; adapter->EnumOutputs(o, &output) != DXGI_ERROR_NOT_FOUND; o++)
            {
                DXGI_OUTPUT_DESC od{};
                HRESULT result = output->GetDesc(&od);
                output->Release();
                if (FAILED(result) || !od.AttachedToDesktop) continue;
                RECT bounds = PhysicalBounds(od);
                if (count < max && outputs)
                {
                    QcOutput& q = outputs[count];
                    q.adapter = static_cast<int>(a);
                    q.output = static_cast<int>(o);
                    q.left = bounds.left;
                    q.top = bounds.top;
                    q.right = bounds.right;
                    q.bottom = bounds.bottom;
                    wcsncpy_s(q.deviceName, od.DeviceName, _TRUNCATE);
                    wcsncpy_s(q.adapterName, ad.Description, _TRUNCATE);
                }
                count++;
            }
            adapter->Release();
        }
        factory->Release();
        return count;
    }

    std::string DisplayDiagnostics()
    {
        std::string result;
        IDXGIFactory1* factory = nullptr;
        if (FAILED(CreateDXGIFactory1(IID_PPV_ARGS(&factory)))) return "DXGI unavailable";
        IDXGIAdapter1* adapter = nullptr;
        for (UINT a = 0; factory->EnumAdapters1(a, &adapter) == S_OK; a++)
        {
            IDXGIOutput* output = nullptr;
            for (UINT o = 0; adapter->EnumOutputs(o, &output) == S_OK; o++)
            {
                DXGI_OUTPUT_DESC raw{};
                HRESULT hr = output->GetDesc(&raw);
                output->Release();
                if (FAILED(hr) || !raw.AttachedToDesktop) continue;
                RECT bounds = PhysicalBounds(raw);
                int scale = 0;
                if (HMODULE shcore = LoadLibraryExW(L"shcore.dll", nullptr, LOAD_LIBRARY_SEARCH_SYSTEM32))
                {
                    using GetScale = HRESULT(WINAPI*)(HMONITOR, int*);
                    if (auto getScale = reinterpret_cast<GetScale>(GetProcAddress(shcore, "GetScaleFactorForMonitor"))) getScale(raw.Monitor, &scale);
                    FreeLibrary(shcore);
                }
                char line[256];
                snprintf(line, sizeof line, " | DXGI caller %ldx%ld; EnumDisplaySettings %ldx%ld at %ld,%ld; monitor scale %d%%; system DPI %u\n",
                    raw.DesktopCoordinates.right - raw.DesktopCoordinates.left, raw.DesktopCoordinates.bottom - raw.DesktopCoordinates.top,
                    bounds.right - bounds.left, bounds.bottom - bounds.top, bounds.left, bounds.top, scale, GetDpiForSystem());
                result += Narrow(raw.DeviceName) + line;
            }
            adapter->Release();
        }
        factory->Release();
        return result;
    }

    namespace
    {
        // Some Media Foundation encoders deliver the sequence headers in the
        // first Annex B keyframe. Matroska needs them before it writes the header.
        // Publish a new descriptor so concurrent saves keep their original snapshot.
        void RecoverVideoHeaders(std::shared_ptr<StreamInfo>& video, const AVPacket* key)
        {
            const auto* params = video->params;
            if (params->extradata_size || (params->codec_id != AV_CODEC_ID_H264 && params->codec_id != AV_CODEC_ID_HEVC))
                return;

            const auto* extract = av_bsf_get_by_name("extract_extradata");
            AVBSFContext* raw = nullptr;
            if (!extract || av_bsf_alloc(extract, &raw) < 0) return;
            std::unique_ptr<AVBSFContext, void(*)(AVBSFContext*)> filter(raw, [](auto* p) { av_bsf_free(&p); });
            raw->time_base_in = video->timeBase;
            if (avcodec_parameters_copy(raw->par_in, params) < 0 || av_bsf_init(raw) < 0) return;
            std::unique_ptr<AVPacket, void(*)(AVPacket*)> copy(av_packet_clone(key), [](auto* p) { av_packet_free(&p); });
            if (!copy || av_bsf_send_packet(raw, copy.get()) < 0 || av_bsf_receive_packet(raw, copy.get()) < 0) return;
            size_t size = 0;
            const auto* data = av_packet_get_side_data(copy.get(), AV_PKT_DATA_NEW_EXTRADATA, &size);
            if (!data || !size || size > INT_MAX - AV_INPUT_BUFFER_PADDING_SIZE) return;
            auto next = std::make_shared<StreamInfo>();
            next->params = avcodec_parameters_alloc();
            if (!next->params || avcodec_parameters_copy(next->params, params) < 0) return;
            auto* bytes = static_cast<uint8_t*>(av_mallocz(size + AV_INPUT_BUFFER_PADDING_SIZE));
            if (!bytes) return;
            std::memcpy(bytes, data, size);
            av_freep(&next->params->extradata);
            next->params->extradata = bytes;
            next->params->extradata_size = static_cast<int>(size);
            next->timeBase = video->timeBase;
            next->title = video->title;
            video = std::move(next);
        }

        bool SameVideoFormat(const StreamInfo& before, const StreamInfo& after)
        {
            const auto& a = *before.params;
            const auto& b = *after.params;
            return before.timeBase.num == after.timeBase.num && before.timeBase.den == after.timeBase.den &&
                a.codec_id == b.codec_id && a.format == b.format && a.width == b.width && a.height == b.height &&
                a.profile == b.profile && a.level == b.level && a.field_order == b.field_order &&
                a.color_range == b.color_range && a.color_space == b.color_space && a.color_primaries == b.color_primaries &&
                a.color_trc == b.color_trc && a.sample_aspect_ratio.num == b.sample_aspect_ratio.num &&
                a.sample_aspect_ratio.den == b.sample_aspect_ratio.den && a.extradata_size == b.extradata_size &&
                (a.extradata_size == 0 || (a.extradata && b.extradata && std::memcmp(a.extradata, b.extradata, a.extradata_size) == 0));
        }

        struct MonitorTarget
        {
            int adapter = -1, output = -1;
            uint64_t hmonitor = 0;
            int width = 0, height = 0;
        };

        bool FindMonitor(const std::wstring& device, MonitorTarget& target)
        {
            PhysicalDpi dpi;
            IDXGIFactory1* factory = nullptr;
            if (FAILED(CreateDXGIFactory1(__uuidof(IDXGIFactory1), reinterpret_cast<void**>(&factory)))) return false;
            bool found = false;
            IDXGIAdapter1* adapter = nullptr;
            for (UINT a = 0; !found && factory->EnumAdapters1(a, &adapter) != DXGI_ERROR_NOT_FOUND; a++)
            {
                IDXGIOutput* output = nullptr;
                for (UINT o = 0; !found && adapter->EnumOutputs(o, &output) != DXGI_ERROR_NOT_FOUND; o++)
                {
                    DXGI_OUTPUT_DESC od{};
                    HRESULT result = output->GetDesc(&od);
                    output->Release();
                    if (FAILED(result) || !od.AttachedToDesktop) continue;
                    RECT bounds = PhysicalBounds(od);
                    bool primary = bounds.left == 0 && bounds.top == 0;
                    bool match = device.empty() ? primary : _wcsicmp(device.c_str(), od.DeviceName) == 0;
                    if (od.AttachedToDesktop && match)
                    {
                        target.adapter = static_cast<int>(a);
                        target.output = static_cast<int>(o);
                        target.hmonitor = reinterpret_cast<uint64_t>(od.Monitor);
                        target.width = bounds.right - bounds.left;
                        target.height = bounds.bottom - bounds.top;
                        found = true;
                    }
                }
                adapter->Release();
            }
            factory->Release();
            return found;
        }

        bool MatchesDisplayIdentity(const std::wstring& device, const std::wstring& expected)
        {
            if (expected.empty()) return true;
            DISPLAY_DEVICEW monitor{};
            monitor.cb = sizeof monitor;
            if (!EnumDisplayDevicesW(device.c_str(), 0, &monitor, EDD_GET_DEVICE_INTERFACE_NAME)
                || _wcsicmp(monitor.DeviceID, expected.c_str()) != 0)
                return false;
            // A cloned source can represent more than the authorized physical target.
            return !EnumDisplayDevicesW(device.c_str(), 1, &monitor, EDD_GET_DEVICE_INTERFACE_NAME);
        }

        bool GameOnMonitor(const QcGameWindow& game, HANDLE process, HMONITOR monitor)
        {
            if (!game.handle) return true;
            DWORD pid = 0;
            return process && WaitForSingleObject(process, 0) == WAIT_TIMEOUT &&
                GetWindowThreadProcessId(game.handle, &pid) == game.thread && pid == game.process &&
                IsWindowVisible(game.handle) && !IsIconic(game.handle) &&
                MonitorFromWindow(game.handle, MONITOR_DEFAULTTONULL) == monitor;
        }

        enum class VideoLoss { None, Interrupted, WindowChanged, WindowMinimized, WindowOccluded, WindowHidden,
            DisplayChanged, FrameTimeout, FrameReadFailed, WindowPaused };

        // During restore IsIconic can clear before the window leaves its
        // minimized coordinates. Never infer a display from a nearby monitor.
        constexpr bool ParkedDuringRestore(bool paused, HMONITOR actual, LONG x, LONG y)
        {
            return paused && !actual && x == -32000 && y == -32000;
        }

        VideoLoss CheckGameWindow(const QcGameWindow& game, HANDLE process, HMONITOR monitor, bool requireUnoccluded,
            bool paused = false)
        {
            DWORD pid = 0, cloaked = 0;
            if (!monitor || !process || WaitForSingleObject(process, 0) != WAIT_TIMEOUT ||
                GetWindowThreadProcessId(game.handle, &pid) != game.thread || pid != game.process)
                return VideoLoss::WindowChanged;
            if (!IsWindowVisible(game.handle) ||
                FAILED(DwmGetWindowAttribute(game.handle, DWMWA_CLOAKED, &cloaked, sizeof cloaked)) || cloaked)
                return VideoLoss::WindowHidden;
            const auto actual = MonitorFromWindow(game.handle, MONITOR_DEFAULTTONULL);
            if (actual != monitor)
            {
                RECT rect{};
                if (!requireUnoccluded && paused && !actual && GetWindowRect(game.handle, &rect))
                {
                    if (ParkedDuringRestore(paused, actual, rect.left, rect.top))
                        return VideoLoss::WindowMinimized;
                    // The restore may have completed between the two reads.
                    if (MonitorFromWindow(game.handle, MONITOR_DEFAULTTONULL) == monitor)
                        return VideoLoss::WindowMinimized; // recheck owner and geometry on the next poll
                }
                return VideoLoss::WindowChanged;
            }
            if (IsIconic(game.handle)) return VideoLoss::WindowMinimized;

            RECT bounds{};
            if (!GetClientRect(game.handle, &bounds) || IsRectEmpty(&bounds))
                return VideoLoss::WindowHidden;
            // Exact-HWND WGC captures the window, not overlapping desktop pixels.
            // Keep identity, visibility, geometry and display checks for both routes.
            if (!requireUnoccluded) return VideoLoss::None;
            POINT origin{};
            if (!ClientToScreen(game.handle, &origin)) return VideoLoss::WindowHidden;
            OffsetRect(&bounds, origin.x, origin.y);
            // Walk the windows above the game, considering any visible overlap.
            // Ignore our click-through feedback overlays, which do not belong to the captured HWND.
            int checked = 0;
            for (HWND above = GetWindow(game.handle, GW_HWNDPREV); above; above = GetWindow(above, GW_HWNDPREV))
            {
                if (++checked > 512) return VideoLoss::WindowOccluded;
                RECT rect{}, overlap{};
                if (!IsWindowVisible(above) || IsIconic(above) || !GetWindowRect(above, &rect) ||
                    !IntersectRect(&overlap, &bounds, &rect)) continue;
                if (SUCCEEDED(DwmGetWindowAttribute(above, DWMWA_CLOAKED, &cloaked, sizeof cloaked)) && cloaked) continue;
                DWORD abovePid = 0;
                GetWindowThreadProcessId(above, &abovePid);
                constexpr LONG_PTR feedback = WS_EX_LAYERED | WS_EX_TRANSPARENT | WS_EX_NOACTIVATE;
                if (abovePid == GetCurrentProcessId() && (GetWindowLongPtrW(above, GWL_EXSTYLE) & feedback) == feedback) continue;
                if (SUCCEEDED(DwmGetWindowAttribute(above, DWMWA_EXTENDED_FRAME_BOUNDS, &rect, sizeof rect)) &&
                    !IntersectRect(&overlap, &bounds, &rect)) continue;
                return VideoLoss::WindowOccluded;
            }
            return VideoLoss::None;
        }

        bool TakeNewWindowFrame(int64_t pts, int64_t& lastPts)
        {
            if (pts <= lastPts) return false;
            lastPts = pts;
            return true;
        }

        // Never synthesize startup or hide a long producer outage. A repeat
        // requires both a previous clean frame and a newly admitted real copy.
        constexpr int ObsGapRepeats(int64_t previous, int64_t current, bool held)
        {
            const auto delta = current - previous;
            return held && previous >= 0 && delta >= 2 && delta <= 3 ? static_cast<int>(delta - 1) : 0;
        }

        /// Grid slot for a real frame captured at `slot` (in frame periods since t0); -1 rejects a second frame
        /// for the same slot. A frame that's a little late still takes the next slot; only a real gap skips slots.
        /// A repeated stationary slot never displaces changed content: the real frame takes the following slot.
        int64_t FrameSlot(double slot, int64_t lastIndex, bool lastRepeated)
        {
            if (lastIndex < 0) return std::llround(slot);
            if (slot < lastIndex + 0.5) return lastRepeated ? lastIndex + 1 : -1;
            if (slot < lastIndex + 2.0) return lastIndex + 1;
            return std::llround(slot);
        }

        /// Graphics Capture sends a display frame only when the picture changes. On an authorized display a
        /// stationary picture is still recorded content, so the last real frame is submitted again (a reference
        /// to the same GPU surface, no copy) on the frame grid. It only vouches for time this worker observed:
        /// continuous polling and a recently re-verified physical display identity. A stalled worker leaves a
        /// timeline gap (and the watchdog's FrameTimeout); a changed display invalidates before any repeat.
        struct StillRepeat
        {
            static constexpr int64_t LagUs = 100'000;          // a late real frame still precedes the repeat of its slot
            static constexpr int64_t MaxPollGapUs = 200'000;   // a longer gap between polls was not observed
            static constexpr int64_t MaxVerifyAgeUs = 400'000; // polling re-checks the display identity every 250 ms
            static constexpr int64_t Never = INT64_MIN;
            int64_t lastPollUs = Never, verifiedUs = Never, floorIndex = 0;

            void Reset() { lastPollUs = verifiedUs = Never; floorIndex = 0; }
            /// Every poll of the source (`elapsedUs` since t0). `verified`: the display identity was checked and matched.
            void Polled(int64_t elapsedUs, int fps, bool verified)
            {
                if (lastPollUs == Never || elapsedUs < lastPollUs || elapsedUs - lastPollUs > MaxPollGapUs)
                    floorIndex = std::max<int64_t>(0, (elapsedUs * fps + 999'999) / 1'000'000);
                lastPollUs = elapsedUs;
                if (verified) verifiedUs = elapsedUs;
            }
            /// The next slot before `before` the held frame truthfully covers at this poll, or -1.
            int64_t Next(int64_t elapsedUs, int64_t lastIndex, int64_t before) const
            {
                if (lastIndex < 0 || lastPollUs != elapsedUs || verifiedUs == Never ||
                    elapsedUs - verifiedUs > MaxVerifyAgeUs) return -1;
                const int64_t next = std::max(lastIndex + 1, floorIndex);
                return next < before ? next : -1;
            }
            /// While the source is quiet, slots before this are due: never ahead of the clock less LagUs.
            static int64_t DueBefore(int64_t elapsedUs, int fps)
            {
                return elapsedUs < LagUs ? 0 : (elapsedUs - LagUs) * fps / 1'000'000 + 1;
            }
            int64_t Due(int64_t elapsedUs, int fps, int64_t lastIndex) const
            {
                return Next(elapsedUs, lastIndex, DueBefore(elapsedUs, fps));
            }
        };

        const char* GameWindowError(VideoLoss loss)
        {
            switch (loss)
            {
                case VideoLoss::WindowMinimized: return "The game window is minimized.";
                case VideoLoss::WindowOccluded: return "The game window is covered by another window.";
                case VideoLoss::WindowHidden: return "The game window is hidden or has no visible content.";
                default: return "The game window or its verified display changed.";
            }
        }

        struct Area
        {
            int x = 0, y = 0, width = 0, height = 0;
        };

        /// The centered part of a monitor with the shape aw:ah (the whole monitor for 0 or when it already has that
        /// shape), a multiple of 8 wide (AMD's AV1 encoder pads other widths) and even in height. Mirrors
        /// RecordingPresets.Area in the app.
        Area CenterArea(int mw, int mh, int aw, int ah)
        {
            int w = mw, h = mh;
            if (aw > 0 && ah > 0 && mw > 0 && mh > 0)
            {
                double ratio = static_cast<double>(aw) / ah, monitorRatio = static_cast<double>(mw) / mh;
                if (std::abs(monitorRatio / ratio - 1) >= 0.01)
                {
                    if (monitorRatio > ratio) w = static_cast<int>(mh * ratio);
                    else h = static_cast<int>(mw / ratio);
                }
            }
            w &= ~7;
            h &= ~1;
            return { ((mw - w) / 2) & ~1, ((mh - h) / 2) & ~1, w, h };
        }

        /// Notices when the picture has gone flat (a solid image encodes to keyframes of a few hundred bytes, real
        /// screen content to tens or hundreds of KB). A capture that has gone stale after a display change, a sleep
        /// or a game switching modes can keep sending black frames; starting it again brings the picture back.
        class FlatWatch
        {
        public:
            /// Call for each keyframe; true when the capture should be started again.
            bool Keyframe(int bytes, int flatBelow, int64_t nowUs)
            {
                if (bytes >= flatBelow)
                {
                    flatSinceUs_ = -1;
                    retryUs_ = FirstRetryUs; // real picture: a later flat spell gets the quick check again
                    return false;
                }
                if (flatSinceUs_ < 0) flatSinceUs_ = nowUs;
                return nowUs - flatSinceUs_ >= retryUs_;
            }

            /// After a restart for flatness: if the picture is still flat (a genuinely black screen), wait longer.
            void Restarted()
            {
                flatSinceUs_ = -1;
                retryUs_ = std::min<int64_t>(retryUs_ * 4, 300'000'000);
            }


        private:
            static constexpr int64_t FirstRetryUs = 5'000'000;
            int64_t flatSinceUs_ = -1;
            int64_t retryUs_ = FirstRetryUs;
        };
    }

    // ---------------------------------------------------------------------------------------------
    // Video
    // ---------------------------------------------------------------------------------------------

    /// State shared with the video thread. Held by shared_ptr so a capture call that never returns
    /// (e.g. a static screen with window capture) can't touch freed memory after Stop gives up on it.
    struct Engine::Shared
    {
        explicit Shared(int64_t windowUs) : ring(windowUs) {}

        std::wstring monitorDevice;
        std::wstring displayIdentity;
        QcGameWindow game{};
        bool companionMode = false;
        CameraCapture camera;
        RecordingPreviewTap preview;
        std::mutex companionLock;
        std::vector<QcGameWindow> companionWindows;
        HWND companionMain = nullptr;
        DiscordOptions discordOptions;
        int64_t discordStartupGrant = 0;
        QcDiscordLayout discordLayout{}; // videoLock; latest published layout transition
        std::atomic<int> companionRevision{0};
        HANDLE gameProcess = nullptr;
        std::shared_ptr<ObsTransportLease> obsLease;
        bool IsObsGame() const { return videoOptions.backend == ObsGameBackend; }
        // Cheap lifetime/revocation: revoke event, producer and game process,
        // exact window thread/process. No display enumeration; safe per frame,
        // per packet and under videoLock (Muninn work placement).
        bool ObsLeaseLive() const { return obsLease && obsLease->Current(); }
        // Admission/worker start: full physical identity + clone verification
        // must positively succeed now. Never call under videoLock.
        bool ObsSourceCurrent() const
        {
            // DisplayCurrent itself validates Current before resolving physical identity.
            if (!obsLease) return false;
            if (obsLease->DisplayCurrent()) return true;
            obsLease->Revoke();
            return false;
        }
        // Watchdog (WatchLoop 250 ms) and Save boundaries: full verification.
        // A transient topology interruption keeps the already authorized replay
        // (no frame is admitted meanwhile) until TransientGraceMs; a definite
        // mismatch, ended lease or exhausted grace revokes. Never under videoLock.
        bool ObsSourceRetained() const
        {
            if (!obsLease) return false;
            const auto verdict = obsLease->VerifyDisplay();
            if (verdict == ObsDisplayVerdict::Verified ||
                (verdict == ObsDisplayVerdict::Unavailable && !obsLease->DisplayTransientExpired())) return true;
            obsLease->Revoke();
            return false;
        }
        HMONITOR gameMonitor = nullptr;
        std::atomic<bool> windowCaptureUnavailable{ false };
        std::atomic<VideoLoss> videoLoss{ VideoLoss::None };
        // Only the managed game policy can opt an existing exact-HWND WGC graph in.
        // During grace only the held game picture and configured audio continue. Saves stay gated.
        std::atomic<int> windowPauseRevision{ 0 };
        std::atomic<int64_t> windowPausedAt{ 0 };
        int64_t windowGraceUs = 0, resumeKeyUs = 0; // videoLock
        bool FixedGameWindow() const { return videoOptions.backend == GameWindowGraphicsBackend; }
        bool RequiresVisibleGame() const { return FixedGameWindow() || videoOptions.backend == GameDisplayFallbackBackend; }
        bool AuthorizedVideo() const { return !displayIdentity.empty() && (videoOptions.backend == 3 || videoOptions.backend == 4 || RequiresVisibleGame() || IsObsGame()); }
        bool VideoLost() const { return videoLoss != VideoLoss::None; }
        bool PauseWindow(int64_t now, bool resume = false)
        {
            std::lock_guard guard(videoLock);
            if (stop || VideoLost()) return false;
            const int64_t since = windowPausedAt;
            if (!FixedGameWindow() || !windowGraceUs || !WindowDeliveredLocked() || !hasVideoOutput ||
                (since && (now < since || now - since >= windowGraceUs)))
            {
                InvalidateVideoLocked(VideoLoss::WindowMinimized);
                return false;
            }
            if (!since && !resume)
            {
                windowPausedAt = now;
                ++windowPauseRevision;
                preview.Revoke();
                camera.Revoke();
                // Keep any existing recording on this epoch until timeout or revocation.
            }
            else if (since && resume)
            {
                // Require a real post-restore random access point. Delayed packets
                // from the old encoder queue cannot make the graph ready again.
                resumeKeyUs = now - t0;
                hasVideoOutput = false;
                windowFlow = {};
                lastFrameUs = now;
                ++windowPauseRevision;
                windowPausedAt = 0;
            }
            return true;
        }
        void InvalidateVideo(VideoLoss reason = VideoLoss::Interrupted)
        {
            std::lock_guard guard(videoLock);
            InvalidateVideoLocked(reason);
        }
        void InvalidateVideoLocked(VideoLoss reason = VideoLoss::Interrupted)
        {
            auto valid = VideoLoss::None;
            if (videoLoss.compare_exchange_strong(valid, reason))
            {
                if (obsLease) obsLease->Revoke();
                preview.Revoke();
                camera.Revoke();
                ring.Clear();
                windowFlow = {};
                AbortRecording(RecordingSink::SourceChanged);
            }
        }
        // An explicit recording follows exactly one authorized capture epoch. It is told the moment that epoch ends.
        std::mutex recordingLock;
        std::shared_ptr<RecordingSink> recording;
        std::shared_ptr<RecordingSink> CurrentRecording()
        {
            std::lock_guard guard(recordingLock);
            return recording;
        }
        void AbortRecording(RecordingSink::Reason reason)
        {
            if (auto active = CurrentRecording()) active->Abort(reason);
        }
        // Exact-window Graphics Capture sends a frame only when that window changes: a still page, or a browser
        // that stops drawing without focus, is silent while its capture is healthy. Held frames keep the
        // encoder running but cannot reset the genuine frame clock or suppress the motion probe.
        struct WindowFlow
        {
            int64_t source = 0, frames = 0, pending = 0; // pending: accepted since the last encoded packet
            int64_t acceptedUs = 0, observedUs = 0;      // last real frame; last identity-verified poll
        };
        WindowFlow windowFlow; // videoLock
        static constexpr int64_t WindowObservedUs = 1'000'000;
        void NoteWindowLocked(int capturedGeneration, int64_t source, int64_t now, bool accepted)
        {
            if (!FixedGameWindow() || windowPausedAt || !ReplayEpochCurrentLocked(capturedGeneration, source)) return;
            if (windowFlow.source != source)
            {
                windowFlow = {};
                windowFlow.source = source;
            }
            windowFlow.observedUs = now;
            if (!accepted) return;
            ++windowFlow.frames;
            ++windowFlow.pending;
            windowFlow.acceptedUs = now;
        }
        // Encoders hold back a few frames; more than a second of them without a packet is a fault, not a quiet window.
        bool WindowDeliveredLocked() const
        {
            return FixedGameWindow() && windowFlow.source > 0 && windowFlow.source == nextSource &&
                windowFlow.frames > 0 && windowFlow.pending <= fps;
        }
        // A held picture is only usable by explicit replay requests. Its
        // lifetime is the original pause deadline, never the latest repeat.
        bool HeldReplayLocked(int64_t now) const
        {
            const int64_t since = windowPausedAt;
            return since && now >= since && now - since < windowGraceUs &&
                !stop && !companionMode && !resumeKeyUs && hasVideoOutput &&
                AuthorizedVideo() && WindowDeliveredLocked() && EncoderEpochLocked(generation, windowFlow.source);
        }
        bool WindowSaveAvailableLocked(int64_t now) const
        {
            return !companionMode && !windowPausedAt && !resumeKeyUs && AuthorizedVideo() && WindowDeliveredLocked() &&
                now >= windowFlow.observedUs && now - windowFlow.observedUs <= WindowObservedUs &&
                ReplayEpochCurrentLocked(generation, windowFlow.source);
        }
        bool WindowStatusLocked(QcWindowCaptureStatus& status, int64_t now)
        {
            status = { 0, 0, 0, -1, -1 };
            if (!FixedGameWindow() || stop || VideoLost() || nextSource <= 0) return false;
            status.session = replaySession;
            status.source = nextSource;
            if (windowFlow.source != nextSource) return true;
            status.frames = windowFlow.frames;
            if (WindowSaveAvailableLocked(now) || HeldReplayLocked(now))
                status.quietUs = std::max<int64_t>(0, now - windowFlow.acceptedUs);
            QcReplayPosition position{};
            position.eventUs = now - t0;
            int64_t sourceStartUs = -1, retainedStartUs = -1;
            ring.RetainedPosition(position, &sourceStartUs, &retainedStartUs);
            if (position.source == nextSource && retainedStartUs >= 0) status.retainedUs = position.frameUs - retainedStartUs;
            return true;
        }
        void CheckAuthorizedVideoStall(int64_t now)
        {
            std::unique_lock guard(videoLock);
            if (stop || VideoLost() || windowPausedAt) return;
            int64_t last = lastFrameUs;
            if (!last) return;
            // A verified stationary window should also be producing packets. A read
            // in progress or a successful HWND check alone cannot excuse encoder stalls.
            if (now - last < 10'000'000) return;
            const char* detail = nullptr;
            if (FixedGameWindow() && !companionMode)
                detail = windowFlow.source != nextSource || windowFlow.frames == 0
                    ? "Window timeout before the current source delivered a frame"
                    : windowFlow.pending > fps
                    ? "Window timeout with frames submitted but no encoded output"
                    : "Window timeout after verified capture polling stopped";
            InvalidateVideoLocked(VideoLoss::FrameTimeout);
            guard.unlock();
            if (detail) Log(LogCategory::Capture, detail, LogSeverity::Warning);
        }
        // Caller holds videoLock. A snapshot/packet belongs to exactly one encoder epoch.
        // OBS: lifetime/revocation only. Pixels were admitted by the display gate
        // before the keyed copy; Save re-verifies the display outside videoLock.
        bool SnapshotStillAuthorizedLocked(int capturedGeneration, int64_t source) const
        {
            return !windowPausedAt && EncoderEpochLocked(capturedGeneration, source);
        }
        bool EncoderEpochLocked(int capturedGeneration, int64_t source) const
        {
            return !VideoLost() && source > 0 && source == nextSource &&
                capturedGeneration == generation && (!IsObsGame() || ObsLeaseLive());
        }
        bool ReplayEpochCurrentLocked(int capturedGeneration, int64_t source) const
        {
            return !stop && SnapshotStillAuthorizedLocked(capturedGeneration, source);
        }
        // A completed replay does not need a new frame to publish. It still
        // needs the same authorized, live encoder epoch and physical target.
        bool DesktopPublicationEpochCurrentLocked(int64_t session, int64_t source) const
        {
            return !companionMode && (videoOptions.backend == 3 || videoOptions.backend == 4 ||
                videoOptions.backend == GameDisplayFallbackBackend) && AuthorizedVideo() && hasVideoOutput &&
                session > 0 && replaySession == session && ReplayEpochCurrentLocked(generation, source);
        }
        bool PushVideoLocked(AVPacket* packet, int64_t timeUs, bool key, int generationAtEncode, int64_t source, int64_t now,
            std::shared_ptr<const DiscordFrameLayout> frameLayout = {}, bool heldWindowFrame = false,
            int submittedRevision = -1)
        {
            // Repeats keep the timeline continuous but never authorize a save or
            // reopen the source. Drain encoder latency before the first restored key.
            const int64_t pause = windowPausedAt;
            // A delayed pre-minimize packet can be a reference for the frozen
            // picture. Dropping it would break decoding until the next keyframe.
            // Source timestamps can run ahead of wall time. Compare the
            // worker revision at admission instead of comparing rounded PTS.
            const bool buffered = submittedRevision >= 0 && submittedRevision < windowPauseRevision;
            const bool frozen = (pause || resumeKeyUs) && (heldWindowFrame || buffered) && FixedGameWindow();
            if (stop || !EncoderEpochLocked(generationAtEncode, source) ||
                (!frozen && (windowPausedAt || (resumeKeyUs && (!key || timeUs < resumeKeyUs)))))
            {
                if (IsObsGame() && !ObsLeaseLive()) InvalidateVideoLocked(VideoLoss::WindowChanged);
                av_packet_free(&packet);
                return false;
            }
            if (!frozen) resumeKeyUs = 0;
            if (key && video && video->params && !video->params->extradata_size && encoder.ends_with("_mf"))
                RecoverVideoHeaders(video, packet);
            if (auto active = CurrentRecording()) active->OfferVideo(packet, timeUs, key, source);
            ring.Push(packet, 0, timeUs, key, source, std::move(frameLayout), false, heldWindowFrame);
            if (!frozen && AuthorizedVideo())
            {
                lastFrameUs = now;
                hasVideoOutput = true;
                windowFlow.pending = 0;
            }
            return true;
        }
        void PushAudio(AVPacket* packet, int stream, int64_t timeUs)
        {
            if (AuthorizedVideo())
            {
                // Audio carries no window pixels: lifetime/revocation only,
                // evaluated before taking videoLock. Display changes are the
                // WatchLoop's job; invalidation clears the whole ring anyway.
                const bool obsEnded = IsObsGame() && !ObsLeaseLive();
                std::lock_guard guard(videoLock);
                if (obsEnded) InvalidateVideoLocked(VideoLoss::WindowChanged);
                if (stop || VideoLost()) av_packet_free(&packet);
                else
                {
                    if (auto active = CurrentRecording()) active->OfferAudio(packet, stream, timeUs);
                    ring.Push(packet, stream, timeUs, true, 0, {}, FixedGameWindow() && !companionMode);
                }
            }
            else if (stop) av_packet_free(&packet);
            else
            {
                if (auto active = CurrentRecording()) active->OfferAudio(packet, stream, timeUs);
                ring.Push(packet, stream, timeUs, true);
            }
        }
        int aspectWidth = 0, aspectHeight = 0;     // record the centered part with this shape; 0 = the whole monitor
        int fps = 60, outWidth = 0, outHeight = 0, videoKbps = 0;
        bool cursor = true;
        std::string encoder;
        QcVideoOptions videoOptions{};
        int64_t t0 = 0;
        int64_t replaySession = 0;
        int64_t startedUtcUs = 0;

        std::atomic<bool> stop{ false };
        HANDLE videoStarted = CreateEventW(nullptr, TRUE, FALSE, nullptr);
        std::string startError;

        // Capture threads. A restart starts a new one with the next generation; an older one stops as soon as it
        // notices, and never adds to the ring again (it may be stuck in a call that doesn't return for a while).
        std::atomic<int> generation{ 0 };
        std::mutex videoLock;                      // held while a capture thread checks its generation and pushes
        std::atomic<int> runningVideoThreads{ 0 };
        std::atomic<int64_t> lastFrameUs{ 0 };     // engine clock; 0 until the first frame
        std::atomic<bool> hasVideoOutput{ false };
        std::atomic<bool> usingDuplication{ true };
        std::atomic<bool> usingFallback{ false };  // Graphics Capture only because Desktop Duplication wasn't available
        std::atomic<bool> rebuildRequested{ false };
        // A window to record instead of the monitor (a game's): just it, without what's on top of it.
        std::mutex targetLock;
        HWND window = nullptr;
        int windowWidth = 0, windowHeight = 0, windowKbps = 0;
        std::atomic<bool> windowMode{ false };
        std::atomic<int> testFreezeMs{ 0 };        // tests: make the capture thread hang this long
        std::atomic<int64_t> testQuietUntilUs{ 0 }; // tests: drop source frames until then, as from an unchanging display
        std::atomic<int> testFlatBelow{ 0 };       // tests: treat keyframes smaller than this as flat

        PacketRing ring;
        std::mutex infoLock;
        std::shared_ptr<StreamInfo> video;
        int64_t nextSource = 0; // protected by videoLock when publishing a capture graph

        std::atomic<int> width{ 0 }, height{ 0 };
        std::atomic<int64_t> dropped{ 0 };
        std::mutex statsLock;
        std::deque<int64_t> frameTimes; // trailing FPS for the recording HUD
        struct VideoDescription
        {
            bool duplication, window, hasClient;
            int sourceWidth, sourceHeight, outputWidth, outputHeight, kbps;
        } videoDescription{};
        std::string videoSample;
        std::mutex contentHealthLock;
        ObsHealthPublication contentHealth;

        ~Shared()
        {
            if (gameProcess) CloseHandle(gameProcess);
            CloseHandle(videoStarted);
        }
    };

    namespace
    {
        // gfxcapture can block inside one read until the HWND changes. Keep exactly one
        // request outstanding so the video worker can still verify the target and pace
        // the encoder. Only the reader touches the filter graph during that request.
        class WindowReader
        {
            struct Slot
            {
                std::mutex lock;
                std::condition_variable changed;
                AVFrame* frame = av_frame_alloc();
                AVFilterGraph* retiring = nullptr;
                bool requested = false, ready = false;
                int result = 0, revision = 0;
                ~Slot() { av_frame_free(&frame); }
            };
            std::shared_ptr<Slot> slot;
            std::thread worker;
        public:
            int Poll(AVFilterContext* sink, AVFrame* frame, int revision)
            {
                if (!slot)
                {
                    try
                    {
                        slot = std::make_shared<Slot>();
                        if (!slot->frame) return AVERROR(ENOMEM);
                        worker = std::thread([state = slot, sink] {
                            const HRESULT apartment = CoInitializeEx(nullptr, COINIT_MULTITHREADED);
                            std::unique_lock guard(state->lock);
                            for (;;)
                            {
                                state->changed.wait(guard, [&] { return state->requested || state->retiring; });
                                if (state->retiring) break;
                                guard.unlock();
                                const int ret = FAILED(apartment) ? AVERROR_EXTERNAL :
                                    av_buffersink_get_frame(sink, state->frame);
                                guard.lock();
                                state->result = ret;
                                state->requested = false;
                                state->ready = true;
                                state->changed.notify_one();
                            }
                            guard.unlock();
                            av_frame_free(&state->frame);
                            avfilter_graph_free(&state->retiring);
                            if (SUCCEEDED(apartment)) CoUninitialize();
                            --authorizedVideoWorkers;
                        });
                    }
                    catch (const std::exception&) { return AVERROR(ENOMEM); }
                }
                std::unique_lock guard(slot->lock);
                if (!slot->requested && !slot->ready)
                {
                    slot->revision = revision;
                    slot->requested = true;
                    slot->changed.notify_one();
                }
                if (!slot->changed.wait_for(guard, std::chrono::milliseconds(8), [&] { return slot->ready; }))
                    return AVERROR(EAGAIN);
                slot->ready = false;
                if (slot->result < 0) return slot->result;
                if (slot->revision != revision)
                {
                    av_frame_unref(slot->frame);
                    return AVERROR(EAGAIN);
                }
                av_frame_move_ref(frame, slot->frame);
                return 0;
            }

            void Close(AVFilterGraph*& graph)
            {
                if (!worker.joinable()) return;
                // Transfer the graph and keep the authorized-worker limit in force even
                // if the source never returns. No pointer to Engine or VideoPipe escapes.
                {
                    std::lock_guard guard(slot->lock);
                    ++authorizedVideoWorkers;
                    slot->retiring = graph;
                    graph = nullptr;
                    slot->changed.notify_one();
                }
                if (WaitForSingleObject(worker.native_handle(), 100) == WAIT_OBJECT_0) worker.join();
                else worker.detach();
                slot.reset();
            }
        };

        struct VideoPipe
        {
            WindowReader windowReader;
            AVFilterGraph* graph = nullptr;
            AVFilterContext* sink = nullptr;
            AVCodecContext* encoder = nullptr;
            GpuScale scaler;
            QuickSyncFrames quickSync;
            bool useQuickSync = false;
            CameraOverlay cameraOverlay;
            bool duplication = false;
            bool fallback = false; // Graphics Capture only because Desktop Duplication wasn't available

            ~VideoPipe() { Close(); }

            void Close()
            {
                avcodec_free_context(&encoder);
                quickSync.Close();
                useQuickSync = false;
                cameraOverlay.Close();
                scaler.Close();
                windowReader.Close(graph);
                avfilter_graph_free(&graph);
                sink = nullptr;
            }

            /// The graphics card's encoder through Windows (Media Foundation) takes NV12 pictures only, and converting on
            /// the graphics card can't be relied on (scale_d3d11 fails on some drivers): those frames are copied back
            /// and converted on the CPU, which costs about a core at 1440p60. It's only for when the card's own route
            /// can't be used.
            static bool NeedsSystemFrames(const Engine::Shared& s) { return s.encoder.ends_with("_mf"); }

            bool TryBuild(const char* source, const std::string& args, AVBufferRef* device, bool systemFrames, std::string& error)
            {
                avfilter_graph_free(&graph);
                graph = avfilter_graph_alloc();
                AVFilterContext* src = avfilter_graph_alloc_filter(graph, avfilter_get_by_name(source), "src");
                if (!src) { error = std::string(source) + " is not available in this FFmpeg build"; return false; }
                src->hw_device_ctx = av_buffer_ref(device);
                int ret = avfilter_init_str(src, args.c_str());
                AVFilterContext* last = src;
                if (ret >= 0 && systemFrames)
                {
                    graph->scale_sws_opts = av_strdup("threads=0");
                    const char* chain[][3] = { { "hwdownload", "download", nullptr }, { "format", "bgra", "pix_fmts=bgra" },
                                               { "format", "nv12", "pix_fmts=nv12" } };
                    for (const auto& [filter, name, filterArgs] : chain)
                    {
                        AVFilterContext* f = avfilter_graph_alloc_filter(graph, avfilter_get_by_name(filter), name);
                        ret = f ? avfilter_init_str(f, filterArgs) : AVERROR(ENOMEM);
                        if (ret >= 0) ret = avfilter_link(last, 0, f, 0);
                        if (ret < 0) break;
                        last = f;
                    }
                }
                if (ret >= 0)
                {
                    sink = avfilter_graph_alloc_filter(graph, avfilter_get_by_name("buffersink"), "sink");
                    ret = avfilter_init_str(sink, nullptr);
                }
                if (ret >= 0) ret = avfilter_link(last, 0, sink, 0);
                if (ret >= 0) ret = avfilter_graph_config(graph, nullptr);
                if (ret < 0)
                {
                    error = std::string("Starting screen capture (") + source + ") failed: " + AvError(ret);
                    avfilter_graph_free(&graph);
                    sink = nullptr;
                    return false;
                }
                return true;
            }

            bool Build(const Engine::Shared& s, const MonitorTarget& m, const Area& a, AVBufferRef* device, int kbps, std::string& error)
            {
                bool scaled = s.outWidth > 0 && (s.outWidth != a.width || s.outHeight != a.height);
                // Both sources crop on the GPU: Desktop Duplication copies just that rectangle, Graphics Capture
                // samples (and scales) only the area inside its crop margins.
                char dda[256], wgc[384];
                snprintf(dda, sizeof dda, "output_idx=%d:framerate=%d:draw_mouse=%d:video_size=%dx%d:offset_x=%d:offset_y=%d:dup_frames=1",
                    m.output, s.fps, s.cursor ? 1 : 0, a.width, a.height, a.x, a.y);
                snprintf(wgc, sizeof wgc, "hmonitor=%llu:max_framerate=%d:capture_cursor=%d:width=%d:height=%d:resize_mode=scale"
                    ":crop_left=%d:crop_top=%d:crop_right=%d:crop_bottom=%d%s",
                    static_cast<unsigned long long>(m.hmonitor), s.fps, s.cursor ? 1 : 0, scaled ? s.outWidth : 0, scaled ? s.outHeight : 0,
                    a.x, a.y, m.width - a.x - a.width, m.height - a.y - a.height,
                    s.videoOptions.backend == 4 ? ":display_border=1" : "");

                // High-rate Auto retains Graphics Capture first. Explicit choices keep their selected backend.
                bool preferGraphics = s.videoOptions.backend == 2 || s.videoOptions.backend == 4 ||
                    (s.videoOptions.backend == 0 && s.fps > 60);
                bool system = NeedsSystemFrames(s);
                std::string ddaError, wgcError;
                auto tryBackend = [&](bool useDuplication) {
                    Close();
                    duplication = useDuplication;
                    return useDuplication
                        ? TryBuild("ddagrab", dda, device, system, ddaError) &&
                            (!scaled || scaler.Open(av_buffersink_get_hw_frames_ctx(sink), s.outWidth, s.outHeight, ddaError)) && OpenEncoder(s, kbps, ddaError)
                        : TryBuild("gfxcapture", wgc, device, system, wgcError) && OpenEncoder(s, kbps, wgcError);
                };
                fallback = false;
                if (tryBackend(!preferGraphics)) return true;
                error = preferGraphics ? wgcError : ddaError;
                if (s.videoOptions.backend == 0 && tryBackend(preferGraphics))
                {
                    // A persistent GPU-scaler incompatibility should not restart a healthy WGC graph every few seconds.
                    fallback = !preferGraphics && !scaled;
                    Log(LogCategory::Capture, "Preferred monitor backend unavailable; using fallback", LogSeverity::Warning);
                    return true;
                }
                if (s.videoOptions.backend == 0) error += "; fallback failed: " + (preferGraphics ? ddaError : wgcError);
                return false;
            }

            /// Just the window, wherever it is and whatever is in front of it (overlay windows, notifications); if
            /// its size changes it's scaled to the size it started at, keeping its shape.
            bool BuildWindow(const Engine::Shared& s, HWND window, int width, int height, AVBufferRef* device, std::string& error)
            {
                // Only the isolated test package may request a borderless fixed game window.
                const bool lab = s.FixedGameWindow() && HasHrimthurIdentity();
                if (lab && !BorderlessAccessGranted())
                {
                    error = "Windows has not granted borderless window capture.";
                    return false;
                }
                char wgc[256];
                snprintf(wgc, sizeof wgc, "hwnd=%llu:max_framerate=%d:capture_cursor=%d:width=%d:height=%d:resize_mode=scale_aspect%s",
                    static_cast<unsigned long long>(reinterpret_cast<uintptr_t>(window)), s.fps, s.cursor ? 1 : 0, width, height,
                    lab ? ":display_border=0" : s.FixedGameWindow() ? ":display_border=1" : "");
                fallback = false;
                duplication = false;
                return TryBuild("gfxcapture", wgc, device, NeedsSystemFrames(s), error);
            }

            bool OpenEncoder(const Engine::Shared& s, int videoKbps, std::string& error,
                AVBufferRef* groupFrames = nullptr)
            {
                const AVCodec* codec = avcodec_find_encoder_by_name(s.encoder.c_str());
                if (!codec) { error = "Encoder " + s.encoder + " is not available"; return false; }
                encoder = avcodec_alloc_context3(codec);
                encoder->width = groupFrames ? s.outWidth : av_buffersink_get_w(sink);
                encoder->height = groupFrames ? s.outHeight : av_buffersink_get_h(sink);
                encoder->pix_fmt = groupFrames ? AV_PIX_FMT_D3D11 : static_cast<AVPixelFormat>(av_buffersink_get_format(sink));
                auto* frames = groupFrames ? groupFrames : scaler.Frames() ? scaler.Frames() : av_buffersink_get_hw_frames_ctx(sink);
                if (frames)
                {
                    auto* context = reinterpret_cast<AVHWFramesContext*>(frames->data);
                    encoder->width = context->width;
                    encoder->height = context->height;
                    useQuickSync = s.encoder.ends_with("_qsv");
                    if (useQuickSync)
                    {
                        if (context->format != AV_PIX_FMT_D3D11 ||
                            !quickSync.Open(context->sw_format, context->width, context->height))
                        {
                            error = "Opening encoder " + s.encoder + " failed: incompatible Quick Sync input.";
                            return false;
                        }
                        encoder->pix_fmt = AV_PIX_FMT_NV12;
                    }
                    else encoder->hw_frames_ctx = av_buffer_ref(frames);
                }
                encoder->time_base = AVRational{ 1, s.fps };
                encoder->framerate = AVRational{ s.fps, 1 };
                encoder->gop_size = s.fps; // a keyframe every second: clips start close to the requested length
                encoder->max_b_frames = 0;
                encoder->bit_rate = static_cast<int64_t>(videoKbps) * 1000;
                encoder->rc_max_rate = static_cast<int64_t>(videoKbps) * 1500;
                encoder->rc_buffer_size = videoKbps * 2000;
                encoder->color_range = AVCOL_RANGE_MPEG;
                encoder->colorspace = AVCOL_SPC_BT709;
                encoder->color_primaries = AVCOL_PRI_BT709;
                encoder->color_trc = AVCOL_TRC_BT709;
                encoder->flags |= AV_CODEC_FLAG_GLOBAL_HEADER;

                AVDictionary* options = nullptr;
                const std::string& name = s.encoder;
                // Keyframes forced by the clock (see VideoLoop) must be real ones that a clip can start on.
                av_dict_set(&options, name.find("_nvenc") != std::string::npos || name == "libx264" ? "forced-idr" : "forced_idr", "1", 0);
                if (name.find("_amf") != std::string::npos)
                {
                    av_dict_set(&options, "usage", "transcoding", 0);
                    av_dict_set(&options, "quality", "balanced", 0);
                    av_dict_set(&options, "rc", "vbr_peak", 0);
                }
                else if (name.find("_nvenc") != std::string::npos)
                {
                    av_dict_set(&options, "preset", s.videoOptions.nvencPreset == 2 ? "p2" : s.videoOptions.nvencPreset == 1 ? "p3" : "p4", 0);
                    av_dict_set(&options, "tune", "hq", 0);
                    av_dict_set(&options, "rc", "vbr", 0);
                }
                else if (name.find("_qsv") != std::string::npos)
                {
                    av_dict_set(&options, "preset", "medium", 0);
                }
                else if (name.find("_mf") != std::string::npos)
                {
                    // The graphics card's encoder through Windows; never Windows' own software one.
                    av_dict_set(&options, "hw_encoding", "1", 0);
                    av_dict_set(&options, "rate_control", "pc_vbr", 0);
                }
                int ret = avcodec_open2(encoder, codec, &options);
                av_dict_free(&options);
                if (ret < 0)
                {
                    error = "Opening encoder " + name + " failed: " + AvError(ret);
                    avcodec_free_context(&encoder);
                    return false;
                }
                return true;
            }

            int Submit(AVFrame* frame)
            {
                if (useQuickSync) frame = quickSync.Prepare(frame);
                return frame ? avcodec_send_frame(encoder, frame) : AVERROR(EINVAL);
            }
        };

        /// One capture thread: captures, encodes and fills the ring until stopped or replaced by a newer generation.
        /// Every (re)start looks the monitor up again and opens a new graphics device, since a display change can
        /// move, resize or invalidate the old ones.

        // Separate acquisition mode: no ddagrab, monitor gfxcapture, or fallback.
        // WGC HWND sources share exactly one GPU compositor, encoder and packet ring.
        void GroupVideoLoop(std::shared_ptr<Engine::Shared> s, int generation)
        {
            s->runningVideoThreads++;
            const HRESULT apartment = CoInitializeEx(nullptr, COINIT_MULTITHREADED);
            timeBeginPeriod(1);
            AVBufferRef* device = nullptr;
            AVFrame* frame = av_frame_alloc();
            AVPacket* packet = av_packet_alloc();
            VideoPipe pipe;
            GroupCapture group;
            const bool mirrorMode = s->videoOptions.backend == 5;
            int revision = -1, publishedRevision = -1;
            bool started = false;
            struct SubmittedLayout { int64_t pts = -1; DiscordFrameLayout layout{}; };
            std::array<SubmittedLayout, 64> submitted{};
            std::shared_ptr<const DiscordFrameLayout> publishedLayout;
            std::vector<QcGameWindow> windows;
            HWND main = nullptr;
            const auto applyRevision = [&] {
                if (revision == s->companionRevision) return true;
                {
                    // A revision is small, and the capture thread never waits
                    // for a writer or holds this lock during GPU/WGC work.
                    std::unique_lock lock(s->companionLock, std::try_to_lock);
                    if (!lock) return false;
                    windows = s->companionWindows;
                    main = s->companionMain;
                    revision = s->companionRevision;
                }
                std::string error;
                if (!group.Update(windows, main, error)) throw std::runtime_error(error);
                return true;
            };
            int64_t lastKey = -1;
            const auto current = [&] {
                return !s->stop && !s->VideoLost() && s->generation == generation;
            };
            auto fail = [&](const std::string& message) {
                if (current()) s->InvalidateVideo();
                if (!started) {
                    s->startError = message;
                    SetEvent(s->videoStarted);
                }
                Log(LogCategory::Capture, "Companion capture stopped safely", LogSeverity::Warning);
            };
            try
            {
                MonitorTarget monitor{};
                if (!FindMonitor(s->monitorDevice, monitor)) throw std::runtime_error("Companion GPU disappeared");
                int result=av_hwdevice_ctx_create(&device,AV_HWDEVICE_TYPE_D3D11VA,
                    std::to_string(monitor.adapter).c_str(),nullptr,0);
                if(result<0) throw std::runtime_error("Companion GPU allocation failed: "+AvError(result));
                std::string error;
                if (!frame || !packet) throw std::runtime_error("Discord video buffers unavailable");
                if (!group.Open(device, s->outWidth, s->outHeight, s->discordOptions, error, mirrorMode))
                    throw std::runtime_error(error);
                if(!pipe.OpenEncoder(*s,s->videoKbps,error,group.Frames()))
                    throw std::runtime_error(error);
                auto info=std::make_shared<StreamInfo>();
                info->params=avcodec_parameters_alloc();
                if(!info->params || avcodec_parameters_from_context(info->params,pipe.encoder)<0)
                    throw std::runtime_error("Companion encoder format unavailable");
                info->timeBase=pipe.encoder->time_base;
                int64_t source;
                {
                    std::scoped_lock lock(s->videoLock,s->infoLock);
                    if(!current()) throw std::runtime_error("Companion capture was revoked");
                    s->preview.Revoke();
                    s->video=info;
                    source=++s->nextSource;
                }
                s->width=s->outWidth;
                s->height=s->outHeight;
                s->usingDuplication=false;
                s->usingFallback=false;
                s->windowMode=true;
                {
                    std::lock_guard lock(s->statsLock);
                    s->videoDescription={ false,true,true,s->outWidth,s->outHeight,s->outWidth,s->outHeight,s->videoKbps };
                    s->videoSample.clear();
                    s->frameTimes.clear();
                }
                s->lastFrameUs=NowUs();
                int64_t previous=-1;
                while(current())
                {
                    if (!started && !DiscordGrantCurrent(s->discordStartupGrant))
                        throw std::runtime_error("Discord startup authorization expired");
                    // DWM mirror hosts are HWNDs owned by this capture thread.
                    // Even application-cloaked windows need a message pump; without
                    // it Windows may mark the otherwise healthy app "Not Responding".
                    if (mirrorMode)
                    {
                        MSG message{};
                        for (int drained=0; drained<32 &&
                             PeekMessageW(&message,nullptr,0,0,PM_REMOVE); ++drained)
                        {
                            if (message.message==WM_QUIT)
                                throw std::runtime_error("Discord mirror thread was asked to quit");
                            TranslateMessage(&message);
                            DispatchMessageW(&message);
                        }
                    }
                    int64_t index=std::max<int64_t>(0,
                        (NowUs()-s->t0)*s->fps/1000000);
                    if(index<=previous)
                    {
                        std::this_thread::sleep_for(std::chrono::milliseconds(1));
                        continue;
                    }
                    previous=index;
                    const int previousRevision = revision;
                    if (!applyRevision()) continue;
                    // A window on a display other than its authorized binding is held
                    // per source by GroupCapture (no new frames) until managed code
                    // reauthorizes the new display or stops; the encoder continues.
                    const bool revised = previousRevision != revision;
                    av_frame_unref(frame);
                    error.clear();
                    DiscordFrameLayout layout{};
                    layout.status.sourceRevision = revision;
                    {
                        const auto camera = s->camera.LockFrame(NowUs());
                        bool cameraComposed = false;
                        if (!group.Render(frame, layout, error, started ? 0 : s->discordStartupGrant, camera, cameraComposed))
                            throw std::runtime_error(error);
                        if (!frame->buf[0] || revision != s->companionRevision || !current()) continue;
                        submitted[static_cast<size_t>(index) % submitted.size()] = {index, layout};
                        frame->pts=index;
                        if (revised || lastKey < 0 || index - lastKey >= s->fps)
                        {
                            frame->pict_type=AV_PICTURE_TYPE_I;
                            lastKey=index;
                        }
                        else frame->pict_type=AV_PICTURE_TYPE_NONE;
                        if(pipe.Submit(frame)<0)
                            throw std::runtime_error("Companion GPU encoding failed");
                        if (camera.pixels)
                            s->camera.ReportComposition(cameraComposed, static_cast<int>(layout.crop.width), static_cast<int>(layout.crop.height));
                    }
                    if (current()) s->preview.Sample(frame,{generation,source,revision});
                    av_frame_unref(frame);
                    int rc;
                    while((rc=avcodec_receive_packet(pipe.encoder,packet))==0)
                    {
                        if (packet->pts < 0) {
                            av_packet_unref(packet);
                            continue;
                        }
                        const bool key = (packet->flags & AV_PKT_FLAG_KEY) != 0;
                        const int64_t timeUs = packet->pts * 1000000 / s->fps;
                        const auto& stamp = submitted[static_cast<size_t>(packet->pts) % submitted.size()];
                        {
                            // Serialize publication with revocation and discard
                            // delayed packets from an older target authorization.
                            std::lock_guard lock(s->videoLock);
                            if (current() && (started || DiscordGrantCurrent(s->discordStartupGrant)) &&
                                stamp.pts == packet->pts &&
                                stamp.layout.status.sourceRevision == s->companionRevision &&
                                (publishedRevision == stamp.layout.status.sourceRevision || key))
                            {
                                const bool changed = !publishedLayout || !publishedLayout->SameComposition(stamp.layout);
                                auto nextLayout = changed ? std::make_shared<const DiscordFrameLayout>(stamp.layout) : publishedLayout;
                                if (auto* owned = MoveEncodedPacket(packet)) {
                                    publishedLayout = std::move(nextLayout);
                                    if (!s->PushVideoLocked(owned, timeUs, key, generation, source, NowUs(), publishedLayout))
                                        continue;
                                    publishedRevision = stamp.layout.status.sourceRevision;
                                    auto& last = s->discordLayout;
                                    if (changed)
                                    {
                                        const auto sequence = last.sequence + 1;
                                        last = stamp.layout.status;
                                        last.sequence = sequence;
                                        last.frameUs = timeUs;
                                    }
                                    s->hasVideoOutput = true;
                                    if (!started) {
                                        started = true;
                                        SetEvent(s->videoStarted);
                                    }
                                }
                            }
                        }
                        av_packet_unref(packet);
                    }
                    if(rc!=AVERROR(EAGAIN) && rc!=AVERROR_EOF)
                        throw std::runtime_error("Companion packet encoding failed");
                    s->lastFrameUs=NowUs();
                    {
                        std::lock_guard lock(s->statsLock);
                        s->frameTimes.push_back(s->lastFrameUs);
                        while(!s->frameTimes.empty() && s->frameTimes.front()<s->lastFrameUs-1000000)
                            s->frameTimes.pop_front();
                    }
                    int64_t untilUs=s->t0+(index+1)*1000000/s->fps-NowUs();
                    if(untilUs>2000)
                        std::this_thread::sleep_for(std::chrono::microseconds(untilUs-1000));
                    else if(untilUs>0)
                        std::this_thread::sleep_for(std::chrono::milliseconds(1));
                }
            }
            catch(const std::exception& e)
            {
                fail(e.what());
            }
            av_frame_free(&frame);
            av_packet_free(&packet);
            pipe.Close();
            group.Close();
            av_buffer_unref(&device);
            timeEndPeriod(1);
            if (SUCCEEDED(apartment)) CoUninitialize();
            s->runningVideoThreads--;
        }

        // OBS owns the game hook and one keyed shared BGRA texture. This path
        // keeps the existing encoder, audio clock and PacketRing; no capture
        // filter, CPU pixel readback or second encoder is involved.
        void ObsVideoLoop(std::shared_ptr<Engine::Shared> s, int generation)
        {
            PhysicalDpi dpi;
            s->runningVideoThreads++;
            const HRESULT apartment = CoInitializeEx(nullptr, COINIT_MULTITHREADED);
            timeBeginPeriod(1);
            AVBufferRef* device = nullptr;
            AVBufferRef* frames = nullptr;
            AVFrame* frame = av_frame_alloc();
            AVFrame* held = av_frame_alloc(); // one additional reference, no pixel copy
            AVPacket* packet = av_packet_alloc();
            VideoPipe pipe;
            Microsoft::WRL::ComPtr<ID3D11Texture2D> texture;
            Microsoft::WRL::ComPtr<IDXGIKeyedMutex> keyed;
            bool started = false, sourceEnded = false;
            const bool diagnostics = s->videoOptions.diagnostics != 0;
            ObsConsumerPacing pace;
            // Work placement (Muninn DXGI precedent): physical
            // display identity and clone checks run at admission, in the 250 ms
            // WatchLoop watchdog and at Save boundaries. Per slot attempt the
            // worker uses the cached display gate; inside the keyed-mutex hold
            // and between packets it reads flags only; under videoLock it uses
            // lifetime/revocation (ReplayEpochCurrentLocked). No
            // EnumDisplayDevicesW in retry, hold, submit or packet publication.
            const auto flags = [&] {
                return !s->stop && !s->VideoLost() && s->generation == generation &&
                    s->obsLease && !s->obsLease->Ended();
            };
            const auto live = [&] {
                if (!flags()) return false;
                if (!diagnostics) return s->ObsLeaseLive();
                const auto begin = NowUs();
                const bool alive = s->ObsLeaseLive();
                pace.explicitCurrent.Add(NowUs()-begin);
                return alive;
            };
            uint64_t nextSelfVerifyMs = 0;
            const auto gate = [&] {
                if (!diagnostics) return s->obsLease->FrameGate(nextSelfVerifyMs);
                const auto begin = NowUs();
                const auto scheduled = nextSelfVerifyMs;
                const auto admitted = s->obsLease->FrameGate(nextSelfVerifyMs);
                pace.frameGate.Add(NowUs()-begin);
                if (nextSelfVerifyMs != scheduled) ++pace.selfVerifications;
                return admitted;
            };
            // A producer that is alive publishes a placeholder whenever the game
            // is not presenting. No copy at all for this long after a delivered
            // frame is a producer/device stall (same horizon as
            // CheckAuthorizedVideoStall), not a load, minimize or swapchain gap.
            constexpr int64_t ObsStallUs = 10'000'000;
            const auto fail = [&](const std::string& message) {
                if (!s->stop) s->InvalidateVideo();
                if (!started) { s->startError = message; SetEvent(s->videoStarted); }
                Log(LogCategory::Capture, "OBS game texture stopped safely", LogSeverity::Warning);
            };
            try
            {
                // Worker start: a positive full display verification (also primes the gate's cache).
                if (!flags() || !s->ObsSourceCurrent() || !frame || !packet || VideoPipe::NeedsSystemFrames(*s))
                    throw std::runtime_error("OBS game capture needs an authorized target and hardware encoder.");
                MonitorTarget monitor{};
                if (!FindMonitor(s->monitorDevice,monitor))
                    throw std::runtime_error("OBS game GPU disappeared.");
                if (av_hwdevice_ctx_create(&device,AV_HWDEVICE_TYPE_D3D11VA,
                    std::to_string(monitor.adapter).c_str(),nullptr,0)<0)
                    throw std::runtime_error("Could not open the OBS game GPU.");
                auto* hw = static_cast<AVD3D11VADeviceContext*>(
                    reinterpret_cast<AVHWDeviceContext*>(device->data)->hwctx);
                if (!OpenObsTexture(hw->device, *s->obsLease, texture, keyed))
                    throw std::runtime_error("Could not open the OBS GPU texture on the game's display adapter.");
                frames = av_hwframe_ctx_alloc(device);
                if (!frames) throw std::runtime_error("Could not allocate OBS hardware frames.");
                auto* fc = reinterpret_cast<AVHWFramesContext*>(frames->data);
                fc->format = AV_PIX_FMT_D3D11;
                fc->sw_format = AV_PIX_FMT_BGRA;
                fc->width = s->outWidth;
                fc->height = s->outHeight;
                if (av_hwframe_ctx_init(frames)<0)
                    throw std::runtime_error("Could not initialize OBS hardware frames.");
                std::string error;
                if (!pipe.OpenEncoder(*s,s->videoKbps,error,frames)) throw std::runtime_error(error);
                auto info = std::make_shared<StreamInfo>();
                info->params=avcodec_parameters_alloc();
                if (!info->params || avcodec_parameters_from_context(info->params,pipe.encoder)<0)
                    throw std::runtime_error("OBS video stream parameters unavailable.");
                info->timeBase=pipe.encoder->time_base;
                int64_t source;
                {
                    std::scoped_lock guard(s->videoLock,s->infoLock);
                    if (!live()) throw std::runtime_error("OBS game authorization expired.");
                    s->preview.Revoke();
                    s->video=info;
                    source=++s->nextSource;
                }
                s->width=s->outWidth; s->height=s->outHeight;
                s->usingDuplication=false; s->usingFallback=false; s->windowMode=true;
                {
                    std::lock_guard guard(s->statsLock);
                    s->videoDescription={false,true,true,s->outWidth,s->outHeight,s->outWidth,s->outHeight,s->videoKbps};
                    s->videoSample.clear();
                }
                int64_t previous=-1, lastKey=-1;
                auto frameDeadline=NowUs()+12'000'000;
                ObsContentSampler content;
                bool retain=false;
                auto encode = [&](AVFrame* input, int64_t slot, bool repeat) {
                    input->pts=slot;
                    input->pict_type=(lastKey<0 || slot-lastKey>=s->fps)?AV_PICTURE_TYPE_I:AV_PICTURE_TYPE_NONE;
                    if (input->pict_type==AV_PICTURE_TYPE_I) lastKey=slot;
                    int submitted=AVERROR(EINVAL);
                    const auto submitStart = diagnostics ? NowUs() : 0;
                    {
                        std::lock_guard guard(s->videoLock);
                        // Epoch + lifetime/revocation only under videoLock.
                        if (s->ReplayEpochCurrentLocked(generation, source))
                        {
                            if (repeat)
                                submitted=pipe.Submit(input);
                            else
                            {
                                // Preserve video -> camera lock order. Never retain
                                // a frame containing a camera overlay for later use.
                                const auto camera = s->camera.LockFrame(NowUs());
                                const bool composed = pipe.cameraOverlay.Apply(input, camera);
                                retain = !camera.pixels && !composed;
                                submitted=pipe.Submit(input);
                                if (submitted >= 0 && camera.pixels)
                                    s->camera.ReportComposition(composed, input->width, input->height);
                            }
                        }
                    }
                    if (diagnostics)
                    {
                        pace.submitPath.Add(NowUs()-submitStart);
                        if (submitted >= 0)
                        {
                            ++pace.submitted;
                            if (repeat) ++pace.repeats;
                        }
                    }
                    // Same bounded, opt-in encoder-input tap as the other
                    // hardware capture paths; no second capture graph.
                    // An unopened/dismissed preview publishes nothing. A concurrent open
                    // can take the next frame; active sampling still checks lifetime
                    // (the pixels were admitted by the display gate before the copy).
                    if (!repeat && submitted >= 0 && s->preview.IsSampling() && live())
                        s->preview.Sample(input,{generation,source,0});
                    if (!flags()) return false;
                    if (submitted<0)
                    {
                        // A frame refused only because the lease ended is not an encoder fault.
                        if (!live()) return false;
                        throw std::runtime_error("OBS game video encode failed.");
                    }
                    const auto drainStart = diagnostics ? NowUs() : 0;
                    int rc;
                    while ((rc=avcodec_receive_packet(pipe.encoder,packet))==0)
                    {
                        if (!flags()) { av_packet_unref(packet); break; }
                        const bool key=(packet->flags&AV_PKT_FLAG_KEY)!=0;
                        if (packet->pts>=0)
                        {
                            std::lock_guard guard(s->videoLock);
                            // PushVideoLocked independently revalidates lifetime/revocation
                            // and epoch before publication; moving an owned packet exposes no data.
                            if (started || key)
                                if (auto* owned=MoveEncodedPacket(packet))
                                {
                                    const int64_t timeUs=owned->pts*1000000/s->fps;
                                    if (!s->PushVideoLocked(owned,timeUs,key,generation,source,NowUs())) continue;
                                    if (diagnostics) ++pace.packets;
                                    if (!started) { started=true; SetEvent(s->videoStarted); }
                                }
                        }
                        av_packet_unref(packet);
                    }
                    if (diagnostics) pace.drainPath.Add(NowUs()-drainStart);
                    if (!flags()) return false;
                    if (rc!=AVERROR(EAGAIN) && rc!=AVERROR_EOF)
                        throw std::runtime_error("OBS game packet encode failed.");
                    return true;
                };
                int64_t nextHealthPublication = 0;
                if (diagnostics) pace.Reset(NowUs());
                // While waiting for a timeline slot, keep immediate process/window and
                // revocation checks, but do not re-enumerate physical displays every ms.
                // Every keyed texture access requires the display gate to prove the
                // window's current monitor (fresh full verification, see FrameGate).
                while (!s->stop && !s->VideoLost() && s->generation == generation &&
                    s->obsLease && s->obsLease->Current())
                {
                    int64_t index=std::max<int64_t>(0,(NowUs()-s->t0)*s->fps/1000000);
                    if (NowUs()>=frameDeadline)
                        throw std::runtime_error(started ? "OBS game video stopped arriving." :
                            "OBS game hook has not delivered a video frame.");
                    // Content health is product state (frozen-hook recovery), not a
                    // diagnostic: a 250 ms 16-tile fingerprint, no readback stall.
                    const auto sampleNow = NowUs();
                    if (sampleNow >= nextHealthPublication)
                    {
                        nextHealthPublication = sampleNow + ObsContentHealth::IntervalUs;
                        std::unique_lock healthGuard(s->contentHealthLock, std::try_to_lock);
                        if (healthGuard && flags())
                            s->contentHealth = ObsHealthPublication::Capture(content.health,
                                s->replaySession, source, generation, sampleNow);
                    }
                    if (diagnostics)
                    {
                        if (pace.Ready(sampleNow))
                        {
                            try
                            {
                                auto sample = pace.Format(sampleNow) + "\n" + content.health.Format(sampleNow);
                                std::lock_guard guard(s->statsLock);
                                s->videoSample = std::move(sample);
                            }
                            catch (...) { /* Optional diagnostics cannot interrupt recording. */ }
                            pace.Reset(sampleNow);
                        }
                    }
                    if (index<=previous) { if (diagnostics) ++pace.timelineWaits; Sleep(1); continue; }
                    // Cached monitor membership; full verification only when the
                    // WatchLoop proof is stale or the window changed monitor,
                    // outside every lock and before the keyed mutex.
                    const auto admitted = gate();
                    if (admitted == ObsFrameGate::End) { sourceEnded = true; break; }
                    if (admitted == ObsFrameGate::Wait)
                    {
                        // Unproven display: never touch the slot. Not a producer
                        // stall; TransientGraceMs bounds this state instead.
                        if (held) av_frame_unref(held);
                        if (diagnostics) ++pace.displayWaits;
                        frameDeadline = std::max(frameDeadline, NowUs() + ObsStallUs);
                        Sleep(1);
                        continue;
                    }
                    // A busy slot never stalls the game or our recorder.
                    HRESULT acquired=keyed->AcquireSync(1,0);
                    if (acquired==WAIT_TIMEOUT || acquired==DXGI_ERROR_WAIT_TIMEOUT) { if (diagnostics) ++pace.slotTimeouts; Sleep(1); continue; }
                    if (acquired!=S_OK) throw std::runtime_error("OBS GPU handoff lost its keyed mutex.");
                    const auto holdStart = diagnostics ? NowUs() : 0;
                    bool copied=false;
                    // Flags only inside the hold; publication re-checks lifetime and epoch.
                    if (flags() && av_hwframe_get_buffer(frames,frame,0)>=0)
                    {
                        auto* dst=reinterpret_cast<ID3D11Texture2D*>(frame->data[0]);
                        if (dst)
                        {
                            hw->lock(hw->lock_ctx);
                            hw->device_context->CopySubresourceRegion(dst,
                                static_cast<UINT>(reinterpret_cast<uintptr_t>(frame->data[1])),
                                0,0,0,texture.Get(),0,nullptr);
                            hw->device_context->Flush();
                            hw->unlock(hw->lock_ctx);
                            copied=hw->device->GetDeviceRemovedReason()==S_OK;
                        }
                    }
                    const auto released = keyed->ReleaseSync(0);
                    if (diagnostics) pace.slotHold.Add(NowUs()-holdStart);
                    if (released!=S_OK || !copied)
                    {
                        av_frame_unref(frame);
                        if (!live()) break;
                        throw std::runtime_error("OBS GPU frame copy failed.");
                    }
                    if (diagnostics) ++pace.copies;
                    if (previous >= 0 && index > previous + 1)
                    {
                        const auto missing = index - previous - 1;
                        s->dropped += missing;
                        if (diagnostics) pace.missingSlots += missing;
                    }
                    {
                        const auto now = NowUs();
                        content.health.Copy(now, previous >= 0 && index > previous + 1
                            ? static_cast<uint64_t>(index - previous - 1) : 0);
                        // Outside keyed mutex and videoLock; before camera composition.
                        if (content.Due(now) && flags())
                        {
                            hw->lock(hw->lock_ctx);
                            content.Sample(hw->device, hw->device_context,
                                reinterpret_cast<ID3D11Texture2D*>(frame->data[0]),
                                static_cast<UINT>(reinterpret_cast<uintptr_t>(frame->data[1])), now);
                            hw->unlock(hw->lock_ctx);
                        }
                    }
                    frameDeadline=NowUs()+ObsStallUs;
                    // Fill only short scheduling holes after a fresh, admitted
                    // copy. No submissions while waiting on a producer or display.
                    // Keep the true missing-slot and content-health counters above.
                    const int fills = ObsGapRepeats(previous, index, held && held->buf[0]);
                    bool ok=true;
                    for (int n=fills; n>0 && ok; --n)
                        ok=encode(held,index-n,true);
                    retain=false;
                    if (!ok || !encode(frame,index,false)) break;
                    if (held)
                    {
                        av_frame_unref(held);
                        if (retain) av_frame_move_ref(held,frame);
                    }
                    av_frame_unref(frame);
                    previous=index;
                    const int64_t now=NowUs();
                    {
                        std::lock_guard guard(s->statsLock);
                        s->frameTimes.push_back(now);
                        while (!s->frameTimes.empty() && s->frameTimes.front()<now-1000000)
                            s->frameTimes.pop_front();
                    }
                }
                // A definite display mismatch, exhausted transient grace or ended
                // lease is source loss. Stop and generation changes are not.
                if (!s->stop && s->generation==generation && (sourceEnded || !s->ObsLeaseLive()))
                    s->InvalidateVideo(VideoLoss::WindowChanged);
                if (!started) fail("OBS game capture ended before its first frame.");
            }
            catch (const std::exception& ex) { fail(ex.what()); }
            av_frame_free(&held);
            av_frame_free(&frame);
            av_packet_free(&packet);
            pipe.Close();
            av_buffer_unref(&frames);
            keyed.Reset(); texture.Reset();
            av_buffer_unref(&device);
            timeEndPeriod(1);
            if (SUCCEEDED(apartment)) CoUninitialize();
            s->runningVideoThreads--;
        }

        void VideoLoop(std::shared_ptr<Engine::Shared> s, int generation)
        {
            PhysicalDpi dpi;
            if (s->companionMode) { GroupVideoLoop(s,generation); return; }
            if (s->IsObsGame()) { ObsVideoLoop(s,generation); return; }
            s->runningVideoThreads++;
            const HRESULT apartment = CoInitializeEx(nullptr, COINIT_MULTITHREADED);
            // The capture source paces frames with short sleeps; at the default 15.6 ms timer granularity
            // a 60 fps frame interval often turns into two.
            timeBeginPeriod(1);
            AVBufferRef* device = nullptr;
            AVFrame* frame = av_frame_alloc();
            AVPacket* packet = av_packet_alloc();
            VideoPipe pipe;
            FlatWatch flat;
            bool reportStart = generation == 0; // the first thread tells Start how it went
            bool restartFailureReported = false;
            int64_t lastIndex = -1, lastKeyIndex = -1;
            int64_t retryDuplicationUs = 0, retryDuplicationWait = 5'000'000;
            int duplicationBusy = 0;
            AVRational sourceBase{ 1, 1000000 };
            int64_t sourceOffsetUs = INT64_MIN; // maps the capture source's timestamps onto the engine clock
            int64_t lastWindowPts = AV_NOPTS_VALUE;
            const bool fixedGameWindow = s->FixedGameWindow();
            int windowRevision = s->windowPauseRevision;
            int64_t resumeFloorUs = 0;
            bool forceRestoreKey = false;
            // Encoders may emit an older frame on a later submit. Match the packet
            // to its original slot instead of classifying it by the current input.
            struct WindowSlot { int64_t index; int revision; };
            std::deque<WindowSlot> realWindowSlots;
            auto windowInterrupted = [&] {
                return fixedGameWindow && (s->windowPausedAt || windowRevision != s->windowPauseRevision);
            };
            const bool diagnostics = s->videoOptions.diagnostics != 0;
            int64_t paceStartUs = 0, paceWaitUs = 0, paceEncodeUs = 0, paceFrames = 0, paceSkipped = 0, paceCaptured = 0;
            int64_t source = 0;
            struct
            {
                int64_t scaleUs = 0, scaled = 0, rejected = 0;
                int64_t submitUs = 0, drainUs = 0, ringUs = 0, packets = 0;
                int64_t maxWaitUs = 0, maxSubmitUs = 0, repeated = 0;
            } timing;
            HMONITOR boundMonitor = nullptr;
            int64_t nextDisplayCheck = 0;
            // Stationary authorized display (Graphics Capture): the last real frame, before camera composition,
            // held by reference for StillRepeat. Desktop Duplication repeats frames itself (dup_frames).
            AVFrame* held = av_frame_alloc();
            AVFrame* repeat = av_frame_alloc();
            StillRepeat still;
            bool repeatStatic = false, lastRepeated = false;
            auto current = [&] { return !s->stop && !s->VideoLost() && s->generation == generation; };
            auto verifySource = [&](bool checkDisplay) {
                auto loss = s->RequiresVisibleGame() ? CheckGameWindow(s->game, s->gameProcess, boundMonitor, !s->FixedGameWindow(), s->windowPausedAt != 0) :
                    GameOnMonitor(s->game, s->gameProcess, boundMonitor) ? VideoLoss::None : VideoLoss::Interrupted;
                if (loss == VideoLoss::None && checkDisplay && !MatchesDisplayIdentity(s->monitorDevice, s->displayIdentity))
                    loss = s->RequiresVisibleGame() ? VideoLoss::WindowChanged : VideoLoss::DisplayChanged;
                if (loss == VideoLoss::None) return true;
                if (current() && loss == VideoLoss::WindowMinimized && fixedGameWindow &&
                    MatchesDisplayIdentity(s->monitorDevice, s->displayIdentity))
                    return s->PauseWindow(NowUs());
                if (current()) s->InvalidateVideo(loss);
                return false;
            };
            auto closeCapture = [&] {
                if (s->generation == generation) s->preview.Revoke();
                av_frame_unref(held);
                still.Reset();
                realWindowSlots.clear();
                lastRepeated = false;
                pipe.Close();
                av_buffer_unref(&device);
            };
            // Places `f` in grid slot `index` (camera composed at its capture time) and submits it; `f` is released.
            auto submit = [&](AVFrame* f, int64_t index, int64_t captureUs, int64_t now, bool hold) {
                f->pts = index;
                // A keyframe at least once a second by the clock, not only every `fps` frames: when the picture barely
                // changes Graphics Capture sends few frames, and a clip can only start on a keyframe.
                if (lastKeyIndex < 0 || index - lastKeyIndex >= s->fps)
                {
                    f->pict_type = AV_PICTURE_TYPE_I;
                    lastKeyIndex = index;
                }
                else f->pict_type = AV_PICTURE_TYPE_NONE;
                if (hold)
                {
                    av_frame_unref(held);
                    if (av_frame_ref(held, f) < 0) av_frame_unref(held);
                }
                int ret;
                {
                    const auto camera = s->camera.LockFrame(std::min(now, s->t0 + captureUs));
                    const bool cameraComposed = pipe.cameraOverlay.Apply(f, camera);
                    ret = pipe.Submit(f);
                    if (ret >= 0 && camera.pixels)
                        s->camera.ReportComposition(cameraComposed, f->width, f->height);
                }
                if (ret >= 0 && fixedGameWindow && !lastRepeated)
                    realWindowSlots.push_back({index, windowRevision});
                if (ret >= 0 && current() && !windowInterrupted()) s->preview.Sample(f,{generation,source,0});
                av_frame_unref(f);
                return ret;
            };
            // Moves every finished packet into the replay buffer; true if a non-authorized keyframe looks flat.
            auto drain = [&](int64_t now) {
                bool flatPicture = false;
                while (avcodec_receive_packet(pipe.encoder, packet) == 0)
                {
                    bool key = (packet->flags & AV_PKT_FLAG_KEY) != 0;
                    int flatBelow = s->testFlatBelow > 0 ? s->testFlatBelow.load() : std::max(4096, pipe.encoder->width * pipe.encoder->height / 1000);
                    if (!s->AuthorizedVideo() && key && flat.Keyframe(packet->size, flatBelow, now)) flatPicture = true;
                    int64_t timeUs = packet->pts * 1000000 / s->fps;
                    while (!realWindowSlots.empty() && realWindowSlots.front().index < packet->pts)
                        realWindowSlots.pop_front();
                    const bool heldWindowFrame = fixedGameWindow &&
                        (realWindowSlots.empty() || realWindowSlots.front().index != packet->pts);
                    const int64_t ringStartUs = diagnostics ? NowUs() : 0;
                    {
                        std::lock_guard guard(s->videoLock);
                        if (current())
                            if (auto* owned = MoveEncodedPacket(packet))
                                s->PushVideoLocked(owned, timeUs, key, generation, source, NowUs(), {}, heldWindowFrame,
                                    fixedGameWindow && !heldWindowFrame ? realWindowSlots.front().revision : -1);
                    }
                    if (diagnostics)
                    {
                        ++timing.packets;
                        timing.ringUs += NowUs() - ringStartUs;
                    }
                    av_packet_unref(packet);
                }
                return flatPicture;
            };
            auto countFrame = [&](int64_t now) {
                std::lock_guard guard(s->statsLock);
                s->frameTimes.push_back(now);
                while (!s->frameTimes.empty() && s->frameTimes.front() < now - 1000000) s->frameTimes.pop_front();
            };
            // Repeats the held frame into the slots it truthfully covers before `before`. False: video was invalidated.
            auto repeatHeld = [&](int64_t elapsedUs, int64_t before, int64_t pause = 0) {
                for (int64_t next; held->buf[0] && (next = still.Next(elapsedUs, lastIndex, before)) >= 0;)
                {
                    if (!current()) return false;
                    if (pause ? s->windowPausedAt != pause : windowInterrupted()) return true;
                    if (av_frame_ref(repeat, held) < 0) { s->InvalidateVideo(); return false; }
                    const int64_t now = NowUs();
                    lastIndex = next;
                    lastRepeated = true;
                    if (submit(repeat, next, next * 1000000 / s->fps, now, false) < 0) { s->InvalidateVideo(); return false; }
                    if (fixedGameWindow)
                    {
                        std::lock_guard guard(s->videoLock);
                        if (!windowInterrupted() && s->ReplayEpochCurrentLocked(generation, source))
                            ++s->windowFlow.pending;
                    }
                    drain(now);
                    if (!fixedGameWindow) countFrame(now);
                    if (diagnostics) ++timing.repeated;
                }
                return true;
            };

            while (current())
            {
                if (const int64_t pause = s->windowPausedAt)
                {
                    // Never read WGC or fall back to the desktop during grace.
                    // The watchdog checks owner/display and expires the grace period.
                    const int64_t now = NowUs();
                    const bool checkDisplay = now >= nextDisplayCheck;
                    if (checkDisplay)
                    {
                        if (!verifySource(true)) break;
                        nextDisplayCheck = now + 250'000;
                    }
                    const int64_t elapsed = now - s->t0;
                    if (!held->buf[0]) { s->InvalidateVideo(); break; }
                    still.Polled(elapsed, s->fps, checkDisplay);
                    if (!repeatHeld(elapsed, elapsed * s->fps / 1'000'000 + 1, pause)) break;
                    Sleep(10);
                    continue;
                }
                if (fixedGameWindow && windowRevision != s->windowPauseRevision)
                {
                    {
                        std::lock_guard guard(s->videoLock);
                        if (s->windowPausedAt) continue;
                        windowRevision = s->windowPauseRevision;
                        resumeFloorUs = s->resumeKeyUs;
                        forceRestoreKey = true;
                    }
                    // Keep the held picture through stale WGC reads. The first
                    // accepted real frame must be a key even if repeats intervened.
                    nextDisplayCheck = 0;
                }
                if (!pipe.graph)
                {
                    std::string error;
                    MonitorTarget monitor;
                    Area area;
                    HWND window;
                    int windowWidth, windowHeight, kbps;
                    {
                        std::lock_guard guard(s->targetLock);
                        window = s->window;
                        windowWidth = s->windowWidth;
                        windowHeight = s->windowHeight;
                        kbps = window ? s->windowKbps : s->videoKbps;
                    }
                    if (s->FixedGameWindow())
                    {
                        window = s->game.handle;
                        windowWidth = s->outWidth;
                        windowHeight = s->outHeight;
                        kbps = s->videoKbps;
                    }
                    bool ok;
                    if (window && !s->FixedGameWindow())
                    {
                        // The graphics card of the monitor the window is on.
                        MONITORINFOEXW info{};
                        info.cbSize = sizeof info;
                        ok = GetMonitorInfoW(MonitorFromWindow(window, MONITOR_DEFAULTTONEAREST), &info) && FindMonitor(info.szDevice, monitor);
                        if (!ok) error = "The game window's monitor wasn't found.";
                    }
                    else
                    {
                        ok = FindMonitor(s->monitorDevice, monitor)
                            && MatchesDisplayIdentity(s->monitorDevice, s->displayIdentity);
                        boundMonitor = reinterpret_cast<HMONITOR>(monitor.hmonitor);
                        if (ok) ok = verifySource(false);
                        if (!ok) error = s->RequiresVisibleGame() ? GameWindowError(s->videoLoss) :
                            "The authorized display or game location changed before capture could start.";
                    }
                    if (ok)
                    {
                        area = CenterArea(monitor.width, monitor.height, s->aspectWidth, s->aspectHeight);
                        int ret = av_hwdevice_ctx_create(&device, AV_HWDEVICE_TYPE_D3D11VA, std::to_string(monitor.adapter).c_str(), nullptr, 0);
                        if (ret < 0)
                        {
                            ok = false;
                            error = "Couldn't open the graphics card: " + AvError(ret);
                        }
                    }
                    if (s->FixedGameWindow() || window)
                    {
                        if (ok && s->FixedGameWindow() && ProbeWindowItemRefusal(window))
                        {
                            ok = false;
                            s->windowCaptureUnavailable = verifySource(true);
                            error = s->windowCaptureUnavailable ? "Windows Graphics Capture could not open the game window." :
                                GameWindowError(s->videoLoss);
                        }
                        else if (ok && !pipe.BuildWindow(*s, window, windowWidth, windowHeight, device, error))
                        {
                            ok = false;
                            // FFmpeg graph failure does not identify the stage (item, conversion, sink,
                            // configuration). Never widen capture scope on an ambiguous failure.
                            if (s->FixedGameWindow() && !verifySource(true))
                                error = GameWindowError(s->videoLoss);
                        }
                    }
                    else if (ok && s->videoOptions.backend == 4 && ProbeMonitorItemRefusal(boundMonitor))
                    {
                        // Exact item refusal, before starting a frame pool/graph.
                        // Re-check identity; only a current source can be refused-and-released.
                        ok = false;
                        s->windowCaptureUnavailable = verifySource(true);
                        error = s->windowCaptureUnavailable ? "Windows Graphics Capture could not open the authorized monitor." :
                            "The authorized monitor changed before capture could start.";
                    }
                    else ok = ok && pipe.Build(*s, monitor, area, device, kbps, error);
                    // Desktop Duplication is refused while an older capture thread still holds it; that one usually
                    // lets go within moments, so try again briefly before settling for Graphics Capture.
                    if (ok && pipe.fallback && duplicationBusy < 3 && current())
                    {
                        duplicationBusy++;
                        closeCapture();
                        Sleep(500);
                        continue;
                    }
                    duplicationBusy = 0;
                    if (window) ok = ok && pipe.OpenEncoder(*s, kbps, error);
                    MonitorTarget confirmed;
                    if (ok && !s->displayIdentity.empty() &&
                        (!verifySource(true) || !FindMonitor(s->monitorDevice, confirmed) ||
                            confirmed.hmonitor != monitor.hmonitor || confirmed.adapter != monitor.adapter ||
                            confirmed.output != monitor.output))
                    {
                        ok = false;
                        error = s->RequiresVisibleGame() ? GameWindowError(s->videoLoss) :
                            "The authorized display or game location changed while capture was starting.";
                    }
                    if (!ok)
                    {
                        closeCapture();
                        if (reportStart)
                        {
                            s->startError = error;
                            SetEvent(s->videoStarted);
                            break;
                        }
                        if (s->FixedGameWindow() || (!s->displayIdentity.empty() && (!boundMonitor || !verifySource(true))))
                        {
                            if (current()) s->InvalidateVideo();
                            break;
                        }
                        if (!restartFailureReported) Log(LogCategory::Capture, "Capture restart failed", LogSeverity::Error);
                        restartFailureReported = true;
                        Sleep(1000);
                        continue;
                    }
                    restartFailureReported = false;

                    auto info = std::make_shared<StreamInfo>();
                    info->params = avcodec_parameters_alloc();
                    avcodec_parameters_from_context(info->params, pipe.encoder);
                    info->timeBase = pipe.encoder->time_base;
                    {
                        std::scoped_lock guard(s->videoLock, s->infoLock);
                        if (!current()) break;
                        if (s->video && !SameVideoFormat(*s->video, *info))
                        {
                            Log(LogCategory::Capture, "Video format changed; starting a new replay buffer");
                            s->ring.Clear();
                        }
                        s->preview.Revoke();
                        s->video = info;
                        source = ++s->nextSource;
                    }
                    s->width = pipe.encoder->width;
                    s->height = pipe.encoder->height;
                    s->usingDuplication = pipe.duplication;
                    s->usingFallback = pipe.fallback;
                    s->windowMode = window != nullptr;
                    {
                        RECT client{};
                        bool hasClient = window && GetClientRect(window, &client);
                        std::lock_guard guard(s->statsLock);
                        s->videoDescription = { pipe.duplication, window != nullptr, hasClient,
                            window ? (hasClient ? static_cast<int>(client.right - client.left) : windowWidth) : area.width,
                            window ? (hasClient ? static_cast<int>(client.bottom - client.top) : windowHeight) : area.height,
                            pipe.encoder->width, pipe.encoder->height, kbps };
                        s->videoSample.clear();
                        s->frameTimes.clear();
                        paceStartUs = diagnostics ? NowUs() : 0;
                        paceWaitUs = paceEncodeUs = paceFrames = paceSkipped = paceCaptured = 0;
                        timing = {};
                    }
                    lastKeyIndex = -1;
                    repeatStatic = !pipe.duplication && s->AuthorizedVideo() &&
                        ((s->videoOptions.backend == 4 && !window) || (fixedGameWindow && window == s->game.handle));
                    if (pipe.fallback) retryDuplicationUs = NowUs() + retryDuplicationWait;
                    else retryDuplicationWait = 5'000'000;
                    s->lastFrameUs = NowUs(); // the watchdog counts from here until the first frame
                    sourceBase = av_buffersink_get_time_base(pipe.sink);
                    sourceOffsetUs = INT64_MIN;
                    lastWindowPts = AV_NOPTS_VALUE;
                    Log(LogCategory::Capture, pipe.duplication ? "Desktop Duplication capture started" :
                        window ? "Windows Graphics Capture started for a window" : "Windows Graphics Capture started for a display");
                    if (reportStart)
                    {
                        reportStart = false;
                        SetEvent(s->videoStarted);
                    }
                }

                if (s->game.handle && !s->RequiresVisibleGame() && !verifySource(false)) break;

                // Tests: hang the way a capture call that doesn't return would.
                if (int freeze = s->testFreezeMs.exchange(0); freeze > 0) Sleep(freeze);

                int64_t waitStartUs = diagnostics ? NowUs() : 0;
                int ret = fixedGameWindow ? pipe.windowReader.Poll(pipe.sink, frame, windowRevision)
                    : av_buffersink_get_frame(pipe.sink, frame);
                int64_t gotFrameUs = diagnostics || !s->displayIdentity.empty() ? NowUs() : 0;
                // Tests: polls see no new frame, the way they do while the display shows no change.
                if (int64_t quiet = s->testQuietUntilUs.load(std::memory_order_relaxed); quiet && ret >= 0 && NowUs() < quiet)
                {
                    av_frame_unref(frame);
                    ret = AVERROR(EAGAIN);
                }
                if (!current())
                {
                    av_frame_unref(frame);
                    break;
                }
                bool checkDisplay = !s->displayIdentity.empty() &&
                    ((ret < 0 && ret != AVERROR(EAGAIN)) || gotFrameUs >= nextDisplayCheck);
                if ((s->game.handle || checkDisplay) && !verifySource(checkDisplay))
                {
                    av_frame_unref(frame);
                    break;
                }
                if (windowInterrupted()) { av_frame_unref(frame); continue; }
                if (checkDisplay) nextDisplayCheck = gotFrameUs + 250'000;
                if (fixedGameWindow && checkDisplay)
                {
                    std::lock_guard guard(s->videoLock);
                    s->NoteWindowLocked(generation, source, gotFrameUs, false);
                }
                const int64_t pollUs = gotFrameUs - s->t0;
                if (repeatStatic) still.Polled(pollUs, s->fps, checkDisplay);
                if (ret < 0)
                {
                    if (s->AuthorizedVideo() && ret == AVERROR(EAGAIN))
                    {
                        // No change on screen: the held picture is still what the display shows.
                        if (repeatStatic && !repeatHeld(pollUs, StillRepeat::DueBefore(pollUs, s->fps))) break;
                        Sleep(1);
                        continue;
                    }
                    if (s->AuthorizedVideo())
                    {
                        if (fixedGameWindow)
                            Log(LogCategory::Capture, "Game-window capture stopped reading frames", LogSeverity::Warning, ret);
                        s->InvalidateVideo(VideoLoss::FrameReadFailed);
                        break;
                    }
                    Log(LogCategory::Capture, "Capture interrupted; restarting", LogSeverity::Warning, ret);
                    closeCapture();
                    Sleep(500);
                    continue;
                }
                if (s->rebuildRequested.exchange(false))
                {
                    av_frame_unref(frame);
                    Log(LogCategory::Capture, "Display changed; restarting capture");
                    closeCapture();
                    continue;
                }
                // The pinned HWND source supplies one compositor timestamp per captured frame.
                // Discard old frames before the slot clock can re-anchor them as fresh video.
                if (fixedGameWindow && !TakeNewWindowFrame(frame->pts, lastWindowPts))
                {
                    av_frame_unref(frame);
                    continue;
                }
                if (diagnostics)
                {
                    ++paceCaptured;
                    const int64_t waitUs = gotFrameUs - waitStartUs;
                    paceWaitUs += waitUs;
                    timing.maxWaitUs = std::max(timing.maxWaitUs, waitUs);
                }

                std::string scaleError;
                if (!pipe.scaler.Apply(frame, scaleError))
                {
                    av_frame_unref(frame);
                    if (s->AuthorizedVideo()) { s->InvalidateVideo(); break; }
                    Log(LogCategory::Capture, "Video scaling failed; restarting capture", LogSeverity::Error);
                    closeCapture();
                    Sleep(500);
                    continue;
                }

                // Place the frame on the fixed frame-rate grid by when it was captured. The source's own
                // timestamps are exact; anchor them to the engine clock once (again if they ever drift apart).
                int64_t now = NowUs();
                if (diagnostics && pipe.scaler.Frames())
                {
                    timing.scaleUs += now - gotFrameUs;
                    ++timing.scaled;
                }
                int64_t captureUs = now - s->t0;
                if (frame->pts != AV_NOPTS_VALUE)
                {
                    int64_t sourceUs = av_rescale_q(frame->pts, sourceBase, AVRational{ 1, 1000000 });
                    // A second compositor buffer may already be queued behind the
                    // read discarded on restore. Never re-anchor that old image.
                    if (resumeFloorUs && (sourceOffsetUs == INT64_MIN || sourceUs + sourceOffsetUs < resumeFloorUs))
                    {
                        av_frame_unref(frame);
                        continue;
                    }
                    // The first WGC read can wait in the compositor queue. If
                    // later reads arrive faster, that initial delay must not put
                    // their PTS in the future: Stop cannot retract written frames.
                    if (sourceOffsetUs == INT64_MIN || std::llabs(sourceUs + sourceOffsetUs - captureUs) > 200000 ||
                        (fixedGameWindow && sourceUs + sourceOffsetUs > captureUs))
                        sourceOffsetUs = captureUs - sourceUs;
                    captureUs = sourceUs + sourceOffsetUs;
                }
                int64_t index = FrameSlot(static_cast<double>(captureUs) * s->fps / 1e6, lastIndex, lastRepeated);
                if (resumeFloorUs && index >= 0)
                {
                    // Rounding down could leave the restored keyframe before authorization.
                    index = std::max<int64_t>(index, (resumeFloorUs * s->fps + 999'999) / 1'000'000);
                    resumeFloorUs = 0;
                }
                if (index < 0)
                {
                    if (diagnostics) ++timing.rejected;
                    av_frame_unref(frame);
                    continue;
                }
                // The display kept showing the held picture until this change: it fills the slots skipped since.
                if (repeatStatic && index > lastIndex + 1 && !repeatHeld(pollUs, index))
                {
                    av_frame_unref(frame);
                    break;
                }
                if (windowInterrupted()) { av_frame_unref(frame); continue; }
                if (lastIndex >= 0 && index > lastIndex + 1 && pipe.duplication) s->dropped += index - lastIndex - 1;
                if (diagnostics && lastIndex >= 0 && index > lastIndex + 1) paceSkipped += index - lastIndex - 1;
                lastIndex = index;
                lastRepeated = false;
                const int64_t submitStartUs = diagnostics ? NowUs() : 0;
                if (forceRestoreKey) { lastKeyIndex = -1; forceRestoreKey = false; }
                ret = submit(frame, index, captureUs, now, repeatStatic);
                const int64_t submitEndUs = diagnostics ? NowUs() : 0;
                if (ret < 0)
                {
                    if (s->AuthorizedVideo()) { s->InvalidateVideo(); break; }
                    Log(LogCategory::Capture, "Encoding failed; restarting capture", LogSeverity::Error, ret);
                    closeCapture();
                    continue;
                }
                if (diagnostics)
                {
                    const int64_t submitUs = submitEndUs - submitStartUs;
                    timing.submitUs += submitUs;
                    timing.maxSubmitUs = std::max(timing.maxSubmitUs, submitUs);
                }
                if (fixedGameWindow)
                {
                    std::lock_guard guard(s->videoLock);
                    if (!windowInterrupted()) s->NoteWindowLocked(generation, source, now, true);
                }
                const bool flatPicture = drain(now);
                if (!s->AuthorizedVideo()) s->lastFrameUs = now;
                if (diagnostics)
                {
                    const int64_t pipelineEndUs = NowUs();
                    paceEncodeUs += pipelineEndUs - gotFrameUs;
                    timing.drainUs += pipelineEndUs - submitEndUs;
                    if (++paceFrames; pipelineEndUs - paceStartUs >= 5'000'000)
                    {
                        double seconds = (pipelineEndUs - paceStartUs) / 1e6;
                        char sample[700];
                        snprintf(sample, sizeof sample,
                            "%.1f source / %.1f submitted / %.1f encoded FPS | %lld same-slot rejects | %lld missing timeline slots | %lld static repeats\n"
                            "CPU wall time in ms: source wait %.2f (max %.2f), accepted frame pipeline %.2f, "
                            "local scale %.2f (%lld frames), submit %.2f (max %.2f), output handling %.2f, replay insertion %.2f per packet",
                            paceCaptured / seconds, paceFrames / seconds, timing.packets / seconds,
                            static_cast<long long>(timing.rejected), static_cast<long long>(paceSkipped), static_cast<long long>(timing.repeated),
                            paceWaitUs / 1000.0 / paceCaptured, timing.maxWaitUs / 1000.0, paceEncodeUs / 1000.0 / paceFrames,
                            timing.scaled ? timing.scaleUs / 1000.0 / timing.scaled : 0.0, static_cast<long long>(timing.scaled),
                            timing.submitUs / 1000.0 / paceFrames, timing.maxSubmitUs / 1000.0,
                            timing.drainUs / 1000.0 / paceFrames, timing.packets ? timing.ringUs / 1000.0 / timing.packets : 0.0);
                        std::lock_guard guard(s->statsLock);
                        s->videoSample = sample;
                        paceStartUs = pipelineEndUs;
                        paceWaitUs = paceEncodeUs = paceFrames = paceSkipped = paceCaptured = 0;
                        timing = {};
                    }
                }
                countFrame(now);
                if (flatPicture)
                {
                    Log(LogCategory::Capture, "Flat picture detected; restarting capture", LogSeverity::Warning);
                    flat.Restarted();
                    closeCapture();
                }
                else if (pipe.fallback && now >= retryDuplicationUs)
                {
                    // Desktop Duplication may be free again (an old capture that held it has finished).
                    Log(LogCategory::Capture, "Retrying desktop duplication");
                    retryDuplicationWait = std::min<int64_t>(retryDuplicationWait * 2, 60'000'000);
                    closeCapture();
                }
            }

            closeCapture();
            av_packet_free(&packet);
            av_frame_free(&frame);
            av_frame_free(&repeat);
            av_frame_free(&held);
            timeEndPeriod(1);
            if (SUCCEEDED(apartment)) CoUninitialize();
            s->runningVideoThreads--;
        }
    }

    // ---------------------------------------------------------------------------------------------
    // Engine
    // ---------------------------------------------------------------------------------------------

    namespace
    {
        // Tests only. One pending fixture plan, consumed by the next Engine.
        constexpr ULONGLONG FixtureAudioLifetimeMs = 30000;
        constexpr int FixtureAudioMaxStems = 3;
        std::mutex g_fixtureAudioLock;
        std::vector<std::pair<DWORD, int64_t>> g_fixtureAudio;
        ULONGLONG g_fixtureAudioArmedAt = 0;
    }

    bool Engine::ArmFixtureAudio(const uint32_t* pids, const int64_t* started, int count)
    {
        std::lock_guard guard(g_fixtureAudioLock);
        g_fixtureAudio.clear();
        g_fixtureAudioArmedAt = 0;
        if (count == 0) return true;
        if (!pids || !started || count < 0 || count > FixtureAudioMaxStems) return false;
        std::vector<std::pair<DWORD, int64_t>> plan;
        for (int i = 0; i < count; ++i)
        {
            // Never this process (its tree would contain every other stem), the
            // idle/system pseudo-processes, an unbound PID, or a duplicate.
            if (pids[i] == 0 || pids[i] == 4 || pids[i] == GetCurrentProcessId() || started[i] <= 0) return false;
            for (const auto& entry : plan)
                if (entry.first == pids[i]) return false;
            plan.emplace_back(pids[i], started[i]);
        }
        g_fixtureAudio = std::move(plan);
        g_fixtureAudioArmedAt = GetTickCount64();
        return true;
    }

    bool Engine::TakeArmedFixtureAudio(std::vector<FixtureStem>& stems, ULONGLONG now)
    {
        std::lock_guard guard(g_fixtureAudioLock);
        stems.clear();
        const bool armed = !g_fixtureAudio.empty();
        if (armed && now >= g_fixtureAudioArmedAt && now - g_fixtureAudioArmedAt <= FixtureAudioLifetimeMs)
            for (const auto& entry : g_fixtureAudio) stems.push_back(FixtureStem{ entry.first, entry.second, -1 });
        g_fixtureAudio.clear();
        g_fixtureAudioArmedAt = 0;
        return armed;
    }

    bool Engine::TestFixtureAudioArming()
    {
        std::vector<FixtureStem> stems;
        const DWORD self = GetCurrentProcessId();
        const DWORD other = self == 1000 ? 1001 : 1000, third = self == 2000 ? 2001 : 2000;
        const uint32_t two[] = { other, third }, dup[] = { other, other }, withSelf[] = { other, self },
            pseudo[] = { 4 }, zero[] = { 0 }, four[] = { other, third, other + 2, third + 2 };
        const int64_t stamps[] = { 7, 8, 9, 10 }, unbound[] = { 7, 0 };
        auto nothingPending = [&] { return !TakeArmedFixtureAudio(stems, GetTickCount64()) && stems.empty(); };
        // Invalid plans leave nothing armed, even after a valid one.
        if (!ArmFixtureAudio(two, stamps, 2)) return false;
        for (auto refused : { ArmFixtureAudio(dup, stamps, 2), ArmFixtureAudio(withSelf, stamps, 2),
                ArmFixtureAudio(pseudo, stamps, 1), ArmFixtureAudio(zero, stamps, 1), ArmFixtureAudio(four, stamps, 4),
                ArmFixtureAudio(two, unbound, 2), ArmFixtureAudio(nullptr, stamps, 1), ArmFixtureAudio(two, stamps, -1) })
            if (refused || !nothingPending()) return false;
        // count 0 disarms.
        if (!ArmFixtureAudio(two, stamps, 2) || !ArmFixtureAudio(nullptr, nullptr, 0) || !nothingPending()) return false;
        // Fresh: exact stems, then one-shot.
        if (!ArmFixtureAudio(two, stamps, 2)) return false;
        if (!TakeArmedFixtureAudio(stems, GetTickCount64()) || stems.size() != 2 ||
            stems[0].pid != other || stems[0].started != 7 || stems[1].pid != third || stems[1].started != 8 ||
            stems[0].track != -1 || !nothingPending()) return false;
        // Stale: reported as armed (so Start refuses) but yields no stems; also consumed.
        if (!ArmFixtureAudio(two, stamps, 2)) return false;
        ULONGLONG armedAt;
        {
            std::lock_guard guard(g_fixtureAudioLock);
            armedAt = g_fixtureAudioArmedAt;
        }
        if (!TakeArmedFixtureAudio(stems, armedAt + FixtureAudioLifetimeMs + 1) || !stems.empty() || !nothingPending())
            return false;
        return true;
    }

    int Engine::DisplayAdapterIndex(const wchar_t* device)
    {
        MonitorTarget monitor{};
        return device && *device && FindMonitor(device, monitor) ? monitor.adapter : -1;
    }

    bool Engine::CheckAppAudio(const AppAudioPlan& apps)
    {
        // A selected root captures its entire Windows process tree. Reject
        // nested selections and ancestry that cannot be proved disjoint.
        // Parentage cannot change for a living process. Check once at admission,
        // then let each AudioSource hold and monitor the exact process object.
        const auto created = [](DWORD pid) -> int64_t {
            HANDLE process = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION | SYNCHRONIZE, FALSE, pid);
            if (!process) return 0;
            FILETIME start{}, exit{}, kernel{}, user{};
            const bool alive = GetProcessTimes(process, &start, &exit, &kernel, &user) &&
                WaitForSingleObject(process, 0) == WAIT_TIMEOUT;
            CloseHandle(process);
            return alive ? static_cast<int64_t>(start.dwHighDateTime) << 32 | start.dwLowDateTime : 0;
        };
        for (int i = 0; i < apps.count; ++i)
            if (created(apps.roots[i].pid) != apps.roots[i].started) return false;
        HANDLE snapshot = CreateToolhelp32Snapshot(TH32CS_SNAPPROCESS, 0);
        if (snapshot == INVALID_HANDLE_VALUE) return false;
        const DWORD self = GetCurrentProcessId();
        const bool valid = apps.Disjoint(self, created(self), [&](DWORD pid, uint32_t& parent, int64_t& stamp) {
            PROCESSENTRY32W entry{};
            entry.dwSize = sizeof(entry);
            for (BOOL more = Process32FirstW(snapshot, &entry); more; more = Process32NextW(snapshot, &entry))
                if (entry.th32ProcessID == pid)
                {
                    parent = entry.th32ParentProcessID;
                    stamp = parent > 4 ? created(parent) : 0;
                    return true;
                }
            return false;
        });
        CloseHandle(snapshot);
        return valid && AppAudioAvailable();
    }

    bool Engine::UpdateMixer(int64_t id, const MixerSource* sources, int count)
    {
        std::lock_guard guard(sourcesLock_);
        if (audioMuted_ || !id || id != apps_.mixerId || shared_->stop || count < 0 || count > 64 || (count && !sources)) return false;
        for (int i=0; i<count; ++i)
        {
            const auto& s = sources[i];
            if (s.track < 0 || s.track >= apps_.count || s.pid <= 4 || DWORD(s.pid) == GetCurrentProcessId() ||
                s.started <= 0 || s.gain <= 0 || s.gain > 22500) return false;
            for (int j=0; j<i; ++j) if (sources[j].pid == s.pid) return false;
        }
        // Capture only live session owners. Never subtract from a desktop mix.
        // Each worker holds its process creation stamp for its entire lifetime.
        std::erase_if(mixerSources_,[&](const auto& item) {
            return !count || item.second->TestFinished() ||
                std::find(sources,sources+count,item.first)==sources+count;
        });
        for (int i=0; i<count; ++i)
        {
            const auto& s = sources[i];
            if (mixerSources_.contains(s)) continue;
            auto sink = std::make_unique<MixerSink>(*tracks_[s.track]->mixer,SampleRate,s.gain / 10000.f);
            mixerSources_.emplace(s,std::make_unique<AudioSource>(SourceKind::ProcessInclude,s.pid,L"",
                SampleRate,std::move(sink),s.track,false,0,s.started));
        }
        return true;
    }

    int64_t Engine::AudioSession() const
    {
        return shared_->stop ? 0 : shared_->replaySession;
    }

    std::vector<int> Engine::EndpointSlots(const QcEndpointTrack* endpoints, int count) const
    {
        const auto& original = endpointMode_ ? endpoints_ : mics_;
        std::vector<int> slots(count, -1);
        if (original.empty()) return slots;
        if (apps_.count || (!endpointMode_ && !micSeparate_))
        {
            // One optional mic after the app lanes, or a shared legacy mic stem.
            std::fill(slots.begin(), slots.end(), static_cast<int>(tracks_.size()) - 1);
            return slots;
        }
        const int first = static_cast<int>(tracks_.size() - original.size());
        // Reserve all surviving identities before matching a replacement by
        // the original slot name. A rename cannot steal a still-active device.
        for (bool identity : {true, false})
            for (int i = 0; i < count; ++i)
            {
                if (slots[i] >= 0) continue;
                const auto& e = endpoints[i];
                const auto kind = e.flow ? SourceKind::Microphone : SourceKind::RenderLoopback;
                const auto title = identity ? std::string{} : Narrow(e.title);
                for (size_t j = 0; j < original.size(); ++j)
                {
                    const int track = first + static_cast<int>(j);
                    if (original[j].kind != kind || std::find(slots.begin(),slots.end(),track) != slots.end()) continue;
                    if (identity ? !_wcsicmp(original[j].deviceId.c_str(),e.deviceId) : original[j].title == title)
                    {
                        slots[i] = track;
                        break;
                    }
                }
            }
        return slots;
    }

    // Track encoders, stream titles, the ring and the recording writer are
    // immutable for this session. Only the workers feeding TrackMixer change.
    // A missing stream is never approximated by a different device or role.
    int Engine::ReplaceAudio(int64_t session, int mode, const QcEndpointTrack* endpoints, int count,
        const QcAppAudioV1* roots, int rootCount)
    {
        std::lock_guard guard(sourcesLock_);
        if (session <= 0 || session != AudioSession() || fixtureArmed_) return 0;

        const auto retireInputs = [&] {
            voiceTrack_ = -1;
            for (auto& input : endpointSources_) input->RequestStop();
            endpointSources_.clear(); // joins workers before reusing the same mixer
            voiceTap_.Revoke((NowUs() - shared_->t0) * SampleRate / 1000000);
        };
        const auto mute = [&] {
            audioMuted_ = true;
            for (auto& entry : sources_) entry.second->RequestStop();
            for (auto& entry : mixerSources_) entry.second->RequestStop();
            retireInputs();
            sources_.clear();
            mixerSources_.clear();
            expectedAppSources_ = 0;
            return 3;
        };
        try
        {
            constexpr int Exact = 1, Desktop = 2, Selected = 3, Mixer = 4;
            const int originalMode = !endpointMode_ ? Desktop : !apps_.count ? Exact : apps_.mixerId ? Mixer : Selected;
            if (mode != originalMode ||
                count < 0 || count > 16 || (count && !endpoints) || (apps_.count && count > 1) ||
                (mode != Selected && rootCount) || rootCount < 0 || rootCount > 3)
                return mute();
            for (int i = 0; i < count; ++i)
            {
                const auto& e = endpoints[i];
                if ((e.flow != 1 && !(mode == Exact && e.flow == 0)) || !e.deviceId ||
                    (!*e.deviceId && mode != Desktop) || wcsnlen_s(e.deviceId, 512) >= 512 ||
                    !e.title || wcsnlen_s(e.title, 1024) >= 1024)
                    return mute();
                for (int j = 0; j < i; ++j)
                    if (!_wcsicmp(e.deviceId, endpoints[j].deviceId)) return mute();
            }

            // The mixer updates its process workers separately. Gain and routing
            // edits should not momentarily interrupt an unchanged microphone.
            if (mode == Mixer && !audioMuted_ && (count == 0 ? endpointSources_.empty() :
                !endpointSources_.empty() && endpointSources_.front()->Streaming() &&
                !_wcsicmp(endpointSources_.front()->SignalStatus().selectedId, endpoints[0].deviceId)))
                return 1;

            retireInputs();
            AppAudioPlan selected;
            if (rootCount && (!selected.Assign({roots,rootCount},GetCurrentProcessId()) || !CheckAppAudio(selected)))
                return mute();

            bool pending = false;
            const bool diagnostics = endpointMode_ && shared_->videoOptions.diagnostics;
            for (int i = 0; i < selected.count; ++i)
            {
                const auto& root = selected.roots[i];
                int track = 0;
                while (track < apps_.count && apps_.roots[track].role != root.role) ++track;
                if (track == apps_.count) { pending = true; continue; }
                endpointSources_.push_back(std::make_unique<AudioSource>(SourceKind::ProcessInclude, root.pid, L"",
                    SampleRate, std::make_unique<MixerSink>(*tracks_[track]->mixer, SampleRate), track,
                    diagnostics, 0, root.started));
            }

            std::shared_ptr<LegacyMicEndpointClaims> claims;
            if (mode == Desktop)
            {
                // Desktop is authorized only in this explicit legacy mode.
                if (sources_.empty())
                {
                    const SourceKey key{SourceKind::ProcessExclude, GetCurrentProcessId(), 0, false};
                    sources_.emplace(key,std::make_unique<AudioSource>(key.kind,key.pid,L"",SampleRate,
                        std::make_unique<MixerSink>(*tracks_.front()->mixer,SampleRate)));
                }
                std::vector<std::wstring> ids;
                for (int i = 0; i < count; ++i) if (*endpoints[i].deviceId) ids.emplace_back(endpoints[i].deviceId);
                claims = std::make_shared<LegacyMicEndpointClaims>(ids);
            }
            const auto slots = EndpointSlots(endpoints, count);
            int voice = -1;
            for (int i = 0; i < count; ++i)
            {
                const auto& e = endpoints[i];
                const auto kind = e.flow ? SourceKind::Microphone : SourceKind::RenderLoopback;
                const int track = slots[i];
                if (track < 0) { pending = true; continue; }
                if (kind == SourceKind::Microphone && voice < 0) voice = track;
                endpointSources_.push_back(std::make_unique<AudioSource>(kind,0,e.deviceId,SampleRate,
                    std::make_unique<MixerSink>(*tracks_[track]->mixer,SampleRate),track,diagnostics,0,
                    std::nullopt,claims,apps_.count != 0));
            }

            // Watch and replay must never see an incompletely admitted strict
            // source set. Failure leaves a live silent graph, never a retry on
            // another process or the default endpoint.
            if (apps_.count)
            {
                const auto until = GetTickCount64() + 1500;
                for (const auto& input : endpointSources_)
                    while (!input->Streaming())
                    {
                        if (shared_->stop || input->TestFinished() || GetTickCount64() >= until) return mute();
                        Sleep(5);
                    }
            }
            if (shared_->stop) return mute();
            voiceTrack_ = voice;
            audioMuted_ = false;
            expectedAppSources_ = endpointSources_.size();
            return pending ? 2 : 1;
        }
        catch (...)
        {
            return mute();
        }
    }

    bool Engine::AppAudioCurrent() const
    {
        // Video loss has its own recovery path and must not look like a lost app.
        // A revoked input is silent. The remaining live inputs must still
        // hold their original process leases or explicit device selection.
        std::lock_guard guard(sourcesLock_);
        return apps_.count && !shared_->stop && endpointSources_.size() == expectedAppSources_ &&
            std::all_of(endpointSources_.begin(), endpointSources_.end(), [](const auto& source) {
                return source->Streaming();
            });
    }

    Engine::Engine(const QcConfig& c, bool endpointMode, const QcEndpointTrack* endpoints, int endpointCount,
        QcVideoOptions video, const wchar_t* displayIdentity, const QcGameWindow* game,
        const QcGameWindow* companion, int companionCount, HWND companionMain, const QcDiscordConfig* discord,
        std::shared_ptr<ObsTransportLease> obsLease, AppAudioPlan apps)
        : shared_(std::make_shared<Shared>(static_cast<int64_t>(c.bufferSeconds) * 1000000)),
          monitor_(c.monitorDevice ? c.monitorDevice : L""),
          splitChat_(c.splitChat != 0), splitMusic_(c.splitMusic != 0), micSeparate_(c.micSeparate != 0),
          endpointMode_(endpointMode), audioKbps_(c.audioKbps), apps_(apps)
    {
        shared_->videoOptions = video;
        shared_->obsLease = std::move(obsLease);
        shared_->companionMode = companionCount > 0;
        if (shared_->companionMode)
        {
            shared_->companionWindows.assign(companion, companion + companionCount);
            shared_->companionMain = companionMain;
            shared_->discordStartupGrant = discord->grantUntil;
            shared_->discordOptions.mainWidth = std::clamp(discord->mainWidth, DiscordMainWidthMinimum,
                DiscordMainWidthMaximum);
            shared_->discordOptions.allowWide = (discord->flags & DiscordWide) != 0;
            shared_->discordOptions.hideCaptureBorder = (discord->flags & DiscordHideCaptureBorder) != 0;
            if (discord->imagePath && wcsnlen_s(discord->imagePath, 32768) < 32768)
                shared_->discordOptions.imagePath = discord->imagePath;
        }
        if (displayIdentity) shared_->displayIdentity = displayIdentity;
        if (game) shared_->game = *game;
        for (int i = 0; !endpointMode_ && i < c.micCount; i++)
        {
            const wchar_t* id = c.micDeviceIds ? c.micDeviceIds[i] : nullptr;
            const wchar_t* title = c.micTitles ? c.micTitles[i] : nullptr;
            mics_.push_back({ SourceKind::Microphone, id ? id : L"", title && *title ? Narrow(title) : "Mic " + std::to_string(i + 1) });
        }
        for (int i = 0; i < endpointCount; i++)
            endpoints_.push_back({ endpoints[i].flow == 0 ? SourceKind::RenderLoopback : SourceKind::Microphone,
                endpoints[i].deviceId, apps_.count ? "Microphone" : Narrow(endpoints[i].title) });
        expectedAppSources_ = endpoints_.size() + (apps_.mixerId ? 0 : apps_.count);
        // Any pending test plan is consumed here, whether or not this graph may use it.
        fixtureArmed_ = TakeArmedFixtureAudio(fixtureStems_, GetTickCount64());
        shared_->fps = std::clamp(c.fps, 10, 240);
        shared_->outWidth = c.outWidth & ~7;
        shared_->outHeight = c.outHeight & ~1;
        shared_->aspectWidth = std::max(0, c.aspectWidth);
        shared_->aspectHeight = std::max(0, c.aspectHeight);
        shared_->videoKbps = c.videoKbps;
        shared_->cursor = c.captureCursor != 0;
        shared_->encoder = c.encoder ? c.encoder : "libx264";
    }

    bool Engine::Start(std::string& error, bool& windowUnavailable)
    {
        if (const auto* refusal = IsolatedAudioGraphRefusal(endpointMode_, splitChat_, splitMusic_))
        {
            error = refusal;
            return false;
        }
        // Generated fixture stems never share a graph with a real endpoint,
        // microphone, legacy desktop routing or companion capture.
        if (fixtureArmed_ && (apps_.count || fixtureStems_.empty() || !endpointMode_ || !endpoints_.empty() || !mics_.empty() ||
            shared_->companionMode))
        {
            error = "Fixture audio requires a fresh plan and an endpoint-free graph.";
            return false;
        }
        if (!fixtureStems_.empty() && !PerAppCaptureAvailable())
        {
            error = "Fixture audio requires per-process loopback capture.";
            return false;
        }
        if ((shared_->RequiresVisibleGame() || shared_->IsObsGame()) && (!shared_->game.handle || shared_->displayIdentity.empty()))
        {
            error = "The game window and its authorized display could not be verified.";
            return false;
        }
        // DWM mirrors only authenticated companion sources, never games or desktops.
        if (shared_->videoOptions.backend == 5 &&
            (!shared_->companionMode || shared_->companionWindows.empty() ||
             shared_->companionWindows.size() > DiscordMaxSources))
        {
            error = "Discord DWM mirroring requires authorized companion windows.";
            return false;
        }
        MonitorTarget monitor;
        if (shared_->companionMode)
        {
            MONITORINFOEXW mi{}; mi.cbSize=sizeof mi;
            const auto& first = shared_->companionWindows.front();
            if (!DiscordDisplayCurrent(first) || !GetMonitorInfoW(first.monitor, &mi) || !FindMonitor(mi.szDevice, monitor))
            {
                error="Companion GPU adapter unavailable.";
                return false;
            }
            monitor_ = mi.szDevice; // device selection only; no display capture
        }
        else if (!FindMonitor(monitor_, monitor) || !MatchesDisplayIdentity(monitor_, shared_->displayIdentity))
        {
            error = "The selected monitor is missing or could not be verified.";
            return false;
        }
        if (shared_->IsObsGame())
        {
            shared_->gameMonitor = reinterpret_cast<HMONITOR>(monitor.hmonitor);
            if (!shared_->ObsSourceCurrent() || !IsWindowVisible(shared_->game.handle) || IsIconic(shared_->game.handle))
            {
                error = "OBS game authorization or GPU handoff expired.";
                return false;
            }
        }
        else if (const auto& game = shared_->game; game.handle)
        {
            shared_->gameMonitor = reinterpret_cast<HMONITOR>(monitor.hmonitor);
            shared_->gameProcess = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION | SYNCHRONIZE, FALSE, game.process);
            FILETIME created{}, exited{}, kernel{}, user{};
            if (!shared_->gameProcess || !GetProcessTimes(shared_->gameProcess, &created, &exited, &kernel, &user) ||
                ((static_cast<uint64_t>(created.dwHighDateTime) << 32) | created.dwLowDateTime) != static_cast<uint64_t>(game.started))
            {
                error = "The game moved or closed before capture could start.";
                return false;
            }
            if (shared_->RequiresVisibleGame())
            {
                PhysicalDpi dpi;
                const auto loss = CheckGameWindow(game, shared_->gameProcess, shared_->gameMonitor, !shared_->FixedGameWindow());
                if (loss != VideoLoss::None) { error = GameWindowError(loss); return false; }
            }
            else if (!GameOnMonitor(game, shared_->gameProcess, shared_->gameMonitor))
            {
                error = "The game moved or closed before capture could start.";
                return false;
            }
        }
        shared_->monitorDevice = monitor_;
        shared_->t0 = NowUs();
        static std::atomic<int64_t> nextReplaySession{ 0 };
        shared_->replaySession = ++nextReplaySession;
        shared_->startedUtcUs = av_gettime();

        auto addTrack = [&](const char* title, bool measureSignal = false) {
            auto track = std::make_unique<Track>();
            track->title = title;
            track->mixer = std::make_unique<TrackMixer>(shared_->t0, measureSignal, endpointMode_ && shared_->videoOptions.diagnostics != 0);
            if (!track->encoder.Open(audioKbps_, error)) return -1;
            tracks_.push_back(std::move(track));
            return static_cast<int>(tracks_.size()) - 1;
        };
        std::vector<int> micTracks;
        if (endpointMode_)
        {
            for (int i = 0; i < apps_.count; ++i)
                if (addTrack(apps_.mixerId ? Narrow(apps_.titles[i].c_str()).c_str() : AppAudioPlan::Names[apps_.roots[i].role - 1], true) < 0) return false;
            for (const auto& endpoint : endpoints_)
                if (addTrack(endpoint.title.c_str(), true) < 0) return false;
            static constexpr const char* FixtureTitles[] = { "Game", "Chat", "Music" };
            for (size_t i = 0; i < fixtureStems_.size() && i < std::size(FixtureTitles); i++)
                if ((fixtureStems_[i].track = addTrack(FixtureTitles[i], true)) < 0) return false;
        }
        else
        {
            if (addTrack("Desktop") < 0) return false;
            if (splitChat_ && (chatTrack_ = addTrack("Chat")) < 0) return false;
            if (splitMusic_ && (musicTrack_ = addTrack("Music")) < 0) return false;
            // Microphones on one track are mixed together, each keeping its own place on the timeline.
            for (size_t i = 0; i < mics_.size(); i++)
            {
                int track = micSeparate_ ? addTrack(mics_[i].title.c_str(), true) : i == 0 ? addTrack("Mic", true) : micTracks[0];
                if (track < 0) return false;
                micTracks.push_back(track);
            }
        }
        // Voice clipping may only hear a microphone the user chose to record: the first such track, never a playback one.
        voiceTrack_ = -1;
        if (endpointMode_)
        {
            for (size_t i = 0; i < endpoints_.size() && voiceTrack_ < 0; i++)
                if (endpoints_[i].kind == SourceKind::Microphone) voiceTrack_ = apps_.count + static_cast<int>(i);
        }
        else if (!micTracks.empty()) voiceTrack_ = micTracks[0];

        // An ordinary player chooses one audio stream. With at least two stems,
        // encode a complete listening mix as stream 1 and keep the stems at 2..N.
        hybridAudio_ = tracks_.size() > 1;
        if (hybridAudio_ && !playbackMixEncoder_.Open(audioKbps_, error)) return false;

        if (shared_->AuthorizedVideo())
        {
            if (++authorizedVideoWorkers > 2)
            {
                --authorizedVideoWorkers;
                error = "Waiting for an earlier capture to release its device.";
                return false;
            }
            try
            {
                videoThread_ = std::thread([state = shared_] {
                    VideoLoop(state, 0);
                    --authorizedVideoWorkers;
                });
            }
            catch (const std::system_error&)
            {
                --authorizedVideoWorkers;
                error = "Could not start the capture worker.";
                return false;
            }
        }
        else videoThread_ = std::thread(VideoLoop, shared_, 0);
        if (WaitForSingleObject(shared_->videoStarted, 15000) != WAIT_OBJECT_0)
        {
            error = "Screen capture initialization timed out.";
            return false;
        }
        if (!shared_->startError.empty() || !shared_->video)
        {
            error = shared_->startError.empty() ? "Screen capture didn't start." : shared_->startError;
            windowUnavailable = shared_->windowCaptureUnavailable && !shared_->VideoLost();
            return false;
        }
        if (VideoSourceLost())
        {
            error = GameWindowError(shared_->videoLoss);
            return false;
        }

        auto captureEndpoint = [&](const Endpoint& endpoint, size_t track,
            std::shared_ptr<LegacyMicEndpointClaims> legacyMicClaims = {})
        {
            endpointSources_.push_back(std::make_unique<AudioSource>(endpoint.kind, 0, endpoint.deviceId, SampleRate,
                std::make_unique<MixerSink>(*tracks_[track]->mixer, SampleRate), static_cast<int>(track),
                endpointMode_ && shared_->videoOptions.diagnostics != 0, 0, std::nullopt, std::move(legacyMicClaims), apps_.count != 0));
        };
        if (endpointMode_)
        {
            for (int i = 0; !apps_.mixerId && i < apps_.count; ++i)
            {
                const auto& root = apps_.roots[i];
                endpointSources_.push_back(std::make_unique<AudioSource>(SourceKind::ProcessInclude, root.pid, L"",
                    SampleRate, std::make_unique<MixerSink>(*tracks_[i]->mixer, SampleRate), i,
                    shared_->videoOptions.diagnostics != 0, 0, root.started));
            }
            for (size_t i = 0; i < endpoints_.size(); i++) captureEndpoint(endpoints_[i], apps_.count + i);
            // Strict INCLUDE of each generated process tree: one admitted activation bound to
            // the creation stamp, no PID reconnect and no system/endpoint fallback. With no
            // endpoints, endpointSources_[i] still pairs with tracks_[i] for diagnostics.
            for (const auto& stem : fixtureStems_)
                endpointSources_.push_back(std::make_unique<AudioSource>(SourceKind::ProcessInclude, stem.pid, L"",
                    SampleRate, std::make_unique<MixerSink>(*tracks_[static_cast<size_t>(stem.track)]->mixer, SampleRate),
                    stem.track, shared_->videoOptions.diagnostics != 0, 0, std::optional<int64_t>(stem.started)));
        }
        else
        {
            nativeRate_ = DefaultOutputRate();
            canceller_ = std::make_unique<Canceller>(nativeRate_, std::make_unique<MixerSink>(*tracks_[0]->mixer, nativeRate_));
            // Until the app reports its chat and music apps: everything except Muninn's own previews.
            SetAudioProcesses(GetCurrentProcessId(), {}, {}, {}, {});
            std::vector<std::wstring> explicitMicIds;
            for (const auto& mic : mics_)
                if (!mic.deviceId.empty()) explicitMicIds.push_back(mic.deviceId);
            const auto claims = std::make_shared<LegacyMicEndpointClaims>(explicitMicIds);
            for (size_t i = 0; i < mics_.size(); i++)
                captureEndpoint(mics_[i], static_cast<size_t>(micTracks[i]), claims);
        }
        if (apps_.count)
        {
            // WASAPI Start, not audible samples, is the admission boundary.
            const auto until = GetTickCount64() + 5000;
            for (;;)
            {
                if (shared_->VideoLost())
                {
                    error = GameWindowError(shared_->videoLoss);
                    return false;
                }
                if (AppAudioCurrent()) break;
                if (GetTickCount64() >= until ||
                    std::any_of(endpointSources_.begin(), endpointSources_.end(),
                        [](const auto& source) { return source->TestFinished(); }))
                {
                    error = "A selected application or microphone could not start. No alternate audio was recorded.";
                    return false;
                }
                Sleep(10);
            }
        }
        if (!tracks_.empty()) audioThread_ = std::thread([this] { AudioLoop(); });
        watchThread_ = std::thread([this] { WatchLoop(); });
        return true;
    }

    bool Engine::VideoSourceLost() const
    {
        return VideoSourceLoss() != 0;
    }

    bool Engine::ReplaySourceLost() const
    {
        // VideoSourceLoss rechecks the owner, process lifetime, display identity
        // and deadline. Never admit a parked or just-restored window here.
        const int loss = VideoSourceLoss();
        if (loss != static_cast<int>(VideoLoss::WindowPaused)) return loss != 0;
        PhysicalDpi dpi;
        const auto hwnd = shared_->game.handle;
        if (!IsIconic(hwnd) || MonitorFromWindow(hwnd, MONITOR_DEFAULTTONULL) != shared_->gameMonitor)
            return true;
        std::lock_guard guard(shared_->videoLock);
        return !shared_->HeldReplayLocked(NowUs());
    }

    void Engine::SetGameWindowGrace(int seconds)
    {
        if (!shared_->FixedGameWindow() || seconds < 0 || seconds > 3600) return;
        {
            std::lock_guard guard(shared_->videoLock);
            shared_->windowGraceUs = seconds * 1'000'000LL;
            if (!shared_->windowPausedAt) return;
        }
        // Called after managed admission rechecks the catalog and physical display.
        // Do the native owner/display checks again before reopening the worker.
        PhysicalDpi dpi;
        if (CheckGameWindow(shared_->game, shared_->gameProcess, shared_->gameMonitor, false) == VideoLoss::None &&
            MatchesDisplayIdentity(shared_->monitorDevice, shared_->displayIdentity))
            shared_->PauseWindow(NowUs(), true);
    }

    int Engine::VideoSourceLoss() const
    {
        // OBS: full physical identity/clone watchdog (WatchLoop every 250 ms,
        // Save before/after, API status). Also refreshes the cached display
        // proof used by the video worker's per-frame gate.
        if (shared_->IsObsGame() && !shared_->VideoLost())
        {
            if (!shared_->ObsSourceRetained())
                shared_->InvalidateVideo(VideoLoss::WindowChanged);
        }
        if ((shared_->videoOptions.backend == 3 || shared_->videoOptions.backend == 4) && shared_->AuthorizedVideo() && !shared_->VideoLost() &&
            (!MatchesDisplayIdentity(shared_->monitorDevice, shared_->displayIdentity) ||
                !GameOnMonitor(shared_->game, shared_->gameProcess, shared_->gameMonitor)))
            shared_->InvalidateVideo(VideoLoss::DisplayChanged);
        if (shared_->RequiresVisibleGame() && !shared_->VideoLost())
        {
            PhysicalDpi dpi;
            auto loss = CheckGameWindow(shared_->game, shared_->gameProcess, shared_->gameMonitor, !shared_->FixedGameWindow(), shared_->windowPausedAt != 0);
            if ((loss == VideoLoss::None || loss == VideoLoss::WindowMinimized) &&
                !MatchesDisplayIdentity(shared_->monitorDevice, shared_->displayIdentity))
                loss = VideoLoss::WindowChanged;
            if (loss == VideoLoss::WindowMinimized || (loss == VideoLoss::None && shared_->windowPausedAt))
            {
                if (shared_->PauseWindow(NowUs())) return static_cast<int>(VideoLoss::WindowPaused);
            }
            else if (loss != VideoLoss::None) shared_->InvalidateVideo(loss);
        }
        return static_cast<int>(shared_->videoLoss.load());
    }

    bool Engine::HasVideoOutput() const
    {
        return shared_->hasVideoOutput && !VideoSourceLost();
    }

    void Engine::RequestRebuild()
    {
        shared_->preview.Revoke();
        if (shared_->AuthorizedVideo()) shared_->InvalidateVideo();
        else shared_->rebuildRequested = true;
    }

    bool Engine::UpdateCompanionWindows(const QcGameWindow* windows, int count, HWND main)
    {
        const bool placeholderOnly = count == 0 && !main;
        if (!shared_->companionMode || shared_->stop || shared_->VideoLost()) return false;
        std::vector<QcGameWindow> next, previous;
        if (!placeholderOnly) next.assign(windows, windows + count);
        bool unchanged = false;
        {
            std::lock_guard lock(shared_->companionLock);
            const auto& current = shared_->companionWindows;
            // A monitor change alone is a new display binding: publish it so the
            // capture thread resumes the held source and forces a keyframe.
            unchanged = main == shared_->companionMain && next.size() == current.size() &&
                std::equal(next.begin(), next.end(), current.begin(), [](const auto& a, const auto& b) {
                    return SameDiscordOwner(a, b) && a.monitor == b.monitor;
                });
            previous = current;
        }
        // Unchanged identities and bindings were validated when published; per-source
        // display holds and managed display checks cover later moves.
        if (unchanged) return true;
        if (!placeholderOnly && !ValidateDiscordGroup(windows, count, main, previous)) return false;
        if (!placeholderOnly && !VerifyDiscordPublishers(windows, count, previous)) return false;
        std::scoped_lock lock(shared_->videoLock, shared_->companionLock);
        if (shared_->stop || shared_->VideoLost()) return false;
        shared_->companionWindows = std::move(next);
        shared_->companionMain = main;
        shared_->preview.Revoke();
        ++shared_->companionRevision;
        return true;
    }

    bool Engine::GetDiscordLayout(QcDiscordLayout& layout) const
    {
        if (!shared_->companionMode) return false;
        std::lock_guard lock(shared_->videoLock);
        if (!shared_->discordLayout.sequence || shared_->VideoLost() || shared_->stop) return false;
        layout = shared_->discordLayout;
        return true;
    }

    void Engine::SetCaptureWindow(HWND window, int width, int height, int videoKbps)
    {
        if (shared_->videoOptions.backend >= 3) return; // Only legacy graphs accept HWND changes.
        {
            std::lock_guard guard(shared_->targetLock);
            shared_->window = window;
            // Encoders want an even size; AMD's AV1 encoder pads widths that aren't a multiple of 8.
            shared_->windowWidth = std::max(16, width & ~7);
            shared_->windowHeight = std::max(16, height & ~1);
            shared_->windowKbps = videoKbps > 0 ? videoKbps : shared_->videoKbps;
        }
        Log(LogCategory::Capture, window ? "Requested game window capture" : "Requested monitor capture");
        RestartVideo();
    }

    void Engine::TestFreezeVideo(int ms)
    {
        shared_->testFreezeMs = ms;
    }

    void Engine::TestQuietVideo(int ms)
    {
        shared_->testQuietUntilUs = ms > 0 ? NowUs() + ms * 1000LL : 0;
    }

    void Engine::TestFlatBelow(int bytes)
    {
        shared_->testFlatBelow = bytes;
    }

    /// Starts a new capture thread; the old one may be stuck in a call that doesn't return, and ends by itself
    /// (without touching the ring again) once it does.
    void Engine::RestartVideo()
    {
        std::lock_guard restart(videoRestartLock_);
        if (shared_->stop || VideoSourceLost()) return;
        int generation;
        {
            std::lock_guard guard(shared_->videoLock);
            if (shared_->stop || shared_->VideoLost()) return;
            shared_->preview.Revoke();
            generation = ++shared_->generation;
        }
        shared_->lastFrameUs = NowUs();
        if (videoThread_.joinable()) videoThread_.detach();
        videoThread_ = std::thread(VideoLoop, shared_, generation);
    }

    /// Watches for the picture stopping: a capture call stuck after a display change or a game switching modes
    /// would otherwise leave clips with sound but no video.
    void Engine::WatchLoop()
    {
        int64_t lastRestartUs = 0, retryUs = 3'000'000;
        while (!shared_->stop)
        {
            Sleep(250);
            if (shared_->stop) break;
            if (apps_.count && !AppAudioCurrent())
            {
                shared_->InvalidateVideo();
                RequestStop();
                break;
            }
            shared_->preview.Expire();
            int64_t now = NowUs(), quiet = now - shared_->lastFrameUs;
            if (shared_->AuthorizedVideo())
            {
                // A minimized/paused hooked game may stop presenting. Keep the
                // already authorized replay instead of clearing it for lack of focus.
                if (!VideoSourceLost() && !shared_->IsObsGame()) shared_->CheckAuthorizedVideoStall(now);
                continue;
            }
            if (quiet < 1'000'000) retryUs = 3'000'000;
            // Desktop Duplication repeats the last frame while nothing changes, so it never goes quiet; Graphics
            // Capture only sends a frame when something does. As a stand-in for Desktop Duplication, though, it
            // shouldn't last: starting again moves back to Desktop Duplication once that's free.
            int64_t limit = shared_->usingDuplication ? retryUs
                : std::max<int64_t>(retryUs, shared_->usingFallback ? 5'000'000 : 15'000'000);
            // A game window sends nothing while it's minimized; starting again wouldn't change that.
            if (shared_->windowMode || VideoSourceLost()) continue;
            if (shared_->lastFrameUs == 0 || quiet < limit || now - lastRestartUs < limit) continue;
            if (shared_->runningVideoThreads >= 4) continue; // several are stuck already; wait for one to come back
            Log(LogCategory::Capture, "No picture received; restarting capture", LogSeverity::Warning);
            RestartVideo();
            lastRestartUs = now;
            retryUs = std::min<int64_t>(retryUs * 2, 60'000'000);
        }
    }

    CameraConfiguration Engine::ConfigureCamera(std::wstring device, bool enabled, bool visible, const QcCameraLayout& layout)
    {
        if (!enabled || !visible) return shared_->camera.Configure(std::move(device), enabled, visible, layout);
        if (!shared_->companionMode && shared_->encoder.ends_with("_mf")) return CameraConfiguration::Unsupported;
        std::unique_lock guard(shared_->videoLock, std::try_to_lock);
        if (!guard) return CameraConfiguration::Busy;
        // videoLock is held: lifetime/revocation only (no display enumeration).
        if (shared_->stop || shared_->VideoLost() || shared_->windowPausedAt ||
            (shared_->IsObsGame() && !shared_->ObsLeaseLive()))
            return CameraConfiguration::Unsupported;
        return shared_->camera.Configure(std::move(device), enabled, visible, layout);
    }

    int Engine::ReadCameraPreview(uint8_t* destination, int capacity, int* info)
    {
        if (shared_->stop || shared_->VideoLost()) return 0;
        return static_cast<int>(shared_->camera.ReadPreview(destination, capacity, info));
    }

    int Engine::OpenRecordingPreview(int64_t token)
    {
        if (shared_->stop || VideoSourceLost() || !shared_->hasVideoOutput) return RecordingPreviewTap::Ended;
        if (shared_->encoder.ends_with("_mf")) return RecordingPreviewTap::Unsupported;
        std::unique_lock lock(shared_->videoLock, std::try_to_lock);
        if (!lock) return RecordingPreviewTap::Busy;
        if (shared_->stop || shared_->VideoLost() || shared_->windowPausedAt || shared_->rebuildRequested) return RecordingPreviewTap::Ended;
        return shared_->preview.Open(token,{shared_->generation,shared_->nextSource,shared_->companionRevision});
    }

    int Engine::DismissRecordingPreview(int64_t token) { return shared_->preview.Dismiss(token); }

    int Engine::ReadRecordingPreview(int64_t token, uint8_t* destination, int capacity, int* info)
    {
        if (shared_->stop || VideoSourceLost() || shared_->rebuildRequested) return RecordingPreviewTap::Ended;
        return shared_->preview.Read(token,destination,capacity,info);
    }

    void Engine::ReleaseRecordingPreview(int64_t token) { shared_->preview.Release(token); }
    bool Engine::TestRecordingPreview() { return RecordingPreviewTap::TestLifecycle(); }

    void Engine::RequestStop()
    {
        // Close admission before waiting on any worker. OBS can hold videoLock
        // inside the encoder. The destructor fences in-flight pushes before clear.
        if (shared_->stop.exchange(true)) return;
        shared_->AbortRecording(RecordingSink::EngineStopped);
        // API writers exclude route changes. Signal independent device workers
        // now, keeping mixers, encoders and source authority alive for Save.
        {
            std::lock_guard guard(sourcesLock_);
            for (const auto& entry : sources_) entry.second->RequestStop();
            for (const auto& entry : mixerSources_) entry.second->RequestStop();
            for (const auto& source : endpointSources_) source->RequestStop();
        }
        shared_->preview.Revoke();
        shared_->camera.Stop();
    }

    Engine::~Engine()
    {
        RequestStop();
        if (shared_->obsLease) shared_->obsLease->Revoke();
        if (watchThread_.joinable()) watchThread_.join();
        if (audioThread_.joinable()) audioThread_.join();
        {
            // A stalled video worker can keep Shared alive after this engine stops. Wait for any in-flight
            // packet publication under videoLock, then release the replay independently of that worker.
            std::lock_guard guard(shared_->videoLock);
            shared_->ring.Clear();
        }
        {
            std::lock_guard guard(sourcesLock_);
            sources_.clear();
        }
        mixerSources_.clear();
        endpointSources_.clear();
        canceller_.reset(); // after the sources that feed it
        // A capture call returns with the next frame; with a frozen screen that may take a while.
        for (int i = 0; i < 150 && shared_->runningVideoThreads > 0; i++) Sleep(20);
        if (videoThread_.joinable())
        {
            if (shared_->runningVideoThreads == 0) videoThread_.join();
            else videoThread_.detach();
        }
    }

    void Engine::SetAudioProcesses(DWORD desktopExclude, const std::vector<DWORD>& desktopInclude,
        const std::vector<DWORD>& chat, const std::vector<DWORD>& music, const std::vector<DWORD>& desktopSubtract)
    {
        if (endpointMode_) return;
        std::set<SourceKey> wanted;
        bool subtracting = false;
        if (PerAppCaptureAvailable())
        {
            auto subtract = [&](DWORD pid) { return std::find(desktopSubtract.begin(), desktopSubtract.end(), pid) != desktopSubtract.end(); };
            for (DWORD pid : chat) subtracting |= chatTrack_ >= 0 && subtract(pid);
            for (DWORD pid : music) subtracting |= musicTrack_ >= 0 && subtract(pid);
            subtracting &= desktopExclude != 0;
            if (desktopExclude != 0) wanted.insert({ SourceKind::ProcessExclude, desktopExclude, 0, subtracting });
            for (DWORD pid : desktopInclude) wanted.insert({ SourceKind::ProcessInclude, pid, 0, false });
            if (chatTrack_ >= 0) for (DWORD pid : chat) wanted.insert({ SourceKind::ProcessInclude, pid, chatTrack_, subtracting && subtract(pid) });
            if (musicTrack_ >= 0) for (DWORD pid : music) wanted.insert({ SourceKind::ProcessInclude, pid, musicTrack_, subtracting && subtract(pid) });
        }
        else if (LegacyDesktopExclusion(desktopExclude,
            !desktopInclude.empty() || !chat.empty() || !music.empty() || !desktopSubtract.empty()))
            wanted.insert({ SourceKind::ProcessExclude, GetCurrentProcessId(), 0, false }); // falls back to all system audio

        std::lock_guard guard(sourcesLock_);
        if (audioMuted_ || shared_->stop) return;
        size_t stopped = 0;
        for (auto it = sources_.begin(); it != sources_.end();)
        {
            if (wanted.contains(it->first)) { ++it; continue; }
            SourceKey key = it->first;
            it = sources_.erase(it); // stops it, so it no longer feeds the subtraction
            if (key.subtract && key.kind == SourceKind::ProcessInclude) canceller_->RemoveReference(key.pid);
            stopped++;
        }
        // Old streams stop before new ones start: a moment of silence rather than the same sound twice.
        size_t started = 0;
        for (const auto& key : wanted)
            if (!sources_.contains(key))
            {
                auto& mixer = *tracks_[static_cast<size_t>(key.track)]->mixer;
                std::unique_ptr<AudioSink> sink;
                int rate = SampleRate;
                if (!key.subtract) sink = std::make_unique<MixerSink>(mixer, SampleRate);
                else
                {
                    // Everything goes to Desktop only through the subtraction; an app taken out of it goes to its own
                    // track as well. Both at the output's own rate, where the app's sound is the same in each.
                    rate = nativeRate_;
                    sink = key.kind == SourceKind::ProcessExclude
                        ? std::make_unique<TeeSink>(nullptr, &canceller_->Everything())
                        : std::make_unique<TeeSink>(std::make_unique<MixerSink>(mixer, nativeRate_), &canceller_->Reference(key.pid));
                }
                sources_.emplace(key, std::make_unique<AudioSource>(key.kind, key.pid, L"", rate, std::move(sink)));
                started++;
            }
        if (stopped > 0 || started > 0)
            Log(LogCategory::Audio, "App audio routing changed");
    }

    void Engine::AudioLoop()
    {
        std::vector<float> samples, playbackMix;
        const int64_t latency = SampleRate / 5; // wait 200 ms for late packets before encoding a block
        while (!shared_->stop)
        {
            Sleep(20);
            if (shared_->stop) break;
            if (canceller_) canceller_->Process();
            int64_t upTo = (NowUs() - shared_->t0) * SampleRate / 1000000 - latency;
            playbackMix.clear();
            for (size_t i = 0; i < tracks_.size(); i++)
            {
                tracks_[i]->mixer->Take(upTo, samples);
                if (static_cast<int>(i) == voiceTrack_ && !samples.empty() && voiceTap_.IsOpen())
                    voiceTap_.Push(samples.data(), samples.size() / Channels,
                        upTo - static_cast<int64_t>(samples.size() / Channels));
                if (hybridAudio_ && !samples.empty())
                {
                    if (playbackMix.size() < samples.size())
                        playbackMix.resize(samples.size(), 0.f);
                    for (size_t j = 0; j < samples.size(); ++j)
                        playbackMix[j] += samples[j];
                }
                // Existing source streams are shifted by one only when the
                // virtual composite is present. Diagnostic track IDs are unchanged.
                int stream = static_cast<int>(i) + 1 + (hybridAudio_ ? 1 : 0);
                tracks_[i]->encoder.Encode(samples, [&](AVPacket* p) {
                    if (endpointMode_ && shared_->videoOptions.diagnostics)
                        tracks_[i]->encodedPackets.fetch_add(1, std::memory_order_relaxed);
                    const int64_t ptsUs = p->pts * 1000000 / SampleRate;
                    shared_->PushAudio(p, stream, ptsUs);
                    tracks_[i]->lastEncodedUs = ptsUs;
                });
            }
            if (hybridAudio_ && !playbackMix.empty())
            {
                for (auto& sample : playbackMix) sample = SoftLimitPlaybackSample(sample);
                playbackMixEncoder_.Encode(playbackMix, [&](AVPacket* p) {
                    const int64_t ptsUs = p->pts * 1000000 / SampleRate;
                    shared_->PushAudio(p, 1, ptsUs);
                    lastMixUs_ = ptsUs;
                });
            }
        }
    }

    bool Engine::IsDiscordReplayEpochCurrent(int64_t session, int64_t source) const
    {
        std::lock_guard guard(shared_->videoLock);
        return shared_->companionMode && !shared_->stop && !shared_->VideoLost() && shared_->hasVideoOutput &&
            session > 0 && source > 0 && shared_->replaySession == session && shared_->nextSource == source;
    }

    bool Engine::IsDesktopPublicationEpochCurrent(int64_t session, int64_t source) const
    {
        // Physical identity and target checks must run outside videoLock.
        if (VideoSourceLost()) return false;
        std::lock_guard guard(shared_->videoLock);
        return shared_->DesktopPublicationEpochCurrentLocked(session, source);
    }

    void Engine::GetReplayPosition(QcReplayPosition& position, int64_t* sourceStartUs, int64_t* retainedStartUs,
        int64_t requestClockUs, bool forSave)
    {
        // Match the position to the active encoder, including a handoff whose
        // new encoder has opened but has yet to emit its first packet.
        std::unique_lock guard(shared_->videoLock, std::defer_lock);
        if (sourceStartUs) guard.lock();
        position = {};
        position.session = shared_->replaySession;
        position.eventUs = (requestClockUs >= 0 ? requestClockUs : NowUs()) - shared_->t0;
        if ((shared_->windowPausedAt && !(sourceStartUs && forSave && shared_->FixedGameWindow())) ||
            (shared_->windowPauseRevision && !shared_->hasVideoOutput))
        {
            if (sourceStartUs) *sourceStartUs = -1;
            if (retainedStartUs) *retainedStartUs = -1;
            return;
        }
        // The Personal save and source-authorization path asks for an epoch.
        // For the hook backend allow saving already encoded frames even when
        // GPU load or focus changes delay the next packet. Markers keep the
        // strict 250ms freshness rule. Only explicit WGC saves may use a held picture.
        if (sourceStartUs && forSave && shared_->FixedGameWindow())
        {
            *sourceStartUs = -1;
            if (retainedStartUs) *retainedStartUs = -1;
            const auto now = NowUs();
            if (!shared_->WindowSaveAvailableLocked(now) && !shared_->HeldReplayLocked(now)) return;
            shared_->ring.RetainedPosition(position, sourceStartUs, retainedStartUs);
            if (position.eventUs - position.frameUs > 250'000)
            {
                position = { position.session, position.eventUs };
                *sourceStartUs = -1;
                if (retainedStartUs) *retainedStartUs = -1;
            }
        }
        else if (sourceStartUs && shared_->IsObsGame())
            shared_->ring.RetainedPosition(position, sourceStartUs, retainedStartUs);
        else shared_->ring.Position(position, sourceStartUs, retainedStartUs);
        if ((sourceStartUs || retainedStartUs) && position.source != shared_->nextSource)
        {
            if (sourceStartUs) *sourceStartUs = -1;
            if (retainedStartUs) *retainedStartUs = -1;
        }
    }

    bool Engine::GetWindowCaptureStatus(QcWindowCaptureStatus& status) const
    {
        std::lock_guard guard(shared_->videoLock);
        return shared_->WindowStatusLocked(status, NowUs());
    }

    bool Engine::MayProbeQuietWindow(const QcGameWindow& owner, int64_t session, int64_t source) const
    {
        std::lock_guard guard(shared_->videoLock);
        const auto& s = *shared_;
        auto now = NowUs();
        return !s.stop && !s.VideoLost() && !s.windowPausedAt && !s.resumeKeyUs && s.WindowDeliveredLocked() &&
            s.replaySession == session && s.nextSource == source &&
            s.game.handle == owner.handle && s.game.thread == owner.thread &&
            s.game.process == owner.process && s.game.started == owner.started &&
            now - s.windowFlow.observedUs <= s.WindowObservedUs && now - s.windowFlow.acceptedUs >= 10'000'000;
    }

    bool Engine::TestAudioReplace(std::shared_ptr<RecordingSink> recording)
    {
        // No hardware, endpoint or process activation. Exercise actual slot
        // selection, route revocation and replay retention on unstarted engines.
        QcConfig config{};
        config.bufferSeconds = 60;
        const QcEndpointTrack devices[] = {{0,L"one",L"Game"}, {1,L"mic",L"Voice"}, {0,L"two",L"Other"}};
        Engine exact(config,true,devices,3,QcVideoOptions{},nullptr,nullptr);
        exact.tracks_.resize(3);
        const QcEndpointTrack changed[] = {
            {0,L"new",L"Game"}, {0,L"ONE",L"Other"}, {1,L"newmic",L"Voice"}, {0,L"alt",L"Other"}
        };
        if (exact.EndpointSlots(changed,4) != std::vector<int>{-1,0,1,2}) return false;
        const QcEndpointTrack wrongFlow{1,L"one",L"Game"};
        if (exact.EndpointSlots(&wrongFlow,1) != std::vector<int>{-1}) return false;

        AppAudioPlan plan;
        plan.count = 1;
        plan.mixerId = 111;
        Engine engine(config,true,nullptr,0,QcVideoOptions{},nullptr,nullptr,nullptr,0,nullptr,nullptr,{},plan);
        engine.tracks_.push_back(std::make_unique<Track>());
        auto& state = *engine.shared_;
        state.replaySession = 123;
        state.nextSource = 5;
        state.recording = recording;
        auto* packet = av_packet_alloc();
        if (!packet || av_new_packet(packet, 1) < 0)
        {
            av_packet_free(&packet);
            return false;
        }
        state.ring.Push(packet,0,0,true,5);
        engine.Voice().Open(9);
        if (engine.ReplaceAudio(122,0,nullptr,0,nullptr,0) != 0 || !engine.Voice().IsOpen()) return false;
        if (engine.ReplaceAudio(123,0,nullptr,0,nullptr,0) != 3 || engine.Voice().IsOpen() ||
            engine.Voice().AllocatedSamples() || !engine.AppAudioCurrent() || engine.UpdateMixer(111,nullptr,0)) return false;
        engine.Voice().Revoke(100);
        engine.Voice().Open(10);
        float old[] = {1.f, 1.f}, fresh[] = {.5f, .5f}, sample[2]{};
        int64_t dropped = 0;
        engine.Voice().Push(old,1,99);
        engine.Voice().Push(fresh,1,100);
        if (engine.Voice().Read(10,sample,2,dropped) != 1 || sample[0] != .5f) return false;
        if (engine.ReplaceAudio(123,4,nullptr,0,nullptr,0) != 1 || !engine.UpdateMixer(111,nullptr,0)) return false;
        if (engine.ReplaceAudio(123,4,&devices[1],1,nullptr,0) != 2 || engine.VoiceTrack() >= 0) return false;
        if (engine.ReplaceAudio(123,2,nullptr,0,nullptr,0) != 3 || !engine.AppAudioCurrent()) return false;
        QcReplayMemoryStats memory{};
        // Fixture teardown normally aborts a live writer. Detach it so the
        // caller can finish feeding packets and verify the complete file.
        if (state.CurrentRecording() != recording || (recording && recording->Done())) return false;
        state.recording.reset();
        return engine.AudioSession() == 123 && state.nextSource == 5 &&
            state.ring.TryMemoryStats(memory) && memory.videoPackets == 1 && memory.videoPayloadBytes == 1;
    }

    bool Engine::TestStoppedReplayOwnership()
    {
        QcConfig config{};
        config.bufferSeconds = 60;
        auto engine = std::make_unique<Engine>(config, false, nullptr, 0, QcVideoOptions{}, nullptr, nullptr);
        auto workerState = engine->shared_;
        auto* packet = av_packet_alloc();
        if (!packet || av_new_packet(packet, 1) < 0)
        {
            av_packet_free(&packet);
            return false;
        }
        auto* observer = av_buffer_ref(packet->buf);
        workerState->ring.Push(packet, 0, 0, true, 1);
        QcReplayMemoryStats memory{};
        const bool before = workerState->ring.TryMemoryStats(memory) && memory.videoPayloadBytes == 1 &&
            observer && av_buffer_get_ref_count(observer) == 2;
        engine.reset();
        const bool released = before && workerState->ring.TryMemoryStats(memory) &&
            memory.videoPackets == 0 && memory.referencedBufferBytes == 0 && av_buffer_get_ref_count(observer) == 1;
        av_buffer_unref(&observer);
        return released;
    }

    bool Engine::TestDiscordReplayLayout(const std::wstring& inputPath, const std::wstring& outputPath,
        const wchar_t* secondOutput, const wchar_t* firstProof, const wchar_t* secondProof, MetadataProfile metadata)
    {
        AVFormatContext* input = nullptr;
        if (avformat_open_input(&input, Narrow(inputPath).c_str(), nullptr, nullptr) < 0) return false;
        const auto demuxer = std::unique_ptr<AVFormatContext, void(*)(AVFormatContext*)>(
            input, [](AVFormatContext* p) { avformat_close_input(&p); });
        const bool inBand = !std::strcmp(input->iformat->name, "mpegts");
        if (inBand && avformat_find_stream_info(input, nullptr) < 0) return false;
        const int videoIndex = av_find_best_stream(input, AVMEDIA_TYPE_VIDEO, -1, -1, nullptr, 0);
        if (videoIndex < 0) return false;
        const auto* stream = input->streams[videoIndex];
        if (stream->codecpar->width != 320 || stream->codecpar->height != 180) return false;
        QcConfig config{};
        config.fps = 10;
        config.bufferSeconds = 2;
        Engine engine(config, false, nullptr, 0, QcVideoOptions{}, nullptr, nullptr);
        auto& state = *engine.shared_;
        state.companionMode = true;
        state.t0 = NowUs() - 2'000'000;
        state.video = std::make_shared<StreamInfo>();
        state.video->params = avcodec_parameters_alloc();
        if (!state.video->params || avcodec_parameters_copy(state.video->params, stream->codecpar) < 0) return false;
        state.video->timeBase = stream->time_base;
        if (inBand)
        {
            // Keep the sequence headers only in the generated Annex B packets,
            // matching a Windows hardware encoder that starts without extradata.
            state.encoder = "h264_mf";
            state.nextSource = 1;
            av_freep(&state.video->params->extradata);
            state.video->params->extradata_size = 0;
        }

        const auto makeLayout = [](const DiscordLayoutType type, int nativeWidth, int nativeHeight) {
            auto layout = std::make_shared<DiscordFrameLayout>();
            layout->status.width = 320;
            layout->status.height = 180;
            layout->type = type;
            layout->crop = {0, 0, 320, 180};
            const bool available = type != DiscordLayoutType::Placeholder;
            layout->slots[0] = {1, nativeWidth, nativeHeight, true, available, available};
            if (available) {
                auto& slot = layout->slots[0];
                slot.tile = {0, 0, 320, 180};
                slot.fitted = FitDiscordSource(slot.tile, nativeWidth, nativeHeight);
                layout->crop = slot.fitted;
            }
            return layout;
        };
        const auto initial = makeLayout(DiscordLayoutType::Main, 1920, 1080);
        const auto hidden = makeLayout(DiscordLayoutType::Placeholder, 0, 0);
        const auto restored = makeLayout(DiscordLayoutType::Main, 2560, 1080);
        const auto packet = std::unique_ptr<AVPacket, void(*)(AVPacket*)>(
            av_packet_alloc(), [](AVPacket* p) { av_packet_free(&p); });
        if (!packet) return false;
        while (av_read_frame(input, packet.get()) >= 0) {
            if (packet->stream_index == videoIndex) {
                const auto timeUs = av_rescale_q(packet->pts, stream->time_base, AVRational{1, 1'000'000});
                const auto key = (packet->flags & AV_PKT_FLAG_KEY) != 0;
                auto* owned = MoveEncodedPacket(packet.get());
                if (!owned) return false;
                const auto& layout = timeUs < 600'000 ? initial : timeUs < 800'000 ? hidden : restored;
                if (inBand)
                {
                    if (!state.PushVideoLocked(owned, timeUs, key, 0, 1, NowUs(), layout)) return false;
                }
                else state.ring.Push(owned, 0, timeUs, key, 1, layout);
                state.hasVideoOutput = true;
            }
            av_packet_unref(packet.get());
        }
        std::string error;
        // Exercise the same mux with synthetic PCM throughout the video
        // transitions, without opening audio endpoints or capture devices.
        std::vector<float> samples;
        int audioStream = 1;
        const auto pushAudio = [&](AVPacket* p) {
            state.PushAudio(p, audioStream, p->pts * 1'000'000 / SampleRate);
        };
        engine.hybridAudio_ = true;
        if (!engine.playbackMixEncoder_.Open(128, error)) return false;
        for (const char* name : { "Game", "Chat", "Mic" }) {
            auto track = std::make_unique<Track>();
            track->title = name;
            track->mixer = std::make_unique<TrackMixer>(state.t0);
            track->mixer->Take(2 * SampleRate, samples);
            if (!track->encoder.Open(128, error)) return false;
            if (audioStream == 1) engine.playbackMixEncoder_.Encode(samples, pushAudio);
            ++audioStream;
            track->encoder.Encode(samples, pushAudio);
            engine.tracks_.push_back(std::move(track));
        }
        if (secondOutput)
        {
            state.replaySession = 1;
            state.nextSource = 1;
            ProofOwnership first{}, second{};
            QcReplaySpan firstSpan{}, secondSpan{};
            QcReplayAnchor anchor{9, -1};
            const bool saved = engine.Save(outputPath, 1, L"Discord", error, &firstSpan, nullptr, 0, 900'000,
                nullptr, 400'000, nullptr, 1, false, firstProof, &first, metadata) &&
                first.status == 1 && firstSpan.firstSource == 1 && firstSpan.lastSource == 1 &&
                firstSpan.firstUs == 400'000 && firstSpan.lastUs == 900'000 &&
                engine.Save(secondOutput, 1, L"Discord", error, &secondSpan, &anchor, 1, 1'100'000,
                    nullptr, 600'000, nullptr, 1, false, secondProof, &second, metadata) &&
                second.status == 1 && secondSpan.firstSource == 1 && secondSpan.lastSource == 1 &&
                secondSpan.firstUs == 600'000 && secondSpan.lastUs == 1'100'000 && anchor.offsetUs == 200'000;
            // The two saved ranges are complete, but the last generated frame is now
            // outside the marker freshness window. Admission can still verify its epoch.
            QcReplayPosition current{};
            int64_t sourceStart = -1;
            engine.GetReplayPosition(current, &sourceStart);
            const bool sameEpoch = sourceStart < 0 && engine.IsDiscordReplayEpochCurrent(1, 1) &&
                !engine.IsDiscordReplayEpochCurrent(1, 2) && !engine.IsDiscordReplayEpochCurrent(2, 1);
            state.InvalidateVideo();
            return saved && sameEpoch && !engine.IsDiscordReplayEpochCurrent(1, 1);
        }
        return engine.Save(outputPath, 1, L"Discord Layout Fixture", error, nullptr, nullptr, 0, 1'000'000,
            nullptr, 450'000, nullptr, 0, false, nullptr, nullptr, metadata);
    }

    bool Engine::TestAuthorizedVideoInvalidation(int backend, bool stall)
    {
        Shared state(30'000'000);
        state.displayIdentity = L"fixture";
        state.videoOptions.backend = backend;
        state.lastFrameUs = 1;
        state.replaySession = 1;
        state.nextSource = 1;
        if (!state.ReplayEpochCurrentLocked(0, 1) || state.ReplayEpochCurrentLocked(0, 2)) return false;
        ++state.generation;
        if (state.ReplayEpochCurrentLocked(0, 1) || !state.ReplayEpochCurrentLocked(1, 1)) return false;
        const auto packet = []() -> AVPacket* {
            auto* p = av_packet_alloc();
            if (p && av_new_packet(p, 1) < 0) av_packet_free(&p);
            if (p) p->data[0] = 0;
            return p;
        };
        // Identical payloads model duplicated static frames. Marker freshness may
        // expire long before the packet watchdog decides the source is stalled.
        int64_t lastWindowPts = AV_NOPTS_VALUE;
        for (int64_t now : { 1'000'000LL, 8'000'000LL, 15'000'000LL })
        {
            state.CheckAuthorizedVideoStall(now);
            if (state.VideoLost()) return false;
            if (state.FixedGameWindow() && !TakeNewWindowFrame(now - 1'000'000, lastWindowPts)) return false;
            auto* p = packet();
            if (!p) return false;
            if (!state.PushVideoLocked(p, now, true, 1, 1, now)) return false;
        }
        QcReplayPosition position{};
        position.eventUs = 15'000'000;
        state.ring.Position(position);
        if (!state.hasVideoOutput || position.sequence != 3) return false;
        // Delayed disk flush: the marker freshness window has expired, but
        // the completed desktop save still belongs to the same live epoch.
        QcReplayPosition delayed{};
        delayed.eventUs = 15'500'000;
        state.ring.Position(delayed);
        const bool desktop = backend == 3 || backend == 4 || backend == GameDisplayFallbackBackend;
        if (delayed.sequence != 0 || state.DesktopPublicationEpochCurrentLocked(1, 1) != desktop ||
            state.DesktopPublicationEpochCurrentLocked(2, 1) || state.DesktopPublicationEpochCurrentLocked(1, 2)) return false;
        auto* stale = packet();
        if (!stale) return false;
        if (state.PushVideoLocked(stale, 15'000'000, true, 1, 2, 15'000'000)) return false;
        stale = packet();
        if (!stale || state.PushVideoLocked(stale, 15'000'000, true, 0, 1, 15'000'000)) return false;
        state.ring.Position(position);
        if (position.sequence != 3) return false;
        auto* audio = packet();
        if (!audio) return false;
        state.PushAudio(audio, 1, 15'000'000);
        if (stall)
        {
            if (state.FixedGameWindow() &&
                (TakeNewWindowFrame(lastWindowPts, lastWindowPts) ||
                    TakeNewWindowFrame(lastWindowPts - 1, lastWindowPts) ||
                    TakeNewWindowFrame(AV_NOPTS_VALUE, lastWindowPts))) return false;
            state.CheckAuthorizedVideoStall(24'999'999);
            if (state.VideoLost()) return false;
            // No exemption for a quiet display: a stationary one keeps producing frames (StillRepeat).
            state.CheckAuthorizedVideoStall(25'000'000);
            if (state.videoLoss != VideoLoss::FrameTimeout) return false;
        }
        else state.InvalidateVideo(state.FixedGameWindow() ? VideoLoss::WindowHidden :
            state.RequiresVisibleGame() ? VideoLoss::WindowOccluded : VideoLoss::Interrupted);
        if (state.ReplayEpochCurrentLocked(1, 1) || state.DesktopPublicationEpochCurrentLocked(1, 1)) return false;
        auto* late = packet();
        if (!late) return false;
        if (state.PushVideoLocked(late, 25'000'000, true, 1, 1, 25'000'000)) return false;
        audio = packet();
        if (!audio) return false;
        state.PushAudio(audio, 1, 25'000'000);
        int64_t bytes = -1;
        double seconds = -1;
        state.ring.Stats(bytes, seconds);
        position = {};
        position.eventUs = 25'000'000;
        state.ring.Position(position);
        return state.VideoLost() && bytes == 0 && position.sequence == 0;
    }

    int Engine::TestQuietWindowCapture()
    {
        // Synthetic clock and packets only. Returns 0 on success, else the number of the failed check.
        static_assert(ParkedDuringRestore(true, nullptr, -32000, -32000));
        static_assert(!ParkedDuringRestore(false, nullptr, -32000, -32000));
        static_assert(!ParkedDuringRestore(true, nullptr, -1920, 0));
        constexpr int64_t second = 1'000'000;
        const auto prepare = [](Shared& state, int backend) {
            state.displayIdentity = L"fixture";
            state.videoOptions.backend = backend;
            state.replaySession = state.nextSource = 1;
            state.lastFrameUs = second; // the graph opened here
        };
        const auto frame = [](Shared& state, int64_t now, bool encoded) {
            state.NoteWindowLocked(0, 1, now, true);
            if (!encoded) return true;
            auto* packet = av_packet_alloc();
            if (!packet || av_new_packet(packet, 1) < 0) { av_packet_free(&packet); return false; }
            return state.PushVideoLocked(packet, now, true, 0, 1, now);
        };
        // A five-second pause retains the same epoch. A late encoder packet,
        // a non-key packet, and audio received during the pause cannot reopen it.
        {
            Shared state(60 * second);
            prepare(state, GameWindowGraphicsBackend);
            state.windowGraceUs = 60 * second;
            if (!frame(state, second, true) || !state.PauseWindow(2 * second)) return 61;
            auto* queued = av_packet_alloc();
            if (!queued || av_new_packet(queued, 1) < 0 ||
                !state.PushVideoLocked(queued, 2 * second + 1000, false, 0, 1, 3 * second, {}, false, 0)) return 108;
            if (state.WindowSaveAvailableLocked(2 * second) || frame(state, 3 * second, true)) return 62;
            auto* audio = av_packet_alloc();
            if (!audio || av_new_packet(audio, 1) < 0) { av_packet_free(&audio); return 63; }
            state.PushAudio(audio, 1, 3 * second);
            auto* held = av_packet_alloc();
            if (!held || av_new_packet(held, 1) < 0 ||
                !state.PushVideoLocked(held, 3 * second, false, 0, 1, 3 * second, {}, true) ||
                state.WindowSaveAvailableLocked(3 * second)) return 107;
            if (!state.HeldReplayLocked(3 * second) || state.HeldReplayLocked(62 * second) ||
                state.HeldReplayLocked(second) || state.ReplayEpochCurrentLocked(0, 1)) return 109;
            QcReplayPosition retained{};
            retained.eventUs = 3 * second;
            int64_t sourceStart = -1;
            state.ring.RetainedPosition(retained, &sourceStart);
            if (retained.source != 1 || retained.frameUs != 3 * second || sourceStart != second) return 110;
            state.nextSource = 2;
            if (state.HeldReplayLocked(4 * second)) return 111;
            state.nextSource = 1;
            if (!state.PauseWindow(7 * second, true) || frame(state, 6 * second, true) || state.HeldReplayLocked(7 * second)) return 64;
            auto* delta = av_packet_alloc();
            if (!delta || av_new_packet(delta, 1) < 0) { av_packet_free(&delta); return 65; }
            if (state.PushVideoLocked(delta, 8 * second, false, 0, 1, 8 * second)) return 66;
            auto* staleKey = av_packet_alloc();
            if (!staleKey || av_new_packet(staleKey, 1) < 0 ||
                !state.PushVideoLocked(staleKey, 8 * second, true, 0, 1, 8 * second, {}, true) ||
                !state.resumeKeyUs || state.hasVideoOutput) return 106;
            if (!frame(state, 9 * second, true) || state.nextSource != 1 || state.windowPauseRevision != 2) return 67;
            auto* delayed = av_packet_alloc();
            if (!delayed || av_new_packet(delayed, 1) < 0) { av_packet_free(&delayed); return 70; }
            state.PushAudio(delayed, 1, 6 * second);
            QcReplayMemoryStats memory{};
            if (!state.ring.TryMemoryStats(memory) || memory.videoPackets != 5 || memory.audioPackets != 2) return 68;
            if (!state.PauseWindow(10 * second) || state.PauseWindow(75 * second, true) ||
                state.videoLoss != VideoLoss::WindowMinimized || !state.ring.TryMemoryStats(memory) ||
                memory.videoPackets != 0 || memory.audioPackets != 0) return 69;
        }
        // Verified polling without a new frame, with the watchdog, through `until`.
        const auto quiet = [](Shared& state, int64_t from, int64_t until) {
            for (int64_t now = from; now <= until; now += second / 4)
            {
                state.NoteWindowLocked(0, 1, now, false);
                state.CheckAuthorizedVideoStall(now);
            }
            return !state.VideoLost();
        };
        const auto timedOut = [](Shared& state) { return state.videoLoss == VideoLoss::FrameTimeout; };
        QcWindowCaptureStatus status{};
        {
            // Verified identity alone must not keep a stalled encoder alive.
            Shared state(60 * second);
            prepare(state, GameWindowGraphicsBackend);
            if (!frame(state, second, true) || !frame(state, 2 * second, true)) return 35;
            if (!quiet(state, 2 * second, 11 * second)) return 36;
            state.CheckAuthorizedVideoStall(12 * second);
            if (!timedOut(state)) return 37;
        }
        for (int scenario = 0; scenario < 4; ++scenario)
        {
            Shared state(60 * second);
            prepare(state, GameWindowGraphicsBackend);
            if (!frame(state, second, true)) return 38;
            if (scenario == 1) ++state.generation;
            if (scenario == 2) ++state.nextSource;
            if (scenario == 3) state.InvalidateVideo(VideoLoss::WindowMinimized);
            state.CheckAuthorizedVideoStall(11 * second);
            if (!state.VideoLost() || state.WindowSaveAvailableLocked(11 * second)) return 39;
        }
        {
            // Exercise the same selector as the API with an unstarted, synthetic engine.
            QcConfig config{};
            config.bufferSeconds = 60;
            Engine engine(config, true, nullptr, 0, QcVideoOptions{}, nullptr, nullptr);
            auto& state = *engine.shared_;
            prepare(state, GameWindowGraphicsBackend);
            const int64_t now = NowUs();
            state.t0 = now - 50 * second;
            if (!frame(state, second, true) || !frame(state, 2 * second, true)) return 29;
            state.NoteWindowLocked(0, 1, now, false);
            QcReplayPosition endpoint{};
            int64_t start = -1;
            engine.GetReplayPosition(endpoint, &start);
            if (start >= 0 || endpoint.sequence) return 30;
            engine.GetReplayPosition(endpoint, &start, nullptr, now, true);
            if (start >= 0 || endpoint.sequence) return 31; // cannot silently serve 48s-old video
            engine.GetReplayPosition(endpoint, &start, nullptr, state.t0 + second, true);
            if (start >= 0 || endpoint.sequence) return 32; // second packet is after the request
            auto* held = av_packet_alloc();
            if (!held || !state.PushVideoLocked(held, 50 * second, true, 0, 1, now, {}, true)) return 33;
            engine.GetReplayPosition(endpoint, &start, nullptr, now, true);
            if (start != second || endpoint.frameUs != 50 * second || endpoint.source != 1) return 101;
            engine.GetReplayPosition(endpoint, &start, nullptr, now);
            if (start >= 0 || endpoint.sequence) return 102;
            state.InvalidateVideo(VideoLoss::WindowHidden);
            engine.GetReplayPosition(endpoint, &start, nullptr, now, true);
            if (start >= 0 || endpoint.sequence) return 34;
        }
        {
            // Audio continues through a pause longer than the buffer. Preserve both
            // stems through the last picture, and keep the audio-only tail bounded.
            Shared state(5 * second);
            prepare(state, GameWindowGraphicsBackend);
            for (int i = 1; i <= 60; ++i)
            {
                if (i <= 5 && !frame(state, i * second, true)) return 25;
                for (int stream : { 1, 2 })
                {
                    auto* audio = av_packet_alloc();
                    if (!audio || av_new_packet(audio, 1) < 0) { av_packet_free(&audio); return 26; }
                    state.PushAudio(audio, stream, i * second);
                }
            }
            int64_t first = -1;
            auto saved = state.ring.Snapshot(second, 5 * second, first);
            bool complete = first == second && saved.size() == 15;
            for (auto& entry : saved) av_packet_free(&entry.packet);
            int64_t bytes = 0;
            double duration = 0;
            state.ring.Stats(bytes, duration);
            if (!complete || bytes > 15 + 2 * 8) return 27;
            state.InvalidateVideo(VideoLoss::WindowMinimized);
            state.ring.Stats(bytes, duration);
            if (bytes != 0 || state.WindowSaveAvailableLocked(60 * second)) return 28;
        }
        {
            // A minute of held pictures and two advancing stems. Keep a rolling
            // replay while the motion probe still sees only the two genuine frames.
            Shared state(30 * second);
            prepare(state, GameWindowGraphicsBackend);
            if (!frame(state, second, true) || !frame(state, 2 * second, true)) return 1;
            for (int i = 3; i <= 60; ++i)
            {
                const int64_t now = i * second;
                if (!quiet(state, now - second, now)) return 2;
                auto* held = av_packet_alloc();
                if (!held || !state.PushVideoLocked(held, now, true, 0, 1, now, {}, true)) return 103;
                for (int stream : { 1, 2 })
                {
                    auto* audio = av_packet_alloc();
                    if (!audio) return 104;
                    state.PushAudio(audio, stream, now);
                }
                if (i == 15 || i == 35 || i == 60)
                {
                    QcReplaySpan span{};
                    int64_t first = -1;
                    auto saved = state.ring.Snapshot(now - 10 * second, now, first, &span,
                        nullptr, 0, second / state.fps, nullptr, 1);
                    const bool complete = first == now - 10 * second && span.lastUs == now &&
                        saved.size() == 33 && saved.back().timeUs == now && saved.back().stream == 2;
                    for (auto& entry : saved) av_packet_free(&entry.packet);
                    if (!complete) return 105;
                }
            }
            if (!state.WindowStatusLocked(status, 60 * second) || status.session != 1 || status.source != 1 ||
                status.frames != 2 || status.quietUs != 58 * second || status.retainedUs != 32 * second) return 3;
            QcReplayMemoryStats memory{};
            if (!state.ring.TryMemoryStats(memory) || memory.videoPackets != 33 || memory.audioPackets != 66) return 4;
            // Live readiness and markers still need a fresh frame.
            QcReplayPosition position{};
            position.eventUs = 60 * second;
            int64_t sourceStartUs = 0;
            state.ring.Position(position, &sourceStartUs);
            if (position.sequence != 0 || sourceStartUs != -1) return 5;
            if (!state.WindowSaveAvailableLocked(60 * second)) return 21;
            state.ring.RetainedPosition(position, &sourceStartUs);
            if (position.frameUs != 60 * second || sourceStartUs != second || position.source != 1) return 22;
            if (state.WindowSaveAvailableLocked(62 * second)) return 23;
            state.nextSource = 2;
            if (state.WindowSaveAvailableLocked(60 * second)) return 24;
            state.nextSource = 1;
            // A worker that stops observing is not vouched for, and times out from its last verified poll.
            if (!state.WindowStatusLocked(status, 62 * second) || status.quietUs != -1) return 6;
            state.CheckAuthorizedVideoStall(70 * second - 1);
            if (state.VideoLost()) return 7;
            state.CheckAuthorizedVideoStall(70 * second);
            if (!timedOut(state) || state.WindowStatusLocked(status, 70 * second) ||
                !state.ring.TryMemoryStats(memory) || memory.videoPackets != 0) return 8;
        }
        {
            // A still page may leave its only frame inside the encoder: capture works, but there is no replay yet.
            Shared state(30 * second);
            prepare(state, GameWindowGraphicsBackend);
            if (!frame(state, second, false) || !quiet(state, second, 2 * second)) return 9;
            if (!state.WindowStatusLocked(status, 2 * second) || status.frames != 1 ||
                status.quietUs != second || status.retainedUs != -1) return 10;
        }
        {
            // A source that never delivered still times out, however well it is polled.
            Shared state(30 * second);
            prepare(state, GameWindowGraphicsBackend);
            if (!quiet(state, second, 10 * second) || !state.WindowStatusLocked(status, 10 * second) ||
                status.frames != 0 || status.quietUs != -1) return 11;
            if (quiet(state, 11 * second, 11 * second) || !timedOut(state)) return 12;
        }
        {
            // Frames keep going in and nothing comes out: an encoder fault, not a quiet window.
            Shared state(30 * second);
            prepare(state, GameWindowGraphicsBackend);
            for (int i = 0; i <= state.fps; ++i)
                if (!frame(state, second + i, false)) return 13;
            if (quiet(state, 11 * second, 11 * second) || !timedOut(state)) return 14;
        }
        {
            // Another worker or source cannot vouch for this one.
            Shared state(30 * second);
            prepare(state, GameWindowGraphicsBackend);
            state.NoteWindowLocked(1, 1, second, true);
            state.NoteWindowLocked(0, 2, second, true);
            if (state.windowFlow.source != 0 || !frame(state, second, false)) return 15;
            state.nextSource = 2;
            if (!state.WindowStatusLocked(status, second) || status.source != 2 || status.frames != 0) return 16;
            state.windowFlow.observedUs = 11 * second;
            state.CheckAuthorizedVideoStall(11 * second);
            if (!timedOut(state)) return 17;
        }
        for (int backend : { 3, 4, GameDisplayFallbackBackend })
        {
            // Display routes keep the plain ten-second rule and report no window status.
            Shared state(30 * second);
            prepare(state, backend);
            if (!frame(state, second, true) || state.WindowStatusLocked(status, second)) return 18;
            if (quiet(state, 11 * second, 11 * second) || !timedOut(state)) return 19;
        }
        return 0;
    }

    int Engine::TestStillRepeat()
    {
        // Returns 0 on success, else the number of the failed check.
        constexpr int fps = 30;
        StillRepeat still;
        int64_t lastIndex = 0; // a real frame in slot 0
        int64_t repeats = 0, firstAfterGap = -1;
        auto poll = [&](int64_t us, bool verified) {
            still.Polled(us, fps, verified);
            for (int64_t next; (next = still.Due(us, fps, lastIndex)) >= 0;)
            {
                if (next != lastIndex + 1 && firstAfterGap < 0) firstAfterGap = next;
                lastIndex = next;
                ++repeats;
            }
        };
        // Nothing before the display identity has been verified, or without a real frame.
        for (int64_t us = 0; us <= 300'000; us += 1000) poll(us, false);
        if (repeats != 0) return 1;
        if (still.Next(300'000, -1, 1000) != -1) return 2;
        // Continuous polling, verified every 250 ms: one slot at a time, LagUs behind the clock, no gaps.
        for (int64_t us = 301'000; us <= 3'000'000; us += 1000) poll(us, (us - 301'000) % 250'000 == 0);
        if (lastIndex != StillRepeat::DueBefore(3'000'000, fps) - 1 || repeats != lastIndex || firstAfterGap != -1) return 3;
        // Only at the current poll.
        if (still.Next(2'999'000, lastIndex, lastIndex + 10) != -1) return 4;
        // A real frame (slot 95) after the held picture: the slots it skipped are filled up to it, not past it.
        if (still.Next(3'000'000, lastIndex, 95) != lastIndex + 1 || still.Next(3'000'000, 94, 95) != -1) return 5;
        // A poll gap (stalled worker) is not vouched for: the timeline resumes after it, leaving the gap.
        const int64_t beforeGap = lastIndex;
        poll(3'300'000, true);
        if (lastIndex != beforeGap) return 6;
        for (int64_t us = 3'301'000; us <= 3'500'000; us += 1000) poll(us, false);
        if (firstAfterGap != (3'300'000 * fps + 999'999) / 1'000'000 || lastIndex != StillRepeat::DueBefore(3'500'000, fps) - 1) return 7;
        // Verification older than MaxVerifyAgeUs stops repeats (identity checks stopped).
        const int64_t beforeStale = lastIndex;
        for (int64_t us = 3'501'000; us <= 4'000'000; us += 1000) poll(us, false);
        if (lastIndex >= beforeStale + 10 || still.Due(4'000'000, fps, lastIndex) != -1) return 8;
        // A clock that goes backwards re-floors instead of repeating into slots already used.
        still.Polled(1'000'000, fps, true);
        if (still.Next(1'000'000, 10, 1000) != 30) return 9;
        // After Reset nothing is vouched for.
        still.Reset();
        if (still.Next(4'000'000, lastIndex, lastIndex + 10) != -1) return 10;
        // Slot rule: a frame in the slot of a repeat takes the next slot; in the slot of a real frame it's dropped.
        if (ObsGapRepeats(-1,1,true) || ObsGapRepeats(5,7,false) || ObsGapRepeats(5,6,true) ||
            ObsGapRepeats(5,7,true)!=1 || ObsGapRepeats(5,8,true)!=2 || ObsGapRepeats(5,9,true)) return 112;
        if (FrameSlot(10.2, 10, true) != 11 || FrameSlot(10.2, 10, false) != -1 || FrameSlot(11.6, 10, false) != 11 ||
            FrameSlot(14.6, 10, true) != 15 || FrameSlot(3.4, -1, false) != 3) return 11;
        return 0;
    }

    static std::string DiscordTimeline(const std::vector<PacketRing::Entry>& entries, int64_t originPts,
        AVRational timeBase)
    {
        std::ostringstream json;
        json.imbue(std::locale::classic());
        json.precision(std::numeric_limits<double>::max_digits10);
        const DiscordFrameLayout* previous = nullptr;
        for (const auto& entry : entries)
        {
            const auto* layout = entry.discordLayout.get();
            if (!layout || !entry.packet || layout == previous) continue;
            const auto& status = layout->status;
            if (!previous)
                json << "{\"version\":1,\"canvas\":[" << status.width << ',' << status.height <<
                    "],\"timeBase\":[" << timeBase.num << ',' << timeBase.den << "],\"events\":[";
            else
                json << ',';
            previous = layout;

            // PTS uses the same offset as the muxer. Repeated composition is
            // implicit through the next transition, even at a retained-ring boundary.
            constexpr const char* names[] = { "placeholder", "main", "popouts", "mixed", "transition" };
            json << "{\"pts\":" << entry.packet->pts - originPts <<
                ",\"revision\":" << status.sourceRevision <<
                ",\"type\":\"" << names[static_cast<int>(layout->type)] << "\",\"crop\":";
            const auto rect = [&](double x, double y, double w, double h) {
                json << '[' << x / status.width << ',' << y / status.height << ',' <<
                    w / status.width << ',' << h / status.height << ']';
            };
            rect(layout->crop.x, layout->crop.y, layout->crop.width, layout->crop.height);
            json << ",\"slots\":[";
            bool first = true;
            for (const auto& slot : layout->slots)
            {
                if (!slot.id) continue;
                if (!first) json << ',';
                first = false;
                json << "{\"id\":" << slot.id << ",\"role\":\"" << (slot.main ? "main" : "popout") <<
                    "\",\"native\":[" << slot.width << ',' << slot.height << "],\"available\":" <<
                    (slot.available ? "true" : "false") << ",\"displayed\":" << (slot.displayed ? "true" : "false");
                if (slot.displayed)
                {
                    const auto& tile = slot.tile;
                    const auto& fit = slot.fitted;
                    json << ",\"tile\":";
                    rect(tile.left, tile.top, tile.right - tile.left, tile.bottom - tile.top);
                    json << ",\"fitted\":";
                    rect(fit.x, fit.y, fit.width, fit.height);
                    // Top, bottom, left, right. Zero-area bars are omitted.
                    json << ",\"blackBars\":[";
                    bool firstBar = true;
                    const auto bar = [&](double x, double y, double w, double h) {
                        if (w <= 0 || h <= 0) return;
                        if (!firstBar) json << ',';
                        firstBar = false;
                        rect(x, y, w, h);
                    };
                    const double right = static_cast<double>(fit.x) + fit.width;
                    const double bottom = static_cast<double>(fit.y) + fit.height;
                    bar(tile.left, tile.top, tile.right - tile.left, fit.y - tile.top);
                    bar(tile.left, bottom, tile.right - tile.left, tile.bottom - bottom);
                    bar(tile.left, fit.y, fit.x - tile.left, fit.height);
                    bar(right, fit.y, tile.right - right, fit.height);
                    json << ']';
                }
                json << '}';
            }
            json << "]}";
        }
        if (previous) json << "]}";
        return json.str();
    }

    // Defined in ReplayUnion.cpp; C linkage keeps the declaration namespace-independent.
    extern "C" int qc_replay_union_proof_create(const wchar_t* path, int64_t session, int64_t epoch,
        int64_t startUs, const std::vector<qc::PacketRing::Entry>* packets, const std::vector<AVRational>* bases,
        const qc::ReplayUnionAudioHistory* history, uint64_t* volumeSerial, uint64_t* fileIdLow, uint64_t* fileIdHigh,
        int64_t* bytes) noexcept;
    extern "C" int qc_replay_union_proof_discard(const wchar_t* path, uint64_t volumeSerial, uint64_t fileIdLow,
        uint64_t fileIdHigh, int64_t bytes) noexcept;

    void Engine::AwaitAudioTail(RecordingSink& sink)
    {
        // Freeze the file's endpoint before waiting. The replay ring keeps
        // running, and each encoder may still deliver older packets.
        if (shared_->CurrentRecording().get() != &sink) return;
        sink.LimitToStop(NowUs() - shared_->t0);
        for (int i = 0; i < 50 && !shared_->stop && !sink.AudioDrained(); i++)
            Sleep(20);
    }

    std::shared_ptr<RecordingSink> Engine::StartRecording(RecordingSink::Options options, std::string& error)
    {
        std::vector<RecordingStream> streams;
        int generation = -1;
        auto admissible = [&](int expectedGeneration) {
            return shared_->video && !shared_->stop && !shared_->VideoLost() && !shared_->companionMode &&
                (!apps_.count || AppAudioCurrent()) &&
                options.session > 0 && options.source > 0 && shared_->replaySession == options.session &&
                shared_->nextSource == options.source && shared_->hasVideoOutput &&
                shared_->ReplayEpochCurrentLocked(shared_->generation, options.source) &&
                (expectedGeneration < 0 || expectedGeneration == shared_->generation);
        };
        {
            std::scoped_lock guard(shared_->infoLock, shared_->videoLock);
            if (!admissible(-1))
            {
                error = "The recording source changed or is not ready; a recording was not started.";
                return nullptr;
            }
            generation = shared_->generation;
            if (auto existing = shared_->CurrentRecording(); existing && !existing->Done())
            {
                error = "A recording is already in progress.";
                return nullptr;
            }
            RecordingStream video;
            video.params = avcodec_parameters_alloc();
            if (!video.params || avcodec_parameters_copy(video.params, shared_->video->params) < 0)
            {
                error = "Couldn't create the recording: out of memory";
                return nullptr;
            }
            video.sourceBase = shared_->video->timeBase;
            video.title = "Video";
            options.width = video.params->width;
            options.height = video.params->height;
            options.fps = shared_->fps;
            streams.push_back(std::move(video));
        }
        // Audio streams follow the replay layout (stream index == ring stream index): optional full mix, then tracks.
        auto addAudio = [&](const AVCodecContext* context, const std::string& title, bool isDefault) {
            RecordingStream stream;
            stream.params = avcodec_parameters_alloc();
            if (!stream.params || !context || avcodec_parameters_from_context(stream.params, context) < 0) return false;
            // This sink joins an already-running encoder. Its negative-PTS
            // priming packet belongs to engine startup, not to each new file.
            // Otherwise Matroska tells decoders to skip another 1024 samples.
            if (stream.params->codec_id == AV_CODEC_ID_AAC) stream.params->initial_padding = 0;
            stream.sourceBase = AVRational{ 1, SampleRate };
            stream.title = title;
            stream.isDefault = isDefault;
            streams.push_back(std::move(stream));
            return true;
        };
        bool ok = true;
        if (hybridAudio_) ok = addAudio(playbackMixEncoder_.Context(), "Muninn Full Mix", true);
        for (const auto& track : tracks_)
            ok = ok && addAudio(track->encoder.Context(), track->title, false);
        if (!ok)
        {
            error = "Couldn't create the recording: audio parameters are unavailable.";
            return nullptr;
        }
        auto sink = RecordingSink::Create(options, std::move(streams), error);
        if (!sink) return nullptr;
        bool attached = false;
        {
            std::scoped_lock guard(shared_->infoLock, shared_->videoLock);
            auto existing = shared_->CurrentRecording();
            if (admissible(generation) && (!existing || existing->Done()))
            {
                std::lock_guard recording(shared_->recordingLock);
                shared_->recording = sink;
                attached = true;
            }
        }
        if (!attached)
        {
            error = "The recording source changed before the recording could begin.";
            sink->Finish(RecordingSink::SourceChanged);
            return nullptr;
        }
        return sink;
    }

    bool Engine::Save(const std::wstring& path, int seconds, const std::wstring& title, std::string& error,
        QcReplaySpan* span, QcReplayAnchor* anchors, int count, int64_t requestUs, QcReplayVideo* savedVideo,
        int64_t requestedFromUs, bool* shortenedAtSessionStart, int64_t requiredSource, bool roundStartForward,
        const wchar_t* packetProof, ProofOwnership* proofOwnership, MetadataProfile metadata)
    {
        if (proofOwnership) *proofOwnership = {};
        ProofOwnership createdProof{};
        if (metadata != MetadataProfile::Legacy && metadata != MetadataProfile::Muninn)
        {
            error = "Invalid recording metadata profile.";
            return false;
        }
        const bool muninn = metadata == MetadataProfile::Muninn;
        const char* fullMixTitle = muninn ? "Muninn Full Mix" : "QuickClip Full Mix";
        // Only source-bound saves can use a verified minimized game.
        const auto lost = [&] { return requiredSource ? ReplaySourceLost() : VideoSourceLost(); };
        if (lost() || (apps_.count && !AppAudioCurrent()))
        {
            error = "The recording source changed before the replay could be saved.";
            return false;
        }
        // The clip ends now, when it was asked for. Audio is encoded ~200 ms behind, so wait for every
        // track to get past this moment (they always do unless something is badly stuck).
        int64_t endUs = NowUs() - shared_->t0;
        const bool bounded = requestUs >= 0;
        if (bounded) endUs = std::min(endUs, requestUs);
        if (requestedFromUs >= 0 &&
            (requestUs < 0 || requestedFromUs >= endUs || endUs - requestedFromUs > 3'600'000'000LL))
        {
            error = "Invalid source segment time bounds.";
            return false;
        }
        // Wait for ordered AAC output through the pinned end, not mixer
        // progress. The virtual playback mix has its own encoder delay.
        for (int i = 0; i < 50 && !shared_->stop; i++)
        {
            const bool ready = (!hybridAudio_ || lastMixUs_ >= endUs) &&
                std::all_of(tracks_.begin(), tracks_.end(), [&](const auto& t) { return t->lastEncodedUs >= endUs; });
            // Event-time callers may arrive while WGC still has several pictures
            // queued. Wait within the same budget and keep the original end pinned.
            if (ready && (!shared_->FixedGameWindow() || shared_->ring.VideoThrough(endUs))) break;
            Sleep(20);
        }
        int64_t startUs = 0;
        std::vector<PacketRing::Entry> entries;
        // Revalidate after the audio wait, before taking videoLock.
        if (lost())
        {
            error = "The recording source changed before the replay could be saved.";
            return false;
        }
        ReplayUnionAudioHistory history;
        std::shared_ptr<StreamInfo> video;
        int capturedGeneration = -1;
        int64_t capturedSource = 0;
        {
            // A size change clears the ring under the same lock. Snapshot matching stream parameters and packets.
            std::scoped_lock guard(shared_->infoLock, shared_->videoLock);
            video = shared_->video;
            capturedGeneration = shared_->generation;
            capturedSource = shared_->nextSource;
            const auto now = NowUs();
            const bool held = requiredSource && requiredSource == capturedSource && shared_->HeldReplayLocked(now);
            if (shared_->FixedGameWindow() && !held && !shared_->WindowSaveAvailableLocked(now))
            {
                error = "The capture window could no longer be verified.";
                return false;
            }
            if (video && !shared_->stop && !shared_->VideoLost() && (held || !shared_->windowPausedAt) && !shared_->resumeKeyUs &&
                (!requiredSource || requiredSource == capturedSource) &&
                (held || !(requiredSource || shared_->IsObsGame()) || shared_->ReplayEpochCurrentLocked(capturedGeneration, capturedSource)))
                entries = shared_->ring.Snapshot(
                    requestedFromUs >= 0 ? requestedFromUs : endUs - static_cast<int64_t>(seconds) * 1000000,
                    endUs, startUs, span, anchors, count,
                    // Segment ranges deliberately include the preceding IDR for
                    // correct decode/seek of the exact logical slice. Ordinary
                    // bounded Replay requests still begin at the next keyframe.
                    bounded && (requestedFromUs < 0 || roundStartForward) ? 1'000'000 / shared_->fps : 0,
                    shortenedAtSessionStart, requiredSource, packetProof && requiredSource > 0 ? &history.entries : nullptr);
        }
        if (entries.empty())
        {
            error = bounded ? "No decodable video is retained for this replay request." : "Nothing has been recorded yet.";
            return false;
        }
        std::stable_sort(entries.begin(), entries.end(), [](const auto& a, const auto& b) { return a.timeUs < b.timeUs; });

        auto freeEntries = [&] { for (auto& e : entries) av_packet_free(&e.packet); };
        if (shared_->FixedGameWindow() && std::none_of(entries.begin(), entries.end(), [&](const auto& entry) {
            return entry.stream == 0 && entry.source == capturedSource && endUs - entry.timeUs <= 250'000;
        }))
        {
            freeEntries();
            error = "Window video did not reach the requested replay endpoint.";
            return false;
        }
        std::string utf8 = Narrow(path);
        // Personal's original source segments use Matroska, preserving the same
        // compressed H.264/HEVC/AV1 packets and independently named AAC stems.
        // The muxer comes from the requested file extension; MKV does not
        // retroactively make a RAM-only replay crash-resilient.
        const bool matroska = path.size() >= 4 &&
            _wcsicmp(path.c_str() + path.size() - 4, L".mkv") == 0;
        const auto videoOffset = av_rescale_q(startUs, AVRational{ 1, 1'000'000 }, video->timeBase);
        const auto discordTimeline = matroska && shared_->companionMode
            ? DiscordTimeline(entries, videoOffset, video->timeBase) : std::string{};
        AVFormatContext* out = nullptr;
        int ret = avformat_alloc_output_context2(&out, nullptr,
            matroska ? "matroska" : "mp4", utf8.c_str());
        if (ret < 0) { error = "Couldn't create the clip: " + AvError(ret); freeEntries(); return false; }

        auto failStream = [&] {
            error = "Couldn't create the clip: out of memory";
            avformat_free_context(out);
            freeEntries();
            return false;
        };
        AVStream* vs = avformat_new_stream(out, nullptr);
        if (!vs) return failStream();
        ret = avcodec_parameters_copy(vs->codecpar, video->params);
        if (ret < 0) { error = "Couldn't create the clip: " + AvError(ret); avformat_free_context(out); freeEntries(); return false; }
        vs->codecpar->codec_tag = 0;
        vs->time_base = video->timeBase;
        vs->avg_frame_rate = AVRational{ shared_->fps, 1 };
        std::vector<AVRational> sourceBase{ video->timeBase };
        if (hybridAudio_)
        {
            AVStream* mix = avformat_new_stream(out, nullptr);
            if (!mix) return failStream();
            ret = avcodec_parameters_from_context(mix->codecpar, playbackMixEncoder_.Context());
            if (ret < 0) { error = "Couldn't create the clip: " + AvError(ret); avformat_free_context(out); freeEntries(); return false; }
            // Snapshot starts on a video key and excludes the encoder's
            // negative-PTS priming packet. Do not skip real AAC a second time.
            if (mix->codecpar->codec_id == AV_CODEC_ID_AAC) mix->codecpar->initial_padding = 0;
            mix->codecpar->codec_tag = 0;
            mix->time_base = AVRational{ 1, SampleRate };
            mix->disposition = AV_DISPOSITION_DEFAULT;
            av_dict_set(&mix->metadata, "title", fullMixTitle, 0);
            av_dict_set(&mix->metadata, "handler_name", fullMixTitle, 0);
            sourceBase.push_back(AVRational{ 1, SampleRate });
        }
        for (const auto& track : tracks_)
        {
            AVStream* as = avformat_new_stream(out, nullptr);
            if (!as) return failStream();
            ret = avcodec_parameters_from_context(as->codecpar, track->encoder.Context());
            if (ret < 0) { error = "Couldn't create the clip: " + AvError(ret); avformat_free_context(out); freeEntries(); return false; }
            if (as->codecpar->codec_id == AV_CODEC_ID_AAC) as->codecpar->initial_padding = 0;
            as->codecpar->codec_tag = 0;
            as->time_base = AVRational{ 1, SampleRate };
            if (hybridAudio_) as->disposition = 0;
            av_dict_set(&as->metadata, "title", track->title.c_str(), 0);
            av_dict_set(&as->metadata, "handler_name", track->title.c_str(), 0);
            sourceBase.push_back(AVRational{ 1, SampleRate });
        }
        if (!title.empty()) av_dict_set(&out->metadata, "title", Narrow(title).c_str(), 0);
        av_dict_set(&out->metadata, "comment", muninn ? "Recorded with Muninn" : "Recorded with QuickClip", 0);
        if (!discordTimeline.empty())
            av_dict_set(&out->metadata, muninn ? "MUNINN_DISCORD_LAYOUT" : "QUICKCLIP_DISCORD_LAYOUT", discordTimeline.c_str(), 0);
        // QPC identifies the first retained keyframe. Map it to UTC using the recording session's clock anchor.
        std::time_t capturedAt = static_cast<std::time_t>((shared_->startedUtcUs + startUs) / 1000000);
        std::tm utc{};
        char timestamp[32];
        if (gmtime_s(&utc, &capturedAt) == 0 && std::strftime(timestamp, sizeof timestamp, "%Y-%m-%dT%H:%M:%SZ", &utc) > 0)
            av_dict_set(&out->metadata, "creation_time", timestamp, 0);

        ret = avio_open(&out->pb, utf8.c_str(), AVIO_FLAG_WRITE);
        AVDictionary* options = nullptr;
        if (!matroska) av_dict_set(&options, "movflags", "+faststart", 0);
        if (ret >= 0) ret = avformat_write_header(out, &options);
        av_dict_free(&options);

        if (ret >= 0 && packetProof && matroska && requiredSource > 0)
        {
            createdProof.status = qc_replay_union_proof_create(packetProof, shared_->replaySession, requiredSource,
                startUs, &entries, &sourceBase, &history, &createdProof.volumeSerial, &createdProof.fileIdLow,
                &createdProof.fileIdHigh, &createdProof.bytes);
            if (proofOwnership) *proofOwnership = createdProof;
        }

#ifdef QC_REPLAY_STOP_FIXTURE
        if (ret >= 0) replay_stop::PauseSave(false);
#endif
        for (auto& e : entries)
        {
            AVPacket* p = e.packet;
            if (ret >= 0)
            {
                AVRational src = sourceBase[e.stream];
                // A sparse source must not extend the explicit replay's last picture by the preceding frame gap.
                if (bounded && span && e.stream == 0 && e.timeUs == span->lastUs && p->duration <= 0)
                    p->duration = av_rescale_q(1, AVRational{ 1, shared_->fps }, src);
                int64_t offset = av_rescale_q(startUs, AVRational{ 1, 1000000 }, src);
                p->stream_index = e.stream;
                if (p->pts != AV_NOPTS_VALUE) p->pts -= offset;
                if (p->dts != AV_NOPTS_VALUE) p->dts -= offset;
                av_packet_rescale_ts(p, src, out->streams[e.stream]->time_base);
                ret = av_interleaved_write_frame(out, p);
            }
            av_packet_free(&e.packet);
        }
        if (ret >= 0) ret = av_write_trailer(out);
        int closeResult = avio_closep(&out->pb);
        if (ret >= 0) ret = closeResult;
        avformat_free_context(out);
        if (ret < 0)
        {
            error = "Writing the clip failed: " + AvError(ret);
            DeleteFileW(path.c_str());
            // The proof describes media that no longer exists: remove only the exact file we created.
            if (createdProof.status == 1 || createdProof.status == 4)
            {
                createdProof.status = qc_replay_union_proof_discard(packetProof, createdProof.volumeSerial,
                    createdProof.fileIdLow, createdProof.fileIdHigh, createdProof.bytes) ? 3 : 4;
                if (createdProof.status == 3) createdProof = ProofOwnership{ 3 };
                if (proofOwnership) *proofOwnership = createdProof;
            }
            return false;
        }
        if (span)
        {
            // The muxer decides final duration; probe the saved container
            // rather than hard-coding MOV, which cannot read Matroska.
            AVFormatContext* saved = nullptr;
            if (avformat_open_input(&saved, utf8.c_str(), nullptr, nullptr) >= 0)
            {
                for (unsigned i = 0; i < saved->nb_streams; ++i)
                {
                    auto* stream = saved->streams[i];
                    if (stream->codecpar->codec_type != AVMEDIA_TYPE_VIDEO) continue;
                    if (stream->duration > 0 && stream->duration != AV_NOPTS_VALUE)
                        span->durationUs = av_rescale_q(stream->duration, stream->time_base, AVRational{ 1, 1'000'000 });
                    else if (saved->duration > 0 && saved->duration != AV_NOPTS_VALUE)
                        // Matroska may provide only container duration. AVFormatContext.duration is already in microseconds.
                        span->durationUs = saved->duration;
                    if (savedVideo)
                        *savedVideo = { stream->codecpar->width, stream->codecpar->height,
                            stream->avg_frame_rate.num, stream->avg_frame_rate.den };
                    break;
                }
                avformat_close_input(&saved);
            }
        }
#ifdef QC_REPLAY_STOP_FIXTURE
        replay_stop::PauseSave(true);
#endif
        const auto epochEnded = [&] {
            if (!(requiredSource || shared_->IsObsGame())) return false;
            std::lock_guard guard(shared_->videoLock);
            // Ordinary stop closes admission only. This snapshot still needs
            // its original source, encoder generation and live authorization.
            if (requiredSource && shared_->HeldReplayLocked(NowUs()))
                return !shared_->EncoderEpochLocked(capturedGeneration, capturedSource);
            return !shared_->SnapshotStillAuthorizedLocked(capturedGeneration, capturedSource);
        };
        if (lost() || epochEnded() || (apps_.count && !shared_->stop && !AppAudioCurrent()))
        {
            error = "The recording source changed before the replay could be saved.";
            DeleteFileW(path.c_str());
            if (createdProof.status == 1 || createdProof.status == 4)
            {
                createdProof.status = qc_replay_union_proof_discard(packetProof, createdProof.volumeSerial,
                    createdProof.fileIdLow, createdProof.fileIdHigh, createdProof.bytes) ? 3 : 4;
                if (createdProof.status == 3) createdProof = ProofOwnership{ 3 };
                if (proofOwnership) *proofOwnership = createdProof;
            }
            return false;
        }
        return true;
    }

    std::string Engine::VideoDiagnostics()
    {
        Shared::VideoDescription video;
        std::string sample;
        {
            std::lock_guard guard(shared_->statsLock);
            video = shared_->videoDescription;
            sample = shared_->videoSample;
        }
        std::string text;
        if (video.outputWidth > 0)
        {
            int preset = shared_->videoOptions.nvencPreset;
            char description[512];
            snprintf(description, sizeof description, "%s%s | %s %dx%d | output %dx%d | %s%s | %d fps target | %d kbps target | %s",
                shared_->IsObsGame() ? "OBS game capture" : video.duplication ? "Desktop Duplication" : "Windows Graphics Capture",
                video.window ? " (window)" : "",
                shared_->IsObsGame() ? "game canvas" : video.window ? (video.hasClient ? "window client" : "window request") : "source",
                video.sourceWidth, video.sourceHeight, video.outputWidth, video.outputHeight, shared_->encoder.c_str(),
                shared_->encoder.ends_with("_nvenc") ? (preset == 2 ? " p2/HQ" : preset == 1 ? " p3/HQ" : " p4/HQ") : "",
                shared_->fps, video.kbps, shared_->encoder.ends_with("_qsv") ? "Quick Sync NV12 readback" :
                    VideoPipe::NeedsSystemFrames(*shared_) ? "CPU readback + NV12 conversion" : "D3D11 hardware frames");
            text = description;
            if (!sample.empty()) text += "\n" + sample;
        }
        if (endpointMode_ && shared_->videoOptions.diagnostics)
        {
            text += "\nAudio capture peaks are per device stream. Mixer and encoder totals are per recording.";
            for (size_t i = 0; i < endpointSources_.size(); ++i)
            {
                const auto signal = endpointSources_[i]->SignalStatus();
                const auto& track = *tracks_[signal.trackIndex];
                const auto& mixer = *track.mixer;
                text += "\nAudio lane " + std::to_string(signal.trackIndex + 1) +
                    ": capture peak " + std::to_string(signal.maxPeak) +
                    ", mixer peak " + std::to_string(mixer.MaxPeak()) +
                    ", late frames " + std::to_string(mixer.LateFrames()) +
                    ", overlap frames " + std::to_string(mixer.OverlapFrames()) +
                    ", ahead frames " + std::to_string(mixer.AheadFrames()) +
                    ", nonzero blocks " + std::to_string(mixer.NonzeroBlocks()) +
                    ", AAC packets " + std::to_string(track.encodedPackets.load(std::memory_order_relaxed)) +
                    ", packets " + std::to_string(signal.packets) +
                    ", timestamp fallbacks " + std::to_string(signal.timestampFallbacks) +
                    ", discontinuities " + std::to_string(signal.discontinuities) +
                    ", clock drift frames min " + std::to_string(mixer.MinClockDrift()) +
                    " max " + std::to_string(mixer.MaxClockDrift()) +
                    " last " + std::to_string(mixer.LastClockDrift()) +
                    ", re-anchors " + std::to_string(mixer.ClockReanchors());
                if (const auto lag = endpointSources_[i]->ArrivalLagUs(); lag[1] != INT64_MIN)
                    text += ", arrival lag us min " + std::to_string(lag[0]) + " max " + std::to_string(lag[1]) +
                        " last " + std::to_string(lag[2]);
            }
        }
        return text;
    }

    int Engine::GetEndpointStatus(QcEndpointStatus* statuses, int capacity) const
    {
        if (!endpointMode_) return 0;
        int count = std::min(capacity, static_cast<int>(endpointSources_.size()));
        for (int i = 0; i < count; ++i) statuses[i] = endpointSources_[i]->Status();
        return count;
    }

    int Engine::GetAudioSignals(QcAudioSignal* signals, int capacity) const
    {
        if (apps_.mixerId)
        {
            // API readers share the engine lock. Updates require exclusive ownership.
            int count = std::min(capacity,static_cast<int>(tracks_.size()));
            for (int i=0; i<count; ++i)
            {
                auto& lane = signals[i];
                lane = {};
                lane.trackIndex = i;
                lane.recentPeak = -1;
                if (i >= apps_.count)
                {
                    lane.flow = 1;
                    if (!endpointSources_.empty()) lane = endpointSources_.front()->SignalStatus();
                }
                else for (const auto& [source,worker] : mixerSources_)
                {
                    if (source.track != i) continue;
                    auto status = worker->SignalStatus();
                    if (status.recentPeak >= 0) status.recentPeak *= source.gain / 10000.f;
                    if (status.recentPeak >= lane.recentPeak) lane = status;
                }
                std::fill_n(lane.resolvedId,std::size(lane.resolvedId),L'\0');
                std::fill_n(lane.defaultCaptureId,std::size(lane.defaultCaptureId),L'\0');
                lane.nonzeroMixerBlocks = tracks_[i]->mixer->NonzeroBlocks();
            }
            return count;
        }
        int count = std::min(capacity, static_cast<int>(endpointSources_.size()));
        for (int i = 0; i < count; ++i)
        {
            signals[i] = endpointSources_[i]->SignalStatus();
            if (apps_.count)
            {
                // The in-process microphone indicator matches the explicitly
                // selected input. Only the optional last lane is an endpoint.
                if (signals[i].trackIndex < apps_.count)
                    std::fill_n(signals[i].selectedId, std::size(signals[i].selectedId), L'\0');
                std::fill_n(signals[i].resolvedId, std::size(signals[i].resolvedId), L'\0');
                std::fill_n(signals[i].defaultCaptureId, std::size(signals[i].defaultCaptureId), L'\0');
            }
            signals[i].nonzeroMixerBlocks = tracks_[signals[i].trackIndex]->mixer->NonzeroBlocks();
        }
        return count;
    }

    bool Engine::TryReplayMemoryStats(QcReplayMemoryStats& stats)
    {
        return shared_->ring.TryMemoryStats(stats);
    }

    bool Engine::TryObsContentHealth(QcObsContentHealth& health)
    {
        health = {};
        if (!shared_->IsObsGame()) return false;
        std::unique_lock videoGuard(shared_->videoLock, std::try_to_lock);
        if (!videoGuard || !shared_->hasVideoOutput ||
            !shared_->ReplayEpochCurrentLocked(shared_->generation, shared_->nextSource)) return false;
        std::unique_lock healthGuard(shared_->contentHealthLock, std::try_to_lock);
        if (!healthGuard) return false;
        // Health only; not a fresh display/permission grant. A caller must
        // independently authorize any probe or recovery, even after this read.
        return shared_->contentHealth.Read(health, shared_->replaySession,
            shared_->nextSource, shared_->generation, NowUs());
    }

    void Engine::GetStats(QcStats& stats)
    {
        stats.running = 1;
        stats.width = shared_->width;
        stats.height = shared_->height;
        {
            std::lock_guard guard(shared_->statsLock);
            int64_t cutoff = NowUs() - 1000000;
            while (!shared_->frameTimes.empty() && shared_->frameTimes.front() < cutoff) shared_->frameTimes.pop_front();
            stats.fps = static_cast<double>(shared_->frameTimes.size());
        }
        shared_->ring.Stats(stats.bufferBytes, stats.bufferSeconds);
        stats.droppedFrames = shared_->dropped;
    }
}
#ifdef QC_REPLAY_STOP_FIXTURE
#include "../../tests/Native/ReplayStopSource.inl"
#endif
