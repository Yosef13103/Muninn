// Generated A/V synchronization fixture for XiLiveAvSyncTests (parent-built, never shipped).
//
//   AvSyncFixture av   <width> <height> <fps> <seconds> <periodMs> <amplitude> <title> <log>
//   AvSyncFixture tone <stem 1|2> <seconds> <periodMs> <phaseMs> <amplitude> <log>
//
// "av" (stem 0, Game) shows a WS_POPUP D3D11 window with the X-Benchmark-Lab workload frame-ID tiles
// (26 tiles of 32x32 at (16 + 40 i, 16): white guard, black guard, 24-bit big-endian ID) and starts a
// chirp marker in its own audio stream when it presents every marker frame. "tone" (stems 1 Chat and
// 2 Music) renders audio-only chirps on a fixed sample schedule. Each process renders only its own
// generated stream to the default render endpoint in shared mode at a default -80 dBFS (the level of the
// existing process-loopback tests). It captures nothing and changes no device, volume or system setting.
//
// The JSONL log holds fixture-side reference times in 100 ns QPC units: "present" after each Present
// returns, and "marker" for the instant the render endpoint clock reached the marker's first sample
// (IAudioClock position/QPC pairs). The oracle compares these against the decoded saved clip.
// <seconds> is an upper bound; creating "<log>.stop" ends the fixture gracefully with exit code 0.
//
// cl /nologo /std:c++20 /EHsc /W4 /WX /O2 /DUNICODE /D_UNICODE tests\Native\AvSyncFixture.cpp
//    d3d11.lib dxgi.lib ole32.lib user32.lib /Fe:<out>\AvSyncFixture.exe
#define WIN32_LEAN_AND_MEAN
#define NOMINMAX
#include <windows.h>
#include <d3d11_1.h>
#include <dxgi1_5.h>
#include <mmdeviceapi.h>
#include <audioclient.h>
#include <timeapi.h>
#pragma comment(lib, "winmm.lib")
#include <wrl/client.h>
#include <algorithm>
#include <atomic>
#include <chrono>
#include <cmath>
#include <cstdarg>
#include <cstdio>
#include <deque>
#include <iostream>
#include <mutex>
#include <stdexcept>
#include <string>
#include <thread>
#include <vector>

using Microsoft::WRL::ComPtr;

namespace
{
    constexpr int Rate = 48000;
    constexpr double Pi = 3.14159265358979323846;
    constexpr double BurstSeconds = 0.030;
    // Per-stem linear chirps; XiLiveAvSyncTests.AvSyncOracle uses the same constants.
    constexpr double StemF0[] = { 1200, 2800, 4200 };
    constexpr double StemF1[] = { 2400, 3800, 5200 };

    void Check(HRESULT hr, const char* what)
    {
        if (FAILED(hr)) throw std::runtime_error(std::string(what) + " failed " + std::to_string(static_cast<unsigned long>(hr)));
    }

    int64_t Qpc100ns()
    {
        LARGE_INTEGER count{}, frequency{};
        QueryPerformanceCounter(&count);
        QueryPerformanceFrequency(&frequency);
        return count.QuadPart / frequency.QuadPart * 10'000'000 +
            count.QuadPart % frequency.QuadPart * 10'000'000 / frequency.QuadPart;
    }

    class JsonLog
    {
    public:
        explicit JsonLog(const std::wstring& path)
        {
            if (_wfopen_s(&file_, path.c_str(), L"wx") != 0 || !file_) throw std::runtime_error("log must be a new file");
        }
        ~JsonLog() { if (file_) fclose(file_); }
        JsonLog(const JsonLog&) = delete;
        JsonLog& operator=(const JsonLog&) = delete;

        void Line(const char* format, ...)
        {
            char text[512];
            va_list args;
            va_start(args, format);
            const int n = vsnprintf(text, sizeof text, format, args);
            va_end(args);
            if (n <= 0) return;
            std::lock_guard guard(lock_);
            fputs(text, file_);
            fputc('\n', file_);
        }

