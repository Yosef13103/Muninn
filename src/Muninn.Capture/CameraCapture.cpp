#include "CameraCapture.h"

#include <mfapi.h>
#include <mferror.h>
#include <mfidl.h>
#include <MemoryBuffer.h>
#include <winrt/Windows.Foundation.Collections.h>
#include <winrt/Windows.Devices.Enumeration.h>
#include <winrt/Windows.Media.Capture.Frames.h>
#include <winrt/Windows.Media.MediaProperties.h>
#include <winrt/Windows.Media.h>
#include <winrt/Windows.Graphics.Imaging.h>
#include <wrl/client.h>
#include <algorithm>
#include <chrono>
#include <cmath>
#include <cstring>
#include <future>
#include <utility>

using Microsoft::WRL::ComPtr;
using namespace std::chrono_literals;

namespace qc
{
    namespace
    {
        constexpr int MaxWidth = 1280, MaxHeight = 720, MaxFps = 30;
        constexpr int64_t FrameIntervalUs = 1'000'000 / MaxFps, MaxAgeUs = 250'000;
        constexpr auto SampleTimeout = 750ms;
        constexpr auto RetryDelay = 1s;
        constexpr auto ConsentWait = 150ms;
        constexpr auto WorkerStopWait = 250ms;
        // A driver call cannot be cancelled. A stalled worker retains the one driver
        // slot across recording sessions until its Media Foundation objects are released.
        std::mutex cameraDriver;
        std::timed_mutex cameraOpening;

        CameraConfiguration WaitForOpen()
        {
            std::unique_lock permit(cameraOpening, std::defer_lock);
            return permit.try_lock_for(ConsentWait) ? CameraConfiguration::Applied : CameraConfiguration::Busy;
        }
        struct MediaFoundation
        {
            // Camera support is optional on Windows installations without Media Foundation.
            HMODULE media = LoadLibraryExW(L"mf.dll", nullptr, LOAD_LIBRARY_SEARCH_SYSTEM32);
            HMODULE platform = LoadLibraryExW(L"mfplat.dll", nullptr, LOAD_LIBRARY_SEARCH_SYSTEM32);
            HMODULE readWrite = LoadLibraryExW(L"mfreadwrite.dll", nullptr, LOAD_LIBRARY_SEARCH_SYSTEM32);
            HRESULT apartment = media && platform && readWrite ? CoInitializeEx(nullptr, COINIT_MULTITHREADED) :
                HRESULT_FROM_WIN32(ERROR_MOD_NOT_FOUND);
            HRESULT startup = SUCCEEDED(apartment) || apartment == RPC_E_CHANGED_MODE ? MFStartup(MF_VERSION) : apartment;
            ~MediaFoundation()
            {
                if (SUCCEEDED(startup)) MFShutdown();
                if (SUCCEEDED(apartment)) CoUninitialize();
                if (readWrite) FreeLibrary(readWrite);
                if (platform) FreeLibrary(platform);
                if (media) FreeLibrary(media);
            }
        };

        HRESULT VideoAttributes(IMFAttributes** attributes)
        {
            HRESULT hr = MFCreateAttributes(attributes, 3);
            if (SUCCEEDED(hr))
                hr = (*attributes)->SetGUID(MF_DEVSOURCE_ATTRIBUTE_SOURCE_TYPE, MF_DEVSOURCE_ATTRIBUTE_SOURCE_TYPE_VIDCAP_GUID);
            return hr;
        }

        bool CopyRows(const BYTE* first, LONG pitch, const BYTE* begin, DWORD length, CameraPixels& pixels)
        {
            const auto rowBytes = static_cast<size_t>(pixels.width) * 4;
            const int64_t last = static_cast<int64_t>(pitch) * (pixels.height - 1);
            const auto start = reinterpret_cast<uintptr_t>(first);
            const auto base = reinterpret_cast<uintptr_t>(begin);
            if (!first || !begin || start < base || start - base > length ||
                std::abs(static_cast<int64_t>(pitch)) < static_cast<int64_t>(rowBytes)) return false;
            const auto offset = static_cast<int64_t>(start - base);
            if (offset + std::min<int64_t>(0, last) < 0 ||
                offset + std::max<int64_t>(0, last) + static_cast<int64_t>(rowBytes) > length) return false;
            for (int y = 0; y < pixels.height; ++y)
                memcpy(pixels.bgra.data() + y * rowBytes, first + static_cast<ptrdiff_t>(pitch) * y, rowBytes);
            return true;
        }

    }

