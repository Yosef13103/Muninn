// Fixture-only concurrent WGC motion control. Never a desktop source.
#define WIN32_LEAN_AND_MEAN
#define NOMINMAX
#include "../../src/QuickClip.Capture/ObsContentSampler.h"
#include <dwmapi.h>
#include <windows.graphics.capture.interop.h>
#include <windows.graphics.directx.direct3d11.interop.h>
#include <winrt/Windows.Foundation.h>
#include <winrt/Windows.Graphics.Capture.h>
#include <winrt/Windows.Graphics.DirectX.Direct3D11.h>
#include <iostream>
#include <string>
#include <stdexcept>

namespace wc = winrt::Windows::Graphics::Capture;
namespace wg = winrt::Windows::Graphics;
namespace wd = winrt::Windows::Graphics::DirectX::Direct3D11;
using Microsoft::WRL::ComPtr;

static constexpr wchar_t Fixture[] =
    L"F:\\Projects\\Codes\\Muninn\\5. Data\\Fixtures\\xi-av-1207\\native-draw\\AvSyncFixture.exe";
struct ProcessHandle { HANDLE value = nullptr; ~ProcessHandle(){ if (value) CloseHandle(value); } };
struct CaptureSession {
    wc::GraphicsCaptureSession session{nullptr};
    wc::Direct3D11CaptureFramePool pool{nullptr};
    ~CaptureSession() {
        try { if (session) session.Close(); } catch (...) {}
        try { if (pool) pool.Close(); } catch (...) {}
    }
};

static bool Current(HWND hwnd, DWORD pid, DWORD thread, HANDLE process, uint64_t created,
    const std::wstring& title, HMONITOR monitor)
{
    LASTINPUTINFO input{sizeof(LASTINPUTINFO),0};
    if (!GetLastInputInfo(&input) || static_cast<DWORD>(GetTickCount()-input.dwTime) < 120000 ||
        WaitForSingleObject(process,0)!=WAIT_TIMEOUT) return (std::cerr<<"guard-1\n", false);
    FILETIME start{}, exit{}, kernel{}, user{};
    if (!GetProcessTimes(process,&start,&exit,&kernel,&user) ||
        ((static_cast<uint64_t>(start.dwHighDateTime)<<32)|start.dwLowDateTime)!=created) return (std::cerr<<"guard-2\n", false);
    DWORD owner=0,cloaked=0;
    wchar_t name[256]{}, klass[256]{};
    RECT client{};
    if (GetWindowThreadProcessId(hwnd,&owner)!=thread || owner!=pid ||
        GetWindowTextW(hwnd,name,256)<=0 || title!=name ||
        GetClassNameW(hwnd,klass,256)<=0 || std::wstring(klass)!=L"MuninnAvSyncFixture" ||
        IsIconic(hwnd) || !IsWindowVisible(hwnd) ||
        FAILED(DwmGetWindowAttribute(hwnd,DWMWA_CLOAKED,&cloaked,sizeof cloaked)) || cloaked ||
        !GetClientRect(hwnd,&client) || client.right-client.left!=1920 || client.bottom-client.top!=1080 ||
        MonitorFromWindow(hwnd,MONITOR_DEFAULTTONULL)!=monitor) return (std::cerr<<"guard-3\n", false);
    DWORD affinity=0;
    if (GetWindowDisplayAffinity(hwnd,&affinity) && affinity!=WDA_NONE) return (std::cerr<<"guard-4\n", false);
    return true;
}

