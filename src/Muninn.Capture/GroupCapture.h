#pragma once
#include "DiscordSource.h"
#include "CameraCapture.h"
#include <string>
extern "C" {
#include <libavutil/frame.h>
#include <libavutil/buffer.h>
}
#include <vector>
#include <memory>
#include <functional>

namespace qc {
// Implemented in C++/WinRT's dedicated /await compilation unit.
void ClearWinrtFactoryCache() noexcept;
int DiscordBorderAccess(bool request) noexcept;
bool HasHrimthurIdentity() noexcept;
bool BorderlessAccessGranted() noexcept;
// An item-only acquisition probe never creates a frame pool or starts capture.
// Unknown failures (including access denied/protected content) must not widen scope.
inline bool WindowItemRefusal(HRESULT hr) noexcept
{
    return hr == E_INVALIDARG || hr == E_NOTIMPL ||
        hr == HRESULT_FROM_WIN32(ERROR_NOT_SUPPORTED);
}
bool ProbeWindowItemRefusal(HWND window) noexcept;
// Creates only a monitor item, never a session, pool or capture frame.
bool ProbeMonitorItemRefusal(HMONITOR monitor) noexcept;
// Bounded same-window WGC motion sample used only to confirm that an adopted OBS
// hook froze while the game window kept changing. Fingerprints never leave the
// probe; it refuses (returns false) for a changed owner, a hidden, minimized,
// cloaked or display-affinity-protected window, or any capture failure.
struct WindowMotion { int32_t samples = 0, changes = 0, misses = 0; int64_t startedUs = 0, finishedUs = 0; };
bool ProbeWindowMotion(HWND window, DWORD processId, DWORD threadId, uint64_t processCreated,
    int durationMs, WindowMotion& result, const std::function<bool()>& currentEpoch = {}) noexcept;
// A single authorized application's HWND group. WGC is never replaced by a monitor capture.
// The owner calls Update/Render only on its video thread; authorization changes revoke
// packet publication synchronously through the owning engine's video generation.
class GroupCapture
{
public:
    GroupCapture();
    ~GroupCapture();
    void Close();
    GroupCapture(const GroupCapture&) = delete;
    GroupCapture& operator=(const GroupCapture&) = delete;
    bool Open(AVBufferRef* device, int outputWidth, int outputHeight,
        const DiscordOptions& options, std::string& error, bool cloakedSources);
    bool Update(const std::vector<QcGameWindow>& targets, HWND main, std::string& error);
    bool Render(AVFrame* frame, DiscordFrameLayout& layout, std::string& error, int64_t startupGrant,
        const CameraCapture::Frame& camera, bool& cameraComposed);
    AVBufferRef* Frames() const;
private:
    struct Impl;
    std::unique_ptr<Impl> impl_;
};
}