    private:
        FILE* file_ = nullptr;
        std::mutex lock_;
    };

    std::vector<float> Chirp(int stem, double amplitude)
    {
        const int n = static_cast<int>(std::lround(BurstSeconds * Rate));
        const int ramp = Rate * 3 / 1000;
        const double f0 = StemF0[stem], sweep = (StemF1[stem] - f0) / BurstSeconds;
        std::vector<float> samples(static_cast<size_t>(n));
        for (int i = 0; i < n; i++)
        {
            const double t = static_cast<double>(i) / Rate;
            double gain = 1;
            if (i < ramp) gain = 0.5 - 0.5 * std::cos(Pi * i / ramp);
            else if (i >= n - ramp) gain = 0.5 - 0.5 * std::cos(Pi * (n - 1 - i) / ramp);
            samples[static_cast<size_t>(i)] = static_cast<float>(amplitude * gain * std::sin(2 * Pi * (f0 * t + 0.5 * sweep * t * t)));
        }
        return samples;
    }

    // Shared-mode render of one generated stem. Bursts start at fixed sample
    // positions (tone) or at the next writable sample after a frame request (av).
    class Stem
    {
    public:
        Stem(int stem, double amplitude, JsonLog& log) : stem_(stem), burst_(Chirp(stem, amplitude)), log_(log) {}

        void ScheduleFixed(int64_t firstSample, int64_t periodSamples, int64_t endSample)
        {
            std::lock_guard guard(lock_);
            for (int64_t s = firstSample; s + static_cast<int64_t>(burst_.size()) < endSample; s += periodSamples)
                fixed_.push_back(s);
        }

        void RequestForFrame(uint32_t frame) { requested_.store(static_cast<int64_t>(frame), std::memory_order_release); }

        void Run(const std::atomic<bool>& stop, std::atomic<bool>& failed)
        {
            try { Render(stop); }
            catch (const std::exception& e)
            {
                std::cerr << "audio: " << e.what() << std::endl;
                failed = true;
            }
        }

        int64_t Markers() const { return markers_.load(); }

    private:
        struct Pending { int64_t k, frame, sample; };