    struct CameraCapture::State
    {
        // A retired graph can still own a frame while its video worker unwinds.
        inline static std::timed_mutex mutex;
        std::condition_variable_any changed;
        std::atomic<bool> stopped{false}, blocked{true};
        bool active = false;
        uint64_t revision = 0;
        std::wstring device;
        QcCameraLayout layout{};
        CameraPixels pixels, previous;
        bool failed = false, compositionFailed = false;
        int64_t composedAt = 0;
        int canvasWidth = 0, canvasHeight = 0;
        Reader read;
        bool retry = true;

        bool Current(uint64_t expected) const { return !stopped && !blocked && active && revision == expected; }
        template<typename Create> HRESULT Open(uint64_t expected, const Create& create)
        {
            // Keep the permit from the final consent check through the synchronous
            // driver call. Revocation can block new submissions without this permit.
            std::lock_guard permit(cameraOpening);
            {
                std::lock_guard lock(mutex);
                if (!Current(expected)) return MF_E_SHUTDOWN;
            }
            const auto hr = create();
            return blocked || stopped ? MF_E_SHUTDOWN : hr;
        }
        void Clear() { pixels = {}; previous = {}; composedAt = 0; compositionFailed = false; }
        const CameraPixels* At(int64_t timeUs) const
        {
            if (blocked || !active) return nullptr;
            const auto& best = pixels.timeUs <= timeUs ? pixels : previous;
            return !best.bgra.empty() && best.timeUs <= timeUs && timeUs - best.timeUs <= MaxAgeUs ? &best : nullptr;
        }
        void Publish(uint64_t expected, CameraPixels next)
        {
            if (Current(expected) && (pixels.bgra.empty() || next.timeUs - pixels.timeUs >= FrameIntervalUs))
            {
                previous = std::move(pixels);
                pixels = std::move(next);
            }
        }

