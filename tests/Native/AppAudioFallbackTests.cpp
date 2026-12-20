#include "../../src/Muninn.Capture/Audio.h"
#include <cassert>

int main()
{
    using qc::AllowsDesktopEndpointFallback;
    using qc::SourceKind;
    const DWORD self = GetCurrentProcessId();
    const DWORD other = self == 100 ? 200 : 100;

    assert(qc::LegacyDesktopExclusion(self, false) == self);
    assert(qc::LegacyDesktopExclusion(self, true) == 0);
    assert(qc::LegacyDesktopExclusion(other, false) == 0);
    assert(qc::LegacyDesktopExclusion(other, true) == 0);
    assert(qc::LegacyDesktopExclusion(0, false) == 0);
    assert(qc::LegacyDesktopExclusion(0, true) == 0);

    for (HRESULT failure : { E_NOTIMPL, E_ACCESSDENIED, E_FAIL })
    {
        assert(AllowsDesktopEndpointFallback(SourceKind::ProcessExclude, self, false, failure));
        assert(!AllowsDesktopEndpointFallback(SourceKind::ProcessExclude, other, false, failure));
        assert(!AllowsDesktopEndpointFallback(SourceKind::ProcessExclude, 0, false, failure));
        assert(!AllowsDesktopEndpointFallback(SourceKind::ProcessExclude, self, true, failure));
        assert(!AllowsDesktopEndpointFallback(SourceKind::ProcessExclude, other, true, failure));
        assert(!AllowsDesktopEndpointFallback(SourceKind::ProcessInclude, self, false, failure));
        assert(!AllowsDesktopEndpointFallback(SourceKind::ProcessInclude, other, true, failure));
        assert(!AllowsDesktopEndpointFallback(SourceKind::Microphone, self, false, failure));
        assert(!AllowsDesktopEndpointFallback(SourceKind::RenderLoopback, self, false, failure));
    }
    assert(!AllowsDesktopEndpointFallback(SourceKind::ProcessExclude, self, false, S_OK));
    assert(!AllowsDesktopEndpointFallback(SourceKind::ProcessExclude, self, false, S_FALSE));
}
