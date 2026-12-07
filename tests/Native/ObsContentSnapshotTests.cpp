#include "../../src/QuickClip.Capture/ObsContentSnapshot.h"
#include <cassert>
#include <iostream>
int main()
{
    using H = qc::ObsContentHealth;
    using P = qc::ObsHealthPublication;
    QcObsContentHealth out{};
    assert(!P{}.Read(out, 1, 1, 0, 0));
    H h;
    for (int i = 0; i <= 12; ++i) {
        h.Copy(i * H::IntervalUs, i == 3 ? 4 : 0);
        h.Sample(i * H::IntervalUs, 123);
    }
    auto p = P::Capture(h, 1, 2, 3, 3'000'000);
    assert(p.Read(out, 1, 2, 3, 3'250'000));
    assert(out.state == static_cast<int>(H::State::SuspectStatic));
    assert(out.generation == 3 && out.session == 1 && out.source == 2);
    assert(out.publicationAgeUs == 250'000 && out.copyAgeUs == 250'000 &&
           out.sampleAgeUs == 250'000 && out.staticUs == 3'000'000);
    assert(out.copies == 13 && out.missingSlots == 4 && out.samples == 13 && out.changes == 0);
    assert(!p.Read(out, 2, 2, 3, 3'250'000) && out.session == 0);
    assert(!p.Read(out, 1, 3, 3, 3'250'000));
    assert(!p.Read(out, 1, 2, 4, 3'250'000));
    assert(!p.Read(out, 1, 2, 3, 2'999'999));
    assert(!p.Read(out, 1, 2, 3, 3'750'001));
    p = P::Capture(h, 1, 2, 3, 4'000'000);
    assert(p.Read(out, 1, 2, 3, 4'000'000));
    assert(out.state == static_cast<int>(H::State::Waiting));
    p = P::Capture(h, 1, 2, 3, 6'000'000);
    assert(p.Read(out, 1, 2, 3, 6'000'000));
    assert(out.state == static_cast<int>(H::State::DeliveryStall));
    h.Copy(6'250'000, 0); h.Sample(6'250'000, 456);
    p = P::Capture(h, 1, 2, 3, 6'250'000);
    assert(p.Read(out, 1, 2, 3, 6'250'000));
    assert(out.state == static_cast<int>(H::State::Sampling) && out.staticUs == 0);
    h.unavailable = true;
    p = P::Capture(h, 1, 2, 3, 6'250'000);
    assert(p.Read(out, 1, 2, 3, 6'250'000));
    assert(out.state == static_cast<int>(H::State::Unavailable));
    std::cout << "OBS health snapshot epoch, freshness and ABI PASS\n";
}