        static void Read(const std::shared_ptr<State>& state, uint64_t revision, const std::wstring& device)
        {
            using namespace winrt::Windows::Media::Capture;
            using namespace winrt::Windows::Media::Capture::Frames;
            using namespace winrt::Windows::Graphics::Imaging;
            std::unique_lock driver(cameraDriver, std::try_to_lock);
            if (!driver || device.empty()) return;
            winrt::init_apartment(winrt::apartment_type::multi_threaded);
            struct Apartment { ~Apartment() { winrt::uninit_apartment(); } } apartment;
            // Only the exact authorized video device. Windows owns its format.
            // A sharing failure must never escalate to exclusive or default capture.
            MediaCaptureInitializationSettings settings;
            settings.VideoDeviceId(device);
            settings.StreamingCaptureMode(StreamingCaptureMode::Video);
            settings.SharingMode(MediaCaptureSharingMode::SharedReadOnly);
            settings.MemoryPreference(MediaCaptureMemoryPreference::Cpu);
            struct Session
            {
                MediaCapture capture;
                MediaFrameReader reader{nullptr};
                ~Session()
                {
                    try { if (reader) reader.Close(); } catch (...) {}
                    try { capture.Close(); } catch (...) {}
                }
            } session;
            if (FAILED(state->Open(revision, [&] {
                session.capture.InitializeAsync(settings).get();
                return S_OK;
            }))) return;
            MediaFrameSource source{nullptr};
            for (const auto& entry : session.capture.FrameSources())
            {
                auto candidate = entry.Value();
                const auto info = candidate.Info();
                if (info.SourceKind() != MediaFrameSourceKind::Color) continue;
                auto identity = info.DeviceInformation();
                if (identity && _wcsicmp(identity.Id().c_str(), device.c_str()) != 0) continue;
                if (info.MediaStreamType() == MediaStreamType::VideoPreview) { source = candidate; break; }
                if (info.MediaStreamType() == MediaStreamType::VideoRecord) source = candidate;
            }
            if (!source || !source.CurrentFormat()) return;
            const auto format = source.CurrentFormat().VideoFormat();
            if (!format || !format.Width() || !format.Height()) return;
            const double scale = std::min({1., double(MaxWidth) / format.Width(), double(MaxHeight) / format.Height()});
            BitmapSize size{uint32_t(format.Width() * scale), uint32_t(format.Height() * scale)};
            auto& reader = session.reader;
            reader = session.capture.CreateFrameReaderAsync(source,
                winrt::Windows::Media::MediaProperties::MediaEncodingSubtypes::Bgra8(), size).get();
            reader.AcquisitionMode(MediaFrameReaderAcquisitionMode::Realtime);
            // Coalesce notifications without retaining camera-owned frames.
            auto arrived = std::make_shared<int64_t>(0);
            auto subscription = reader.FrameArrived(winrt::auto_revoke,
                [weak = std::weak_ptr<State>(state), arrived](auto const&, auto const&) {
                    if (auto current = weak.lock())
                    {
                        const auto stamp = NowUs();
                        std::lock_guard guard(current->mutex);
                        *arrived = std::max(*arrived, stamp);
                        current->changed.notify_all();
                    }
                });
            if (FAILED(state->Open(revision, [&] {
                return reader.StartAsync().get() == MediaFrameReaderStartStatus::Success ? S_OK : E_FAIL;
            }))) return;
            std::unique_lock lock(state->mutex);
            auto deadline = std::chrono::steady_clock::now() + SampleTimeout;
            while (state->Current(revision))
            {
                if (!state->changed.wait_until(lock, deadline, [&] {
                    return *arrived != 0 || !state->Current(revision);
                }) || !state->Current(revision) || std::chrono::steady_clock::now() >= deadline) break;
                const auto now = std::exchange(*arrived, 0);
                if (NowUs() - now > MaxAgeUs) continue;
                if (!state->pixels.bgra.empty() && now - state->pixels.timeUs < FrameIntervalUs) continue;
                lock.unlock();
                auto frame = reader.TryAcquireLatestFrame();
                if (frame)
                {
                    auto video = frame.VideoMediaFrame();
                    auto bitmap = video ? video.SoftwareBitmap() : nullptr;
                    if (!bitmap || bitmap.BitmapPixelFormat() != BitmapPixelFormat::Bgra8) return;
                    const int w = bitmap.PixelWidth(), h = bitmap.PixelHeight();
                    if (w <= 0 || h <= 0 || w > MaxWidth || h > MaxHeight) return;
                    auto buffer = bitmap.LockBuffer(BitmapBufferAccessMode::Read);
                    auto plane = buffer.GetPlaneDescription(0);
                    auto reference = buffer.CreateReference();
                    BYTE* bytes = nullptr;
                    UINT32 length = 0;
                    winrt::check_hresult(reference.as<::Windows::Foundation::IMemoryBufferByteAccess>()->GetBuffer(&bytes, &length));
                    if (!bytes || plane.StartIndex < 0 || UINT32(plane.StartIndex) >= length) return;
                    CameraPixels pixels{w, h, now, {}};
                    pixels.bgra.resize(size_t(w) * h * 4);
                    if (!CopyRows(bytes + plane.StartIndex, plane.Stride, bytes, length, pixels)) return;
                    std::lock_guard guard(state->mutex);
                    state->Publish(revision, std::move(pixels));
                    deadline = std::chrono::steady_clock::now() + SampleTimeout;
                }
                lock.lock();
            }
        }
    };