        void Render(const std::atomic<bool>& stop)
        {
            Check(CoInitializeEx(nullptr, COINIT_MULTITHREADED), "COM");
            {
                ComPtr<IMMDeviceEnumerator> enumerator;
                Check(CoCreateInstance(__uuidof(MMDeviceEnumerator), nullptr, CLSCTX_ALL, IID_PPV_ARGS(&enumerator)), "enumerator");
                ComPtr<IMMDevice> device;
                Check(enumerator->GetDefaultAudioEndpoint(eRender, eConsole, &device), "default render endpoint");
                ComPtr<IAudioClient> client;
                Check(device->Activate(__uuidof(IAudioClient), CLSCTX_ALL, nullptr,
                    reinterpret_cast<void**>(client.GetAddressOf())), "activate");
                WAVEFORMATEX format{};
                format.wFormatTag = WAVE_FORMAT_IEEE_FLOAT;
                format.nChannels = 2;
                format.nSamplesPerSec = Rate;
                format.wBitsPerSample = 32;
                format.nBlockAlign = 8;
                format.nAvgBytesPerSec = Rate * 8;
                Check(client->Initialize(AUDCLNT_SHAREMODE_SHARED, AUDCLNT_STREAMFLAGS_EVENTCALLBACK |
                    AUDCLNT_STREAMFLAGS_AUTOCONVERTPCM | AUDCLNT_STREAMFLAGS_SRC_DEFAULT_QUALITY,
                    200000, 0, &format, nullptr), "initialize");
                HANDLE ready = CreateEventW(nullptr, FALSE, FALSE, nullptr);
                if (!ready) throw std::runtime_error("event");
                try
                {
                    Check(client->SetEventHandle(ready), "event handle");
                    UINT32 bufferFrames = 0;
                    Check(client->GetBufferSize(&bufferFrames), "buffer size");
                    ComPtr<IAudioRenderClient> render;
                    Check(client->GetService(IID_PPV_ARGS(&render)), "render client");
                    ComPtr<IAudioClock> clock;
                    Check(client->GetService(IID_PPV_ARGS(&clock)), "clock");
                    UINT64 clockFrequency = 0;
                    Check(clock->GetFrequency(&clockFrequency), "clock frequency");
                    if (!clockFrequency) throw std::runtime_error("clock frequency 0");
                    BYTE* data = nullptr;
                    Check(render->GetBuffer(bufferFrames, &data), "prefill");
                    Check(render->ReleaseBuffer(bufferFrames, AUDCLNT_BUFFERFLAGS_SILENT), "prefill release");
                    written_ = bufferFrames;
                    log_.Line("{\"kind\":\"audio-start\",\"stem\":%d,\"bufferFrames\":%u,\"clockFrequency\":%llu,\"t\":%lld}",
                        stem_, bufferFrames, static_cast<unsigned long long>(clockFrequency), static_cast<long long>(Qpc100ns()));
                    Check(client->Start(), "start");
                    while (!stop.load())
                    {
                        if (WaitForSingleObject(ready, 100) != WAIT_OBJECT_0) continue;
                        UINT32 padding = 0;
                        Check(client->GetCurrentPadding(&padding), "padding");
                        const UINT32 frames = bufferFrames - padding;
                        if (frames > 0)
                        {
                            Check(render->GetBuffer(frames, &data), "buffer");
                            Fill(reinterpret_cast<float*>(data), frames);
                            Check(render->ReleaseBuffer(frames, 0), "release");
                            written_ += frames;
                        }
                        UINT64 position = 0, qpc = 0;
                        if (SUCCEEDED(clock->GetPosition(&position, &qpc)))
                            Resolve(static_cast<int64_t>(position * Rate / clockFrequency), static_cast<int64_t>(qpc));
                    }
                    client->Stop();
                }
                catch (...)
                {
                    CloseHandle(ready);
                    throw;
                }
                CloseHandle(ready);
            }
            CoUninitialize();
        }

        void Fill(float* out, UINT32 frames)
        {
            const int64_t request = requested_.exchange(-1, std::memory_order_acq_rel);
            std::lock_guard guard(lock_);
            if (request >= 0)
            {
                // Frame-locked: the burst starts at the first sample of this write.
                active_.push_back(written_);
                pending_.push_back({ nextK_++, request, written_ });
            }
            while (!fixed_.empty() && fixed_.front() < written_ + frames)
            {
                const int64_t start = std::max(fixed_.front(), written_);
                active_.push_back(start);
                pending_.push_back({ nextK_++, -1, start });
                fixed_.pop_front();
            }
            const int64_t length = static_cast<int64_t>(burst_.size());
            for (UINT32 i = 0; i < frames; i++)
            {
                const int64_t s = written_ + i;
                while (!active_.empty() && s >= active_.front() + length) active_.pop_front();
                float value = 0;
                for (int64_t start : active_)
                    if (s >= start && s < start + length) value += burst_[static_cast<size_t>(s - start)];
                out[2 * i] = out[2 * i + 1] = value;
            }
        }

        // Endpoint clock: `played` samples had been consumed at `qpc` (100 ns).
        void Resolve(int64_t played, int64_t qpc)
        {
            std::lock_guard guard(lock_);
            while (!pending_.empty() && pending_.front().sample <= played)
            {
                const auto& p = pending_.front();
                const int64_t t = qpc - (played - p.sample) * 10'000'000 / Rate;
                log_.Line("{\"kind\":\"marker\",\"stem\":%d,\"k\":%lld,\"frame\":%lld,\"sample\":%lld,\"t\":%lld}",
                    stem_, static_cast<long long>(p.k), static_cast<long long>(p.frame),
                    static_cast<long long>(p.sample), static_cast<long long>(t));
                markers_++;
                pending_.pop_front();
            }
        }

