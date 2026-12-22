#include <d3d11.h>
#include <dxgi1_2.h>
#include <wrl/client.h>
#include <memory>
#include <cstring>

namespace {
using Microsoft::WRL::ComPtr;

// A duplication object is never rebuilt after access loss or a display change.
struct Desktop {
    ComPtr<IDXGIFactory1> factory;
    ComPtr<ID3D11Device> device;
    ComPtr<ID3D11DeviceContext> context;
    ComPtr<IDXGIOutputDuplication> source;
    ComPtr<ID3D11Texture2D> staging;
    UINT width{}, height{};
    bool received{};

    bool open(const wchar_t* name, int left, int top, int w, int h) {
        if (!name || w <= 0 || h <= 0 || w > 8192 || h > 8192 ||
            FAILED(CreateDXGIFactory1(IID_PPV_ARGS(&factory)))) return false;
        width = w; height = h;
        for (UINT a = 0;; ++a) {
            ComPtr<IDXGIAdapter1> adapter;
            if (FAILED(factory->EnumAdapters1(a, &adapter))) return false;
            for (UINT i = 0;; ++i) {
                ComPtr<IDXGIOutput> output;
                if (FAILED(adapter->EnumOutputs(i, &output))) break;
                DXGI_OUTPUT_DESC d{};
                if (FAILED(output->GetDesc(&d)) || !d.AttachedToDesktop || wcscmp(d.DeviceName, name)) continue;
                const auto& r = d.DesktopCoordinates;
                if (r.left != left || r.top != top || r.right-r.left != w || r.bottom-r.top != h ||
                    d.Rotation != DXGI_MODE_ROTATION_IDENTITY) return false;
                ComPtr<IDXGIOutput1> target;
                if (FAILED(output.As(&target)) || FAILED(D3D11CreateDevice(adapter.Get(), D3D_DRIVER_TYPE_UNKNOWN,
                    nullptr, 0, nullptr, 0, D3D11_SDK_VERSION, &device, nullptr, &context))) return false;
                return SUCCEEDED(target->DuplicateOutput(device.Get(), &source)) && factory->IsCurrent();
            }
        }
    }

    bool read(unsigned char* dest, int stride, int size) {
        if (!dest || stride < int(width*4) || size < 0 || uint64_t(stride)*(height-1) + width*4 > uint64_t(size) ||
            !factory->IsCurrent()) return false;
        DXGI_OUTDUPL_FRAME_INFO info{};
        ComPtr<IDXGIResource> frame;
        HRESULT hr = source->AcquireNextFrame(received ? 0 : 1000, &info, &frame);
        if (hr == DXGI_ERROR_WAIT_TIMEOUT) return received;
        if (FAILED(hr)) return false;
        struct Release { IDXGIOutputDuplication* p; ~Release() { p->ReleaseFrame(); } } release{source.Get()};
        ComPtr<ID3D11Texture2D> texture;
        if (FAILED(frame.As(&texture))) return false;
        D3D11_TEXTURE2D_DESC d{};
        texture->GetDesc(&d);
        if (d.Width != width || d.Height != height || d.Format != DXGI_FORMAT_B8G8R8A8_UNORM) return false;
        if (!staging) {
            d.Usage = D3D11_USAGE_STAGING;
            d.BindFlags = d.MiscFlags = 0;
            d.CPUAccessFlags = D3D11_CPU_ACCESS_READ;
            if (FAILED(device->CreateTexture2D(&d, nullptr, &staging))) return false;
        }
        context->CopyResource(staging.Get(), texture.Get());
        D3D11_MAPPED_SUBRESOURCE map{};
        if (FAILED(context->Map(staging.Get(), 0, D3D11_MAP_READ, 0, &map))) return false;
        for (UINT y=0; y<height; ++y)
            memcpy(dest + y*stride, static_cast<unsigned char*>(map.pData) + y*map.RowPitch, width*4);
        context->Unmap(staging.Get(), 0);
        received = true;
        return factory->IsCurrent() != FALSE;
    }
};
}

extern "C" __declspec(dllexport) void* qc_lab_open(const wchar_t* name, int x, int y, int w, int h) noexcept {
    auto desktop = std::unique_ptr<Desktop>(new (std::nothrow) Desktop());
    if (!desktop || !desktop->open(name,x,y,w,h)) return nullptr;
    return desktop.release();
}
extern "C" __declspec(dllexport) int qc_lab_read(void* handle, unsigned char* dest, int stride, int size) noexcept {
    return handle && static_cast<Desktop*>(handle)->read(dest,stride,size);
}
extern "C" __declspec(dllexport) void qc_lab_close(void* handle) noexcept { delete static_cast<Desktop*>(handle); }