    HRESULT CameraCapture::Enumerate(QcCameraDeviceCallback callback)
    {
        if (!callback) return E_INVALIDARG;
        MediaFoundation mf;
        if (FAILED(mf.startup)) return mf.startup;
        ComPtr<IMFAttributes> attributes;
        HRESULT hr = VideoAttributes(&attributes);
        IMFActivate** devices = nullptr;
        UINT32 count = 0;
        if (SUCCEEDED(hr)) hr = MFEnumDeviceSources(attributes.Get(), &devices, &count);
        if (FAILED(hr)) return hr;
        for (UINT32 i = 0; i < count; ++i)
        {
            wchar_t *id = nullptr, *name = nullptr;
            if (SUCCEEDED(devices[i]->GetAllocatedString(MF_DEVSOURCE_ATTRIBUTE_SOURCE_TYPE_VIDCAP_SYMBOLIC_LINK, &id, nullptr)) && *id &&
                SUCCEEDED(devices[i]->GetAllocatedString(MF_DEVSOURCE_ATTRIBUTE_FRIENDLY_NAME, &name, nullptr)))
                callback(id, name);
            CoTaskMemFree(name);
            CoTaskMemFree(id);
            devices[i]->Release();
        }
        CoTaskMemFree(devices);
        return S_OK;
    }

    bool CameraCapture::ValidLayout(const QcCameraLayout& layout)
    {
        const auto unit = [](float value) { return value >= 0 && value <= 1; };
        return unit(layout.x) && unit(layout.y) && unit(layout.width) && unit(layout.height) &&
            layout.width > 0 && layout.height > 0 && layout.x < 1 && layout.y < 1 &&
            layout.x + layout.width <= 1.000001f && layout.y + layout.height <= 1.000001f &&
            (layout.crop == 0 || layout.crop == 1) && (layout.mirror == 0 || layout.mirror == 1);
    }

    CameraCapture::CameraCapture(bool retry) : CameraCapture(State::Read, retry) {}
    CameraCapture::CameraCapture(Reader read, bool retry) : state_(std::make_shared<State>()) { state_->read = std::move(read); state_->retry = retry; }
    CameraCapture::~CameraCapture() { Stop(); }

    CameraConfiguration CameraCapture::ConfirmInactive()
    {
        {
            std::unique_lock lock(State::mutex, std::defer_lock);
            if (!lock.try_lock_for(ConsentWait)) return CameraConfiguration::Busy;
        }
        return WaitForOpen();
    }

    CameraConfiguration CameraCapture::Configure(std::wstring device, bool enabled, bool visible, QcCameraLayout layout)
    {
        using Result = CameraConfiguration;
        if (enabled && (device.empty() || !ValidLayout(layout))) return Result::Unsupported;
        auto& state = *state_;
        if (!enabled || !visible)
        {
            if (Deactivate() == Result::Busy) return Result::Busy;
            return WaitForOpen();
        }
        std::unique_lock lock(state.mutex, std::defer_lock);
        if (!lock.try_lock_for(ConsentWait)) return Result::Busy;
        if (state.stopped) return Result::Unsupported;
        if (!thread_.joinable()) thread_ = std::thread(Run, state_);
        if (state.blocked || !state.active || device != state.device)
        {
            ++state.revision;
            state.Clear();
            state.failed = false;
            state.device = std::move(device);
            state.active = true;
            state.blocked = false;
            state.changed.notify_one();
        }
        state.layout = layout;
        return Result::Applied;
    }

    CameraConfiguration CameraCapture::Deactivate()
    {
        auto& state = *state_;
        // Close admission before waiting for a frame already holding the submission lock.
        state.blocked = true;
        std::unique_lock lock(state.mutex, std::defer_lock);
        if (!lock.try_lock_for(ConsentWait)) return CameraConfiguration::Busy;
        ++state.revision;
        state.active = false;
        state.device.clear();
        state.Clear();
        state.changed.notify_all();
        return CameraConfiguration::Applied;
    }

    void CameraCapture::Revoke() { Deactivate(); }

    void CameraCapture::Stop()
    {
        auto& state = *state_;
        if (state.stopped.exchange(true)) return;
        Revoke();
        state.changed.notify_all();
        if (thread_.joinable())
        {
            if (WaitForSingleObject(thread_.native_handle(), static_cast<DWORD>(WorkerStopWait.count())) == WAIT_OBJECT_0)
                thread_.join();
            else
                thread_.detach(); // The worker owns State and the single driver slot until it exits.
        }
    }

