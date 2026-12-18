#pragma once
#include <windows.h>
#include <d3d11.h>
#include <cstddef>
#include <cstdint>

// Experimental cooperative D3D11 producer. A trusted renderer must explicitly
// bind its own render surface and call at frame completion on its render thread.
// No process injection, hook discovery, stock OBS module initialization or HWND
// selection. This is not the ordinary OBS admission path.
#ifdef MUNINN_PRODUCER_BUILD
#define MUNINN_PRODUCER_API __declspec(dllexport)
#else
#define MUNINN_PRODUCER_API __declspec(dllimport)
#endif

namespace muninn::producer
{
    struct Session;
    enum class Result : uint32_t { Published = 1, Busy = 2, Revoked = 3 };
    struct Grant
    {
        uint32_t version = 1;
        uint32_t bytes = sizeof(Grant);
        uint64_t epoch = 0;
        DWORD consumerPid = 0;
        uint32_t reserved = 0;
        uint64_t consumerCreated = 0;
        HANDLE consumer = nullptr; // owned handle; not PID lookup
        HANDLE stop = nullptr;     // wait-only capability
    };
    struct Frame
    {
        uint32_t version = 1;
        uint32_t bytes = sizeof(Frame);
        uint64_t epoch = 0;
        uint64_t sequence = 0;
        uint64_t capturedAtMs = 0;
        uint64_t producerCreated = 0;
        uint64_t resource = 0; // value in the admitted producer's handle table
        DWORD producerPid = 0;
        LUID adapter{};
        uint32_t width = 0;
        uint32_t height = 0;
        uint32_t reserved = 0;
    };
    static_assert(sizeof(Frame) == 72);
    static_assert(offsetof(Frame, resource) == 40 && offsetof(Frame, producerPid) == 48 &&
        offsetof(Frame, adapter) == 52 && offsetof(Frame, width) == 60 &&
        offsetof(Frame, height) == 64 && offsetof(Frame, reserved) == 68);
    // The exact admitted COM object remains retained for the session. A
    // different texture, even on the same device/with identical dimensions,
    // ends the session rather than replacing the source.
    MUNINN_PRODUCER_API Session* Start(const Grant& grant, ID3D11Texture2D* source) noexcept;
    MUNINN_PRODUCER_API Result Publish(Session* session, ID3D11Texture2D* source, Frame& frame) noexcept;
    MUNINN_PRODUCER_API void Stop(Session* session) noexcept;
}