        int stem_;
        std::vector<float> burst_;
        JsonLog& log_;
        std::mutex lock_;
        std::deque<int64_t> fixed_, active_;
        std::deque<Pending> pending_;
        std::atomic<int64_t> requested_{ -1 };
        std::atomic<int64_t> markers_{ 0 };
        int64_t written_ = 0, nextK_ = 0;
    };

    // The test asks for a graceful stop by creating "<log>.stop".
    bool StopRequested(const std::wstring& logPath)
    {
        return GetFileAttributesW((logPath + L".stop").c_str()) != INVALID_FILE_ATTRIBUTES;
    }

    LRESULT CALLBACK WindowProc(HWND h, UINT m, WPARAM w, LPARAM l)
    {
        if (m == WM_CLOSE) { DestroyWindow(h); return 0; }
        if (m == WM_DESTROY) { PostQuitMessage(0); return 0; }
        return DefWindowProcW(h, m, w, l);
    }

    struct Video
    {
        ComPtr<IDXGIFactory5> factory;
        ComPtr<IDXGISwapChain1> swap;
        ComPtr<ID3D11Device> device;
        ComPtr<ID3D11DeviceContext1> context;
        ComPtr<ID3D11RenderTargetView> target;
        bool tearing = false;

        Video(HWND hwnd, int width, int height)
        {
            Check(CreateDXGIFactory1(IID_PPV_ARGS(&factory)), "factory");
            BOOL supported = FALSE;
            tearing = SUCCEEDED(factory->CheckFeatureSupport(DXGI_FEATURE_PRESENT_ALLOW_TEARING, &supported, sizeof supported)) && supported;
            ComPtr<ID3D11DeviceContext> base;
            Check(D3D11CreateDevice(nullptr, D3D_DRIVER_TYPE_HARDWARE, nullptr, 0, nullptr, 0, D3D11_SDK_VERSION,
                &device, nullptr, &base), "device");
            Check(base.As(&context), "context");
            DXGI_SWAP_CHAIN_DESC1 desc{};
            desc.Width = static_cast<UINT>(width);
            desc.Height = static_cast<UINT>(height);
            desc.Format = DXGI_FORMAT_R8G8B8A8_UNORM;
            desc.SampleDesc.Count = 1;
            desc.BufferUsage = DXGI_USAGE_RENDER_TARGET_OUTPUT;
            desc.BufferCount = 2;
            desc.SwapEffect = DXGI_SWAP_EFFECT_FLIP_DISCARD;
            desc.Flags = tearing ? DXGI_SWAP_CHAIN_FLAG_ALLOW_TEARING : 0;
            Check(factory->CreateSwapChainForHwnd(device.Get(), hwnd, &desc, nullptr, nullptr, &swap), "swap chain");
            Check(factory->MakeWindowAssociation(hwnd, DXGI_MWA_NO_ALT_ENTER), "association");
            ComPtr<ID3D11Texture2D> buffer;
            Check(swap->GetBuffer(0, IID_PPV_ARGS(&buffer)), "back buffer");
            Check(device->CreateRenderTargetView(buffer.Get(), nullptr, &target), "target");
        }

        void Frame(uint32_t id)
        {
            const float background[] = { 0.08f, 0.10f, 0.14f, 1 };
            context->ClearRenderTargetView(target.Get(), background);
            for (int i = 0; i < 26; i++)
            {
                const bool on = i == 0 || (i >= 2 && ((id >> (25 - i)) & 1));
                const float c = on ? 1.f : 0.f;
                const float color[] = { c, c, c, 1 };
                const D3D11_RECT tile{ 16 + i * 40, 16, 48 + i * 40, 48 };
                context->ClearView(target.Get(), color, &tile, 1);
            }
            const HRESULT hr = swap->Present(0, tearing ? DXGI_PRESENT_ALLOW_TEARING : 0);
            if (hr == DXGI_STATUS_OCCLUDED) throw std::runtime_error("occluded: invalid measurement");
            Check(hr, "present");
        }
    };