    void CameraCapture::Run(const std::shared_ptr<State>& state)
    {
        std::unique_lock lock(state->mutex);
        while (!state->stopped)
        {
            state->changed.wait(lock, [&] { return (state->active && !state->blocked) || state->stopped; });
            if (state->stopped) break;
            const auto revision = state->revision;
            try
            {
                auto device = state->device;
                lock.unlock();
                state->read(state, revision, device);
            }
            catch (...) { /* Device or allocation failure must leave recording running. */ }
            if (!lock.owns_lock()) lock.lock();
            if (state->Current(revision))
            {
                state->Clear();
                state->failed = true;
                state->changed.notify_all();
                if (!state->retry) state->changed.wait(lock, [&] { return !state->Current(revision); });
                else state->changed.wait_for(lock, RetryDelay, [&] { return !state->Current(revision); });
            }
        }
    }

    CameraCapture::Frame CameraCapture::LockFrame(int64_t captureUs)
    {
        if (state_->blocked) return {{}, nullptr, {}};
        std::unique_lock lock(state_->mutex);
        const auto* pixels = state_->At(captureUs);
        if (!pixels) return {{}, nullptr, {}};
        return {std::move(lock), pixels, state_->layout};
    }

    void CameraCapture::ReportComposition(bool composed, int width, int height)
    {
        state_->compositionFailed = !composed || width <= 0 || height <= 0;
        if (state_->compositionFailed) return;
        state_->composedAt = NowUs();
        state_->canvasWidth = width;
        state_->canvasHeight = height;
    }

    CameraPreviewStatus CameraCapture::ReadPreview(uint8_t* destination, int capacity, int* info, bool requireComposition)
    {
        if (state_->blocked) return CameraPreviewStatus::Inactive;
        std::unique_lock lock(state_->mutex, std::defer_lock);
        // A preview tick can repeatedly land during encoder submission. Give
        // explicit frame reads a short window without blocking status polling.
        if (destination) (void)lock.try_lock_for(2ms);
        else (void)lock.try_lock();
        if (!lock) return CameraPreviewStatus::Waiting;
        if (state_->blocked || !state_->active) return CameraPreviewStatus::Inactive;
        const auto now = NowUs();
        const auto* pixels = state_->At(now);
        if (requireComposition && pixels && state_->compositionFailed) return CameraPreviewStatus::Unsupported;
        if (!pixels || (requireComposition && (!state_->composedAt || now - state_->composedAt > SampleTimeout.count() * 1000)))
            return !pixels && state_->failed ? CameraPreviewStatus::Unavailable : CameraPreviewStatus::Waiting;
        if (info)
        {
            info[0] = info[1] = 0;
            info[2] = requireComposition ? state_->canvasWidth : 0;
            info[3] = requireComposition ? state_->canvasHeight : 0;
        }
        if (destination && info)
        {
            constexpr int limit = 320;
            const int longest = std::max(pixels->width, pixels->height);
            const int width = longest <= limit ? pixels->width : std::max(1, pixels->width * limit / longest);
            const int height = longest <= limit ? pixels->height : std::max(1, pixels->height * limit / longest);
            if (capacity >= width * height * 4)
            {
                for (int y = 0; y < height; ++y)
                {
                    const auto* row = pixels->bgra.data() + (y * pixels->height / height) * pixels->width * 4;
                    for (int x = 0; x < width; ++x)
                        std::memcpy(destination + (y * width + x) * 4, row + (x * pixels->width / width) * 4, 4);
                }
                info[0] = width;
                info[1] = height;
                // Keep the four-slot ABI. New callers reserve a format trailer
                // after the maximum preview image, outside the bitmap payload.
                constexpr int formatOffset = limit * limit * 4;
                constexpr int trailerBytes = 2 * static_cast<int>(sizeof(int));
                if (capacity >= formatOffset + trailerBytes)
                {
                    std::memcpy(destination + formatOffset, &pixels->width, sizeof(int));
                    std::memcpy(destination + formatOffset + sizeof(int), &pixels->height, sizeof(int));
                }
            }
        }
        return CameraPreviewStatus::Live;
    }