static int Run(int argc,wchar_t** argv)
{
    if (argc!=6) return (std::cerr<<"stage-1\n", 2);
    HWND hwnd=reinterpret_cast<HWND>(static_cast<uintptr_t>(std::stoull(argv[1])));
    const DWORD pid=std::stoul(argv[2]),thread=std::stoul(argv[3]);
    const uint64_t created=std::stoull(argv[4]);
    const std::wstring title=argv[5];
    if (title.rfind(L"MuninnAV-",0)!=0 || title.size()!=41) return (std::cerr<<"stage-2\n", 2);
    ProcessHandle process{OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION|SYNCHRONIZE,FALSE,pid)};
    if (!process.value) return (std::cerr<<"stage-3\n", 2);
    wchar_t path[1024]{}; DWORD size=1024;
    if (!QueryFullProcessImageNameW(process.value,0,path,&size) || _wcsicmp(path,Fixture)!=0) return (std::cerr<<"stage-4\n", 2);
    const HMONITOR monitor=MonitorFromWindow(hwnd,MONITOR_DEFAULTTONULL);
    MONITORINFOEXW info{};info.cbSize=sizeof(info);
    if (!monitor || !GetMonitorInfoW(monitor,reinterpret_cast<MONITORINFO*>(&info)) || _wcsicmp(info.szDevice,L"\\\\.\\DISPLAY1")!=0 ||
        !Current(hwnd,pid,thread,process.value,created,title,monitor) || !wc::GraphicsCaptureSession::IsSupported()) return (std::cerr<<"stage-5\n", 2);
    const auto current=[&]{return Current(hwnd,pid,thread,process.value,created,title,monitor);};

    ComPtr<ID3D11Device> dev;ComPtr<ID3D11DeviceContext> ctx;ComPtr<IDXGIDevice> dxgi;
    winrt::check_hresult(D3D11CreateDevice(nullptr,D3D_DRIVER_TYPE_HARDWARE,nullptr,
        D3D11_CREATE_DEVICE_BGRA_SUPPORT,nullptr,0,D3D11_SDK_VERSION,&dev,nullptr,&ctx));
    winrt::check_hresult(dev.As(&dxgi));
    winrt::com_ptr<IInspectable> inspect;
    winrt::check_hresult(CreateDirect3D11DeviceFromDXGIDevice(dxgi.Get(),inspect.put()));
    auto device=inspect.as<wd::IDirect3DDevice>();
    auto interop=winrt::get_activation_factory<wc::GraphicsCaptureItem,IGraphicsCaptureItemInterop>();
    wc::GraphicsCaptureItem item{nullptr};
    if (!current()) return (std::cerr<<"stage-6\n", 2);
    winrt::check_hresult(interop->CreateForWindow(hwnd,winrt::guid_of<wc::GraphicsCaptureItem>(),winrt::put_abi(item)));
    auto extent=item.Size();
    if (extent.Width!=1920 || extent.Height!=1080) return (std::cerr<<"stage-7\n", 2);
    CaptureSession capture;
    capture.pool=wc::Direct3D11CaptureFramePool::CreateFreeThreaded(device,
        wg::DirectX::DirectXPixelFormat::B8G8R8A8UIntNormalized,2,extent);
    capture.session=capture.pool.CreateCaptureSession(item);
    capture.session.IsCursorCaptureEnabled(false);
    if (!current()) return (std::cerr<<"stage-8\n", 2);
    capture.session.StartCapture();
    qc::ObsContentSampler sampler;
    const auto start=GetTickCount64();
    int64_t lastPts=-1;uint64_t frames=0;
    while (GetTickCount64()-start<3500) {
        if (!current()) return (std::cerr<<"stage-9\n", 2);
        auto frame=capture.pool.TryGetNextFrame();
        if (!frame) { Sleep(5);continue; }
        auto pts=frame.SystemRelativeTime().count();
        const auto content=frame.ContentSize();
        if (content.Width!=extent.Width || content.Height!=extent.Height) return (std::cerr<<"stage-10\n", 2);
        if (pts<=lastPts) continue;
        lastPts=pts;++frames;
        const auto now=static_cast<int64_t>(GetTickCount64()-start)*1000;
        if (sampler.Due(now)) {
            if (!current()) return (std::cerr<<"stage-11\n", 2);
            auto surface=frame.Surface().as<::Windows::Graphics::DirectX::Direct3D11::IDirect3DDxgiInterfaceAccess>();
            ComPtr<ID3D11Texture2D> texture;
            winrt::check_hresult(surface->GetInterface(IID_PPV_ARGS(&texture)));
            D3D11_TEXTURE2D_DESC desc{};texture->GetDesc(&desc);
            if (desc.Width!=1920 || desc.Height!=1080) return (std::cerr<<"stage-12\n", 2);
            sampler.health.Copy(now,0);
            sampler.Sample(dev.Get(),ctx.Get(),texture.Get(),0,now);
            // Test-only: submit small copies on this dedicated probe device.
            ctx->Flush();
        }
        frame.Close();
    }
    if (!current()) return (std::cerr<<"stage-13\n", 2);
    const auto& h=sampler.health;
    std::cout<<"{\"frames\":"<<frames<<",\"samples\":"<<h.samples<<",\"changes\":"<<h.changes
        <<",\"misses\":"<<h.misses<<",\"unavailable\":"<<(h.unavailable?"true":"false")
        <<",\"elapsedMs\":"<<(GetTickCount64()-start)<<"}\n";
    return h.unavailable || h.samples<8 ? 3 : 0;
}
int wmain(int argc,wchar_t** argv)
{
    try { SetProcessDPIAware(); winrt::init_apartment(winrt::apartment_type::multi_threaded); return Run(argc,argv); }
    catch (...) { std::cerr<<"WGC fixture motion probe refused or failed\n";return (std::cerr<<"stage-14\n", 2); }
}