    int RunAv(int width, int height, int fps, int seconds, int periodMs, double amplitude, const std::wstring& title, const std::wstring& logPath)
    {
        // sleep_until paces Present. Without a 1 ms timer the default 15.6 ms granularity caps this process near
        // 64-97 fps in bursts, so the generated source could not exceed the recorder's 60 fps slots reliably.
        timeBeginPeriod(1);
        JsonLog journal(logPath);
        SetProcessDPIAware();
        HINSTANCE instance = GetModuleHandleW(nullptr);
        WNDCLASSW wc{};
        wc.lpfnWndProc = WindowProc;
        wc.hInstance = instance;
        wc.lpszClassName = L"MuninnAvSyncFixture";
        if (!RegisterClassW(&wc)) throw std::runtime_error("window class");
        HWND hwnd = CreateWindowExW(0, wc.lpszClassName, title.c_str(), WS_POPUP, 0, 0, width, height, nullptr, nullptr, instance, nullptr);
        if (!hwnd) throw std::runtime_error("window");
        Video video(hwnd, width, height);
        ShowWindow(hwnd, SW_SHOWNA);
        LARGE_INTEGER frequency{};
        QueryPerformanceFrequency(&frequency);
        journal.Line("{\"kind\":\"start\",\"role\":\"av\",\"stem\":0,\"pid\":%lu,\"width\":%d,\"height\":%d,\"fps\":%d,\"periodMs\":%d,"
            "\"amplitude\":%.9g,\"rate\":%d,\"burstSeconds\":%.6f,\"qpcFrequency\":%lld,\"t\":%lld}",
            GetCurrentProcessId(), width, height, fps, periodMs, amplitude, Rate, BurstSeconds,
            static_cast<long long>(frequency.QuadPart), static_cast<long long>(Qpc100ns()));
        std::cout << "ready pid=" << GetCurrentProcessId() << std::endl;

        Stem stem(0, amplitude, journal);
        std::atomic<bool> stop{ false }, failed{ false };
        std::thread audio([&] { stem.Run(stop, failed); });
        using Clock = std::chrono::steady_clock;
        const auto start = Clock::now();
        // The audio-only sources use fixed sample clocks. Pace Game markers on
        // elapsed time as well, even when Present misses the requested frame rate.
        // Use a shared QPC phase across processes. D3D startup can lag the tone
        // processes by an entire burst interval and invalidate energy isolation.
        const auto phase = (Qpc100ns() / 10'000) % periodMs;
        auto nextMarker = start + std::chrono::seconds(2) + std::chrono::milliseconds(periodMs - phase);
        auto next = start;
        uint32_t id = 0;
        bool done = false;
        int exitCode = 0;
        try
        {
            while (!done && Clock::now() - start < std::chrono::seconds(seconds))
            {
                MSG msg;
                while (PeekMessageW(&msg, nullptr, 0, 0, PM_REMOVE))
                {
                    if (msg.message == WM_QUIT) done = true;
                    TranslateMessage(&msg);
                    DispatchMessageW(&msg);
                }
                if (done) break;
                if (id % 30 == 0 && StopRequested(logPath)) break;
                if (IsIconic(hwnd) || !IsWindowVisible(hwnd)) throw std::runtime_error("window unavailable");
                if (failed.load()) throw std::runtime_error("audio stream failed");
                if (id >= 0xffffff) throw std::runtime_error("frame marker overflow");
                video.Frame(++id);
                const int64_t presented = Qpc100ns();
                journal.Line("{\"kind\":\"present\",\"id\":%u,\"t\":%lld}", id, static_cast<long long>(presented));
                const auto shown = Clock::now();
            if (shown >= nextMarker)
            {
                stem.RequestForFrame(id);
                do { nextMarker += std::chrono::milliseconds(periodMs); } while (nextMarker <= shown);
            }
                next += std::chrono::nanoseconds(1'000'000'000LL / fps);
                const auto now = Clock::now();
                if (next < now) next = now;
                std::this_thread::sleep_until(next);
            }
        }
        catch (const std::exception& e)
        {
            std::cerr << e.what() << std::endl;
            exitCode = 2;
        }
        stop = true;
        audio.join();
        journal.Line("{\"kind\":\"end\",\"frames\":%u,\"markers\":%lld,\"audioFailed\":%s}", id,
            static_cast<long long>(stem.Markers()), failed.load() ? "true" : "false");
        if (IsWindow(hwnd)) DestroyWindow(hwnd);
        if (exitCode == 0 && failed.load()) exitCode = 2;
        return exitCode != 0 ? exitCode : done ? 3 : 0;
    }

    int RunTone(int stemIndex, int seconds, int periodMs, int phaseMs, double amplitude, const std::wstring& logPath)
    {
        JsonLog journal(logPath);
        journal.Line("{\"kind\":\"start\",\"role\":\"tone\",\"stem\":%d,\"pid\":%lu,\"periodMs\":%d,\"phaseMs\":%d,"
            "\"amplitude\":%.9g,\"rate\":%d,\"burstSeconds\":%.6f,\"t\":%lld}",
            stemIndex, GetCurrentProcessId(), periodMs, phaseMs, amplitude, Rate, BurstSeconds, static_cast<long long>(Qpc100ns()));
        std::cout << "ready pid=" << GetCurrentProcessId() << std::endl;
        Stem stem(stemIndex, amplitude, journal);
        const auto phase = (Qpc100ns() / 10'000) % periodMs;
        const auto firstMs = periodMs + (phaseMs + periodMs - phase) % periodMs;
        stem.ScheduleFixed(firstMs * Rate / 1000, static_cast<int64_t>(periodMs) * Rate / 1000,
            static_cast<int64_t>(seconds) * Rate);
        std::atomic<bool> stop{ false }, failed{ false };
        std::thread audio([&] { stem.Run(stop, failed); });
        const auto deadline = std::chrono::steady_clock::now() + std::chrono::seconds(seconds);
        while (std::chrono::steady_clock::now() < deadline && !failed.load() && !StopRequested(logPath))
            std::this_thread::sleep_for(std::chrono::milliseconds(50));
        stop = true;
        audio.join();
        journal.Line("{\"kind\":\"end\",\"markers\":%lld,\"audioFailed\":%s}", static_cast<long long>(stem.Markers()),
            failed.load() ? "true" : "false");
        return failed.load() ? 2 : 0;
    }

    int Int(const wchar_t* text, int low, int high)
    {
        const int value = std::stoi(text);
        if (value < low || value > high) throw std::runtime_error("argument out of range");
        return value;
    }

    double Amplitude(const wchar_t* text)
    {
        const double value = std::stod(text);
        // At most -60 dBFS: generated markers stay far below normal listening levels.
        if (!(value > 0 && value <= 1e-3)) throw std::runtime_error("amplitude out of range");
        return value;
    }
}

int wmain(int argc, wchar_t** argv)
{
    try
    {
        const std::wstring role = argc > 1 ? argv[1] : L"";
        if (role == L"av" && argc == 10)
        {
            const std::wstring title = argv[8];
            if (title.rfind(L"MuninnAV-", 0) != 0 || title.size() > 120) throw std::runtime_error("title must start with MuninnAV-");
            return RunAv(Int(argv[2], 640, 7680), Int(argv[3], 360, 4320), Int(argv[4], 30, 240), Int(argv[5], 5, 600),
                Int(argv[6], 250, 10000), Amplitude(argv[7]), title, argv[9]);
        }
        if (role == L"tone" && argc == 8)
            return RunTone(Int(argv[2], 1, 2), Int(argv[3], 5, 600), Int(argv[4], 250, 10000), Int(argv[5], 0, 10000),
                Amplitude(argv[6]), argv[7]);
        throw std::runtime_error("usage: av <w> <h> <fps> <seconds> <periodMs> <amplitude> <MuninnAV-title> <log> | "
            "tone <stem 1|2> <seconds> <periodMs> <phaseMs> <amplitude> <log>");
    }
    catch (const std::exception& e)
    {
        std::cerr << e.what() << std::endl;
        return 2;
    }
}