    bool CameraCapture::TestLifecycle()
    {
        using Result = CameraConfiguration;
        constexpr QcCameraLayout layout{0.5f, 0.5f, 0.5f, 0.5f, 0, 0};
        constexpr int64_t firstTime = 1'000'000;
        struct Fixture
        {
            std::condition_variable_any activity;
            std::vector<std::wstring> opened;
            size_t closed = 0;
            bool disconnected = false;
        };
        auto fixture = std::make_shared<Fixture>();
        auto& [activity, opened, closed, disconnected] = *fixture;
        CameraCapture camera([fixture, firstTime](const std::shared_ptr<State>& state, uint64_t revision, const std::wstring& id) {
            auto& [activity, opened, closed, disconnected] = *fixture;
            std::unique_lock lock(state->mutex);
            if (!state->Current(revision)) return;
            opened.push_back(id);
            if (!disconnected)
                state->Publish(revision, {1, 1, firstTime, {1, 2, 3, 4}});
            activity.notify_one();
            state->changed.wait_for(lock, 5s, [&] { return disconnected || !state->Current(revision); });
            if (state->Current(revision)) state->Clear();
            ++closed;
            activity.notify_one();
        });
        auto& state = *camera.state_;
        const auto waitFor = [&](size_t opens, size_t closes) {
            std::unique_lock lock(state.mutex);
            return activity.wait_for(lock, 5s, [&] { return opened.size() >= opens && closed >= closes; });
        };
        const auto hasFrame = [&](int64_t time) { return camera.LockFrame(time).pixels != nullptr; };
        if (camera.Configure(L"", true, true, layout) != Result::Unsupported ||
            camera.Configure(L"first", true, false, layout) != Result::Applied || camera.thread_.joinable() ||
            camera.Configure(L"first", true, true, layout) != Result::Applied || !waitFor(1, 0)) return false;
        if (hasFrame(firstTime - 1) || !hasFrame(firstTime) || hasFrame(firstTime + MaxAgeUs + 1)) return false;
        uint64_t initial;
        {
            std::lock_guard lock(state.mutex);
            initial = state.revision;
            state.Publish(initial, {1, 1, firstTime + FrameIntervalUs - 1, {9, 9, 9, 9}});
            const auto* first = state.At(firstTime);
            if (!first || first->bgra.front() != 1) return false;
            state.Publish(initial, {1, 1, firstTime + FrameIntervalUs, {9, 9, 9, 9}});
            const auto* latest = state.At(firstTime + FrameIntervalUs);
            const auto* earlier = state.At(firstTime);
            if (!earlier || earlier->bgra.front() != 1 || !latest || latest->bgra.front() != 9) return false;
        }
        auto moved = layout;
        moved.mirror = 1;
        if (camera.Configure(L"first", true, true, moved) != Result::Applied) return false;
        {
            const auto current = camera.LockFrame(firstTime + FrameIntervalUs);
            if (!current.pixels || !current.layout.mirror || state.revision != initial) return false;
        }
        uint8_t preview[]{0, 0, 0, 0};
        int info[4]{};
        {
            const auto now = NowUs();
            std::lock_guard lock(state.mutex);
            state.pixels = {1, 1, now, {21, 22, 23, 24}};
            camera.ReportComposition(false, 640, 360);
        }
        if (camera.ReadPreview(preview, sizeof preview, info) != CameraPreviewStatus::Unsupported) return false;
        // A Settings-only frame needs no encoder/composition and reports no output canvas.
        if (camera.ReadPreview(preview, sizeof preview, info, false) != CameraPreviewStatus::Live ||
            info[0] != 1 || info[1] != 1 || info[2] || info[3] || preview[0] != 21) return false;
        {
            std::lock_guard lock(state.mutex);
            camera.ReportComposition(true, 640, 360);
        }
        if (camera.ReadPreview(preview, sizeof preview, info) != CameraPreviewStatus::Live ||
            preview[0] != 21 || preview[3] != 24 ||
            info[0] != 1 || info[1] != 1 || info[2] != 640 || info[3] != 360) return false;
        {
            constexpr int payload = 320 * 320 * 4;
            std::vector<uint8_t> withFormat(payload + 2 * sizeof(int));
            {
                std::lock_guard lock(state.mutex);
                state.pixels = {641, 360, NowUs(), std::vector<uint8_t>(641 * 360 * 4, 42)};
                camera.ReportComposition(true, 640, 360);
            }
            int formatWidth = 0, formatHeight = 0;
            if (camera.ReadPreview(withFormat.data(), static_cast<int>(withFormat.size()), info) !=
                CameraPreviewStatus::Live) return false;
            std::memcpy(&formatWidth, withFormat.data() + payload, sizeof(int));
            std::memcpy(&formatHeight, withFormat.data() + payload + sizeof(int), sizeof(int));
            if (info[0] != 320 || info[1] != 179 || formatWidth != 641 || formatHeight != 360 ||
                withFormat.front() != 42) return false;
        }
        if (camera.Configure(L"first", true, false, layout) != Result::Applied || hasFrame(firstTime) ||
            camera.ReadPreview(nullptr, 0, nullptr) != CameraPreviewStatus::Inactive ||
            !waitFor(1, 1) || camera.Configure(L"first", true, true, layout) != Result::Applied || !waitFor(2, 1)) return false;
        {
            std::lock_guard lock(state.mutex);
            disconnected = true;
            state.changed.notify_one();
        }
        {
            std::unique_lock lock(state.mutex);
            if (!state.changed.wait_for(lock, 5s, [&] { return state.failed; })) return false;
        }
        if (!waitFor(2, 2) || hasFrame(firstTime) ||
            camera.ReadPreview(nullptr, 0, nullptr) != CameraPreviewStatus::Unavailable) return false;
        {
            std::lock_guard lock(state.mutex);
            disconnected = false;
        }
        if (!waitFor(3, 2) || !hasFrame(firstTime) ||
            camera.Configure(L"second", true, true, layout) != Result::Applied || !waitFor(4, 3)) return false;
        {
            std::lock_guard lock(state.mutex);
            state.Publish(initial, {1, 1, firstTime + FrameIntervalUs, {9, 9, 9, 9}});
            const auto* latest = state.At(firstTime + FrameIntervalUs);
            if (!latest || latest->bgra.front() != 1) return false;
            if (opened != std::vector<std::wstring>{L"first", L"first", L"first", L"second"}) return false;
        }
        camera.Revoke();
        if (hasFrame(firstTime) || !waitFor(4, 4)) return false;
        if (camera.Configure(L"second", true, true, layout) != Result::Applied || !waitFor(5, 4)) return false;
        camera.Stop();
        if (!waitFor(5, 5) || hasFrame(firstTime) ||
            camera.Configure(L"second", true, true, layout) != Result::Unsupported) return false;

        CameraPixels bottomUp{1, 2, 0, std::vector<uint8_t>(8)};
        const uint8_t padded[]{1, 2, 3, 4, 0, 0, 0, 0, 5, 6, 7, 8};
        return CopyRows(padded + 8, -8, padded, sizeof padded, bottomUp) &&
            bottomUp.bgra == std::vector<uint8_t>{5, 6, 7, 8, 1, 2, 3, 4} &&
            !CopyRows(padded, -8, padded, sizeof padded, bottomUp);
    }

    // No real source or recording graph. Exercise the standalone reader policy,
    // including disconnect, lack of automatic reconnect, and explicit teardown.
    bool CameraCapture::TestSettingsLifecycle()
    {
        auto opens = std::make_shared<std::atomic<int>>(0);
        auto disconnect = std::make_shared<std::atomic<bool>>(false);
        CameraCapture preview([opens, disconnect](const std::shared_ptr<State>& state, uint64_t revision, const std::wstring& id) {
            std::unique_lock lock(state->mutex);
            if (id != L"selected" || !state->Current(revision)) return;
            ++*opens;
            state->Publish(revision, {2, 1, NowUs(), {1,2,3,4,5,6,7,8}});
            state->changed.notify_all();
            state->changed.wait_for(lock, 5s, [&] { return *disconnect || !state->Current(revision); });
        }, false);
        auto& state = *preview.state_;
        if (preview.Configure(L"selected", true, true, {0,0,1,1,0,0}) != CameraConfiguration::Applied) return false;
        {
            std::unique_lock lock(state.mutex);
            if (!state.changed.wait_for(lock, 5s, [&] { return *opens == 1; })) return false;
        }
        uint8_t bytes[8]{};
        int info[4]{};
        if (preview.ReadPreview(bytes, sizeof bytes, info, false) != CameraPreviewStatus::Live ||
            info[0] != 2 || info[1] != 1 || info[2] != 0 || info[3] != 0 || bytes[4] != 5) return false;
        {
            std::unique_lock lock(state.mutex);
            *disconnect = true;
            state.changed.notify_all();
            if (!state.changed.wait_for(lock, 5s, [&] { return state.failed; })) return false;
            if (state.changed.wait_for(lock, RetryDelay + 200ms, [&] { return *opens > 1; })) return false;
        }
        if (preview.ReadPreview(nullptr, 0, nullptr, false) != CameraPreviewStatus::Unavailable) return false;
        preview.Stop();
        return *opens == 1 && !preview.thread_.joinable() &&
            preview.ReadPreview(nullptr, 0, nullptr, false) == CameraPreviewStatus::Inactive;
    }

    bool CameraCapture::TestRevocation()
    {
        using Result = CameraConfiguration;
        constexpr QcCameraLayout layout{0.5f, 0.5f, 0.5f, 0.5f, 0, 0};
        constexpr int64_t time = 1'000'000;
        for (const bool opening : {false, true})
        {
            struct Fixture
            {
                std::promise<void> paused, resume;
                std::promise<HRESULT> ended;
                bool createCalled = false;
            };
            auto fixture = std::make_shared<Fixture>();
            auto paused = fixture->paused.get_future();
            auto resume = fixture->resume.get_future().share();
            auto ended = fixture->ended.get_future();
            CameraCapture camera([fixture, resume, opening](const std::shared_ptr<State>& state, uint64_t revision, const std::wstring&) {
                const auto pause = [&] {
                    fixture->paused.set_value();
                    resume.wait_for(5s);
                };
                if (!opening) pause();
                fixture->ended.set_value(state->Open(revision, [&] {
                    if (opening) pause();
                    fixture->createCalled = true;
                    return S_OK;
                }));
            });
            if (camera.Configure(L"fixture", true, true, layout) != Result::Applied ||
                paused.wait_for(5s) != std::future_status::ready) return false;
            auto& state = *camera.state_;
            {
                std::lock_guard lock(state.mutex);
                state.Publish(state.revision, {1, 1, time, {1, 2, 3, 4}});
            }
            {
                // Hold a PiP frame across revocation, as both encoders do during submission.
                const auto submitted = camera.LockFrame(time);
                if (!submitted.pixels) return false;
                auto hide = std::async(std::launch::async, [&] { return camera.Configure({}, false, false, {}); });
                if (hide.get() != Result::Busy || camera.LockFrame(time).pixels) return false;
                auto inactive = std::async(std::launch::async, ConfirmInactive);
                if (inactive.get() != Result::Busy) return false;
            }
            const auto hide = camera.Configure({}, false, false, {});
            if (hide != (opening ? Result::Busy : Result::Applied) || camera.LockFrame(time).pixels) return false;
            if (opening)
            {
                camera.Stop();
                if (ended.wait_for(0ms) == std::future_status::ready || ConfirmInactive() != Result::Busy) return false;
            }
            fixture->resume.set_value();
            if (ended.wait_for(5s) != std::future_status::ready || ended.get() != MF_E_SHUTDOWN ||
                fixture->createCalled != opening || WaitForOpen() != Result::Applied) return false;
        }
        return true;
    }
}
